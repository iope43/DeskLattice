using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using DeskFlow.Native;

namespace DeskFlow.UI;

internal sealed class UnifiedMenuItemSpec
{
    internal string Title { get; init; } = "";
    internal string? IconPath { get; init; }
    internal string? TrailingText { get; init; }
    internal string? BadgeText { get; init; }
    internal bool IsSeparator { get; init; }
    internal bool IsChecked { get; init; }
    internal bool IsRadio { get; init; }
    internal bool IsEnabled { get; init; } = true;
    internal bool IsDanger { get; init; }
    internal Action? OnClick { get; init; }
    internal IReadOnlyList<UnifiedMenuItemSpec>? Children { get; init; }
    internal UIElement? CustomContent { get; init; }

    internal bool HasChildren => Children is { Count: > 0 };
    internal bool IsInteractive => !IsSeparator && CustomContent is null && IsEnabled;

    internal static UnifiedMenuItemSpec Separator() => new() { IsSeparator = true };
}

/// <summary>
/// Shared modern WPF floating popup menu used by TrayHost (and reusable anywhere in UI).
/// - 12 DIP panel radius, 8 DIP item hover, 36 DIP row height, 240 DIP base width (auto-fits long labels);
/// - 3-column layout: left vector icon/check | middle title | right shortcut/badge/chevron;
/// - Single physical-to-DIP conversion on mouse screen, full negative-coord multi-monitor & 4-edge taskbar support;
/// - Auto-flips submenus left when near right screen edge;
/// - Full keyboard navigation (Up/Down/Left/Right/Enter/Esc), click-outside dismiss, zero HWND/event leaks.
/// </summary>
internal sealed class UnifiedMenuWindow : Window
{
    private const double BaseWidth = 240;
    private const double OuterShadowMargin = 10;

    private readonly IReadOnlyList<UnifiedMenuItemSpec> items;
    private readonly UnifiedMenuWindow? parentMenu;
    private readonly Border frame;
    private readonly StackPanel listPanel;
    private readonly List<(UnifiedMenuItemSpec Spec, Border Row)> interactiveRows = [];
    private readonly DispatcherTimer submenuHoverTimer;

    private UnifiedMenuWindow? openSubmenu;
    private int openSubmenuIndex = -1;
    private int highlightedIndex = -1;
    private int pendingHoverIndex = -1;
    private int pressedIndex = -1;
    private bool isClosing;
    private bool suppressDeactivate;

    internal static int LiveWindowCount => liveCount;
    private static int liveCount;

    internal UnifiedMenuWindow(IReadOnlyList<UnifiedMenuItemSpec> items, UnifiedMenuWindow? parent = null)
    {
        this.items = items;
        parentMenu = parent;
        System.Threading.Interlocked.Increment(ref liveCount);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        Topmost = true; // Temporary while popup is open; never added to desktop Z-order group
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = TileVisuals.StageTextFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        SurfaceKit.SyncMenuResources();
        bool light = SurfaceKit.IsLight;

        listPanel = new StackPanel();
        frame = new Border
        {
            Child = new ScrollViewer
            {
                Content = listPanel, Focusable = false,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            },
            MinWidth = BaseWidth,
            MaxWidth = 380,
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = SurfaceKit.Edge,
            Background = SurfaceKit.Surface,
            Padding = new Thickness(0, 6, 0, 6),
            Margin = new Thickness(OuterShadowMargin),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 18,
                ShadowDepth = 4,
                Direction = 270,
                Opacity = light ? 0.14 : 0.34
            }
        };
        Content = frame;

        submenuHoverTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        submenuHoverTimer.Tick += (_, _) =>
        {
            submenuHoverTimer.Stop();
            if (isClosing || pendingHoverIndex < 0 || pendingHoverIndex >= interactiveRows.Count) return;
            var spec = interactiveRows[pendingHoverIndex].Spec;
            if (spec.HasChildren) OpenSubmenuAt(pendingHoverIndex, focusFirst: false);
            else CloseChildSubmenu();
        };

