using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using DeskFlow.Models;
using DeskFlow.Native;
using static DeskFlow.Native.NativeMethods;

internal static class DesktopLayerChecks
{
    private static Window Surface() => new()
    {
        ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None,
        AllowsTransparency = true, ResizeMode = ResizeMode.NoResize,
        Background = Brushes.Transparent, Width = 4, Height = 4, Left = 0, Top = 0
    };

    private static nint Handle(Window w) => new WindowInteropHelper(w).Handle;

    private static int[] Order(params nint[] handles)
    {
        int i = 0;
        int[] result = Enumerable.Repeat(-1, handles.Length).ToArray();
        EnumWindows((h, _) =>
        {
            var index = Array.IndexOf(handles, h);
            if (index >= 0) result[index] = i;
            i++;
            return true;
        }, 0);
        return result;
    }

    internal static void Run(Action<bool, string> check)
    {
        var retry = new DesktopHostAdapter.LayerRecovery();
        check(!Enumerable.Range(0, 20).Any(i => retry.ShouldRecheck(1, false, i * 24)),
            "desktop: reorder burst does not trigger a warning");
        check(!retry.ShouldRecheck(1, true, 600) && !retry.Pending,
            "desktop: successful retry cancels pending warning");
        for (int i = 0; i < 5; i++) retry.ShouldRecheck(1, false, 700 + i * 100);
        check(!retry.ShouldRecheck(2, false, 4000), "desktop: new shell starts a fresh recovery interval");
        retry.ShouldRecheck(2, false, 4500);
        retry.ShouldRecheck(2, false, 5100);
        check(retry.ShouldRecheck(2, false, 7000), "desktop: sustained failure still triggers a live check");
        // All HWNDs, including the simulated foreground and shell, belong to this test.
        var windows = Enumerable.Range(0, 5).Select(_ => Surface()).ToArray();
        try
        {
            foreach (var w in windows.Reverse()) w.Show();
            var ids = windows.Select(Handle).ToArray();
            SetWindowLongW(ids[0], GwlExStyle, GetWindowLongW(ids[0], GwlExStyle) & ~ToolWindow);
            var surfaces = ids[1..4];
            const uint flags = NoActivate | NoMove | NoSize | 0x200;
            bool corrected = true;
            for (int i = 0; i < 12; i++)
            {
                SetWindowPos(ids[4], ids[0], 0, 0, 0, 0, flags);
                var order = Order(ids);
                corrected &= order[4] > order[0] && order[1..4].All(p => p > order[4]);
                corrected &= DesktopHostAdapter.Align(ids[4], surfaces);
                order = Order(ids);
                corrected &= order[1..4].All(p => p > order[0] && p < order[4]);
            }
            check(corrected, "desktop: 12 shell-only raises restore all three layered HWNDs below apps");
            check(DesktopHostAdapter.HasUsableLayer(ids[4], surfaces),
                "desktop: recovered panes pass final visible-layer check");
            SetWindowPos(ids[4], ids[0], 0, 0, 0, 0, flags);
            check(!DesktopHostAdapter.HasUsableLayer(ids[4], surfaces),
                "desktop: shell covering visible panes is detected");
            DesktopHostAdapter.Align(ids[4], surfaces);
            check(surfaces.All(h => (GetWindowLongW(h, GwlExStyle) & TopMostStyle) == 0),
                "desktop: no topmost promotion");
            check(!DesktopHostAdapter.Align(0, surfaces), "desktop: no promotion with missing shell");
            windows[2].Hide();
            DesktopHostAdapter.Align(ids[4], [ids[1], ids[3]]);
            check(!IsWindowVisible(ids[2]), "desktop: inactive pane stays hidden");
        }
        finally { foreach (var w in windows) w.Close(); }
    }

    // Optional interactive observation. No keyboard injection or native icon manipulation.
    internal static void Observe()
    {
        Trace.Listeners.Add(new ConsoleTraceListener());
        var windows = Enumerable.Range(0, 3).Select(_ => Surface()).ToArray();
        var hosts = new List<DesktopHostAdapter>();
        try
        {
            foreach (var w in windows)
            {
                w.SourceInitialized += (_, _) => hosts.Add(new DesktopHostAdapter(w, () => Console.WriteLine("fallback")));
                w.Show();
                hosts.Last().Apply(HostMode.DesktopZOrder);
            }
            var frame = new DispatcherFrame();
            var watch = Stopwatch.StartNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            string last = "";
            timer.Tick += (_, _) =>
            {
                var order = Order([..windows.Select(Handle), GetShellWindow()]);
                var state = string.Join(",", order) + $" fg={GetForegroundWindow()} shell={GetShellWindow()} top=" +
                    string.Join(",", windows.Select(w => GetWindowLongW(Handle(w), GwlExStyle) & TopMostStyle));
                if (last != state) Console.WriteLine($"{watch.ElapsedMilliseconds} ms [test, test, test, shell] {state}");
                last = state;
                if (watch.Elapsed.TotalSeconds > 65) frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
        finally
        {
            foreach (var h in hosts) h.Dispose();
            foreach (var w in windows) w.Close();
        }
    }
}
