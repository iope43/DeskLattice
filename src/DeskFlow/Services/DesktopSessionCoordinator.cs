using System.Threading;
using DeskFlow.Native;

namespace DeskFlow.Services;

internal interface INativeDesktopBridge : IDisposable
{
    event Action<nint>? NativeViewShown;
    event Action<nint>? NativeViewDestroyed;
    event Action? ExplorerRestarted;
    event Action? ExternalRestoreSignaled;

    long SystemUptimeMs { get; }
    Task<bool> RecoverOrphanedSessionAsync(CancellationToken ct);
    Task<NativeDesktopBaseline> DetectBaselineAsync(CancellationToken ct);
    Task<bool> HasOwnedSessionAsync(CancellationToken ct);
    Task<TakeoverOutcome> HideNativeAsync(CancellationToken ct);
    Task<bool> RestoreOwnedAsync(CancellationToken ct);
    bool BindViewEvents(nint viewHandle, uint explorerPid, uint explorerTid);
    void UnbindViewEvents();
}

internal interface IDesktopOverlaySurface
{
    Task<bool> PrepareOverlayAsync(CancellationToken ct);
    void ShowOverlay();
    void HideOverlay();
    void OnExplorerRestarted();
    void OnPhaseChanged(SessionPhase phase, bool persistPreference, bool desiredTakeover);
    void Notify(string message);
}

internal sealed class CoordinatorTimings
{
    internal static readonly CoordinatorTimings Default = new();
    internal int ShellWaitMaxMs { get; init; } = 30_000;
    internal int[] ShellBackoffMs { get; init; } = [250, 500, 1000];
    internal int ColdBootThresholdMs { get; init; } = 90_000;
    internal int ColdBootStabilizeMs { get; init; } = 800;
    internal int[] PostTakeoverVerifyDelaysMs { get; init; } = [1500, 4000, 8000];
    internal int[] RecoveryRetryDelaysMs { get; init; } = [400, 1000, 2000, 4000, 8000];
    internal int RecoveryProbeIntervalMs { get; init; } = 5000;
    internal int ConflictWindowMs { get; init; } = 10_000;
    internal int MaxReshowsInWindow { get; init; } = 3;
    internal int HookBindMaxAttempts { get; init; } = 3;
    internal int HookBindRetryDelayMs { get; init; } = 120;
    internal int ShutdownTimeoutMs { get; init; } = 3_000;
}

/// <summary>
/// Serialized, generation-guarded finite state machine owning Windows native desktop takeover and recovery.
/// Key invariants:
/// - P0-1 (M3-1.2): ALL takeover paths (start, manual, Explorer restart, resume) pass through AcquireUnderLockAsync's
///   unified TryPrepareOverlayAsync gate. Ownership from stale HideNativeAsync never leaks.
/// - P0-2 (M3-1.2): Dedicated RecoveryPending state whenever owned native icons are not yet confirmed restored.
///   Never enters FallbackNative while ownedByUs==true; never enters ActiveManaged without valid hooks (boundView!=0).
///   Only RecoveryPending runs low-frequency probes after fast retries.
/// - P1-3 (M3-1.2): ShutdownAsync enforces a strict wall-clock total deadline across gate, HasOwnedSessionAsync,
///   RestoreOwnedAsync, and DetectBaselineAsync even if underlying tasks ignore CancellationToken;
///   late-completing restores keep gate held until done so they cannot race subsequent CancelExitAndResumeAsync/takeover.
/// </summary>
internal sealed class DesktopSessionCoordinator : IDisposable
{
    private readonly INativeDesktopBridge bridge;
    private readonly IDesktopOverlaySurface surface;
    private readonly CoordinatorTimings timings;
    private readonly SemaphoreSlim gate = new(1, 1); // Intentionally not disposed while in-flight tasks may unwind.
    private readonly Queue<long> reshowTimestamps = new();
    private readonly Func<long> clockMs;
    private readonly object ctsLock = new();

    private CancellationTokenSource lifecycleCts = new();
    private CancellationTokenSource? phaseCts;
    private long generation;
    private long recoveryGeneration;
    internal Task RecoveryLoop { get; private set; } = Task.CompletedTask;
    private volatile bool desiredTakeover;
    private bool overlayPrepared;
    private bool ownedByUs;
    private bool userOriginallyHidden;
    private bool overlayVisible;
    private volatile bool disposed;
    private nint boundView;

    internal SessionPhase Phase { get; private set; } = SessionPhase.Bootstrapping;
    internal bool IsOwnedByUs => ownedByUs;
    internal bool IsUserOriginallyHidden => userOriginallyHidden;
    internal bool IsOverlayVisible => overlayVisible;
    internal nint BoundView => boundView;
    internal long Generation => Volatile.Read(ref generation);

    internal DesktopSessionCoordinator(
        INativeDesktopBridge bridge,
        IDesktopOverlaySurface surface,
        CoordinatorTimings? timings = null,
        Func<long>? clockMs = null)
    {
        this.bridge = bridge;
        this.surface = surface;
        this.timings = timings ?? CoordinatorTimings.Default;
        this.clockMs = clockMs ?? (() => Environment.TickCount64);

        bridge.NativeViewShown += OnNativeViewShown;
        bridge.NativeViewDestroyed += OnNativeViewDestroyed;
        bridge.ExplorerRestarted += OnExplorerRestarted;
        bridge.ExternalRestoreSignaled += OnExternalRestoreSignaled;
    }

