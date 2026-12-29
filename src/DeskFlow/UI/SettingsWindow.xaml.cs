using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using DeskFlow.Services;

namespace DeskFlow.UI;

public partial class SettingsWindow : Window
{
    private readonly App app;
    private readonly AppearanceDraft originalDraft;
    private AppearanceDraft currentDraft;

    private readonly List<Border> navButtons = [];
    private readonly UIElement[] pages = new UIElement[6];
    private int currentPageIndex;
    private bool isHydrating;
    private bool committedOrCancelled;

    // Appearance controls
    private readonly Dictionary<DesktopThemeMode, Border> presetCards = [];
    private Slider opacitySlider = null!;
    private TextBlock opacityValueText = null!;
    private Slider tintSlider = null!;
    private TextBlock tintValueText = null!;
    private Slider borderSlider = null!;
    private TextBlock borderValueText = null!;
    private CheckBox showBordersToggle = null!;
    private CheckBox lightFlyoutsToggle = null!;
    private Border customColorSection = null!;
    private TextBox customGlassInput = null!;
    private TextBox customAccentInput = null!;
    private readonly List<(string Hex, Border Swatch)> glassSwatches = [];
    private readonly List<(string Hex, Border Swatch)> accentSwatches = [];

    // Desktop controls
    private Border modeStageChip = null!;
    private Border modeClassicChip = null!;
    private CheckBox lockPositionsToggle = null!;
    private CheckBox snapAlignToggle = null!;
    private CheckBox desktopModeToggle = null!;
    private CheckBox nativeHiddenToggle = null!;
    private Button resetPosBtn = null!;

    // Icons controls
    private TextBlock railCountText = null!;
    private TextBlock favCountText = null!;
    private StackPanel categoryListPanel = null!;

    // Widgets controls
    private CheckBox showDateToggle = null!;
    private CheckBox showWeekdayToggle = null!;
    private CheckBox showCityToggle = null!;
    private CheckBox autoLocateToggle = null!;
    private CheckBox showMediaToggle = null!;
    private TextBlock weatherStatusText = null!;

    // General controls
    private CheckBox startupToggle = null!;
    private CheckBox inboxToggle = null!;
    private readonly Dictionary<string, Border> hotkeyChips = new(StringComparer.OrdinalIgnoreCase);

    // Advanced controls
    private TextBlock startupDiagText = null!;

    private static readonly (string Title, string IconPath)[] NavItems =
    [
        ("外观", "M12,3 A9,9 0 1,0 21,12 C21,10.5 19.8,9.5 18.2,9.5 H16 A2,2 0 0,1 14,7.5 V5.2 C14,4 13.1,3 12,3 Z"),
        ("桌面", "M4,5 H20 V16 H4 Z M9,20 H15 M12,16 V20"),
        ("图标", "M5,5 H10 V10 H5 Z M14,5 H19 V10 H14 Z M5,14 H10 V19 H5 Z M14,14 H19 V19 H14 Z"),
        ("小组件", "M12,6 V12 L16,14 M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z"),
        ("常规", "M12,8.5 A3.5,3.5 0 1,0 12,15.5 A3.5,3.5 0 1,0 12,8.5 Z M12,3 V5.5 M12,18.5 V21 M3,12 H5.5 M18.5,12 H21"),
        ("高级", "M14.7,6.3 A4,4 0 0,0 9.5,11.5 L4.5,16.5 L7.5,19.5 L12.5,14.5 A4,4 0 0,0 17.7,9.3 L15.5,11.5 L12.5,8.5 Z")
    ];

    private static readonly (DesktopThemeMode Mode, string Label)[] ThemeCards =
    [
        (DesktopThemeMode.WallpaperAuto, "智能跟随"),
        (DesktopThemeMode.WallpaperDark, "深色玻璃"),
        (DesktopThemeMode.WallpaperLight, "浅色玻璃"),
        (DesktopThemeMode.WallpaperVivid, "原彩玻璃"),
        (DesktopThemeMode.MinimalTransparent, "极简透明"),
        (DesktopThemeMode.Custom, "自定义")
    ];

    private static readonly string[] GlassPresetHexes =
        ["#1C2436", "#182220", "#2A1F1C", "#231E2E", "#19191C", "#EDEFF4", "#F4ECE4", "#E5F0EC"];

    private static readonly string[] AccentPresetHexes =
        ["#6AA9FF", "#54C799", "#F59E56", "#C084FC", "#F472B6", "#38BDF8", "#FACC15", "#94A3B8"];

    private static readonly string[] HotkeyChoices =
        ["Alt+Space", "Ctrl+Space", "Ctrl+Alt+Space", "Ctrl+Shift+Space", "Alt+Q", "Ctrl+Alt+F"];

    internal int SelectedPageIndex => currentPageIndex;
    internal AppearanceDraft CurrentDraft => currentDraft;

