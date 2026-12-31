using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskFlow.Native;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// Independent transparent window hosting the desktop icons / categories panel:
///   - Sidebar mode: rounded frosted-glass launcher with search bar, collapsible icons grid, and drag handle
///   - Three-column mode: CollapsibleCategoryPanel (2-col pills + downward-first full-width accordion drawers)
/// Media playback now lives in its own independent MediaStageWindow.
/// </summary>
internal sealed partial class RightStageWindow : Window
{
    private readonly App app;
    private readonly Action onFallback;
    private readonly Grid root = new() { Background = null }; // Strict P0-4
    private readonly CollapsibleCategoryPanel categories;

    private DesktopHostAdapter? host;
    private HostMode? appliedMode;
    private nint hwnd;
    private bool closed;
    private RightStageMetrics currentMetrics;

    internal bool IsClosed => closed;
    internal CollapsibleCategoryPanel Categories => categories;

    internal RightStageWindow(App app, Action onFallback)
    {
        this.app = app;
        this.onFallback = onFallback;
        Title = "DeskLattice Right";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent; // Layered alpha=0 is OS-level click-through; root Grid stays empty (P0-4)
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = TileVisuals.StageTextFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        PreviewKeyDown += (_, e) => app.HandleScopedLayoutUndoKey(e);

        categories = new CollapsibleCategoryPanel(app, this);
        categories.ExpandedCategoryChanged += nextId => app.SetExpandedCategory(nextId);
        root.Children.Add(categories);

        BuildSidebar();
        Content = root;
        currentMetrics = ResponsiveLayoutEngine.Compute(1707, 1019).Right;

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            host = new DesktopHostAdapter(this, this.onFallback, restoreBounds: () => Place(currentMetrics));
            ApplySettings();
            Place(currentMetrics);
        };
        Loaded += (_, _) =>
        {
            ApplySettings();
            Place(currentMetrics);
        };
    }

    internal void ApplyLanguage()
    {
        ApplySidebarLanguage();
        RenderCategories(currentMetrics, app.Images);
    }

    internal void ApplySettings(bool animate = false)
    {
        var s = app.Options;
        if (app.Sidebar) PaintGlass();
        categories.ApplySettings(s.BoxOpacity, s.ShowBorders);
        if (host is not null && appliedMode != s.HostMode)
        {
            appliedMode = s.HostMode;
            host.Apply(s.HostMode);
        }
    }

    internal void RefreshZOrder() => host?.RefreshZOrder();

    internal void Place(RightStageMetrics metrics, MonitorLayoutService.DisplayInfo? display = null)
    {
        currentMetrics = metrics;
        Width = Math.Max(1, metrics.Bounds.Width);
        Height = Math.Max(1, metrics.Bounds.Height);
        SetSidebar(metrics);
        if (hwnd != 0)
            MonitorLayoutService.PlaceStageRect(hwnd, metrics.Bounds, display);
    }

    internal void RenderCategories(
        RightStageMetrics metrics,
        IReadOnlyDictionary<string, Task<BitmapSource?>> itemIcons)
    {
        currentMetrics = metrics;
        categories.Render(app.Document, app.Active.Keys.ToHashSet(), itemIcons, metrics);
        if (app.Sidebar) ReloadSidebar();
    }

    internal double EstimateExpandedBodyHeight(string? expandedId, double drawerWidth) =>
        categories.EstimateExpandedBodyHeight(app.Document, app.Active.Keys.ToHashSet(), expandedId, drawerWidth);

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
