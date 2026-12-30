using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskFlow.Native;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// Independent transparent window hosting the Right Stage:
///   Top:    MediaPlayerWidget (atmospheric tinted glass, compact when idle)
///   Gap:    20 DIP completely empty click-through void (P0-4!)
///   Bottom: CollapsibleCategoryPanel (2-col pills + downward-first full-width accordion drawers)
/// </summary>
internal sealed partial class RightStageWindow : Window
{
    private readonly App app;
    private readonly Action onFallback;
    private readonly Grid root = new() { Background = null }; // Strict P0-4
    private readonly RowDefinition mediaRow = new() { Height = GridLength.Auto };
    private readonly RowDefinition gapRow = new() { Height = new GridLength(20) };
    private readonly RowDefinition categoriesRow = new() { Height = new GridLength(1, GridUnitType.Star) };

    private readonly MediaPlayerWidget mediaPlayer;
    private readonly CollapsibleCategoryPanel categories;

    private DesktopHostAdapter? host;
    private HostMode? appliedMode;
    private nint hwnd;
    private bool closed;
    private RightStageMetrics currentMetrics;

    internal bool IsClosed => closed;
    internal MediaPlayerWidget MediaPlayer => mediaPlayer;
    internal CollapsibleCategoryPanel Categories => categories;

    internal RightStageWindow(App app, Action onFallback)
    {
        this.app = app;
        this.onFallback = onFallback;
        Title = "DeskLattice Right";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent; // Layered alpha=0 is OS-level click-through; root Grid & gap row remain empty (P0-4)
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = TileVisuals.StageTextFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        root.RowDefinitions.Add(mediaRow);
        root.RowDefinitions.Add(gapRow);
        root.RowDefinitions.Add(categoriesRow);

        mediaPlayer = new MediaPlayerWidget();
        app.EnableStageDrag(mediaPlayer, this, true);
        mediaPlayer.TogglePlayPauseRequested += () => _ = app.ToggleMediaPlayPauseAsync();
        mediaPlayer.PreviousRequested += () => _ = app.SkipMediaPreviousAsync();
        mediaPlayer.NextRequested += () => _ = app.SkipMediaNextAsync();
        mediaPlayer.SeekRequested += (gen, tk, pos) => _ = app.SeekMediaAsync(gen, tk, pos);
        mediaPlayer.ShuffleToggleRequested += () => _ = app.ToggleMediaShuffleAsync();
        mediaPlayer.RepeatCycleRequested += () => _ = app.CycleMediaRepeatModeAsync();
        mediaPlayer.RepeatModeSetRequested += mode => _ = app.SetMediaRepeatModeAsync(mode);
        mediaPlayer.SessionSelected += key => _ = app.SelectMediaSessionAsync(key);
        mediaPlayer.VolumeSetRequested += (vol, gen) => _ = app.SetSystemVolumeAsync(vol, gen);
        mediaPlayer.MuteSetRequested += (muted, gen) => _ = app.SetSystemMuteAsync(muted, gen);
        mediaPlayer.VolumeStepRequested += delta => _ = app.StepSystemVolumeAsync(delta);
        mediaPlayer.ResetPositionRequested += () => app.ResetRightPosition();
        mediaPlayer.UndoPositionRequested += () => app.UndoLastLayoutOperation();
        mediaPlayer.CanResetPositionProvider = () => !app.Document.Stage.LockPositions && app.Document.Stage.RightPosition is not null;
        mediaPlayer.CanUndoPositionProvider = () => app.CanUndoLayout;
        Grid.SetRow(mediaPlayer, 0);
        root.Children.Add(mediaPlayer);
        PreviewKeyDown += (_, e) => app.HandleScopedLayoutUndoKey(e);

        // Row 1 intentionally has NO child so the 20 DIP gap between player and categories is 100% click-through!

        categories = new CollapsibleCategoryPanel(app);
        categories.ExpandedCategoryChanged += nextId => app.SetExpandedCategory(nextId);
        Grid.SetRow(categories, 2);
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
        mediaPlayer.ApplyLanguage();
        ApplySidebarLanguage();
        RenderCategories(currentMetrics, app.Images);
    }

    internal void ReloadTranslationConfig(bool retrigger = false) =>
        mediaPlayer.ReloadTranslationConfig(retrigger);

    internal void ApplySettings(bool animate = false)
    {
        var s = app.Options;
        if (app.Sidebar) PaintGlass();
        mediaPlayer.ApplySettings(s.BoxOpacity, !app.Sidebar && s.ShowBorders, animate);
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
        Width = metrics.Bounds.Width;
        Height = metrics.Bounds.Height;
        SetSidebar(metrics);
        bool showMedia = metrics.MediaLocalRect.Height > 1;
        mediaPlayer.Visibility = showMedia ? Visibility.Visible : Visibility.Collapsed;
        mediaPlayer.Height = showMedia ? metrics.MediaLocalRect.Height : 0;
        gapRow.Height = new GridLength(metrics.MediaToCategoriesGap);
        if (hwnd != 0)
            MonitorLayoutService.PlaceStageRect(hwnd, metrics.Bounds, display);
    }

    internal void UpdateMedia(MediaSnapshot snapshot)
    {
        mediaPlayer.RenderSnapshot(snapshot);
    }

    internal void UpdateAudio(AudioVolumeSnapshot snapshot)
    {
        mediaPlayer.UpdateAudio(snapshot);
    }

    internal void RenderCategories(
        RightStageMetrics metrics,
        IReadOnlyDictionary<string, Task<BitmapSource?>> itemIcons)
    {
        currentMetrics = metrics;
        bool showMedia = metrics.MediaLocalRect.Height > 1;
        mediaPlayer.Visibility = showMedia ? Visibility.Visible : Visibility.Collapsed;
        mediaPlayer.Height = showMedia ? metrics.MediaLocalRect.Height : 0;
        gapRow.Height = new GridLength(metrics.MediaToCategoriesGap);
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
        mediaPlayer.Dispose();
        host?.Dispose();
        base.OnClosed(e);
    }
}
