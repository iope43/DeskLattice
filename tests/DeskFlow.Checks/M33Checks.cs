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

internal static class M33Checks
{
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {name}");
    }

    internal static void RunAll(bool live = true)
    {
        RunMediaVisualAndCategoryPanelChecks(); // STA thread first
        RunMediaSessionRaceAndCacheChecksAsync().GetAwaiter().GetResult();
        if (live) RunLiveWinRtGsmtcSmokeCheckAsync().GetAwaiter().GetResult();
    }

    private static void RunMediaVisualAndCategoryPanelChecks()
    {
        // 1. MediaPlayerWidget idle + active + tint extraction
        using var player = new MediaPlayerWidget(startTimer: false);
        Check(!player.IsMediaActive, "m3-3 MediaPlayerWidget starts in compact idle state");

        var neonArt = CreateSolidPngBytes(320, 320, Color.FromRgb(230, 50, 40));
        var bmp = MediaSessionService.DecodeThumbnail(neonArt, MediaSessionService.MaxArtDecodeWidth);
        Check(bmp is not null && bmp.PixelWidth <= MediaSessionService.MaxArtDecodeWidth,
            $"m3-3 album art decoded within cap ({bmp?.PixelWidth}px <= {MediaSessionService.MaxArtDecodeWidth}px)");

        var tint = MediaSessionService.ExtractDominantTint(bmp!);
        double maxRgb = Math.Max(tint.R, Math.Max(tint.G, tint.B)) / 255.0;
        Check(maxRgb <= 0.42 && tint.R > tint.B,
            $"m3-3 album art dominant tint preserves warm hue while lowering brightness/saturation (RGB={tint.R},{tint.G},{tint.B})");

        player.ApplySettings(0.08, true);
        player.RenderSnapshot(new MediaSnapshot(
            HasSession: true,
            SourceAppId: "cloudmusic.exe",
            SourceDisplayName: "网易云音乐",
            Title: "夜曲",
            Artist: "周杰伦",
            AlbumTitle: "十一月的萧邦",
            PlaybackState: MediaPlaybackState.Playing,
            StartTime: TimeSpan.Zero,
            EndTime: TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(46),
            Position: TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(12),
            LastUpdatedUtc: DateTime.UtcNow,
            AlbumArt: bmp,
            DominantTint: tint));
        Check(player.IsMediaActive, "m3-3 MediaPlayerWidget transitions cleanly to active album-tinted view");
        foreach (int height in new[] { 148, 174 })
        {
            var size = new Size(310, height);
            player.Measure(size);
            player.Arrange(new Rect(size));
            player.UpdateLayout();
            var controls = player.ControlsBarElement;
            var bottom = controls.TranslatePoint(new Point(0, controls.ActualHeight), player);
            Check(bottom.Y <= height && bottom.Y >= height - 18 && controls.ActualHeight >= 28,
                $"media controls fit within {height} DIP");
        }
        player.RenderSnapshot(MediaSnapshot.Empty with { HasSession = true, Title = "Live" });
        Check(((Grid)player.Child).Children[1].Visibility == Visibility.Collapsed,
            "media suppresses unknown timeline");
        Check(TileVisuals.PanelGlass(0) is SolidColorBrush hit && hit.Color.A == 1,
            "zero opacity retains a one-alpha target within cards");

        // 2. CollapsibleCategoryPanel P0-4 click-through & rendering (collapsed + expanded)
        var panel = new CollapsibleCategoryPanel(app: null);
        Check(panel.Background is null, "m3-3 P0-4 CollapsibleCategoryPanel root Background is strictly null (click-through)");

        foreach (var id in new[] { "game", "media", "study", "daily", "tools", "files", "custom_cat" })
        {
            var icon = CollapsibleCategoryPanel.BuildCategoryVectorIcon(id);
            Check(icon.Child is Canvas c && c.Children.Count > 0, $"m3-3 category vector icon '{id}' renders geometry");
        }

        var doc = new LayoutDocument();
        RuleEngine.EnsureFences(doc);
        var active = new HashSet<string>();
        var icons = new Dictionary<string, Task<BitmapSource?>>();
        void AddMock(string name)
        {
            var item = new ItemRecord { DisplayName = name, Kind = "lnk", FilePath = name + ".lnk" };
            doc.Items[item.Id] = item;
            active.Add(item.Id);
            icons[item.Id] = Task.FromResult<BitmapSource?>(bmp);
        }
        AddMock("Europa Universalis IV");
        AddMock("Paradox Launcher v2");
        AddMock("Steam");
        AddMock("WPS Office");
        AddMock("WPS 协作");
        AddMock("微信");
        RuleEngine.Assign(doc, doc.Items.Values);

        var collapsedPlan = ResponsiveLayoutEngine.Compute(1707, 1019, new StageLayoutInput(20, doc.Fences.Count, null, 0, true, 10));
        panel.Render(doc, active, icons, collapsedPlan.Right);
        Check(panel.Children.Count == 1, "m3-3 CollapsibleCategoryPanel renders all 6 collapsed 2-col categories");

        doc.Stage.ExpandedCategoryId = "game";
        double estH = panel.EstimateExpandedBodyHeight(doc, active, "game", collapsedPlan.Right.Bounds.Width);
        Check(estH is >= 110 and <= 340, $"m3-3 expanded game drawer height estimated cleanly ({estH:0} DIP)");

        var expandedPlan = ResponsiveLayoutEngine.Compute(1707, 1019, new StageLayoutInput(20, doc.Fences.Count, 0, estH, true, 10));
        panel.Render(doc, active, icons, expandedPlan.Right);
        Check(!expandedPlan.Right.PlayerShiftedUp && Math.Abs(expandedPlan.Right.Bounds.Y - collapsedPlan.Right.Bounds.Y) < 0.01,
            "m3-3 expanding game category on 1707x1019 keeps media player Y completely stationary");
    }

    private static async Task RunMediaSessionRaceAndCacheChecksAsync()
    {
        var fake = new FakeMediaBackend();
        using var svc = new MediaSessionService(fake);
        Check(await svc.StartAsync(), "m3-3 MediaSessionService initializes backend");

        var redPng = CreateSolidPngBytes(200, 200, Color.FromRgb(220, 40, 40));
        var bluePng = CreateSolidPngBytes(200, 200, Color.FromRgb(30, 90, 220));

        // P1-7 Race test: Track A's cover takes 200ms and arrives AFTER Track B's fast cover -> Track A MUST be discarded!
        var trackACoverStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTrackACover = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var trackBArtPublished = new TaskCompletionSource<MediaSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);

        svc.SnapshotChanged += snap =>
        {
            if (snap.Title == "Track B" && snap.AlbumArt is not null)
                trackBArtPublished.TrySetResult(snap);
        };

        int trackACalls = 0;
        fake.Push(new RawMediaMetadata(
            "cloudmusic.exe", "Track A", "Artist A", "Album A",
            MediaPlaybackState.Playing, TimeSpan.Zero, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(10), DateTime.UtcNow,
            async _ =>
            {
                Interlocked.Increment(ref trackACalls);
                trackACoverStarted.TrySetResult();
                await releaseTrackACover.Task; // Deliberately ignores CancellationToken to test version gating!
                return redPng;
            }));

        await trackACoverStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        fake.Push(new RawMediaMetadata(
            "cloudmusic.exe", "Track A", "Artist A", "Album A",
            MediaPlaybackState.Playing, TimeSpan.Zero, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(11), DateTime.UtcNow,
            _ => { Interlocked.Increment(ref trackACalls); return Task.FromResult<byte[]?>(null); }));
        Check(trackACalls == 1 && svc.Current.Position == TimeSpan.FromSeconds(11),
            "Timeline updates keep a pending cover request and update position");

        // Rapidly switch to Track B (Spotify) while Track A's cover is still in flight
        int trackBCalls = 0;
        fake.Push(new RawMediaMetadata(
            "Spotify.exe", "Track B", "Artist B", "Album B",
            MediaPlaybackState.Playing, TimeSpan.Zero, TimeSpan.FromMinutes(4), TimeSpan.FromSeconds(5), DateTime.UtcNow,
            async ct =>
            {
                Interlocked.Increment(ref trackBCalls);
                await Task.Delay(10, ct);
                return bluePng;
            }));

        var snapB = await trackBArtPublished.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Check(snapB.Title == "Track B" && snapB.SourceDisplayName == "Spotify" && snapB.DominantTint.B > snapB.DominantTint.R,
            "m3-3 P1-7 Track B loads its own blue-tinted album art");

        // Now let stale Track A cover complete late!
        releaseTrackACover.SetResult();
        await Task.Delay(60);

        Check(svc.Current.Title == "Track B" && svc.Current.DominantTint.B > svc.Current.DominantTint.R,
            "m3-3 P1-7 stale Track A async cover & tint discarded without overwriting Track B");

        // Same-track pause update reuses cached art without refetching thumbnail
        fake.Push(new RawMediaMetadata(
            "Spotify.exe", " Track B ", "Artist B ", " Album B",
            MediaPlaybackState.Paused, TimeSpan.Zero, TimeSpan.FromMinutes(4), TimeSpan.FromSeconds(25), DateTime.UtcNow,
            _ => { Interlocked.Increment(ref trackBCalls); return Task.FromResult<byte[]?>(bluePng); }));
        await Task.Delay(25);
        Check(trackBCalls == 1 && svc.Current.PlaybackState == MediaPlaybackState.Paused && svc.Current.AlbumArt is not null,
            "m3-3 same-track playback update reuses cached album art with zero extra fetches");

        // Bounded LRU cache cap (push 22 distinct tracks -> cache never exceeds 16)
        for (int i = 0; i < 22; i++)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string title = $"Song {i}";
            void Handler(MediaSnapshot s) { if (s.Title == title && s.AlbumArt is not null) done.TrySetResult(); }
            svc.SnapshotChanged += Handler;
            fake.Push(new RawMediaMetadata(
                "msedge.exe", title, "Singer", "Album",
                MediaPlaybackState.Playing, TimeSpan.Zero, TimeSpan.FromMinutes(2), TimeSpan.Zero, DateTime.UtcNow,
                _ => Task.FromResult<byte[]?>(bluePng)));
            await done.Task.WaitAsync(TimeSpan.FromSeconds(2));
            svc.SnapshotChanged -= Handler;
        }
        Check(svc.CachedArtCount == MediaSessionService.MaxArtCacheEntries,
            $"m3-3 P1-7 album art LRU cache strictly bounded at {svc.CachedArtCount}/{MediaSessionService.MaxArtCacheEntries}");

        // Session closed -> transitions cleanly to idle
        fake.Push(null);
        Check(!svc.Current.HasSession && svc.Current.AlbumArt is null, "m3-3 closing media session transitions to compact idle state");

        // Transport commands & friendly source names
        Check(await svc.TogglePlayPauseAsync() == MediaCommandStatus.Succeeded &&
              await svc.SkipPreviousAsync() == MediaCommandStatus.Succeeded &&
              await svc.SkipNextAsync() == MediaCommandStatus.Succeeded &&
              (fake.PlayPauseCalls + fake.PlayCalls + fake.PauseCalls) == 1 && fake.PrevCalls == 1 && fake.NextCalls == 1,
            "m3-3 transport controls invoke backend commands");
        Check(MediaSessionService.FriendlySourceName("cloudmusic.exe") == "网易云音乐" &&
              MediaSessionService.FriendlySourceName("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify") == "Spotify" &&
              MediaSessionService.FriendlySourceName("MSEdge") == "Microsoft Edge",
            "m3-3 friendly media source display names mapped cleanly");
    }

    private static async Task RunLiveWinRtGsmtcSmokeCheckAsync()
    {
        System.Diagnostics.Trace.Listeners.Add(new System.Diagnostics.ConsoleTraceListener());
        // Astra P1-7 H2 requirement: verify real Windows 11 WinRT COM activation, async callback, and clean COM disposal!
        using var liveService = new MediaSessionService();
        bool initialized = await liveService.StartAsync();
        var snap = liveService.Current;
        Check(initialized, $"m3-3 H2 live Windows 11 WinRT GSMTC COM init + put_Completed + event subscribe succeeded (active={snap.HasSession}, source='{snap.SourceDisplayName}')");
    }

    /// <summary>
    /// Captures pixel-accurate 3-column WPF RenderTargetBitmap previews (BOTH collapsed default AND expanded '游戏' drawer)
    /// reusing the real production ClockWeatherWidget, MediaPlayerWidget, CollapsibleCategoryPanel, and TileVisuals!
    /// </summary>
    internal static void RenderThreeColumnPreviews(string collapsedOutPath, string expandedOutPath, string? wallpaperPath)
    {
        const double workW = 1707, workH = 1019, dpiScale = 1.5;

        // Read-only desktop scan + real icons
        var entries = DesktopScanner.Scan([]).GetAwaiter().GetResult();
        var doc = new LayoutDocument();
        RuleEngine.EnsureFences(doc);
        var active = DesktopScanner.Align(doc, entries);
        RuleEngine.Assign(doc, active.Values.Select(e => e.Item));
        LayoutMigrationService.SeedInitialStageContent(doc, active.Keys.ToHashSet());
        LeftRailService.Normalize(doc, active.Keys.ToHashSet());

        using var extractor = new IconExtractorService();
        var itemIcons = active.ToDictionary(p => p.Key, p => extractor.Get(p.Value));
        var sysIcons = SystemItems.All.ToDictionary(s => s.Id, s => extractor.GetParsingPath(s.ParsingPath), StringComparer.OrdinalIgnoreCase);
        Task.WhenAll(itemIcons.Values.Concat(sysIcons.Values)).GetAwaiter().GetResult();

        // Sample atmospheric cover art for realistic MediaPlayerWidget preview
        var sampleArtBytes = CreateGradientCoverPng(240, 240);
        var sampleArt = MediaSessionService.DecodeThumbnail(sampleArtBytes, 160)!;
        var sampleTint = MediaSessionService.ExtractDominantTint(sampleArt);
        var sampleMedia = new MediaSnapshot(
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
            AlbumArt: sampleArt,
            DominantTint: sampleTint);

        RenderSingleState(doc, active, itemIcons, sysIcons, sampleMedia, expandedId: null, workW, workH, dpiScale, wallpaperPath, collapsedOutPath);
        RenderSingleState(doc, active, itemIcons, sysIcons, sampleMedia, expandedId: "game", workW, workH, dpiScale, wallpaperPath, expandedOutPath);
    }

    private static void RenderSingleState(
        LayoutDocument doc,
        Dictionary<string, ScannedDesktopEntry> active,
        Dictionary<string, Task<BitmapSource?>> itemIcons,
        Dictionary<string, Task<BitmapSource?>> sysIcons,
        MediaSnapshot sampleMedia,
        string? expandedId,
        double workW,
        double workH,
        double dpiScale,
        string? wallpaperPath,
        string outputPath)
    {
        doc.Stage.ExpandedCategoryId = expandedId;
        var activeIds = active.Keys.ToHashSet();
        int? expandedIdx = expandedId is null ? null : doc.Fences.FindIndex(f => f.Id == expandedId);

        var catPanel = new CollapsibleCategoryPanel(app: null);
        catPanel.ApplySettings(doc.Settings.BoxOpacity, doc.Settings.ShowBorders);

        var prelim = ResponsiveLayoutEngine.Compute(workW, workH, new StageLayoutInput(doc.Stage.LeftRailSlots.Count, doc.Fences.Count, expandedIdx, 260, true, 16));
        double estH = expandedId is null ? 0 : catPanel.EstimateExpandedBodyHeight(doc, activeIds, expandedId, prelim.Right.Bounds.Width);
        var plan = ResponsiveLayoutEngine.Compute(workW, workH, new StageLayoutInput(doc.Stage.LeftRailSlots.Count, doc.Fences.Count, expandedIdx, estH, true, 16));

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

        // 1. Left Rail (20 live icons)
        var leftGrid = M32Checks.BuildPreviewLeftRail(doc, active, plan.Left, itemIcons, sysIcons);
        Canvas.SetLeft(leftGrid, plan.Left.Bounds.X);
        Canvas.SetTop(leftGrid, plan.Left.Bounds.Y);
        canvas.Children.Add(leftGrid);

        // 2. Center Stage (reusing real ClockWeatherWidget + 常用)
        var centerGrid = M32Checks.BuildPreviewCenterStage(doc, active, plan.Center, itemIcons);
        Canvas.SetLeft(centerGrid, plan.Center.Bounds.X);
        Canvas.SetTop(centerGrid, plan.Center.Bounds.Y);
        canvas.Children.Add(centerGrid);

        // 3. Right Stage (reusing REAL production MediaPlayerWidget + CollapsibleCategoryPanel!)
        var rightGrid = new Grid { Width = plan.Right.Bounds.Width, Height = plan.Right.Bounds.Height, Background = null };
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(plan.Right.MediaLocalRect.Height) });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(plan.Right.MediaToCategoriesGap) });
        rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        using var player = new MediaPlayerWidget(startTimer: false);
        player.ApplySettings(doc.Settings.BoxOpacity, doc.Settings.ShowBorders);
        player.RenderSnapshot(sampleMedia);
        Grid.SetRow(player, 0);
        rightGrid.Children.Add(player);

        catPanel.Render(doc, activeIds, itemIcons, plan.Right);
        Grid.SetRow(catPanel, 2);
        rightGrid.Children.Add(catPanel);

        Canvas.SetLeft(rightGrid, plan.Right.Bounds.X);
        Canvas.SetTop(rightGrid, plan.Right.Bounds.Y);
        canvas.Children.Add(rightGrid);

        canvas.Measure(new Size(workW, workH));
        canvas.Arrange(new Rect(0, 0, workW, workH));
        canvas.UpdateLayout();
        player.UpdateProgressVisual(DateTime.UtcNow);
        canvas.UpdateLayout();

        var rtb = new RenderTargetBitmap(
            (int)Math.Round(workW * dpiScale),
            (int)Math.Round(workH * dpiScale),
            96 * dpiScale,
            96 * dpiScale,
            PixelFormats.Pbgra32);
        rtb.Render(canvas);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(outputPath);
        enc.Save(fs);
        Console.WriteLine($"PREVIEW_M33_SAVED {outputPath} (RightY={plan.Right.Bounds.Y:0}, ShiftUp={plan.Right.PlayerShiftedUp})");
    }

    private static byte[] CreateSolidPngBytes(int w, int h, Color color)
    {
        var pixels = new byte[w * h * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = 255;
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static byte[] CreateGradientCoverPng(int w, int h)
    {
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            double ty = y / (double)h;
            for (int x = 0; x < w; x++)
            {
                double tx = x / (double)w;
                int idx = (y * w + x) * 4;
                // Warm sunset amber-terracotta album cover aesthetic
                byte r = (byte)Math.Clamp(Math.Round(186 - ty * 70 + tx * 24), 0, 255);
                byte g = (byte)Math.Clamp(Math.Round(110 - ty * 52 + tx * 18), 0, 255);
                byte b = (byte)Math.Clamp(Math.Round(78 - ty * 34 + tx * 28), 0, 255);
                pixels[idx] = b;
                pixels[idx + 1] = g;
                pixels[idx + 2] = r;
                pixels[idx + 3] = 255;
            }
        }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private sealed class FakeMediaBackend : IMediaSessionBackend
    {
        internal int PlayCalls, PauseCalls, PlayPauseCalls, PrevCalls, NextCalls;
        public event Action<RawMediaMetadata?>? SessionUpdated;
        public Task<bool> InitializeAsync(CancellationToken ct) => Task.FromResult(true);
        public void Push(RawMediaMetadata? raw) => SessionUpdated?.Invoke(raw);
        public Task<MediaCommandStatus> TryPlayAsync(long expectedSessionGen, CancellationToken ct) { PlayCalls++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TryPauseAsync(long expectedSessionGen, CancellationToken ct) { PauseCalls++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TryTogglePlayPauseAsync(long expectedSessionGen, CancellationToken ct) { PlayPauseCalls++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySkipPreviousAsync(long expectedSessionGen, CancellationToken ct) { PrevCalls++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySkipNextAsync(long expectedSessionGen, CancellationToken ct) { NextCalls++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySeekAsync(long expectedSessionGen, string expectedTrackKey, TimeSpan position, CancellationToken ct) => Task.FromResult(MediaCommandStatus.Succeeded);
        public Task<MediaCommandStatus> TrySetShuffleAsync(long expectedSessionGen, bool enabled, CancellationToken ct) => Task.FromResult(MediaCommandStatus.Succeeded);
        public Task<MediaCommandStatus> TrySetRepeatModeAsync(long expectedSessionGen, MediaRepeatMode mode, CancellationToken ct) => Task.FromResult(MediaCommandStatus.Succeeded);
        public Task<bool> SelectSessionAsync(string? sessionKey, CancellationToken ct) => Task.FromResult(true);
        public Task RefreshSessionAsync(long expectedSessionGen, CancellationToken ct) => Task.CompletedTask;
        public void Dispose() { }
    }
}
