using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskFlow.Models;
using DeskFlow.Native;
using DeskFlow.Services;
using DeskFlow.UI;

internal static class M5Checks
{
    internal static void RunAll(Action<bool, string> check)
    {
        RunM51WeatherChecksAsync(check).GetAwaiter().GetResult();
        RunM51ClockWidgetAndDateChecks(check);
        RunM51StartupAndScanCacheChecks(check);
        RunM52WallpaperThemingChecks(check);
        RunM53UnifiedMenuAndSettingsChecks(check);
        RunM54PlayerAndDesktopUxChecks(check);
    }

    // --- M5-1A: Weather & City Display ---
    private static async Task RunM51WeatherChecksAsync(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("DeskFlow.M5Weather.");
        try
        {
            DateTime now = new(2026, 12, 29, 8, 0, 0, DateTimeKind.Utc);

            // 1. Reliable English -> Chinese mapping + unknown preserved + ambiguous namesake preserved
            check(WeatherService.NormalizeCityDisplayName("Guangzhou", 23.13, 113.26) == "广州",
                "m5-1a Guangzhou maps reliably to 广州");
            check(WeatherService.NormalizeCityDisplayName("Beijing City", 39.90, 116.41) == "北京",
                "m5-1a Beijing City maps reliably to 北京");
            check(WeatherService.NormalizeCityDisplayName("Mountain View", 37.39, -122.08) == "Mountain View",
                "m5-1a unknown English city preserved verbatim without guessing");
            check(WeatherService.NormalizeCityDisplayName("London", 42.98, -81.24) == "London",
                "m5-1a distant namesake London (Ontario) preserved instead of false mapping to UK 伦敦");

            // 2. Auto-locate success -> publishes Chinese city, fires AutoLocated, saves separate auto cache
            var fetcher = new MockWeatherFetcher(() => now)
            {
                AutoCity = new CityOption("Guangzhou", "Guangdong", 23.13, 113.26),
                TempC = 26,
                WeatherCode = 0
            };
            using (var svc = new WeatherService(temp.FullName, fetcher, () => now))
            {
                CityOption? located = null;
                svc.AutoLocated += c => located = c;
                var cfg = new WeatherConfig { AutoLocate = true, CityName = "" };
                await svc.ApplyConfigAsync(cfg, forceRefresh: true);
                check(svc.CurrentState == WeatherStateKind.Ready &&
                      svc.Current?.CityName == "广州" &&
                      located?.Name == "广州" &&
                      Math.Abs(svc.Current.TemperatureC - 26) < 0.1,
                    "m5-1a auto-locate success normalizes city to 广州 and emits AutoLocated");
            }

            // 3. Auto-locate failure WITH cache -> immediately reuses cached city & marks IsStale=true
            now = now.AddHours(2);
            var failingFetcher = new MockWeatherFetcher(() => now) { FailAutoLocate = true, FailFetch = true };
            using (var svc = new WeatherService(temp.FullName, failingFetcher, () => now))
            {
                var cfg = new WeatherConfig
                {
                    AutoLocate = true,
                    LastAutoCityName = "广州",
                    LastAutoLatitude = 23.13,
                    LastAutoLongitude = 113.26
                };
                await svc.ApplyConfigAsync(cfg, forceRefresh: true);
                check(svc.CurrentState == WeatherStateKind.Ready &&
                      svc.Current?.CityName == "广州" &&
                      svc.Current.IsStale,
                    "m5-1a auto-locate failure with cache keeps 广州 marked stale with update time");
            }

            // 4. Auto-locate failure WITHOUT cache -> transitions to Failed (never stuck in Loading!)
            var emptyCacheDir = Directory.CreateTempSubdirectory("DeskFlow.M5WeatherEmpty.");
            try
            {
                using var svc = new WeatherService(emptyCacheDir.FullName, failingFetcher, () => now);
                await svc.ApplyConfigAsync(new WeatherConfig { AutoLocate = true }, forceRefresh: true);
                check(svc.CurrentState == WeatherStateKind.Failed && svc.Current is null,
                    "m5-1a auto-locate failure without cache enters Failed so UI shows 选择城市");
            }
            finally { try { emptyCacheDir.Delete(true); } catch { } }

            // 5. Turning AutoLocate OFF cancels in-flight auto-locate and prevents stale write-back!
            var autoStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseAuto = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var slowAutoFetcher = new MockWeatherFetcher(() => now)
            {
                CustomAutoLocateAsync = async ct =>
                {
                    autoStarted.TrySetResult();
                    try { await Task.Delay(5000, ct); }
                    catch (OperationCanceledException) { throw; }
                    await releaseAuto.Task;
                    return new CityOption("Shanghai", "Shanghai", 31.23, 121.47);
                }
            };
            using (var svc = new WeatherService(temp.FullName, slowAutoFetcher, () => now))
            {
                int autoCallbacks = 0;
                svc.AutoLocated += _ => autoCallbacks++;
                var tAuto = svc.ApplyConfigAsync(new WeatherConfig { AutoLocate = true }, forceRefresh: true);
                await autoStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

                // User turns AutoLocate OFF with no manual city -> must cancel & make zero further calls!
                await svc.ApplyConfigAsync(new WeatherConfig { AutoLocate = false, CityName = "" });
                releaseAuto.TrySetResult();
                await tAuto;
                check(svc.CurrentState == WeatherStateKind.Unconfigured && svc.Current is null && autoCallbacks == 0,
                    "m5-1a disabling AutoLocate cancels in-flight locate and blocks stale write-back");
            }
        }
        finally { try { temp.Delete(true); } catch { } }
    }

