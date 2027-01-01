using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using DeskFlow.Services;

namespace DeskFlow.UI;

public partial class SettingsWindow : Window
{
    private sealed record LanguageOption(string Code, string Label);

    private readonly App app;
    private AppearanceDraft originalDraft;
    private AppearanceDraft currentDraft;

    private readonly List<Border> navButtons = [];
    private readonly List<Border> navIndicators = [];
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
    private Border modeSidebarChip = null!;
    private TextBlock iconsTitle = null!;
    private readonly List<UIElement> stageOnly = [];
    private readonly List<UIElement> columnsOnly = [];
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
    private TextBlock translationStatusText = null!;

    // General controls
    private ComboBox languageCombo = null!;
    private CheckBox startupToggle = null!;
    private CheckBox inboxToggle = null!;
    private readonly Dictionary<string, Border> hotkeyChips = new(StringComparer.OrdinalIgnoreCase);

    // Advanced controls
    private TextBlock startupDiagText = null!;

    private static readonly (string Key, string IconPath)[] NavItems =
    [
        ("settings.nav.appearance", "M12,3 A9,9 0 1,0 21,12 C21,10.5 19.8,9.5 18.2,9.5 H16 A2,2 0 0,1 14,7.5 V5.2 C14,4 13.1,3 12,3 Z"),
        ("settings.nav.desktop", "M4,5 H20 V16 H4 Z M9,20 H15 M12,16 V20"),
        ("settings.nav.icons", "M5,5 H10 V10 H5 Z M14,5 H19 V10 H14 Z M5,14 H10 V19 H5 Z M14,14 H19 V19 H14 Z"),
        ("settings.nav.widgets", "M12,6 V12 L16,14 M12,3 A9,9 0 1,0 12,21 A9,9 0 1,0 12,3 Z"),
        ("settings.nav.general", "M12,8.5 A3.5,3.5 0 1,0 12,15.5 A3.5,3.5 0 1,0 12,8.5 Z M12,3 V5.5 M12,18.5 V21 M3,12 H5.5 M18.5,12 H21"),
        ("settings.nav.advanced", "M14.7,6.3 A4,4 0 0,0 9.5,11.5 L4.5,16.5 L7.5,19.5 L12.5,14.5 A4,4 0 0,0 17.7,9.3 L15.5,11.5 L12.5,8.5 Z")
    ];

    private static readonly (DesktopThemeMode Mode, string LabelKey)[] ThemeCards =
    [
        (DesktopThemeMode.WallpaperAuto, "theme.auto"),
        (DesktopThemeMode.WallpaperDark, "theme.dark"),
        (DesktopThemeMode.WallpaperLight, "theme.light"),
        (DesktopThemeMode.WallpaperVivid, "theme.vivid"),
        (DesktopThemeMode.MinimalTransparent, "theme.minimal"),
        (DesktopThemeMode.Custom, "theme.custom")
    ];

    private static readonly string[] GlassPresetHexes =
        ["#1C2436", "#182220", "#2A1F1C", "#231E2E", "#19191C", "#EDEFF4", "#F4ECE4", "#E5F0EC"];

    private static readonly string[] AccentPresetHexes =
        ["#6AA9FF", "#54C799", "#F59E56", "#C084FC", "#F472B6", "#38BDF8", "#FACC15", "#94A3B8"];

    private static readonly string[] HotkeyChoices =
        ["Alt+Space", "Ctrl+Space", "Ctrl+Alt+Space", "Ctrl+Shift+Space", "Alt+Q", "Ctrl+Alt+F"];

    internal int SelectedPageIndex => currentPageIndex;
    internal AppearanceDraft OriginalDraft => originalDraft;
    internal AppearanceDraft CurrentDraft => currentDraft;

    internal SettingsWindow(App app)
        : this(app, AppearanceDraft.FromSettings(app.Options), AppearanceDraft.FromSettings(app.Options))
    {
    }

