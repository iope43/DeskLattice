using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using static DeskFlow.Native.NativeMethods;

namespace DeskFlow.Native;

internal sealed class DesktopHostAdapter : IDisposable
{
    [ThreadStatic] private static DesktopLayer? shared;
    private readonly DesktopLayer layer;
    private readonly HwndSource source;
    private readonly Window window;
    private readonly Action? restoreBounds;
    private readonly Action fallback;
    private readonly uint taskbar = RegisterWindowMessageW("TaskbarCreated");
    private HostMode mode;
    private bool disposed;

    internal DesktopHostAdapter(Window window, Action fallback, Action? restoreBounds = null)
    {
        this.window = window;
        this.fallback = fallback;
        this.restoreBounds = restoreBounds;
        var hwnd = new WindowInteropHelper(window).Handle;
        source = HwndSource.FromHwnd(hwnd)!;
        SetWindowLongW(hwnd, GwlExStyle, GetWindowLongW(hwnd, GwlExStyle) | ToolWindow);
        layer = shared ??= new DesktopLayer();
        layer.Hosts.Add(this);
        source.AddHook(Message);
    }

    private bool Managed => !disposed && mode == HostMode.DesktopZOrder && window.IsVisible
        && window.Visibility == Visibility.Visible && source.Handle != 0;

    internal void Apply(HostMode value)
    {
        mode = value;
        RefreshZOrder();
    }

    internal void RefreshZOrder()
    {
        if (disposed || !window.IsVisible) return;
        if (mode == HostMode.NormalNonTopmost)
            SetWindowPos(source.Handle, NotTopmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
        else
            layer.Schedule();
    }

    private void RestoreIfNeeded()
    {
        var hwnd = source.Handle;
        // Same dispatcher as the HWND. Never queue a late SW_RESTORE that could steal
        // focus or re-show a surface after the coordinator has released the desktop.
        bool hidden = IsIconic(hwnd) || !IsWindowVisible(hwnd);
        if (hidden) ShowWindow(hwnd, 4); // SW_SHOWNOACTIVATE
        if (Managed && (hidden || (GetWindowRect(hwnd, out var r) && (r.Left < -10000 || r.Top < -10000))))
            restoreBounds?.Invoke();
    }

    private nint Message(nint hwnd, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x112 && ((w & 0xfff0) == 0xf060 ||
            (mode == HostMode.DesktopZOrder && (w & 0xfff0) == 0xf020)))
        {
            handled = true;
            return 0;
        }
        if (disposed || mode != HostMode.DesktopZOrder || layer.Applying) return 0;
        if (msg == taskbar && taskbar != 0)
            layer.Schedule();
        if (msg == 0x46 && l != 0) // WM_WINDOWPOSCHANGING
        {
            var pos = Marshal.PtrToStructure<WindowPos>(l);
            if ((pos.Flags & NoZOrder) == 0)
            {
                pos.Flags |= NoZOrder | NoActivate;
                Marshal.StructureToPtr(pos, l, false);
                layer.Schedule();
            }
        }
        // Plain SWP_NOZORDER move/resize notifications are frequent during a drag.
        if (msg == 0x18 || (msg == 5 && w == 1) ||
            (msg == 0x47 && l != 0 && (Marshal.PtrToStructure<WindowPos>(l).Flags & (NoZOrder | 0xc0)) != NoZOrder))
            layer.Schedule();
        return 0;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        source.RemoveHook(Message);
        layer.Hosts.Remove(this);
        if (layer.Hosts.Count != 0) return;
        layer.Dispose();
        shared = null;
    }

    // Show Desktop can move only Progman. In that case none of our HWNDs has a
    // minimize, hide or position change to react to. Observe the desktop as a group.
    internal sealed class LayerRecovery
    {
        private nint root;
        private long since;
        private int count;
        internal bool Pending => count != 0;

        internal void Reset() => count = 0;

