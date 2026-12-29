using System.Windows;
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

        favAddBtn = CreateHeaderIconButton("\uE710", "添加常用应用", () => app.ManageFavoritesInteractive());
        favMoreBtn = CreateHeaderIconButton("\uE712", "更多操作", null);
        favMoreBtn.Click += (_, _) =>
        {
            favMoreBtn.ContextMenu = BuildCardMenu();
            favMoreBtn.ContextMenu.PlacementTarget = favMoreBtn;
            favMoreBtn.ContextMenu.IsOpen = true;
        };
        actions.Children.Add(favAddBtn);
        actions.Children.Add(favMoreBtn);
        headerBar.Children.Add(actions);

        favTitleText = new TextBlock
        {
            Text = "常用",
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TileVisuals.DynamicPrimaryInk(),
            VerticalAlignment = VerticalAlignment.Center,
            Effect = TileVisuals.CardLabelShadow()
        };
        headerBar.Children.Add(favTitleText);
        app.EnableStageDrag(headerBar, this, false);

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

    internal void ApplySettings(bool animate = false)
    {
        var s = app.Options;
        double alpha = TileVisuals.FavoritesCardAlpha(s.BoxOpacity);
        var nextBg = TileVisuals.PanelGlass(alpha);
        TileVisuals.ApplyAnimatedGlass(favCard, nextBg, allowAnimation: animate && alpha > 0.001);
        bool showBorder = s.ShowBorders && TileVisuals.Palette.BorderStrength > 0.001;
        favCard.BorderBrush = TileVisuals.DynamicGlassRim(showBorder);
        favDivider.Background = TileVisuals.DynamicDivider(showBorder);
        favDivider.Visibility = showBorder ? Visibility.Visible : Visibility.Collapsed;

        var ink = TileVisuals.DynamicPrimaryInk();
        var shadow = TileVisuals.CardLabelShadow();
        favTitleText.Foreground = ink;
        favTitleText.Effect = shadow;
        favAddBtn.Foreground = ink;
        favAddBtn.Effect = shadow;
        favMoreBtn.Foreground = ink;
        favMoreBtn.Effect = shadow;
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
            : (cfg.AutoLocate ? (cfg.LastAutoCityName ?? "") : "");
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

        favPanel.Children.Clear();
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
                Content = "+ 添加常用应用",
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

    private Border CreateFavoriteTile(
        ResolvedFavorite entry,
        double tileW,
        double tileH,
        double iconSize,
        IReadOnlyDictionary<string, Task<BitmapSource?>> itemIcons)
    {
        bool isSuite = entry.Bundle?.Mode == "suite";
        bool isPaired = entry.Bundle?.Mode == "paired";
        var companions = isPaired && entry.Bundle is not null
            ? entry.Bundle.CompanionItemIds.Where(itemIcons.ContainsKey).ToList()
            : [];

        var visualBox = new Grid
        {
            Width = Math.Max(iconSize + 12, tileW - 10),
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
            itemIcons.TryGetValue(entry.PrimaryItemId, out var primaryIcon);
            var icon = TileVisuals.CreateAsyncIcon(primaryIcon, iconSize);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            visualBox.Children.Add(icon);

            // Compact micro-companion pill overlay for paired games (18 DIP, independent tooltip & direct launch)
            if (isPaired && companions.Count > 0)
            {
                var miniRow = new StackPanel { Orientation = Orientation.Horizontal };
                foreach (var cid in companions.Take(2))
                {
                    var capturedCid = cid;
                    itemIcons.TryGetValue(capturedCid, out var cTask);
                    string cName = app.Document.Items.TryGetValue(capturedCid, out var ci) ? ci.DisplayName : capturedCid;
                    var mini = TileVisuals.CreateAsyncIcon(cTask, 18);
                    var miniBtn = new Border
                    {
                        Child = mini,
                        Padding = new Thickness(1),
                        Margin = new Thickness(0.5, 0, 0.5, 0),
                        CornerRadius = new CornerRadius(4),
                        Background = Brushes.Transparent,
                        ToolTip = cName,
                        Cursor = Cursors.Hand
                    };
                    miniBtn.MouseEnter += (_, _) => miniBtn.Background = TileVisuals.TileHoverBg;
                    miniBtn.MouseLeave += (_, _) => miniBtn.Background = Brushes.Transparent;
                    miniBtn.MouseLeftButtonDown += (_, e) =>
                    {
                        e.Handled = true;
                        dragSourceKey = null;
                        if (e.ClickCount == 2) app.Launch(capturedCid);
                    };
                    miniRow.Children.Add(miniBtn);
                }
                var badge = new Border
                {
                    Child = miniRow,
                    Background = TileVisuals.CompanionPillBg,
                    BorderBrush = TileVisuals.CardBorderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(2, 1.5, 2, 1.5),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 1, 0)
                };
                visualBox.Children.Add(badge);
            }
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
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                Background = TileVisuals.LightningBg,
                BorderBrush = TileVisuals.CardBorderBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 1, 0),
                ToolTip = "联动启动",
                Visibility = Visibility.Hidden,
                Cursor = Cursors.Hand
            };
            lightning.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                dragSourceKey = null;
                app.Launch(entry.PrimaryItemId, chain: true);
            };
            visualBox.Children.Add(lightning);
        }

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        stack.Children.Add(visualBox);

        var label = TileVisuals.CreateIconLabel(entry.DisplayName, 11.5, tileW - 8, maxLines: tileH >= iconSize + 40 ? 2 : 1, forCard: true);
        label.Margin = new Thickness(0, 4, 0, 0);
        stack.Children.Add(label);

        string tooltip = entry.DisplayName;
        if (app.Document.Items.TryGetValue(entry.PrimaryItemId, out var primaryRec))
            tooltip = primaryRec.DisplayName;
        if (isPaired && companions.Count > 0)
        {
            var names = companions.Where(app.Document.Items.ContainsKey).Select(id => app.Document.Items[id].DisplayName);
            tooltip += "\n配套：" + string.Join(" / ", names);
        }
        else if (isSuite)
        {
            tooltip = $"{entry.DisplayName}（{entry.LiveMemberIds.Count} 项）";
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
            tile.MouseEnter += (_, _) => lightning.Visibility = Visibility.Visible;
            tile.MouseLeave += (_, _) => lightning.Visibility = Visibility.Hidden;
        }

        tile.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            dragOrigin = e.GetPosition(this);
            dragSourceKey = entry.Key;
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
            if (isSuite && wasArmed && entry.Bundle is not null)
            {
                e.Handled = true;
                new SuitePopoverWindow(app, entry.Bundle,
                    tile.PointToScreen(new Point(tile.ActualWidth / 2, tile.ActualHeight))).Show();
            }
        };

        tile.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || dragSourceKey != entry.Key) return;
            var pos = e.GetPosition(this);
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

        tile.ContextMenu = BuildTileMenu(entry, tile);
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
            var expand = new MenuItem { Header = "展开套件" };
            expand.Click += (_, _) => new SuitePopoverWindow(app, entry.Bundle,
                tile.PointToScreen(new Point(tile.ActualWidth / 2, tile.ActualHeight))).Show();
            menu.Items.Add(expand);
        }
        else
        {
            var open = new MenuItem { Header = "打开" };
            open.Click += (_, _) => app.Launch(entry.PrimaryItemId);
            menu.Items.Add(open);

            if (entry.Bundle is { Mode: "paired", LaunchChain.Count: > 0 })
            {
                var chain = new MenuItem { Header = "⚡ 联动启动" };
                chain.Click += (_, _) => app.Launch(entry.PrimaryItemId, chain: true);
                menu.Items.Add(chain);

                var editChain = new MenuItem { Header = "编辑联动启动…" };
                editChain.Click += (_, _) =>
                {
                    if (EditorDialog.Chain(app.Document, entry.Bundle)) app.RefreshItems();
                };
                menu.Items.Add(editChain);
            }
        }

        menu.Items.Add(new Separator());
        var remove = new MenuItem { Header = "从「常用」移除" };
        remove.Click += (_, _) => app.RemoveFavorite(entry.Ref.RefType, entry.Ref.RefId);
        menu.Items.Add(remove);
        return menu;
    }

    private ContextMenu BuildCardMenu()
    {
        var menu = new ContextMenu();
        var manage = new MenuItem { Header = "添加或管理「常用」…" };
        manage.Click += (_, _) => app.ManageFavoritesInteractive();
        menu.Items.Add(manage);

        var city = new MenuItem { Header = "切换天气城市…" };
        city.Click += (_, _) => app.OpenWeatherCityPicker();
        menu.Items.Add(city);

        menu.Items.Add(new Separator());

        bool locked = app.Document.Stage.LockPositions;
        var resetCenter = new MenuItem
        {
            Header = "重置中栏位置",
            IsEnabled = !locked && app.Document.Stage.CenterPosition is not null
        };
        resetCenter.Click += (_, _) => app.ResetCenterPosition();
        menu.Items.Add(resetCenter);

        if (app.CanUndoLayout)
        {
            var undo = new MenuItem { Header = "撤销上次位置调整", InputGestureText = "Ctrl+Z" };
            undo.Click += (_, _) => app.UndoLastLayoutOperation();
            menu.Items.Add(undo);
        }

        menu.Items.Add(new Separator());

        var settings = new MenuItem { Header = "设置…" };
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