    internal async Task StartAsync(bool initialTakeoverEnabled)
    {
        desiredTakeover = initialTakeoverEnabled;
        var (gen, ct) = NextGeneration();
        try { await gate.WaitAsync(ct); }
        catch (OperationCanceledException) { return; }

        try
        {
            if (IsStale(gen)) return;
            Transition(SessionPhase.Bootstrapping);

            bool orphanOk = await bridge.RecoverOrphanedSessionAsync(ct);
            if (IsStale(gen)) return;
            if (!orphanOk)
            {
                desiredTakeover = false;
                EnterFallback("无法确认上次桌面状态，已暂停接管。可运行 DeskLattice.exe --restore-native 重试。");
                return;
            }

            if (!desiredTakeover)
            {
                // Warm-prepare data for tray/spotlight without taking over desktop.
                await TryPrepareOverlayAsync(ct);
                if (IsStale(gen)) return;
                EnterFallback(notifyMessage: null);
                return;
            }

            await AcquireUnderLockAsync(gen, ct);
        }
        catch (OperationCanceledException) { }
        finally { gate.Release(); }
    }

    internal async Task<bool> SetTakeoverEnabledAsync(bool enable)
    {
        desiredTakeover = enable;
        var (gen, ct) = NextGeneration();
        try { await gate.WaitAsync(ct); }
        catch (OperationCanceledException) { return false; }

        try
        {
            if (IsStale(gen)) return false;
            if (enable)
            {
                reshowTimestamps.Clear();
                return await AcquireUnderLockAsync(gen, ct);
            }
            return await ReleaseUnderLockAsync(gen, ct, persistDisable: true, notifyMessage: null);
        }
        catch (OperationCanceledException) { return false; }
        finally { gate.Release(); }
    }

    /// <summary>
    /// P1-3: Called after ShutdownAsync returned false (failed or timed out) and the user cancelled forced exit.
    /// Waits for gate (so any late-running background restore finishes first without racing), then restores a valid monitored state.
    /// </summary>
    internal async Task<bool> CancelExitAndResumeAsync(bool resumeTakeover)
    {
        if (disposed) return false;
        desiredTakeover = resumeTakeover;
        var (gen, ct) = NextGeneration();
        try { await gate.WaitAsync(ct); }
        catch (OperationCanceledException) { return false; }

        try
        {
            if (disposed || IsStale(gen)) return false;
            if (resumeTakeover)
            {
                reshowTimestamps.Clear();
                return await AcquireUnderLockAsync(gen, ct);
            }
            return await ReleaseUnderLockAsync(gen, ct, persistDisable: false, notifyMessage: null);
        }
        catch (OperationCanceledException) { return false; }
        finally { gate.Release(); }
    }

    private async Task<bool> TryPrepareOverlayAsync(CancellationToken ct)
    {
        try
        {
            bool ok = await surface.PrepareOverlayAsync(ct);
            overlayPrepared = ok;
            return ok;
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            overlayPrepared = false;
            return false;
        }
    }

    /// <summary>
    /// Single unified entry point for ALL takeover paths (startup, manual, Explorer restart, cancel-exit resume).
    /// P0-1: Always gates on TryPrepareOverlayAsync FIRST.
    /// </summary>
    private async Task<bool> AcquireUnderLockAsync(long gen, CancellationToken ct)
    {
        bool prepared = await TryPrepareOverlayAsync(ct);
        if (IsStale(gen)) return false;
        if (!prepared)
        {
            if (ownedByUs || await bridge.HasOwnedSessionAsync(CancellationToken.None))
            {
                ownedByUs = true;
                return await ReleaseUnderLockAsync(gen, ct, persistDisable: false,
                    notifyMessage: "桌面扫描或替代窗口准备未完成，已尝试退回原生桌面。");
            }
            EnterFallback("桌面扫描或替代窗口准备未完成，已保持原生桌面。");
            return false;
        }

        Transition(SessionPhase.WaitingForShell);
        var baseline = await WaitForStableShellAsync(gen, ct);
        if (IsStale(gen)) return false;

        if (!baseline.HasView)
        {
            if (ownedByUs || await bridge.HasOwnedSessionAsync(CancellationToken.None))
            {
                ownedByUs = true;
                EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: true,
                    notifyMessage: "未检测到 Windows 桌面图标层，已暂留替代桌面并等待恢复。");
                return false;
            }
            EnterFallback("未检测到 Windows 桌面图标层，已安全保留原生桌面。");
            return false;
        }