        // A burst of reorder events is not evidence of a sustained failure.
        internal bool ShouldRecheck(nint current, bool aligned, long now)
        {
            if (aligned || current == 0) { Reset(); return false; }
            if (root != current || !Pending)
            {
                root = current;
                since = now;
                count = 0;
            }
            return ++count >= 4 && now - since >= 3000;
        }
    }

    private sealed class DesktopLayer : IDisposable
    {
        internal readonly List<DesktopHostAdapter> Hosts = [];
        internal bool Applying { get; private set; }
        private const uint Reorder = 0x8004;
        private readonly nint desktop = GetDesktopWindow();
        private readonly WinEventProc callback;
        private readonly nint[] hooks;
        private readonly DispatcherTimer timer = new(DispatcherPriority.Input);
        private int pass;
        private readonly LayerRecovery recovery = new();
        private nint shell;
        private bool disposed;

        internal DesktopLayer()
        {
            callback = OnEvent;
            nint Hook(uint first, uint last) => SetWinEventHook(first, last, 0, callback, 0, 0, WinEventSkipOwnProcess);
            hooks = [SetWinEventHook(EventSystemForeground, EventSystemForeground, 0, callback, 0, 0, WinEventOutOfContext),
                     Hook(EventSystemMinimizeStart, EventSystemMinimizeEnd), Hook(Reorder, Reorder)];
            timer.Tick += Tick;
        }

        private void OnEvent(nint hook, uint evt, nint hwnd, int obj, int child, uint tid, uint time)
        {
            if (evt == Reorder && (child != 0 || (hwnd != desktop && hwnd != shell && hwnd != 0))) return;
            Schedule();
        }

        internal void Schedule()
        {
            if (disposed || Applying || Hosts.Count == 0) return;
            // Coalesce bursts without postponing the first check on every signal.
            pass = 0;
            if (timer.IsEnabled && timer.Interval.TotalMilliseconds <= 24) return;
            timer.Interval = TimeSpan.FromMilliseconds(24);
            timer.Start();
        }

        private void Tick(object? sender, EventArgs e)
        {
            timer.Stop();
            if (disposed || Applying) return;
            var active = Hosts.Where(h => h.Managed).ToArray();
            if (active.Length == 0) { recovery.Reset(); return; }
            Applying = true;
            bool ok;
            try
            {
                foreach (var h in active) h.RestoreIfNeeded();
                shell = ResolveDesktop();
                var handles = active.Where(h => h.Managed).Select(h => h.source.Handle).ToArray();
                ok = Align(shell, handles);
            }
            finally { Applying = false; }
            if (disposed) return;
            if (recovery.ShouldRecheck(shell, ok, Environment.TickCount64))
            {
                recovery.Reset();
                var current = Hosts.Where(h => h.Managed).ToArray();
                if (current.Length == 0) return;
                if (ResolveDesktop() != shell || !active.SequenceEqual(current))
                {
                    Schedule();
                    return;
                }
                // Tick already runs on the UI dispatcher. Do not queue stale warnings.
                var live = current.Select(h => h.source.Handle).ToArray();
                if (!HasUsableLayer(shell, live)) current[0].fallback();
                return;
            }
            // Recheck actual ordering after the shell animation, including late raises.
            // No timer remains running on an idle desktop.
            int delay = pass++ switch { 0 => 100, 1 => 240, 2 => 500, _ => 0 };
            if (delay == 0 && !recovery.Pending) return;
            timer.Interval = TimeSpan.FromMilliseconds(delay == 0 ? 550 : delay);
            timer.Start();
        }

        private static nint ResolveDesktop()
        {
            var root = GetShellWindow();
            if (root != 0 && FindWindowExW(root, 0, "SHELLDLL_DefView", null) != 0) return root;
            var view = NativeDesktopIconController.FindView();
            return view == 0 ? root : GetAncestor(view, 2); // GA_ROOT, including WorkerW
        }

        public void Dispose()
        {
            disposed = true;
            timer.Stop();
            foreach (var hook in hooks)
                if (hook != 0) UnhookWinEvent(hook);
        }
    }

