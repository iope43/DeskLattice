using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskFlow.Models;
using DeskFlow.Native;
using DeskFlow.Services;
using DeskFlow.UI;

internal static class StageVisualChecks
{
    // Separate STA process. Never start the actual desktop app or show a window.
    internal static void Run(Action<bool, string> check)
    {
        var app = new DeskFlow.App();
        app.InitializeComponent();
        var doc = new LayoutDocument();
        typeof(DeskFlow.App).GetField("layout", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(app, doc);
        RuleEngine.EnsureFences(doc);
        for (int i = 0; i < 30; ++i)
        {
            var item = new ItemRecord { DisplayName = $"应用程序示例 {i}", Kind = "lnk", FilePath = $"app{i}.lnk" };
            doc.Items.Add(item.Id, item);
            app.Active.Add(item.Id, new ScannedDesktopEntry(item, 0));
            doc.Stage.LeftRailSlots.Add(new RailSlotRef { TargetId = item.Id });
        }
        var center = new CenterStageWindow(app, () => { });
        foreach (var (size, width) in new[] { (38, 82), (34, 64), (28, 54) })
        foreach (int count in new[] { 1, 2, 3, 4, 6 })
        {
            var ids = doc.Items.Keys.Take(count + 1).ToList();
            var pair = new BundleRecord { Mode = "paired", PrimaryItemId = ids[0], CompanionItemIds = ids.Skip(1).ToList() };
            var fav = new ResolvedFavorite(new FavoriteRef(), "test", "Game", ids[0], pair, ids);
            var icons = ids.ToDictionary(id => id, id => Task.FromResult<BitmapSource?>(null));
            var row = (StackPanel)TileVisuals.FavoriteIcons(fav, size, width, icons, id => id, _ => { });
            row.Measure(new Size(width, size + 6));
            row.Arrange(new Rect(0, 0, width, size + 6));
            var main = (Grid)row.Children[0];
            var column = (System.Windows.Controls.Primitives.UniformGrid)row.Children[2];
            check(main.TranslatePoint(new Point(main.ActualWidth, 0), row).X < column.TranslatePoint(new Point(), row).X &&
                row.ActualWidth <= width && column.ActualHeight <= size + 6 && column.Children.Count == Math.Min(count, 4) &&
                ((Border)column.Children[Math.Min(2, count - 1)]).ToolTip?.ToString() == ids[Math.Min(3, count)] &&
                (count <= 4 || ((Border)column.Children[3]).ToolTip?.ToString() == "更多配套工具") &&
                ((Border)column.Children[0]).ToolTip?.ToString() == ids[1],
                $"favorites {size} DIP: {count} tools stay clear of game icon");
        }
        var sample = new LayoutDocument();
        RuleEngine.EnsureFences(sample);
        var editor = new LayoutEditor(sample);
        var game = new BundleRecord { PrimaryItemId = "main" };
        sample.Bundles.Add(game.Id, game);
        editor.Games!.OrderedBundleIds.Add(game.Id);
        foreach (var id in new[] { "main", "a", "b", "c" })
            sample.Items[id] = new ItemRecord { Id = id, DisplayName = id };
        sample.Stage.Favorites.Add(new FavoriteRef { RefId = "main" });
        var active = sample.Items.Keys.ToHashSet();
        ResolvedFavorite Favorite() => FavoritesService.ResolveLive(sample, active).Single();
        foreach (var id in new[] { "a", "b", "c" }) editor.Attach(game, id);
        check(Favorite().Bundle == game && Favorite().LiveMemberIds.Contains("c"), "third game tool reaches favorites");
        game.LaunchChain.Reverse();
        check(LayoutEditor.OrderedTools(Favorite().Bundle!).SequenceEqual(new[] { "c", "b", "a" }), "shared launch order");
        editor.Detach(Favorite().Bundle!, "c");
        check(!game.CompanionItemIds.Contains("c") && !game.LaunchChain.Any(s => s.ItemId == "c"),
            "detach from favorite updates game and launch chain");
        var rail = new ShortcutRailWindow(app, () => { });
        var right = new RightStageWindow(app, () => { });
        var mediaWin = new MediaStageWindow(app, () => { });
        doc.Settings.BoxOpacity = 0;
        center.ApplySettings();
        right.ApplySettings();
        mediaWin.ApplySettings();
        // P1-6: Verify zero-opacity player contract in both idle and active states
        check(mediaWin.MediaPlayer.Background is SolidColorBrush idleHit && idleHit.Color.A == 1,
            "m4 P1-6 zero opacity idle media player uses one-alpha HitSurface");
        mediaWin.UpdateMedia(MediaSnapshot.Empty with
        {
            HasSession = true,
            SourceAppId = "cloudmusic.exe",
            SourceDisplayName = "网易云音乐",
            Title = "稻香",
            Artist = "周杰伦",
            PlaybackState = MediaPlaybackState.Playing,
            EndTime = TimeSpan.FromMinutes(3),
            Position = TimeSpan.FromMinutes(1),
            DominantTint = Color.FromRgb(180, 60, 40)
        });
        check(mediaWin.MediaPlayer.Background is SolidColorBrush activeHit && activeHit.Color.A == 1,
            "m4 P1-6 zero opacity active media player strictly uses one-alpha HitSurface");
        mediaWin.UpdateMedia(MediaSnapshot.Empty);
        foreach (var (w,h) in new[] { (1707,1019), (1920,1040), (1536,824), (1366,728),
                                      (1280,680), (1097,577), (1093,574), (911,472), (781,399) })
        {
            var plan = ResponsiveLayoutEngine.Compute(w,h,new StageLayoutInput(MediaActive:false));
            var c = plan.Center;
            var r = plan.Right;
            doc.Stage.Favorites = doc.Items.Keys.Take(c.FavColumns*c.FavVisibleRows)
                .Select(id => new FavoriteRef {RefId=id}).ToList();
            center.RenderFavorites(c,app.Images);
            right.RenderCategories(r,app.Images);
            mediaWin.Place(plan.Media);
            rail.Render(plan.Left,app.Images,app.SystemIcons);
            var root = (Grid)center.Content;
            var pixels = Draw(root,c.Bounds);
            var card = (Border)root.Children[1];
            var scroll = (ScrollViewer)((Grid)card.Child).Children[2];
            var panel = (WrapPanel)scroll.Content;
            var last = (Border)panel.Children[^1];
            var edge = last.TranslatePoint(new Point(last.ActualWidth,last.ActualHeight),scroll);
            Console.WriteLine($"{w}x{h} grid {edge.X},{edge.Y} view {scroll.ActualWidth},{scroll.ActualHeight} scroll={scroll.ScrollableHeight}");
            check(edge.Y <= scroll.ActualHeight+1 && edge.X <= scroll.ActualWidth+1 && scroll.ScrollableHeight <= 1, "favorites fit viewport");
            var y = card.TranslatePoint(new Point(),root).Y;
            check(Alpha(pixels,5,y-6)==0 && Alpha(pixels,5,y+30)>0,"center gap transparent and card interactive");
            check(plan.Media.Visible && !plan.Media.Bounds.Intersects(r.Bounds) &&
                  plan.Media.Bounds.Bottom < r.Bounds.Top, "media window separated cleanly above right categories");
            var side = Draw((Grid)right.Content,r.Bounds);
            if (r.CategoryColumns == 2 && r.CategoryRows >= 2)
            {
                double pillGapX = r.Bounds.Width / 2.0;
                double pillGapY = r.CategoriesLocalRect.Y + r.PillHeight + r.PillGapY / 2.0;
                check(Alpha(side, pillGapX, r.CategoriesLocalRect.Y + 10) == 0 &&
                      Alpha(side, 20, pillGapY) == 0, "m4 P1-6 category pill gaps strictly transparent");
            }
            var left = Draw((Grid)rail.Content,plan.Left.Bounds);
            check(Alpha(left,plan.Left.CellWidth+1,10)==0,"rail column gap transparent");
            var pinned = new StageConfig { LockPositions = true, CenterPosition = new(.35,.05), RightPosition = new(.95,.95), MediaPosition = new(.05,.85) };
            var saved = System.Text.Json.JsonSerializer.Serialize(pinned);
            var reloaded = System.Text.Json.JsonSerializer.Deserialize<StageConfig>(saved)!;
            var placed = DeskFlow.App.PositionStage(plan,reloaded);
            check(reloaded.LockPositions && reloaded.CenterPosition == pinned.CenterPosition &&
                reloaded.MediaPosition == pinned.MediaPosition &&
                placed.Right.Bounds.Right <= w && placed.Right.Bounds.Bottom <= h &&
                placed.Media.Bounds.Right <= w && placed.Media.Bounds.Bottom <= h &&
                placed.Center.Bounds.Right <= w && placed.Center.Bounds.Bottom <= h, "lock and saved positions survive work area changes");
        }

        // Verify Three-Column Center favorites collapse keeps clock anchored and shrinks card cleanly
        var expandedCenterPlan = ResponsiveLayoutEngine.Compute(1707, 1019, new StageLayoutInput(CenterFavoritesCollapsed: false));
        var collapsedCenterPlan = ResponsiveLayoutEngine.Compute(1707, 1019, new StageLayoutInput(CenterFavoritesCollapsed: true));
        check(Math.Abs(expandedCenterPlan.Center.Bounds.Y - collapsedCenterPlan.Center.Bounds.Y) < 0.01 &&
              collapsedCenterPlan.Center.FavoritesCollapsed &&
              collapsedCenterPlan.Center.FavoritesLocalRect.Height <= 44 &&
              collapsedCenterPlan.Center.Bounds.Height < expandedCenterPlan.Center.Bounds.Height - 150,
            "three-column center favorites collapse keeps clock anchored and folds card to header bar");

        // M5-5 extended WPF layout matrix: 781x399, 1093x574, 1707x1019 with Date+Weekday, Long City, Full Favorites, Active Player, Expanded Category!
        doc.Settings.BoxOpacity = 0.35;
        doc.Stage.Weather = new WeatherConfig { ShowDate = true, ShowWeekday = true, ShowCityName = true, AutoLocate = true };
        doc.Stage.ExpandedCategoryId = doc.Fences[0].Id;
        var longCitySnap = new WeatherSnapshot
        {
            CityName = "呼和浩特市赛罕区超级长地名边界验证区",
            TemperatureC = 23,
            WeatherCode = 0,
            IsDay = true,
            FetchedAtUtc = DateTime.UtcNow
        };
        var activeMedia = MediaSnapshot.Empty with
        {
            HasSession = true,
            SourceAppId = "cloudmusic.exe",
            SourceDisplayName = "网易云音乐超长音源名称测试验证",
            Title = "稻香 — 超长标题测试验证",
            Artist = "周杰伦",
            PlaybackState = MediaPlaybackState.Playing,
            EndTime = TimeSpan.FromMinutes(3),
            Position = TimeSpan.FromMinutes(1)
        };
        mediaWin.UpdateAudio(new AudioVolumeSnapshot(true, 0.6f, false, 1));
        mediaWin.UpdateMedia(activeMedia);
        center.ApplySettings();
        right.ApplySettings();
        mediaWin.ApplySettings();

        foreach (var (w, h) in new[] { (781, 399), (1093, 574), (1707, 1019) })
        {
            var plan = ResponsiveLayoutEngine.Compute(w, h, new StageLayoutInput(
                LeftSlotCount: 30,
                CategoryCount: doc.Fences.Count,
                ExpandedCategoryIndex: 0,
                ExpandedContentDesiredHeight: 220,
                MediaActive: true,
                FavoritesCount: 16,
                ShowDateRow: true,
                ShowMediaPlayer: true));
            doc.Stage.Favorites = doc.Items.Keys.Take(plan.Center.FavColumns * plan.Center.FavVisibleRows)
                .Select(id => new FavoriteRef { RefId = id }).ToList();

            center.RenderFavorites(plan.Center, app.Images);
            center.UpdateWeather(longCitySnap, WeatherStateKind.Ready);
            right.RenderCategories(plan.Right, app.Images);
            mediaWin.Place(plan.Media);

            var cRoot = (Grid)center.Content;
            var cPixels = Draw(cRoot, plan.Center.Bounds);
            var card = (Border)cRoot.Children[1];
            var cardY = card.TranslatePoint(new Point(), cRoot).Y;
            check(Alpha(cPixels, 5, Math.Max(1, cardY - 4)) == 0 && Alpha(cPixels, 15, cardY + 28) > 0,
                $"m5-5 {w}x{h} date+long-city center gap alpha==0 and card interactive");
            check(center.ClockWeather.WeatherPillElement.ActualWidth <= plan.Center.Bounds.Width + 0.5,
                $"m5-5 {w}x{h} long city pill fits strictly inside center width");

            check(plan.Media.Visible && !plan.Media.Bounds.Intersects(plan.Right.Bounds) &&
                  plan.Media.Bounds.Bottom + plan.Right.MediaToCategoriesGap <= plan.Right.Bounds.Top + 0.5,
                $"m5-5 {w}x{h} active-player window sits cleanly above expanded-category window");
        }

        typeof(DeskFlow.App).GetField("centerWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(app, center);
        typeof(DeskFlow.App).GetField("rightWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(app, right);
        typeof(DeskFlow.App).GetField("mediaWindow", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(app, mediaWin);
        doc.Stage.Sidebar = true;
        doc.Stage.Favorites = doc.Items.Keys.Take(12).Select(id => new FavoriteRef { RefId = id }).ToList();
        foreach (var (sw,sh) in new[] { (1707,1019), (1366,728), (781,399) })
        {
            doc.Stage.SidebarIconsCollapsed = false;
            var sidePlan = RightStageWindow.SidebarLayout(ResponsiveLayoutEngine.Compute(sw,sh), iconsCollapsed: false);
            center.Place(sidePlan.Center);
            mediaWin.Place(sidePlan.Media);
            right.Place(sidePlan.Right);
            right.RenderCategories(sidePlan.Right, app.Images);
            var sidebar = (Grid)right.Content;
            Draw(sidebar, sidePlan.Right.Bounds);
            var tabs = right.SidebarTabsPanel;
            var grid = right.SidebarTilesPanel;
            var box = right.SidebarSearchBox;
            check(sidePlan.Center.Bounds.Right < sidePlan.Right.Bounds.Left &&
                sidePlan.Media.Visible && !sidePlan.Media.Bounds.Intersects(sidePlan.Right.Bounds) &&
                sidePlan.Media.Bounds.Bottom < sidePlan.Right.Bounds.Top &&
                ((Grid)center.Content).Children[1].Visibility == Visibility.Collapsed &&
                grid.Children.Count == 12 && grid.Children[3].TranslatePoint(new Point(), grid).Y == 0 &&
                grid.Children[4].TranslatePoint(new Point(), grid).Y > 0 && tabs.Children.Count == doc.Fences.Count+1,
                $"sidebar {sw}: media separated cleanly, clock clear, and four columns");
            check(Grid.GetRow(tabs) == 1, "sidebar find field above tabs");
            box.Text = "应用程序示例 29";
            check(grid.Children.Count == 1, "sidebar searches all items");
            box.Clear();
            check(grid.Children.Count == 12, "sidebar restores favorites after search");
            tabs.Children[1].RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            check(grid.Children[0] is TextBlock, "empty category replaces favorites");
            tabs.Children[0].RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            check(grid.Children.Count == 12, "sidebar restores favorites after changing tabs");

            // Collapsed search-pill mode + auto-expand while typing search
            doc.Stage.SidebarIconsCollapsed = true;
            right.SyncSidebarCollapseState();
            var collapsedSidePlan = RightStageWindow.SidebarLayout(ResponsiveLayoutEngine.Compute(sw, sh), iconsCollapsed: true);
            right.Place(collapsedSidePlan.Right);
            check(right.IsSidebarEffectivelyCollapsed &&
                  collapsedSidePlan.Right.Bounds.Height <= 56 &&
                  Math.Abs(collapsedSidePlan.Media.Bounds.Y - sidePlan.Media.Bounds.Y) < 0.01 &&
                  tabs.Visibility == Visibility.Collapsed,
                $"sidebar {sw}: collapsed icons fold into compact 54 DIP search bar without moving player");
            box.Text = "应用程序示例 29";
            check(!right.IsSidebarEffectivelyCollapsed && tabs.Visibility == Visibility.Visible && grid.Children.Count == 1,
                $"sidebar {sw}: typing in collapsed search bar auto-expands results");
            box.Clear();
            check(right.IsSidebarEffectivelyCollapsed && tabs.Visibility == Visibility.Collapsed,
                $"sidebar {sw}: clearing search restores collapsed search bar");
        }
        doc.Stage.SidebarIconsCollapsed = false;
        doc.Stage.Sidebar = false;
        // SettingsWindow 6-page layout verification (zero negative/overflow sizes)
        var settingsWin = new SettingsWindow(app);
        var settingsRoot = (FrameworkElement)settingsWin.Content;
        for (int p = 0; p < 6; p++)
        {
            settingsWin.SelectPage(p);
            settingsRoot.Measure(new Size(708, 528));
            settingsRoot.Arrange(new Rect(0, 0, 708, 528));
            settingsRoot.UpdateLayout();
            check(settingsRoot.ActualWidth <= 708.5 && settingsRoot.ActualHeight <= 528.5,
                $"m5-5 SettingsWindow page {p} lays out strictly within 708x528 bounds");
        }
        settingsWin.Close();
    }

    private static RenderTargetBitmap Draw(Grid root, DipRect bounds)
    {
        var size = new Size(bounds.Width,bounds.Height);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var result = new RenderTargetBitmap((int)Math.Ceiling(size.Width),(int)Math.Ceiling(size.Height),96,96,PixelFormats.Pbgra32);
        result.Render(root);
        return result;
    }

    private static byte Alpha(BitmapSource bitmap,double x,double y)
    {
        byte[] pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect((int)x,(int)y,1,1),pixel,4,0);
        return pixel[3];
    }
}

