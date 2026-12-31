using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskFlow.Native;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// Independent transparent window hosting the Center Stage:
///   Top:    ClockWeatherWidget (0% background, zero card)
///   Gap:    36-48 DIP completely empty click-through void (P0-4!)
///   Bottom: Independent "常用" shared-reference favorites glass card (10%-16% default alpha)
/// </summary>
internal sealed class CenterStageWindow : Window
{
    private const string DragFavFormat = "DeskFlow.FavoriteKey";

    private readonly App app;
    private readonly Action onFallback;
    private readonly Grid root = new() { Background = null }; // Strict P0-4: transparent non-hit-testable root
    private readonly RowDefinition clockRow = new() { Height = GridLength.Auto };
    private readonly RowDefinition gapRow = new() { Height = new GridLength(42) };
    private readonly RowDefinition favRow = new() { Height = new GridLength(1, GridUnitType.Star) };

    private readonly ClockWeatherWidget clockWeather;
    private readonly Border favCard;
    private readonly Border favDivider;
    private readonly TextBlock favTitleText;
    private readonly Button favAddBtn;
    private readonly Button favCollapseBtn;
    private readonly Button favMoreBtn;
    private readonly ScrollViewer favScroll;
    private readonly WrapPanel favPanel;
    private bool? lastLightGlass;

    private DesktopHostAdapter? host;
    private HostMode? appliedMode;
    private nint hwnd;
    private bool closed;
    private CenterStageMetrics currentMetrics;
    private Point dragOrigin;
    private string? dragSourceKey;

    internal bool IsClosed => closed;
    internal ClockWeatherWidget ClockWeather => clockWeather;

    internal CenterStageWindow(App app, Action onFallback)
    {
        this.app = app;
        this.onFallback = onFallback;
        Title = "DeskLattice Center";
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

        root.RowDefinitions.Add(clockRow);
        root.RowDefinitions.Add(gapRow);
        root.RowDefinitions.Add(favRow);

        clockWeather = new ClockWeatherWidget();
        app.EnableStageDrag(clockWeather.ClockGrip, this, StageRegion.Center);
        clockWeather.PickCityRequested += () => app.OpenWeatherCityPicker();
        clockWeather.RefreshRequested += () => _ = app.RefreshWeatherNowAsync();
        clockWeather.AutoLocateToggled += enabled => app.SetWeatherAutoLocate(enabled);
        Grid.SetRow(clockWeather, 0);
        root.Children.Add(clockWeather);

        // Row 1 intentionally has NO child element so the 36-48 DIP gap is 100% click-through!

        // Row 2: Independent "常用" favorites glass card
        var headerBar = new DockPanel { Height = 38, Margin = new Thickness(14, 2, 10, 0), Background = TileVisuals.HitSurface };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);

        favAddBtn = CreateHeaderIconButton("\uE710", I18n.T("stage.add_favorite"), () => app.ManageFavoritesInteractive());
        favCollapseBtn = CreateHeaderIconButton("\uE70E", I18n.T("stage.collapse_favorites"),
            () => app.SetCenterFavoritesCollapsed(!app.Document.Stage.CenterFavoritesCollapsed));
        favMoreBtn = CreateHeaderIconButton("\uE712", I18n.T("stage.more_actions"), null);
        favMoreBtn.Click += (_, _) =>
        {
            favMoreBtn.ContextMenu = BuildCardMenu();
            favMoreBtn.ContextMenu.PlacementTarget = favMoreBtn;
            favMoreBtn.ContextMenu.IsOpen = true;
        };
        actions.Children.Add(favAddBtn);
        actions.Children.Add(favCollapseBtn);
        actions.Children.Add(favMoreBtn);
        headerBar.Children.Add(actions);

        favTitleText = new TextBlock
        {
            Text = I18n.T("stage.favorites"),
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TileVisuals.DynamicPrimaryInk(),
            VerticalAlignment = VerticalAlignment.Center,
            Effect = TileVisuals.CardLabelShadow()
        };
        headerBar.Children.Add(favTitleText);
        app.EnableStageDrag(headerBar, this, StageRegion.Center);