        Transition(SessionPhase.DetectingBaseline);
        baseline = await bridge.DetectBaselineAsync(ct);
        if (IsStale(gen)) return false;
        if (!baseline.HasView)
        {
            if (ownedByUs || await bridge.HasOwnedSessionAsync(CancellationToken.None))
            {
                ownedByUs = true;
                EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: true,
                    notifyMessage: "桌面图标层暂不可用，已暂留替代桌面并等待恢复。");
                return false;
            }
            EnterFallback("桌面图标层暂不可用，已安全保留原生桌面。");
            return false;
        }

        Transition(SessionPhase.AcquiringTakeover);
        var outcome = await bridge.HideNativeAsync(ct);

        // P0-1 (M3-1.1): Never drop ownership when HideNativeAsync finishes right as generation becomes stale!
        if (outcome.OwnedByUs) ownedByUs = true;

        if (IsStale(gen))
        {
            if ((outcome.OwnedByUs || ownedByUs) && !desiredTakeover)
                await TryCompensateOwnedAsync();
            return false;
        }

        if (!outcome.Succeeded)
        {
            if (ownedByUs || await bridge.HasOwnedSessionAsync(CancellationToken.None))
            {
                ownedByUs = true;
                bool restored = await TryCompensateOwnedAsync();
                if (!restored)
                {
                    // P0-2: Never enter FallbackNative while ownedByUs==true!
                    EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: false,
                        notifyMessage: "接管失败且原生图标暂未恢复，已暂留替代桌面并自动重试恢复。");
                    return false;
                }
            }
            EnterFallback(outcome.Error ?? "无法安全隐藏原生图标，已取消接管。");
            return false;
        }

        ownedByUs = outcome.OwnedByUs;
        userOriginallyHidden = outcome.UserOriginallyHidden;

        // P0-4 & P1-6: Re-verify actual window visibility AND fresh (HWND, PID, TID) AFTER HideNativeAsync.
        var postHide = await bridge.DetectBaselineAsync(ct);
        if (IsStale(gen))
        {
            if (ownedByUs && !desiredTakeover) await TryCompensateOwnedAsync();
            return false;
        }

        // Case A (P0-2): View disappeared right after hide, or actual window is still visible.
        if (!postHide.HasView || postHide.IsViewVisible)
        {
            if (postHide.HasView && postHide.IsViewVisible)
            {
                // Actual native icons are VISIBLE -> never show overlay (would overlap!).
                if (overlayVisible) HideOverlayTracked();
                if (ownedByUs) await TryCompensateOwnedAsync();
                if (ownedByUs)
                {
                    // Rare: native icons are visible so hide overlay to avoid overlap, keep RecoveryPending to clear ownership state.
                    EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: false, showFallbackOverlay: false,
                        notifyMessage: "原生桌面图标仍可见，已撤下替代桌面并等待清理状态。");
                    return false;
                }
                EnterFallback("原生桌面图标仍处于可见状态，已取消叠加替代桌面。");
                return false;
            }

            // postHide.HasView == false (HWND vanished right after HideNativeAsync!)
            bool compensated = !ownedByUs || await TryCompensateOwnedAsync();
            if (!compensated)
            {
                // P0-2 Case A: native is NOT confirmed restored -> MUST NOT enter FallbackNative!
                // Keep prepared overlay visible so user has a usable desktop while RecoveryPending retries!
                EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: false, showFallbackOverlay: true,
                    notifyMessage: "桌面视图在接管后消失且还原未完成，已启用替代桌面兜底并等待恢复。");
                return false;
            }
            EnterFallback("桌面视图已重置，已安全退回原生桌面。");
            return false;
        }

        // P1-6: Bind BOTH EVENT_OBJECT_SHOW and EVENT_OBJECT_DESTROY with bounded retry on fresh PID/TID.
        bool hooksBound = false;
        for (int attempt = 0; attempt < Math.Max(1, timings.HookBindMaxAttempts); attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(timings.HookBindRetryDelayMs, ct);
                if (IsStale(gen))
                {
                    if (ownedByUs && !desiredTakeover) await TryCompensateOwnedAsync();
                    return false;
                }
                postHide = await bridge.DetectBaselineAsync(ct);
                if (!postHide.HasView || postHide.IsViewVisible) break;
            }

            if (postHide.ViewHandle != 0 && postHide.ExplorerPid != 0 &&
                bridge.BindViewEvents(postHide.ViewHandle, postHide.ExplorerPid, postHide.ExplorerTid))
            {
                boundView = postHide.ViewHandle;
                hooksBound = true;
                break;
            }
        }

        if (!hooksBound || !postHide.HasView || postHide.IsViewVisible)
        {
            // P0-2 Case B: Never enter ActiveManaged without valid hooks!
            if (postHide.HasView && postHide.IsViewVisible)
            {
                if (overlayVisible) HideOverlayTracked();
                if (ownedByUs) await TryCompensateOwnedAsync();
                if (ownedByUs)
                {
                    EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: false, showFallbackOverlay: false,
                        notifyMessage: "原生桌面已重新可见，已撤下替代桌面并等待清理接管记录。");
                    return false;
                }
                EnterFallback("原生桌面图标已可见，已安全退回原生桌面。");
                return false;
            }

            bool compensated = !ownedByUs || await TryCompensateOwnedAsync();
            if (!compensated)
            {
                // Both hooks AND restore failed -> enter RecoveryPending (NOT unmonitored ActiveManaged!) with backoff retries.
                EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: false, showFallbackOverlay: true,
                    notifyMessage: "桌面事件监听注册失败且还原未完成，已进入恢复等待并暂留替代桌面。");
                return false;
            }
            EnterFallback("无法注册桌面图标监听，已安全退回原生桌面。");
            return false;
        }

        if (!ShowOverlayTracked())
        {
            desiredTakeover = false;
            await ReleaseUnderLockAsync(gen, ct, persistDisable: false,
                notifyMessage: "桌面窗口未能显示，已取消接管。");
            return false;
        }
        Transition(SessionPhase.ActiveManaged);

        // Healthy ActiveManaged: zero continuous polling; only 3 finite cold-boot safety checks when owned.
        if (ownedByUs) SchedulePostTakeoverChecks(gen, ct);
        return true;
    }

    private async Task<bool> TryCompensateOwnedAsync()
    {
        try
        {
            bool ok = await bridge.RestoreOwnedAsync(CancellationToken.None);
            if (ok) ownedByUs = false;
            return ok;
        }
        catch { return false; }
    }

    /// <summary>
    /// P0-1 / P0-2 invariant: restore and VERIFY native icons FIRST, and ONLY withdraw overlay after restore succeeds.
    /// If restore fails, enter RecoveryPending (keeping overlay visible and scheduling bounded backoff recovery retries).
    /// </summary>
    private async Task<bool> ReleaseUnderLockAsync(long gen, CancellationToken ct, bool persistDisable, string? notifyMessage)
    {
        bridge.UnbindViewEvents();
        boundView = 0;

        bool hasOwnership = ownedByUs || await bridge.HasOwnedSessionAsync(CancellationToken.None);
        if (hasOwnership)
        {
            ownedByUs = true;
            bool restored = await bridge.RestoreOwnedAsync(ct);
            if (IsStale(gen))
            {
                if (restored) ownedByUs = false;
                return false;
            }
            if (!restored)
            {
                // Check if native icons are actually already visible (avoid overlap) vs still hidden (keep overlay!).
                var snap = await bridge.DetectBaselineAsync(CancellationToken.None);
                bool nativeVisible = snap.HasView && snap.IsViewVisible;
                if (snap.HasView && snap.ExplorerPid != 0 &&
                    bridge.BindViewEvents(snap.ViewHandle, snap.ExplorerPid, snap.ExplorerTid))
                {
                    boundView = snap.ViewHandle;
                }
                EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: false,
                    showFallbackOverlay: !nativeVisible,
                    notifyMessage: "原生桌面图标还原未完成，已进入恢复等待并自动重试，也可稍后手动还原。");
                return false;
            }
            ownedByUs = false;
        }

        desiredTakeover = false;
        userOriginallyHidden = false;
        HideOverlayTracked();
        Transition(SessionPhase.FallbackNative, persistPreference: persistDisable, desiredTakeover: false);
        if (!string.IsNullOrWhiteSpace(notifyMessage)) surface.Notify(notifyMessage);
        return true;
    }

    private void EnterRecoveryPendingUnderLock(
        long gen,
        CancellationToken ct,
        bool keepTakeoverIntent,
        string? notifyMessage,
        bool showFallbackOverlay = true,
        bool startRetries = true)
    {
        desiredTakeover = keepTakeoverIntent;
        if (showFallbackOverlay && overlayPrepared)
            ShowOverlayTracked();
        else if (!showFallbackOverlay && overlayVisible)
            HideOverlayTracked();

        Transition(SessionPhase.RecoveryPending, persistPreference: false, desiredTakeover: keepTakeoverIntent);
        if (!string.IsNullOrWhiteSpace(notifyMessage)) surface.Notify(notifyMessage);
        if (startRetries) ScheduleRecoveryPendingRetries(gen, ct);
    }

    // Scheduled under gate. Repeated events must not restart the backoff.
    private void ScheduleRecoveryPendingRetries(long gen, CancellationToken ct)
    {
        if (IsStale(gen) || ct.IsCancellationRequested || Phase != SessionPhase.RecoveryPending) return;
        if (recoveryGeneration == gen && !RecoveryLoop.IsCompleted) return;
        recoveryGeneration = gen;
        RecoveryLoop = RunRecoveryPendingRetriesAsync(gen, ct);
    }

    private async Task RunRecoveryPendingRetriesAsync(long gen, CancellationToken ct)
    {
        int attempt = 0;
        while (!IsStale(gen) && Phase == SessionPhase.RecoveryPending)
        {
            int delayMs = attempt < timings.RecoveryRetryDelaysMs.Length
                ? timings.RecoveryRetryDelaysMs[attempt++]
                : timings.RecoveryProbeIntervalMs;
            try { await Task.Delay(Math.Max(1, delayMs), ct); }
            catch (OperationCanceledException) { return; }

            if (IsStale(gen) || Phase != SessionPhase.RecoveryPending) return;

            bool resolved = await ExecuteRecoveryTickAsync(gen, ct);
            if (resolved || IsStale(gen) || Phase != SessionPhase.RecoveryPending) return;
        }
    }

    private async Task<bool> YieldToVisibleNativeAsync(long gen, CancellationToken ct)
    {
        // The native desktop is already usable. Yield before waiting for the session lock.
        if (overlayVisible) HideOverlayTracked();
        desiredTakeover = false;
        bool cleaned = !ownedByUs || await TryCompensateOwnedAsync();
        if (IsStale(gen)) return true;
        bool pending = !cleaned || await bridge.HasOwnedSessionAsync(ct);
        if (IsStale(gen)) return true;
        if (pending)
        {
            ownedByUs = true;
            EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: false,
                notifyMessage: null, showFallbackOverlay: false);
            return false;
        }
        bridge.UnbindViewEvents();
        boundView = 0;
        userOriginallyHidden = false;
        Transition(SessionPhase.FallbackNative, persistPreference: true, desiredTakeover: false);
        return true;
    }

    internal async Task<bool> ExecuteRecoveryTickAsync(long expectedGen, CancellationToken ct)
    {
        if (disposed || IsStale(expectedGen)) return true;
        try { await gate.WaitAsync(ct); }
        catch (OperationCanceledException) { return true; }

        try
        {
            if (disposed || IsStale(expectedGen) || Phase != SessionPhase.RecoveryPending)
                return true;

            var snap = await bridge.DetectBaselineAsync(ct);
            if (IsStale(expectedGen)) return true;

            // S15: Native desktop icons reappeared during RecoveryPending -> immediately prevent overlap!
            if (snap.HasView && snap.IsViewVisible)
                return await YieldToVisibleNativeAsync(expectedGen, ct);

            // Native icons are NOT visible: attempt restore (or re-acquire if desiredTakeover).
            if (!desiredTakeover)
            {
                bool stillOwned = ownedByUs || await bridge.HasOwnedSessionAsync(CancellationToken.None);
                if (!stillOwned)
                {
                    bridge.UnbindViewEvents();
                    boundView = 0;
                    userOriginallyHidden = false;
                    HideOverlayTracked();
                    Transition(SessionPhase.FallbackNative, persistPreference: true, desiredTakeover: false);
                    return true;
                }

                if (snap.HasView)
                {
                    bool restored = await TryCompensateOwnedAsync();
                    if (IsStale(expectedGen)) return true;
                    if (restored)
                    {
                        bridge.UnbindViewEvents();
                        boundView = 0;
                        userOriginallyHidden = false;
                        HideOverlayTracked();
                        Transition(SessionPhase.FallbackNative, persistPreference: true, desiredTakeover: false);
                        return true;
                    }
                    // Still hidden & restore failed: try re-binding hooks so EVENT_OBJECT_SHOW can catch native reappearing immediately!
                    if (boundView == 0 && snap.ExplorerPid != 0 &&
                        bridge.BindViewEvents(snap.ViewHandle, snap.ExplorerPid, snap.ExplorerTid))
                    {
                        boundView = snap.ViewHandle;
                    }
                }
                if (overlayPrepared && !overlayVisible) ShowOverlayTracked();
                return false;
            }

            // desiredTakeover == true during RecoveryPending (e.g. Explorer was absent): attempt full re-acquire.
            if (snap.HasView)
                return await AcquireUnderLockAsync(expectedGen, ct);
            return false;
        }
        catch (OperationCanceledException) { return true; }
        finally { gate.Release(); }
    }

    private async Task<NativeDesktopBaseline> WaitForStableShellAsync(long gen, CancellationToken ct)
    {
        long startMs = clockMs();
        int step = 0;
        NativeDesktopBaseline baseline = default;

        while (!IsStale(gen) && !ct.IsCancellationRequested)
        {
            baseline = await bridge.DetectBaselineAsync(ct);
            if (baseline.HasView) break;
            if (clockMs() - startMs >= timings.ShellWaitMaxMs) return default;
            int delay = timings.ShellBackoffMs[Math.Min(step++, timings.ShellBackoffMs.Length - 1)];
            await Task.Delay(delay, ct);
        }

        if (!baseline.HasView || IsStale(gen)) return default;

        if (bridge.SystemUptimeMs < timings.ColdBootThresholdMs && timings.ColdBootStabilizeMs > 0)
        {
            await Task.Delay(timings.ColdBootStabilizeMs, ct);
            if (IsStale(gen)) return default;
            var recheck = await bridge.DetectBaselineAsync(ct);
            if (recheck.HasView) baseline = recheck;
        }
        return baseline;
    }

    private void SchedulePostTakeoverChecks(long gen, CancellationToken ct)
    {
        if (timings.PostTakeoverVerifyDelaysMs.Length == 0) return;
        _ = RunPostTakeoverChecksAsync(gen, ct);
    }

    private async Task RunPostTakeoverChecksAsync(long gen, CancellationToken ct)
    {
        int previous = 0;
        foreach (int targetMs in timings.PostTakeoverVerifyDelaysMs)
        {
            int delta = Math.Max(0, targetMs - previous);
            previous = targetMs;
            try { if (delta > 0) await Task.Delay(delta, ct); }
            catch (OperationCanceledException) { return; }

            if (IsStale(gen)) return;
            var snap = await bridge.DetectBaselineAsync(ct);
            if (IsStale(gen)) return;
            if (!snap.HasView)
            {
                await HandleExplorerRestartInternalAsync(gen);
                return;
            }
            if (snap.IsViewVisible)
                await HandleNativeViewShownInternalAsync(gen, snap.ViewHandle);
        }
    }

    private void OnNativeViewShown(nint viewHwnd)
    {
        long gen = Volatile.Read(ref generation);
        _ = HandleNativeViewShownInternalAsync(gen, viewHwnd);
    }

    internal async Task HandleNativeViewShownInternalAsync(long expectedGen, nint viewHwnd)
    {
        if (disposed || IsStale(expectedGen)) return;
        var ct = CurrentPhaseToken();
        try { await gate.WaitAsync(ct); }
        catch (OperationCanceledException) { return; }

        try
        {
            if (disposed || IsStale(expectedGen) || Phase is not (SessionPhase.ActiveManaged or SessionPhase.RecoveryPending))
                return;
            if (boundView != 0 && viewHwnd != 0 && viewHwnd != boundView)
                return;

            var baseline = await bridge.DetectBaselineAsync(ct);
            if (IsStale(expectedGen)) return;
            if (!baseline.HasView)
            {
                await RecoverAfterExplorerRestartUnderLockAsync(expectedGen, ct);
                return;
            }
            if (!baseline.IsViewVisible) return;

            // S15 / Pending release: native icons became visible -> yield immediately so no overlap!
            if (Phase == SessionPhase.RecoveryPending || !desiredTakeover)
            {
                await YieldToVisibleNativeAsync(expectedGen, ct);
                return;
            }

            // P0-4: Originally-hidden user explicitly showed native desktop icons -> yield immediately!
            if (!ownedByUs && userOriginallyHidden)
            {
                bridge.UnbindViewEvents();
                boundView = 0;
                desiredTakeover = false;
                userOriginallyHidden = false;
                HideOverlayTracked();
                Transition(SessionPhase.FallbackNative, persistPreference: true, desiredTakeover: false);
                surface.Notify("检测到原生桌面图标已重新显示，DeskFlow 已自动让位。");
                return;
            }

            if (!ownedByUs) return;

            long now = clockMs();
            while (reshowTimestamps.Count > 0 && now - reshowTimestamps.Peek() > timings.ConflictWindowMs)
                reshowTimestamps.Dequeue();
            reshowTimestamps.Enqueue(now);

            if (reshowTimestamps.Count >= timings.MaxReshowsInWindow)
            {
                reshowTimestamps.Clear();
                HideOverlayTracked();
                await ReleaseUnderLockAsync(expectedGen, ct, persistDisable: true,
                    notifyMessage: "原生桌面图标反复重新显示，DeskFlow 已自动退回原生桌面以避免重叠。");
                return;
            }

            var outcome = await bridge.HideNativeAsync(ct);
            if (outcome.OwnedByUs) ownedByUs = true;
            if (IsStale(expectedGen))
            {
                if (ownedByUs && !desiredTakeover) await TryCompensateOwnedAsync();
                return;
            }
            if (!outcome.Succeeded)
            {
                await ReleaseUnderLockAsync(expectedGen, ct, persistDisable: false,
                    notifyMessage: "重新接管原生桌面失败，已安全退回原生桌面。");
                return;
            }
            ownedByUs = outcome.OwnedByUs;
            userOriginallyHidden = outcome.UserOriginallyHidden;
        }
        catch (OperationCanceledException) { }
        finally { gate.Release(); }
    }

    private void OnNativeViewDestroyed(nint viewHwnd)
    {
        if (boundView != 0 && viewHwnd != 0 && viewHwnd != boundView) return;
        OnExplorerRestarted();
    }

    private void OnExplorerRestarted()
    {
        if (disposed) return;
        var (gen, _) = NextGeneration();
        _ = HandleExplorerRestartInternalAsync(gen);
    }

    internal async Task HandleExplorerRestartInternalAsync(long expectedGen)
    {
        if (disposed || IsStale(expectedGen)) return;
        var ct = CurrentPhaseToken();
        try { await gate.WaitAsync(ct); }
        catch (OperationCanceledException) { return; }

        try
        {
            if (disposed || IsStale(expectedGen)) return;
            await RecoverAfterExplorerRestartUnderLockAsync(expectedGen, ct);
        }
        catch (OperationCanceledException) { }
        finally { gate.Release(); }
    }

    /// <summary>
    /// P0-1 & P0-2: Explorer restart ALWAYS goes through AcquireUnderLockAsync (which enforces TryPrepareOverlayAsync!)
    /// when desiredTakeover==true, and enters RecoveryPending (never unmonitored ActiveManaged) if pending restore fails!
    /// </summary>
    private async Task RecoverAfterExplorerRestartUnderLockAsync(long gen, CancellationToken ct)
    {
        bridge.UnbindViewEvents();
        boundView = 0;
        surface.OnExplorerRestarted();

        if (!desiredTakeover)
        {
            bool stillOwned = ownedByUs || await bridge.HasOwnedSessionAsync(CancellationToken.None);
            if (!stillOwned)
            {
                HideOverlayTracked();
                Transition(SessionPhase.FallbackNative);
                return;
            }

            ownedByUs = true;
            var newShell = await WaitForStableShellAsync(gen, ct);
            if (IsStale(gen)) return;
            if (!newShell.HasView)
            {
                EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: false, showFallbackOverlay: true,
                    notifyMessage: "资源管理器重启中，原生图标尚未恢复，已暂留替代桌面并持续重试。");
                return;
            }

            if (newShell.IsViewVisible && overlayVisible) HideOverlayTracked();
            bool restored = await bridge.RestoreOwnedAsync(ct);
            if (IsStale(gen))
            {
                if (restored) ownedByUs = false;
                return;
            }
            if (!restored)
            {
                // S12: Restore failed AGAIN after Explorer restarted -> enter RecoveryPending with backoff retries (NOT unmonitored ActiveManaged)!
                var postSnap = await bridge.DetectBaselineAsync(CancellationToken.None);
                bool nativeVisible = postSnap.HasView && postSnap.IsViewVisible;
                if (postSnap.HasView && postSnap.ExplorerPid != 0 &&
                    bridge.BindViewEvents(postSnap.ViewHandle, postSnap.ExplorerPid, postSnap.ExplorerTid))
                {
                    boundView = postSnap.ViewHandle;
                }
                EnterRecoveryPendingUnderLock(gen, ct, keepTakeoverIntent: false, showFallbackOverlay: !nativeVisible,
                    notifyMessage: "资源管理器重启后原生图标仍未恢复，已进入恢复等待并自动重试。");
                return;
            }

            ownedByUs = false;
            userOriginallyHidden = false;
            HideOverlayTracked();
            Transition(SessionPhase.FallbackNative, persistPreference: true, desiredTakeover: false);
            return;
        }

        reshowTimestamps.Clear();
        await AcquireUnderLockAsync(gen, ct);
    }

    private void OnExternalRestoreSignaled()
    {
        if (disposed) return;
        desiredTakeover = false;
        var (gen, _) = NextGeneration();
        _ = HandleExternalRestoreInternalAsync(gen);
    }

    internal async Task HandleExternalRestoreInternalAsync(long expectedGen)
    {
        if (disposed || IsStale(expectedGen)) return;
        desiredTakeover = false;
        bridge.UnbindViewEvents();
        boundView = 0;

        await gate.WaitAsync();
        try
        {
            if (disposed || IsStale(expectedGen)) return;
            desiredTakeover = false;
            bool hasOwnership = ownedByUs || await bridge.HasOwnedSessionAsync(CancellationToken.None);
            if (hasOwnership)
            {
                ownedByUs = true;
                bool restored = await bridge.RestoreOwnedAsync(CancellationToken.None);
                if (!restored)
                {
                    var snap = await bridge.DetectBaselineAsync(CancellationToken.None);
                    bool nativeVisible = snap.HasView && snap.IsViewVisible;
                    EnterRecoveryPendingUnderLock(expectedGen, CurrentPhaseToken(), keepTakeoverIntent: false,
                        showFallbackOverlay: !nativeVisible,
                        notifyMessage: "外部恢复请求已停止自动接管，原生图标尚未确认恢复，已进入恢复等待。");
                    return;
                }
            }
            ownedByUs = false;
            userOriginallyHidden = false;
            HideOverlayTracked();
            Transition(SessionPhase.FallbackNative, persistPreference: true, desiredTakeover: false);
            surface.Notify("已响应外部恢复指令，DeskFlow 已停止接管并退回原生桌面。");
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// P1-3: Strict wall-clock total-deadline asynchronous shutdown covering gate, HasOwnedSessionAsync,
    /// RestoreOwnedAsync, and DetectBaselineAsync — even when underlying tasks ignore CancellationToken.
    /// If RestoreOwnedAsync exceeds budget, hands gate ownership to a completion continuation so late restore
    /// cannot race subsequent CancelExitAndResumeAsync / takeover while ShutdownAsync returns promptly within budget.
    /// </summary>
    internal async Task<bool> ShutdownAsync(bool restoreNativeOnExit, TimeSpan? timeout = null)
    {
        if (disposed) return true;

        int budgetMs = (int)Math.Max(50, (timeout ?? TimeSpan.FromMilliseconds(timings.ShutdownTimeoutMs)).TotalMilliseconds);
        long deadlineMs = clockMs() + budgetMs;
        int RemainingMs() => (int)Math.Max(0, deadlineMs - clockMs());

        desiredTakeover = false;
        var (shutdownGen, _) = NextGeneration();
        bridge.UnbindViewEvents();
        boundView = 0;

        using var budgetCts = new CancellationTokenSource(budgetMs);
        bool acquired = false;
        int waitGateMs = RemainingMs();
        if (waitGateMs > 0)
        {
            try { acquired = await gate.WaitAsync(waitGateMs, budgetCts.Token); }
            catch (OperationCanceledException) { acquired = false; }
        }

        if (!acquired)
        {
            // In-flight task exceeded total budget -> do not withdraw overlay blindly; stay safe.
            if (ownedByUs)
                EnterRecoveryPendingUnderLock(shutdownGen, CurrentPhaseToken(), keepTakeoverIntent: false,
                    notifyMessage: null, showFallbackOverlay: overlayVisible, startRetries: false);
            return false;
        }

        bool releaseGateInFinally = true;
        try
        {
            if (disposed) return true;

            bool needsRestore = false;
            if (restoreNativeOnExit)
            {
                if (ownedByUs)
                {
                    needsRestore = true;
                }
                else
                {
                    var hasOwnedTask = bridge.HasOwnedSessionAsync(budgetCts.Token);
                    var (checkedDone, hasOwned) = await WaitWithinDeadlineAsync(hasOwnedTask, RemainingMs());
                    if (!checkedDone)
                    {
                        releaseGateInFinally = false;
                        EnterRecoveryPendingUnderLock(shutdownGen, CurrentPhaseToken(), keepTakeoverIntent: false,
                            notifyMessage: null, showFallbackOverlay: overlayVisible, startRetries: false);
                        _ = CompleteTimedOutStepAndReleaseGateAsync(hasOwnedTask, shutdownGen);
                        return false;
                    }
                    needsRestore = hasOwned;
                    if (hasOwned) ownedByUs = true;
                }
            }

            if (needsRestore)
            {
                int remRestore = RemainingMs();
                if (remRestore <= 0)
                {
                    EnterRecoveryPendingUnderLock(shutdownGen, CurrentPhaseToken(), keepTakeoverIntent: false,
                        notifyMessage: null, showFallbackOverlay: true, startRetries: false);
                    return false;
                }

                var restoreTask = bridge.RestoreOwnedAsync(budgetCts.Token);
                var (restoreDone, restored) = await WaitWithinDeadlineAsync(restoreTask, remRestore);

                if (!restoreDone)
                {
                    // P1-3: RestoreOwnedAsync ignored cancellation and exceeded total budget!
                    // Keep gate held in continuation so late restore NEVER races subsequent resume/takeover!
                    releaseGateInFinally = false;
                    EnterRecoveryPendingUnderLock(shutdownGen, CurrentPhaseToken(), keepTakeoverIntent: false,
                        notifyMessage: null, showFallbackOverlay: true, startRetries: false);
                    _ = CompleteTimedOutRestoreAndReleaseGateAsync(restoreTask, shutdownGen);
                    return false;
                }

                if (!restored)
                {
                    // Restore finished quickly with false -> keep overlay visible and enter RecoveryPending!
                    int remDetect = RemainingMs();
                    bool nativeVisible = false;
                    if (remDetect > 0)
                    {
                        var detectTask = bridge.DetectBaselineAsync(budgetCts.Token);
                        var (detDone, snap) = await WaitWithinDeadlineAsync(detectTask, remDetect);
                        if (detDone && snap.HasView)
                        {
                            nativeVisible = snap.IsViewVisible;
                            if (snap.ExplorerPid != 0 &&
                                bridge.BindViewEvents(snap.ViewHandle, snap.ExplorerPid, snap.ExplorerTid))
                            {
                                boundView = snap.ViewHandle;
                            }
                        }
                    }
                    EnterRecoveryPendingUnderLock(shutdownGen, CurrentPhaseToken(), keepTakeoverIntent: false,
                        notifyMessage: null, showFallbackOverlay: !nativeVisible, startRetries: false);
                    return false;
                }

                ownedByUs = false;
            }

            FinalizeDisposedState(hideOverlay: true);
            return true;
        }
        finally
        {
            if (releaseGateInFinally) gate.Release();
        }
    }

    private static async Task<(bool Completed, T Result)> WaitWithinDeadlineAsync<T>(Task<T> task, int remainingMs)
    {
        if (task.IsCompleted)
        {
            try { return (true, await task); }
            catch { return (true, default!); }
        }
        if (remainingMs <= 0) return (false, default!);

        var winner = await Task.WhenAny(task, Task.Delay(remainingMs));
        if (winner != task) return (false, default!);
        try { return (true, await task); }
        catch { return (true, default!); }
    }

    private async Task CompleteTimedOutStepAndReleaseGateAsync(Task stepTask, long shutdownGen)
    {
        try { await stepTask; }
        catch { }
        finally
        {
            if (!disposed && !IsStale(shutdownGen) && Phase == SessionPhase.RecoveryPending)
                ScheduleRecoveryPendingRetries(shutdownGen, CurrentPhaseToken());
            gate.Release();
        }
    }

    private async Task CompleteTimedOutRestoreAndReleaseGateAsync(Task<bool> restoreTask, long shutdownGen)
    {
        bool lateRestored = false;
        try { lateRestored = await restoreTask; }
        catch { lateRestored = false; }
        finally
        {
            if (lateRestored) ownedByUs = false;
            if (!disposed && !IsStale(shutdownGen))
            {
                if (lateRestored)
                {
                    userOriginallyHidden = false;
                    HideOverlayTracked();
                    Transition(SessionPhase.FallbackNative, persistPreference: false, desiredTakeover: false);
                }
                else
                {
                    ScheduleRecoveryPendingRetries(shutdownGen, CurrentPhaseToken());
                }
            }
            gate.Release();
        }
    }

    internal void ForceTeardownForWatchdog()
    {
        if (disposed) return;
        desiredTakeover = false;
        FinalizeDisposedState(hideOverlay: true);
    }

    private void FinalizeDisposedState(bool hideOverlay)
    {
        disposed = true;
        Interlocked.Increment(ref generation);
        lock (ctsLock)
        {
            try { phaseCts?.Cancel(); } catch { }
            try { lifecycleCts.Cancel(); } catch { }
        }
        bridge.NativeViewShown -= OnNativeViewShown;
        bridge.NativeViewDestroyed -= OnNativeViewDestroyed;
        bridge.ExplorerRestarted -= OnExplorerRestarted;
        bridge.ExternalRestoreSignaled -= OnExternalRestoreSignaled;
        bridge.UnbindViewEvents();
        boundView = 0;
        Phase = SessionPhase.ShuttingDown;
        if (hideOverlay) HideOverlayTracked();
        bridge.Dispose();
    }

    private void EnterFallback(string? notifyMessage)
    {
        bridge.UnbindViewEvents();
        boundView = 0;
        HideOverlayTracked();
        Transition(SessionPhase.FallbackNative, persistPreference: false, desiredTakeover: desiredTakeover);
        if (!string.IsNullOrWhiteSpace(notifyMessage)) surface.Notify(notifyMessage);
    }

    private bool ShowOverlayTracked()
    {
        try
        {
            surface.ShowOverlay();
            overlayVisible = true;
            return true;
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine(error);
            return false;
        }
    }

    private void HideOverlayTracked()
    {
        if (!overlayVisible && Phase is not (SessionPhase.ActiveManaged or SessionPhase.RecoveryPending))
        {
            surface.HideOverlay();
            return;
        }
        overlayVisible = false;
        surface.HideOverlay();
    }

    private void Transition(SessionPhase next, bool persistPreference = false, bool desiredTakeover = false)
    {
        Phase = next;
        surface.OnPhaseChanged(next, persistPreference, desiredTakeover);
    }

    private (long Gen, CancellationToken Ct) NextGeneration()
    {
        long next = Interlocked.Increment(ref generation);
        lock (ctsLock)
        {
            var old = phaseCts;
            phaseCts = CancellationTokenSource.CreateLinkedTokenSource(lifecycleCts.Token);
            try { old?.Cancel(); } catch { }
            old?.Dispose();
            return (next, phaseCts.Token);
        }
    }

    private CancellationToken CurrentPhaseToken()
    {
        lock (ctsLock)
        {
            return phaseCts?.Token ?? lifecycleCts.Token;
        }
    }

    private bool IsStale(long gen) => disposed || Volatile.Read(ref generation) != gen;

    public void Dispose() => ForceTeardownForWatchdog();
}
