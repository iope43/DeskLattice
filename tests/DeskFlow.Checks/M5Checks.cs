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
    private sealed class LyricTransport : System.Net.Http.HttpMessageHandler
    {
        internal int Calls;
        internal int FirstStatus;
        internal string Url = "";
        internal string LastAuthHeader = "";
        internal Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage?>? CustomResponder;

        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Url = request.RequestUri!.AbsoluteUri;
            LastAuthHeader = request.Headers.TryGetValues("Authorization", out var auth) ? string.Join(",", auth) : "";
            if (Calls == 1 && FirstStatus != 0)
                return Task.FromResult(new System.Net.Http.HttpResponseMessage((System.Net.HttpStatusCode)FirstStatus));
            if (CustomResponder is not null && CustomResponder(request) is { } custom)
                return Task.FromResult(custom);
            return Task.FromResult(new System.Net.Http.HttpResponseMessage
            {
                Content = new System.Net.Http.StringContent("""
                [
                  {"trackName":"NoVoice","artistName":"Demo","duration":180,"instrumental":true,"syncedLyrics":null},
                  {"trackName":"Test & #1","artistName":"Other","duration":180,"syncedLyrics":"[00:00]wrong artist"},
                  {"trackName":"Test & #1","artistName":"Demo","duration":220,"syncedLyrics":"[00:00]wrong length"},
                  {"trackName":"Test & #1","artistName":"Demo","duration":180,"syncedLyrics":"[00:00]alternate"},
                  {"trackName":"Test & #1","artistName":"Demo","duration":181,"albumName":"Private","syncedLyrics":"[00:00]match"},
                  {"trackName":"Test & #1","artistName":"Demo","duration":180,"albumName":"Private","syncedLyrics":null}
                ]
                """)
            });
        }
    }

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

            var wifi = Windows.Devices.Geolocation.PositionSource.WiFi;
            check(WeatherService.ResolveLocation(Windows.Devices.Geolocation.PositionSource.IPAddress,
                35.68, 139.65, 100, TimeSpan.Zero) == null, "reject proxy exit even with claimed high accuracy");
            check(WeatherService.ResolveLocation(wifi, 23.13, 113.26, 8000, TimeSpan.Zero) == null &&
                WeatherService.ResolveLocation(wifi, 23.13, 113.26, 100, TimeSpan.FromHours(1)) == null,
                "reject low accuracy and stale positions");
            var precise = WeatherService.ResolveLocation(wifi, 23.1291, 113.2644, 100, TimeSpan.Zero);
            check(precise is { Name: "广州", Latitude: 23.15, Longitude: 113.25 }, "weather grid excludes raw coordinates");
            check(WeatherService.ResolveLocation(wifi, 22.584, 113.383, 100, TimeSpan.Zero)?.Name == "中山",
                "offline index covers cities outside built-in defaults");
            check(WeatherService.ResolveLocation(wifi, -30, -120, 100, TimeSpan.Zero)?.Name == "附近",
                "unknown position never snaps to distant city");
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

            var oldCache = Directory.CreateTempSubdirectory("DeskFlow.LegacyLocation.");
            try
            {
                foreach (var file in temp.GetFiles("city_*.json")) file.CopyTo(Path.Combine(oldCache.FullName, file.Name));
                File.Copy(Path.Combine(temp.FullName, "windows_last_city.json"), Path.Combine(oldCache.FullName, "auto_last_city.json"));
                using var legacy = new WeatherService(oldCache.FullName, failingFetcher, () => now);
                await legacy.ApplyConfigAsync(new WeatherConfig { AutoLocate = true, LastAutoCityName = "广州",
                    LastAutoLatitude = 23.13, LastAutoLongitude = 113.26 });
                check(legacy.Current is null && legacy.CurrentState == WeatherStateKind.Failed, "legacy IP city and disk cache ignored");
            }
            finally { oldCache.Delete(true); }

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
        static bool Clean(IReadOnlyList<UnifiedMenuItemSpec> rows) =>
            rows.Count > 0 && !rows[0].IsSeparator && !rows[^1].IsSeparator &&
            rows.Select((r,i) => r.IsSeparator ? !rows[i-1].IsSeparator :
                r.HasChildren ? Clean(r.Children!) : r.OnClick != null).All(x => x);
        var savedSidebar = doc.Stage.Sidebar;
        var oldProfile = new LayoutProfile { Name = "旧存档" };
        doc.Profiles.Add(oldProfile);
        foreach (bool sidebar in new[] { true, false })
        {
            doc.Stage.Sidebar = sidebar;
            doc.Stage.CenterPosition = new StagePosition(0.1,0.2);
            doc.Stage.RightPosition = new StagePosition(0.7,0.3);
            var saved = ProfileService.CaptureCurrent(doc, sidebar ? "侧边存档" : "三栏存档");
            doc.Stage.CenterPosition = doc.Stage.RightPosition = null;
            check(ProfileService.Apply(doc,saved.Id) && doc.Stage.CenterPosition == saved.CenterPosition &&
                doc.Stage.RightPosition == saved.RightPosition && saved.Fences.Count == 0, $"restore own panel positions {sidebar}");
            doc.Stage.LockPositions = true;
            check(!ProfileService.Apply(doc,saved.Id), "locked layout rejects position changes from profiles");
            doc.Stage.LockPositions = false;
            check(!ProfileService.Apply(doc,oldProfile.Id) && !ProfileService.Overwrite(doc,oldProfile.Id) &&
                !ProfileService.Apply(doc,ProfileService.BuiltInGalleryId), "cannot overwrite or apply classic profiles in stage");
            int? opened = null;
            var root = TrayHost.BuildTrayMenuSpecs(app, i => opened = i);
            root.Single(s=>s.Title=="小组件").Children!.Single(s=>s.Title=="小组件设置…").OnClick!();
            check(opened == 3 && Clean(root) && root.Single(s=>s.Title=="外观与配色").Children!.All(s=>s.Title!="天气城市…"),
                "widgets open the correct page and all tray commands have targets");
            var menu = root.First(s => s.Title == "桌面布局").Children!;
            check(menu.Single(s => s.Title == "布局存档").Children!.Where(s => s.IsRadio).Single().Title == saved.Name,
                "profile list only contains current layout");
            check(menu.Any(s => s.Title == "左侧图标管理…") == !sidebar && menu.Any(s => s.Title == "常用应用管理…") &&
                menu.Any(s => s.Title == (sidebar ? "右侧布局" : "三栏布局") && s.IsChecked == true), $"layout scoped tray sidebar={sidebar}");
        }
        doc.Stage.Sidebar = savedSidebar;
        var profilesSubStage = layoutSubStage.First(s => s.Title == "布局存档").Children!;
        check(!profilesSubStage.Any(s => s.Title.Contains("画廊留白")),
            "m5-3 classic templates hidden from Tray menu in ThreeColumnStage mode");

        doc.Settings.WorkspaceMode = WorkspaceMode.ClassicFences;
        var classicSpecs = TrayHost.BuildTrayMenuSpecs(app, _ => { });
        foreach (var trayMenu in new[] { stageSpecs, classicSpecs })
            check(trayMenu[0].Title == "查找" && trayMenu[1].Title == "收纳箱" && trayMenu[0].TrailingText == (app.ActiveKey ?? ""),
                "tray keeps global find, shortcut and inbox");
        var freeLayout = classicSpecs.Single(s => s.Title == "桌面布局");
        check(freeLayout.TrailingText == "自由分区" && freeLayout.Children!.Single(s => s.IsRadio && s.IsChecked).Title == "自由分区",
            "free layout menu and active label agree");
        check(Clean(classicSpecs) && !classicSpecs.Any(s=>s.Title is "小组件" or "锁定面板位置") &&
            ProfileService.Visible(doc).Single() == oldProfile, "classic excludes widgets, panel lock and both panel profile types");
        check(!classicSpecs.First(s => s.Title == "桌面布局").Children!.Any(s => s.Title is "左侧图标管理…" or "常用应用管理…"),
            "classic hides stage controls");
        var profilesSubClassic = classicSpecs.First(s => s.Title == "桌面布局").Children!
            .First(s => s.Title == "布局存档").Children!;
        check(profilesSubClassic.Any(s => s.Title.Contains("画廊留白")),
            "m5-3 classic templates visible in Tray menu when in ClassicFences mode");
        doc.Settings.WorkspaceMode = WorkspaceMode.ThreeColumnStage;

        // 5. SettingsWindow hydration & tab switching causes ZERO side effects; Cancel restores appearance draft
        doc.Settings.BoxOpacity = 0.35;
        doc.Settings.ThemeMode = DesktopThemeMode.WallpaperAuto;
        var sw = new SettingsWindow(app);
        sw.SelectPage(3);
        doc.Settings.WorkspaceMode = WorkspaceMode.ClassicFences;
        sw.Refresh(doc.Settings);
        check(sw.SelectedPageIndex == 1, "switching to classic dismisses obsolete widgets page");
        doc.Settings.WorkspaceMode = WorkspaceMode.ThreeColumnStage;
        sw.Refresh(doc.Settings);
        sw.SelectPage(3);
        check(sw.SelectedPageIndex == 3, "stage restores widgets page");
        for (int p = 0; p < 6; p++) sw.SelectPage(p);
        check(Math.Abs(doc.Settings.BoxOpacity - 0.35) < 0.001 &&
              doc.Settings.ThemeMode == DesktopThemeMode.WallpaperAuto &&
              !doc.Settings.HideNativeDesktopIcons,
            "m5-3 SettingsWindow hydration and switching all 6 pages causes zero unintended side effects");
        doc.Settings.ThemeMode = DesktopThemeMode.WallpaperVivid;
        sw.Refresh(doc.Settings);
        sw.Close();
        check(doc.Settings.ThemeMode == DesktopThemeMode.WallpaperVivid, "closing settings keeps external tray theme changes");

        var gameFence = doc.Fences.Single(f => f.Id == "game");
        var primary = new ItemRecord { DisplayName = "Game" };
        var tool = new ItemRecord { DisplayName = "Helper" };
        doc.Items[primary.Id] = primary;
        doc.Items[tool.Id] = tool;
        var editor = new LayoutEditor(doc);
        editor.Place(primary.Id, gameFence);
        var pair = editor.Primary(primary.Id)!;
        editor.Attach(pair, tool.Id);
        var categoryPanel = new CollapsibleCategoryPanel(app);
        SetPrivateField(categoryPanel, "doc", doc);
        var headings = categoryPanel.BuildItemMenu(gameFence, primary.Id, pair, false).Items.OfType<MenuItem>().Select(i=>i.Header).ToArray();
        check(headings.Count(h=>Equals(h,"解除配套")) == 1 && !headings.Contains("移入游戏底座"),
            "paired game has one detach menu and no invalid dock action");
        var childMenu = categoryPanel.BuildItemMenu(gameFence, tool.Id, pair, false);
        check(childMenu.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "另放图标到")) &&
            !childMenu.Items.OfType<MenuItem>().Any(i => Equals(i.Header,"⚡ 联动启动")), "companion menu independent from primary");
        pair.Mode = "suite";
        var suiteMenu = categoryPanel.BuildItemMenu(gameFence,primary.Id,pair,false);
        var move = suiteMenu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"移至分类"));
        ((MenuItem)move.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        check(!gameFence.OrderedBundleIds.Contains(pair.Id) && editor.Owner(pair)!=gameFence &&
            pair.CompanionItemIds.Contains(tool.Id) && editor.Primary(primary.Id)==null, "moving suite preserves members without creating a standalone item");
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

        MenuItem CheckedSource() => player.BuildContextMenuForTest().Items.OfType<MenuItem>()
            .Single(i => Equals(i.Header, "音源")).Items.OfType<MenuItem>().Single(i => i.IsChecked);
        check(Equals(CheckedSource().Header, "自动跟随"), "auto mode checks only auto, not playing session");
        player.RenderSnapshot(snap with { PinnedSessionKey = "s2" });
        check(Equals(CheckedSource().Header, "Spotify"), "pinned mode only checks pinned player");
        player.RenderSnapshot(snap);

        // 1. Context menu structure: Row 1 has 3 vector buttons; Repeat is radio submenu 关闭/列表/单曲 (no mixed wording!)
        check(typeof(DeskFlow.App).Assembly.GetName().Name == "DeskLattice", "release uses DeskLattice app host");
        foreach (var id in new[] { "QQMusic.exe", "cloudmusic.exe", "KuGou", "KwMusic", "QishuiMusic", "MiguMusic" })
            check(MediaSessionService.IsDomesticMusic(id), "music client " + id);
        check(MediaSessionService.NormalizeTrack("QQMusic", "Sample - Test", "") == ("Sample", "Test") &&
              MediaSessionService.NormalizeTrack("QQMusic", "A - B", "Known") == ("A - B", "Known") &&
              MediaSessionService.NormalizeTrack("KuGou", "稻香 - 周杰伦 - 酷狗音乐", "") == ("稻香", "周杰伦"),
              "split combined domestic metadata and strip trailing player suffix only when artist missing");
        check(OnlineLyrics.Normalize("米津玄師") == OnlineLyrics.Normalize("米津玄师") &&
              OnlineLyrics.Normalize("周杰倫") == OnlineLyrics.Normalize("周杰伦"),
              "Simplified/Traditional Chinese normalization aligns CJK artists across sources");
        var lrc = Lyrics.Parse("[offset:+100]\n[00:01.2][00:04.20]Sample\n[00:01.200]示例\n[00:02.05]Next\n[00:03.00]");
        check(lrc.Length == 4 && lrc[0] == new LyricLine(1100, "Sample", "示例") && lrc[3].Ms == 4100,
            "LRC grouped translations, multiple stamps and offset");
        check(Lyrics.Find(lrc, 1099) == -1 && Lyrics.Find(lrc, 1100) == 0 && Lyrics.Find(lrc, 3000) == 2 &&
              Lyrics.Find(lrc, 2050) == 1 && Lyrics.Find([], 0) == -1, "LRC seek backwards and gaps");
        var mergedWithPlaceholder = Lyrics.Merge(lrc, Lyrics.Parse("[00:01.100]//\n[00:02.000]下一项"));
        check(mergedWithPlaceholder[0].Chinese == "示例" && mergedWithPlaceholder[1].Chinese == "下一项",
            "separate timed translation merged with tolerance while skipping // placeholders");
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "Demo - Example.lrc"), "[00:04]Example");
            File.WriteAllText(Path.Combine(folder.FullName, "Demo - Example.zh.lrc"), "[00:04]示例");
            check(Lyrics.LoadLibraries("Example", "Demo", Path.Combine(folder.FullName, "missing"), folder.FullName).Single().Chinese == "示例",
                "extra library reads bilingual LRC without copying");
            check(Lyrics.Load("Example", "Demo", folder.FullName).Single().Chinese == "示例" &&
                Lyrics.Load("Example", "Other", folder.FullName).Length == 0, "local bilingual lookup isolates artists");
        }
        finally { folder.Delete(true); }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { Lyrics.TranslateAsync(lrc, cancel.Token).GetAwaiter().GetResult(); throw new Exception("cancel expected"); }
        catch (OperationCanceledException) { check(true, "cancel translation on track switch"); }

        foreach (var provider in Enum.GetValues<CloudProvider>())
        {
            var service = new CloudTranslation(provider, "test-key");
            string body = "";
            string reply = """{"1":"保存","0":"打开"}""";
            var fake = new LyricTransport { CustomResponder = request =>
            {
                body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return new System.Net.Http.HttpResponseMessage
                {
                    Content = new System.Net.Http.StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = reply } } } }))
                };
            }};
            using var http = new System.Net.Http.HttpClient(fake);
            LyricLine[] sample = [new(5,"Open",""),new(10,"Close","关闭"),new(15,"Save",""),new(20,"Open","")];
            LyricLine[] Run(LyricLine[] data, CancellationToken token = default) =>
                Task.Run(() => service.TranslateAsync(data, token, http)).GetAwaiter().GetResult();
            var output = Run(sample);
            check(output.Select(x => x.Chinese).SequenceEqual(["打开","关闭","保存","打开"]) &&
                  output.Select(x => x.Ms).SequenceEqual(sample.Select(x => x.Ms)), provider + " aligns by key and keeps imported text");
            check(!body.Contains("Close") && !body.Contains("test-key") && fake.LastAuthHeader == "Bearer test-key" &&
                  new Uri(fake.Url).Host == (provider == CloudProvider.DeepSeek ? "api.deepseek.com" : "dashscope.aliyuncs.com"), provider + " scoped credentials and missing text only");
            Run(sample);
            Run([new(0, "打开", "")]);
            check(fake.Calls == 1, provider + " reuses session translations and skips Chinese");
            try { Run(sample, cancel.Token); throw new Exception("cancel expected"); }
            catch (OperationCanceledException) { check(true, provider + " respects cancellation"); }
            reply = "{}";
            try { Run([new(1,"Edit","")]); throw new Exception("missing keys"); }
            catch (JsonException) { check(true, provider + " rejects missing keys"); }
        }

        // Supported players: Spotify + 6 domestic players; browsers & video players excluded
        foreach (var (appId, disp) in new[]
        {
            ("Spotify.exe", "Spotify"), ("cloudmusic.exe", "网易云音乐"), ("qqmusic.exe", "QQ 音乐"),
            ("kugou.exe", "酷狗音乐"), ("kwmusic.exe", "酷我音乐"), ("sodamusic.exe", "汽水音乐"), ("migumusic.exe", "咪咕音乐")
        })
        {
            check(OnlineLyrics.IsSupportedPlayer(snap with { SourceAppId = appId, SourceDisplayName = disp }),
                $"lyrics supported for {disp}");
        }
        var browserSnap = snap with { SourceAppId = "msedge.exe", SourceDisplayName = "Microsoft Edge" };
        using var browserPlayer = new MediaPlayerWidget(startTimer: false);
        browserPlayer.RenderSnapshot(browserSnap);
        var lrclibOnly = new LyricSearchOptions(UseLrclib: true, UseDomesticSources: false, CacheDir: null, WriteCache: false);
        var handler = new LyricTransport();
        using var client = new System.Net.Http.HttpClient(handler);
        check(!OnlineLyrics.IsSupportedPlayer(browserSnap) &&
              !OnlineLyrics.SearchAsync(browserSnap, default, lrclibOnly, client).GetAwaiter().GetResult().HasLyrics &&
              handler.Calls == 0 &&
              !browserPlayer.BuildContextMenuForTest().Items.OfType<MenuItem>().Any(i => Equals(i.Header, "歌词")),
            "browser source has no lyric menu or network lookup");

        // Domestic music player exposes compact 8-item lyric menu with grouped submenus (NOT Spotify liked tracks)
        var domesticMenu = player.BuildContextMenuForTest().Items.OfType<MenuItem>().ToArray();
        var domesticLyricsMenu = domesticMenu.FirstOrDefault(i => Equals(i.Header, "歌词"));
        var domesticTopItems = domesticLyricsMenu?.Items.OfType<MenuItem>().ToArray() ?? [];
        var sourceSub = domesticTopItems.FirstOrDefault(i => Equals(i.Header, "歌词来源"));
        var timingSub = domesticTopItems.FirstOrDefault(i => Equals(i.Header, "时间同步"));
        check(domesticLyricsMenu is not null && !domesticMenu.Any(i => Equals(i.Header, "打开已点赞歌曲")) &&
              domesticTopItems.Length == 8 &&
              domesticTopItems.Any(i => Equals(i.Header, "重新匹配")) &&
              domesticTopItems.Any(i => Equals(i.Header, "搜索歌词…")) &&
              sourceSub is not null && sourceSub.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "在线词源管理…")) &&
              timingSub is not null && timingSub.Items.OfType<MenuItem>().Any(i => Equals(i.Header, "仅精确同步")),
            "domestic music source exposes compact 8-item lyric menu with rematch, sources, and strict-sync submenus");

        // LRCLIB ranking, filtering, retry, rate limit, and version preservation
        using var spotify = new MediaPlayerWidget(startTimer: false);
        var query = snap with { SourceDisplayName = "Spotify", SourceAppId = "Spotify.exe", Title = "Test & #1",
            Artist = "Demo", AlbumTitle = "Private", EndTime = TimeSpan.FromSeconds(180) };
        var qqHandler = new LyricTransport { CustomResponder = request =>
        {
            if (request.RequestUri!.Host != "u.y.qq.com") return null;
            var json = Uri.UnescapeDataString(request.RequestUri.Query).Contains("DoSearchForQQMusicDesktop")
                ? """{"req":{"code":0,"data":{"body":{"song":{"list":[{"id":42,"name":"Trial","interval":180,"singer":[{"name":"Demo"}]}]}}}}}"""
                : """{"req":{"code":0,"data":{"songID":42,"lyric":"[00:01]Sample","trans":"[00:01]示例"}}}""";
            return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent(json) };
        }};
        using var qqClient = new System.Net.Http.HttpClient(qqHandler);
        var qqOptions = lrclibOnly with { UseQq = true, FirstSource = "qq", BypassCache = true };
        var trial = query with { Title = "Trial" };
        var qqMatch = OnlineLyrics.SearchAsync(trial, default, qqOptions, qqClient).GetAwaiter().GetResult();
        check(qqMatch.Source == "QQ 音乐" && qqMatch.Lines.Single().Chinese == "示例" && qqHandler.Calls == 2,
            "preferred QQ merges timed translation before other enabled sources");
        check(!OnlineLyrics.SearchAsync(trial with { Artist = "Other" }, default, qqOptions with { UseLrclib = false }, qqClient)
            .GetAwaiter().GetResult().HasLyrics && qqHandler.Calls == 3, "QQ rejects wrong artist before fetching text");
        check(OnlineLyrics.SearchAsync(query, default, qqOptions, qqClient).GetAwaiter().GetResult().Source == "LRCLIB",
            "QQ miss continues to LRCLIB");
        var lrclibMatch = OnlineLyrics.SearchAsync(query, default, lrclibOnly, client).GetAwaiter().GetResult();
        check(lrclibMatch.Lines.Single().Text == "match" && lrclibMatch.Source == "LRCLIB" && lrclibMatch.DurationMs == 181000
            && handler.Url.Contains("Test%20%26%20%231") && !handler.Url.Contains("Private"),
            "LRCLIB ranks timed album match, captures duration, and keeps album local");
        check(!OnlineLyrics.SearchAsync(query with { Artist = "Different" }, default, lrclibOnly, client).GetAwaiter().GetResult().HasLyrics
            && !OnlineLyrics.SearchAsync(query with { Title = "Other" }, default, lrclibOnly, client).GetAwaiter().GetResult().HasLyrics
            && !OnlineLyrics.SearchAsync(query with { EndTime = TimeSpan.FromSeconds(90) }, default, lrclibOnly, client).GetAwaiter().GetResult().HasLyrics,
            "LRCLIB rejects unrelated artists, titles and durations");
        int beforeCancel = handler.Calls;
        try { OnlineLyrics.SearchAsync(query, cancel.Token, lrclibOnly, client).GetAwaiter().GetResult(); throw new Exception("cancel expected"); }
        catch (OperationCanceledException) { check(handler.Calls == beforeCancel, "cancelled lyric lookup sends no request"); }
        var instrumentalRes = OnlineLyrics.SearchAsync(query with { Title = "NoVoice" }, default, lrclibOnly, client).GetAwaiter().GetResult();
        check(!instrumentalRes.HasLyrics && instrumentalRes.MissingReason == "词源标记为纯音乐",
            "LRCLIB distinguishes instrumental record");
        handler.Calls = 0;
        handler.FirstStatus = 503;
        check(OnlineLyrics.SearchAsync(query, default, lrclibOnly, client).GetAwaiter().GetResult().Lines.Single().Text == "match"
            && handler.Calls == 2, "LRCLIB transient 503 recovers on second attempt");
        handler.Calls = 0;
        handler.FirstStatus = 429;
        try { OnlineLyrics.SearchAsync(query, default, lrclibOnly, client).GetAwaiter().GetResult(); throw new Exception("rate limit expected"); }
        catch (System.Net.Http.HttpRequestException) { check(handler.Calls == 1, "LRCLIB respects 429 rate limit"); }
        handler.Calls = 0;
        handler.FirstStatus = 0;
        check(OnlineLyrics.SearchAsync(query with { Title = "Test & #1 (feat. Guest)" }, default, lrclibOnly, client)
            .GetAwaiter().GetResult().Lines.Single().Text == "match", "LRCLIB accepts guest credit with matching duration");
        check(!OnlineLyrics.SearchAsync(query with { Title = "Test & #1 (Live)" }, default, lrclibOnly, client)
            .GetAwaiter().GetResult().HasLyrics && handler.Url.Contains("?q="), "LRCLIB fallback preserves live version");

        // Multi-source domestic bilingual matching (NetEase tlyric + Spotify bilingual enrichment + Kugou fallback + custom authorized provider)
        var multiHandler = new LyricTransport();
        using var multiClient = new System.Net.Http.HttpClient(multiHandler);
        string kugouB64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("[00:01.00]还记得你说家是唯一的城堡\n[00:05.00]随着稻香河流继续奔跑"));
        multiHandler.CustomResponder = req =>
        {
            string u = req.RequestUri!.AbsoluteUri;
            if (u.Contains("music.163.com/api/search/get/web"))
            {
                if (u.Contains("Lemon"))
                    return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent("""
                        {"result":{"songs":[
                          {"id":999,"name":"Lemon（钢琴改编版）","duration":88000,"artists":[{"name":"米津玄師"}],"album":{"name":"Cover"}},
                          {"id":536622304,"name":"Lemon","duration":256000,"artists":[{"name":"米津玄師"}],"album":{"name":"Lemon"}}
                        ]}}
                        """) };
                if (u.Contains("Galveston"))
                    return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent("""
                        {"result":{"songs":[{"id":22580927,"name":"Galveston","duration":162000,"artists":[{"name":"Glen Campbell"}],"album":{"name":"Galveston"}}]}}
                        """) };
                return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent("""{"result":{"songs":[]}}""") };
            }
            if (u.Contains("music.163.com/api/song/lyric?id=536622304"))
                return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent("""
                    {"lrc":{"lyric":"[00:01.00]夢ならばどれほどよかったでしょう\n[00:06.00]未だにあなたのことを夢にみる"},
                     "tlyric":{"lyric":"[00:01.00]如果这是一场梦该有多好\n[00:06.00]至今仍会梦见你的身影"}}
                    """) };
            if (u.Contains("music.163.com/api/song/lyric?id=22580927"))
                return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent("""
                    {"lrc":{"lyric":"[00:02.00]Galveston, oh Galveston\n[00:06.00]I still hear your sea winds blowing"},
                     "tlyric":{"lyric":"[00:02.00]加尔维斯顿，哦加尔维斯顿\n[00:06.00]我仍听见你的海风吹拂"}}
                    """) };
            if (u.Contains("lrclib.net/api/search"))
            {
                if (u.Contains("Galveston"))
                    return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent("""
                        [{"trackName":"Galveston","artistName":"Glen Campbell","albumName":"Galveston","duration":160,"syncedLyrics":"[00:02.00]Galveston, oh Galveston\n[00:06.00]I still hear your sea winds blowing"}]
                        """) };
                return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent("[]") };
            }
            if (u.Contains("lyrics.kugou.com/search"))
                return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent("""
                    {"candidates":[
                      {"id":"111","accesskey":"short","song":"稻香","singer":"周杰伦","duration":25000,"score":60,"product_from":"第三方歌词"},
                      {"id":"769845830","accesskey":"full","song":"稻香","singer":"周杰伦","duration":223503,"score":50,"product_from":"官方推荐歌词"}
                    ]}
                    """) };
            if (u.Contains("lyrics.kugou.com/download") && u.Contains("id=769845830"))
                return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent($$"""{"content":"{{kugouB64}}"}""") };
            if (u.Contains("lyrics.example.test/api"))
                return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent("""
                    {"syncedLyrics":"[00:01.00]Custom Line","translatedLyrics":"[00:01.00]自定义译词","duration":195}
                    """) };
            return new System.Net.Http.HttpResponseMessage { Content = new System.Net.Http.StringContent("[]") };
        };

        var domesticAndLrclib = new LyricSearchOptions(UseLrclib: true, UseDomesticSources: true, CacheDir: null, WriteCache: false);
        var neteaseSong = snap with { SourceAppId = "cloudmusic.exe", SourceDisplayName = "网易云音乐", Title = "Lemon", Artist = "米津玄师", AlbumTitle = "", EndTime = TimeSpan.Zero };
        var neteaseHit = OnlineLyrics.SearchAsync(neteaseSong, default, domesticAndLrclib, multiClient).GetAwaiter().GetResult();
        check(neteaseHit.HasLyrics && neteaseHit.Source == "网易云音乐" && neteaseHit.DurationMs == 256000 &&
              neteaseHit.Lines[0].Text.Contains("夢ならば") && neteaseHit.Lines[0].Chinese == "如果这是一场梦该有多好",
            "NetEase source matches Simplified/Traditional artist, skips piano cover, and merges official tlyric");

        var spotifyEn = query with { Title = "Galveston", Artist = "Glen Campbell", AlbumTitle = "Galveston", EndTime = TimeSpan.FromSeconds(160) };
        var enrichedHit = OnlineLyrics.SearchAsync(spotifyEn, default, domesticAndLrclib, multiClient).GetAwaiter().GetResult();
        check(enrichedHit.HasLyrics && enrichedHit.HasChinese && enrichedHit.Source == "LRCLIB+译词" &&
              enrichedHit.Lines[0].Chinese == "加尔维斯顿，哦加尔维斯顿",
            "Spotify foreign LRCLIB result is enriched with bilingual Chinese translation when domestic source is enabled");

        var qqSongNoTimeline = snap with { SourceAppId = "qqmusic.exe", SourceDisplayName = "QQ 音乐", Title = "稻香", Artist = "周杰伦", AlbumTitle = "", EndTime = TimeSpan.Zero };
        var kugouHit = OnlineLyrics.SearchAsync(qqSongNoTimeline, default, domesticAndLrclib, multiClient).GetAwaiter().GetResult();
        check(kugouHit.HasLyrics && kugouHit.Source == "酷狗音乐" && kugouHit.DurationMs == 223503 &&
              kugouHit.Lines[0].Text.Contains("唯一的城堡"),
            "Kugou fallback picks full-length official lyric over 25s clip when player reports no duration");

        // User-authorized custom provider validation & auth header dispatch
        check(!OnlineLyrics.IsValidCustomProvider(new CustomLyricsProviderConfig(true, "Bad", "http://remote.example.com/api?q={title}")) &&
              OnlineLyrics.IsValidCustomProvider(new CustomLyricsProviderConfig(true, "Local", "http://127.0.0.1:8080/api?q={title}")) &&
              !OnlineLyrics.IsValidCustomProvider(new CustomLyricsProviderConfig(true, "CRLF", "https://lyrics.example.test/api", "Authorization", "Bearer bad\r\nX-Inject: 1")),
            "custom provider rejects insecure remote HTTP and header CRLF injection while allowing HTTPS and localhost");
        var customCfg = new CustomLyricsProviderConfig(true, "企业词库", "https://lyrics.example.test/api?t={title}&a={artist}", "Authorization", "Bearer secret-token");
        var customHit = OnlineLyrics.SearchAsync(qqSongNoTimeline, default,
            new LyricSearchOptions(false, false, CustomProvider: customCfg, CacheDir: null, WriteCache: false), multiClient).GetAwaiter().GetResult();
        check(customHit.HasLyrics && customHit.Source == "企业词库" && customHit.Lines[0].Chinese == "自定义译词" &&
              multiHandler.LastAuthHeader == "Bearer secret-token",
            "authorized custom provider sends Authorization header and parses bilingual lyrics");

        // Persistent disk cache + negative cache + manual rematch bypass
        var tempCache = Directory.CreateTempSubdirectory("DeskLattice.LyricCache.");
        try
        {
            OnlineLyrics.ClearCache(tempCache.FullName);
            multiHandler.Calls = 0;
            var cachedOpts = new LyricSearchOptions(UseLrclib: true, UseDomesticSources: true, CacheDir: tempCache.FullName, BypassCache: false, WriteCache: true);
            var first = OnlineLyrics.SearchAsync(neteaseSong, default, cachedOpts, multiClient).GetAwaiter().GetResult();
            int callsAfterFirst = multiHandler.Calls;
            var second = OnlineLyrics.SearchAsync(neteaseSong, default, cachedOpts, multiClient).GetAwaiter().GetResult();
            check(first.HasLyrics && !first.FromCache && second.HasLyrics && second.FromCache && multiHandler.Calls == callsAfterFirst,
                "positive lyric match hits cache with zero extra network calls");

            // Negative cache prevents repeated failed queries until manual rematch
            var missingSong = snap with { SourceAppId = "qqmusic.exe", SourceDisplayName = "QQ 音乐", Title = "不存在的歌名XYZ", Artist = "未知测试歌手", EndTime = TimeSpan.Zero };
            var miss1 = OnlineLyrics.SearchAsync(missingSong, default, new LyricSearchOptions(true, false, CacheDir: tempCache.FullName), multiClient).GetAwaiter().GetResult();
            int callsAfterMiss = multiHandler.Calls;
            var miss2 = OnlineLyrics.SearchAsync(missingSong, default, new LyricSearchOptions(true, false, CacheDir: tempCache.FullName), multiClient).GetAwaiter().GetResult();
            check(!miss1.HasLyrics && !miss1.FromCache && !miss2.HasLyrics && miss2.FromCache && multiHandler.Calls == callsAfterMiss,
                "deterministic miss hits negative cache to avoid repeated failing queries");

            // Manual rematch bypasses & refreshes cache
            int callsBeforeRematch = multiHandler.Calls;
            var rematched = OnlineLyrics.SearchAsync(neteaseSong, default, cachedOpts with { BypassCache = true }, multiClient).GetAwaiter().GetResult();
            check(rematched.HasLyrics && !rematched.FromCache && multiHandler.Calls > callsBeforeRematch,
                "manual rematch bypasses cache and fetches fresh lyrics");
            OnlineLyrics.ClearCache(tempCache.FullName);
        }
        finally { tempCache.Delete(true); }

        spotify.RenderSnapshot(snap with { SourceDisplayName = "Spotify", SourceAppId = "Spotify.exe" });
        var options = spotify.BuildContextMenuForTest().Items.OfType<MenuItem>().ToArray();
        check(options.Any(i => Equals(i.Header, "打开已点赞歌曲")) && options.Any(i => Equals(i.Header, "歌词")),
            "Spotify exposes liked tracks link and lyric controls");
        using (var timed = new MediaPlayerWidget(startTimer: false))
        {
            timed.Width = 340;
            timed.Height = 148;
            var timeline = query with { PlaybackState = MediaPlaybackState.Paused, Position = TimeSpan.FromSeconds(1.5) };
            timed.RenderSnapshot(timeline);
            timed.Measure(new Size(340, 148));
            timed.Arrange(new Rect(0, 0, 340, 148));
            timed.UpdateLayout();
            SetPrivateField(timed, "lyrics", lrc);
            timed.UpdateProgressVisual(DateTime.UtcNow);
            string Label(string field) => ((TextBlock)typeof(MediaPlayerWidget).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(timed)!).Text;
            object? GetField(string field) => typeof(MediaPlayerWidget).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(timed);
            check(Label("titleText") == "Sample" && Label("artistText") == "示例", "player shows current original plus translation");
            check(!timed.IsTitleMarqueeActive && !timed.IsTitleHostUnbounded, "short lyric line stays stationary without marquee");
            timed.RenderSnapshot(timeline with { Position = TimeSpan.FromSeconds(2.2) });
            check(Label("titleText") == "Next", "player resyncs lyric after seeking");

            // Long lyric + long Chinese translation auto-scroll, same-line preservation, pause/resume, and cleanup
            var longLyrics = new[]
            {
                new LyricLine(1000, "This is a deliberately very long Spotify lyric line that exceeds the compact card width cleanly",
                    "这是一句特意构造的超长中文翻译歌词用于验证超出播放器卡片宽度时的自动横向滚动行为"),
                new LyricLine(4200, "Short line", "短译文"),
                new LyricLine(12000, "Another long lyric line with a generous window before the end of the track to verify pacing", "")
            };
            var playingSnap = query with { PlaybackState = MediaPlaybackState.Playing, Position = TimeSpan.FromSeconds(1.2) };
            timed.RenderSnapshot(playingSnap);
            SetPrivateField(timed, "lyrics", longLyrics);
            SetPrivateField(timed, "displayedIndex", -2);
            timed.UpdateProgressVisual(DateTime.UtcNow);
            timed.UpdateLayout();
            if (SystemParameters.ClientAreaAnimation)
            {
                check(timed.IsTitleMarqueeActive && timed.IsTitleHostUnbounded && timed.IsArtistMarqueeActive,
                    "long Spotify lyric and long translation auto-scroll with unbounded host width");
                var clockBefore = GetField("titleMarqueeClock");
                timed.RenderSnapshot(playingSnap with { Position = TimeSpan.FromSeconds(1.8) });
                check(ReferenceEquals(clockBefore, GetField("titleMarqueeClock")),
                    "same-line media snapshot update preserves active lyric marquee clock without restarting");
                timed.RenderSnapshot(playingSnap with { PlaybackState = MediaPlaybackState.Paused, Position = TimeSpan.FromSeconds(2.0) });
                check(timed.IsTitleMarqueePaused, "pausing playback pauses lyric marquee");
                timed.RenderSnapshot(playingSnap with { PlaybackState = MediaPlaybackState.Playing, Position = TimeSpan.FromSeconds(2.0) });
                check(!timed.IsTitleMarqueePaused, "resuming playback resumes lyric marquee");
            }
            var fastTiming = MediaPlayerWidget.ComputeLyricScrollTimings(180, 2200);
            var slowTiming = MediaPlayerWidget.ComputeLyricScrollTimings(180, 9000);
            check(fastTiming.ScrollMs < slowTiming.ScrollMs,
                $"lyric scroll speed adapts to next-line duration (fast={fastTiming.ScrollMs:0}ms < slow={slowTiming.ScrollMs:0}ms)");
            timed.RenderSnapshot(playingSnap with { Position = TimeSpan.FromSeconds(4.5) });
            check(Label("titleText") == "Short line" && !timed.IsTitleMarqueeActive && !timed.IsArtistMarqueeActive,
                "advancing to short lyric line stops marquee cleanly");
            timed.RenderSnapshot(playingSnap with { Title = "Other" });
            check(Label("titleText") == "Other" && Label("artistText") != "短译文" && !timed.IsTitleMarqueeActive,
                "new track clears previous lyrics and marquee");
        }

        // Domestic player without SMTC timeline: local clock fallback, pause/resume, long-lyric marquee, strict-sync toggle, and SMTC takeover
        using (var domestic = new MediaPlayerWidget(startTimer: false))
        {
            domestic.Width = 340;
            domestic.Height = 148;
            domestic.SetStrictSyncForTest(false);
            var noTimeline = snap with
            {
                SourceAppId = "cloudmusic.exe",
                SourceDisplayName = "网易云音乐",
                ActiveSessionKey = "local:cloudmusic",
                Title = "Lemon",
                Artist = "米津玄师",
                AlbumTitle = "",
                PlaybackState = MediaPlaybackState.Playing,
                StartTime = TimeSpan.Zero,
                EndTime = TimeSpan.Zero,
                Position = TimeSpan.Zero,
                Capabilities = MediaPlaybackCapabilities.ReadOnly
            };
            domestic.RenderSnapshot(noTimeline);
            domestic.Measure(new Size(340, 148));
            domestic.Arrange(new Rect(0, 0, 340, 148));
            domestic.UpdateLayout();
            var domesticLyrics = new[]
            {
                new LyricLine(1000, "夢ならばどれほどよかったでしょう — This is a long domestic lyric line to verify auto-scroll",
                    "如果这是一场梦该有多好，超出卡片宽度时同样会自动横向滚动并跟随暂停继续"),
                new LyricLine(5000, "未だにあなたのことを夢にみる", "至今仍会梦见你的身影")
            };
            SetPrivateField(domestic, "lyrics", domesticLyrics);
            var t0 = DateTime.UtcNow.AddMinutes(-5);
            domestic.ApplyLocalClockStateForTest(TimeSpan.Zero, t0, TimeSpan.FromSeconds(256));
            domestic.UpdateLayout();
            domestic.UpdateProgressVisual(t0.AddSeconds(1.5));
            domestic.UpdateLayout();
            string DomLabel(string field) => ((TextBlock)typeof(MediaPlayerWidget).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(domestic)!).Text;
            check(domestic.IsUsingEstimatedTimeline &&
                  DomLabel("titleText").StartsWith("夢ならば") &&
                  DomLabel("artistText").StartsWith("如果这是一场梦"),
                "domestic player without SMTC timeline syncs bilingual lyrics via local clock estimation");
            if (SystemParameters.ClientAreaAnimation)
                check(domestic.IsTitleMarqueeActive && domestic.IsArtistMarqueeActive,
                    "domestic player preserves long-lyric and translation auto-scroll");

            // Pause freezes local clock & marquee; advancing time while paused does not advance to next line
            domestic.ApplyLocalClockStateForTest(TimeSpan.FromSeconds(1.5), null, TimeSpan.FromSeconds(256));
            domestic.RenderSnapshot(noTimeline with { PlaybackState = MediaPlaybackState.Paused });
            domestic.UpdateProgressVisual(t0.AddSeconds(20));
            check(DomLabel("titleText").StartsWith("夢ならば") &&
                  (!SystemParameters.ClientAreaAnimation || domestic.IsTitleMarqueePaused),
                "pausing domestic player freezes estimated clock and lyric marquee");

            // Resume advances smoothly to next line
            domestic.RenderSnapshot(noTimeline with { PlaybackState = MediaPlaybackState.Playing });
            domestic.ApplyLocalClockStateForTest(TimeSpan.FromSeconds(1.5), t0.AddSeconds(20), TimeSpan.FromSeconds(256));
            domestic.UpdateProgressVisual(t0.AddSeconds(24));
            check(DomLabel("titleText") == "未だにあなたのことを夢にみる" && DomLabel("artistText") == "至今仍会梦见你的身影",
                "resuming domestic player continues estimated clock cleanly without jumping paused gap");

            // Strict-sync toggle immediately disables estimation and restores song header
            domestic.SetStrictSyncForTest(true);
            check(!domestic.IsUsingEstimatedTimeline && DomLabel("titleText") == "Lemon" && DomLabel("artistText") == "米津玄师",
                "enabling strict-sync toggle disables local estimation and restores track header");

            // SMTC timeline takes priority immediately when reported even in strict-sync mode
            domestic.RenderSnapshot(noTimeline with
            {
                EndTime = TimeSpan.FromSeconds(256),
                Position = TimeSpan.FromSeconds(5.5),
                LastUpdatedUtc = t0.AddSeconds(30)
            });
            domestic.UpdateProgressVisual(t0.AddSeconds(30));
            check(!domestic.IsUsingEstimatedTimeline && DomLabel("titleText") == "未だにあなたのことを夢にみる",
                "real SMTC timeline takes priority over local clock and works in strict-sync mode");
        }

        // Browser recognition, title cleanup, multi-source selection, and read-only command isolation
        check(MediaSessionService.IsBrowser("MSEdge") && MediaSessionService.IsBrowser("chrome.exe") &&
              MediaSessionService.IsBrowser("308046B0AF4A39CB") && MediaSessionService.FriendlySourceName("308046B0AF4A39CB") == "Firefox" &&
              MediaSessionService.FriendlySourceName("brave.exe") == "Brave" &&
              !MediaSessionService.IsBrowser("Spotify.exe") && !MediaSessionService.IsBrowser("cloudmusic.exe"),
            "browser source names and Firefox AUMID are recognized accurately");
        check(WindowsLocalMediaProbe.CleanBrowserWindowTitle("周杰伦 晴天 - 哔哩哔哩 和另外 26 个页面 - 个人 - Microsoft\u200B Edge") == "周杰伦 晴天 - 哔哩哔哩" &&
              WindowsLocalMediaProbe.CleanBrowserWindowTitle("Lo-fi Beats - YouTube - Google Chrome") == "Lo-fi Beats - YouTube" &&
              WindowsLocalMediaProbe.CleanBrowserWindowTitle("Podcast — Mozilla Firefox") == "Podcast",
            "browser window title cleaner removes browser, profile, and multi-tab suffixes");

        var spotifyPaused = new MediaSessionService.SessionCandidate("gsmtc:Spotify.exe", "Spotify.exe", "Spotify", MediaPlaybackState.Paused, true, true);
        var neteaseLocalPlaying = new MediaSessionService.SessionCandidate("local:cloudmusic", "cloudmusic.exe", "网易云音乐", MediaPlaybackState.Playing, false, false);
        var edgePlaying = new MediaSessionService.SessionCandidate("gsmtc:MSEdge", "MSEdge", "Microsoft Edge", MediaPlaybackState.Playing, true, false);
        var spotifyPlaying = spotifyPaused with { State = MediaPlaybackState.Playing };
        var neteasePaused = neteaseLocalPlaying with { State = MediaPlaybackState.Paused };
        var neteaseGsmtcPlaying = new MediaSessionService.SessionCandidate("gsmtc:cloudmusic.exe", "cloudmusic.exe", "网易云音乐", MediaPlaybackState.Playing, true, false);

        string? pin = null;
        check(MediaSessionService.SelectTargetSession([spotifyPaused, neteaseLocalPlaying], ref pin, "gsmtc:Spotify.exe") == 1,
            "auto mode switches from paused Spotify to playing local NetEase fallback");
        check(MediaSessionService.SelectTargetSession([spotifyPaused, edgePlaying], ref pin, "gsmtc:Spotify.exe") == 1,
            "auto mode switches from paused Spotify to playing Edge browser session");
        check(MediaSessionService.SelectTargetSession([spotifyPlaying, neteasePaused], ref pin, "local:cloudmusic") == 0,
            "auto mode switches back to Spotify when NetEase pauses and Spotify resumes");
        pin = "local:cloudmusic";
        check(MediaSessionService.SelectTargetSession([spotifyPlaying, neteasePaused], ref pin, "local:cloudmusic", "网易云音乐") == 1 && pin == "local:cloudmusic",
            "manual pin keeps NetEase selected even while Spotify is playing");
        check(MediaSessionService.SelectTargetSession([spotifyPaused, neteaseGsmtcPlaying], ref pin, "local:cloudmusic", "网易云音乐") == 1 && pin == "gsmtc:cloudmusic.exe",
            "pinned local NetEase smoothly upgrades to GSMTC key when SMTC is enabled");

        using (var readOnlySvc = new MediaSessionService(new ReadOnlySessionBackend()))
        {
            readOnlySvc.StartAsync().GetAwaiter().GetResult();
            var s1 = readOnlySvc.TogglePlayPauseAsync().GetAwaiter().GetResult();
            var s2 = readOnlySvc.SkipNextAsync().GetAwaiter().GetResult();
            var s3 = readOnlySvc.SkipPreviousAsync().GetAwaiter().GetResult();
            check(s1 == MediaCommandStatus.Rejected && s2 == MediaCommandStatus.Rejected && s3 == MediaCommandStatus.Rejected &&
                  ReadOnlySessionBackend.CommandInvocations == 0,
                "read-only local fallback rejects transport commands without forwarding to any backend");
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

        // 6. Separated Media stage snaps to Right panel edges/stack gap and supports independent undo
        var (mediaSnapX, mediaSnapY) = DeskFlow.App.ComputeStageSnap(
            plan, DeskFlow.StageRegion.Media,
            x: plan.Right.Bounds.Left + 5,
            y: plan.Right.Bounds.Top - 12 - plan.Media.Bounds.Height + 4,
            plan.Media.Bounds.Width, plan.Media.Bounds.Height,
            out var mgx, out var mgy);
        check(mgx is not null && mgy is not null &&
              Math.Abs(mediaSnapX - plan.Right.Bounds.Left) < 0.1 &&
              Math.Abs(mediaSnapY - (plan.Right.Bounds.Top - 12 - plan.Media.Bounds.Height)) < 0.1,
            "m5-4 separated Media stage snaps to icons panel edge and 12 DIP vertical stack gap");

        doc.Stage.MediaPosition = new StagePosition(0.12, 0.25);
        app.PushLayoutUndoSnapshot(doc.Stage.CenterPosition, doc.Stage.RightPosition, new StagePosition(0.65, 0.15));
        check(app.UndoLastLayoutOperation() && Math.Abs(doc.Stage.MediaPosition!.X - 0.65) < 0.001,
            "m5-4 layout undo restores independent MediaPosition");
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
        var mediaWin = new MediaStageWindow(app, () => { });
        centerWin.ApplySettings();
        rightWin.ApplySettings();
        mediaWin.ApplySettings();
        railWin.Render(plan.Left, app.Images, app.SystemIcons);
        centerWin.RenderFavorites(plan.Center, app.Images);
        centerWin.UpdateWeather(weather, WeatherStateKind.Ready);
        centerWin.ClockWeather.UpdateClock(new DateTime(2026, 12, 29, 9, 41, 0), forceDateRefresh: true);
        mediaWin.UpdateAudio(new AudioVolumeSnapshot(true, 0.62f, false, 1));
        mediaWin.UpdateMedia(media);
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
        if (plan.Media.Visible)
            MountWindowContent(mediaWin, plan.Media.Bounds);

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

    private sealed class ReadOnlySessionBackend : IMediaSessionBackend
    {
        internal static int CommandInvocations;
        public event Action<RawMediaMetadata?>? SessionUpdated;
        public Task<bool> InitializeAsync(CancellationToken ct)
        {
            CommandInvocations = 0;
            SessionUpdated?.Invoke(new RawMediaMetadata(
                "cloudmusic.exe", "Curly Wurly", "Thomas Greenberg", "",
                MediaPlaybackState.Playing, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero,
                DateTime.UtcNow, null, HasActiveSession: true, SessionGeneration: 1,
                ActiveSessionKey: "local:cloudmusic", Capabilities: MediaPlaybackCapabilities.ReadOnly));
            return Task.FromResult(true);
        }
        public Task<MediaCommandStatus> TryPlayAsync(long g, CancellationToken ct) { CommandInvocations++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TryPauseAsync(long g, CancellationToken ct) { CommandInvocations++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TryTogglePlayPauseAsync(long g, CancellationToken ct) { CommandInvocations++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySkipPreviousAsync(long g, CancellationToken ct) { CommandInvocations++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySkipNextAsync(long g, CancellationToken ct) { CommandInvocations++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySeekAsync(long g, string tk, TimeSpan p, CancellationToken ct) { CommandInvocations++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySetShuffleAsync(long g, bool e, CancellationToken ct) { CommandInvocations++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySetRepeatModeAsync(long g, MediaRepeatMode m, CancellationToken ct) { CommandInvocations++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<bool> SelectSessionAsync(string? key, CancellationToken ct) => Task.FromResult(true);
        public Task RefreshSessionAsync(long g, CancellationToken ct) => Task.CompletedTask;
        public void Dispose() { }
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
