using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;
using DeskFlow.Services;
using static DeskFlow.Native.NativeMethods;

namespace DeskFlow.Native;

internal readonly record struct NativeDesktopBaseline(
    nint ViewHandle,
    uint ExplorerPid,
    uint ExplorerTid,
    bool ShellHideIconsFlag,
    bool IsViewVisible,
    SessionState? ActiveSession)
{
    internal bool HasView => ViewHandle != 0;

    /// <summary>
    /// User intent / baseline: Windows already configured to hide icons (or view hidden without our session owning it).
    /// NOTE (P0-4): Even if ShellHideIconsFlag is true, overlay is NEVER allowed while IsViewVisible is still true!
    /// </summary>
    internal bool UserOriginallyHidden =>
        ShellHideIconsFlag || (!IsViewVisible && ActiveSession is not { DidHideNativeIcons: true });

    /// <summary>
    /// True ONLY when both user baseline indicates hidden AND the actual SysListView32 window is currently invisible.
    /// </summary>
    internal bool CanUseWithoutHiding => UserOriginallyHidden && !IsViewVisible;
}

internal readonly record struct TakeoverOutcome(
    bool Succeeded,
    bool OwnedByUs,
    bool UserOriginallyHidden,
    nint ViewHandle,
    uint ExplorerPid = 0,
    uint ExplorerTid = 0,
    string? Error = null);

internal static class NativeDesktopIconController
{
    private static readonly string DefaultStatePath = Path.Combine(LayoutStore.Root, "session_state.json");
    internal const string ExternalRestoreEventName = @"Local\DeskFlow.ExternalRestore";
    private const string IconStateMutexName = @"Local\DeskFlow.IconState";
    private static Process? watchdog;
    private static readonly long CurrentStartTicks = TryGetProcessStartTicks(Environment.ProcessId) ?? 0;

    internal static long CurrentProcessStartTicks => CurrentStartTicks;
    private static string ReadyEventName(int pid, long startTicks) =>
        startTicks > 0 ? $@"Local\DeskFlow.Ready.{pid}.{startTicks}" : $@"Local\DeskFlow.Ready.{pid}";