    private static void RunM51ClockWidgetAndDateChecks(Action<bool, string> check)
    {
        using var w = new ClockWeatherWidget(startTimer: false);
        var hostMetrics = ResponsiveLayoutEngine.Compute(1707, 1019, new StageLayoutInput(ShowDateRow: true)).Center;
        w.ApplyMetrics(hostMetrics);
        w.ApplyDisplayPreferences(showCity: true, showDateLine: true, showWeekdayText: true);

        // Cross-day date calibration
        w.UpdateClock(new DateTime(2026, 12, 28, 23, 59, 0));
        string day1 = w.DisplayedDateText;
        w.UpdateClock(new DateTime(2026, 12, 29, 0, 0, 0));
        string day2 = w.DisplayedDateText;
        check(day1.Contains("12月28日") && day2.Contains("12月29日") && w.DisplayedClockText == "00:00",
            $"m5-1a clock & date update across midnight ({day1} -> {day2})");

        // City display on success + hide city toggle
        var gzSnap = new WeatherSnapshot
        {
            CityName = "Guangzhou",
            Latitude = 23.13,
            Longitude = 113.26,
            TemperatureC = 26,
            ApparentC = 27,
            HumidityPercent = 65,
            WindKmh = 12,
            WeatherCode = 0,
            IsDay = true,
            FetchedAtUtc = DateTime.UtcNow
        };
        w.RenderWeather(gzSnap, hasCity: false, cityName: "", autoLocate: true, state: WeatherStateKind.Ready);
        check(w.IsCityVisible && w.DisplayedCityText == "广州" && w.DisplayedWeatherText == "晴 26°C",
            $"m5-1a auto-located snapshot renders city + condition + temp ('{w.DisplayedCityText}' '{w.DisplayedWeatherText}')");

        // Failed without cache shows 选择城市
        w.RenderWeather(null, hasCity: false, cityName: "", autoLocate: true, state: WeatherStateKind.Failed);
        check(!w.IsCityVisible && w.DisplayedWeatherText == "选择城市",
            "m5-1a failed weather without cache displays 选择城市 instead of infinite 定位中");

        // Long city name truncates ONLY city, keeping weather + temp intact inside pill bounds
        var longSnap = new WeatherSnapshot
        {
            CityName = "呼和浩特市赛罕区超级无敌示例超长地名测试区",
            TemperatureC = 18,
            WeatherCode = 2,
            IsDay = true,
            FetchedAtUtc = DateTime.UtcNow
        };
        w.RenderWeather(longSnap, hasCity: true, cityName: longSnap.CityName, autoLocate: false, state: WeatherStateKind.Ready);
        w.Measure(new Size(hostMetrics.Bounds.Width, 240));
        w.Arrange(new Rect(0, 0, hostMetrics.Bounds.Width, 240));
        w.UpdateLayout();
        check(w.WeatherPillElement.ActualWidth <= hostMetrics.Bounds.Width - 10 &&
              w.DisplayedWeatherText == "多云 18°C",
            $"m5-1a long city name stays inside center bounds ({w.WeatherPillElement.ActualWidth:0} <= {hostMetrics.Bounds.Width - 10:0}) keeping '{w.DisplayedWeatherText}'");

        // Small screen (781x399) hides optional date row to protect favorites grid
        var smallMetrics = ResponsiveLayoutEngine.Compute(781, 399, new StageLayoutInput(ShowDateRow: true)).Center;
        check(!smallMetrics.EffectiveShowDateRow && hostMetrics.EffectiveShowDateRow,
            "m5-1a optional date row shown on 1707x1019 and auto-hidden on 781x399 to protect favorites");
    }

    // --- M5-1B: Startup Telemetry & Scan Cache ---
    private static void RunM51StartupAndScanCacheChecks(Action<bool, string> check)
    {
        var metrics = new StartupMetrics();
        metrics.Mark("config");
        metrics.Mark("scan", "items=50,reused=48,lnk=2");
        metrics.Mark("firstInteractive");
        string line = metrics.BuildSummaryLine();
        string report = metrics.BuildDiagnosticsReport();
        check(line.Contains("config=") && line.Contains("firstInteractive=") && !line.Contains("微信") && !line.Contains("广州"),
            "m5-1b StartupMetrics logs structured ms milestones without private filenames/cities");
        check(report.Contains("首屏可操作") && report.Contains("启动入口"),
            "m5-1b StartupMetrics diagnostics report formats cleanly for Advanced settings");

        if (Program.Headless) { Console.WriteLine("SKIP real desktop benchmark on CI"); return; }
        var saved = Path.Combine(LayoutStore.Root, "layout.json");
        if (File.Exists(saved))
        {
            var current = JsonSerializer.Deserialize<LayoutDocument>(File.ReadAllBytes(saved), LayoutStore.Json)!;
            var prior = new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in current.Items.Values) prior[item.FilePath] = item;
            DesktopScanner.Scan([], prior, x => Console.WriteLine($"BENCH persisted reused={x.CacheReused},resolved={x.ShortcutsResolved}")).GetAwaiter().GetResult();
        }
        // Benchmark real read-only desktop scan: cold vs warm metadata cache reuse (3 samples)
        DesktopScanStats? coldStats = null;
        var swCold = Stopwatch.StartNew();
        var coldEntries = DesktopScanner.Scan([], null, s => coldStats = s).GetAwaiter().GetResult();
        swCold.Stop();

        var cacheByPath = coldEntries.ToDictionary(e => e.Item.FilePath, e => e.Item, StringComparer.OrdinalIgnoreCase);
        var warmTimes = new List<double>();
        DesktopScanStats? warmStats = null;
        for (int i = 0; i < 3; i++)
        {
            var sw = Stopwatch.StartNew();
            DesktopScanner.Scan([], cacheByPath, s => warmStats = s).GetAwaiter().GetResult();
            sw.Stop();
            warmTimes.Add(Math.Round(sw.Elapsed.TotalMilliseconds, 1));
        }