    private static bool ShellInFront(nint shell)
    {
        var fg = GetForegroundWindow();
        if (fg == 0 || shell == 0) return false;
        if (fg == shell || fg == GetShellWindow()) return true;
        var cls = new StringBuilder(48);
        return GetClassNameW(fg, cls, cls.Capacity) > 0 &&
            cls.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    }

    private const uint PositionFlags = NoMove | NoSize | NoActivate | 0x200; // SWP_NOOWNERZORDER
    private static bool SetLevel(nint hwnd, nint after) =>
        SetWindowPos(hwnd, after, 0, 0, 0, 0, PositionFlags);

    // Re-read after a move. A successful SetWindowPos alone doesn't guarantee
    // placement above Explorer while Show Desktop owns the foreground.
    private static bool AboveShell(nint shell, nint[] surfaces)
    {
        int seen = 0;
        bool found = false;
        EnumWindows((h, _) =>
        {
            if (h == shell) { found = true; return false; }
            if (Array.IndexOf(surfaces, h) >= 0) seen++;
            return true;
        }, 0);
        return found && seen == surfaces.Length;
    }

    internal static bool HasUsableLayer(nint shell, nint[] surfaces) =>
        shell != 0 && surfaces.Length > 0 && surfaces.All(h => IsWindowVisible(h) && !IsIconic(h) &&
            (GetWindowLongW(h, GwlExStyle) & TopMostStyle) == 0) && AboveShell(shell, surfaces);

    internal static bool Align(nint shell, nint[] surfaces)
    {
        if (shell == 0 || surfaces.Length == 0) return false;
        nint anchor = Top;
        int inPlace = 0;
        bool found = false;
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == shell) { found = true; return false; }
            if (Array.IndexOf(surfaces, hwnd) >= 0)
            {
                if ((GetWindowLongW(hwnd, GwlExStyle) & TopMostStyle) == 0) inPlace++;
            }
            else if (IsWindowVisible(hwnd) && !IsIconic(hwnd) &&
                     (GetWindowLongW(hwnd, GwlExStyle) & (TopMostStyle | ToolWindow | 0x08000000)) == 0 &&
                     GetWindowRect(hwnd, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top &&
                     (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) != 0 || cloaked == 0))
            {
                anchor = hwnd;
                inPlace = 0;
            }
            return true;
        }, 0);
        if (!found) return false;
        if (inPlace == surfaces.Length) return true;
        bool desktopOnly = anchor == Top && ShellInFront(shell);
        foreach (var hwnd in surfaces)
        {
            if ((GetWindowLongW(hwnd, GwlExStyle) & TopMostStyle) != 0 &&
                !SetLevel(hwnd, NotTopmost)) return false;
            if (anchor != Top && (!IsWindow(anchor) || (GetWindowLongW(anchor, GwlExStyle) & TopMostStyle) != 0))
                return false;
            if (!SetLevel(hwnd, anchor))
            {
                System.Diagnostics.Trace.WriteLine($"DeskFlow Z-order {hwnd} after {anchor}: {Marshal.GetLastWin32Error()}");
                return false;
            }
            anchor = hwnd;
        }
        if (AboveShell(shell, surfaces)) return true;
        if (!desktopOnly || !ShellInFront(shell)) return false;

        // A foreground Progman can reject HWND_TOP with SWP_NOACTIVATE. Reset
        // each surface to the front of the ordinary band within this same call.
        foreach (var hwnd in surfaces)
        {
            if (!ShellInFront(shell)) return false;
            const int topmost = -1;
            if (!SetLevel(hwnd, topmost)) return false;
            if (!SetLevel(hwnd, NotTopmost))
            {
                SetWindowPos(hwnd, NotTopmost, 0, 0, 0, 0, NoMove | NoSize | NoActivate);
                return false;
            }
        }
        return AboveShell(shell, surfaces) && surfaces.All(h => (GetWindowLongW(h, GwlExStyle) & TopMostStyle) == 0);
    }
}