        BuildRows();

        PreviewKeyDown += OnMenuKeyDown;
        Deactivated += OnMenuDeactivated;
        Loaded += (_, _) =>
        {
            if (SystemParameters.ClientAreaAnimation)
            {
                frame.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(110))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
        };
    }

    internal static (double LeftDip, double TopDip) ComputeClampedPopupPosition(
        double anchorXDip, double anchorYDip,
        double menuWidthDip, double menuHeightDip,
        Rect workAreaDip,
        bool preferAbove = true)
    {
        double x = anchorXDip;
        double y = preferAbove ? anchorYDip - menuHeightDip : anchorYDip;

        if (x + menuWidthDip > workAreaDip.Right)
            x = anchorXDip - menuWidthDip;
        if (y < workAreaDip.Top)
            y = anchorYDip;
        if (y + menuHeightDip > workAreaDip.Bottom)
            y = workAreaDip.Bottom - menuHeightDip;

        x = Math.Clamp(x, workAreaDip.Left, Math.Max(workAreaDip.Left, workAreaDip.Right - menuWidthDip));
        y = Math.Clamp(y, workAreaDip.Top, Math.Max(workAreaDip.Top, workAreaDip.Bottom - menuHeightDip));
        return (x, y);
    }

    internal static (double LeftDip, double TopDip) ComputeSubmenuPosition(
        Rect parentRowDip,
        double submenuWidthDip, double submenuHeightDip,
        Rect workAreaDip, double scale = 1)
    {
        double rightX = parentRowDip.Right - (OuterShadowMargin - 2) * scale;
        double leftX = parentRowDip.Left - submenuWidthDip + (OuterShadowMargin - 2) * scale;
        double x = rightX + submenuWidthDip <= workAreaDip.Right ? rightX
            : (leftX >= workAreaDip.Left ? leftX : Math.Clamp(rightX, workAreaDip.Left, Math.Max(workAreaDip.Left, workAreaDip.Right - submenuWidthDip)));

        double y = parentRowDip.Top - (OuterShadowMargin + 6) * scale;
        if (y + submenuHeightDip > workAreaDip.Bottom)
            y = workAreaDip.Bottom - submenuHeightDip;
        y = Math.Clamp(y, workAreaDip.Top, Math.Max(workAreaDip.Top, workAreaDip.Bottom - submenuHeightDip));
        return (x, y);
    }

    internal void ShowAtScreenPixel(System.Drawing.Point screenPx)
    {
        var screen = System.Windows.Forms.Screen.FromPoint(screenPx);
        double scale = GetScreenDpiScale(screen);
        var waPx = screen.WorkingArea;
        var work = new Rect(waPx.X, waPx.Y, waPx.Width, waPx.Height);
        bool above = screenPx.Y > work.Top + work.Height / 2;
        ShowPlaced(scale, work, (w, h) => ComputeClampedPopupPosition(
            screenPx.X, screenPx.Y, w, h, work, above));
        if (ShowActivated)
        {
            Activate();
            SetForegroundWindow(new WindowInteropHelper(this).Handle);
        }
    }

    // A collapsed Window measures 0 × 0. Measure the content, then verify the
    // actual HWND on the target monitor before the fade-in (mixed DPI/rounding).
    private void ShowPlaced(double scale, Rect work, Func<double, double, (double X, double Y)> place)
    {
        frame.MaxHeight = Math.Max(1, Math.Floor((work.Height - 8) / scale) - 2 * OuterShadowMargin);
        frame.MaxWidth = Math.Clamp(Math.Floor((work.Width - 8) / scale) - 2 * OuterShadowMargin, 1, 380);
        frame.MinWidth = Math.Min(BaseWidth, frame.MaxWidth);
        frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var initial = place(Math.Ceiling(frame.DesiredSize.Width * scale),
                            Math.Ceiling(frame.DesiredSize.Height * scale));
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = initial.X / scale;
        Top = initial.Y / scale;

        void AlignToMonitor()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (isClosing || !NativeMethods.GetWindowRect(hwnd, out var r)) return;
            var (x, y) = place(r.Right - r.Left, r.Bottom - r.Top);
            if (r.Left != (int)x || r.Top != (int)y)
                NativeMethods.SetWindowPos(hwnd, 0, (int)x, (int)y, 0, 0, 0x0015); // NOSIZE | NOZORDER | NOACTIVATE
        }
        Loaded += (_, _) => AlignToMonitor();
        Show();
        AlignToMonitor();
    }

    internal void ShowAsSubmenuFor(Border parentRow, bool focusFirst)
    {
        var tl = parentRow.PointToScreen(new Point());
        var br = parentRow.PointToScreen(new Point(parentRow.ActualWidth, parentRow.ActualHeight));
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(
            (int)((tl.X + br.X) / 2), (int)((tl.Y + br.Y) / 2)));
        double scale = GetScreenDpiScale(screen);
        var area = screen.WorkingArea;
        var work = new Rect(area.X, area.Y, area.Width, area.Height);
        var row = new Rect(tl, br);
        ShowActivated = focusFirst;
        ShowPlaced(scale, work, (w, h) => ComputeSubmenuPosition(row, w, h, work, scale));
        if (focusFirst)
        {
            Activate();
            if (interactiveRows.Count > 0) SetHighlight(0);
        }
    }

    private void BuildRows()
    {
        listPanel.Children.Clear();
        interactiveRows.Clear();

        foreach (var spec in items)
        {
            if (spec.IsSeparator)
            {
                listPanel.Children.Add(new Border
                {
                    Height = 1,
                    Background = SurfaceKit.Divider,
                    Margin = new Thickness(0, 5, 0, 5)
                });
                continue;
            }

            if (spec.CustomContent is not null)
            {
                listPanel.Children.Add(spec.CustomContent);
                continue;
            }

            var grid = new Grid { VerticalAlignment = VerticalAlignment.Center };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Column 0: Check / Radio dot / Vector icon
            if (spec.IsChecked)
            {
                UIElement mark = spec.IsRadio
                    ? new Ellipse
                    {
                        Width = 6,
                        Height = 6,
                        Fill = SurfaceKit.HighlightBlue,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                    : SurfaceKit.VectorIcon("M4,12.5 L9.5,18 L20,6.5", 13.5, SurfaceKit.HighlightBlue, 2.3);
                Grid.SetColumn(mark, 0);
                grid.Children.Add(mark);
            }
            else if (!string.IsNullOrWhiteSpace(spec.IconPath))
            {
                var icon = SurfaceKit.VectorIcon(
                    spec.IconPath,
                    14.5,
                    spec.IsDanger ? SurfaceKit.ColorBrush("#FFEF5350") : SurfaceKit.Ink,
                    1.65);
                icon.Opacity = spec.IsEnabled ? 0.88 : 0.45;
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icon.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(icon, 0);
                grid.Children.Add(icon);
            }

            // Column 1: Title
            var title = new TextBlock
            {
                Text = spec.Title,
                FontFamily = TileVisuals.StageTextFont,
                FontSize = 13,
                Foreground = spec.IsDanger ? SurfaceKit.ColorBrush("#FFEF5350") : SurfaceKit.Ink,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(6, 0, 10, 0)
            };
            Grid.SetColumn(title, 1);
            grid.Children.Add(title);

            // Column 2: Shortcut / Badge / Chevron
            var rightStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!string.IsNullOrWhiteSpace(spec.BadgeText))
            {
                rightStack.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(6, 1, 6, 1),
                    Background = SurfaceKit.Over,
                    BorderBrush = SurfaceKit.Edge,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(4, 0, 0, 0),
                    Child = new TextBlock
                    {
                        Text = spec.BadgeText,
                        FontFamily = TileVisuals.StageTextFont,
                        FontSize = 11,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = SurfaceKit.Ink
                    }
                });
            }
            if (!string.IsNullOrWhiteSpace(spec.TrailingText))
            {
                rightStack.Children.Add(new TextBlock
                {
                    Text = spec.TrailingText,
                    FontFamily = TileVisuals.StageTextFont,
                    FontSize = 11.5,
                    Foreground = SurfaceKit.Muted,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0)
                });
            }
            if (spec.HasChildren)
            {
                var chev = SurfaceKit.VectorIcon("M9,5 L15.5,12 L9,19", 11.5, SurfaceKit.Muted, 1.9);
                chev.Margin = new Thickness(6, 0, 0, 0);
                rightStack.Children.Add(chev);
            }
            Grid.SetColumn(rightStack, 2);
            grid.Children.Add(rightStack);

            var row = new Border
            {
                Child = grid,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 0, 10, 0),
                Margin = new Thickness(5, 1, 5, 1),
                Background = Brushes.Transparent,
                Cursor = spec.IsEnabled ? Cursors.Hand : Cursors.Arrow,
                Opacity = spec.IsEnabled ? 1.0 : 0.38
            };

            if (spec.IsInteractive)
            {
                int rowIndex = interactiveRows.Count;
                interactiveRows.Add((spec, row));
                row.MouseEnter += (_, _) =>
                {
                    SetHighlight(rowIndex);
                    pendingHoverIndex = rowIndex;
                    submenuHoverTimer.Stop();
                    if (spec.HasChildren)
                    {
                        if (openSubmenuIndex != rowIndex) submenuHoverTimer.Start();
                    }
                    else if (openSubmenu is not null)
                    {
                        submenuHoverTimer.Start();
                    }
                };
                row.MouseLeave += (_, _) =>
                {
                    if (pressedIndex == rowIndex) pressedIndex = -1;
                    if (pendingHoverIndex == rowIndex)
                    {
                        pendingHoverIndex = -1;
                        submenuHoverTimer.Stop();
                    }
                    if (highlightedIndex == rowIndex && openSubmenuIndex != rowIndex) SetHighlight(-1);
                };
                row.MouseLeftButtonDown += (_, e) =>
                {
                    e.Handled = true;
                    pressedIndex = rowIndex;
                    row.Background = SurfaceKit.ColorBrush(SurfaceKit.IsLight ? "#1E000000" : "#26FFFFFF");
                };
                row.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    if (pressedIndex != rowIndex) return;
                    pressedIndex = -1;
                    SetHighlight(rowIndex);
                    ActivateIndex(rowIndex);
                };
            }

            listPanel.Children.Add(row);
        }
    }

    internal void SetHighlight(int index)
    {
        if (highlightedIndex >= 0 && highlightedIndex < interactiveRows.Count)
            interactiveRows[highlightedIndex].Row.Background = Brushes.Transparent;

        highlightedIndex = index;
        if (highlightedIndex >= 0 && highlightedIndex < interactiveRows.Count)
        {
            var row = interactiveRows[highlightedIndex].Row;
            row.Background = SurfaceKit.Over;
            if (IsVisible && !row.IsMouseOver) row.BringIntoView();
        }
    }

    internal bool HandleNavigationKeyForTest(Key key)
    {
        if (interactiveRows.Count == 0) return false;
        submenuHoverTimer.Stop();
        pendingHoverIndex = -1;
        if (key is Key.Down or Key.Up) CloseChildSubmenu();
        switch (key)
        {
            case Key.Down:
                SetHighlight(highlightedIndex < 0 ? 0 : (highlightedIndex + 1) % interactiveRows.Count);
                return true;
            case Key.Up:
                SetHighlight(highlightedIndex <= 0 ? interactiveRows.Count - 1 : highlightedIndex - 1);
                return true;
            case Key.Right:
                if (highlightedIndex >= 0 && interactiveRows[highlightedIndex].Spec.HasChildren)
                {
                    OpenSubmenuAt(highlightedIndex, focusFirst: true);
                    return true;
                }
                return false;
            case Key.Left:
                if (parentMenu is not null)
                {
                    CloseSelfOnly();
                    return true;
                }
                return false;
            case Key.Enter:
            case Key.Space:
                if (highlightedIndex >= 0)
                {
                    ActivateIndex(highlightedIndex);
                    return true;
                }
                return false;
            case Key.Escape:
                if (parentMenu is not null) CloseSelfOnly();
                else CloseTree();
                return true;
            default:
                return false;
        }
    }

    internal int HighlightedIndex => highlightedIndex;
    internal int InteractiveCount => interactiveRows.Count;

    private void OnMenuKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleNavigationKeyForTest(e.Key))
            e.Handled = true;
    }

    private void ActivateIndex(int index)
    {
        if (index < 0 || index >= interactiveRows.Count) return;
        var spec = interactiveRows[index].Spec;
        if (spec.HasChildren)
        {
            OpenSubmenuAt(index, focusFirst: true);
            return;
        }
        var action = spec.OnClick;
        RootMenu.CloseTree();
        action?.Invoke();
    }

    private void OpenSubmenuAt(int index, bool focusFirst)
    {
        if (index < 0 || index >= interactiveRows.Count) return;
        if (openSubmenuIndex == index && openSubmenu is not null)
        {
            if (focusFirst)
            {
                openSubmenu.Activate();
                if (openSubmenu.InteractiveCount > 0) openSubmenu.SetHighlight(0);
            }
            return;
        }

        CloseChildSubmenu();
        var (spec, row) = interactiveRows[index];
        if (!spec.HasChildren) return;

        suppressDeactivate = true;
        try
        {
            openSubmenuIndex = index;
            openSubmenu = new UnifiedMenuWindow(spec.Children!, this);
            openSubmenu.ShowAsSubmenuFor(row, focusFirst);
        }
        finally
        {
            suppressDeactivate = false;
        }
    }

    private void CloseChildSubmenu()
    {
        if (openSubmenu is null) return;
        var child = openSubmenu;
        openSubmenu = null;
        openSubmenuIndex = -1;
        child.CloseTree();
    }

    private void CloseSelfOnly()
    {
        var p = parentMenu;
        if (p is not null)
        {
            p.openSubmenu = null;
            p.openSubmenuIndex = -1;
        }
        CloseTree();
        p?.Activate();
    }

    private UnifiedMenuWindow RootMenu => parentMenu is null ? this : parentMenu.RootMenu;

    private bool ContainsFocusInChain()
    {
        var cur = RootMenu;
        while (cur is not null)
        {
            if (cur.IsActive) return true;
            cur = cur.openSubmenu;
        }
        return false;
    }

    private void OnMenuDeactivated(object? sender, EventArgs e)
    {
        if (isClosing || suppressDeactivate) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (isClosing || suppressDeactivate) return;
            if (!ContainsFocusInChain())
                RootMenu.CloseTree();
        }, DispatcherPriority.Background);
    }

    internal void CloseTree()
    {
        if (isClosing) return;
        isClosing = true;
        submenuHoverTimer.Stop();
        var child = openSubmenu;
        openSubmenu = null;
        openSubmenuIndex = -1;
        child?.CloseTree();
        try { Close(); } catch { }
    }

    protected override void OnClosed(EventArgs e)
    {
        isClosing = true;
        submenuHoverTimer.Stop();
        PreviewKeyDown -= OnMenuKeyDown;
        Deactivated -= OnMenuDeactivated;
        CloseChildSubmenu();
        System.Threading.Interlocked.Decrement(ref liveCount);
        base.OnClosed(e);
    }

    private static double GetScreenDpiScale(System.Windows.Forms.Screen screen)
    {
        try { return DeskFlow.Services.MonitorLayoutService.Describe(screen).Scale; }
        catch { return 1.0; }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);
}
