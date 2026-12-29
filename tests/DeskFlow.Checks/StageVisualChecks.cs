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
        var rail = new ShortcutRailWindow(app, () => { });
        var right = new RightStageWindow(app, () => { });
        doc.Settings.BoxOpacity = 0;
        center.ApplySettings();
        right.ApplySettings();
        // P1-6: Verify zero-opacity player contract in both idle and active states
        check(right.MediaPlayer.Background is SolidColorBrush idleHit && idleHit.Color.A == 1,
            "m4 P1-6 zero opacity idle media player uses one-alpha HitSurface");
        right.UpdateMedia(MediaSnapshot.Empty with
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
        check(right.MediaPlayer.Background is SolidColorBrush activeHit && activeHit.Color.A == 1,
            "m4 P1-6 zero opacity active media player strictly uses one-alpha HitSurface");
        right.UpdateMedia(MediaSnapshot.Empty);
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
            var side = Draw((Grid)right.Content,r.Bounds);
            check(Alpha(side,10,r.MediaLocalRect.Height+3)==0,"right gap transparent");
            if (r.CategoryColumns == 2 && r.CategoryRows >= 2)
            {
                double pillGapX = r.Bounds.Width / 2.0;
                double pillGapY = r.CategoriesLocalRect.Y + r.PillHeight + r.PillGapY / 2.0;
                check(Alpha(side, pillGapX, r.CategoriesLocalRect.Y + 10) == 0 &&
                      Alpha(side, 20, pillGapY) == 0, "m4 P1-6 category pill gaps strictly transparent");
            }
            var left = Draw((Grid)rail.Content,plan.Left.Bounds);
            check(Alpha(left,plan.Left.CellWidth+1,10)==0,"rail column gap transparent");
            var pinned = new StageConfig { LockPositions = true, CenterPosition = new(.35,.05), RightPosition = new(.95,.95) };
            var saved = System.Text.Json.JsonSerializer.Serialize(pinned);
            var reloaded = System.Text.Json.JsonSerializer.Deserialize<StageConfig>(saved)!;
            var placed = DeskFlow.App.PositionStage(plan,reloaded);
            check(reloaded.LockPositions && reloaded.CenterPosition == pinned.CenterPosition &&
                placed.Right.Bounds.Right <= w && placed.Right.Bounds.Bottom <= h &&
                placed.Center.Bounds.Right <= w && placed.Center.Bounds.Bottom <= h, "lock and saved positions survive work area changes");
        }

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
        right.UpdateAudio(new AudioVolumeSnapshot(true, 0.6f, false, 1));
        right.UpdateMedia(activeMedia);
        center.ApplySettings();
        right.ApplySettings();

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

            var cRoot = (Grid)center.Content;
            var cPixels = Draw(cRoot, plan.Center.Bounds);
            var card = (Border)cRoot.Children[1];
            var cardY = card.TranslatePoint(new Point(), cRoot).Y;
            check(Alpha(cPixels, 5, Math.Max(1, cardY - 4)) == 0 && Alpha(cPixels, 15, cardY + 28) > 0,
                $"m5-5 {w}x{h} date+long-city center gap alpha==0 and card interactive");
            check(center.ClockWeather.WeatherPillElement.ActualWidth <= plan.Center.Bounds.Width + 0.5,
                $"m5-5 {w}x{h} long city pill fits strictly inside center width");

            var rPixels = Draw((Grid)right.Content, plan.Right.Bounds);
            check(Alpha(rPixels, 10, plan.Right.MediaLocalRect.Height + 3) == 0,
                $"m5-5 {w}x{h} active-player+expanded-category right gap alpha==0");
        }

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

