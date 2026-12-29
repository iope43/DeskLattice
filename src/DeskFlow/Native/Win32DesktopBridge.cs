using System.Threading;
using System.Windows.Interop;
using System.Windows.Threading;
using DeskFlow.Services;
using static DeskFlow.Native.NativeMethods;

namespace DeskFlow.Native;

/// <summary>
/// Production Win32 implementation of INativeDesktopBridge.
/// Owns:
/// - Hidden top-level message window to receive Explorer's WM_BROADCAST TaskbarCreated;
/// - Scoped WinEvent hooks (EVENT_OBJECT_SHOW & EVENT_OBJECT_DESTROY) bound to Explorer's PID/TID, verifying BOTH hooks;
/// - Zero-polling cross-process wait handle for `--restore-native` stop signal.
/// </summary>
internal sealed class Win32DesktopBridge : INativeDesktopBridge
{
    private readonly Dispatcher dispatcher;
    private readonly HwndSource messageWindow;
    private readonly uint taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");
    private readonly WinEventProc showProc;
    private readonly WinEventProc destroyProc;
    private readonly EventWaitHandle externalRestoreEvent;
    private readonly RegisteredWaitHandle? externalRestoreWait;

    private nint boundView;
    private nint showHook;
    private nint destroyHook;
    private bool disposed;

    public event Action<nint>? NativeViewShown;
    public event Action<nint>? NativeViewDestroyed;
    public event Action? ExplorerRestarted;
    public event Action? ExternalRestoreSignaled;

    public long SystemUptimeMs => Environment.TickCount64;

    internal Win32DesktopBridge(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;

        // Top-level hidden window (ParentWindow = 0, NOT HWND_MESSAGE) so broadcast TaskbarCreated is delivered.
        var parameters = new HwndSourceParameters("DeskFlow.ShellMonitor")
        {
            ParentWindow = 0,
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP (hidden)
            ExtendedWindowStyle = ToolWindow
        };
        messageWindow = new HwndSource(parameters);
        messageWindow.AddHook(WndProc);

        showProc = OnShowEvent;
        destroyProc = OnDestroyEvent;

        externalRestoreEvent = new EventWaitHandle(false, EventResetMode.AutoReset, NativeDesktopIconController.ExternalRestoreEventName);
        externalRestoreWait = ThreadPool.RegisterWaitForSingleObject(
            externalRestoreEvent,
            (_, timedOut) =>
            {
                if (!timedOut && !disposed)
                    dispatcher.InvokeAsync(() => ExternalRestoreSignaled?.Invoke());
            },
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public Task<bool> RecoverOrphanedSessionAsync(CancellationToken ct) =>
        NativeDesktopIconController.RecoverOrphanedSessionAsync(ct);

    public Task<NativeDesktopBaseline> DetectBaselineAsync(CancellationToken ct) =>
        NativeDesktopIconController.DetectBaselineAsync(ct);

    public Task<bool> HasOwnedSessionAsync(CancellationToken ct) =>
        NativeDesktopIconController.HasOwnedSessionAsync(ct);

    public Task<TakeoverOutcome> HideNativeAsync(CancellationToken ct) =>
        NativeDesktopIconController.HideAsync(ct);

    public Task<bool> RestoreOwnedAsync(CancellationToken ct) =>
        NativeDesktopIconController.RestoreAsync(
            Environment.ProcessId,
            NativeDesktopIconController.CurrentProcessStartTicks,
            lockTimeoutMs: 2500,
            ct: ct);

    /// <summary>
    /// P1-6: Validates HWND/PID/TID and verifies BOTH EVENT_OBJECT_SHOW and EVENT_OBJECT_DESTROY hooks succeeded.
    /// Cleans up partial registrations and returns false if either hook fails.
    /// </summary>
    public bool BindViewEvents(nint viewHandle, uint explorerPid, uint explorerTid)
    {
        if (disposed || dispatcher.HasShutdownStarted) return false;
        if (dispatcher.CheckAccess())
            return BindViewEventsCore(viewHandle, explorerPid, explorerTid);
        return dispatcher.Invoke(() => BindViewEventsCore(viewHandle, explorerPid, explorerTid));
    }

    private bool BindViewEventsCore(nint viewHandle, uint explorerPid, uint explorerTid)
    {
        UnbindViewEventsCore();
        if (disposed || viewHandle == 0 || !IsWindow(viewHandle) || explorerPid == 0 || explorerTid == 0)
            return false;

        nint hShow = SetWinEventHook(
            EventObjectShow, EventObjectShow, 0, showProc,
            explorerPid, explorerTid, WinEventOutOfContext | WinEventSkipOwnProcess);
        if (hShow == 0) return false;

        nint hDestroy = SetWinEventHook(
            EventObjectDestroy, EventObjectDestroy, 0, destroyProc,
            explorerPid, explorerTid, WinEventOutOfContext | WinEventSkipOwnProcess);
        if (hDestroy == 0)
        {
            UnhookWinEvent(hShow);
            return false;
        }

        boundView = viewHandle;
        showHook = hShow;
        destroyHook = hDestroy;
        return true;
    }

    public void UnbindViewEvents()
    {
        if (dispatcher.HasShutdownStarted || dispatcher.CheckAccess())
        {
            UnbindViewEventsCore();
            return;
        }
        dispatcher.Invoke(UnbindViewEventsCore);
    }

    private void UnbindViewEventsCore()
    {
        boundView = 0;
        if (showHook != 0) { UnhookWinEvent(showHook); showHook = 0; }
        if (destroyHook != 0) { UnhookWinEvent(destroyHook); destroyHook = 0; }
    }

    private void OnShowEvent(nint hook, uint evt, nint hwnd, int obj, int child, uint thread, uint time)
    {
        if (disposed || obj != 0 || child != 0 || hwnd == 0 || hwnd != boundView) return;
        NativeViewShown?.Invoke(hwnd);
    }

    private void OnDestroyEvent(nint hook, uint evt, nint hwnd, int obj, int child, uint thread, uint time)
    {
        if (disposed || obj != 0 || child != 0 || hwnd == 0 || hwnd != boundView) return;
        NativeViewDestroyed?.Invoke(hwnd);
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (!disposed && taskbarCreatedMsg != 0 && (uint)msg == taskbarCreatedMsg)
            ExplorerRestarted?.Invoke();
        return 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        UnbindViewEvents();
        try { externalRestoreWait?.Unregister(null); } catch { }
        externalRestoreEvent.Dispose();
        messageWindow.RemoveHook(WndProc);
        messageWindow.Dispose();
    }
}