        Console.WriteLine($"BENCH scan cold={swCold.Elapsed.TotalMilliseconds:0.0}ms (total={coldStats?.TotalItems}, lnk={coldStats?.ShortcutsResolved}) | warm(n=3)=[{string.Join(",", warmTimes)}]ms (reused={warmStats?.CacheReused}, lnk={warmStats?.ShortcutsResolved})");
        check(coldStats is not null && warmStats is not null &&
              (coldStats.ShortcutsResolved == 0 || warmStats.CacheReused > 0),
            $"m5-1b DesktopScanner shortcut cache reuses unchanged entries (cold lnk={coldStats?.ShortcutsResolved}, warm reused={warmStats?.CacheReused})");
    }

    // --- M5-2: Wallpaper Theming (6 modes, 0/35/65%, borders, regional sampling) ---
    private static void RunM52WallpaperThemingChecks(Action<bool, string> check)
    {
        var mon = new PixelRect(0, 0, 2560, 1600);
        var work = new PixelRect(0, 0, 2560, 1528);
        var clockDip = new DipRect(650, 140, 396, 120);
        var railDip = new DipRect(24, 30, 240, 900);
        var centerCard = new DipRect(650, 340, 396, 396);
        var rightStage = new DipRect(1220, 160, 456, 460);

        WallpaperSamplingContext Ctx(DesktopThemeMode mode, double opacity = 0.35, double tint = 0.68, double border = 0.65,
            DipRect? customCenter = null, Color? customGlass = null, Color? customAccent = null) =>
            new(mon, work, 1.5, WallpaperPositionMode.Fill, mode, clockDip, railDip,
                customCenter ?? centerCard, rightStage, opacity, tint, border, customGlass, customAccent);

        // 1. Desert warm wallpaper -> warm glass & apricot/orange accent
        var desert = MakeGradientImage(160, 100, Color.FromRgb(218, 134, 62), Color.FromRgb(126, 68, 36));
        var pDesert = WallpaperPaletteExtractor.Extract(desert, Ctx(DesktopThemeMode.WallpaperAuto), false);
        check(pDesert.GlassStart.R > pDesert.GlassStart.B + 8 && pDesert.AccentColor.R > pDesert.AccentColor.B + 30,
            $"m5-2 desert wallpaper produces warm glass ({pDesert.GlassStart}) & accent ({pDesert.AccentColor})");

        // 2. Blue sky wallpaper -> cool blue glass & accent
        var sky = MakeGradientImage(160, 100, Color.FromRgb(64, 132, 214), Color.FromRgb(36, 78, 148));
        var pSky = WallpaperPaletteExtractor.Extract(sky, Ctx(DesktopThemeMode.WallpaperAuto), false);
        check(pSky.GlassStart.B > pSky.GlassStart.R + 10 && pSky.AccentColor.B > pSky.AccentColor.R + 20,
            $"m5-2 blue sky wallpaper produces cool blue glass ({pSky.GlassStart}) & accent ({pSky.AccentColor})");

        // 3. Forest green wallpaper -> pine/mint glass & accent
        var forest = MakeGradientImage(160, 100, Color.FromRgb(32, 112, 66), Color.FromRgb(18, 64, 38));
        var pForest = WallpaperPaletteExtractor.Extract(forest, Ctx(DesktopThemeMode.WallpaperAuto), false);
        check(pForest.GlassStart.G > pForest.GlassStart.R && pForest.GlassStart.G > pForest.GlassStart.B,
            $"m5-2 forest wallpaper produces green glass ({pForest.GlassStart}) & accent ({pForest.AccentColor})");

        // 4. B&W monochrome wallpaper -> stays strictly neutral (zero artificial saturation!)
        var mono = MakeGradientImage(160, 100, Color.FromRgb(110, 110, 110), Color.FromRgb(42, 42, 42));
        var pMono = WallpaperPaletteExtractor.Extract(mono, Ctx(DesktopThemeMode.WallpaperAuto), false);
        int monoSpread = Math.Max(pMono.GlassStart.R, Math.Max(pMono.GlassStart.G, pMono.GlassStart.B)) -
                         Math.Min(pMono.GlassStart.R, Math.Min(pMono.GlassStart.G, pMono.GlassStart.B));
        check(monoSpread <= 8, $"m5-2 monochrome B&W wallpaper stays strictly neutral (spread={monoSpread})");

        // 5. Snow bright wallpaper -> Light glass with dark ink & non-glare subtle border
        var snow = MakeGradientImage(160, 100, Color.FromRgb(242, 246, 250), Color.FromRgb(218, 228, 240));
        var pSnow = WallpaperPaletteExtractor.Extract(snow, Ctx(DesktopThemeMode.WallpaperAuto), false);
        check(pSnow.IsLightGlass && pSnow.CardPrimaryInk.R < 40 && pSnow.RimStart.A > 0 && pSnow.RimStart.R < 220,
            "m5-2 snow wallpaper uses light glass with dark ink and non-glare visible border");

        // 6. All 6 modes produce distinct valid outputs on the same desert wallpaper
        var pVivid = WallpaperPaletteExtractor.Extract(desert, Ctx(DesktopThemeMode.WallpaperVivid), false);
        var pMinimal = WallpaperPaletteExtractor.Extract(desert, Ctx(DesktopThemeMode.MinimalTransparent), false);
        var pCustom = WallpaperPaletteExtractor.Extract(desert, Ctx(DesktopThemeMode.Custom,
            customGlass: Color.FromRgb(30, 56, 88), customAccent: Color.FromRgb(250, 180, 70)), false);
        var pLegacy = WallpaperPaletteExtractor.Extract(desert, Ctx(DesktopThemeMode.NeutralClassic), false);
        check(pVivid.GlassStart.R - pVivid.GlassStart.B >= pDesert.GlassStart.R - pDesert.GlassStart.B &&
              pMinimal.GlassAlphaScale < 0.5 &&
              pCustom.AccentColor == Color.FromRgb(250, 180, 70) &&
              pLegacy.GlassStart == StagePalette.NeutralDark.GlassStart,
            "m5-2 Vivid, MinimalTransparent, Custom, and legacy NeutralClassic modes behave distinctly and compatibly");

        // 7. 0%, 35%, 65% opacity range & ProfileService doesn't clamp 65% back to 35%
        check(TileVisuals.FavoritesCardAlpha(0) == 0 &&
              TileVisuals.FavoritesCardAlpha(0.65) > TileVisuals.FavoritesCardAlpha(0.35) + 0.15,
            $"m5-2 opacity 0%/35%/65% scales monotonically without clamping at 35% (35%={TileVisuals.FavoritesCardAlpha(0.35):0.00}, 65%={TileVisuals.FavoritesCardAlpha(0.65):0.00})");
        var pDoc = new LayoutDocument();
        pDoc.Settings.BoxOpacity = 0.65;
        pDoc.Settings.ThemeMode = DesktopThemeMode.WallpaperVivid;
        pDoc.Settings.TintStrength = 0.85;
        pDoc.Settings.BorderStrength = 0.0;
        var savedProf = ProfileService.CaptureCurrent(pDoc, "高透明度");
        pDoc.Settings.BoxOpacity = 0.10;
        ProfileService.Apply(pDoc, savedProf.Id);
        check(Math.Abs(pDoc.Settings.BoxOpacity - 0.65) < 0.001 &&
              pDoc.Settings.ThemeMode == DesktopThemeMode.WallpaperVivid &&
              Math.Abs(pDoc.Settings.TintStrength - 0.85) < 0.001,
            "m5-2 ProfileService preserves 65% opacity and new M5 theme fields without clamping to 35%");

        // 8. Border off or BorderStrength=0 leaves ZERO residual fixed white edge
        TileVisuals.Palette = WallpaperPaletteExtractor.Extract(desert, Ctx(DesktopThemeMode.WallpaperAuto, border: 0.0), false);
        check(ReferenceEquals(TileVisuals.DynamicGlassRim(true), Brushes.Transparent) &&
              ReferenceEquals(TileVisuals.DynamicGlassRim(false), Brushes.Transparent) &&
              ReferenceEquals(TileVisuals.DynamicCardBorder(false), Brushes.Transparent),
            "m5-2 borders disabled or 0% strength leave zero residual fixed white rim");

        // 9. Zero opacity NEVER gets secret CardAlphaBoost even on opposing bright/dark regions
        var pZero = WallpaperPaletteExtractor.Extract(snow, Ctx(DesktopThemeMode.WallpaperDark, opacity: 0.0), false);
        check(pZero.CardAlphaBoost == 0.0, "m5-2 zero opacity strictly forbids hidden CardAlphaBoost");

        // 10. Moving card region over split dark/bright wallpaper flips local Auto polarity
        var split = MakeSplitHorizontalImage(160, 100, left: Color.FromRgb(18, 22, 32), right: Color.FromRgb(242, 245, 250));
        var onDark = WallpaperPaletteExtractor.Extract(split, Ctx(DesktopThemeMode.WallpaperAuto, customCenter: new DipRect(60, 200, 396, 396)), false);
        var onBright = WallpaperPaletteExtractor.Extract(split, new WallpaperSamplingContext(
            mon, work, 1.5, WallpaperPositionMode.Fill, DesktopThemeMode.WallpaperAuto,
            clockDip, railDip, new DipRect(1100, 200, 396, 396), new DipRect(1200, 200, 396, 396), 0.35, 0.68, 0.65), false);
        check(!onDark.IsLightGlass && onBright.IsLightGlass,
            "m5-2 moving panels across dark/bright split wallpaper updates local regional polarity");

        TileVisuals.Palette = StagePalette.NeutralDark;
    }

    // --- M5-3: Unified Menu & Settings Window ---
    private static void RunM53UnifiedMenuAndSettingsChecks(Action<bool, string> check)
    {
        // 1. Multi-monitor negative coordinate clamping & 4-edge taskbar clamping & submenu left-flip
        var negSecondary = new Rect(-1920, 0, 1920, 1040);
        var (nx, ny) = UnifiedMenuWindow.ComputeClampedPopupPosition(-40, 1020, 240, 320, negSecondary, preferAbove: true);
        check(nx >= negSecondary.Left && nx + 240 <= negSecondary.Right && ny >= negSecondary.Top && ny + 320 <= negSecondary.Bottom,
            $"m5-3 negative-coord secondary monitor menu clamped strictly inside ({nx:0},{ny:0})");

        var rightEdgeRow = new Rect(1700, 400, 220, 36);
        var (sx, sy) = UnifiedMenuWindow.ComputeSubmenuPosition(rightEdgeRow, 240, 260, new Rect(0, 0, 1920, 1040));
        check(sx < rightEdgeRow.Left && sx >= 0 && sy + 260 <= 1040,
            $"m5-3 submenu flips cleanly to left near right edge (subX={sx:0} < rowLeft={rightEdgeRow.Left:0})");

        // 2. Keyboard navigation skips separators & disabled items; repeated open/close leaks zero windows
        int clicked = 0;
        var specs = new List<UnifiedMenuItemSpec>
        {
            new() { Title = "Item 1", OnClick = () => clicked = 1 },
            UnifiedMenuItemSpec.Separator(),
            new() { Title = "Disabled", IsEnabled = false, OnClick = () => clicked = 99 },
            new() { Title = "Item 2", OnClick = () => clicked = 2 }
        };
        var navMenu = new UnifiedMenuWindow(specs);
        check(navMenu.InteractiveCount == 2, "m5-3 unified menu skips separators and disabled entries in interactive list");
        navMenu.HandleNavigationKeyForTest(Key.Down);
        check(navMenu.HighlightedIndex == 0, "m5-3 Down key selects first interactive item");
        navMenu.HandleNavigationKeyForTest(Key.Down);
        check(navMenu.HighlightedIndex == 1, "m5-3 second Down skips disabled item to Item 2");
        navMenu.HandleNavigationKeyForTest(Key.Enter);
        check(clicked == 2 && UnifiedMenuWindow.LiveWindowCount == 0,
            "m5-3 Enter invokes item and cleanly closes menu with zero leaked windows");

        // 3. Repeated open/close leak check (15 cycles off-screen)
        for (int i = 0; i < 15; i++)
        {
            var m = new UnifiedMenuWindow(specs) { Opacity = 0, ShowActivated = false };
            m.Left = -20000; m.Top = -20000;
            m.Show();
            m.CloseTree();
        }
        check(UnifiedMenuWindow.LiveWindowCount == 0,
            "m5-3 15 open/close menu cycles leave LiveWindowCount == 0 (no HWND accumulation)");

        // 4. Tray menu hierarchy: Classic templates hidden in ThreeColumnStage, shown in ClassicFences
        var app = EnsureWpfApp();
        var doc = new LayoutDocument();
        RuleEngine.EnsureFences(doc);
        SetPrivateField(app, "layout", doc);
        doc.Settings.WorkspaceMode = WorkspaceMode.ThreeColumnStage;
        var stageSpecs = TrayHost.BuildTrayMenuSpecs(app, _ => { });
        // Exercise actual HWND geometry, including the pre-Show measurement path.
        foreach (var screen in System.Windows.Forms.Screen.AllScreens)
        {
            var a = screen.WorkingArea;
            foreach (bool bottom in new[] { true, false })
            {
                var point = new System.Drawing.Point(bottom ? a.Right - 2 : a.Left + 2,
                    bottom ? a.Bottom - 2 : a.Top + 2);
                var popup = new UnifiedMenuWindow(stageSpecs) { Opacity = 0, ShowActivated = false };
                var sub = new UnifiedMenuWindow(Enumerable.Repeat(specs[0], 90).ToArray(), popup)
                    { Opacity = 0, ShowActivated = false };
                try
                {
                    void CheckBounds(Window window, string label)
                    {
                        window.UpdateLayout();
                        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                        check(NativeMethods.GetWindowRect(handle, out var r) &&
                            r.Left >= a.Left && r.Top >= a.Top && r.Right <= a.Right && r.Bottom <= a.Bottom &&
                            r.Right > r.Left && r.Bottom > r.Top,
                            $"m5 menu {label} inside {a} at {point} ({r.Left},{r.Top}..{r.Right},{r.Bottom})");
                    }
                    popup.ShowAtScreenPixel(point);
                    CheckBounds(popup, "tray");
                    var panel = (StackPanel)((ScrollViewer)((Border)popup.Content).Child).Content;
                    sub.ShowAsSubmenuFor((Border)panel.Children[0], false);
                    CheckBounds(sub, "submenu");
                    var scroll = (ScrollViewer)((Border)sub.Content).Child;
                    check(scroll.ScrollableHeight > 0, "m5 oversized submenu can scroll");
                }
                finally { sub.CloseTree(); popup.CloseTree(); }
            }
        }
        var layoutSubStage = stageSpecs.First(s => s.Title == "桌面布局").Children!;
        var profilesSubStage = layoutSubStage.First(s => s.Title == "布局存档").Children!;
        check(!profilesSubStage.Any(s => s.Title.Contains("画廊留白")),
            "m5-3 classic templates hidden from Tray menu in ThreeColumnStage mode");

        doc.Settings.WorkspaceMode = WorkspaceMode.ClassicFences;
        var classicSpecs = TrayHost.BuildTrayMenuSpecs(app, _ => { });
        var profilesSubClassic = classicSpecs.First(s => s.Title == "桌面布局").Children!
            .First(s => s.Title == "布局存档").Children!;
        check(profilesSubClassic.Any(s => s.Title.Contains("画廊留白")),
            "m5-3 classic templates visible in Tray menu when in ClassicFences mode");
        doc.Settings.WorkspaceMode = WorkspaceMode.ThreeColumnStage;

        // 5. SettingsWindow hydration & tab switching causes ZERO side effects; Cancel restores appearance draft
        doc.Settings.BoxOpacity = 0.35;
        doc.Settings.ThemeMode = DesktopThemeMode.WallpaperAuto;
        var sw = new SettingsWindow(app);
        for (int p = 0; p < 6; p++) sw.SelectPage(p);
        check(Math.Abs(doc.Settings.BoxOpacity - 0.35) < 0.001 &&
              doc.Settings.ThemeMode == DesktopThemeMode.WallpaperAuto &&
              !doc.Settings.HideNativeDesktopIcons,
            "m5-3 SettingsWindow hydration and switching all 6 pages causes zero unintended side effects");
        sw.Close();
    }

    // --- M5-4: Player Context Menu, Adaptive Width, Snap Guides, Scoped Undo ---
    private static void RunM54PlayerAndDesktopUxChecks(Action<bool, string> check)
    {
        using var player = new MediaPlayerWidget(startTimer: false);
        var caps = new MediaPlaybackCapabilities(true, true, true, true, true, true, true, true);
        var snap = new MediaSnapshot(
            HasSession: true,
            SourceAppId: "cloudmusic.exe",
            SourceDisplayName: "一个非常非常长的测试播放器音源应用名称",
            Title: "这是一首非常非常长的测试歌曲标题用于验证悬停滚动与溢出处理效果",
            Artist: "测试歌手",
            AlbumTitle: "测试专辑",
            PlaybackState: MediaPlaybackState.Playing,
            StartTime: TimeSpan.Zero,
            EndTime: TimeSpan.FromMinutes(4),
            Position: TimeSpan.FromSeconds(42),
            LastUpdatedUtc: DateTime.UtcNow,
            AlbumArt: null,
            DominantTint: Color.FromRgb(50, 90, 140),
            SessionGeneration: 1,
            ActiveSessionKey: "s1",
            IsShuffleActive: true,
            RepeatMode: MediaRepeatMode.None,
            Capabilities: caps,
            AvailableSessions:
            [
                new("s1", "cloudmusic.exe", "一个非常非常长的测试播放器音源应用名称", MediaPlaybackState.Playing, true),
                new("s2", "Spotify.exe", "Spotify", MediaPlaybackState.Paused, false)
            ]);
        player.UpdateAudio(new AudioVolumeSnapshot(true, 0.55f, false, 1));
        player.RenderSnapshot(snap);

        // 1. Context menu structure: Row 1 has 3 vector buttons; Repeat is radio submenu 关闭/列表/单曲 (no mixed wording!)
        check(typeof(DeskFlow.App).Assembly.GetName().Name == "DeskLattice", "release uses DeskLattice app host");
        foreach (var id in new[] { "QQMusic.exe", "cloudmusic.exe", "KuGou", "KwMusic", "QishuiMusic", "MiguMusic" })
            check(MediaSessionService.IsDomesticMusic(id), "music client " + id);
        check(MediaSessionService.NormalizeTrack("QQMusic", "Sample - Test", "") == ("Sample", "Test") &&
              MediaSessionService.NormalizeTrack("QQMusic", "A - B", "Known") == ("A - B", "Known"),
              "split combined domestic metadata only when artist missing");
        var lrc = Lyrics.Parse("[offset:+100]\n[00:01.2][00:04.20]Sample\n[00:01.200]示例\n[00:02.05]Next\n[00:03.00]");
        check(lrc.Length == 4 && lrc[0] == new LyricLine(1100, "Sample", "示例") && lrc[3].Ms == 4100,
            "LRC grouped translations, multiple stamps and offset");
        check(Lyrics.Find(lrc, 1099) == -1 && Lyrics.Find(lrc, 1100) == 0 && Lyrics.Find(lrc, 3000) == 2 &&
              Lyrics.Find(lrc, 2050) == 1 && Lyrics.Find([], 0) == -1, "LRC seek backwards and gaps");
        check(Lyrics.Merge(lrc, Lyrics.Parse("[00:02.000]下一项"))[1].Chinese == "下一项",
            "separate timed translation merged with tolerance");
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "Demo - Example.lrc"), "[00:04]Example");
            File.WriteAllText(Path.Combine(folder.FullName, "Demo - Example.zh.lrc"), "[00:04]示例");
            check(Lyrics.Load("Example", "Demo", folder.FullName).Single().Chinese == "示例" &&
                Lyrics.Load("Example", "Other", folder.FullName).Length == 0, "local bilingual lookup isolates artists");
        }
        finally { folder.Delete(true); }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { Lyrics.TranslateAsync(lrc, cancel.Token).GetAwaiter().GetResult(); throw new Exception("cancel expected"); }
        catch (OperationCanceledException) { check(true, "cancel translation on track switch"); }
        using var spotify = new MediaPlayerWidget(startTimer: false);
        spotify.RenderSnapshot(snap with { SourceDisplayName = "Spotify", SourceAppId = "Spotify.exe" });
        var options = spotify.BuildContextMenuForTest().Items.OfType<MenuItem>().ToArray();
        check(options.Any(i => Equals(i.Header, "打开已点赞歌曲")) && options.Any(i => Equals(i.Header, "歌词")),
            "Spotify exposes liked tracks link and lyric controls");
        using (var timed = new MediaPlayerWidget(startTimer: false))
        {
            var timeline = snap with { PlaybackState = MediaPlaybackState.Paused, Position = TimeSpan.FromSeconds(1.5) };
            timed.RenderSnapshot(timeline);
            SetPrivateField(timed, "lyrics", lrc);
            timed.UpdateProgressVisual(DateTime.UtcNow);
            string Label(string field) => ((TextBlock)typeof(MediaPlayerWidget).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(timed)!).Text;
            check(Label("titleText") == "Sample" && Label("artistText") == "示例", "player shows current original plus translation");
            timed.RenderSnapshot(timeline with { Position = TimeSpan.FromSeconds(2.2) });
            check(Label("titleText") == "Next", "player resyncs lyric after seeking");
            timed.RenderSnapshot(timeline with { Title = "Other" });
            check(Label("titleText") == "Other" && Label("artistText") != "示例", "new track clears previous lyrics");
        }
        var ctx = player.BuildContextMenuForTest();
        check(ctx.Items[0] is MenuItem { Header: UniformGrid ug } && ug.Children.Count == 3,
            "m5-4 player context menu Row 1 hosts 3 compact vector transport buttons");
        var preview = RenderMenu(ctx);
        if (Environment.GetEnvironmentVariable("DESKFLOW_MENU_PREVIEW") is string path) SavePng(preview, path);
        var strip = (UniformGrid)((MenuItem)ctx.Items[0]).Header;
        var toggle = (Button)strip.Children[1];
        var center = toggle.TranslatePoint(new Point(toggle.ActualWidth / 2, 0), ctx);
        check(toggle.ActualHeight == 40 && strip.ActualHeight >= 40 && Math.Abs(center.X - ctx.ActualWidth / 2) < 1,
            $"player center button unclipped and centered ({center.X}/{ctx.ActualWidth}, {toggle.ActualHeight})");
        foreach (var sep in ctx.Items.OfType<Separator>())
        {
            var line = (FrameworkElement)VisualTreeHelper.GetChild(sep, 0);
            var x = line.TranslatePoint(new Point(), ctx).X;
            check(line.ActualWidth >= ctx.ActualWidth - 20 && Math.Abs(x - 9) <= 1,
                $"player divider spans inner width ({x}, {line.ActualWidth}/{ctx.ActualWidth})");
        }
        var menuItems = ctx.Items.OfType<MenuItem>().ToList();
        check(!menuItems.Any(m => (m.Header as string ?? "").Contains("关闭（开启）")),
            "m5-4 player context menu eliminates mixed '关闭（开启）' wording");
        var repMenu = menuItems.FirstOrDefault(m => (m.Header as string) == "循环模式");
        check(repMenu is not null && repMenu.Items.Count == 3 &&
              repMenu.Items.OfType<MenuItem>().Select(m => m.Header as string).SequenceEqual(["关闭", "列表", "单曲"]),
            "m5-4 repeat mode uses exclusive radio submenu 关闭 / 列表 / 单曲");
        check(menuItems.Any(m => (m.Header as string) == "音量合成器…"),
            "m5-4 player context menu exposes system volume mixer entry");

        // 2. Narrow width 220 DIP still fits core controls cleanly without overlap
        player.Width = 220;
        player.Height = 148;
        player.Measure(new Size(220, 148));
        player.Arrange(new Rect(0, 0, 220, 148));
        player.UpdateLayout();
        check(player.ControlsBarElement.ActualWidth <= 220 && player.ActualHeight == 148,
            "m5-4 player adapts cleanly down to 220 DIP without assuming 310 DIP minimum");

        // 3. Volume drag hot-swap cancels active volume drag cleanly
        var downVol = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent,
            Source = player.VolumeHitSurface
        };
        player.VolumeHitSurface.RaiseEvent(downVol);
        check(player.IsVolumeDragging, "m5-4 volume drag enters active dragging state");
        player.UpdateAudio(new AudioVolumeSnapshot(true, 0.7f, false, DeviceGeneration: 2));
        check(!player.IsVolumeDragging, "m5-4 audio device hot-swap cancels active volume drag cleanly");

        // 4. Snap alignment computes guides cleanly
        var plan = ResponsiveLayoutEngine.Compute(1707, 1019);
        var (snapX, snapY) = DeskFlow.App.ComputeStageSnap(
            plan, right: false,
            x: (plan.WorkW - plan.Center.Bounds.Width) / 2.0 + 6,
            y: plan.OuterMarginY + 5,
            plan.Center.Bounds.Width, plan.Center.Bounds.Height,
            out var gx, out var gy);
        check(gx is not null && gy is not null &&
              Math.Abs(snapX - (plan.WorkW - plan.Center.Bounds.Width) / 2.0) < 0.1 &&
              Math.Abs(snapY - plan.OuterMarginY) < 0.1,
            "m5-4 ComputeStageSnap snaps to center axis & top margin with guide coordinates");

        // 5. Scoped Layout Undo respects LockPositions
        var app = EnsureWpfApp();
        var doc = new LayoutDocument();
        RuleEngine.EnsureFences(doc);
        SetPrivateField(app, "layout", doc);
        doc.Stage.CenterPosition = new StagePosition(0.42, 0.18);
        app.PushLayoutUndoSnapshot(new StagePosition(0.30, 0.10), null);
        doc.Stage.LockPositions = true;
        check(!app.UndoLastLayoutOperation() && doc.Stage.CenterPosition.X == 0.42,
            "m5-4 layout undo is strictly disabled when LockPositions is true");
        doc.Stage.LockPositions = false;
        check(app.UndoLastLayoutOperation() && Math.Abs(doc.Stage.CenterPosition!.X - 0.30) < 0.001,
            "m5-4 layout undo restores previous stage position when unlocked");
    }

    // --- Real WPF Offscreen Screenshot Generator for M5 Visual Verification ---
    internal static void RenderVisualVerificationSuite(string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var app = EnsureWpfApp();

        // Build realistic desktop model with real icons (read-only scan!)
        var entries = DesktopScanner.Scan([]).GetAwaiter().GetResult();
        var doc = new LayoutDocument();
        RuleEngine.EnsureFences(doc);
        var active = DesktopScanner.Align(doc, entries);
        RuleEngine.Assign(doc, active.Values.Select(e => e.Item));
        LayoutMigrationService.SeedInitialStageContent(doc, active.Keys.ToHashSet());
        LeftRailService.Normalize(doc, active.Keys.ToHashSet());
        doc.Settings.BoxOpacity = 0.35; // User's known 35% scene
        doc.Settings.ShowBorders = true;
        doc.Stage.Weather = new WeatherConfig
        {
            AutoLocate = true,
            LastAutoCityName = "广州",
            LastAutoLatitude = 23.13,
            LastAutoLongitude = 113.26,
            ShowCityName = true,
            ShowDate = true,
            ShowWeekday = true
        };
        SetPrivateField(app, "layout", doc);
        SetPrivateProp(app, "Active", active);

        using var extractor = new IconExtractorService();
        var itemIcons = new Dictionary<string, Task<BitmapSource?>>();
        foreach (var kv in active) itemIcons[kv.Key] = extractor.Get(kv.Value, highPriority: true);
        var sysIcons = new Dictionary<string, Task<BitmapSource?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var sys in SystemItems.All) sysIcons[sys.Id] = extractor.GetParsingPath(sys.ParsingPath);
        Task.WhenAll(itemIcons.Values.Concat(sysIcons.Values)).GetAwaiter().GetResult();
        SetPrivateProp(app, "Images", itemIcons);
        SetPrivateProp(app, "SystemIcons", sysIcons);

        // Create 3 distinct atmospheric wallpapers (Desert, Blue Sky, Forest)
        var desertWp = MakeScenicWallpaper(1707, 1019, Color.FromRgb(228, 148, 78), Color.FromRgb(176, 94, 48), Color.FromRgb(82, 42, 26));
        var skyWp = MakeScenicWallpaper(1707, 1019, Color.FromRgb(76, 152, 232), Color.FromRgb(124, 186, 240), Color.FromRgb(32, 64, 112));
        var forestWp = MakeScenicWallpaper(1707, 1019, Color.FromRgb(42, 108, 72), Color.FromRgb(24, 72, 48), Color.FromRgb(14, 38, 28));

        var gzWeather = new WeatherSnapshot
        {
            CityName = "Guangzhou",
            Latitude = 23.13,
            Longitude = 113.26,
            TemperatureC = 26,
            ApparentC = 27,
            HumidityPercent = 64,
            WindKmh = 11,
            WeatherCode = 0,
            IsDay = true,
            FetchedAtUtc = DateTime.UtcNow,
            IsAutoLocated = true
        };
        var mediaSnap = new MediaSnapshot(
            HasSession: true,
            SourceAppId: "cloudmusic.exe",
            SourceDisplayName: "网易云音乐",
            Title: "稻香",
            Artist: "周杰伦",
            AlbumTitle: "魔杰座",
            PlaybackState: MediaPlaybackState.Playing,
            StartTime: TimeSpan.Zero,
            EndTime: TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(43),
            Position: TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(28),
            LastUpdatedUtc: DateTime.UtcNow,
            AlbumArt: MakeAlbumArt(160, 160),
            DominantTint: Color.FromRgb(148, 92, 46),
            SessionGeneration: 1,
            ActiveSessionKey: "s1",
            IsShuffleActive: true,
            RepeatMode: MediaRepeatMode.List,
            Capabilities: new MediaPlaybackCapabilities(true, true, true, true, true, true, true, true),
            AvailableSessions:
            [
                new("s1", "cloudmusic.exe", "网易云音乐", MediaPlaybackState.Playing, true),
                new("s2", "Spotify.exe", "Spotify", MediaPlaybackState.Paused, false)
            ]);

        // 1. Render 3 wallpapers under 智能跟随 (WallpaperAuto @ 35%)
        RenderStageScene(app, doc, desertWp, DesktopThemeMode.WallpaperAuto, gzWeather, mediaSnap, null,
            Path.Combine(outputDir, "01_auto_desert.png"));
        RenderStageScene(app, doc, skyWp, DesktopThemeMode.WallpaperAuto, gzWeather, mediaSnap, "game",
            Path.Combine(outputDir, "02_auto_sky_expanded.png"));
        RenderStageScene(app, doc, forestWp, DesktopThemeMode.WallpaperAuto, gzWeather, mediaSnap, null,
            Path.Combine(outputDir, "03_auto_forest.png"));

        // 2. Render 6 modes grid (3x2 composite) on the same Desert wallpaper for clear side-by-side comparison!
        var sixModes = new (DesktopThemeMode Mode, string Title)[]
        {
            (DesktopThemeMode.WallpaperAuto, "智能跟随"),
            (DesktopThemeMode.WallpaperDark, "深色玻璃"),
            (DesktopThemeMode.WallpaperLight, "浅色玻璃"),
            (DesktopThemeMode.WallpaperVivid, "原彩玻璃"),
            (DesktopThemeMode.MinimalTransparent, "极简透明"),
            (DesktopThemeMode.Custom, "自定义")
        };
        doc.Settings.CustomGlassHex = "#241E38";
        doc.Settings.CustomAccentHex = "#C084FC";
        var modeBitmaps = new List<(string Label, BitmapSource Bmp)>();
        foreach (var (mode, title) in sixModes)
        {
            var bmp = RenderStageSceneToBitmap(app, doc, desertWp, mode, gzWeather, mediaSnap, null, scale: 0.5);
            modeBitmaps.Add((title, bmp));
        }
        SaveContactSheet(modeBitmaps, 3, 2, Path.Combine(outputDir, "04_six_modes_same_wallpaper.png"));

        // 3. Render real SettingsWindow (外观 page + 小组件 page + 高级 page)
        doc.Settings.ThemeMode = DesktopThemeMode.WallpaperAuto;
        doc.Settings.LightFlyouts = false;
        SurfaceKit.SyncMenuResources();
        var swDark = new SettingsWindow(app);
        SaveVisualElement(swDark.Content as FrameworkElement, 708, 528, Path.Combine(outputDir, "05_settings_appearance_dark.png"), detach: false);
        swDark.SelectPage(3);
        SaveVisualElement(swDark.Content as FrameworkElement, 708, 528, Path.Combine(outputDir, "06_settings_widgets_dark.png"), detach: false);
        swDark.Close();

        // 4. Render real UnifiedMenuWindow (Tray menu) + MediaPlayer ContextMenu side-by-side
        var traySpecs = TrayHost.BuildTrayMenuSpecs(app, _ => { });
        var trayMenu = new UnifiedMenuWindow(traySpecs);
        var trayContent = (FrameworkElement)trayMenu.Content;
        trayContent.Measure(new Size(360, 800));
        trayContent.Arrange(new Rect(trayContent.DesiredSize));
        trayContent.UpdateLayout();
        SaveVisualElement(trayContent, trayContent.DesiredSize.Width, trayContent.DesiredSize.Height,
            Path.Combine(outputDir, "07_tray_menu_unified.png"));
        trayMenu.CloseTree();

        using var playerForMenu = new MediaPlayerWidget(startTimer: false);
        playerForMenu.UpdateAudio(new AudioVolumeSnapshot(true, 0.62f, false, 1));
        playerForMenu.RenderSnapshot(mediaSnap);
        var playerCtx = playerForMenu.BuildContextMenuForTest();
        SavePng(RenderMenu(playerCtx), Path.Combine(outputDir, "08_player_context_menu.png"));

        Console.WriteLine($"M5 visual verification screenshots saved to: {outputDir}");
    }

    private static BitmapSource RenderMenu(ContextMenu ctx)
    {
        ctx.Visibility = Visibility.Visible;
        ctx.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        ctx.Arrange(new Rect(ctx.DesiredSize));
        ctx.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(ctx.ActualWidth * 1.5),
            (int)Math.Ceiling(ctx.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
        bitmap.Render(ctx);
        return bitmap;
    }

    private static void RenderStageScene(
        DeskFlow.App app, LayoutDocument doc, BitmapSource wallpaper, DesktopThemeMode mode,
        WeatherSnapshot weather, MediaSnapshot media, string? expandedCatId, string outPath)
    {
        var bmp = RenderStageSceneToBitmap(app, doc, wallpaper, mode, weather, media, expandedCatId, scale: 1.0);
        SavePng(bmp, outPath);
    }

    private static BitmapSource RenderStageSceneToBitmap(
        DeskFlow.App app, LayoutDocument doc, BitmapSource wallpaper, DesktopThemeMode mode,
        WeatherSnapshot weather, MediaSnapshot media, string? expandedCatId, double scale)
    {
        const double workW = 1707, workH = 1019;
        doc.Settings.ThemeMode = mode;
        doc.Stage.ExpandedCategoryId = expandedCatId;

        var decoded = DecodeBitmapSourceForSampling(wallpaper);
        var plan = ResponsiveLayoutEngine.Compute(workW, workH, new StageLayoutInput(
            LeftSlotCount: Math.Clamp(doc.Stage.LeftRailSlots.Count, 1, 30),
            CategoryCount: doc.Fences.Count,
            ExpandedCategoryIndex: expandedCatId is null ? null : doc.Fences.FindIndex(f => f.Id == expandedCatId),
            ExpandedContentDesiredHeight: 240,
            MediaActive: true,
            FavoritesCount: doc.Stage.Favorites.Count,
            ShowDateRow: true,
            ShowMediaPlayer: true));

        var mon = new PixelRect(0, 0, (int)workW, (int)workH);
        var ctx = new WallpaperSamplingContext(
            mon, mon, 1.0, WallpaperPositionMode.Fill, mode,
            new DipRect(plan.Center.Bounds.X, plan.Center.Bounds.Y, plan.Center.Bounds.Width, plan.Center.ClockLocalRect.Height),
            plan.Left.Bounds,
            new DipRect(plan.Center.Bounds.X + plan.Center.FavoritesLocalRect.X, plan.Center.Bounds.Y + plan.Center.FavoritesLocalRect.Y,
                plan.Center.FavoritesLocalRect.Width, plan.Center.FavoritesLocalRect.Height),
            plan.Right.Bounds,
            doc.Settings.BoxOpacity, doc.Settings.TintStrength, doc.Settings.ShowBorders ? doc.Settings.BorderStrength : 0,
            DeskFlow.App.TryParseHexColor(doc.Settings.CustomGlassHex),
            DeskFlow.App.TryParseHexColor(doc.Settings.CustomAccentHex));
        TileVisuals.Palette = WallpaperPaletteExtractor.Extract(decoded, ctx, false);

        var railWin = new ShortcutRailWindow(app, () => { });
        var centerWin = new CenterStageWindow(app, () => { });
        var rightWin = new RightStageWindow(app, () => { });
        centerWin.ApplySettings();
        rightWin.ApplySettings();
        railWin.Render(plan.Left, app.Images, app.SystemIcons);
        centerWin.RenderFavorites(plan.Center, app.Images);
        centerWin.UpdateWeather(weather, WeatherStateKind.Ready);
        centerWin.ClockWeather.UpdateClock(new DateTime(2026, 12, 29, 9, 41, 0), forceDateRefresh: true);
        rightWin.UpdateAudio(new AudioVolumeSnapshot(true, 0.62f, false, 1));
        rightWin.UpdateMedia(media);
        rightWin.RenderCategories(plan.Right, app.Images);

        var canvas = new Canvas { Width = workW, Height = workH };
        canvas.Children.Add(new Image { Source = wallpaper, Width = workW, Height = workH, Stretch = Stretch.Fill });

        void MountWindowContent(Window win, DipRect b)
        {
            var ui = (FrameworkElement)win.Content;
            win.Content = null;
            ui.Width = b.Width;
            ui.Height = b.Height;
            Canvas.SetLeft(ui, b.X);
            Canvas.SetTop(ui, b.Y);
            canvas.Children.Add(ui);
        }

        MountWindowContent(railWin, plan.Left.Bounds);
        MountWindowContent(centerWin, plan.Center.Bounds);
        MountWindowContent(rightWin, plan.Right.Bounds);

        canvas.Measure(new Size(workW, workH));
        canvas.Arrange(new Rect(0, 0, workW, workH));
        canvas.UpdateLayout();

        int pw = (int)Math.Round(workW * scale), ph = (int)Math.Round(workH * scale);
        var rtb = new RenderTargetBitmap(pw, ph, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(canvas);
        return rtb;
    }

    private static void SaveContactSheet(List<(string Label, BitmapSource Bmp)> items, int cols, int rows, string outPath)
    {
        double cellW = items[0].Bmp.PixelWidth;
        double cellH = items[0].Bmp.PixelHeight;
        double pad = 16, labelH = 34;
        double totalW = cols * cellW + (cols + 1) * pad;
        double totalH = rows * (cellH + labelH) + (rows + 1) * pad;

        var canvas = new Canvas { Width = totalW, Height = totalH, Background = new SolidColorBrush(Color.FromRgb(18, 19, 22)) };
        TextOptions.SetTextFormattingMode(canvas, TextFormattingMode.Display);
        for (int i = 0; i < items.Count; i++)
        {
            int c = i % cols, r = i / cols;
            double x = pad + c * (cellW + pad);
            double y = pad + r * (cellH + labelH + pad);
            var frame = new Border
            {
                Width = cellW, Height = cellH,
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true,
                BorderBrush = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Child = new Image { Source = items[i].Bmp, Stretch = Stretch.Fill }
            };
            Canvas.SetLeft(frame, x);
            Canvas.SetTop(frame, y);
            canvas.Children.Add(frame);

            var lbl = new TextBlock
            {
                Text = items[i].Label,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(242, 244, 248)),
                Width = cellW,
                TextAlignment = TextAlignment.Center
            };
            Canvas.SetLeft(lbl, x);
            Canvas.SetTop(lbl, y + cellH + 7);
            canvas.Children.Add(lbl);
        }

        canvas.Measure(new Size(totalW, totalH));
        canvas.Arrange(new Rect(0, 0, totalW, totalH));
        canvas.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)totalW, (int)totalH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(canvas);
        SavePng(rtb, outPath);
    }

    private static void SaveVisualElement(FrameworkElement? el, double w, double h, string outPath, bool detach = true)
    {
        if (el is null) return;
        ContentControl? prevOwner = null;
        if (el.Parent is ContentControl cc)
        {
            prevOwner = cc;
            cc.Content = null;
        }
        var host = new Grid
        {
            Width = w + 24,
            Height = h + 24,
            Background = new SolidColorBrush(Color.FromRgb(30, 34, 42))
        };
        el.Width = w;
        el.Height = h;
        el.HorizontalAlignment = HorizontalAlignment.Center;
        el.VerticalAlignment = VerticalAlignment.Center;
        host.Children.Add(el);
        host.Measure(new Size(host.Width, host.Height));
        host.Arrange(new Rect(0, 0, host.Width, host.Height));
        host.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(host.Width), (int)Math.Ceiling(host.Height), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(host);
        SavePng(rtb, outPath);
        if (!detach && prevOwner is not null)
        {
            host.Children.Remove(el);
            el.Width = double.NaN;
            el.Height = double.NaN;
            prevOwner.Content = el;
        }
    }

    private static void SavePng(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static BitmapSource MakeScenicWallpaper(int w, int h, Color top, Color mid, Color bot)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var grad = new LinearGradientBrush(new GradientStopCollection
            {
                new(top, 0.0), new(mid, 0.52), new(bot, 1.0)
            }, new Point(0.1, 0), new Point(0.9, 1));
            dc.DrawRectangle(grad, null, new Rect(0, 0, w, h));
            // Soft atmospheric sun/glow orb
            var glow = new RadialGradientBrush(Color.FromArgb(110, 255, 245, 220), Color.FromArgb(0, 255, 245, 220));
            dc.DrawEllipse(glow, null, new Point(w * 0.62, h * 0.28), w * 0.28, h * 0.34);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static BitmapSource MakeAlbumArt(int w, int h)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var grad = new LinearGradientBrush(Color.FromRgb(234, 164, 72), Color.FromRgb(118, 56, 36), new Point(0, 0), new Point(1, 1));
            dc.DrawRectangle(grad, null, new Rect(0, 0, w, h));
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(110, 255, 232, 168)), null, new Point(w * 0.5, h * 0.45), 42, 42);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static DecodedWallpaperImage DecodeBitmapSourceForSampling(BitmapSource src)
    {
        double scale = Math.Min(1.0, 160.0 / Math.Max(src.PixelWidth, src.PixelHeight));
        var scaled = new TransformedBitmap(src, new ScaleTransform(scale, scale));
        var bgra = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var px = new byte[w * h * 4];
        bgra.CopyPixels(px, w * 4, 0);
        return new DecodedWallpaperImage(new WallpaperDecodeKey(WallpaperSourceKind.ImageFile, "preview", 1, 1, Colors.Black, Colors.Black),
            w, h, src.PixelWidth, src.PixelHeight, px, Colors.Black);
    }

    private static DeskFlow.App EnsureWpfApp()
    {
        if (Application.Current is DeskFlow.App existing) return existing;
        var app = new DeskFlow.App();
        app.InitializeComponent();
        return app;
    }

    private static void SetPrivateField(object target, string name, object value) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(target, value);

    private static void SetPrivateProp(object target, string name, object value) =>
        target.GetType().GetProperty(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!.SetValue(target, value);

    private static DecodedWallpaperImage MakeGradientImage(int w, int h, Color a, Color b)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            double t = y / (double)Math.Max(1, h - 1);
            var c = WallpaperPaletteExtractor.BlendRgb(a, b, t);
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R; px[i + 3] = 255;
            }
        }
        return new DecodedWallpaperImage(new WallpaperDecodeKey(WallpaperSourceKind.ImageFile, "grad", 1, 1, a, b), w, h, w, h, px, a);
    }

    private static DecodedWallpaperImage MakeSplitHorizontalImage(int w, int h, Color left, Color right)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var c = x < w / 2 ? left : right;
            int i = (y * w + x) * 4;
            px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R; px[i + 3] = 255;
        }
        return new DecodedWallpaperImage(new WallpaperDecodeKey(WallpaperSourceKind.ImageFile, "hsplit", 1, 1, left, right), w, h, w, h, px, left);
    }

    private sealed class MockWeatherFetcher(Func<DateTime> now) : IWeatherFetcher
    {
        internal CityOption? AutoCity;
        internal double TempC = 22;
        internal int WeatherCode = 0;
        internal bool FailAutoLocate;
        internal bool FailFetch;
        internal Func<CancellationToken, Task<CityOption?>>? CustomAutoLocateAsync;

        public Task<CityOption?> AutoLocateAsync(CancellationToken ct)
        {
            if (CustomAutoLocateAsync is not null) return CustomAutoLocateAsync(ct);
            return Task.FromResult(FailAutoLocate ? null : AutoCity);
        }

        public Task<WeatherSnapshot?> FetchAsync(string cityName, double lat, double lon, CancellationToken ct)
        {
            if (FailFetch) return Task.FromResult<WeatherSnapshot?>(null);
            return Task.FromResult<WeatherSnapshot?>(new WeatherSnapshot
            {
                CityName = cityName,
                Latitude = lat,
                Longitude = lon,
                TemperatureC = TempC,
                ApparentC = TempC + 1,
                HumidityPercent = 60,
                WindKmh = 10,
                WeatherCode = WeatherCode,
                IsDay = true,
                FetchedAtUtc = now()
            });
        }

        public Task<List<CityOption>> SearchOnlineAsync(string query, CancellationToken ct) =>
            Task.FromResult(new List<CityOption>());
    }
}
