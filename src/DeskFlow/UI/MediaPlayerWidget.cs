using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using DeskFlow.Native;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// Full-featured translucent desktop media & system audio widget powered by Windows GSMTC + Core Audio.
/// Features:
/// - Seekable progress bar with P0-4 three-state scrub machine, hover time tooltip, & 800ms optimistic window;
/// - Shuffle & Repeat vector buttons with capability gating & active accent indicators;
/// - Multi-session source switcher (active & idle when paused sessions exist);
/// - Core Audio master volume slider, mute toggle, & mouse-wheel adjustment;
/// - P1-8 three-tier responsive control bar (>=370 / 260-369 / <260 DIP);
/// - P1-6 strict zero-opacity HitSurface contract & wallpaper+album-art blended backdrop.
/// </summary>
internal sealed partial class MediaPlayerWidget : Border, IDisposable
{
    internal enum ScrubState { Idle, Dragging, Committing }

    private static readonly Geometry PlayGeom = Geometry.Parse("M8,5 L19,12 L8,19 Z");
    private static readonly Geometry PauseGeom = Geometry.Parse("M7,5 H10.6 V19 H7 Z M13.4,5 H17 V19 H13.4 Z");
    private static readonly Geometry ShuffleGeom = Geometry.Parse("M4,7 H8.2 L14.8,17 H19 M16.5,14.5 L19.5,17 L16.5,19.5 M4,17 H8.2 L10.4,13.6 M12.8,10.0 L14.8,7 H19 M16.5,4.5 L19.5,7 L16.5,9.5");
    private static readonly Geometry RepeatGeom = Geometry.Parse("M4,11 V9 A3,3 0 0,1 7,6 H18.5 M16,3.6 L19,6 L16,8.4 M20,13 V15 A3,3 0 0,1 17,18 H5.5 M8,15.6 L5,18 L8,20.4");
    private static readonly Geometry VolMuteGeom = Geometry.Parse("M3,9 H7 L12,5 V19 L7,15 H3 Z M16,9 L21,15 M21,9 L16,15");
    private static readonly Geometry VolLowGeom = Geometry.Parse("M3,9 H7 L12,5 V19 L7,15 H3 Z M15.5,9.5 A3.8,3.8 0 0,1 15.5,14.5");
    private static readonly Geometry VolMidGeom = Geometry.Parse("M3,9 H7 L12,5 V19 L7,15 H3 Z M15.5,9.5 A3.8,3.8 0 0,1 15.5,14.5 M17.8,7.2 A6.8,6.8 0 0,1 17.8,16.8");
    private static readonly Geometry VolHighGeom = Geometry.Parse("M3,9 H7 L12,5 V19 L7,15 H3 Z M15.2,9.8 A3.4,3.4 0 0,1 15.2,14.2 M17.4,7.6 A6.4,6.4 0 0,1 17.4,16.4 M19.6,5.4 A9.4,9.4 0 0,1 19.6,18.6");

    private readonly Grid activeRoot = new();
    private readonly DockPanel idleRoot = new();
    private readonly TextBlock idleLabel;
    private readonly System.Windows.Shapes.Path idleNotePath;
    private readonly Border idleSourceBtn;
    private readonly Button idleMuteBtn;
    private readonly System.Windows.Shapes.Path idleVolumePath;

    private readonly Border sourceBtn;
    private readonly System.Windows.Shapes.Path wavePath;
    private readonly TextBlock sourceText;
    private readonly TextBlock sourceChevron;
    private readonly MarqueeHost titleClipHost;
    private readonly TextBlock titleText;
    private readonly TranslateTransform titleScrollShift = new();
    private readonly MarqueeHost artistClipHost;
    private readonly TextBlock artistText;
    private readonly TranslateTransform artistScrollShift = new();
    private AnimationClock? titleMarqueeClock;
    private AnimationClock? artistMarqueeClock;
    private bool lyricMarqueePaused;
    private double lastTitleViewportW;
    private double lastArtistViewportW;
    private int lyricScrollGen;
    private double currentLineDurationMs = 5000;
    private readonly Image coverImage;
    private readonly Border coverFallback;
    private readonly Border coverFrame;

    private readonly StackPanel progressArea = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly Border progressHitArea;
    private readonly Grid progressTrackHost;
    private readonly Border progressTrack;
    private readonly Border progressFill;
    private readonly Ellipse progressThumb;
    private readonly TranslateTransform progressThumbShift = new();
    private readonly TextBlock elapsedText;
    private readonly TextBlock durationText;

    private readonly Grid controlsBar;
    private readonly StackPanel centerGroup;
    private readonly StackPanel rightGroup;
    private readonly Button shuffleBtn;
    private readonly Button moreBtn;
    private readonly System.Windows.Shapes.Path morePath;
    private readonly System.Windows.Shapes.Path shufflePath;
    private readonly Ellipse shuffleDot;
    private readonly Button prevBtn;
    private readonly System.Windows.Shapes.Path prevPath;
    private readonly Button playPauseBtn;
    private readonly System.Windows.Shapes.Path playPauseIcon;
    private readonly Button nextBtn;
    private readonly System.Windows.Shapes.Path nextPath;
    private readonly Button repeatBtn;
    private readonly System.Windows.Shapes.Path repeatPath;
    private readonly TextBlock repeatOneBadge;
    private readonly Ellipse repeatDot;
    private readonly StackPanel volumeGroup;
    private readonly Button muteBtn;
    private readonly System.Windows.Shapes.Path volumePath;
    private readonly Border volumeHitArea;
    private readonly Border volumeTrack;
    private readonly Border volumeFill;

    private readonly DispatcherTimer progressTimer;
    private readonly bool timerEnabled;

    private MediaSnapshot snapshot = MediaSnapshot.Empty;
    private AudioVolumeSnapshot audioSnapshot = AudioVolumeSnapshot.Unavailable;
    private double boxOpacity = 0.08;
    private bool showBorders = true;

    // P0-4 Scrubbing state machine & 800ms optimistic seek protection window
    private ScrubState scrubState = ScrubState.Idle;
    private double scrubRatio;
    private long scrubSessionGen;
    private string scrubSessionKey = "";
    private string scrubTrackKey = "";
    private TimeSpan? optimisticSeekPos;
    private string optimisticSessionKey = "";
    private string optimisticTrackKey = "";
    private DateTime optimisticUntilUtc;

    // Volume slider drag state machine (40ms throttle + final value & device-generation integrity)
    private bool isDraggingVolume;
    private bool committingVolume;
    private long volumeDragGeneration;
    private long lastVolumeCommitTick;
    private float pendingVolumeScalar;

    internal event Action? TogglePlayPauseRequested;
    internal event Action? PreviousRequested;
    internal event Action? NextRequested;
    internal event Action<long, string, TimeSpan>? SeekRequested;
    internal event Action? ShuffleToggleRequested;
    internal event Action? RepeatCycleRequested;
    internal event Action<MediaRepeatMode>? RepeatModeSetRequested;
    internal event Action<string?>? SessionSelected;
    internal event Action<float, long>? VolumeSetRequested;
    internal event Action<bool, long>? MuteSetRequested;
    internal event Action<float>? VolumeStepRequested;
    internal event Action? ResetPositionRequested;
    internal event Action? UndoPositionRequested;
    internal Func<bool>? CanResetPositionProvider { get; set; }
    internal Func<bool>? CanUndoPositionProvider { get; set; }

    internal bool IsMediaActive => snapshot.HasSession;
    internal ScrubState CurrentScrubState => scrubState;
    internal bool IsVolumeDragging => isDraggingVolume;
    internal FrameworkElement ControlsBarElement => controlsBar;
    internal FrameworkElement ProgressHitSurface => progressHitArea;
    internal FrameworkElement VolumeHitSurface => volumeHitArea;

    internal MediaPlayerWidget(bool startTimer = true)
    {
        CornerRadius = new CornerRadius(15);
        BorderThickness = new Thickness(1);
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;

        // --- Compact Idle View ---
        idleRoot.Margin = new Thickness(14, 0, 12, 0);
        idleRoot.VerticalAlignment = VerticalAlignment.Center;

        var idleRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(idleRight, Dock.Right);

        idleSourceBtn = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(0, 0, 6, 0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Visibility = Visibility.Collapsed,
            ToolTip = I18n.T("media.source_tip"),
            Child = new TextBlock
            {
                Text = I18n.T("media.source_chip"),
                FontFamily = TileVisuals.StageTextFont,
                FontSize = 11.5,
                Foreground = TileVisuals.DynamicSecondaryInk(),
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        idleSourceBtn.MouseEnter += (_, _) => idleSourceBtn.Background = TileVisuals.DynamicHoverBg();
        idleSourceBtn.MouseLeave += (_, _) => idleSourceBtn.Background = Brushes.Transparent;
        idleSourceBtn.MouseLeftButtonDown += (_, e) => { e.Handled = true; OpenSessionSwitcher(idleSourceBtn); };
        idleRight.Children.Add(idleSourceBtn);

        idleVolumePath = CreateStrokePath(VolMidGeom, 1.7);
        idleMuteBtn = CreateTransportButton(WrapVector(idleVolumePath, 14), I18n.T("media.volume_tip_short"), 26, false, ToggleMuteFromUi);
        idleMuteBtn.Visibility = Visibility.Collapsed;
        idleMuteBtn.PreviewMouseWheel += OnVolumeWheel;
        idleRight.Children.Add(idleMuteBtn);
        idleRoot.Children.Add(idleRight);

        idleNotePath = CreateFillPath("M12,3 V14.55 A3.5,3.5 0 1,0 14,17.7 V7 H19 V3 Z");
        var idleIcon = WrapVector(idleNotePath, 16);
        idleIcon.Margin = new Thickness(0, 0, 10, 0);
        DockPanel.SetDock(idleIcon, Dock.Left);
        idleRoot.Children.Add(idleIcon);

        idleLabel = new TextBlock
        {
            Text = I18n.T("media.idle"),
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        idleRoot.Children.Add(idleLabel);

        // --- Active Playback View ---
        activeRoot.Margin = new Thickness(16, 8, 16, 6);
        activeRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        activeRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Progress bar + timestamps
        activeRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Responsive transport + volume bar

        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });

        var infoStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };

        // DockPanel ensures wave icon & chevron are NEVER clipped when source app name is long
        var sourceRow = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center };
        wavePath = CreateStrokePath("M4,10 V14 M8,6 V18 M12,4 V20 M16,7 V17 M20,10 V14", 1.9);
        var waveIcon = WrapVector(wavePath, 12.5);
        waveIcon.Margin = new Thickness(0, 0, 5, 0);
        DockPanel.SetDock(waveIcon, Dock.Left);

