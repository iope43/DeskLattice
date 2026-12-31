using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using DeskFlow.Native;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// Independent transparent window hosting the MediaPlayerWidget so it can be positioned,
/// dragged, snapped, and toggled independently of desktop icons and category drawers.
/// </summary>
internal sealed class MediaStageWindow : Window
{
    private readonly App app;
    private readonly Action onFallback;
    private readonly Grid root = new() { Background = null };
    private readonly Grid backing = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Border frost = new()
    {
        IsHitTestVisible = false,
        Effect = new BlurEffect { Radius = 28, KernelType = KernelType.Gaussian }
    };
    private readonly Border glass = new() { CornerRadius = new(19), BorderThickness = new(1) };
    private readonly MediaPlayerWidget mediaPlayer;

    private DesktopHostAdapter? host;
    private HostMode? appliedMode;
    private nint hwnd;
    private bool closed;
    private MediaStageMetrics currentMetrics;
    private DecodedWallpaperImage? wallpaper;
    private BitmapSource? source;

    internal bool IsClosed => closed;
    internal MediaPlayerWidget MediaPlayer => mediaPlayer;

    internal MediaStageWindow(App app, Action onFallback)
    {
        this.app = app;
        this.onFallback = onFallback;
        Title = "DeskLattice Media";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = TileVisuals.StageTextFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        backing.Children.Add(frost);
        backing.Children.Add(glass);
        root.Children.Add(backing);

        mediaPlayer = new MediaPlayerWidget();
        app.EnableStageDrag(mediaPlayer, this, StageRegion.Media);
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
        mediaPlayer.ResetPositionRequested += () => app.ResetMediaPosition();
        mediaPlayer.UndoPositionRequested += () => app.UndoLastLayoutOperation();
        mediaPlayer.CanResetPositionProvider = () => !app.Document.Stage.LockPositions && app.Document.Stage.MediaPosition is not null;
        mediaPlayer.CanUndoPositionProvider = () => app.CanUndoLayout;
        root.Children.Add(mediaPlayer);

        PreviewKeyDown += (_, e) => app.HandleScopedLayoutUndoKey(e);
        Content = root;
        currentMetrics = ResponsiveLayoutEngine.Compute(1707, 1019).Media;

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

    internal void ApplyLanguage() => mediaPlayer.ApplyLanguage();

    internal void ReloadTranslationConfig(bool retrigger = false) =>
        mediaPlayer.ReloadTranslationConfig(retrigger);

    internal void ApplySettings(bool animate = false)
    {
        var s = app.Options;
        bool sidebar = app.Sidebar;
        backing.Visibility = sidebar ? Visibility.Visible : Visibility.Collapsed;
        mediaPlayer.CornerRadius = new CornerRadius(sidebar ? 19 : 15);
        if (sidebar) PaintGlass();
        mediaPlayer.ApplySettings(s.BoxOpacity, !sidebar && s.ShowBorders, animate);
        if (host is not null && appliedMode != s.HostMode)
        {
            appliedMode = s.HostMode;
            host.Apply(s.HostMode);
        }
    }

    internal void RefreshZOrder() => host?.RefreshZOrder();

    internal void Place(MediaStageMetrics metrics, MonitorLayoutService.DisplayInfo? display = null)
    {
        currentMetrics = metrics;
        bool show = metrics.Visible && metrics.Bounds.Height > 1;
        Width = Math.Max(1, metrics.Bounds.Width);
        Height = Math.Max(1, metrics.Bounds.Height);
        mediaPlayer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        mediaPlayer.Height = show ? metrics.Bounds.Height : 0;
        mediaPlayer.CornerRadius = new CornerRadius(app.Sidebar ? 19 : 15);
        backing.Visibility = app.Sidebar && show ? Visibility.Visible : Visibility.Collapsed;
        if (app.Sidebar && show)
        {
            backing.Clip = new RectangleGeometry(new Rect(0, 0, Width, Height), 19, 19);
            PaintGlass();
        }
        if (hwnd != 0 && show)
            MonitorLayoutService.PlaceStageRect(hwnd, metrics.Bounds, display);
    }

    internal void UpdateMedia(MediaSnapshot snapshot) => mediaPlayer.RenderSnapshot(snapshot);

    internal void UpdateAudio(AudioVolumeSnapshot snapshot) => mediaPlayer.UpdateAudio(snapshot);

    private void PaintGlass()
    {
        glass.BorderBrush = app.Options.ShowBorders ? new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)) : Brushes.Transparent;
        glass.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(136 + app.Options.BoxOpacity * 135, 136, 232), 15, 20, 25));
        var img = app.CurrentDecodedWallpaper;
        if (img == null) { frost.Background = null; wallpaper = null; return; }
        if (!ReferenceEquals(img, wallpaper))
        {
            wallpaper = img;
            source = BitmapSource.Create(img.PixelWidth, img.PixelHeight, 96, 96, PixelFormats.Bgra32, null, img.BgraPixels, img.PixelWidth * 4);
            source.Freeze();
        }
        var d = MonitorLayoutService.PrimaryDisplay();
        var b = currentMetrics.Bounds;
        var screen = d.Screen.Bounds;
        var work = d.Screen.WorkingArea;
        double scale = Math.Max((double)screen.Width / img.PixelWidth, (double)screen.Height / img.PixelHeight);
        double w = img.PixelWidth * scale, h = img.PixelHeight * scale;
        frost.Background = new ImageBrush(source)
        {
            Stretch = Stretch.Fill,
            Viewbox = new Rect(
                (work.Left - screen.Left + b.X * d.Scale + (w - screen.Width) / 2) / w,
                (work.Top - screen.Top + b.Y * d.Scale + (h - screen.Height) / 2) / h,
                b.Width * d.Scale / w,
                b.Height * d.Scale / h)
        };
    }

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