    internal static long? TryGetProcessStartTicks(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.StartTime.ToUniversalTime().Ticks;
        }
        catch { return null; }
    }

    internal static bool IsSameRunningProcess(int pid, long expectedStartTicks)
    {
        if (pid <= 0) return false;
        var actual = TryGetProcessStartTicks(pid);
        if (actual is null) return false;
        return expectedStartTicks <= 0 || actual.Value == expectedStartTicks;
    }

    internal static nint FindView()
    {
        nint view = 0;
        var name = new System.Text.StringBuilder(64);
        EnumWindows((parent, _) =>
        {
            if (GetClassNameW(parent, name, name.Capacity) == 0 ||
                name.ToString() is not ("Progman" or "WorkerW")) return true;
            var shell = FindWindowExW(parent, 0, "SHELLDLL_DefView", null);
            if (shell != 0) view = FindWindowExW(shell, 0, "SysListView32", null);
            return view == 0;
        }, 0);
        return view;
    }

    internal static bool ReadShellHideIconsSetting()
    {
        try
        {
            var state = new ShellState();
            SHGetSetSettings(ref state, SsfHideIcons, false);
            if ((state.Flags1 & ShellStateHideIconsBit) != 0) return true;
        }
        catch (Exception e) { Trace.WriteLine(e); }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", false);
            if (key?.GetValue("HideIcons") is int v && v != 0) return true;
        }
        catch (Exception e) { Trace.WriteLine(e); }
        return false;
    }

    private static T Locked<T>(Func<T> action, T fallback, int timeoutMs = 7000, string? mutexName = null)
    {
        using var mutex = new Mutex(false, mutexName ?? IconStateMutexName);
        try
        {
            try { if (!mutex.WaitOne(timeoutMs)) return fallback; }
            catch (AbandonedMutexException) { }
            try { return action(); }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception e) { Trace.WriteLine(e); return fallback; }
    }

    internal static SessionState? ReadState(string? statePath = null)
        => TryReadState(statePath, out var state) ? state : null;

    // Absence is a clean exit. A locked or malformed ownership record is not.
    internal static bool TryReadState(string? statePath, out SessionState? state)
    {
        string path = statePath ?? DefaultStatePath;
        state = null;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("didHideNativeIcons", out _)) return false;
            var parsed = json.Deserialize<SessionState>(LayoutStore.Json);
            if (parsed is not { MainPid: > 0, MainStartTicks: >= 0 }) return false;
            state = parsed;
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.WriteLine(e);
            return false;
        }
    }

    internal static Task<bool> HasOwnedSessionAsync(CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var state = ReadState();
            return state is { DidHideNativeIcons: true } &&
                   MatchesOwner(state, Environment.ProcessId, CurrentStartTicks);
        }, ct);

    internal static NativeDesktopBaseline DetectBaseline(string? statePath = null)
    {
        var view = FindView();
        uint pid = 0, tid = 0;
        bool visible = false;
        if (view != 0 && IsWindow(view))
        {
            tid = GetWindowThreadProcessId(view, out pid);
            visible = IsWindowVisible(view);
        }
        else
        {
            view = 0;
        }
        var session = ReadState(statePath);
        return new NativeDesktopBaseline(view, pid, tid, ReadShellHideIconsSetting(), visible, session);
    }

    internal static Task<NativeDesktopBaseline> DetectBaselineAsync(CancellationToken ct = default) =>
        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            return DetectBaseline();
        }, ct);

    private static bool SetVisibleBlocking(nint view, bool visible)
    {
        if (view == 0 || !IsWindow(view)) return false;
        if (!ShowWindowAsync(view, visible ? 8 : 0)) return false;
        for (int i = 0; i < 60; i++)
        {
            Thread.Sleep(15);
            if (IsWindow(view) && IsWindowVisible(view) == visible && FindView() == view) return true;
        }
        return false;
    }

    internal static Task<TakeoverOutcome> HideAsync(CancellationToken ct = default) =>
        Task.Run(() => HideInternal(ct));

    private static TakeoverOutcome HideInternal(CancellationToken ct)
    {
        return Locked(() =>
        {
            if (ct.IsCancellationRequested)
                return new TakeoverOutcome(false, false, false, 0, Error: "已取消");

            int pid = Environment.ProcessId;
            long startTicks = CurrentStartTicks;
            if (!TryReadState(null, out var existing))
                return new TakeoverOutcome(false, false, false, 0, Error: "无法读取桌面恢复记录，已停止接管。");
            if (existing is { DidHideNativeIcons: true } && !MatchesOwner(existing, pid, startTicks))
            {
                if (IsSameRunningProcess(existing.MainPid, existing.MainStartTicks))
                    return new TakeoverOutcome(false, false, false, 0, Error: "已有其他实例接管原生图标");
            }

            var baseline = DetectBaseline();
            if (!baseline.HasView)
                return new TakeoverOutcome(false, false, false, 0, Error: "未找到桌面图标视图");

            // P0-4: Only skip hiding when user baseline is hidden AND the actual window is confirmed invisible.
            if (baseline.CanUseWithoutHiding)
                return new TakeoverOutcome(true, false, true, baseline.ViewHandle, baseline.ExplorerPid, baseline.ExplorerTid);

            // Already hidden by this exact process.
            if (!baseline.IsViewVisible && existing is { DidHideNativeIcons: true } && MatchesOwner(existing, pid, startTicks))
                return new TakeoverOutcome(true, true, false, baseline.ViewHandle, baseline.ExplorerPid, baseline.ExplorerTid);

            // Actual SysListView32 IS currently visible (even if ShellHideIconsFlag was stale): MUST actually hide it.
            if (!EnsureWatchdogStarted(pid, startTicks))
                return new TakeoverOutcome(false, false, false, baseline.ViewHandle, Error: "看门狗进程启动或握手失败");

            if (ct.IsCancellationRequested)
                return new TakeoverOutcome(false, false, false, baseline.ViewHandle, Error: "接管已取消");

            var view = FindView();
            if (view != baseline.ViewHandle || !IsWindow(view))
                return new TakeoverOutcome(false, false, false, 0, Error: "桌面视图在接管期间发生变化");

            if (!IsWindowVisible(view))
            {
                uint postTid = GetWindowThreadProcessId(view, out uint postPid);
                return new TakeoverOutcome(true, false, true, view, postPid, postTid);
            }

            // Commit ownership record BEFORE posting SW_HIDE so an immediate kill is always recoverable by watchdog.
            bool originallyVisible = !baseline.ShellHideIconsFlag || baseline.IsViewVisible;
            LayoutStore.AtomicWrite(DefaultStatePath, new SessionState(true, pid, startTicks, UserOriginallyVisible: originallyVisible));

            if (SetVisibleBlocking(view, false))
            {
                // P0-1: If cancelled while SW_HIDE was completing, immediately compensate and clear ownership!
                if (ct.IsCancellationRequested)
                {
                    if (FindView() == view && SetVisibleBlocking(view, true))
                    {
                        TryDelete(DefaultStatePath);
                        return new TakeoverOutcome(false, false, false, view, Error: "接管已取消并补偿恢复");
                    }
                    // Compensation failed; report OwnedByUs=true so caller knows ownership still persists.
                    uint cTid = GetWindowThreadProcessId(view, out uint cPid);
                    return new TakeoverOutcome(false, true, false, view, cPid, cTid, "接管取消但补偿恢复未完成");
                }

                uint liveTid = GetWindowThreadProcessId(view, out uint livePid);
                return new TakeoverOutcome(true, true, false, view, livePid, liveTid);
            }

            // Hide did not take effect: immediately compensate and clean up state.
            if (FindView() == view && SetVisibleBlocking(view, true))
                TryDelete(DefaultStatePath);
            return new TakeoverOutcome(false, false, false, view, Error: "隐藏原生桌面图标未生效");
        }, new TakeoverOutcome(false, false, false, 0, Error: "无法获取桌面状态锁"));
    }

    private static bool EnsureWatchdogStarted(int pid, long startTicks)
    {
        if (watchdog is not null && !watchdog.HasExited) return true;
        watchdog?.Dispose();
        watchdog = null;

        using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, ReadyEventName(pid, startTicks));
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "DeskLattice.dll"));
        start.ArgumentList.Add("--watchdog");
        start.ArgumentList.Add(pid.ToString());
        if (startTicks > 0) start.ArgumentList.Add(startTicks.ToString());

        watchdog = Process.Start(start);
        if (watchdog is null || !ready.WaitOne(4000) || watchdog.HasExited)
        {
            watchdog?.Dispose();
            watchdog = null;
            return false;
        }
        return true;
    }

    internal static Task<bool> RestoreAsync(int? ownerPid = null, long? ownerStartTicks = null, int lockTimeoutMs = 7000, CancellationToken ct = default) =>
        Task.Run(() => Restore(ownerPid, ownerStartTicks, lockTimeoutMs: lockTimeoutMs), ct);

    internal static async Task<bool> RecoverOrphanedSessionAsync(CancellationToken ct = default)
    {
        if (!TryReadState(null, out var orphan)) return false;
        if (orphan is null) return true;

        if (orphan.MainPid != Environment.ProcessId && IsSameRunningProcess(orphan.MainPid, orphan.MainStartTicks))
        {
            for (int i = 0; i < 20 && IsSameRunningProcess(orphan.MainPid, orphan.MainStartTicks); i++)
                await Task.Delay(150, ct);
            if (IsSameRunningProcess(orphan.MainPid, orphan.MainStartTicks))
                return false;
        }

        for (int i = 0; i < 20; i++)
        {
            if (await RestoreAsync(ownerPid: null, ownerStartTicks: null, ct: ct)) return true;
            await Task.Delay(250, ct);
        }
        return false;
    }

    internal static bool Restore(int? ownerPid = null, long? ownerStartTicks = null, string? statePath = null, int lockTimeoutMs = 7000) =>
        Locked(() =>
        {
            string path = statePath ?? DefaultStatePath;
            if (!TryReadState(path, out var state)) return false;
            if (state is null) return true;
            if (!MatchesOwner(state, ownerPid, ownerStartTicks)) return true;

            if (state.DidHideNativeIcons && state.UserOriginallyVisible)
            {
                var view = FindView();
                if (view == 0 || !SetVisibleBlocking(view, true)) return false;
            }
            TryDelete(path);
            return true;
        }, false, lockTimeoutMs);

    internal static bool MatchesOwner(SessionState state, int? ownerPid, long? ownerStartTicks)
    {
        if (!ownerPid.HasValue) return true;
        if (state.MainPid != ownerPid.Value) return false;
        if (ownerStartTicks is > 0 && state.MainStartTicks > 0 && state.MainStartTicks != ownerStartTicks.Value)
            return false;
        return true;
    }

    internal static bool ExternalRestoreCommand()
    {
        try
        {
            using var ev = new EventWaitHandle(false, EventResetMode.AutoReset, ExternalRestoreEventName);
            ev.Set();
            Thread.Sleep(150);
        }
        catch (Exception e) { Trace.WriteLine(e); }

        for (int attempt = 0; attempt < 10; attempt++)
        {
            if (Restore(ownerPid: null, ownerStartTicks: null)) return true;
            Thread.Sleep(200);
        }
        return false;
    }

    internal static int Watch(int pid, long expectedStartTicks = 0)
    {
        try
        {
            Process? parent = null;
            try { parent = Process.GetProcessById(pid); }
            catch (ArgumentException) { }

            using (parent)
            {
                bool sameProcess = parent is not null &&
                    (expectedStartTicks <= 0 || parent.StartTime.ToUniversalTime().Ticks == expectedStartTicks);

                if (parent is not null) _ = parent.Handle;

                TrySignalReady(pid, expectedStartTicks);

                if (sameProcess && parent is not null)
                    parent.WaitForExit();
            }
        }
        catch (Exception e) { Trace.WriteLine(e); }

        for (int attempt = 0; attempt < 30; attempt++)
        {
            if (Restore(pid, expectedStartTicks > 0 ? expectedStartTicks : null)) return 0;
            Thread.Sleep(500);
        }
        return 1;
    }

    private static void TrySignalReady(int pid, long startTicks)
    {
        foreach (var name in new[] { ReadyEventName(pid, startTicks), ReadyEventName(pid, 0) }.Distinct())
        {
            try
            {
                using var ready = EventWaitHandle.OpenExisting(name);
                ready.Set();
                return;
            }
            catch { }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception e) { Trace.WriteLine(e); }
    }
}