        sourceChevron = new TextBlock
        {
            Text = "⌄",
            FontSize = 11,
            Margin = new Thickness(4, -1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        DockPanel.SetDock(sourceChevron, Dock.Right);

        sourceText = new TextBlock
        {
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 11.5,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        sourceRow.Children.Add(waveIcon);
        sourceRow.Children.Add(sourceChevron);
        sourceRow.Children.Add(sourceText);

        sourceBtn = new Border
        {
            Child = sourceRow,
            Height = 20,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(3, 1, 5, 1),
            Margin = new Thickness(-3, 0, 0, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent
        };
        sourceBtn.MouseEnter += (_, _) => { if (snapshot.Sessions.Count > 1) sourceBtn.Background = TileVisuals.DynamicHoverBg(); };
        sourceBtn.MouseLeave += (_, _) => sourceBtn.Background = Brushes.Transparent;
        sourceBtn.MouseLeftButtonDown += (_, e) =>
        {
            if (snapshot.Sessions.Count <= 1) return;
            e.Handled = true; // Never trigger EnableStageDrag
            OpenSessionSwitcher(sourceBtn);
        };
        infoStack.Children.Add(sourceBtn);

        titleText = new TextBlock
        {
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 17.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            RenderTransform = titleScrollShift
        };
        titleClipHost = new MarqueeHost
        {
            Height = 25,
            ClipToBounds = true,
            Background = Brushes.Transparent,
            Children = { titleText }
        };
        titleClipHost.MouseEnter += (_, _) => { if (!showingLyric) StartTitleMarqueeIfOverflow(); };
        titleClipHost.MouseLeave += (_, _) => { if (!showingLyric) ResetTitleMarquee(); };
        titleClipHost.SizeChanged += OnTitleViewportSizeChanged;
        infoStack.Children.Add(titleClipHost);

        artistText = new TextBlock
        {
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            RenderTransform = artistScrollShift
        };
        artistClipHost = new MarqueeHost
        {
            Height = 19,
            ClipToBounds = true,
            Background = Brushes.Transparent,
            Margin = new Thickness(0, 2, 0, 0),
            Children = { artistText }
        };
        artistClipHost.SizeChanged += OnArtistViewportSizeChanged;
        infoStack.Children.Add(artistClipHost);
        Grid.SetColumn(infoStack, 0);
        topGrid.Children.Add(infoStack);

        // Album Cover (fixed 74x74 slot prevents horizontal/vertical shift when art loads)
        coverImage = new Image { Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapScalingMode(coverImage, BitmapScalingMode.HighQuality);

        coverFallback = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255)),
            Child = WrapVector(CreateFillPath("M12,3 V14.55 A3.5,3.5 0 1,0 14,17.7 V7 H19 V3 Z",
                new SolidColorBrush(Color.FromArgb(190, 255, 255, 255))), 28)
        };

        var coverClipGrid = new Grid
        {
            Width = 74,
            Height = 74,
            Clip = new RectangleGeometry(new Rect(0, 0, 74, 74), 11, 11)
        };
        coverClipGrid.Children.Add(coverFallback);
        coverClipGrid.Children.Add(coverImage);

        coverFrame = new Border
        {
            Width = 74,
            Height = 74,
            CornerRadius = new CornerRadius(11),
            BorderBrush = new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = coverClipGrid,
            VerticalAlignment = VerticalAlignment.Center,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 10,
                ShadowDepth = 2,
                Direction = 270,
                Opacity = 0.28
            }
        };
        var coverBox = new Viewbox
        {
            Width = 74,
            Height = 74,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = coverFrame,
            StretchDirection = StretchDirection.DownOnly
        };
        Grid.SetColumn(coverBox, 1);
        topGrid.Children.Add(coverBox);

        Grid.SetRow(topGrid, 0);
        activeRoot.Children.Add(topGrid);

        // --- Interactive Seekable Progress Bar (P0-4) ---
        progressFill = new Border
        {
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0
        };

        progressTrack = new Border
        {
            Height = 3,
            CornerRadius = new CornerRadius(1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = progressFill
        };

        progressThumb = new Ellipse
        {
            Width = 10,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Hidden,
            IsHitTestVisible = false,
            RenderTransform = progressThumbShift
        };

        progressTrackHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
        progressTrackHost.Children.Add(progressTrack);
        progressTrackHost.Children.Add(progressThumb);

        progressHitArea = new Border
        {
            Height = 12,
            Background = TileVisuals.HitSurface,
            Child = progressTrackHost
        };
        progressHitArea.MouseEnter += OnProgressMouseEnter;
        progressHitArea.MouseLeave += OnProgressMouseLeave;
        progressHitArea.MouseLeftButtonDown += OnProgressMouseDown;
        progressHitArea.MouseMove += OnProgressMouseMove;
        progressHitArea.MouseLeftButtonUp += OnProgressMouseUp;
        progressHitArea.LostMouseCapture += OnProgressLostCapture;
        progressTrack.SizeChanged += OnProgressTrackSizeChanged;
        progressArea.Children.Add(progressHitArea);

        var timeRow = new DockPanel { Margin = new Thickness(0, 1, 0, 0) };
        elapsedText = CreateTimeLabel("00:00");
        durationText = CreateTimeLabel("00:00");
        DockPanel.SetDock(durationText, Dock.Right);
        timeRow.Children.Add(durationText);
        timeRow.Children.Add(elapsedText);
        progressArea.Children.Add(timeRow);

        Grid.SetRow(progressArea, 1);
        activeRoot.Children.Add(progressArea);

        // --- P1-8 Three-Tier Responsive Transport & Volume Bar ---
        controlsBar = new Grid { Margin = new Thickness(0, 2, 0, 0), Height = 32 };
        controlsBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        controlsBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        controlsBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Left slot: Shuffle (or compact More button when narrow)
        shufflePath = CreateStrokePath(ShuffleGeom, 1.8);
        shuffleDot = CreateActiveDot();
        shuffleBtn = CreateTransportButton(WrapWithDot(WrapVector(shufflePath, 13.5), shuffleDot), I18n.T("media.shuffle"), 28, false,
            () => ShuffleToggleRequested?.Invoke());
        shuffleBtn.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(shuffleBtn, 0);
        controlsBar.Children.Add(shuffleBtn);

        morePath = CreateFillPath("M5,12 A1.8,1.8 0 1,0 8.6,12 A1.8,1.8 0 1,0 5,12 Z M10.2,12 A1.8,1.8 0 1,0 13.8,12 A1.8,1.8 0 1,0 10.2,12 Z M15.4,12 A1.8,1.8 0 1,0 19,12 A1.8,1.8 0 1,0 15.4,12 Z");
        moreBtn = CreateTransportButton(WrapVector(morePath, 14), I18n.T("media.more_options"), 24, false, () =>
        {
            var menu = BuildContextMenu();
            menu.PlacementTarget = moreBtn;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        });
        moreBtn.HorizontalAlignment = HorizontalAlignment.Left;
        moreBtn.Visibility = Visibility.Collapsed;
        Grid.SetColumn(moreBtn, 0);
        controlsBar.Children.Add(moreBtn);

        // Center slot: Prev / Play-Pause / Next
        centerGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        prevPath = CreateFillPath("M6,5 H8 V19 H6 Z M9.5,12 L18,6 V18 Z");
        prevBtn = CreateTransportButton(WrapVector(prevPath, 13.5), I18n.T("media.prev"), 28, false, () => PreviousRequested?.Invoke());

        playPauseIcon = new System.Windows.Shapes.Path
        {
            Stretch = Stretch.Uniform,
            Width = 14,
            Height = 14,
            Data = PlayGeom
        };
        playPauseBtn = CreateTransportButton(playPauseIcon, I18n.T("media.play_pause"), 32, true,
            () => TogglePlayPauseRequested?.Invoke());
        playPauseBtn.Margin = new Thickness(8, 0, 8, 0);

        nextPath = CreateFillPath("M16,5 H18 V19 H16 Z M6,6 L14.5,12 L6,18 Z");
        nextBtn = CreateTransportButton(WrapVector(nextPath, 13.5), I18n.T("media.next"), 28, false, () => NextRequested?.Invoke());

        centerGroup.Children.Add(prevBtn);
        centerGroup.Children.Add(playPauseBtn);
        centerGroup.Children.Add(nextBtn);
        Grid.SetColumn(centerGroup, 1);
        controlsBar.Children.Add(centerGroup);

        // Right slot: Repeat + Volume (Mute + collapsible inline track)
        rightGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        repeatPath = CreateStrokePath(RepeatGeom, 1.8);
        repeatOneBadge = new TextBlock
        {
            Text = "1",
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 7.5,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        var repeatVisual = new Grid { Width = 14, Height = 14 };
        repeatVisual.Children.Add(WrapVector(repeatPath, 14));
        repeatVisual.Children.Add(repeatOneBadge);
        repeatDot = CreateActiveDot();
        repeatBtn = CreateTransportButton(WrapWithDot(repeatVisual, repeatDot), I18n.T("media.repeat"), 28, false,
            () => RepeatCycleRequested?.Invoke());
        rightGroup.Children.Add(repeatBtn);

        volumeGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            Visibility = Visibility.Collapsed
        };
        volumeGroup.PreviewMouseWheel += OnVolumeWheel;

        volumePath = CreateStrokePath(VolMidGeom, 1.7);
        muteBtn = CreateTransportButton(WrapVector(volumePath, 14), I18n.T("media.volume_tip_short"), 26, false, ToggleMuteFromUi);
        volumeGroup.Children.Add(muteBtn);

        volumeFill = new Border
        {
            CornerRadius = new CornerRadius(1.5),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0
        };
        volumeTrack = new Border
        {
            Height = 3,
            Width = 62,
            CornerRadius = new CornerRadius(1.5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = volumeFill
        };
        volumeHitArea = new Border
        {
            Height = 14,
            Margin = new Thickness(3, 0, 0, 0),
            Background = TileVisuals.HitSurface,
            Cursor = Cursors.Hand,
            Child = volumeTrack
        };
        volumeHitArea.MouseEnter += (_, _) => { volumeTrack.Height = 5; volumeTrack.CornerRadius = new CornerRadius(2.5); volumeFill.CornerRadius = new CornerRadius(2.5); };
        volumeHitArea.MouseLeave += (_, _) => { if (!isDraggingVolume) { volumeTrack.Height = 3; volumeTrack.CornerRadius = new CornerRadius(1.5); volumeFill.CornerRadius = new CornerRadius(1.5); } };
        volumeHitArea.MouseLeftButtonDown += OnVolumeMouseDown;
        volumeHitArea.MouseMove += OnVolumeMouseMove;
        volumeHitArea.MouseLeftButtonUp += OnVolumeMouseUp;
        volumeHitArea.LostMouseCapture += (_, _) =>
        {
            if (isDraggingVolume && !committingVolume)
                CancelVolumeDrag(releaseCapture: false);
            volumeTrack.Height = 3;
            volumeTrack.CornerRadius = new CornerRadius(1.5);
            volumeFill.CornerRadius = new CornerRadius(1.5);
        };
        volumeGroup.Children.Add(volumeHitArea);

        rightGroup.Children.Add(volumeGroup);
        Grid.SetColumn(rightGroup, 2);
        controlsBar.Children.Add(rightGroup);

        Grid.SetRow(controlsBar, 2);
        activeRoot.Children.Add(controlsBar);

        progressTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        progressTimer.Tick += (_, _) =>
        {
            if (scrubState == ScrubState.Idle) UpdateProgressVisual(DateTime.UtcNow);
        };
        timerEnabled = startTimer;
        IsVisibleChanged += OnVisibilityChanged;
        ContextMenuOpening += (_, _) => ContextMenu = BuildContextMenu();
        ContextMenu = BuildContextMenu();

        RenderSnapshot(MediaSnapshot.Empty);
        UpdateAudio(AudioVolumeSnapshot.Unavailable);
    }

    internal void ApplyLanguage()
    {
        idleLabel.Text = I18n.T("media.idle");
        idleSourceBtn.ToolTip = I18n.T("media.source_tip");
        if (idleSourceBtn.Child is TextBlock tb) tb.Text = I18n.T("media.source_chip");
        prevBtn.ToolTip = I18n.T("media.prev");
        nextBtn.ToolTip = I18n.T("media.next");
        moreBtn.ToolTip = I18n.T("media.more_options");
        UpdateAudio(audioSnapshot);
        var currentSnap = snapshot;
        if (currentSnap.HasSession)
        {
            bool multiSession = currentSnap.Sessions.Count > 1;
            sourceBtn.ToolTip = multiSession
                ? I18n.F("media.source_multi_tip", currentSnap.SourceDisplayName, currentSnap.Sessions.Count)
                : currentSnap.SourceDisplayName;
        }
        // If target language is set to Follow App Language, refresh translation cache/language immediately
        if (I18n.NormalizeExactCode(GetTranslationConfig().TargetLanguage) is null && snapshot.HasSession && OnlineLyrics.IsSupportedPlayer(snapshot))
            ReloadTranslationConfig(retrigger: true);
    }

    internal void ApplySettings(double opacity, bool borders, bool animate = false)
    {
        boxOpacity = opacity;
        showBorders = borders;
        UpdateBackdrop(animate);
        ApplyForegroundPalette();
    }

    internal void UpdateAudio(AudioVolumeSnapshot next)
    {
        // Cancel an active volume drag cleanly if the audio device hot-swapped or vanished!
        if (isDraggingVolume && (!next.IsAvailable || next.DeviceGeneration != volumeDragGeneration))
            CancelVolumeDrag(releaseCapture: true);

        audioSnapshot = next;
        bool avail = next.IsAvailable;
        volumeGroup.Visibility = avail ? Visibility.Visible : Visibility.Collapsed;
        idleMuteBtn.Visibility = avail ? Visibility.Visible : Visibility.Collapsed;
        if (!avail) return;

        var geom = next.IsMuted || next.VolumeScalar <= 0.005f
            ? VolMuteGeom
            : next.VolumeScalar < 0.34f ? VolLowGeom
            : next.VolumeScalar < 0.68f ? VolMidGeom : VolHighGeom;
        volumePath.Data = geom;
        idleVolumePath.Data = geom;

        int pct = (int)Math.Round(next.VolumeScalar * 100);
        string tip = next.IsMuted ? I18n.F("media.volume_muted_tip", pct) : I18n.F("media.volume_tip", pct);
        muteBtn.ToolTip = tip;
        idleMuteBtn.ToolTip = tip;
        volumeHitArea.ToolTip = tip;

        if (!isDraggingVolume)
            volumeFill.Width = Math.Round(volumeTrack.Width * (next.IsMuted ? 0.0 : next.VolumeScalar));
        InvalidateMeasure();
    }

    internal void RenderSnapshot(MediaSnapshot next)
    {
        // P0-4: Abort active drag cleanly if track, session, or seekability changed!
        if (scrubState == ScrubState.Dragging &&
            (!next.HasSession ||
             !string.Equals(next.ActiveSessionKey, scrubSessionKey, StringComparison.Ordinal) ||
             !string.Equals(next.TrackKey, scrubTrackKey, StringComparison.Ordinal) ||
             !next.EffectiveCapabilities.CanSeek))
        {
            CancelScrub(releaseCapture: true);
        }

        // Clear optimistic seek window if track or session changed
        if (optimisticSeekPos.HasValue &&
            (!next.HasSession ||
             !string.Equals(next.ActiveSessionKey, optimisticSessionKey, StringComparison.Ordinal) ||
             !string.Equals(next.TrackKey, optimisticTrackKey, StringComparison.Ordinal)))
        {
            optimisticSeekPos = null;
        }

        if (Child is not null && snapshot == next) return;
        bool recolor = Child is null || snapshot.HasSession != next.HasSession ||
                       snapshot.DominantTint != next.DominantTint ||
                       (snapshot.AlbumArt is null) != (next.AlbumArt is null);
        bool trackChanged = snapshot.TrackKey != next.TrackKey || snapshot.HasSession != next.HasSession;
        bool wasPlaying = snapshot.PlaybackState == MediaPlaybackState.Playing;
        snapshot = next;
        SyncLocalClockOnSnapshot(next, trackChanged, wasPlaying, DateTime.UtcNow);
        if (trackChanged)
        {
            offsetMs = 0;
            showingLyric = false;
            displayedIndex = -2;
            StopAllMarquees();
            titleText.FontSize = 17.5;
            artistText.ToolTip = null;
            LoadLyrics();
        }
        if (recolor) UpdateBackdrop(animate: true);
        ApplyForegroundPalette();
        SyncProgressTimer();

        if (!next.HasSession)
        {
            showingLyric = false;
            displayedIndex = -2;
            StopAllMarquees();
            Child = idleRoot;
            coverImage.Source = null;
            // P0-3: Show session switcher even in idle when paused sessions exist!
            idleSourceBtn.Visibility = next.Sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        Child = activeRoot;
        bool multiSession = next.Sessions.Count > 1;
        sourceChevron.Visibility = multiSession ? Visibility.Visible : Visibility.Collapsed;
        sourceBtn.Cursor = multiSession ? Cursors.Hand : Cursors.Arrow;
        sourceBtn.ToolTip = multiSession
            ? I18n.F("media.source_multi_tip", next.SourceDisplayName, next.Sessions.Count)
            : next.SourceDisplayName;

        if (!showingLyric)
        {
            sourceText.Text = next.SourceDisplayName;
            titleText.FontSize = 17.5;
            if (!string.Equals(titleText.Text, next.Title, StringComparison.Ordinal))
                ResetTitleMarquee();
            titleText.Text = next.Title;
            titleText.ToolTip = next.Title;
            artistText.Text = string.IsNullOrWhiteSpace(next.Artist) ? next.AlbumTitle : next.Artist;
            artistText.ToolTip = artistText.Text;
            artistText.Visibility = string.IsNullOrWhiteSpace(artistText.Text) ? Visibility.Hidden : Visibility.Visible;
            artistClipHost.Visibility = Visibility.Visible;
        }
        else
        {
            sourceText.Text = next.Title;
            bool nowPlaying = next.PlaybackState == MediaPlaybackState.Playing;
            if (wasPlaying != nowPlaying)
                SyncLyricMarqueePlayback(nowPlaying);
        }

        if (next.AlbumArt is not null)
        {
            bool changedCover = !ReferenceEquals(coverImage.Source, next.AlbumArt);
            coverImage.Source = next.AlbumArt;
            coverImage.Visibility = Visibility.Visible;
            coverFallback.Visibility = Visibility.Hidden;
            if (changedCover && IsLoaded && SystemParameters.ClientAreaAnimation)
            {
                coverImage.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0.18, 1.0, TimeSpan.FromMilliseconds(180))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else
            {
                coverImage.BeginAnimation(OpacityProperty, null);
                coverImage.Opacity = 1.0;
            }
        }
        else
        {
            coverImage.BeginAnimation(OpacityProperty, null);
            coverImage.Source = null;
            coverImage.Visibility = Visibility.Hidden;
            coverFallback.Visibility = Visibility.Visible;
        }

        var caps = next.EffectiveCapabilities;
        bool isPlaying = next.PlaybackState == MediaPlaybackState.Playing;
        playPauseIcon.Data = isPlaying ? PauseGeom : PlayGeom;
        bool canPlayToggle = caps.CanPlay || caps.CanPause || caps.CanTogglePlayPause;
        playPauseBtn.IsEnabled = canPlayToggle;
        playPauseBtn.Opacity = canPlayToggle ? 1.0 : 0.35;
        ToolTipService.SetShowOnDisabled(playPauseBtn, true);
        playPauseBtn.ToolTip = canPlayToggle
            ? (isPlaying ? I18n.T("media.pause") : I18n.T("media.play"))
            : (next.ActiveSessionKey.StartsWith("local:cloudmusic", StringComparison.OrdinalIgnoreCase)
                ? I18n.T("media.local_netease_tip")
                : next.ActiveSessionKey.StartsWith("local:", StringComparison.OrdinalIgnoreCase)
                    ? I18n.T("media.local_readonly_tip")
                    : I18n.T("media.play_unsupported"));

        prevBtn.IsEnabled = caps.CanPrevious;
        prevBtn.Opacity = caps.CanPrevious ? 1.0 : 0.32;
        nextBtn.IsEnabled = caps.CanNext;
        nextBtn.Opacity = caps.CanNext ? 1.0 : 0.32;

        bool shuffleOn = next.IsShuffleActive == true;
        shuffleBtn.IsEnabled = caps.CanShuffle;
        shuffleBtn.Opacity = caps.CanShuffle ? (shuffleOn ? 1.0 : 0.72) : 0.30;
        shuffleDot.Visibility = caps.CanShuffle && shuffleOn ? Visibility.Visible : Visibility.Collapsed;
        shuffleBtn.ToolTip = !caps.CanShuffle
            ? I18n.T("media.shuffle_unsupported")
            : (shuffleOn ? I18n.T("media.shuffle_on") : I18n.T("media.shuffle_off"));

        var repMode = next.RepeatMode ?? MediaRepeatMode.None;
        bool repeatOn = repMode != MediaRepeatMode.None;
        repeatBtn.IsEnabled = caps.CanRepeat;
        repeatBtn.Opacity = caps.CanRepeat ? (repeatOn ? 1.0 : 0.72) : 0.30;
        repeatDot.Visibility = caps.CanRepeat && repeatOn ? Visibility.Visible : Visibility.Collapsed;
        repeatOneBadge.Visibility = caps.CanRepeat && repMode == MediaRepeatMode.Track ? Visibility.Visible : Visibility.Collapsed;
        repeatBtn.ToolTip = !caps.CanRepeat
            ? I18n.T("media.repeat_unsupported")
            : repMode switch
            {
                MediaRepeatMode.List => I18n.T("media.repeat_tip_list"),
                MediaRepeatMode.Track => I18n.T("media.repeat_tip_track"),
                _ => I18n.T("media.repeat_tip_off")
            };

        bool seekable = caps.CanSeek && next.EndTime > next.StartTime;
        progressHitArea.Cursor = seekable ? Cursors.Hand : Cursors.Arrow;
        if (!seekable)
            progressHitArea.ToolTip = !HasRealSmtcTimeline && HasEstimatedTimeline()
                ? I18n.T("media.seek_estimated_tip")
                : I18n.T("media.seek_unsupported");

        if (scrubState == ScrubState.Idle)
            UpdateProgressVisual(DateTime.UtcNow);
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        double targetW = !double.IsNaN(Width) && Width > 0
            ? Width
            : (!double.IsInfinity(constraint.Width) && constraint.Width > 0 ? constraint.Width : ActualWidth);
        if (targetW > 0)
            AdaptControlBarWidth(targetW);
        return base.MeasureOverride(constraint);
    }

    /// <summary>
    /// M5-4 adaptive width measurement based on actual inner width (no fixed 310 DIP assumption):
    ///   - First hides inline volume slider when innerW < 338 (outer < 370)
    ///   - Then folds Shuffle & Repeat into compact More (…) menu button when innerW < 228 (outer < 260)
    ///   - Always preserves Prev / Play-Pause / Next + Mute without overlap!
    /// </summary>
    internal void AdaptControlBarWidth(double width)
    {
        if (width <= 0 || double.IsNaN(width)) return;

        double innerW = Math.Max(0, width - 32);
        bool showVolTrack = innerW >= 338 && audioSnapshot.IsAvailable;
        bool showModeButtons = innerW >= 228;
        bool showMoreBtn = !showModeButtons && innerW >= 164;
        bool ultraCompact = innerW < 228;

        bool changed = false;
        var volVis = showVolTrack ? Visibility.Visible : Visibility.Collapsed;
        var modeVis = showModeButtons ? Visibility.Visible : Visibility.Collapsed;
        var moreVis = showMoreBtn ? Visibility.Visible : Visibility.Collapsed;
        if (volumeHitArea.Visibility != volVis) { volumeHitArea.Visibility = volVis; changed = true; }
        if (shuffleBtn.Visibility != modeVis) { shuffleBtn.Visibility = modeVis; changed = true; }
        if (repeatBtn.Visibility != modeVis) { repeatBtn.Visibility = modeVis; changed = true; }
        if (moreBtn.Visibility != moreVis) { moreBtn.Visibility = moreVis; changed = true; }

        double sideBtn = ultraCompact ? 24 : (innerW >= 338 ? 28 : 26);
        double mainBtn = ultraCompact ? 28 : 32;
        double gap = ultraCompact ? 4 : (innerW >= 338 ? 10 : 6);
        double muteSize = ultraCompact ? 24 : 26;

        if (prevBtn.Width != sideBtn) { prevBtn.Width = prevBtn.Height = sideBtn; changed = true; }
        if (nextBtn.Width != sideBtn) { nextBtn.Width = nextBtn.Height = sideBtn; changed = true; }
        if (playPauseBtn.Width != mainBtn) { playPauseBtn.Width = playPauseBtn.Height = mainBtn; changed = true; }
        var margin = new Thickness(gap, 0, gap, 0);
        if (playPauseBtn.Margin != margin) { playPauseBtn.Margin = margin; changed = true; }
        if (shuffleBtn.Width != sideBtn) { shuffleBtn.Width = shuffleBtn.Height = sideBtn; changed = true; }
        if (repeatBtn.Width != sideBtn) { repeatBtn.Width = repeatBtn.Height = sideBtn; changed = true; }
        if (moreBtn.Width != sideBtn) { moreBtn.Width = moreBtn.Height = sideBtn; changed = true; }
        if (muteBtn.Width != muteSize) { muteBtn.Width = muteBtn.Height = muteSize; changed = true; }

        // Keep source button cleanly bounded so long source names only truncate text, never icons
        double maxSourceW = Math.Max(70, innerW - 94);
        if (Math.Abs(sourceBtn.MaxWidth - maxSourceW) > 1)
            sourceBtn.MaxWidth = maxSourceW;

        if (changed)
        {
            centerGroup.InvalidateMeasure();
            volumeGroup.InvalidateMeasure();
            rightGroup.InvalidateMeasure();
            controlsBar.InvalidateMeasure();
            activeRoot.InvalidateMeasure();
        }
    }

    private void StartTitleMarqueeIfOverflow()
    {
        if (!SystemParameters.ClientAreaAnimation || string.IsNullOrWhiteSpace(titleText.Text)) return;
        double viewportW = titleClipHost.ActualWidth;
        if (viewportW < 20) return;

        titleText.TextTrimming = TextTrimming.None;
        titleText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double overflow = titleText.DesiredSize.Width - viewportW;
        if (overflow <= 3)
        {
            titleClipHost.UnboundedWidth = false;
            titleText.TextTrimming = TextTrimming.CharacterEllipsis;
            return;
        }

        titleClipHost.UnboundedWidth = true;
        double dist = overflow + 8;
        var anim = new DoubleAnimation(0, -dist, TimeSpan.FromMilliseconds(Math.Clamp(dist * 26, 1200, 5500)))
        {
            BeginTime = TimeSpan.FromMilliseconds(220),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        titleMarqueeClock = anim.CreateClock();
        titleScrollShift.ApplyAnimationClock(TranslateTransform.XProperty, titleMarqueeClock);
    }

    private void ResetTitleMarquee()
    {
        StopMarquee(titleClipHost, titleText, titleScrollShift, ref titleMarqueeClock);
    }

    private void StopAllMarquees()
    {
        lyricScrollGen++;
        lyricMarqueePaused = false;
        StopMarquee(titleClipHost, titleText, titleScrollShift, ref titleMarqueeClock);
        StopMarquee(artistClipHost, artistText, artistScrollShift, ref artistMarqueeClock);
    }

    private static void StopMarquee(MarqueeHost host, TextBlock tb, TranslateTransform shift, ref AnimationClock? clock)
    {
        clock?.Controller?.Stop();
        clock = null;
        shift.ApplyAnimationClock(TranslateTransform.XProperty, null);
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        shift.X = 0;
        host.UnboundedWidth = false;
        tb.TextTrimming = TextTrimming.CharacterEllipsis;
    }

    internal static (double LeadMs, double ScrollMs, double TailMs) ComputeLyricScrollTimings(double overflowDip, double lineDurationMs)
    {
        double dist = Math.Max(0, overflowDip) + 8.0;
        double safeLineMs = Math.Clamp(lineDurationMs > 0 ? lineDurationMs : 5000.0, 1600.0, 15000.0);
        double leadMs = Math.Clamp(safeLineMs * 0.14, 220.0, 750.0);
        double tailMs = Math.Clamp(safeLineMs * 0.16, 260.0, 850.0);
        double availableMs = Math.Max(650.0, safeLineMs - leadMs - tailMs);
        double naturalMs = dist * 20.0;
        double scrollMs = Math.Clamp(naturalMs, 650.0, Math.Min(9000.0, availableMs));
        return (leadMs, scrollMs, tailMs);
    }

    private bool StartLineAutoScroll(MarqueeHost host, TextBlock tb, TranslateTransform shift,
        ref AnimationClock? clock, double lineDurationMs, bool isPlaying)
    {
        StopMarquee(host, tb, shift, ref clock);
        if (!SystemParameters.ClientAreaAnimation || string.IsNullOrWhiteSpace(tb.Text)) return true;

        double viewportW = host.ActualWidth;
        if (viewportW < 20) return false;

        tb.TextTrimming = TextTrimming.None;
        tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double overflow = tb.DesiredSize.Width - viewportW;
        if (overflow <= 3)
        {
            host.UnboundedWidth = false;
            tb.TextTrimming = TextTrimming.CharacterEllipsis;
            return true;
        }

        host.UnboundedWidth = true;
        double dist = overflow + 8.0;
        var (leadMs, scrollMs, tailMs) = ComputeLyricScrollTimings(overflow, lineDurationMs);

        var anim = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.HoldEnd };
        anim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(leadMs))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(-dist, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(leadMs + scrollMs))));
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(-dist, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(leadMs + scrollMs + tailMs))));

        clock = anim.CreateClock();
        shift.ApplyAnimationClock(TranslateTransform.XProperty, clock);
        lyricMarqueePaused = !isPlaying;
        if (!isPlaying) clock.Controller?.Pause();
        return true;
    }

    private void ScheduleLyricAutoScroll(double lineDurationMs)
    {
        currentLineDurationMs = lineDurationMs;
        int gen = ++lyricScrollGen;
        bool isPlaying = snapshot.PlaybackState == MediaPlaybackState.Playing;
        lyricMarqueePaused = !isPlaying;
        bool titleReady = StartLineAutoScroll(titleClipHost, titleText, titleScrollShift, ref titleMarqueeClock, lineDurationMs, isPlaying);
        bool artistReady = artistClipHost.Visibility != Visibility.Visible ||
            StartLineAutoScroll(artistClipHost, artistText, artistScrollShift, ref artistMarqueeClock, lineDurationMs, isPlaying);
        if (titleReady && artistReady) return;

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (gen != lyricScrollGen || !showingLyric) return;
            bool playingNow = snapshot.PlaybackState == MediaPlaybackState.Playing;
            lyricMarqueePaused = !playingNow;
            if (!titleReady)
                StartLineAutoScroll(titleClipHost, titleText, titleScrollShift, ref titleMarqueeClock, currentLineDurationMs, playingNow);
            if (!artistReady && artistClipHost.Visibility == Visibility.Visible)
                StartLineAutoScroll(artistClipHost, artistText, artistScrollShift, ref artistMarqueeClock, currentLineDurationMs, playingNow);
        }));
    }

    private void SyncLyricMarqueePlayback(bool isPlaying)
    {
        if (!showingLyric) return;
        lyricMarqueePaused = !isPlaying;
        if (isPlaying)
        {
            titleMarqueeClock?.Controller?.Resume();
            artistMarqueeClock?.Controller?.Resume();
        }
        else
        {
            titleMarqueeClock?.Controller?.Pause();
            artistMarqueeClock?.Controller?.Pause();
        }
    }

    private void OnTitleViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        if (Math.Abs(w - lastTitleViewportW) < 2) return;
        lastTitleViewportW = w;
        if (showingLyric && w >= 20)
            StartLineAutoScroll(titleClipHost, titleText, titleScrollShift, ref titleMarqueeClock,
                currentLineDurationMs, snapshot.PlaybackState == MediaPlaybackState.Playing);
    }

    private void OnArtistViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        if (Math.Abs(w - lastArtistViewportW) < 2) return;
        lastArtistViewportW = w;
        if (showingLyric && artistClipHost.Visibility == Visibility.Visible && w >= 20)
            StartLineAutoScroll(artistClipHost, artistText, artistScrollShift, ref artistMarqueeClock,
                currentLineDurationMs, snapshot.PlaybackState == MediaPlaybackState.Playing);
    }

    internal bool IsTitleMarqueeActive => titleMarqueeClock is not null;
    internal bool IsTitleMarqueePaused => titleMarqueeClock is not null && (lyricMarqueePaused || titleMarqueeClock.IsPaused);
    internal bool IsArtistMarqueeActive => artistMarqueeClock is not null;
    internal bool IsTitleHostUnbounded => titleClipHost.UnboundedWidth;

    private sealed class MarqueeHost : Panel
    {
        private bool unboundedWidth;
        internal bool UnboundedWidth
        {
            get => unboundedWidth;
            set
            {
                if (unboundedWidth == value) return;
                unboundedWidth = value;
                InvalidateMeasure();
            }
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (InternalChildren.Count == 0) return default;
            var child = InternalChildren[0];
            child.Measure(unboundedWidth ? new Size(double.PositiveInfinity, availableSize.Height) : availableSize);
            double w = double.IsInfinity(availableSize.Width)
                ? child.DesiredSize.Width
                : Math.Min(availableSize.Width, child.DesiredSize.Width);
            return new Size(w, child.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (InternalChildren.Count == 0) return finalSize;
            var child = InternalChildren[0];
            double w = unboundedWidth ? Math.Max(finalSize.Width, child.DesiredSize.Width) : finalSize.Width;
            child.Arrange(new Rect(0, 0, w, finalSize.Height));
            return finalSize;
        }
    }

    private bool UseLightInkSurface =>
        boxOpacity > 0.001 && TileVisuals.Palette.IsLightGlass && (!snapshot.HasSession || snapshot.AlbumArt is null);

    private void ApplyForegroundPalette()
    {
        bool lightInk = UseLightInkSurface;
        Brush primary = lightInk ? TileVisuals.DynamicPrimaryInk() : new SolidColorBrush(Color.FromArgb(248, 255, 255, 255));
        Brush secondary = lightInk ? TileVisuals.DynamicSecondaryInk() : new SolidColorBrush(Color.FromArgb(204, 255, 255, 255));
        Brush muted = lightInk ? TileVisuals.DynamicMutedInk() : new SolidColorBrush(Color.FromArgb(182, 255, 255, 255));
        Brush accent = lightInk
            ? TileVisuals.DynamicAccentBrush()
            : new SolidColorBrush(Color.FromArgb(250,
                Math.Clamp(TileVisuals.Palette.AccentColor.R, (byte)140, (byte)255),
                Math.Clamp(TileVisuals.Palette.AccentColor.G, (byte)140, (byte)255),
                Math.Clamp(TileVisuals.Palette.AccentColor.B, (byte)140, (byte)255)));

        idleLabel.Foreground = secondary;
        idleLabel.Effect = lightInk ? null : TileVisuals.TextShadow;
        idleNotePath.Fill = secondary;
        idleVolumePath.Stroke = secondary;

        wavePath.Stroke = secondary;
        sourceText.Foreground = secondary;
        sourceChevron.Foreground = secondary;
        titleText.Foreground = primary;
        titleText.Effect = lightInk ? null : TileVisuals.SubtleShadow;
        artistText.Foreground = secondary;
        elapsedText.Foreground = muted;
        durationText.Foreground = muted;

        progressTrack.Background = lightInk
            ? new SolidColorBrush(Color.FromArgb(44, 18, 22, 30))
            : new SolidColorBrush(Color.FromArgb(58, 255, 255, 255));
        progressFill.Background = snapshot.AlbumArt is not null ? primary : accent;
        progressThumb.Fill = primary;

        volumeTrack.Background = progressTrack.Background;
        volumeFill.Background = primary;

        prevPath.Fill = primary;
        nextPath.Fill = primary;
        playPauseIcon.Fill = primary;
        morePath.Fill = secondary;
        volumePath.Stroke = primary;

        bool shuffleOn = snapshot.IsShuffleActive == true && snapshot.EffectiveCapabilities.CanShuffle;
        bool repeatOn = (snapshot.RepeatMode ?? MediaRepeatMode.None) != MediaRepeatMode.None && snapshot.EffectiveCapabilities.CanRepeat;
        shufflePath.Stroke = shuffleOn ? accent : primary;
        shuffleDot.Fill = accent;
        repeatPath.Stroke = repeatOn ? accent : primary;
        repeatOneBadge.Foreground = repeatOn ? accent : primary;
        repeatDot.Fill = accent;
    }

    private void UpdateBackdrop(bool animate)
    {
        // P1-6: Strict zero-opacity contract — NEVER add CardAlphaBoost, album tint, or gradient animation when BoxOpacity == 0!
        if (boxOpacity <= 0.001)
        {
            Background = TileVisuals.HitSurface;
            BorderBrush = TileVisuals.DynamicGlassRim(showBorders);
            return;
        }

        double baseAlpha = TileVisuals.MediaPlayerAlpha(boxOpacity);
        Brush nextBrush;
        if (!snapshot.HasSession)
        {
            nextBrush = TileVisuals.PanelGlass(baseAlpha * 0.65);
        }
        else if (snapshot.AlbumArt is null)
        {
            nextBrush = TileVisuals.PanelGlass(baseAlpha);
        }
        else
        {
            // Blend 55% album art dominant tint + 45% wallpaper ambient glass tone (only affects player, never desktop!)
            var wall = TileVisuals.Palette.GlassEnd;
            var art = snapshot.DominantTint;
            var c = Color.FromRgb(
                (byte)Math.Clamp(Math.Round(wall.R * 0.45 + art.R * 0.55), 0, 255),
                (byte)Math.Clamp(Math.Round(wall.G * 0.45 + art.G * 0.55), 0, 255),
                (byte)Math.Clamp(Math.Round(wall.B * 0.45 + art.B * 0.55), 0, 255));
            double scaledBase = baseAlpha * Math.Clamp(TileVisuals.Palette.GlassAlphaScale, 0.35, 1.0);
            byte a1 = (byte)Math.Round(Math.Clamp(scaledBase * 0.94, 0.24, 0.78) * 255);
            byte a2 = (byte)Math.Round(Math.Clamp(scaledBase * 1.12, 0.28, 0.84) * 255);
            var topLeft = Color.FromArgb(a1,
                (byte)Math.Min(255, c.R + 14), (byte)Math.Min(255, c.G + 14), (byte)Math.Min(255, c.B + 14));
            var botRight = Color.FromArgb(a2,
                (byte)Math.Max(8, c.R - 10), (byte)Math.Max(8, c.G - 10), (byte)Math.Max(8, c.B - 10));
            var grad = new LinearGradientBrush(topLeft, botRight, new Point(0, 0), new Point(1, 1));
            grad.Freeze();
            nextBrush = grad;
        }

        TileVisuals.ApplyAnimatedGlass(this, nextBrush, allowAnimation: animate);
        BorderBrush = TileVisuals.DynamicGlassRim(showBorders);
    }

    // --- P0-4 Progress Scrubbing State Machine ---

    private void OnProgressMouseEnter(object sender, MouseEventArgs e)
    {
        if (!CanInteractiveSeek()) return;
        AnimateTrackHeight(5);
        progressThumb.Visibility = Visibility.Visible;
        UpdateHoverTooltip(e.GetPosition(progressTrack).X);
    }

    private void OnProgressMouseLeave(object sender, MouseEventArgs e)
    {
        if (scrubState == ScrubState.Dragging) return;
        AnimateTrackHeight(3);
        progressThumb.Visibility = Visibility.Hidden;
    }

    private void OnProgressMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Always stop propagation to parent mediaPlayer's EnableStageDrag!
        e.Handled = true;
        if (!CanInteractiveSeek()) return;

        double ratio = PositionXToRatio(e.GetPosition(progressTrack).X);
        BeginScrubInternal(ratio, captureMouse: true);
    }

    private void OnProgressMouseMove(object sender, MouseEventArgs e)
    {
        if (!CanInteractiveSeek()) return;
        double x = e.GetPosition(progressTrack).X;
        UpdateHoverTooltip(x);
        if (scrubState != ScrubState.Dragging) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CommitScrubInternal(releaseCapture: true);
            return;
        }
        UpdateScrubInternal(PositionXToRatio(x));
    }

    private void OnProgressMouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (scrubState != ScrubState.Dragging) return;
        UpdateScrubInternal(PositionXToRatio(e.GetPosition(progressTrack).X));
        CommitScrubInternal(releaseCapture: true);
    }

    private void OnProgressLostCapture(object sender, MouseEventArgs e)
    {
        // P0-4: Only treat LostMouseCapture as cancellation if still in Dragging (normal release sets Committing FIRST!)
        if (scrubState == ScrubState.Dragging)
            CancelScrub(releaseCapture: false);
    }

    private void OnProgressTrackSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (scrubState != ScrubState.Idle)
            RenderScrubVisual(scrubRatio);
        else
            UpdateProgressVisual(DateTime.UtcNow);
    }

    internal void BeginScrubForTest(double ratio) => BeginScrubInternal(Math.Clamp(ratio, 0, 1), captureMouse: false);
    internal void UpdateScrubForTest(double ratio) => UpdateScrubInternal(Math.Clamp(ratio, 0, 1));
    internal void CommitScrubForTest() => CommitScrubInternal(releaseCapture: false);
    internal void SimulateLostCaptureForTest() => OnProgressLostCapture(progressHitArea, null!);

    private bool CanInteractiveSeek() =>
        snapshot.HasSession && snapshot.EffectiveCapabilities.CanSeek && snapshot.EndTime > snapshot.StartTime;

    private void BeginScrubInternal(double ratio, bool captureMouse)
    {
        if (!CanInteractiveSeek()) return;
        scrubSessionGen = snapshot.SessionGeneration;
        scrubSessionKey = snapshot.ActiveSessionKey;
        scrubTrackKey = snapshot.TrackKey;
        scrubRatio = Math.Clamp(ratio, 0, 1);
        scrubState = ScrubState.Dragging;
        progressThumb.Visibility = Visibility.Visible;
        if (captureMouse) progressHitArea.CaptureMouse();
        RenderScrubVisual(scrubRatio);
    }

    private void UpdateScrubInternal(double ratio)
    {
        if (scrubState != ScrubState.Dragging) return;
        scrubRatio = Math.Clamp(ratio, 0, 1);
        RenderScrubVisual(scrubRatio);
    }

    private void CommitScrubInternal(bool releaseCapture)
    {
        if (scrubState != ScrubState.Dragging) return;
        // P0-4: Transition to Committing BEFORE releasing mouse capture so LostMouseCapture never cancels!
        scrubState = ScrubState.Committing;
        if (releaseCapture && progressHitArea.IsMouseCaptured)
            progressHitArea.ReleaseMouseCapture();

        var total = snapshot.EndTime - snapshot.StartTime;
        var target = snapshot.StartTime + TimeSpan.FromTicks((long)Math.Round(total.Ticks * scrubRatio));
        long clampedTicks = Math.Clamp(target.Ticks, snapshot.EffectiveMinSeek.Ticks,
            Math.Max(snapshot.EffectiveMinSeek.Ticks, snapshot.EffectiveMaxSeek.Ticks));
        var finalTarget = TimeSpan.FromTicks(clampedTicks);

        optimisticSeekPos = finalTarget;
        optimisticSessionKey = scrubSessionKey;
        optimisticTrackKey = scrubTrackKey;
        optimisticUntilUtc = DateTime.UtcNow.AddMilliseconds(800);

        long gen = scrubSessionGen;
        string tk = scrubTrackKey;
        scrubState = ScrubState.Idle;
        if (!progressHitArea.IsMouseOver)
        {
            AnimateTrackHeight(3);
            progressThumb.Visibility = Visibility.Hidden;
        }
        RenderScrubVisual(scrubRatio);
        SeekRequested?.Invoke(gen, tk, finalTarget);
    }

    private void CancelScrub(bool releaseCapture)
    {
        scrubState = ScrubState.Idle;
        optimisticSeekPos = null;
        if (releaseCapture && progressHitArea.IsMouseCaptured)
            progressHitArea.ReleaseMouseCapture();
        if (!progressHitArea.IsMouseOver)
        {
            AnimateTrackHeight(3);
            progressThumb.Visibility = Visibility.Hidden;
        }
        UpdateProgressVisual(DateTime.UtcNow);
    }

    private double PositionXToRatio(double x)
    {
        double w = progressTrack.ActualWidth;
        return w <= 1 ? 0 : Math.Clamp(x / w, 0, 1);
    }

    private void UpdateHoverTooltip(double x)
    {
        if (!CanInteractiveSeek()) return;
        double ratio = PositionXToRatio(x);
        var total = snapshot.EndTime - snapshot.StartTime;
        var preview = TimeSpan.FromTicks((long)Math.Round(total.Ticks * ratio));
        progressHitArea.ToolTip = I18n.F("media.seek_to", FormatDuration(preview));
    }

    private void RenderScrubVisual(double ratio)
    {
        var total = snapshot.EndTime - snapshot.StartTime;
        if (total <= TimeSpan.Zero) return;
        double trackW = progressTrack.ActualWidth;
        double fillW = Math.Round(trackW * Math.Clamp(ratio, 0, 1));
        progressFill.Width = fillW;
        progressThumbShift.X = Math.Clamp(fillW - progressThumb.Width / 2, 0, Math.Max(0, trackW - progressThumb.Width));
        elapsedText.Text = FormatDuration(TimeSpan.FromTicks((long)Math.Round(total.Ticks * ratio)));
        durationText.Text = FormatDuration(total);
    }

    // --- Volume Interactions ---

    private void ToggleMuteFromUi()
    {
        if (!audioSnapshot.IsAvailable) return;
        MuteSetRequested?.Invoke(!audioSnapshot.IsMuted, audioSnapshot.DeviceGeneration);
    }

    private void OnVolumeWheel(object sender, MouseWheelEventArgs e)
    {
        if (!audioSnapshot.IsAvailable) return;
        e.Handled = true;
        VolumeStepRequested?.Invoke(Math.Sign(e.Delta) * 0.04f);
    }

    private void OnVolumeMouseDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true; // Never trigger EnableStageDrag
        if (!audioSnapshot.IsAvailable) return;
        isDraggingVolume = true;
        committingVolume = false;
        volumeDragGeneration = audioSnapshot.DeviceGeneration;
        volumeHitArea.CaptureMouse();
        ApplyVolumeFromX(e.GetPosition(volumeTrack).X, forceCommit: true);
    }

    private void OnVolumeMouseMove(object sender, MouseEventArgs e)
    {
        if (!isDraggingVolume || !audioSnapshot.IsAvailable) return;
        if (audioSnapshot.DeviceGeneration != volumeDragGeneration)
        {
            CancelVolumeDrag(releaseCapture: true);
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishVolumeDrag();
            return;
        }
        ApplyVolumeFromX(e.GetPosition(volumeTrack).X, forceCommit: false);
    }

    private void OnVolumeMouseUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!isDraggingVolume) return;
        ApplyVolumeFromX(e.GetPosition(volumeTrack).X, forceCommit: false);
        FinishVolumeDrag();
    }

    private void FinishVolumeDrag()
    {
        if (!isDraggingVolume) return;
        committingVolume = true;
        isDraggingVolume = false;
        long gen = volumeDragGeneration;
        float finalScalar = pendingVolumeScalar;
        if (volumeHitArea.IsMouseCaptured) volumeHitArea.ReleaseMouseCapture();
        committingVolume = false;
        if (audioSnapshot.IsAvailable && audioSnapshot.DeviceGeneration == gen)
        {
            if (audioSnapshot.IsMuted && finalScalar > 0.01f)
                MuteSetRequested?.Invoke(false, gen);
            VolumeSetRequested?.Invoke(finalScalar, gen);
        }
    }

    private void CancelVolumeDrag(bool releaseCapture)
    {
        isDraggingVolume = false;
        committingVolume = false;
        if (releaseCapture && volumeHitArea.IsMouseCaptured)
            volumeHitArea.ReleaseMouseCapture();
        if (audioSnapshot.IsAvailable)
            volumeFill.Width = Math.Round(volumeTrack.Width * (audioSnapshot.IsMuted ? 0.0 : audioSnapshot.VolumeScalar));
    }

    private void ApplyVolumeFromX(double x, bool forceCommit)
    {
        double w = volumeTrack.ActualWidth > 1 ? volumeTrack.ActualWidth : volumeTrack.Width;
        float ratio = (float)Math.Clamp(x / Math.Max(1, w), 0, 1);
        pendingVolumeScalar = ratio;
        volumeFill.Width = Math.Round(w * ratio);
        long now = Environment.TickCount64;
        if (forceCommit || now - lastVolumeCommitTick >= 40)
        {
            lastVolumeCommitTick = now;
            if (audioSnapshot.IsAvailable && audioSnapshot.DeviceGeneration == volumeDragGeneration)
            {
                if (audioSnapshot.IsMuted && ratio > 0.01f)
                    MuteSetRequested?.Invoke(false, volumeDragGeneration);
                VolumeSetRequested?.Invoke(ratio, volumeDragGeneration);
            }
        }
    }

    // --- Session Switcher & Context Menu ---

    private void PopulateSources(ItemsControl host)
    {
        var pinned = snapshot.PinnedSessionKey;
        var auto = new MenuItem { Header = I18n.T("media.auto_follow"), IsCheckable = true, IsChecked = pinned is null };
        auto.Click += (_, _) => SessionSelected?.Invoke(null);
        host.Items.Add(auto);
        if (snapshot.Sessions.Count == 0) return;
        host.Items.Add(new Separator());
        foreach (var session in snapshot.Sessions)
        {
            var key = session.SessionKey;
            var item = new MenuItem
            {
                Header = session.SourceDisplayName,
                InputGestureText = session.PlaybackState == MediaPlaybackState.Playing ? I18n.T("media.playing") : "",
                IsCheckable = true,
                IsChecked = string.Equals(pinned, key, StringComparison.Ordinal)
            };
            item.Click += (_, _) => SessionSelected?.Invoke(key);
            host.Items.Add(item);
        }
    }

    private void OpenSessionSwitcher(FrameworkElement anchor)
    {
        var menu = new ContextMenu();
        PopulateSources(menu);
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    internal ContextMenu BuildContextMenuForTest() => BuildContextMenu();

    private ContextMenu BuildContextMenu()
    {
        SurfaceKit.SyncMenuResources();
        var menu = new ContextMenu { MinWidth = 272 };
        void AddControls(UIElement content) => menu.Items.Add(new MenuItem
        {
            Header = content, Style = (Style)Application.Current.FindResource("MediaControlRow")
        });
        if (snapshot.HasSession)
        {
            var caps = snapshot.EffectiveCapabilities;
            bool isPlaying = snapshot.PlaybackState == MediaPlaybackState.Playing;

            // Row 1: Compact 3-button vector transport strip (Prev / Play-Pause / Next)
            var strip = new UniformGrid { Columns = 3, Width = 198, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 5) };
            Button MakeMenuTransport(UIElement icon, string tip, bool enabled, bool emphasized, Action action)
            {
                var btn = new Button
                {
                    Content = icon,
                    ToolTip = tip,
                    Width = emphasized ? 40 : 36,
                    Height = emphasized ? 40 : 36,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsEnabled = enabled,
                    Cursor = Cursors.Hand,
                    Background = emphasized ? SurfaceKit.Ink : Brushes.Transparent,
                    Style = (Style)Application.Current.FindResource("MediaCircle")
                };
                btn.Click += (_, _) => { menu.IsOpen = false; action(); };
                return btn;
            }

            var ink = SurfaceKit.Ink;
            strip.Children.Add(MakeMenuTransport(WrapVector(CreateFillPath("M4,4 H7 V20 H4 Z M8,12 L20,4 V20 Z", ink), 22),
                I18n.T("media.prev"), caps.CanPrevious, false, () => PreviousRequested?.Invoke()));
            strip.Children.Add(MakeMenuTransport(WrapVector(new System.Windows.Shapes.Path { Data = isPlaying ? PauseGeom : PlayGeom, Fill = SurfaceKit.ColorBrush(SurfaceKit.IsLight ? "#FFFFFFFF" : "#FF19191C") }, 24),
                isPlaying ? I18n.T("media.pause") : I18n.T("media.play"), caps.CanPlay || caps.CanPause || caps.CanTogglePlayPause, true, () => TogglePlayPauseRequested?.Invoke()));
            strip.Children.Add(MakeMenuTransport(WrapVector(CreateFillPath("M17,4 H20 V20 H17 Z M4,4 L16,12 L4,20 Z", ink), 22),
                I18n.T("media.next"), caps.CanNext, false, () => NextRequested?.Invoke()));
            AddControls(strip);
            menu.Items.Add(new Separator());

            var shuf = new MenuItem
            {
                Header = I18n.T("media.shuffle"),
                IsCheckable = true,
                IsChecked = snapshot.IsShuffleActive == true,
                IsEnabled = caps.CanShuffle
            };
            shuf.Click += (_, _) => ShuffleToggleRequested?.Invoke();
            menu.Items.Add(shuf);

            var curRep = snapshot.RepeatMode ?? MediaRepeatMode.None;
            var repSub = new MenuItem { Header = I18n.T("media.repeat"), IsEnabled = caps.CanRepeat };
            MenuItem MakeRepOption(string label, MediaRepeatMode target)
            {
                var opt = new MenuItem
                {
                    Header = label,
                    IsCheckable = true,
                    IsChecked = curRep == target
                };
                opt.Click += (_, _) =>
                {
                    if (RepeatModeSetRequested is not null) RepeatModeSetRequested.Invoke(target);
                    else if (curRep != target) RepeatCycleRequested?.Invoke();
                };
                return opt;
            }
            repSub.Items.Add(MakeRepOption(I18n.T("media.repeat_off"), MediaRepeatMode.None));
            repSub.Items.Add(MakeRepOption(I18n.T("media.repeat_list"), MediaRepeatMode.List));
            repSub.Items.Add(MakeRepOption(I18n.T("media.repeat_track"), MediaRepeatMode.Track));
            menu.Items.Add(repSub);
            AddLyricsMenu(menu);
        }

        if (snapshot.Sessions.Count > 0)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            string curApp = snapshot.HasSession ? snapshot.SourceDisplayName : I18n.T("media.not_playing");
            var sources = new MenuItem { Header = I18n.T("media.source_menu"), InputGestureText = curApp, ToolTip = curApp.Length > 12 ? curApp : null };
            PopulateSources(sources);
            menu.Items.Add(sources);
        }

        if (audioSnapshot.IsAvailable)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            int pct = (int)Math.Round(audioSnapshot.VolumeScalar * 100);
            var volRow = new DockPanel { Margin = new Thickness(10, 2, 16, 2), Height = 32 };

            var volIconGeom = audioSnapshot.IsMuted || audioSnapshot.VolumeScalar <= 0.005f
                ? VolMuteGeom : audioSnapshot.VolumeScalar < 0.34f ? VolLowGeom : audioSnapshot.VolumeScalar < 0.68f ? VolMidGeom : VolHighGeom;
            var speakerBtn = new Button
            {
                Content = WrapVector(CreateStrokePath(volIconGeom, 1.7), 19),
                Width = 26, Height = 26, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                ToolTip = audioSnapshot.IsMuted ? I18n.T("media.unmute") : I18n.T("media.mute"),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Style = (Style)Application.Current.FindResource("MediaCircle")
            };
            ((System.Windows.Shapes.Path)((Canvas)((Viewbox)speakerBtn.Content).Child).Children[0]).Stroke = SurfaceKit.Ink;
            speakerBtn.Click += (_, _) => ToggleMuteFromUi();
            DockPanel.SetDock(speakerBtn, Dock.Left);

            var pctLabel = new TextBlock
            {
                Text = $"{pct}%",
                Width = 34,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 11.5,
                Foreground = SurfaceKit.Muted,
                Margin = new Thickness(6, 0, 0, 0)
            };
            DockPanel.SetDock(pctLabel, Dock.Right);

            bool hydratingMenuSlider = true;
            var menuSlider = new Slider
            {
                Minimum = 0, Maximum = 100, Value = pct,
                TickFrequency = 1, IsSnapToTickEnabled = true,
                MinWidth = 110,
                Style = (Style)Application.Current.FindResource("ModernSlider")
            };
            hydratingMenuSlider = false;
            long menuVolGen = audioSnapshot.DeviceGeneration;
            menuSlider.ValueChanged += (_, _) =>
            {
                pctLabel.Text = $"{menuSlider.Value:0}%";
                if (hydratingMenuSlider || !audioSnapshot.IsAvailable || audioSnapshot.DeviceGeneration != menuVolGen) return;
                float val = (float)(menuSlider.Value / 100.0);
                if (audioSnapshot.IsMuted && val > 0.01f) MuteSetRequested?.Invoke(false, menuVolGen);
                VolumeSetRequested?.Invoke(val, menuVolGen);
            };
            volRow.Children.Add(speakerBtn);
            volRow.Children.Add(pctLabel);
            volRow.Children.Add(menuSlider);
            AddControls(volRow);

            var mixer = new MenuItem { Header = I18n.T("media.volume_mixer") };
            mixer.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true }); }
                catch { }
            };
            menu.Items.Add(mixer);
        }

        if (ResetPositionRequested is not null || UndoPositionRequested is not null)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            if (ResetPositionRequested is not null)
            {
                var reset = new MenuItem
                {
                    Header = I18n.T("media.reset_right_pos"),
                    IsEnabled = CanResetPositionProvider?.Invoke() ?? true
                };
                reset.Click += (_, _) => ResetPositionRequested.Invoke();
                menu.Items.Add(reset);
            }
            if (UndoPositionRequested is not null && (CanUndoPositionProvider?.Invoke() ?? false))
            {
                var undo = new MenuItem { Header = I18n.T("media.undo_pos"), InputGestureText = "Ctrl+Z" };
                undo.Click += (_, _) => UndoPositionRequested.Invoke();
                menu.Items.Add(undo);
            }
        }

        return menu;
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
        {
            if (scrubState == ScrubState.Dragging) CancelScrub(releaseCapture: true);
            if (isDraggingVolume) CancelVolumeDrag(releaseCapture: true);
            StopAllMarquees();
        }
        SyncProgressTimer();
        if (IsVisible && scrubState == ScrubState.Idle)
        {
            UpdateProgressVisual(DateTime.UtcNow);
            if (showingLyric && titleMarqueeClock is null && artistMarqueeClock is null)
                ScheduleLyricAutoScroll(currentLineDurationMs);
        }
    }

    private void SyncProgressTimer()
    {
        bool hasReal = HasRealSmtcTimeline;
        bool hasEst = !hasReal && HasEstimatedTimeline();
        bool known = hasReal || hasEst;
        progressArea.Visibility = known ? Visibility.Visible : Visibility.Collapsed;
        if (hasEst)
        {
            progressHitArea.Cursor = Cursors.Arrow;
            progressHitArea.ToolTip = I18n.T("media.seek_estimated_tip");
        }
        var interval = TimeSpan.FromMilliseconds(showLyrics && lyrics.Length > 0 ? 150 : 1000);
        if (progressTimer.Interval != interval) progressTimer.Interval = interval;
        progressTimer.IsEnabled = timerEnabled && IsVisible && known &&
            snapshot.PlaybackState == MediaPlaybackState.Playing;
    }

    internal void UpdateProgressVisual(DateTime utcNow)
    {
        if (!snapshot.HasSession || scrubState != ScrubState.Idle) return;

        TimeSpan total;
        TimeSpan effectivePos;

        if (HasRealSmtcTimeline)
        {
            usingEstimatedClock = false;
            total = snapshot.EndTime - snapshot.StartTime;
            if (optimisticSeekPos is { } opt && utcNow <= optimisticUntilUtc &&
                string.Equals(snapshot.ActiveSessionKey, optimisticSessionKey, StringComparison.Ordinal) &&
                string.Equals(snapshot.TrackKey, optimisticTrackKey, StringComparison.Ordinal))
            {
                effectivePos = opt - snapshot.StartTime;
            }
            else
            {
                optimisticSeekPos = null;
                effectivePos = snapshot.EstimatePosition(utcNow) - snapshot.StartTime;
            }
        }
        else if (HasEstimatedTimeline())
        {
            usingEstimatedClock = true;
            optimisticSeekPos = null;
            total = GetEstimatedTotalDuration();
            effectivePos = EstimateLocalClockPosition(utcNow, total);
        }
        else
        {
            usingEstimatedClock = false;
            optimisticSeekPos = null;
            if (showingLyric) DisplayLine(TimeSpan.MinValue);
            elapsedText.Text = "00:00";
            durationText.Text = "--:--";
            progressFill.Width = 0;
            return;
        }

        if (total <= TimeSpan.Zero)
        {
            elapsedText.Text = "00:00";
            durationText.Text = "--:--";
            progressFill.Width = 0;
            return;
        }

        if (effectivePos < TimeSpan.Zero) effectivePos = TimeSpan.Zero;
        if (effectivePos > total) effectivePos = total;

        DisplayLine(effectivePos);
        double ratio = Math.Clamp(effectivePos.TotalSeconds / total.TotalSeconds, 0, 1);
        double trackW = progressTrack.ActualWidth;
        double fillW = Math.Round(trackW * ratio);
        progressFill.Width = fillW;
        progressThumbShift.X = Math.Clamp(fillW - progressThumb.Width / 2, 0, Math.Max(0, trackW - progressThumb.Width));
        elapsedText.Text = FormatDuration(effectivePos);
        durationText.Text = FormatDuration(total);
    }

    private void AnimateTrackHeight(double target)
    {
        if (SystemParameters.ClientAreaAnimation)
        {
            progressTrack.BeginAnimation(HeightProperty,
                new DoubleAnimation(target, TimeSpan.FromMilliseconds(150))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        else
        {
            progressTrack.Height = target;
        }
        progressTrack.CornerRadius = new CornerRadius(target / 2);
        progressFill.CornerRadius = new CornerRadius(target / 2);
    }

    private static string FormatDuration(TimeSpan ts) =>
        ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";

    private static TextBlock CreateTimeLabel(string text)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 11
        };
        Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        return tb;
    }

    private static System.Windows.Shapes.Path CreateFillPath(string geom, Brush? fill = null) => new()
    {
        Data = Geometry.Parse(geom),
        Fill = fill ?? Brushes.White
    };

    private static System.Windows.Shapes.Path CreateStrokePath(string geom, double thickness) =>
        CreateStrokePath(Geometry.Parse(geom), thickness);

    private static System.Windows.Shapes.Path CreateStrokePath(Geometry geom, double thickness) => new()
    {
        Data = geom,
        Stroke = Brushes.White,
        StrokeThickness = thickness,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        StrokeLineJoin = PenLineJoin.Round
    };

    private static Viewbox WrapVector(System.Windows.Shapes.Path path, double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(path);
        return new Viewbox
        {
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = canvas
        };
    }

    private static Ellipse CreateActiveDot() => new()
    {
        Width = 3,
        Height = 3,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 0, 1),
        Visibility = Visibility.Collapsed
    };

    private static Grid WrapWithDot(UIElement icon, Ellipse dot)
    {
        var grid = new Grid { Width = 22, Height = 22 };
        icon.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        icon.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        grid.Children.Add(icon);
        grid.Children.Add(dot);
        return grid;
    }

    private static Button CreateTransportButton(UIElement icon, string tooltip, double size, bool emphasized, Action onClick)
    {
        var idleBg = emphasized ? new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)) : Brushes.Transparent;
        var hoverBg = new SolidColorBrush(Color.FromArgb((byte)(emphasized ? 66 : 42), 255, 255, 255));
        var btn = new Button
        {
            Content = icon,
            ToolTip = tooltip,
            Width = size,
            Height = size,
            Padding = new Thickness(0),
            Background = idleBg,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        var tpl = new ControlTemplate(typeof(Button));
        var fe = new FrameworkElementFactory(typeof(Border), "Face");
        fe.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        fe.SetValue(Border.CornerRadiusProperty, new CornerRadius(size / 2));
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        fe.AppendChild(cp);
        tpl.VisualTree = fe;
        btn.Template = tpl;

        btn.MouseEnter += (_, _) => btn.Background = hoverBg;
        btn.MouseLeave += (_, _) => btn.Background = idleBg;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    public void Dispose()
    {
        StopAllMarquees();
        StopLyrics();
        IsVisibleChanged -= OnVisibilityChanged;
        progressTimer.Stop();
    }
}
