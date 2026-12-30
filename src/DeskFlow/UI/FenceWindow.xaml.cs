using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskFlow.Native;
using DeskFlow.Services;
using CursorPosition = System.Windows.Forms.Cursor;

namespace DeskFlow.UI;

public partial class FenceWindow : Window
{
    private readonly LayoutDocument layout;
    private readonly FenceRecord fence;
    private readonly Action save;
    private DesktopHostAdapter? host;
    private HostMode? appliedMode;
    private nint hwnd;
    private (int X, int Y) edge;
    private NativeMethods.Rect original;
    private System.Drawing.Point start;
    private bool resizing, moving;
    private bool closed;
    internal bool IsClosed => closed;
    private Dictionary<string, Task<BitmapSource?>> icons = [];

    internal FenceWindow(LayoutDocument layout, FenceRecord fence, Action save, Action fallback)
    {
        this.layout = layout;
        this.fence = fence;
        this.save = save;
        InitializeComponent();
        Heading.Text = Title = I18n.CategoryTitle(fence);
        ContextMenu = BuildHeaderMenu();
        ContextMenuOpening += (_, e) =>
        {
            if (e.OriginalSource is FrameworkElement element && element.ContextMenu is not null && element != this) return;
            ContextMenu = BuildHeaderMenu();
        };
        EnableDrops();
        SizeChanged += (_, _) => DockScroll.MaxWidth = Math.Max(0, ActualWidth - 80);
        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            host = new(this, fallback, restoreBounds: Place);
            Place();
        };
        Loaded += (_, _) => { Place(); ApplySettings(); };
    }

    internal void ApplySettings()
    {
        var settings = layout.Settings;
        ContextMenu = BuildHeaderMenu();
        Frame.Background = settings.BoxOpacity <= 0.001
            ? TileVisuals.HitSurface
            : TileVisuals.PanelGlass(settings.BoxOpacity);
        Frame.BorderBrush = TileVisuals.DynamicGlassRim(settings.ShowBorders);
        Heading.Foreground = TileVisuals.DynamicPrimaryInk();
        if (host is not null && appliedMode != settings.HostMode)
        {
            appliedMode = settings.HostMode;
            host.Apply(settings.HostMode);
        }
    }

    private static class BrushesForFence
    {
        internal static readonly Brush Line = new SolidColorBrush(Color.FromArgb(78, 255, 255, 255));
        internal static readonly Brush Hover = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
    }

    internal void Place()
    {
        if (hwnd == 0) return;
        Body.Visibility = fence.Collapsed ? Visibility.Collapsed : Visibility.Visible;
        MonitorLayoutService.Place(hwnd, fence);
    }

    internal void RefreshZOrder() => host?.RefreshZOrder();

    private void HeaderDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount == 2)
        {
            fence.Collapsed = !fence.Collapsed;
            Place();
            save();
        }
        else if (e.LeftButton == MouseButtonState.Pressed && NativeMethods.GetWindowRect(hwnd, out original))
        {
            start = CursorPosition.Position;
            moving = CaptureMouse();
        }
    }

    private (int X, int Y) Hit(Point p) =>
        (p.X < 6 ? -1 : p.X >= ActualWidth - 6 ? 1 : 0,
         fence.Collapsed ? 0 : p.Y < 6 ? -1 : p.Y >= ActualHeight - 6 ? 1 : 0);

    private void StartResize(object sender, MouseButtonEventArgs e)
    {
        edge = Hit(e.GetPosition(this));
        if (edge == (0, 0) || !NativeMethods.GetWindowRect(hwnd, out original)) return;
        start = CursorPosition.Position;
        resizing = CaptureMouse();
        e.Handled = resizing;
    }

    private void MouseMoved(object sender, MouseEventArgs e)
    {
        if (moving)
        {
            var mouse = CursorPosition.Position;
            int dx = mouse.X - start.X, dy = mouse.Y - start.Y;
            int wPx = original.Right - original.Left, hPx = original.Bottom - original.Top;
            int nx = original.Left + dx, ny = original.Top + dy;
            var d = MonitorLayoutService.Describe(System.Windows.Forms.Screen.FromPoint(mouse));
            var work = d.Screen.WorkingArea;
            double dipX = (nx - work.Left) / d.Scale;
            double dipY = (ny - work.Top) / d.Scale;
            double dipW = wPx / d.Scale;
            double dipH = hPx / d.Scale;
            fence.MonitorKey = d.Key;
            if (layout.Settings.SnapAlign && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
                (dipX, dipY) = MonitorLayoutService.SnapPosition(fence, dipX, dipY, dipW, dipH, layout.Fences, d.Width, d.Height);
            else
            {
                dipX = Math.Clamp(dipX, 0, Math.Max(0, d.Width - dipW));
                dipY = Math.Clamp(dipY, 0, Math.Max(0, d.Height - dipH));
            }
            NativeMethods.SetWindowPos(hwnd, 0,
                work.Left + (int)Math.Round(dipX * d.Scale),
                work.Top + (int)Math.Round(dipY * d.Scale),
                0, 0, NativeMethods.NoActivate | NativeMethods.NoSize | NativeMethods.NoZOrder);
            return;
        }
        if (!resizing)
        {
            Cursor = Hit(e.GetPosition(this)) switch
            {
                (0, 0) => null, (0, _) => Cursors.SizeNS, (_, 0) => Cursors.SizeWE,
                (int x, int y) when x == y => Cursors.SizeNWSE, _ => Cursors.SizeNESW
            };
            return;
        }
        var cur = CursorPosition.Position;
        int rdx = cur.X - start.X, rdy = cur.Y - start.Y;
        var r = original;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        int minW = (int)(MonitorLayoutService.MinWidth * scale), minH = (int)(MonitorLayoutService.MinHeight * scale);
        if (edge.X < 0) r.Left = Math.Min(r.Left + rdx, r.Right - minW);
        if (edge.X > 0) r.Right = Math.Max(r.Right + rdx, r.Left + minW);
        if (edge.Y < 0) r.Top = Math.Min(r.Top + rdy, r.Bottom - minH);
        if (edge.Y > 0) r.Bottom = Math.Max(r.Bottom + rdy, r.Top + minH);
        NativeMethods.SetWindowPos(hwnd, 0, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top,
            NativeMethods.NoActivate | NativeMethods.NoZOrder);
    }

    private void FinishResize(object sender, MouseButtonEventArgs e)
    {
        if (resizing || moving) ReleaseMouseCapture();
        Dispatcher.InvokeAsync(() => armed = null);
    }

    private void CaptureLost(object sender, MouseEventArgs e)
    {
        if (!resizing && !moving) return;
        bool wasMoving = moving; 
        resizing = moving = false;
        MonitorLayoutService.Capture(hwnd, fence,
            wasMoving && layout.Settings.SnapAlign && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) ? layout.Fences : null);
        save();
    }

    private void ScrollDock(object sender, MouseWheelEventArgs e)
    {
        DockScroll.ScrollToHorizontalOffset(DockScroll.HorizontalOffset - Math.Sign(e.Delta) * 28);
        e.Handled = true;
    }

    internal void RenderItems(Dictionary<string, Task<BitmapSource?>> images)
    {
        icons = images;
        Heading.Text = Title = I18n.CategoryTitle(fence);
        ContextMenu = BuildHeaderMenu();
        Dock.Children.Clear();
        Tiles.Children.Clear();
        foreach (var id in fence.DockItemIds.Where(images.ContainsKey)) Dock.Children.Add(Draggable(Mini(id), id, null, true));
        foreach (var bid in fence.OrderedBundleIds)
        {
            if (!layout.Bundles.TryGetValue(bid, out var bundle)) continue;
            var companions = bundle.CompanionItemIds.Where(images.ContainsKey).ToList();
            var main = bundle.PrimaryItemId;
            if (bundle.Mode == "suite")
            {
                var members = companions.Prepend(main).Where(images.ContainsKey).ToList();
                if (members.Count > 0) Tiles.Children.Add(Draggable(Suite(bundle, members), main, bundle));
            }
            else if (images.ContainsKey(main))
            {
                var tile = bundle.Mode == "paired" ? Pair(bundle, companions) : Tile(main);
                Tiles.Children.Add(Draggable(tile, main, bundle));
            }
            else foreach (var id in companions) Tiles.Children.Add(Draggable(Tile(id), id, null, false, bundle));
        }
    }

    private Grid CreateIcon(string id, double size)
    {
        var grid = new Grid { Width = size, Height = size };
        var image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var fallback = new TextBlock { Text = "◇", FontSize = size * .7, HorizontalAlignment = HorizontalAlignment.Center };
        grid.Children.Add(fallback);
        grid.Children.Add(image);
        _ = Populate();
        return grid;

        async Task Populate()
        {
            if (await icons[id] is { } bitmap)
            {
                image.Source = bitmap;
                fallback.Visibility = Visibility.Hidden;
            }
        }
    }

    private static Border Surface(UIElement child, string tooltip)
    {
        var border = new Border { Child = child, CornerRadius = new(6), Background = Brushes.Transparent, ToolTip = tooltip };
        border.RenderTransform = new TranslateTransform();
        border.MouseEnter += (_, _) =>
        {
            border.Background = BrushesForFence.Hover;
            if (SystemParameters.ClientAreaAnimation)
                border.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(-1.5, TimeSpan.FromMilliseconds(100)));
        };
        border.MouseLeave += (_, _) =>
        {
            border.Background = Brushes.Transparent;
            border.RenderTransform.BeginAnimation(TranslateTransform.YProperty, null);
        };
        return border;
    }

    private void BindLaunch(Border target, string id)
    {
        target.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2) Desk.Launch(id);
        };
    }

    private Border Mini(string id)
    {
        var tile = Surface(CreateIcon(id, 20), layout.Items[id].DisplayName);
        tile.Padding = new(3);
        BindLaunch(tile, id);
        return tile;
    }

    private Border VerticalTile(UIElement icon, string name)
    {
        var stack = new StackPanel { Width = 78, Height = 74 };
        stack.Children.Add(new Border { Child = icon, Margin = new(0, 6, 0, 4) });
        stack.Children.Add(new TextBlock { Text = name, Style = (Style)FindResource("IconLabel"), Margin = new(3, 0, 3, 0) });
        var tile = Surface(stack, name);
        tile.SnapsToDevicePixels = true;
        tile.Margin = new(2, 3, 2, 3);
        return tile;
    }

    private Border Tile(string id)
    {
        var tile = VerticalTile(CreateIcon(id, 42), DisplayNames.Short(layout.Items[id]));
        tile.ToolTip = layout.Items[id].DisplayName;
        BindLaunch(tile, id);
        return tile;
    }

    private Border Suite(BundleRecord bundle, List<string> ids)
    {
        var grid = new UniformGrid { Rows = 2, Columns = 2, Width = 42, Height = 42 };
        foreach (var id in ids.Take(4)) grid.Children.Add(CreateIcon(id, 19));
        var tile = VerticalTile(grid, bundle.Title ?? I18n.CategoryTitle(fence));
        tile.MouseLeftButtonUp += (_, e) =>
        {
            if (armed != tile) return;
            e.Handled = true;
            new SuitePopoverWindow(Desk, bundle, tile.PointToScreen(new Point(tile.ActualWidth / 2, tile.ActualHeight))).Show();
        };
        return tile;
    }

    private Border Pair(BundleRecord bundle, List<string> companions)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(Tile(bundle.PrimaryItemId));
        panel.Children.Add(new Border { Width = 1, Background = BrushesForFence.Line, Margin = new(0, 12, 3, 12) });
        var tools = new WrapPanel { Height = Math.Clamp(companions.Count, 1, 3) * 26, Orientation = Orientation.Vertical,
            VerticalAlignment = VerticalAlignment.Center };
        foreach (var id in companions) tools.Children.Add(Draggable(Mini(id), id, null, false, bundle));
        var microScroll = new ScrollViewer { Content = tools, MaxWidth = 54, VerticalAlignment = VerticalAlignment.Center, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden };
        microScroll.PreviewMouseWheel += (_, e) =>
        {
            if (microScroll.ScrollableWidth < 1) return;
            microScroll.ScrollToHorizontalOffset(microScroll.HorizontalOffset - Math.Sign(e.Delta) * 26);
            e.Handled = true;
        };
        panel.Children.Add(microScroll);
        var launch = Surface(new TextBlock { Text = "⚡", FontSize = 15, Foreground = Brushes.Gold }, I18n.T("stage.pair_launch"));
        launch.Padding = new(2, 5, 2, 5);
        launch.Margin = new(0, 0, 3, 0);
        launch.VerticalAlignment = VerticalAlignment.Center;
        launch.Visibility = Visibility.Hidden;
        launch.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            armed = null;
            Desk.Launch(bundle.PrimaryItemId, true);
        };
        panel.Children.Add(launch);
        panel.MinWidth = 136;
        var frame = new Border
        {
            Child = panel, CornerRadius = new(11), Background = SurfaceKit.ColorBrush("#0EFFFFFF"), BorderBrush = BrushesForFence.Line,
            BorderThickness = new(1), Margin = new(2, 2, 2, 2)
        };
        frame.MouseEnter += (_, _) => { if (bundle.LaunchChain.Count > 0) launch.Visibility = Visibility.Visible; };
        frame.MouseLeave += (_, _) => launch.Visibility = Visibility.Hidden;
        return frame;
    }

    internal void Stop()
    {
        if (!closed) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        host?.Dispose();
        base.OnClosed(e);
    }
}