    internal SettingsWindow(App app)
    {
        this.app = app;
        originalDraft = AppearanceDraft.FromSettings(app.Options);
        currentDraft = originalDraft;

        InitializeComponent();
        SurfaceKit.SyncMenuResources();
        BuildNavRail();
        pages[0] = BuildAppearancePage();
        pages[1] = BuildDesktopPage();
        pages[2] = BuildIconsPage();
        pages[3] = BuildWidgetsPage();
        pages[4] = BuildGeneralPage();
        pages[5] = BuildAdvancedPage();

        Header.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) SafeDrag(); };
        Dismiss.Click += (_, _) => CancelAndClose();
        CancelBtn.Click += (_, _) => CancelAndClose();
        DoneBtn.Click += (_, _) => CommitAndClose();
        ResetAppearanceBtn.Click += (_, _) => ResetAppearanceToDefaults();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) CancelAndClose(); };
        Loaded += (_, _) => ClampToCurrentWorkArea();

        SelectPage(0);
        Refresh(app.Options);
    }

    internal void SelectPage(int index)
    {
        if (index < 0 || index >= pages.Length) return;
        currentPageIndex = index;
        PageHost.Content = pages[index];
        ContentScroll.ScrollToTop();
        ResetAppearanceBtn.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateNavHighlight();
        if (index == 2) RebuildCategoryList();
        if (index == 5) UpdateStartupDiagnostics();
    }

    private void SafeDrag()
    {
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    private void ClampToCurrentWorkArea()
    {
        var work = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        var scale = VisualTreeHelper.GetDpi(this);
        double sx = scale.DpiScaleX > 0.1 ? scale.DpiScaleX : 1.0;
        double sy = scale.DpiScaleY > 0.1 ? scale.DpiScaleY : 1.0;
        double maxW = Math.Max(460, work.Width / sx - 16);
        double maxH = Math.Max(360, work.Height / sy - 16);
        if (Width > maxW) Width = maxW;
        if (Height > maxH) Height = maxH;
        double workLeft = work.Left / sx, workTop = work.Top / sy;
        Left = Math.Clamp(Left, workLeft, Math.Max(workLeft, workLeft + work.Width / sx - Width));
        Top = Math.Clamp(Top, workTop, Math.Max(workTop, workTop + work.Height / sy - Height));
    }

    private void BuildNavRail()
    {
        NavRail.Children.Clear();
        navButtons.Clear();
        for (int i = 0; i < NavItems.Length; i++)
        {
            int idx = i;
            var (title, iconPath) = NavItems[i];
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var icon = SurfaceKit.VectorIcon(iconPath, 15, SurfaceKit.Ink, 1.65);
            icon.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(icon);
            row.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center
            });

            var pill = new Border
            {
                Child = row,
                Height = 36,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 0, 10, 0),
                Margin = new Thickness(0, 2, 0, 2),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand
            };
            pill.MouseEnter += (_, _) => { if (currentPageIndex != idx) pill.Background = SurfaceKit.Over; };
            pill.MouseLeave += (_, _) => { if (currentPageIndex != idx) pill.Background = Brushes.Transparent; };
            pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; SelectPage(idx); };
            navButtons.Add(pill);
            NavRail.Children.Add(pill);
        }
    }

    private void UpdateNavHighlight()
    {
        for (int i = 0; i < navButtons.Count; i++)
        {
            bool active = i == currentPageIndex;
            navButtons[i].Background = active ? SurfaceKit.Over : Brushes.Transparent;
            navButtons[i].BorderBrush = active ? SurfaceKit.Edge : Brushes.Transparent;
            navButtons[i].BorderThickness = new Thickness(active ? 1 : 0);
        }
    }

    // --- Page 0: 外观 ---
    private UIElement BuildAppearancePage()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeading("配色模式"));

        var cardGrid = new UniformGrid { Columns = 3, Margin = new Thickness(-4, 0, -4, 14) };
        presetCards.Clear();
        foreach (var (mode, label) in ThemeCards)
        {
            var captured = mode;
            var card = BuildThemePreviewCard(captured, label);
            card.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (isHydrating) return;
                currentDraft = currentDraft with { ThemeMode = captured };
                ApplyDraftLive(coalesce: false);
                SyncAppearanceUiFromDraft();
            };
            presetCards[captured] = card;
            cardGrid.Children.Add(card);
        }
        stack.Children.Add(cardGrid);

        // 3 Sliders card
        var slidersCard = SectionCard();
        var sliderStack = new StackPanel();
        (opacitySlider, opacityValueText) = AddSliderRow(sliderStack, "底色不透明度", 0, 65,
            v => $"{v:0}% · {(v <= 0.5 ? "完全透明" : v <= 18 ? "通透玻璃" : v <= 42 ? "柔和磨砂" : "浓郁磨砂")}",
            v => { currentDraft = currentDraft with { BoxOpacity = v / 100.0 }; });
        (tintSlider, tintValueText) = AddSliderRow(sliderStack, "染色强度", 0, 100,
            v => $"{v:0}%",
            v => { currentDraft = currentDraft with { TintStrength = v / 100.0 }; });
        (borderSlider, borderValueText) = AddSliderRow(sliderStack, "边框强度", 0, 100,
            v => v <= 0.5 ? "0% · 无边" : $"{v:0}%",
            v => { currentDraft = currentDraft with { BorderStrength = v / 100.0 }; });
        slidersCard.Child = sliderStack;
        stack.Children.Add(slidersCard);

        // Custom color section (only shown when ThemeMode == Custom)
        customColorSection = SectionCard();
        var customStack = new StackPanel();
        customStack.Children.Add(new TextBlock
        {
            Text = "自定义底色与强调色",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        customGlassInput = BuildColorRow(customStack, "底色", GlassPresetHexes, glassSwatches, hex =>
        {
            currentDraft = currentDraft with { CustomGlassHex = hex };
            ApplyDraftLive(coalesce: false);
            RefreshPresetCardPreviews();
        });
        customAccentInput = BuildColorRow(customStack, "强调色", AccentPresetHexes, accentSwatches, hex =>
        {
            currentDraft = currentDraft with { CustomAccentHex = hex };
            ApplyDraftLive(coalesce: false);
            RefreshPresetCardPreviews();
        });
        customColorSection.Child = customStack;
        stack.Children.Add(customColorSection);

        var optCard = SectionCard();
        var optStack = new StackPanel();
        showBordersToggle = MakeToggle("显示细边框", checkedVal =>
        {
            currentDraft = currentDraft with { ShowBorders = checkedVal };
            ApplyDraftLive(coalesce: false);
        });
        lightFlyoutsToggle = MakeToggle("浅色菜单与弹窗", checkedVal =>
        {
            currentDraft = currentDraft with { LightFlyouts = checkedVal };
            ApplyDraftLive(coalesce: false);
            ApplyThemeChrome();
        });
        optStack.Children.Add(showBordersToggle);
        optStack.Children.Add(MakeHairline());
        optStack.Children.Add(lightFlyoutsToggle);
        optCard.Child = optStack;
        stack.Children.Add(optCard);

        return stack;
    }

    private Border BuildThemePreviewCard(DesktopThemeMode mode, string label)
    {
        var palette = WallpaperPaletteExtractor.ExtractPreviewPalette(
            app.CurrentDecodedWallpaper, mode,
            Math.Max(0.22, currentDraft.BoxOpacity), currentDraft.TintStrength, currentDraft.BorderStrength,
            App.TryParseHexColor(currentDraft.CustomGlassHex), App.TryParseHexColor(currentDraft.CustomAccentHex));

        var cardContent = new Grid();
        cardContent.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        cardContent.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var previewHost = new Border
        {
            CornerRadius = new CornerRadius(7),
            ClipToBounds = true,
            Tag = mode
        };
        RenderPreviewThumbnail(previewHost, mode, palette);
        Grid.SetRow(previewHost, 0);
        cardContent.Children.Add(previewHost);

        var labelRow = new DockPanel { Margin = new Thickness(2, 7, 2, 0) };
        var checkMark = SurfaceKit.VectorIcon("M4,12.5 L9.5,18 L20,6.5", 12, SurfaceKit.HighlightBlue, 2.3);
        checkMark.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(checkMark, Dock.Right);
        labelRow.Children.Add(checkMark);
        labelRow.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetRow(labelRow, 1);
        cardContent.Children.Add(labelRow);

        return new Border
        {
            Child = cardContent,
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(8),
            Margin = new Thickness(4),
            BorderThickness = new Thickness(1.5),
            BorderBrush = SurfaceKit.Edge,
            Background = SurfaceKit.Over,
            Cursor = Cursors.Hand,
            Tag = (previewHost, checkMark)
        };
    }

    private void RenderPreviewThumbnail(Border host, DesktopThemeMode mode, StagePalette palette)
    {
        // Miniature realistic desktop scene: wallpaper atmosphere + glass panel + accent indicator
        var wallBase = app.CurrentDecodedWallpaper?.FallbackColor ?? Color.FromRgb(44, 68, 102);
        var bgStart = mode == DesktopThemeMode.WallpaperLight
            ? Color.FromRgb(214, 224, 238)
            : WallpaperPaletteExtractor.BlendRgb(wallBase, palette.AccentColor, 0.35);
        var bgEnd = mode == DesktopThemeMode.WallpaperLight
            ? Color.FromRgb(178, 196, 218)
            : WallpaperPaletteExtractor.BlendRgb(Color.FromRgb(24, 30, 44), palette.GlassEnd, 0.55);
        host.Background = new LinearGradientBrush(bgStart, bgEnd, new Point(0, 0), new Point(1, 1));

        double previewAlpha = mode == DesktopThemeMode.MinimalTransparent ? 0.16 : 0.62;
        var glassBg = new LinearGradientBrush(
            Color.FromArgb((byte)(previewAlpha * 255), palette.GlassStart.R, palette.GlassStart.G, palette.GlassStart.B),
            Color.FromArgb((byte)(Math.Min(1, previewAlpha * 1.15) * 255), palette.GlassEnd.R, palette.GlassEnd.G, palette.GlassEnd.B),
            new Point(0, 0), new Point(0.5, 1));

        var inner = new Grid { Margin = new Thickness(6) };
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });

        var leftMini = new Border
        {
            CornerRadius = new CornerRadius(5),
            Background = glassBg,
            BorderBrush = new SolidColorBrush(palette.RimStart),
            BorderThickness = new Thickness(mode == DesktopThemeMode.MinimalTransparent ? 0.6 : 1),
            Padding = new Thickness(5)
        };
        var leftBars = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftBars.Children.Add(new Border
        {
            Height = 4, Width = 28, HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(palette.CardPrimaryInk), Margin = new Thickness(0, 0, 0, 4)
        });
        leftBars.Children.Add(new Border
        {
            Height = 3, Width = 20, HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(1.5), Background = new SolidColorBrush(palette.CardMutedInk)
        });
        leftMini.Child = leftBars;
        Grid.SetColumn(leftMini, 0);
        inner.Children.Add(leftMini);

        var rightMini = new Border
        {
            CornerRadius = new CornerRadius(5),
            Background = glassBg,
            BorderBrush = new SolidColorBrush(palette.RimStart),
            BorderThickness = new Thickness(mode == DesktopThemeMode.MinimalTransparent ? 0.6 : 1),
            Padding = new Thickness(5)
        };
        var rightStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        rightStack.Children.Add(new Border
        {
            Height = 4, Width = 34, HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(palette.CardPrimaryInk), Margin = new Thickness(0, 0, 0, 5)
        });
        rightStack.Children.Add(new Border
        {
            Height = 3.5, Width = 26, HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(palette.AccentColor)
        });
        rightMini.Child = rightStack;
        Grid.SetColumn(rightMini, 2);
        inner.Children.Add(rightMini);

        host.Child = inner;
    }

    private (Slider Slider, TextBlock ValueText) AddSliderRow(
        StackPanel parent, string label, double min, double max,
        Func<double, string> formatter, Action<double> onDraftUpdate)
    {
        var header = new DockPanel { Margin = new Thickness(0, 4, 0, 2) };
        var valText = new TextBlock
        {
            FontSize = 12,
            Foreground = SurfaceKit.Muted,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(valText, Dock.Right);
        header.Children.Add(valText);
        header.Children.Add(new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        parent.Children.Add(header);

        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            Style = (Style)Application.Current.FindResource("ModernSlider"),
            Margin = new Thickness(0, 0, 0, 6)
        };
        slider.ValueChanged += (_, _) =>
        {
            valText.Text = formatter(slider.Value);
            if (isHydrating) return;
            onDraftUpdate(slider.Value);
            ApplyDraftLive(coalesce: true);
        };
        slider.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (isHydrating) return;
            ApplyDraftLive(coalesce: false);
            RefreshPresetCardPreviews();
        };
        slider.LostMouseCapture += (_, _) =>
        {
            if (isHydrating) return;
            ApplyDraftLive(coalesce: false);
            RefreshPresetCardPreviews();
        };
        parent.Children.Add(slider);
        return (slider, valText);
    }

    private TextBox BuildColorRow(
        StackPanel parent, string label, string[] hexes,
        List<(string Hex, Border Swatch)> targetList, Action<string> onPicked)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 6) };
        var title = new TextBlock
        {
            Text = label,
            Width = 48,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(title, Dock.Left);
        row.Children.Add(title);

        var hexBox = SurfaceKit.Input();
        hexBox.Width = 84;
        hexBox.FontSize = 12;
        hexBox.Padding = new Thickness(7, 4, 7, 4);
        hexBox.MaxLength = 9;
        hexBox.LostFocus += (_, _) =>
        {
            if (isHydrating) return;
            if (App.TryParseHexColor(hexBox.Text) is not null)
                onPicked(hexBox.Text.Trim());
        };
        DockPanel.SetDock(hexBox, Dock.Right);
        row.Children.Add(hexBox);

        var swatches = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var h in hexes)
        {
            string captured = h;
            var sw = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Margin = new Thickness(0, 0, 6, 0),
                Background = SurfaceKit.ColorBrush(captured),
                BorderBrush = SurfaceKit.Edge,
                BorderThickness = new Thickness(1.5),
                Cursor = Cursors.Hand,
                ToolTip = captured
            };
            sw.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (isHydrating) return;
                hexBox.Text = captured;
                onPicked(captured);
            };
            targetList.Add((captured, sw));
            swatches.Children.Add(sw);
        }
        row.Children.Add(swatches);
        parent.Children.Add(row);
        return hexBox;
    }

    // --- Page 1: 桌面 ---
    private UIElement BuildDesktopPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeading("布局模式"));

        var modeCard = SectionCard();
        var seg = new UniformGrid { Columns = 2 };
        modeStageChip = MakeSegmentChip("三栏工作台", () =>
        {
            if (isHydrating) return;
            app.SetWorkspaceMode(WorkspaceMode.ThreeColumnStage);
            Refresh(app.Options);
        });
        modeClassicChip = MakeSegmentChip("经典分区", () =>
        {
            if (isHydrating) return;
            app.SetWorkspaceMode(WorkspaceMode.ClassicFences);
            Refresh(app.Options);
        });
        seg.Children.Add(modeStageChip);
        seg.Children.Add(modeClassicChip);
        modeCard.Child = seg;
        stack.Children.Add(modeCard);

        var opts = SectionCard();
        var s = new StackPanel();
        lockPositionsToggle = MakeToggle("锁定面板位置", v =>
        {
            app.Document.Stage.LockPositions = v;
            app.Apply();
            Refresh(app.Options);
        });
        snapAlignToggle = MakeToggle("拖动磁吸对齐", v => { app.Options.SnapAlign = v; app.Apply(); });
        desktopModeToggle = MakeToggle("桌面贴底", v => app.SetMode(v));
        nativeHiddenToggle = MakeToggle("隐藏原生桌面图标", v => app.SetNative(v));
        s.Children.Add(lockPositionsToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(snapAlignToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(desktopModeToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(nativeHiddenToggle);
        opts.Child = s;
        stack.Children.Add(opts);

        resetPosBtn = ActionButton("重置面板位置", () => app.ResetPositions());
        resetPosBtn.HorizontalAlignment = HorizontalAlignment.Left;
        stack.Children.Add(resetPosBtn);
        return stack;
    }

    // --- Page 2: 图标 ---
    private UIElement BuildIconsPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeading("工作台内容"));

        var card = SectionCard();
        var s = new StackPanel();

        railCountText = new TextBlock { FontSize = 12, Foreground = SurfaceKit.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        s.Children.Add(BuildActionRow("左侧图标栏", railCountText, "管理…", () => { app.ManageLeftRailInteractive(); Refresh(app.Options); }));
        s.Children.Add(MakeHairline());

        favCountText = new TextBlock { FontSize = 12, Foreground = SurfaceKit.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        s.Children.Add(BuildActionRow("常用应用", favCountText, "管理…", () => { app.ManageFavoritesInteractive(); Refresh(app.Options); }));
        s.Children.Add(MakeHairline());

        s.Children.Add(BuildActionRow("新建分类", null, "新建…", () => { app.AddFence(); RebuildCategoryList(); }));
        card.Child = s;
        stack.Children.Add(card);

        stack.Children.Add(SectionHeading("分类列表"));
        var catCard = SectionCard();
        categoryListPanel = new StackPanel();
        catCard.Child = categoryListPanel;
        stack.Children.Add(catCard);
        return stack;
    }

    private void RebuildCategoryList()
    {
        categoryListPanel.Children.Clear();
        bool first = true;
        foreach (var fence in app.Document.Fences)
        {
            if (!first) categoryListPanel.Children.Add(MakeHairline());
            first = false;
            var f = fence;
            var row = new DockPanel { Height = 36 };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var rename = ActionButton("重命名", () =>
            {
                if (EditorDialog.NameOf("重命名分类", f.Title) is { } next)
                {
                    f.Title = next;
                    app.RefreshItems();
                    RebuildCategoryList();
                }
            });
            rename.Padding = new Thickness(10, 4, 10, 4);
            btns.Children.Add(rename);
            if (app.Document.Fences.Count > 1)
            {
                var del = ActionButton("删除", () => { app.RemoveFenceByRecord(f); RebuildCategoryList(); });
                del.Padding = new Thickness(10, 4, 10, 4);
                btns.Children.Add(del);
            }
            DockPanel.SetDock(btns, Dock.Right);
            row.Children.Add(btns);
            row.Children.Add(new TextBlock { Text = f.Title, VerticalAlignment = VerticalAlignment.Center });
            categoryListPanel.Children.Add(row);
        }
    }

    // --- Page 3: 小组件 ---
    private UIElement BuildWidgetsPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeading("时钟与天气"));

        var card = SectionCard();
        var s = new StackPanel();
        showDateToggle = MakeToggle("时钟下方显示日期", v => app.SetWeatherDisplayOptions(showDate: v));
        showWeekdayToggle = MakeToggle("时钟下方显示星期", v => app.SetWeatherDisplayOptions(showWeekday: v));
        showCityToggle = MakeToggle("天气栏显示城市名", v => app.SetWeatherDisplayOptions(showCity: v));
        autoLocateToggle = MakeToggle("自动定位城市（IP 定位受代理影响）", v => app.SetWeatherAutoLocate(v));

        weatherStatusText = new TextBlock { FontSize = 12, Foreground = SurfaceKit.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        var weatherBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        weatherBtns.Children.Add(weatherStatusText);
        weatherBtns.Children.Add(ActionButton("选择城市…", () => { app.OpenWeatherCityPicker(); Refresh(app.Options); }));
        weatherBtns.Children.Add(ActionButton("刷新", () => _ = app.RefreshWeatherNowAsync()));
        var cityRow = new DockPanel { Height = 40 };
        DockPanel.SetDock(weatherBtns, Dock.Right);
        cityRow.Children.Add(weatherBtns);
        cityRow.Children.Add(new TextBlock { Text = "天气城市", VerticalAlignment = VerticalAlignment.Center });

        s.Children.Add(showDateToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(showWeekdayToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(showCityToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(autoLocateToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(cityRow);
        card.Child = s;
        stack.Children.Add(card);

        stack.Children.Add(SectionHeading("媒体播放器"));
        var mediaCard = SectionCard();
        showMediaToggle = MakeToggle("在右栏显示媒体播放器", v => app.SetShowMediaPlayer(v));
        mediaCard.Child = showMediaToggle;
        stack.Children.Add(mediaCard);
        return stack;
    }

    // --- Page 4: 常规 ---
    private UIElement BuildGeneralPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeading("启动与提醒"));

        var card = SectionCard();
        var s = new StackPanel();
        startupToggle = MakeToggle("开机自动启动", target =>
        {
            if (!StartupService.SetEnabled(target))
            {
                isHydrating = true;
                startupToggle.IsChecked = StartupService.IsEnabled();
                isHydrating = false;
                app.Warn("请使用发布版 DeskLattice.exe 开启开机自启。");
            }
        });
        inboxToggle = MakeToggle("新项目提醒", v => { app.Options.ShowInbox = v; app.Apply(); });
        s.Children.Add(startupToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(inboxToggle);
        card.Child = s;
        stack.Children.Add(card);

        stack.Children.Add(SectionHeading("速启快捷键"));
        var keyCard = SectionCard();
        var keyStack = new StackPanel();
        var chipWrap = new WrapPanel { Margin = new Thickness(-3, 0, -3, 8) };
        hotkeyChips.Clear();
        foreach (var chord in HotkeyChoices)
        {
            string captured = chord;
            var chip = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(3),
                BorderThickness = new Thickness(1),
                BorderBrush = SurfaceKit.Edge,
                Background = SurfaceKit.Over,
                Cursor = Cursors.Hand,
                Child = new TextBlock { Text = captured, FontSize = 12.5 }
            };
            chip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (isHydrating) return;
                if (!app.RegisterKey(captured))
                    MessageBox.Show(this, app.KeyFailure ?? "无法注册快捷键", "速启");
                UpdateHotkeyChipSelection();
            };
            hotkeyChips[captured] = chip;
            chipWrap.Children.Add(chip);
        }
        keyStack.Children.Add(chipWrap);
        var centerBtn = ActionButton("速启窗口居中", () => app.ResetSpotlightPosition());
        centerBtn.HorizontalAlignment = HorizontalAlignment.Left;
        keyStack.Children.Add(centerBtn);
        keyCard.Child = keyStack;
        stack.Children.Add(keyCard);

        return stack;
    }

    // --- Page 5: 高级 ---
    private UIElement BuildAdvancedPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeading("维护与恢复"));

        var actionGrid = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 14) };
        actionGrid.Children.Add(ActionButton("布局存档管理…", () => app.OpenProfiles()));
        actionGrid.Children.Add(ActionButton("桌面体检…", () => app.Audit()));
        actionGrid.Children.Add(ActionButton("完整重新扫描桌面", () => _ = app.Rescan()));
        actionGrid.Children.Add(ActionButton("刷新桌面显示与主题", () => app.RefreshDisplay()));
        stack.Children.Add(actionGrid);

        stack.Children.Add(SectionHeading("启动诊断"));
        var diagCard = SectionCard();
        var diagStack = new StackPanel();
        startupDiagText = new TextBlock
        {
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
            FontSize = 11.5,
            Foreground = SurfaceKit.Muted,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19
        };
        diagStack.Children.Add(startupDiagText);
        var refreshDiag = ActionButton("刷新诊断", UpdateStartupDiagnostics);
        refreshDiag.HorizontalAlignment = HorizontalAlignment.Left;
        refreshDiag.Margin = new Thickness(0, 8, 0, 0);
        diagStack.Children.Add(refreshDiag);
        diagCard.Child = diagStack;
        stack.Children.Add(diagCard);
        return stack;
    }

    private void UpdateStartupDiagnostics()
    {
        startupDiagText.Text = app.Metrics?.BuildDiagnosticsReport()
            ?? "当前实例未记录启动分段数据。";
    }

    // --- Live Draft / Commit / Cancel ---

    private void ApplyDraftLive(bool coalesce)
    {
        app.ApplyAppearanceDraftPreview(currentDraft, coalesce);
    }

    private void ResetAppearanceToDefaults()
    {
        currentDraft = AppearanceDraft.Defaults;
        ApplyDraftLive(coalesce: false);
        ApplyThemeChrome();
        SyncAppearanceUiFromDraft();
        RefreshPresetCardPreviews();
    }

    private void CommitAndClose()
    {
        committedOrCancelled = true;
        app.CommitAppearanceDraft(currentDraft);
        Close();
    }

    private void CancelAndClose()
    {
        committedOrCancelled = true;
        app.CancelAppearanceDraft(originalDraft);
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (!committedOrCancelled)
            app.CancelAppearanceDraft(originalDraft);
        base.OnClosed(e);
    }

    // --- Hydration (strictly side-effect free!) ---

    internal void Refresh(Settings settings)
    {
        isHydrating = true;
        try
        {
            ApplyThemeChrome();
            SyncAppearanceUiFromDraft();

            bool isStage = settings.WorkspaceMode == WorkspaceMode.ThreeColumnStage;
            SetChipActive(modeStageChip, isStage);
            SetChipActive(modeClassicChip, !isStage);
            lockPositionsToggle.IsEnabled = isStage;
            lockPositionsToggle.IsChecked = app.Document.Stage.LockPositions;
            snapAlignToggle.IsChecked = settings.SnapAlign;
            desktopModeToggle.IsChecked = settings.HostMode == HostMode.DesktopZOrder;
            nativeHiddenToggle.IsChecked = app.IsTakeoverActive;
            resetPosBtn.IsEnabled = !isStage || !app.Document.Stage.LockPositions;

            railCountText.Text = $"{app.Document.Stage.LeftRailSlots.Count} / {LeftRailService.TargetSlotCount}";
            favCountText.Text = $"{app.Document.Stage.Favorites.Count} 项";

            var w = app.Document.Stage.Weather;
            showDateToggle.IsChecked = w.ShowDate;
            showWeekdayToggle.IsChecked = w.ShowWeekday;
            showCityToggle.IsChecked = w.ShowCityName;
            autoLocateToggle.IsChecked = w.AutoLocate;
            showMediaToggle.IsChecked = app.Document.Stage.ShowMediaPlayer;
            string currentCity = app.Weather?.Current?.CityName
                ?? (!string.IsNullOrWhiteSpace(w.CityName) ? w.CityName : (w.AutoLocate ? (w.LastAutoCityName ?? "自动定位") : "未设置"));
            weatherStatusText.Text = currentCity;

            startupToggle.IsChecked = StartupService.IsEnabled();
            inboxToggle.IsChecked = settings.ShowInbox;
            UpdateHotkeyChipSelection();
            if (currentPageIndex == 2) RebuildCategoryList();
            if (currentPageIndex == 5) UpdateStartupDiagnostics();
        }
        finally
        {
            isHydrating = false;
        }
    }

    private void SyncAppearanceUiFromDraft()
    {
        bool prev = isHydrating;
        isHydrating = true;
        try
        {
            opacitySlider.Value = Math.Round(currentDraft.BoxOpacity * 100);
            tintSlider.Value = Math.Round(currentDraft.TintStrength * 100);
            borderSlider.Value = Math.Round(currentDraft.BorderStrength * 100);
            showBordersToggle.IsChecked = currentDraft.ShowBorders;
            lightFlyoutsToggle.IsChecked = currentDraft.LightFlyouts;

            customColorSection.Visibility = currentDraft.ThemeMode == DesktopThemeMode.Custom
                ? Visibility.Visible : Visibility.Collapsed;
            customGlassInput.Text = currentDraft.CustomGlassHex ?? "#1C2436";
            customAccentInput.Text = currentDraft.CustomAccentHex ?? "#6AA9FF";

            foreach (var (mode, card) in presetCards)
            {
                bool active = currentDraft.ThemeMode == mode;
                card.BorderBrush = active ? SurfaceKit.HighlightBlue : SurfaceKit.Edge;
                card.BorderThickness = new Thickness(active ? 2 : 1);
                if (card.Tag is (Border _, UIElement check))
                    check.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            }
            UpdateSwatchHighlight(glassSwatches, currentDraft.CustomGlassHex);
            UpdateSwatchHighlight(accentSwatches, currentDraft.CustomAccentHex);
        }
        finally
        {
            isHydrating = prev;
        }
    }

    private void RefreshPresetCardPreviews()
    {
        foreach (var (mode, card) in presetCards)
        {
            if (card.Tag is not (Border previewHost, UIElement _)) continue;
            var palette = WallpaperPaletteExtractor.ExtractPreviewPalette(
                app.CurrentDecodedWallpaper, mode,
                Math.Max(0.22, currentDraft.BoxOpacity), currentDraft.TintStrength, currentDraft.BorderStrength,
                App.TryParseHexColor(currentDraft.CustomGlassHex), App.TryParseHexColor(currentDraft.CustomAccentHex));
            RenderPreviewThumbnail(previewHost, mode, palette);
        }
    }

    private static void UpdateSwatchHighlight(List<(string Hex, Border Swatch)> swatches, string? currentHex)
    {
        foreach (var (hex, sw) in swatches)
        {
            bool match = string.Equals(hex, currentHex, StringComparison.OrdinalIgnoreCase);
            sw.BorderBrush = match ? SurfaceKit.HighlightBlue : SurfaceKit.Edge;
            sw.BorderThickness = new Thickness(match ? 2.5 : 1.5);
        }
    }

    private void UpdateHotkeyChipSelection()
    {
        string? active = app.ActiveKey ?? app.Options.SpotlightHotkey;
        foreach (var (chord, chip) in hotkeyChips)
            SetChipActive(chip, string.Equals(chord, active, StringComparison.OrdinalIgnoreCase));
    }

    private static void SetChipActive(Border chip, bool active)
    {
        chip.BorderBrush = active ? SurfaceKit.HighlightBlue : SurfaceKit.Edge;
        chip.BorderThickness = new Thickness(active ? 1.5 : 1);
        chip.Background = active
            ? SurfaceKit.ColorBrush(SurfaceKit.IsLight ? "#182563EB" : "#266AA9FF")
            : SurfaceKit.Over;
    }

    private void ApplyThemeChrome()
    {
        SurfaceKit.SyncMenuResources();
        OuterFrame.Background = SurfaceKit.Surface;
        OuterFrame.BorderBrush = SurfaceKit.Edge;
        Foreground = SurfaceKit.Ink;
        TextElement.SetForeground(OuterFrame, SurfaceKit.Ink);
        TitleBar.Foreground = SurfaceKit.Ink;
        Tag = SurfaceKit.AccentInk;
        TopDivider.Background = SurfaceKit.Divider;
        NavDivider.Background = SurfaceKit.Divider;
        BottomDivider.Background = SurfaceKit.Divider;
        UpdateNavHighlight();
    }

    // --- UI Builders ---

    private static TextBlock SectionHeading(string title) => new()
    {
        Text = title,
        FontSize = 12.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = SurfaceKit.Muted,
        Margin = new Thickness(2, 0, 0, 8)
    };

    private static Border SectionCard() => new()
    {
        CornerRadius = new CornerRadius(12),
        BorderThickness = new Thickness(1),
        BorderBrush = SurfaceKit.Edge,
        Background = SurfaceKit.Over,
        Padding = new Thickness(14, 6, 14, 6),
        Margin = new Thickness(0, 0, 0, 14)
    };

    private static Border MakeHairline() => new()
    {
        Height = 1,
        Background = SurfaceKit.Divider,
        Margin = new Thickness(0, 2, 0, 2)
    };

    private CheckBox MakeToggle(string label, Action<bool> onUserToggle)
    {
        var box = new CheckBox
        {
            Content = label,
            Style = (Style)FindResource("ToggleSwitch")
        };
        box.Click += (_, _) =>
        {
            if (isHydrating) return;
            onUserToggle(box.IsChecked == true);
        };
        return box;
    }

    private Border MakeSegmentChip(string title, Action onClick)
    {
        var chip = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(3),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        return chip;
    }

    private Button ActionButton(string label, Action onClick)
    {
        var btn = new Button
        {
            Content = label,
            Style = (Style)Application.Current.FindResource("SoftButton"),
            Background = SurfaceKit.Over,
            BorderBrush = SurfaceKit.Edge,
            BorderThickness = new Thickness(1),
            Foreground = SurfaceKit.Ink,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(3)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private DockPanel BuildActionRow(string title, UIElement? status, string buttonLabel, Action onClick)
    {
        var row = new DockPanel { Height = 40 };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (status is not null) right.Children.Add(status);
        right.Children.Add(ActionButton(buttonLabel, onClick));
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        row.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        return row;
    }
}