        favDivider = new Border
        {
            Height = 1,
            Background = TileVisuals.CardDividerBrush,
            Margin = new Thickness(14, 0, 14, 4)
        };

        favPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left
        };

        favScroll = new ScrollViewer
        {
            Content = favPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12, 4, 12, 8),
            Background = Brushes.Transparent
        };

        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(headerBar, 0);
        Grid.SetRow(favDivider, 1);
        Grid.SetRow(favScroll, 2);
        cardGrid.Children.Add(headerBar);
        cardGrid.Children.Add(favDivider);
        cardGrid.Children.Add(favScroll);

        favCard = new Border
        {
            Child = cardGrid,
            CornerRadius = new CornerRadius(15),
            BorderThickness = new Thickness(1),
            AllowDrop = true
        };
        favCard.ContextMenuOpening += (_, _) => favCard.ContextMenu = BuildCardMenu();
        favCard.ContextMenu = BuildCardMenu();
        favCard.DragOver += OnCardDragOver;
        favCard.Drop += OnCardDrop;
        PreviewKeyDown += (_, e) => app.HandleScopedLayoutUndoKey(e);

        Grid.SetRow(favCard, 2);
        root.Children.Add(favCard);

        Content = root;
        currentMetrics = ResponsiveLayoutEngine.Compute(1707, 1019).Center;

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
        favTitleText.Text = I18n.T("stage.favorites");
        favAddBtn.ToolTip = I18n.T("stage.add_favorite");
        favMoreBtn.ToolTip = I18n.T("stage.more_actions");
        ApplyFavoritesCollapseVisuals();
        clockWeather.ApplyLanguage();
        RenderFavorites(currentMetrics, app.Images);
    }

    private void ApplyFavoritesCollapseVisuals()
    {
        bool collapsed = !app.Sidebar && app.Document.Stage.CenterFavoritesCollapsed;
        string label = I18n.T(collapsed ? "stage.expand_favorites" : "stage.collapse_favorites");
        favCollapseBtn.Content = collapsed ? "\uE70D" : "\uE70E";
        favCollapseBtn.ToolTip = label;
        AutomationProperties.SetName(favCollapseBtn, label);
        bool showBorder = app.Options.ShowBorders && TileVisuals.Palette.BorderStrength > 0.001;
        favDivider.Visibility = !collapsed && showBorder ? Visibility.Visible : Visibility.Collapsed;
        favScroll.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void ApplySettings(bool animate = false)
    {
        var s = app.Options;
        double alpha = TileVisuals.FavoritesCardAlpha(s.BoxOpacity);
        var nextBg = TileVisuals.PanelGlass(alpha);
        TileVisuals.ApplyAnimatedGlass(favCard, nextBg, allowAnimation: animate && alpha > 0.001);
        bool showBorder = s.ShowBorders && TileVisuals.Palette.BorderStrength > 0.001;
        favCard.BorderBrush = TileVisuals.DynamicGlassRim(showBorder);
        favDivider.Background = TileVisuals.DynamicDivider(showBorder);

        var ink = TileVisuals.DynamicPrimaryInk();
        var shadow = TileVisuals.CardLabelShadow();
        favTitleText.Foreground = ink;
        favTitleText.Effect = shadow;
        favAddBtn.Foreground = ink;
        favAddBtn.Effect = shadow;
        favCollapseBtn.Foreground = ink;
        favCollapseBtn.Effect = shadow;
        favMoreBtn.Foreground = ink;
        favMoreBtn.Effect = shadow;
        ApplyFavoritesCollapseVisuals();
        clockWeather.ApplyPalette();

        bool nowLight = TileVisuals.Palette.IsLightGlass;
        if (lastLightGlass is not null && lastLightGlass != nowLight && app.Active.Count > 0)
        {
            double prevOffset = favScroll.VerticalOffset;
            RenderFavorites(currentMetrics, app.Images);
            if (prevOffset > 0) favScroll.ScrollToVerticalOffset(prevOffset);
        }
        lastLightGlass = nowLight;

        if (host is not null && appliedMode != s.HostMode)
        {
            appliedMode = s.HostMode;
            host.Apply(s.HostMode);
        }
    }

    internal void RefreshZOrder() => host?.RefreshZOrder();

    internal void Place(CenterStageMetrics metrics, MonitorLayoutService.DisplayInfo? display = null)
    {
        currentMetrics = metrics;
        Width = metrics.Bounds.Width;
        Height = metrics.Bounds.Height;
        favCard.Visibility = app.Sidebar ? Visibility.Collapsed : Visibility.Visible;
        ApplyFavoritesCollapseVisuals();
        clockWeather.ClockGrip.IsHitTestVisible = app.Sidebar;
        clockWeather.HorizontalAlignment = app.Sidebar ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        foreach (FrameworkElement part in clockWeather.Children)
            part.HorizontalAlignment = clockWeather.HorizontalAlignment;
        clockWeather.ApplyMetrics(metrics);
        gapRow.Height = new GridLength(metrics.WeatherFavoritesGap);
        if (hwnd != 0)
            MonitorLayoutService.PlaceStageRect(hwnd, metrics.Bounds, display);
    }

    internal void UpdateWeather(WeatherSnapshot? snapshot, WeatherStateKind? state = null)
    {
        var cfg = app.Document.Stage.Weather;
        clockWeather.ApplyDisplayPreferences(cfg.ShowCityName, cfg.ShowDate, cfg.ShowWeekday);
        string fallbackCity = !string.IsNullOrWhiteSpace(cfg.CityName)
            ? cfg.CityName
            : (cfg.AutoLocate && cfg.WindowsLocation ? (cfg.LastAutoCityName ?? "") : "");
        var effectiveState = state ?? app.Weather?.CurrentState
            ?? (snapshot is not null ? WeatherStateKind.Ready : WeatherStateKind.Unconfigured);
        clockWeather.RenderWeather(
            snapshot,
            hasCity: !string.IsNullOrWhiteSpace(cfg.CityName),
            cityName: fallbackCity,
            autoLocate: cfg.AutoLocate,
            state: effectiveState);
    }

    internal void RenderFavorites(
        CenterStageMetrics metrics,
        IReadOnlyDictionary<string, Task<BitmapSource?>> itemIcons)
    {
        currentMetrics = metrics;
        clockWeather.ApplyMetrics(metrics);
        gapRow.Height = new GridLength(metrics.WeatherFavoritesGap);
        ApplyFavoritesCollapseVisuals();

        favPanel.Children.Clear();
        if (app.Sidebar || app.Document.Stage.CenterFavoritesCollapsed) return;
        var live = FavoritesService.ResolveLive(app.Document, app.Active.Keys.ToHashSet());
        favScroll.VerticalScrollBarVisibility =
            live.Count > metrics.FavColumns * metrics.FavVisibleRows || metrics.FavoritesNeedScroll
                ? ScrollBarVisibility.Auto
                : ScrollBarVisibility.Hidden;

        if (live.Count == 0)
        {
            favPanel.Width = double.NaN;
            var emptyBtn = new Button
            {
                Content = I18n.T("stage.add_favorite_btn"),
                Style = (Style)Application.Current.FindResource("SoftButton"),
                Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
                Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
                BorderBrush = TileVisuals.CardBorderBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 42, 0, 0)
            };
            emptyBtn.Click += (_, _) => app.ManageFavoritesInteractive();
            favPanel.HorizontalAlignment = HorizontalAlignment.Center;
            favPanel.Children.Add(emptyBtn);
            return;
        }

        favPanel.HorizontalAlignment = HorizontalAlignment.Center;
        double gutter = favScroll.VerticalScrollBarVisibility == ScrollBarVisibility.Auto ? 8 : 0;
        double tileW = Math.Floor((metrics.FavoritesLocalRect.Width - 28 - gutter) / metrics.FavColumns);
        // Leave room for each cell to round up independently at fractional DPI.
        // Otherwise WrapPanel can wrap the final column even at full capacity.
        favPanel.Width = tileW * metrics.FavColumns;
        tileW -= 1;
        double tileH = Math.Min(metrics.FavTileHeight, Math.Floor((metrics.FavoritesLocalRect.Height - 60) / metrics.FavVisibleRows));

        foreach (var entry in live)
        {
            favPanel.Children.Add(CreateFavoriteTile(entry, tileW, tileH, metrics.FavIconSize, itemIcons));
        }
    }

    internal Border CreateFavoriteTile(
        ResolvedFavorite entry,
        double tileW,
        double tileH,
        double iconSize,
        IReadOnlyDictionary<string, Task<BitmapSource?>> itemIcons, bool favorite = true)
    {
        bool isSuite = entry.Bundle?.Mode == "suite";
        bool isPaired = entry.Bundle?.Mode == "paired" && entry.Bundle.PrimaryItemId == entry.PrimaryItemId;
        var companions = isPaired && entry.Bundle is not null
            ? LayoutEditor.OrderedTools(entry.Bundle).Where(entry.LiveMemberIds.Contains).ToList()
            : [];

        var visualBox = new Grid
        {
            Width = Math.Max(iconSize, tileW - 8),
            Height = iconSize + 6,
            HorizontalAlignment = HorizontalAlignment.Center
        };

        if (isSuite)
        {
            var tasks = entry.LiveMemberIds
                .Select(id => itemIcons.TryGetValue(id, out var t) ? t : null)
                .ToList();
            var suiteThumb = TileVisuals.CreateSuiteThumbnail(tasks, iconSize);
            suiteThumb.HorizontalAlignment = HorizontalAlignment.Center;
            suiteThumb.VerticalAlignment = VerticalAlignment.Center;
            visualBox.Children.Add(suiteThumb);
        }
        else
        {
            visualBox.Children.Add(TileVisuals.FavoriteIcons(entry, iconSize, visualBox.Width, itemIcons,
                id => app.Document.Items.TryGetValue(id, out var item) ? item.DisplayName : id,
                id => { dragSourceKey = null; app.Launch(id); }));
        }

        // Hover ⚡ launch chain button for paired games
        Border? lightning = null;
        if (isPaired && entry.Bundle is { LaunchChain.Count: > 0 })
        {
            lightning = new Border
            {
                Child = new TextBlock
                {
                    Text = "⚡",
                    FontSize = 11.5,
                    Foreground = TileVisuals.LightningGold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                },
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = TileVisuals.LightningBg,
                BorderBrush = TileVisuals.CardBorderBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = I18n.T("stage.pair_launch"),
                Visibility = Visibility.Hidden,
                Cursor = Cursors.Hand
            };
            lightning.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                dragSourceKey = null;
                app.Launch(entry.PrimaryItemId, chain: true);
            };
        }

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(visualBox);

        var label = TileVisuals.CreateIconLabel(entry.DisplayName, 11.5, tileW - 8, maxLines: tileH >= iconSize + 40 ? 2 : 1, forCard: true);
        label.Margin = new Thickness(0, 4, 0, 0);
        if (app.Sidebar) label.Foreground = Brushes.White;
        var caption = new Grid { Width = tileW - 4 };
        caption.Children.Add(label);
        if (lightning is not null)
        {
            caption.Children.Add(lightning);
        }
        stack.Children.Add(caption);

        string tooltip = entry.DisplayName;
        if (app.Document.Items.TryGetValue(entry.PrimaryItemId, out var primaryRec))
            tooltip = primaryRec.DisplayName;
        if (isPaired && companions.Count > 0)
        {
            var names = companions.Where(app.Document.Items.ContainsKey).Select(id => app.Document.Items[id].DisplayName);
            tooltip += "\n" + I18n.F("stage.companions_prefix", string.Join(" / ", names));
        }
        else if (isSuite)
        {
            tooltip = I18n.F("stage.suite_count", entry.DisplayName, entry.LiveMemberIds.Count);
        }

        var tile = new Border
        {
            Child = stack,
            Width = tileW,
            Height = tileH,
            CornerRadius = new CornerRadius(10),
            ToolTip = tooltip,
            Cursor = Cursors.Hand,
            AllowDrop = true
        };
        TileVisuals.AttachHoverLift(tile);

        if (lightning is not null)
        {
            tile.MouseEnter += (_, _) =>
            {
                caption.Height = caption.ActualHeight;
                if (label.DesiredSize.Width > caption.Width - 40)
                    label.Margin = new Thickness(0, 4, 20, 0);
                lightning.Visibility = Visibility.Visible;
            };
            tile.MouseLeave += (_, _) =>
            {
                label.Margin = new Thickness(0, 4, 0, 0);
                caption.Height = double.NaN;
                lightning.Visibility = Visibility.Hidden;
            };
        }

        tile.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            dragOrigin = e.GetPosition(tile);
            dragSourceKey = favorite ? entry.Key : null;
            if (!isSuite && e.ClickCount == 2)
            {
                dragSourceKey = null;
                app.Launch(entry.PrimaryItemId);
            }
        };

        tile.MouseLeftButtonUp += (_, e) =>
        {
            bool wasArmed = dragSourceKey == entry.Key;
            dragSourceKey = null;
            if (isSuite && (wasArmed || !favorite) && entry.Bundle is not null && !e.Handled)
            {
                e.Handled = true;
                new SuitePopoverWindow(app, entry.Bundle,
                    tile.PointToScreen(new Point(tile.ActualWidth / 2, tile.ActualHeight))).Show();
            }
        };

        tile.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || dragSourceKey != entry.Key) return;
            var pos = e.GetPosition(tile);
            if ((pos - dragOrigin).Length < 7) return;
            dragSourceKey = null;
            var data = new DataObject();
            data.SetData(DragFavFormat, entry.Key);
            DragDrop.DoDragDrop(tile, data, DragDropEffects.Move);
        };

        tile.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DragFavFormat))
            {
                e.Effects = DragDropEffects.Move;
                tile.Background = TileVisuals.DropHighlightBg;
                tile.BorderBrush = TileVisuals.DropHighlightRim;
                e.Handled = true;
            }
        };

        tile.DragLeave += (_, _) =>
        {
            tile.Background = Brushes.Transparent;
            tile.BorderBrush = Brushes.Transparent;
        };

        tile.Drop += (_, e) =>
        {
            tile.Background = Brushes.Transparent;
            tile.BorderBrush = Brushes.Transparent;
            if (e.Data.GetDataPresent(DragFavFormat) && e.Data.GetData(DragFavFormat) is string sourceKey)
            {
                e.Handled = true;
                bool after = e.GetPosition(tile).X >= tile.ActualWidth / 2;
                app.ReorderFavorite(sourceKey, entry.Key, after);
            }
        };

        if (favorite) tile.ContextMenu = BuildTileMenu(entry, tile);
        else tile.AllowDrop = false;
        return tile;
    }

    private void OnCardDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("DeskFlow.StageItemId") || e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private async void OnCardDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent("DeskFlow.StageItemId") && e.Data.GetData("DeskFlow.StageItemId") is string itemId)
        {
            e.Handled = true;
            app.AddFavorite("item", itemId);
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            e.Handled = true;
            await app.ImportToFavoritesAsync(files);
        }
    }

    private ContextMenu BuildTileMenu(ResolvedFavorite entry, Border tile)
    {
        var menu = new ContextMenu();
        if (entry.Bundle?.Mode == "suite")
        {
            var expand = new MenuItem { Header = I18n.T("menu.expand_suite") };
            expand.Click += (_, _) => new SuitePopoverWindow(app, entry.Bundle,
                tile.PointToScreen(new Point(tile.ActualWidth / 2, tile.ActualHeight))).Show();
            menu.Items.Add(expand);
        }
        else
        {
            var open = new MenuItem { Header = I18n.T("app.open") };
            open.Click += (_, _) => app.Launch(entry.PrimaryItemId);
            menu.Items.Add(open);

            if (entry.Bundle is { Mode: "paired", LaunchChain.Count: > 0 } && entry.Bundle.PrimaryItemId == entry.PrimaryItemId)
            {
                var chain = new MenuItem { Header = I18n.T("stage.pair_launch_icon") };
                chain.Click += (_, _) => app.Launch(entry.PrimaryItemId, chain: true);
                menu.Items.Add(chain);

                var editChain = new MenuItem { Header = I18n.T("menu.edit_chain") };
                editChain.Click += (_, _) =>
                {
                    if (EditorDialog.Chain(app.Document, entry.Bundle)) app.RefreshItems();
                };
                menu.Items.Add(editChain);
            }
            var game = app.Editor.Primary(entry.PrimaryItemId);
            if (game is not null && (game.Mode == "paired" || app.Editor.Games?.OrderedBundleIds.Contains(game.Id) == true))
            {
                var add = new MenuItem { Header = I18n.T("menu.add_companion") };
                add.Click += (_, _) => app.PickCompanions(game);
                menu.Items.Add(add);
                var removeTool = new MenuItem { Header = I18n.T("menu.detach_companion") };
                foreach (var id in LayoutEditor.OrderedTools(game))
                {
                    if (!app.Document.Items.TryGetValue(id, out var item)) continue;
                    var choice = new MenuItem { Header = item.DisplayName };
                    choice.Click += (_, _) => app.Change(ed => ed.Detach(game, id));
                    removeTool.Items.Add(choice);
                }
                if (removeTool.HasItems) menu.Items.Add(removeTool);
            }
        }

        menu.Items.Add(new Separator());
        if (app.Document.RecommendFavorites && app.Document.SuggestedKeys.Contains(entry.Key))
        {
            var pin = new MenuItem { Header = I18n.T("menu.pin_here") };
            pin.Click += (_,_) => app.Change(_ => app.Document.SuggestedKeys.Remove(entry.Key));
            menu.Items.Add(pin);
        }
        var remove = new MenuItem { Header = I18n.T("menu.remove_from_favorites") };
        remove.Click += (_, _) => app.RemoveFavorite(entry.Ref.RefType, entry.Ref.RefId);
        menu.Items.Add(remove);
        return menu;
    }

    private ContextMenu BuildCardMenu()
    {
        var menu = new ContextMenu();
        bool collapsed = app.Document.Stage.CenterFavoritesCollapsed;
        var toggleCollapse = new MenuItem { Header = I18n.T(collapsed ? "stage.expand_favorites" : "stage.collapse_favorites") };
        toggleCollapse.Click += (_, _) => app.SetCenterFavoritesCollapsed(!collapsed);
        menu.Items.Add(toggleCollapse);

        var manage = new MenuItem { Header = I18n.T("tray.manage_favorites") };
        manage.Click += (_, _) => app.ManageFavoritesInteractive();
        menu.Items.Add(manage);

        menu.Items.Add(new Separator());

        bool locked = app.Document.Stage.LockPositions;
        var resetCenter = new MenuItem
        {
            Header = I18n.T("menu.reset_center_pos"),
            IsEnabled = !locked && app.Document.Stage.CenterPosition is not null
        };
        resetCenter.Click += (_, _) => app.ResetCenterPosition();
        menu.Items.Add(resetCenter);

        if (app.CanUndoLayout)
        {
            var undo = new MenuItem { Header = I18n.T("media.undo_pos"), InputGestureText = "Ctrl+Z" };
            undo.Click += (_, _) => app.UndoLastLayoutOperation();
            menu.Items.Add(undo);
        }

        menu.Items.Add(new Separator());

        var settings = new MenuItem { Header = I18n.T("tray.settings") };
        settings.Click += (_, _) => app.OpenSettings();
        menu.Items.Add(settings);
        return menu;
    }

    private static Button CreateHeaderIconButton(string glyph, string tooltip, Action? onClick)
    {
        var btn = new Button
        {
            Content = glyph,
            ToolTip = tooltip,
            Width = 30,
            Height = 30,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Padding = new Thickness(0),
            Margin = new Thickness(2, 0, 0, 0),
            FontSize = 13.5,
            Foreground = new SolidColorBrush(Color.FromArgb(236, 255, 255, 255)),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Effect = TileVisuals.TextShadow,
            Style = (Style)Application.Current.FindResource("SoftButton"),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        btn.MouseEnter += (_, _) => btn.Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
        btn.MouseLeave += (_, _) => btn.Background = Brushes.Transparent;
        if (onClick is not null) btn.Click += (_, _) => onClick();
        return btn;
    }

    internal void Stop()
    {
        if (!closed) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        clockWeather.Dispose();
        host?.Dispose();
        base.OnClosed(e);
    }
}
