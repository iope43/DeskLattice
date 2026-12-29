using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskFlow.Models;
using DeskFlow.Native;
using DeskFlow.Services;
using DeskFlow.UI;

internal static class M32Checks
{
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {name}");
    }

    internal static void RunAll()
    {
        RunResponsiveLayoutMatrixChecks();
        RunLeftRailStrict20Checks();
        RunFavoritesServiceChecks();
        RunSystemItemsAndOpacityChecks();
        RunClickThroughVisualChecks(); // Must run on [STAThread] before any await hops threads
        RunWeatherServiceChecksAsync().GetAwaiter().GetResult();
    }

    private static void RunLeftRailStrict20Checks()
    {
        var doc = new LayoutDocument();
        var active = new HashSet<string>();
        for (int i = 1; i <= 35; i++)
        {
            var item = new ItemRecord { DisplayName = $"App {i:00}", Kind = "lnk", FilePath = $"C:\\Desktop\\App{i:00}.lnk" };
            doc.Items[item.Id] = item;
            active.Add(item.Id);
        }

        // Seed 5 user-chosen slots + 2 dead slots -> Normalize must preserve valid user order and backfill to strictly 30!
        var ids = doc.Items.Keys.ToList();
        doc.Stage.LeftRailSlots =
        [
            new RailSlotRef { Kind = "system", TargetId = SystemItems.RecycleBinId },
            new RailSlotRef { Kind = "item", TargetId = ids[10] },
            new RailSlotRef { Kind = "item", TargetId = "dead-missing-id-1" },
            new RailSlotRef { Kind = "item", TargetId = ids[20] },
            new RailSlotRef { Kind = "item", TargetId = "dead-missing-id-2" }
        ];

        LeftRailService.Normalize(doc, active);
        Check(doc.Stage.LeftRailSlots.Count == 30, "m3-4 left rail normalizes to strictly 30 live slots when >= 30 available");
        Check(doc.Stage.LeftRailSlots[0].TargetId == SystemItems.RecycleBinId &&
              doc.Stage.LeftRailSlots[1].TargetId == ids[10] &&
              doc.Stage.LeftRailSlots[2].TargetId == ids[20],
            "m3-4 left rail preserves user-chosen order while dropping dead references");
        Check(doc.Stage.LeftRailSlots.All(s => LeftRailService.IsSlotLive(s, doc, active)),
            "m3-4 all 30 left rail slots are live");

        // Removing slot 1 must remove ids[10] and backfill to 30 with another live item (not re-adding ids[10])
        LeftRailService.RemoveAndBackfill(doc, 1, active);
        Check(doc.Stage.LeftRailSlots.Count == 30 && !doc.Stage.LeftRailSlots.Any(s => s.TargetId == ids[10]),
            "m3-4 removing a left rail slot auto-backfills to 30 with an unused live item");

        // When total available items + 5 system icons < 30, show all available cleanly without duplicating
        var smallDoc = new LayoutDocument();
        var smallActive = new HashSet<string>();
        for (int i = 1; i <= 12; i++)
        {
            var item = new ItemRecord { DisplayName = $"Small {i:00}", Kind = "lnk", FilePath = $"C:\\Desktop\\Small{i:00}.lnk" };
            smallDoc.Items[item.Id] = item;
            smallActive.Add(item.Id);
        }
        LeftRailService.Normalize(smallDoc, smallActive);
        Check(smallDoc.Stage.LeftRailSlots.Count == 12 + SystemItems.All.Count,
            $"m3-4 left rail shows all available ({smallDoc.Stage.LeftRailSlots.Count}) when total < 30");
    }

    private static void RunResponsiveLayoutMatrixChecks()
    {
        // 1. Standard resolutions x DPI matrix (taskbar assumed 40-48 DIP)
        (string Label, int PhysW, int PhysH, double Dpi, int TaskbarDip)[] displays =
        [
            ("1366x768@100%", 1366, 768, 1.00, 40),
            ("1366x768@125%", 1366, 768, 1.25, 40),
            ("1366x768@150%", 1366, 768, 1.50, 40),
            ("1366x768@175%", 1366, 768, 1.75, 40),
            ("1920x1080@100%", 1920, 1080, 1.00, 40),
            ("1920x1080@125%", 1920, 1080, 1.25, 40),
            ("1920x1080@150%", 1920, 1080, 1.50, 40),
            ("1920x1080@175%", 1920, 1080, 1.75, 40),
            ("2560x1440@100%", 2560, 1440, 1.00, 40),
            ("2560x1440@125%", 2560, 1440, 1.25, 40),
            ("2560x1440@150%", 2560, 1440, 1.50, 40),
            ("2560x1440@175%", 2560, 1440, 1.75, 40),
            ("2560x1600@150% (Host)", 2560, 1600, 1.50, 48),
            ("3840x2160@100%", 3840, 2160, 1.00, 48),
            ("3840x2160@125%", 3840, 2160, 1.25, 48),
            ("3840x2160@150%", 3840, 2160, 1.50, 48),
            ("3840x2160@175%", 3840, 2160, 1.75, 48)
        ];

        int[] categoryCounts = [1, 5, 6, 7, 10, 16];
        int totalCases = 0;

        Console.WriteLine();
        Console.WriteLine("=== M3-2 Auto-Computed ResponsiveLayoutEngine Verification Matrix (6 Categories, Collapsed / Expanded) ===");
        Console.WriteLine($"{"Display",-22} | {"WorkDIP",-10} | {"Left (ColxRow,Icon,Scroll)",-26} | {"Center (W,Clock,Gap,Fav)",-26} | {"Right (W,Y->ExpY,Shift)",-24}");
        Console.WriteLine(new string('-', 120));

        foreach (var d in displays)
        {
            double workW = Math.Round(d.PhysW / d.Dpi);
            double workH = Math.Round(d.PhysH / d.Dpi) - d.TaskbarDip;

            foreach (int cats in categoryCounts)
            {
                int?[] expandStates = cats > 0 ? [null, 0, cats - 1] : [null];
                foreach (var exp in expandStates)
                foreach (bool mediaActive in new[] { true, false })
                {
                    var plan = ResponsiveLayoutEngine.Compute(workW, workH, new StageLayoutInput(
                        LeftSlotCount: 30,
                        CategoryCount: cats,
                        ExpandedCategoryIndex: exp,
                        ExpandedContentDesiredHeight: 260,
                        MediaActive: mediaActive,
                        FavoritesCount: 16));
                    totalCases++;

                    // Invariant 1: Positive bounds & strict containment inside [0..workW, 0..workH]
                    AssertInside(plan.Left.Bounds, plan.WorkW, plan.WorkH, $"{d.Label} cats={cats} Left");
                    AssertInside(plan.Center.Bounds, plan.WorkW, plan.WorkH, $"{d.Label} cats={cats} Center");
                    AssertInside(plan.Right.Bounds, plan.WorkW, plan.WorkH, $"{d.Label} cats={cats} Right");

                    // Invariant 2: Strict zero overlap across all 3 regions
                    if (plan.Left.Bounds.Intersects(plan.Center.Bounds) ||
                        plan.Left.Bounds.Intersects(plan.Right.Bounds) ||
                        plan.Center.Bounds.Intersects(plan.Right.Bounds))
                        throw new InvalidOperationException($"Overlap detected on {d.Label} cats={cats} exp={exp}");

                    // Invariant 3: Left Rail 30-icon adaptive height tiers (3x10 standard, 4-col on <620)
                    if (plan.WorkH >= 900)
                    {
                        if (plan.Left.Columns != 3 || plan.Left.IconSize is < 44 or > 48 || plan.Left.NeedsScroll)
                            throw new InvalidOperationException($"tier >=900 violated on {d.Label}");
                    }
                    else if (plan.WorkH >= 740)
                    {
                        if (plan.Left.Columns != 3 || plan.Left.IconSize is < 38 or > 42 || plan.Left.NeedsScroll)
                            throw new InvalidOperationException($"tier 740-899 violated on {d.Label}");
                    }
                    else if (plan.WorkH >= 620)
                    {
                        if (plan.Left.Columns != 3 || plan.Left.IconSize is < 32 or > 36 || plan.Left.NeedsScroll)
                            throw new InvalidOperationException($"tier 620-739 violated on {d.Label}");
                    }
                    else
                    {
                        if (plan.Left.Columns != 4 || plan.Left.IconSize is < 30 or > 36)
                            throw new InvalidOperationException($"tier <620 violated on {d.Label}");
                    }
                }
            }

            // Print exact table row for standard 6-category view
            var collapsed = ResponsiveLayoutEngine.Compute(workW, workH, new StageLayoutInput(30, 6, null, 260, true, 16));
            var expanded = ResponsiveLayoutEngine.Compute(workW, workH, new StageLayoutInput(30, 6, 0, 260, true, 16));
            string leftDesc = $"{collapsed.Left.Columns}x{collapsed.Left.Rows} {collapsed.Left.IconSize:0}px {(collapsed.Left.NeedsScroll ? "scroll" : "all30")}";
            string centerDesc = $"Fav={collapsed.Center.FavoritesLocalRect.Width:0}x{collapsed.Center.FavoritesLocalRect.Height:0} C={collapsed.Center.ClockFontSize:0} {collapsed.Center.FavColumns}x{collapsed.Center.FavVisibleRows}";
            string rightDesc = $"W={collapsed.Right.Bounds.Width:0} Y={collapsed.Right.Bounds.Y:0}->{expanded.Right.Bounds.Y:0} {(expanded.Right.PlayerShiftedUp ? "up" : "stay")}";
            Console.WriteLine($"{d.Label,-22} | {workW,4:0}x{workH,-5:0} | {leftDesc,-26} | {centerDesc,-26} | {rightDesc,-24}");
        }
        Console.WriteLine();

        Check(totalCases >= 500, $"m3-4 layout stress matrix passed {totalCases} resolution/DPI/category/expand combinations with zero overlaps or clamp errors");

        // Exact host checks (2560x1600 @ 150% -> 1707x1019 DIP)
        var hostCollapsed = ResponsiveLayoutEngine.Compute(1707, 1019, new StageLayoutInput(30, 6, null, 320, true, 16));
        var hostExpanded = ResponsiveLayoutEngine.Compute(1707, 1019, new StageLayoutInput(30, 6, 0, 320, true, 16));
        Check(hostCollapsed.Center.ClockFontSize is >= 88 and <= 108, $"m3-4 host clock size in [88..108] ({hostCollapsed.Center.ClockFontSize})");
        Check(hostCollapsed.Center.WeatherIconSize is >= 20 and <= 24, $"m3-4 host weather icon in [20..24] ({hostCollapsed.Center.WeatherIconSize})");
        Check(hostCollapsed.Center.WeatherFontSize is >= 15 and <= 17, $"m3-4 host weather font in [15..17] ({hostCollapsed.Center.WeatherFontSize})");
        Check(hostCollapsed.Center.ClockWeatherGap is >= 4 and <= 8, $"m3-4 host clock-weather gap in [4..8] ({hostCollapsed.Center.ClockWeatherGap})");
        Check(Math.Abs(hostCollapsed.Center.FavoritesLocalRect.Width - hostCollapsed.Center.FavoritesLocalRect.Height) <= 1,
            $"m3-4 host favorites card is 1:1 square ({hostCollapsed.Center.FavoritesLocalRect.Width:0}x{hostCollapsed.Center.FavoritesLocalRect.Height:0})");
        Check(hostCollapsed.Center.FavColumns == 4 && hostCollapsed.Center.FavVisibleRows == 4, "m3-4 host square favorites default 4x4 grid");
        Check(hostCollapsed.Left.Columns == 3 && hostCollapsed.Left.Rows == 10 && !hostCollapsed.Left.NeedsScroll, "m3-4 host left rail 3x10 all 30 visible");
        Check(Math.Abs((hostCollapsed.Center.Bounds.Top - hostCollapsed.OuterMarginY) -
                       ((hostCollapsed.WorkH - hostCollapsed.OuterMarginY) - hostCollapsed.Center.Bounds.Bottom)) <= 2,
            "m3-4 host center group vertically centered");
        Check(hostCollapsed.Right.Bounds.Y is >= 90 and <= 180,
            $"m3-4 host right stage positioned higher in upper-right ({hostCollapsed.Right.Bounds.Y:0} DIP)");
        Check(!hostExpanded.Right.PlayerShiftedUp && Math.Abs(hostExpanded.Right.Bounds.Y - hostCollapsed.Right.Bounds.Y) < 0.01,
            "m3-4 host right category expand (even 320 DIP tall) keeps media player 100% stationary");
    }

    private static void AssertInside(DipRect r, double w, double h, string tag)
    {
        if (r.Width <= 0 || r.Height <= 0 || r.Left < -0.01 || r.Top < -0.01 || r.Right > w + 0.01 || r.Bottom > h + 0.01)
            throw new InvalidOperationException($"Out of bounds {tag}: {r} inside {w}x{h}");
    }

    private static void RunFavoritesServiceChecks()
    {
        var doc = new LayoutDocument();
        RuleEngine.EnsureFences(doc);
        ItemRecord AddItem(string name)
        {
            var item = new ItemRecord { DisplayName = name, Kind = "lnk", FilePath = name + ".lnk" };
            doc.Items[item.Id] = item;
            return item;
        }

        var eu4 = AddItem("Europa Universalis IV");
        var paradox = AddItem("Paradox Launcher v2");
        var wps1 = AddItem("WPS Office");
        var wps2 = AddItem("WPS 协作");
        var wechat = AddItem("微信");
        var edge = AddItem("Microsoft Edge");

        var ed = new LayoutEditor(doc);
        RuleEngine.Assign(doc, doc.Items.Values);
        var eu4Bundle = ed.Primary(eu4.Id)!;
        var wpsBundle = doc.Bundles.Values.First(b => b.Mode == "suite");

        // Snapshot original fence ownership before touching favorites
        var fenceBefore = doc.Fences.ToDictionary(f => f.Id, f => f.OrderedBundleIds.ToList());

        Check(FavoritesService.Add(doc, "bundle", eu4Bundle.Id), "m3-2 favorites add paired game bundle");
        Check(!FavoritesService.Add(doc, "item", eu4.Id), "m3-2 favorites deduplicates primary item already covered by paired bundle");
        Check(FavoritesService.Add(doc, "bundle", wpsBundle.Id), "m3-2 favorites add suite bundle");
        Check(FavoritesService.Add(doc, "item", wechat.Id), "m3-2 favorites add regular item");
        Check(FavoritesService.Add(doc, "item", edge.Id), "m3-2 favorites add second regular item");

        var live = FavoritesService.ResolveLive(doc, doc.Items.Keys.ToHashSet());
        Check(live.Count == 4 && live[0].Bundle?.Mode == "paired" && live[1].Bundle?.Mode == "suite",
            "m3-2 favorites resolves paired games, suites, and regular items");

        Check(FavoritesService.Reorder(doc, $"item:{edge.Id}", $"bundle:{eu4Bundle.Id}", insertAfter: false),
            "m3-2 favorites drag reorder before target");
        Check(doc.Stage.Favorites[0].RefId == edge.Id, "m3-2 favorites reordered order persisted");

        Check(FavoritesService.Remove(doc, "bundle", wpsBundle.Id), "m3-2 favorites remove reference");
        Check(doc.Bundles.ContainsKey(wpsBundle.Id), "m3-2 removing favorite never deletes original bundle");

        foreach (var f in doc.Fences)
            Check(f.OrderedBundleIds.SequenceEqual(fenceBefore[f.Id]), $"m3-2 favorites shared-reference leaves fence '{f.Id}' untouched");
    }

    private static async Task RunWeatherServiceChecksAsync()
    {
        var tempDir = Directory.CreateTempSubdirectory("DeskFlow.WeatherTests.");
        try
        {
            // 1. P1-8 Privacy invariant: default unconfigured config (AutoLocate=false) makes ZERO network calls
            DateTime now = new(2026, 12, 27, 14, 0, 0, DateTimeKind.Utc);
            var fake = new FakeWeatherFetcher(() => now);
            using (var svc = new WeatherService(tempDir.FullName, fake, () => now))
            {
                await svc.ApplyConfigAsync(new WeatherConfig { CityName = "", AutoLocate = false });
                Check(fake.FetchCalls == 0 && fake.AutoLocateCalls == 0 && svc.Current is null,
                    "m3-2 P1-8 default unconfigured weather makes ZERO network calls (privacy invariant)");
            }

            // 2. Per-city cache + instant cache hit within 30-min TTL
            using (var svc = new WeatherService(tempDir.FullName, fake, () => now))
            {
                fake.NextTemp = 21;
                await svc.ApplyConfigAsync(new WeatherConfig { CityName = "武汉", Latitude = 30.59, Longitude = 114.31 });
                Check(fake.FetchCalls == 1 && svc.Current?.CityName == "武汉" && Math.Abs(svc.Current.TemperatureC - 21) < 0.1,
                    "m3-2 weather fetches and publishes city snapshot");

                // Different city gets its own independent cache file
                fake.NextTemp = 16;
                await svc.ApplyConfigAsync(new WeatherConfig { CityName = "上海", Latitude = 31.23, Longitude = 121.47 });
                Check(fake.FetchCalls == 2 && svc.Current?.CityName == "上海",
                    "m3-2 weather stores separate per-city cache");
                Check(svc.CachePathFor("武汉", 30.59, 114.31) != svc.CachePathFor("上海", 31.23, 121.47),
                    "m3-2 per-city cache keys are distinct");

                // Switching back to 武汉 within 30-min TTL uses cache with ZERO extra network call
                await svc.ApplyConfigAsync(new WeatherConfig { CityName = "武汉", Latitude = 30.59, Longitude = 114.31 });
                Check(fake.FetchCalls == 2 && svc.Current?.CityName == "武汉" && !svc.Current.IsStale,
                    "m3-2 fresh per-city cache serves immediately without refetch");
            }

            // 3. Rapid city switch cancels old in-flight request and prevents stale overwrite
            var slowBeijingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var slowBeijingCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var racingFetcher = new FakeWeatherFetcher(() => now)
            {
                CustomFetchAsync = async (city, lat, lon, ct) =>
                {
                    if (city == "北京")
                    {
                        slowBeijingStarted.TrySetResult();
                        try { await Task.Delay(5000, ct); }
                        catch (OperationCanceledException)
                        {
                            slowBeijingCancelled.TrySetResult();
                            throw;
                        }
                        return new WeatherSnapshot { CityName = "北京", TemperatureC = -5, WeatherCode = 0, FetchedAtUtc = now };
                    }
                    await Task.Delay(15, ct);
                    return new WeatherSnapshot { CityName = city, TemperatureC = 24, WeatherCode = 2, FetchedAtUtc = now };
                }
            };
            using (var svc = new WeatherService(tempDir.FullName, racingFetcher, () => now))
            {
                var t1 = svc.ApplyConfigAsync(new WeatherConfig { CityName = "北京", Latitude = 39.90, Longitude = 116.41 }, forceRefresh: true);
                await slowBeijingStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

                // Immediately switch to 深圳 while 北京 is still in flight
                await svc.ApplyConfigAsync(new WeatherConfig { CityName = "深圳", Latitude = 22.54, Longitude = 114.06 }, forceRefresh: true);
                await t1;
                await slowBeijingCancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));

                Check(svc.Current?.CityName == "深圳" && Math.Abs(svc.Current.TemperatureC - 24) < 0.1,
                    "m3-2 P1-8 city switch cancels old HTTP request and prevents stale overwrite");
            }

            // 4. Offline failure with expired cache degrades gracefully to stale cache with timestamp
            now = now.AddHours(2); // Expire 武汉's 30-min TTL
            var offlineFetcher = new FakeWeatherFetcher(() => now) { ShouldFail = true };
            using (var svc = new WeatherService(tempDir.FullName, offlineFetcher, () => now))
            {
                await svc.ApplyConfigAsync(new WeatherConfig { CityName = "武汉", Latitude = 30.59, Longitude = 114.31 });
                Check(svc.Current is not null && svc.Current.CityName == "武汉" && svc.Current.IsStale,
                    "m3-2 P1-8 offline refresh falls back to stale per-city cache with timestamp");
            }

            // 5. Built-in Chinese city catalog works completely offline
            Check(WeatherService.SearchBuiltIn("武汉").Any(c => c.Name == "武汉") &&
                  WeatherService.BuiltInCities.Count >= 60,
                "m3-2 built-in offline city catalog covers major cities");

            // 6. P1 Weather city switch & AutoLocate mutual exclusion
            var wuhan = new CityOption("武汉", "湖北", 30.59, 114.31);
            var switchedToShanghai = EditorDialog.ResolveCitySelection(autoLocate: false, chosen: wuhan, rawQuery: "上海");
            Check(switchedToShanghai.City?.Name == "上海" && !switchedToShanghai.AutoLocate,
                "m3-2 P1 typing new city overrides old chosen city instead of keeping Wuhan");

            var cfg = new WeatherConfig { CityName = "武汉", Latitude = 30.59, Longitude = 114.31, AutoLocate = false };
            DeskFlow.App.ApplyWeatherSelection(cfg, EditorDialog.ResolveCitySelection(autoLocate: true, chosen: wuhan, rawQuery: "武汉"));
            Check(cfg.AutoLocate && string.IsNullOrEmpty(cfg.CityName) && cfg.Latitude is null && cfg.Longitude is null,
                "m3-2 P1 enabling AutoLocate clears manual city so auto-locate actually runs");

            var autoLocateFetcher = new FakeWeatherFetcher(() => now);
            using (var svc = new WeatherService(tempDir.FullName, autoLocateFetcher, () => now))
            {
                await svc.ApplyConfigAsync(cfg, forceRefresh: true);
                Check(autoLocateFetcher.AutoLocateCalls == 1 && autoLocateFetcher.FetchCalls == 1,
                    "m3-2 P1 AutoLocate triggers locate + fetch when manual city is cleared");
            }
        }
        finally
        {
            try { tempDir.Delete(true); } catch { }
        }
    }

    private static void RunSystemItemsAndOpacityChecks()
    {
        Check(SystemItems.All.Count == 5 &&
              SystemItems.TryGet(SystemItems.RecycleBinId, out var bin) &&
              bin.ParsingPath.StartsWith("shell:::{", StringComparison.Ordinal),
            "m3-2 system items registry resolves Recycle Bin and Windows virtual CLSIDs");

        double fav = TileVisuals.FavoritesCardAlpha(0.08);
        double col = TileVisuals.CollapsedCategoryAlpha(0.08);
        double exp = TileVisuals.ExpandedCategoryAlpha(0.08);
        double med = TileVisuals.MediaPlayerAlpha(0.08);
        Check(fav is >= 0.10 and <= 0.16 &&
              col is >= 0.14 and <= 0.22 &&
              exp is >= 0.18 and <= 0.28 &&
              med is >= 0.35 and <= 0.50 &&
              fav < col && col < exp && exp < med,
            $"m3-2 layered opacity hierarchy matches Astra spec (fav={fav:P0}, col={col:P0}, exp={exp:P0}, media={med:P0})");
        Check(TileVisuals.FavoritesCardAlpha(0) == 0, "m3-2 opacity slider 0% yields 0% favorites alpha");
    }

    private static void RunClickThroughVisualChecks()
    {
        using var clockWeather = new ClockWeatherWidget(startTimer: false);
        Check(clockWeather.Background is null, "m3-2 P0-4 ClockWeatherWidget container Background is strictly null (click-through)");
        clockWeather.UpdateClock(new DateTime(2026, 12, 27, 22, 15, 0));
        clockWeather.RenderWeather(new WeatherSnapshot
        {
            CityName = "武汉",
            TemperatureC = 22,
            ApparentC = 21,
            HumidityPercent = 56,
            WindKmh = 9,
            WeatherCode = 2,
            IsDay = true,
            FetchedAtUtc = DateTime.UtcNow
        }, hasCity: true, cityName: "武汉", autoLocate: false);

        foreach (WeatherIconKind kind in Enum.GetValues<WeatherIconKind>())
        {
            var icon = ClockWeatherWidget.BuildVectorIcon(kind);
            Check(icon.Children.Count > 0, $"m3-2 vector weather icon '{kind}' renders geometry");
        }
    }

    /// <summary>
    /// Captures a pixel-accurate offscreen WPF RenderTargetBitmap preview of the M3-2 Left Rail + Center Stage
    /// using read-only desktop icon extraction over a backdrop image (NEVER touches desktop icons or registry).
    /// </summary>
    internal static void RenderPreview(string outputPath, string? wallpaperPath)
    {
        const double workW = 1707, workH = 1019, dpiScale = 1.5;
        var plan = ResponsiveLayoutEngine.Compute(workW, workH, new StageLayoutInput(20, 6, null, 260, true, 10));

        // Read-only scan of actual desktop icons + Recycle Bin (sync wait preserves [STAThread] for WPF rendering)
        var entries = DesktopScanner.Scan([]).GetAwaiter().GetResult();
        var doc = new LayoutDocument();
        RuleEngine.EnsureFences(doc);
        var active = DesktopScanner.Align(doc, entries);
        RuleEngine.Assign(doc, active.Values.Select(e => e.Item));
        LayoutMigrationService.SeedInitialStageContent(doc, active.Keys.ToHashSet());

        // Extract icons on IconExtractorService's STA worker and await on [STAThread]
        using var extractor = new IconExtractorService();
        var itemIcons = new Dictionary<string, Task<BitmapSource?>>();
        var neededItemIds = new HashSet<string>();
        foreach (var slot in doc.Stage.LeftRailSlots.Where(s => s.Kind == "item")) neededItemIds.Add(slot.TargetId);
        foreach (var fav in FavoritesService.ResolveLive(doc, active.Keys.ToHashSet()))
        {
            neededItemIds.Add(fav.PrimaryItemId);
            foreach (var m in fav.LiveMemberIds) neededItemIds.Add(m);
        }
        foreach (var id in neededItemIds)
        {
            if (active.TryGetValue(id, out var e)) itemIcons[id] = extractor.Get(e);
        }
        var sysIcons = new Dictionary<string, Task<BitmapSource?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var sys in SystemItems.All) sysIcons[sys.Id] = extractor.GetParsingPath(sys.ParsingPath);

        Task.WhenAll(itemIcons.Values.Concat(sysIcons.Values)).GetAwaiter().GetResult();

        // Build exact WPF visual canvas matching 1707x1019 DIP work area
        var canvas = new Canvas { Width = workW, Height = workH, Background = new SolidColorBrush(Color.FromRgb(26, 42, 68)) };
        if (!string.IsNullOrWhiteSpace(wallpaperPath) && File.Exists(wallpaperPath))
        {
            var wp = new BitmapImage();
            wp.BeginInit();
            wp.UriSource = new Uri(wallpaperPath, UriKind.Absolute);
            wp.CacheOption = BitmapCacheOption.OnLoad;
            wp.EndInit();
            wp.Freeze();
            canvas.Children.Add(new Image { Source = wp, Width = workW, Height = workH, Stretch = Stretch.UniformToFill });
        }

        // 1. Render Left 20-Icon Windows-Style Rail (0% background, 0% border)
        var leftGrid = BuildPreviewLeftRail(doc, active, plan.Left, itemIcons, sysIcons);
        Canvas.SetLeft(leftGrid, plan.Left.Bounds.X);
        Canvas.SetTop(leftGrid, plan.Left.Bounds.Y);
        canvas.Children.Add(leftGrid);

        // 2. Render Center Stage (ClockWeatherWidget + 44 DIP click-through gap + Independent "常用" Glass Card)
        var centerContainer = BuildPreviewCenterStage(doc, active, plan.Center, itemIcons);
        Canvas.SetLeft(centerContainer, plan.Center.Bounds.X);
        Canvas.SetTop(centerContainer, plan.Center.Bounds.Y);
        canvas.Children.Add(centerContainer);

        // Measure, arrange & render to 150% DPI PNG (2560x1528)
        canvas.Measure(new Size(workW, workH));
        canvas.Arrange(new Rect(0, 0, workW, workH));
        canvas.UpdateLayout();

        var rtb = new RenderTargetBitmap(
            (int)Math.Round(workW * dpiScale),
            (int)Math.Round(workH * dpiScale),
            96 * dpiScale,
            96 * dpiScale,
            PixelFormats.Pbgra32);
        rtb.Render(canvas);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        encoder.Save(fs);
        Console.WriteLine($"PREVIEW_SAVED {outputPath} ({rtb.PixelWidth}x{rtb.PixelHeight})");
    }

    internal static Grid BuildPreviewLeftRail(
        LayoutDocument doc,
        Dictionary<string, ScannedDesktopEntry> active,
        LeftRailMetrics m,
        Dictionary<string, Task<BitmapSource?>> itemIcons,
        Dictionary<string, Task<BitmapSource?>> sysIcons)
    {
        var grid = new Grid { Width = m.Bounds.Width, Height = m.Bounds.Height, Background = null };
        for (int c = 0; c < m.Columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(m.CellWidth) });
            if (c < m.Columns - 1 && m.CellGapX > 0)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(m.CellGapX) });
        }
        for (int r = 0; r < m.Rows; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(m.CellHeight) });
            if (r < m.Rows - 1 && m.CellGapY > 0)
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(m.CellGapY) });
        }

        int colStep = m.CellGapX > 0 ? 2 : 1;
        int rowStep = m.CellGapY > 0 ? 2 : 1;
        for (int i = 0; i < Math.Min(doc.Stage.LeftRailSlots.Count, LeftRailService.TargetSlotCount); i++)
        {
            var slot = doc.Stage.LeftRailSlots[i];
            string label;
            Task<BitmapSource?>? iconTask;
            if (slot.Kind == "system" && SystemItems.TryGet(slot.TargetId, out var spec))
            {
                label = spec.DisplayName;
                sysIcons.TryGetValue(spec.Id, out iconTask);
            }
            else if (active.ContainsKey(slot.TargetId) && doc.Items.TryGetValue(slot.TargetId, out var item))
            {
                label = DisplayNames.Short(item);
                itemIcons.TryGetValue(slot.TargetId, out iconTask);
            }
            else continue;

            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var icon = TileVisuals.CreateAsyncIcon(iconTask, m.IconSize);
            icon.Margin = new Thickness(0, 2, 0, 4);
            stack.Children.Add(icon);
            stack.Children.Add(TileVisuals.CreateIconLabel(label, m.FontSize, m.CellWidth - 6, 2));

            var tile = new Border { Width = m.CellWidth, Height = m.CellHeight, Child = stack, Background = Brushes.Transparent };
            int col = i / m.Rows;
            int row = i % m.Rows;
            if (col >= m.Columns) break;
            Grid.SetColumn(tile, col * colStep);
            Grid.SetRow(tile, row * rowStep);
            grid.Children.Add(tile);
        }
        return grid;
    }

    internal static Grid BuildPreviewCenterStage(
        LayoutDocument doc,
        Dictionary<string, ScannedDesktopEntry> active,
        CenterStageMetrics m,
        Dictionary<string, Task<BitmapSource?>> itemIcons)
    {
        var root = new Grid { Width = m.Bounds.Width, Height = m.Bounds.Height, Background = null };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(m.WeatherFavoritesGap) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var cw = new ClockWeatherWidget(startTimer: false);
        cw.ApplyMetrics(m);
        cw.UpdateClock(new DateTime(2026, 12, 27, 22, 15, 0));
        cw.RenderWeather(new WeatherSnapshot
        {
            CityName = "武汉",
            TemperatureC = 22,
            ApparentC = 21,
            HumidityPercent = 56,
            WindKmh = 9,
            WeatherCode = 2,
            IsDay = true,
            FetchedAtUtc = DateTime.UtcNow
        }, hasCity: true, cityName: "武汉", autoLocate: false);
        Grid.SetRow(cw, 0);
        root.Children.Add(cw);

        // Independent "常用" card
        var header = new DockPanel { Height = 38, Margin = new Thickness(16, 2, 14, 0) };
        var rightIcons = new TextBlock
        {
            Text = "+   ···",
            FontSize = 13.5,
            Foreground = new SolidColorBrush(Color.FromArgb(236, 255, 255, 255)),
            Effect = TileVisuals.TextShadow,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(rightIcons, Dock.Right);
        header.Children.Add(rightIcons);
        header.Children.Add(new TextBlock
        {
            Text = "常用",
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(245, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center,
            Effect = TileVisuals.TextShadow
        });

        double tileW = Math.Max(64, Math.Floor((m.FavoritesLocalRect.Width - 28) / m.FavColumns));
        var wrap = new WrapPanel { Width = tileW * m.FavColumns, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 8) };
        var live = FavoritesService.ResolveLive(doc, active.Keys.ToHashSet());
        foreach (var fav in live.Take(m.FavColumns * m.FavVisibleRows))
        {
            bool isSuite = fav.Bundle?.Mode == "suite";
            bool isPaired = fav.Bundle?.Mode == "paired";
            var visual = new Grid { Width = Math.Max(m.FavIconSize + 12, tileW - 10), Height = m.FavIconSize + 6 };
            if (isSuite)
            {
                var tasks = fav.LiveMemberIds.Select(id => itemIcons.TryGetValue(id, out var t) ? t : null);
                var thumb = TileVisuals.CreateSuiteThumbnail(tasks, m.FavIconSize);
                thumb.HorizontalAlignment = HorizontalAlignment.Center;
                visual.Children.Add(thumb);
            }
            else
            {
                itemIcons.TryGetValue(fav.PrimaryItemId, out var primaryIcon);
                var icon = TileVisuals.CreateAsyncIcon(primaryIcon, m.FavIconSize);
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                visual.Children.Add(icon);

                if (isPaired && fav.Bundle is not null)
                {
                    var companions = fav.Bundle.CompanionItemIds.Where(itemIcons.ContainsKey).Take(2).ToList();
                    if (companions.Count > 0)
                    {
                        var miniRow = new StackPanel { Orientation = Orientation.Horizontal };
                        foreach (var cid in companions)
                        {
                            var mini = TileVisuals.CreateAsyncIcon(itemIcons[cid], 18);
                            mini.Margin = new Thickness(1, 0, 1, 0);
                            miniRow.Children.Add(mini);
                        }
                        visual.Children.Add(new Border
                        {
                            Child = miniRow,
                            Background = TileVisuals.CompanionPillBg,
                            BorderBrush = TileVisuals.CardBorderBrush,
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(6),
                            Padding = new Thickness(2.5, 1.5, 2.5, 1.5),
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Margin = new Thickness(0, 0, 2, 0)
                        });
                    }
                }
            }

            var st = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            st.Children.Add(visual);
            var lbl = TileVisuals.CreateIconLabel(fav.DisplayName, 11.5, tileW - 8, 2);
            lbl.Margin = new Thickness(0, 4, 0, 0);
            st.Children.Add(lbl);
            wrap.Children.Add(new Border { Width = tileW, Height = m.FavTileHeight, Child = st });
        }

        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(header, 0);
        var div = new Border { Height = 1, Background = TileVisuals.CardDividerBrush, Margin = new Thickness(14, 0, 14, 4) };
        Grid.SetRow(div, 1);
        Grid.SetRow(wrap, 2);
        cardGrid.Children.Add(header);
        cardGrid.Children.Add(div);
        cardGrid.Children.Add(wrap);

        var card = new Border
        {
            Child = cardGrid,
            CornerRadius = new CornerRadius(15),
            Background = TileVisuals.DarkGlassBrush(TileVisuals.FavoritesCardAlpha(0.08)),
            BorderBrush = TileVisuals.CardBorderBrush,
            BorderThickness = new Thickness(1)
        };
        Grid.SetRow(card, 2);
        root.Children.Add(card);
        return root;
    }

    private sealed class FakeWeatherFetcher : IWeatherFetcher
    {
        private readonly Func<DateTime> clock;
        internal int FetchCalls;
        internal int AutoLocateCalls;
        internal double NextTemp = 20;
        internal bool ShouldFail;
        internal Func<string, double, double, CancellationToken, Task<WeatherSnapshot?>>? CustomFetchAsync;

        internal FakeWeatherFetcher(Func<DateTime>? clock = null) => this.clock = clock ?? (() => DateTime.UtcNow);

        public Task<WeatherSnapshot?> FetchAsync(string cityName, double lat, double lon, CancellationToken ct)
        {
            Interlocked.Increment(ref FetchCalls);
            if (CustomFetchAsync is not null) return CustomFetchAsync(cityName, lat, lon, ct);
            if (ShouldFail) return Task.FromResult<WeatherSnapshot?>(null);
            return Task.FromResult<WeatherSnapshot?>(new WeatherSnapshot
            {
                CityName = cityName,
                Latitude = lat,
                Longitude = lon,
                TemperatureC = NextTemp,
                ApparentC = NextTemp - 1,
                HumidityPercent = 55,
                WindKmh = 10,
                WeatherCode = 2,
                IsDay = true,
                FetchedAtUtc = clock(),
                Provider = "Fake"
            });
        }

        public Task<CityOption?> AutoLocateAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref AutoLocateCalls);
            return Task.FromResult<CityOption?>(new CityOption("武汉", "湖北", 30.59, 114.31));
        }

        public Task<List<CityOption>> SearchOnlineAsync(string query, CancellationToken ct) =>
            Task.FromResult(new List<CityOption>());
    }
}