    internal SettingsWindow(App app, AppearanceDraft original, AppearanceDraft current)
    {
        this.app = app;
        originalDraft = original;
        currentDraft = current;

        InitializeComponent();
        Title = I18n.T("app.settings_title");
        TitleBar.Text = I18n.T("app.settings_title");
        Dismiss.ToolTip = I18n.T("app.close");
        CancelBtn.Content = I18n.T("app.cancel");
        DoneBtn.Content = I18n.T("app.done");
        ResetAppearanceBtn.Content = I18n.T("settings.reset_appearance");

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

    internal void CloseForLanguageRebuild()
    {
        committedOrCancelled = true;
        Close();
    }

    internal void SelectPage(int index)
    {
        if (index < 0 || index >= pages.Length) return;
        if (index == 3 && app.Options.WorkspaceMode == WorkspaceMode.ClassicFences) index = 1;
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
        navIndicators.Clear();
        for (int i = 0; i < NavItems.Length; i++)
        {
            int idx = i;
            var (key, iconPath) = NavItems[i];
            string title = I18n.T(key);
            var indicator = new Border
            {
                Width = 3,
                Height = 16,
                CornerRadius = new CornerRadius(1.5),
                Background = SurfaceKit.HighlightBlue,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                Visibility = Visibility.Hidden
            };
            DockPanel.SetDock(indicator, Dock.Left);

            var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(indicator);
            var icon = SurfaceKit.VectorIcon(iconPath, 15, SurfaceKit.Ink, 1.65);
            icon.Margin = new Thickness(0, 0, 9, 0);
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            row.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            var pill = new Border
            {
                Child = row,
                Height = 36,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4, 0, 10, 0),
                Margin = new Thickness(0, 2, 0, 2),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = title
            };
            pill.MouseEnter += (_, _) => { if (currentPageIndex != idx) pill.Background = SurfaceKit.Over; };
            pill.MouseLeave += (_, _) => { if (currentPageIndex != idx) pill.Background = Brushes.Transparent; };
            pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; SelectPage(idx); };
            navButtons.Add(pill);
            navIndicators.Add(indicator);
            NavRail.Children.Add(pill);
        }
    }

    private void UpdateNavHighlight()
    {
        for (int i = 0; i < navButtons.Count; i++)
        {
            bool active = i == currentPageIndex;
            navButtons[i].Background = active ? SurfaceKit.Over : Brushes.Transparent;
            navIndicators[i].Background = SurfaceKit.HighlightBlue;
            navIndicators[i].Visibility = active ? Visibility.Visible : Visibility.Hidden;
        }
    }

    // --- Page 0: Appearance ---
    private UIElement BuildAppearancePage()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeading(I18n.T("settings.color_mode")));

        var cardGrid = new UniformGrid { Columns = 3, Margin = new Thickness(-4, 0, -4, 14) };
        presetCards.Clear();
        foreach (var (mode, labelKey) in ThemeCards)
        {
            var captured = mode;
            var card = BuildThemePreviewCard(captured, I18n.T(labelKey));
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

        var slidersCard = SectionCard();
        var sliderStack = new StackPanel();
        (opacitySlider, opacityValueText) = AddSliderRow(sliderStack, I18n.T("settings.opacity"), 0, 65,
            v => $"{v:0}% · {(v <= 0.5 ? I18n.T("settings.opacity_clear") : v <= 18 ? I18n.T("settings.opacity_glass") : v <= 42 ? I18n.T("settings.opacity_soft") : I18n.T("settings.opacity_rich"))}",
            v => { currentDraft = currentDraft with { BoxOpacity = v / 100.0 }; });
        (tintSlider, tintValueText) = AddSliderRow(sliderStack, I18n.T("settings.tint_strength"), 0, 100,
            v => $"{v:0}%",
            v => { currentDraft = currentDraft with { TintStrength = v / 100.0 }; });
        (borderSlider, borderValueText) = AddSliderRow(sliderStack, I18n.T("settings.border_strength"), 0, 100,
            v => v <= 0.5 ? I18n.T("settings.border_none") : $"{v:0}%",
            v => { currentDraft = currentDraft with { BorderStrength = v / 100.0 }; });
        slidersCard.Child = sliderStack;
        stack.Children.Add(slidersCard);

        customColorSection = SectionCard();
        var customStack = new StackPanel();
        customStack.Children.Add(new TextBlock
        {
            Text = I18n.T("settings.custom_colors"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        customGlassInput = BuildColorRow(customStack, I18n.T("settings.glass_color"), GlassPresetHexes, glassSwatches, hex =>
        {
            currentDraft = currentDraft with { CustomGlassHex = hex };
            ApplyDraftLive(coalesce: false);
            RefreshPresetCardPreviews();
        });
        customAccentInput = BuildColorRow(customStack, I18n.T("settings.accent_color"), AccentPresetHexes, accentSwatches, hex =>
        {
            currentDraft = currentDraft with { CustomAccentHex = hex };
            ApplyDraftLive(coalesce: false);
            RefreshPresetCardPreviews();
        });
        customColorSection.Child = customStack;
        stack.Children.Add(customColorSection);

        var optCard = SectionCard();
        var optStack = new StackPanel();
        showBordersToggle = MakeToggle(I18n.T("settings.show_borders"), checkedVal =>
        {
            currentDraft = currentDraft with { ShowBorders = checkedVal };
            ApplyDraftLive(coalesce: false);
        });
        lightFlyoutsToggle = MakeToggle(I18n.T("settings.light_flyouts"), checkedVal =>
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
            TextTrimming = TextTrimming.CharacterEllipsis,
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
            ToolTip = label,
            Tag = (previewHost, checkMark)
        };
    }

    private void RenderPreviewThumbnail(Border host, DesktopThemeMode mode, StagePalette palette)
    {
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
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        DockPanel.SetDock(valText, Dock.Right);
        header.Children.Add(valText);
        header.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        });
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
            MinWidth = 64,
            Margin = new Thickness(0, 0, 8, 0),
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = label
        };
        DockPanel.SetDock(title, Dock.Left);
        row.Children.Add(title);

        var hexBox = SurfaceKit.Input();
        hexBox.Width = 84;
        hexBox.MinHeight = 28;
        hexBox.Height = 28;
        hexBox.FontSize = 12;
        hexBox.Padding = new Thickness(7, 3, 7, 3);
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
                Margin = new Thickness(0, 0, 5, 0),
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

    // --- Page 1: Desktop ---
    private UIElement BuildDesktopPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeading(I18n.T("tray.layout")));

        var modeCard = SectionCard();
        var seg = new UniformGrid { Columns = 3 };
        modeSidebarChip = MakeSegmentChip(I18n.T("layout.sidebar"), () =>
        {
            if (!isHydrating) { app.SelectStage(true); Refresh(app.Options); }
        });
        modeStageChip = MakeSegmentChip(I18n.T("layout.columns"), () =>
        {
            if (isHydrating) return;
            app.SelectStage(false);
            Refresh(app.Options);
        });
        modeClassicChip = MakeSegmentChip(ProfileService.FreeLayoutName, () =>
        {
            if (isHydrating) return;
            app.SetWorkspaceMode(WorkspaceMode.ClassicFences);
            Refresh(app.Options);
        });
        seg.Children.Add(modeSidebarChip);
        seg.Children.Add(modeStageChip);
        seg.Children.Add(modeClassicChip);
        modeCard.Child = seg;
        stack.Children.Add(modeCard);

        var opts = SectionCard();
        var s = new StackPanel();
        lockPositionsToggle = MakeToggle(I18n.T("tray.lock_positions"), v =>
        {
            if (app.Document.Stage.LockPositions != v) app.TogglePositionLock();
        });
        snapAlignToggle = MakeToggle(I18n.T("settings.snap_align"), v => { app.Options.SnapAlign = v; app.Apply(); });
        desktopModeToggle = MakeToggle(I18n.T("tray.desktop_bottom"), v => app.SetMode(v));
        nativeHiddenToggle = MakeToggle(I18n.T("settings.hide_native"), v => app.SetNative(v));
        s.Children.Add(lockPositionsToggle);
        s.Children.Add(MakeHairline());
        stageOnly.AddRange([lockPositionsToggle, s.Children[1]]);
        s.Children.Add(snapAlignToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(desktopModeToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(nativeHiddenToggle);
        opts.Child = s;
        stack.Children.Add(opts);

        resetPosBtn = ActionButton(I18n.T("tray.reset_stage_pos"), () => app.ResetPositions());
        resetPosBtn.HorizontalAlignment = HorizontalAlignment.Left;
        stack.Children.Add(resetPosBtn);
        return stack;
    }

    // --- Page 2: Icons ---
    private UIElement BuildIconsPage()
    {
        var stack = new StackPanel();
        iconsTitle = SectionHeading(I18n.T("tray.layout"));
        stack.Children.Add(iconsTitle);

        var card = SectionCard();
        var s = new StackPanel();

        railCountText = new TextBlock { FontSize = 12, Foreground = SurfaceKit.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        s.Children.Add(BuildActionRow(I18n.T("settings.left_rail"), railCountText, () => { app.ManageLeftRailInteractive(); Refresh(app.Options); }));
        s.Children.Add(MakeHairline());

        columnsOnly.AddRange([s.Children[0], s.Children[1]]);
        favCountText = new TextBlock { FontSize = 12, Foreground = SurfaceKit.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        s.Children.Add(BuildActionRow(I18n.T("settings.favorites"), favCountText, () => { app.ManageFavoritesInteractive(); Refresh(app.Options); }));
        s.Children.Add(MakeHairline());

        stageOnly.AddRange([s.Children[2], s.Children[3]]);
        s.Children.Add(BuildActionRow(I18n.T("settings.category_preview"), null, () => { app.PreviewCategories(); Refresh(app.Options); RebuildCategoryList(); }));
        s.Children.Add(MakeHairline());
        s.Children.Add(BuildActionRow(I18n.T("settings.new_category"), null, () => { app.AddFence(); RebuildCategoryList(); }));
        card.Child = s;
        stack.Children.Add(card);

        stack.Children.Add(SectionHeading(I18n.T("settings.category_list")));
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
            string displayTitle = I18n.CategoryTitle(f);
            var dock = new DockPanel();
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var rename = ActionButton(I18n.T("app.rename"), () =>
            {
                if (EditorDialog.NameOf(I18n.T("dialog.rename_category_title"), I18n.CategoryTitle(f)) is { } next)
                {
                    f.Title = next;
                    app.RefreshItems();
                    RebuildCategoryList();
                }
            });
            rename.MinHeight = 26;
            rename.Padding = new Thickness(10, 3, 10, 3);
            btns.Children.Add(rename);
            if (app.Document.Fences.Count > 1)
            {
                var del = ActionButton(I18n.T("app.delete"), () => { app.RemoveFenceByRecord(f); RebuildCategoryList(); }, danger: true);
                del.MinHeight = 26;
                del.Padding = new Thickness(10, 3, 10, 3);
                btns.Children.Add(del);
            }
            DockPanel.SetDock(btns, Dock.Right);
            dock.Children.Add(btns);
            dock.Children.Add(new TextBlock
            {
                Text = displayTitle,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                ToolTip = displayTitle
            });
            var rowWrap = new Border
            {
                Height = 38,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 0, 6, 0),
                Margin = new Thickness(-8, 0, -8, 0),
                Background = Brushes.Transparent,
                Child = dock
            };
            rowWrap.MouseEnter += (_, _) => rowWrap.Background = SurfaceKit.Over;
            rowWrap.MouseLeave += (_, _) => rowWrap.Background = Brushes.Transparent;
            categoryListPanel.Children.Add(rowWrap);
        }
    }

    // --- Page 3: Widgets ---
    private UIElement BuildWidgetsPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeading(I18n.T("settings.clock_weather")));

        var card = SectionCard();
        var s = new StackPanel();
        showDateToggle = MakeToggle(I18n.T("settings.show_date"), v => app.SetWeatherDisplayOptions(showDate: v));
        showWeekdayToggle = MakeToggle(I18n.T("settings.show_weekday"), v => app.SetWeatherDisplayOptions(showWeekday: v));
        showCityToggle = MakeToggle(I18n.T("settings.show_city"), v => app.SetWeatherDisplayOptions(showCity: v));
        autoLocateToggle = MakeToggle(I18n.T("settings.auto_locate"), v => app.SetWeatherAutoLocate(v));

        weatherStatusText = new TextBlock { FontSize = 12, Foreground = SurfaceKit.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis };
        var refreshWeatherBtn = new Button
        {
            Style = Application.Current?.TryFindResource("SoftButton") as Style,
            Content = SurfaceKit.VectorIcon("M20,12 A8,8 0 1,1 17.6,6.3 M20,4 V9 H15", 13.5, SurfaceKit.Ink, 1.75),
            Width = 28,
            Height = 28,
            MinHeight = 28,
            Padding = new Thickness(0),
            Margin = new Thickness(8, 0, 0, 0),
            Background = SurfaceKit.Over,
            BorderBrush = SurfaceKit.Edge,
            BorderThickness = new Thickness(1),
            ToolTip = I18n.T("app.refresh")
        };
        AutomationProperties.SetName(refreshWeatherBtn, I18n.T("app.refresh"));
        refreshWeatherBtn.Click += (_, _) => _ = app.RefreshWeatherNowAsync();

        var cityRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        cityRight.Children.Add(weatherStatusText);
        cityRight.Children.Add(SurfaceKit.VectorIcon("M9,5 L15.5,12 L9,19", 11.5, SurfaceKit.Muted, 1.8));
        cityRight.Children.Add(refreshWeatherBtn);

        var cityDock = new DockPanel();
        DockPanel.SetDock(cityRight, Dock.Right);
        cityDock.Children.Add(cityRight);
        cityDock.Children.Add(new TextBlock
        {
            Text = I18n.T("settings.weather_city"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = I18n.T("settings.choose_city")
        });
        var cityRow = WrapClickableRow(cityDock, I18n.T("settings.choose_city"), () =>
        {
            app.OpenWeatherCityPicker();
            Refresh(app.Options);
        });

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

        stack.Children.Add(SectionHeading(I18n.T("settings.media_player")));
        var mediaCard = SectionCard();
        var ms = new StackPanel();
        showMediaToggle = MakeToggle(I18n.T("tray.show_media"), v => app.SetShowMediaPlayer(v));
        ms.Children.Add(showMediaToggle);
        ms.Children.Add(MakeHairline());

        translationStatusText = new TextBlock { FontSize = 12, Foreground = SurfaceKit.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), MaxWidth = 150, TextTrimming = TextTrimming.CharacterEllipsis };
        ms.Children.Add(BuildActionRow(I18n.T("settings.lyrics_translation"), translationStatusText, () =>
        {
            app.OpenTranslationSettings();
            Refresh(app.Options);
        }));
        ms.Children.Add(MakeHairline());
        ms.Children.Add(BuildActionRow(I18n.T("lyrics.mgr.title"), null, () =>
        {
            app.OpenLyricsSourcesSettings();
            Refresh(app.Options);
        }));
        ms.Children.Add(MakeHairline());
        ms.Children.Add(BuildActionRow(I18n.T("trans.cache.title"), null, () =>
        {
            app.OpenTranslationCacheSettings();
        }));
        mediaCard.Child = ms;
        stack.Children.Add(mediaCard);
        return stack;
    }

    // --- Page 4: General (Language + Startup & Notifications + Hotkey) ---
    private UIElement BuildGeneralPage()
    {
        var stack = new StackPanel();

        var card = SectionCard();
        var s = new StackPanel();

        var langOptions = new List<LanguageOption>
        {
            new(I18n.AutoCode, I18n.T("settings.language_auto"))
        };
        foreach (var lang in I18n.SupportedLanguages)
            langOptions.Add(new LanguageOption(lang.Code, lang.NativeName));

        languageCombo = new ComboBox
        {
            ItemsSource = langOptions,
            DisplayMemberPath = nameof(LanguageOption.Label),
            SelectedValuePath = nameof(LanguageOption.Code),
            Width = 196,
            Height = 32,
            VerticalAlignment = VerticalAlignment.Center
        };
        languageCombo.SelectionChanged += (_, _) =>
        {
            if (isHydrating) return;
            if (languageCombo.SelectedValue is string code)
                app.SetUiLanguage(code);
        };
        var langDock = new DockPanel();
        DockPanel.SetDock(languageCombo, Dock.Right);
        langDock.Children.Add(languageCombo);
        langDock.Children.Add(new TextBlock
        {
            Text = I18n.T("settings.language_label"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = I18n.T("settings.language_label")
        });
        var langRow = WrapClickableRow(langDock, I18n.T("settings.language_label"), () =>
        {
            languageCombo.IsDropDownOpen = !languageCombo.IsDropDownOpen;
        }, height: 42);

        startupToggle = MakeToggle(I18n.T("settings.autostart"), target =>
        {
            if (!StartupService.SetEnabled(target))
            {
                isHydrating = true;
                startupToggle.IsChecked = StartupService.IsEnabled();
                isHydrating = false;
                app.Warn(I18n.T("settings.autostart_release_only"));
            }
        });
        inboxToggle = MakeToggle(I18n.T("settings.inbox_notify"), v => { app.Options.ShowInbox = v; app.Apply(); });

        s.Children.Add(langRow);
        s.Children.Add(MakeHairline());
        s.Children.Add(startupToggle);
        s.Children.Add(MakeHairline());
        s.Children.Add(inboxToggle);
        card.Child = s;
        stack.Children.Add(card);

        stack.Children.Add(SectionHeading(I18n.T("settings.hotkey_section")));
        var keyCard = SectionCard();
        var keyStack = new StackPanel();
        var chipWrap = new WrapPanel { Margin = new Thickness(-3, 2, -3, 8) };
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
                    SurfaceKit.Alert(this, app.KeyFailure ?? I18n.T("settings.hotkey_failed"), I18n.T("tray.search"));
                UpdateHotkeyChipSelection();
            };
            hotkeyChips[captured] = chip;
            chipWrap.Children.Add(chip);
        }
        keyStack.Children.Add(chipWrap);
        var centerBtn = ActionButton(I18n.T("settings.center_spotlight"), () => app.ResetSpotlightPosition());
        centerBtn.HorizontalAlignment = HorizontalAlignment.Left;
        keyStack.Children.Add(centerBtn);
        keyCard.Child = keyStack;
        stack.Children.Add(keyCard);

        return stack;
    }

    // --- Page 5: Advanced ---
    private UIElement BuildAdvancedPage()
    {
        var stack = new StackPanel();
        stack.Children.Add(SectionHeading(I18n.T("settings.maintenance")));

        var maintCard = SectionCard();
        var ms = new StackPanel();
        ms.Children.Add(BuildActionRow(I18n.T("settings.manage_profiles"), null, () => app.OpenProfiles()));
        ms.Children.Add(MakeHairline());
        ms.Children.Add(BuildActionRow(I18n.T("tray.audit"), null, () => app.Audit()));
        ms.Children.Add(MakeHairline());
        ms.Children.Add(BuildActionRow(I18n.T("settings.rescan_desktop"), null, () => _ = app.Rescan()));
        ms.Children.Add(MakeHairline());
        ms.Children.Add(BuildActionRow(I18n.T("settings.refresh_theme"), null, () => app.RefreshDisplay()));
        maintCard.Child = ms;
        stack.Children.Add(maintCard);

        var diagHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var refreshDiag = ActionButton(I18n.T("settings.refresh_diag"), UpdateStartupDiagnostics);
        refreshDiag.MinHeight = 26;
        refreshDiag.Padding = new Thickness(10, 3, 10, 3);
        refreshDiag.Margin = new Thickness(0);
        DockPanel.SetDock(refreshDiag, Dock.Right);
        diagHeader.Children.Add(refreshDiag);
        var diagHeading = SectionHeading(I18n.T("settings.startup_diag"));
        diagHeading.Margin = new Thickness(2, 0, 8, 0);
        diagHeading.VerticalAlignment = VerticalAlignment.Center;
        diagHeader.Children.Add(diagHeading);
        stack.Children.Add(diagHeader);

        var diagCard = SectionCard();
        startupDiagText = new TextBlock
        {
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
            FontSize = 11.5,
            Foreground = SurfaceKit.Muted,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
            Margin = new Thickness(0, 4, 0, 4)
        };
        diagCard.Child = startupDiagText;
        stack.Children.Add(diagCard);
        return stack;
    }

    private void UpdateStartupDiagnostics()
    {
        startupDiagText.Text = app.Metrics?.BuildDiagnosticsReport()
            ?? I18n.T("settings.no_diag");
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
            var live = AppearanceDraft.FromSettings(settings);
            if (live != currentDraft)
            {
                originalDraft = originalDraft with
                {
                    ThemeMode = live.ThemeMode != currentDraft.ThemeMode ? live.ThemeMode : originalDraft.ThemeMode,
                    BoxOpacity = live.BoxOpacity != currentDraft.BoxOpacity ? live.BoxOpacity : originalDraft.BoxOpacity,
                    ShowBorders = live.ShowBorders != currentDraft.ShowBorders ? live.ShowBorders : originalDraft.ShowBorders,
                    TintStrength = live.TintStrength != currentDraft.TintStrength ? live.TintStrength : originalDraft.TintStrength,
                    BorderStrength = live.BorderStrength != currentDraft.BorderStrength ? live.BorderStrength : originalDraft.BorderStrength,
                    CustomGlassHex = live.CustomGlassHex != currentDraft.CustomGlassHex ? live.CustomGlassHex : originalDraft.CustomGlassHex,
                    CustomAccentHex = live.CustomAccentHex != currentDraft.CustomAccentHex ? live.CustomAccentHex : originalDraft.CustomAccentHex,
                    LightFlyouts = live.LightFlyouts != currentDraft.LightFlyouts ? live.LightFlyouts : originalDraft.LightFlyouts
                };
                currentDraft = live;
            }
            ApplyThemeChrome();
            SyncAppearanceUiFromDraft();

            bool isStage = settings.WorkspaceMode == WorkspaceMode.ThreeColumnStage;
            SetChipActive(modeSidebarChip, isStage && app.Sidebar);
            SetChipActive(modeStageChip, isStage && !app.Sidebar);
            iconsTitle.Text = ProfileService.LayoutName(app.Document);
            resetPosBtn.Content = isStage ? I18n.T("tray.reset_stage_pos") : I18n.T("tray.reset_fence_pos");
            foreach (var control in stageOnly) control.Visibility = isStage ? Visibility.Visible : Visibility.Collapsed;
            foreach (var control in columnsOnly) control.Visibility = isStage && !app.Sidebar ? Visibility.Visible : Visibility.Collapsed;
            navButtons[3].Visibility = isStage ? Visibility.Visible : Visibility.Collapsed;
            if (!isStage && currentPageIndex == 3) SelectPage(1);
            SetChipActive(modeClassicChip, !isStage);
            lockPositionsToggle.IsEnabled = isStage;
            lockPositionsToggle.IsChecked = app.Document.Stage.LockPositions;
            snapAlignToggle.IsChecked = settings.SnapAlign;
            desktopModeToggle.IsChecked = settings.HostMode == HostMode.DesktopZOrder;
            nativeHiddenToggle.IsChecked = app.IsTakeoverActive;
            resetPosBtn.IsEnabled = !isStage || !app.Document.Stage.LockPositions;

            railCountText.Text = $"{app.Document.Stage.LeftRailSlots.Count} / {LeftRailService.TargetSlotCount}";
            favCountText.Text = I18n.F("app.count_items", app.Document.Stage.Favorites.Count);

            var w = app.Document.Stage.Weather;
            showDateToggle.IsChecked = w.ShowDate;
            showWeekdayToggle.IsChecked = w.ShowWeekday;
            showCityToggle.IsChecked = w.ShowCityName;
            autoLocateToggle.IsChecked = w.AutoLocate;
            showMediaToggle.IsChecked = app.Document.Stage.ShowMediaPlayer;
            string currentCity = app.Weather?.Current?.CityName
                ?? (!string.IsNullOrWhiteSpace(w.CityName) ? w.CityName : (w.AutoLocate ? (w.WindowsLocation ? w.LastAutoCityName : null) ?? I18n.T("weather.auto_locate_short") : I18n.T("app.not_set")));
            weatherStatusText.Text = currentCity;
            weatherStatusText.ToolTip = currentCity;

            var tCfg = TranslationConfigStore.Load();
            string transLabel = tCfg.ActiveKind == TranslationProviderKind.None
                ? I18n.T("trans.provider.none")
                : TranslationProviderCatalog.DisplayName(tCfg.ActiveKind);
            translationStatusText.Text = transLabel;
            translationStatusText.ToolTip = transLabel;

            languageCombo.SelectedValue = I18n.NormalizeExactCode(settings.UiLanguage) ?? I18n.AutoCode;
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
            Content = new TextBlock
            {
                Text = label,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 10, 0)
            },
            ToolTip = label,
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
            Padding = new Thickness(8, 8, 8, 8),
            Margin = new Thickness(3),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = title,
            Child = new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center
            }
        };
        chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; onClick(); };
        return chip;
    }

    private Button ActionButton(string label, Action onClick, bool danger = false)
    {
        var btn = new Button
        {
            Content = new TextBlock
            {
                Text = label,
                TextTrimming = TextTrimming.CharacterEllipsis
            },
            ToolTip = label,
            Style = Application.Current?.TryFindResource("SoftButton") as Style,
            Background = danger ? SurfaceKit.DangerBg : SurfaceKit.Over,
            BorderBrush = danger ? SurfaceKit.DangerBorder : SurfaceKit.Edge,
            BorderThickness = new Thickness(1),
            Foreground = danger ? SurfaceKit.DangerInk : SurfaceKit.Ink,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(3)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    internal static bool ShouldTriggerRowClick(DependencyObject? source, DependencyObject row)
    {
        var cur = source;
        while (cur is not null && !ReferenceEquals(cur, row))
        {
            if (cur is ButtonBase or ComboBox or ComboBoxItem or TextBox or PasswordBox or Slider)
                return false;
            cur = cur is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return true;
    }

    private Border WrapClickableRow(UIElement content, string tooltip, Action onClick, double height = 38)
    {
        var row = new Border
        {
            Child = content,
            Height = height,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8, 0, 8, 0),
            Margin = new Thickness(-8, 0, -8, 0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = tooltip
        };
        bool pressed = false;
        row.MouseEnter += (_, _) => row.Background = SurfaceKit.Over;
        row.MouseLeave += (_, _) => { pressed = false; row.Background = Brushes.Transparent; };
        row.MouseLeftButtonDown += (_, e) =>
        {
            if (!ShouldTriggerRowClick(e.OriginalSource as DependencyObject, row)) return;
            pressed = true;
            row.Background = SurfaceKit.ColorBrush(SurfaceKit.IsLight ? "#1E000000" : "#24FFFFFF");
        };
        row.MouseLeftButtonUp += (_, e) =>
        {
            bool shouldFire = pressed && ShouldTriggerRowClick(e.OriginalSource as DependencyObject, row);
            pressed = false;
            row.Background = row.IsMouseOver ? SurfaceKit.Over : Brushes.Transparent;
            if (!shouldFire) return;
            e.Handled = true;
            onClick();
        };
        return row;
    }

    private Border BuildActionRow(string title, UIElement? status, Action onClick)
    {
        var dock = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (status is not null) right.Children.Add(status);
        right.Children.Add(SurfaceKit.VectorIcon("M9,5 L15.5,12 L9,19", 11.5, SurfaceKit.Muted, 1.8));
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        dock.Children.Add(new TextBlock
        {
            Text = title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        return WrapClickableRow(dock, title, onClick);
    }
}