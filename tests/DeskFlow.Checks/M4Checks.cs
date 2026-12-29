using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskFlow.Models;
using DeskFlow.Native;
using DeskFlow.Services;
using DeskFlow.UI;

internal static class M4Checks
{
    internal static void RunAll(Action<bool, string> check)
    {
        RunWallpaperPaletteAndCacheChecks(check);
        RunMediaSessionM4ChecksAsync(check).GetAwaiter().GetResult();
        RunSystemAudioM4ChecksAsync(check).GetAwaiter().GetResult();
        RunMediaPlayerWidgetM4Checks(check);
    }

    private static void RunWallpaperPaletteAndCacheChecks(Action<bool, string> check)
    {
        var mon = new PixelRect(0, 0, 2560, 1600);
        var work = new PixelRect(0, 0, 2560, 1528);
        var clockDip = new DipRect(650, 160, 400, 120);
        var railDip = new DipRect(24, 30, 240, 900);

        WallpaperSamplingContext MakeCtx(DesktopThemeMode mode = DesktopThemeMode.WallpaperAuto,
            WallpaperPositionMode pos = WallpaperPositionMode.Fill, DipRect? customClock = null) =>
            new(mon, work, 1.5, pos, mode, customClock ?? clockDip, railDip);

        // 1. Dark night-blue wallpaper -> dark glass, blue hue preserved, WCAG >= 4.5
        var darkImg = MakeSolidImage(160, 100, Color.FromRgb(18, 42, 92));
        var darkPal = WallpaperPaletteExtractor.Extract(darkImg, MakeCtx(), previousLightGlass: false);
        check(!darkPal.IsLightGlass && darkPal.GlassStart.B > darkPal.GlassStart.R,
            "m4 dark blue wallpaper produces tinted dark glass preserving blue hue");
        check(WallpaperPaletteExtractor.ContrastRatio(darkPal.CardPrimaryInk,
            WallpaperPaletteExtractor.BlendRgb(darkPal.GlassStart, darkPal.GlassEnd, 0.5)) >= 4.5,
            "m4 dark glass primary ink meets WCAG >= 4.5 contrast");

        // 2. Dual-tone blue sky + green jungle photo -> hue histogram preserves chroma (not muddy grey)
        var dualImg = MakeSplitImage(160, 100, top: Color.FromRgb(56, 138, 224), bottom: Color.FromRgb(34, 146, 68));
        var dualPal = WallpaperPaletteExtractor.Extract(dualImg, MakeCtx(), previousLightGlass: false);
        int chromaSpread = Math.Max(dualPal.AccentColor.R, Math.Max(dualPal.AccentColor.G, dualPal.AccentColor.B)) -
                           Math.Min(dualPal.AccentColor.R, Math.Min(dualPal.AccentColor.G, dualPal.AccentColor.B));
        check(chromaSpread >= 45, $"m4 dual-tone photo preserves vibrant accent hue without averaging to grey (spread={chromaSpread})");

        // 3. Bright pastel/snow wallpaper -> auto light glass with dark ink WCAG >= 4.5
        var brightImg = MakeSolidImage(160, 100, Color.FromRgb(226, 236, 246));
        var brightPal = WallpaperPaletteExtractor.Extract(brightImg, MakeCtx(), previousLightGlass: false);
        check(brightPal.IsLightGlass && brightPal.CardPrimaryInk.R < 50 && brightPal.CardAlphaBoost > 0,
            "m4 bright wallpaper switches to frosted light glass with dark ink");
        check(WallpaperPaletteExtractor.ContrastRatio(brightPal.CardPrimaryInk,
            WallpaperPaletteExtractor.BlendRgb(brightPal.GlassStart, brightPal.GlassEnd, 0.5)) >= 4.5,
            "m4 light glass primary ink meets WCAG >= 4.5 contrast");

        // 4. Hysteresis around 0.56..0.64 luminance prevents polarity flapping
        var midBrightImg = MakeSolidImage(160, 100, Color.FromRgb(204, 204, 204)); // relLum ~ 0.604
        var stayDark = WallpaperPaletteExtractor.Extract(midBrightImg, MakeCtx(), previousLightGlass: false);
        var stayLight = WallpaperPaletteExtractor.Extract(midBrightImg, MakeCtx(), previousLightGlass: true);
        check(!stayDark.IsLightGlass && stayLight.IsLightGlass,
            "m4 luminance hysteresis prevents dark/light glass flapping at boundary");

        // 5. Pure white uniform background -> Clock & Rail switch to dark ink; bright noisy clouds keep white ink + strong shadow
        var whiteImg = MakeSolidImage(160, 100, Color.FromRgb(248, 248, 248));
        var whitePal = WallpaperPaletteExtractor.Extract(whiteImg, MakeCtx(), previousLightGlass: false);
        check(whitePal.ClockUseDarkInk && whitePal.RailUseDarkInk,
            "m4 uniform pure-white local region switches clock & rail labels to dark ink");

        var noisyBrightImg = MakeCheckerImage(160, 100, Color.FromRgb(255, 255, 255), Color.FromRgb(120, 170, 225));
        var noisyPal = WallpaperPaletteExtractor.Extract(noisyBrightImg, MakeCtx(), previousLightGlass: false);
        check(!noisyPal.ClockUseDarkInk && noisyPal.ClockShadowOpacity >= 0.70,
            "m4 bright high-variance clouds keep white ink with deepened adaptive shadow");

        // 6. P1-7: Dual-layer cache separation (change position/clock rect -> zero extra decode, updated local sample!)
        var temp = Directory.CreateTempSubdirectory("DeskFlow.M4Wall.");
        try
        {
            string imgPath = Path.Combine(temp.FullName, "split.png");
            SaveSplitPng(imgPath, 320, 200, top: Color.FromRgb(250, 250, 250), bottom: Color.FromRgb(16, 20, 32));
            var fi = new FileInfo(imgPath);
            var fakeSource = new FakeWallpaperSource(new WallpaperSourceInfo(
                WallpaperSourceKind.ImageFile, imgPath, fi.Length, fi.LastWriteTimeUtc.Ticks,
                Colors.Black, Colors.SteelBlue, WallpaperPositionMode.Fill, mon));

            var activeClock = new DipRect(650, 60, 400, 120); // top white half
            var mode = DesktopThemeMode.WallpaperAuto;
            using var themeSvc = new WallpaperThemeService(
                Dispatcher.CurrentDispatcher,
                () => new WallpaperSamplingContext(mon, work, 1.5, fakeSource.Info.Position, mode, activeClock, railDip),
                customSource: fakeSource,
                customThemesDir: Path.Combine(temp.FullName, "missing_dir"),
                enableSystemListeners: false);

            themeSvc.RefreshAsync(forceRequerySource: true).GetAwaiter().GetResult();
            check(themeSvc.DecodeCount == 1 && themeSvc.Current.ClockUseDarkInk,
                "m4 P1-7 top clock over white half detects dark ink on first decode");

            // Move clock to bottom dark half without re-decoding image from disk!
            activeClock = new DipRect(650, 760, 400, 120);
            themeSvc.RefreshAsync(forceRequerySource: false).GetAwaiter().GetResult();
            check(themeSvc.DecodeCount == 1 && !themeSvc.Current.ClockUseDarkInk,
                "m4 P1-7 moving clock resamples in-memory with zero disk re-decode");

            // Switch to NeutralClassic in-memory without re-decoding
            mode = DesktopThemeMode.NeutralClassic;
            themeSvc.RefreshAsync(forceRequerySource: false).GetAwaiter().GetResult();
            check(themeSvc.DecodeCount == 1 && !themeSvc.Current.IsLightGlass &&
                  themeSvc.Current.GlassStart == StagePalette.NeutralDark.GlassStart,
                "m4 P1-7 switching theme mode reuses decoded wallpaper cache");

            // Watcher error recovery falls back safely when themes folder is missing
            using var fallbackSvc = new WallpaperThemeService(
                Dispatcher.CurrentDispatcher,
                () => MakeCtx(),
                customSource: fakeSource,
                customThemesDir: Path.Combine(temp.FullName, "nonexistent_themes"),
                enableSystemListeners: true);
            check(fallbackSvc.UsingFallbackTimer, "m4 P1-7 missing themes dir gracefully activates fallback timer");
        }
        finally { temp.Delete(true); }

        // 7. Live read-only Win32WallpaperSource smoke check
        var liveWall = new Win32WallpaperSource().QueryPrimary(mon);
        check(liveWall.Kind != WallpaperSourceKind.None, $"m4 live Win32WallpaperSource resolved ({liveWall.Kind}, pos={liveWall.Position})");

        // 8. P1-6 zero-opacity alpha helper
        check(TileVisuals.MediaPlayerAlpha(0) == 0.0 && TileVisuals.FavoritesCardAlpha(0) == 0.0 &&
              TileVisuals.CollapsedCategoryAlpha(0) == 0.0 && TileVisuals.ExpandedCategoryAlpha(0) == 0.0,
            "m4 P1-6 all glass alpha helpers strictly return 0.0 at zero boxOpacity");
    }

    private static async Task RunMediaSessionM4ChecksAsync(Action<bool, string> check)
    {
        var fake = new FullFakeMediaBackend();
        using var svc = new MediaSessionService(fake);
        await svc.StartAsync();

        var artBytes = CreateSolidPngBytes(160, 160, Color.FromRgb(40, 120, 210));
        var sessions = new List<MediaSessionDescriptor>
        {
            new("s1", "cloudmusic.exe", "网易云音乐", MediaPlaybackState.Playing, true),
            new("s2", "Spotify.exe", "Spotify", MediaPlaybackState.Paused, false)
        };
        var fullCaps = new MediaPlaybackCapabilities(true, true, true, true, true, true, true, true);

        int artLoads = 0;
        var artDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnArt(MediaSnapshot s) { if (s.AlbumArt is not null) artDone.TrySetResult(); }
        svc.SnapshotChanged += OnArt;

        fake.Push(new RawMediaMetadata(
            "cloudmusic.exe", "稻香", "周杰伦", "魔杰座",
            MediaPlaybackState.Playing, TimeSpan.Zero, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(30), DateTime.UtcNow,
            _ => { artLoads++; return Task.FromResult<byte[]?>(artBytes); },
            HasActiveSession: true, SessionGeneration: 1, ActiveSessionKey: "s1",
            MinSeekTime: TimeSpan.Zero, MaxSeekTime: TimeSpan.FromMinutes(3),
            IsShuffleActive: false, RepeatMode: MediaRepeatMode.None,
            Capabilities: fullCaps, AvailableSessions: sessions, PinnedSessionKey: null));
        await artDone.Task.WaitAsync(TimeSpan.FromSeconds(2));
        svc.SnapshotChanged -= OnArt;

        // P0-3: Same-track fast path MUST update Shuffle, Repeat, Capabilities, Sessions, PinnedSessionKey without refetching art!
        var updatedCaps = fullCaps with { CanShuffle = false };
        fake.Push(new RawMediaMetadata(
            "cloudmusic.exe", "稻香", "周杰伦", "魔杰座",
            MediaPlaybackState.Playing, TimeSpan.Zero, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(45), DateTime.UtcNow,
            _ => { artLoads++; return Task.FromResult<byte[]?>(artBytes); },
            HasActiveSession: true, SessionGeneration: 1, ActiveSessionKey: "s1",
            MinSeekTime: TimeSpan.FromSeconds(5), MaxSeekTime: TimeSpan.FromMinutes(2),
            IsShuffleActive: true, RepeatMode: MediaRepeatMode.Track,
            Capabilities: updatedCaps, AvailableSessions: sessions, PinnedSessionKey: "s1"));
        check(artLoads == 1 && svc.Current.AlbumArt is not null &&
              svc.Current.IsShuffleActive == true && svc.Current.RepeatMode == MediaRepeatMode.Track &&
              !svc.Current.EffectiveCapabilities.CanShuffle && svc.Current.PinnedSessionKey == "s1" &&
              svc.Current.MinSeekTime == TimeSpan.FromSeconds(5) && svc.Current.Sessions.Count == 2,
            "m4 P0-3 same-track update refreshes all dynamic media fields while reusing artwork");

        // P0-2: Stale generation or wrong TrackKey on SeekAsync returns StaleCancelled without calling backend
        string curTrackKey = svc.Current.TrackKey;
        check(await svc.SeekAsync(expectedSessionGen: 99, curTrackKey, TimeSpan.FromSeconds(60)) == MediaCommandStatus.StaleCancelled &&
              await svc.SeekAsync(expectedSessionGen: 1, "wrong|key", TimeSpan.FromSeconds(60)) == MediaCommandStatus.StaleCancelled &&
              fake.SeekCalls == 0,
            "m4 P0-2 stale sessionGen or mismatched TrackKey cancels Seek before backend invocation");

        // Valid Seek clamps strictly within [MinSeekTime=5s, MaxSeekTime=120s]
        check(await svc.SeekAsync(1, curTrackKey, TimeSpan.FromSeconds(170)) == MediaCommandStatus.Succeeded &&
              fake.LastSeekTarget == TimeSpan.FromMinutes(2),
            "m4 Seek clamps requested position strictly inside [MinSeekTime, MaxSeekTime]");

        // P1-5: Pause Rejected -> falls back once to TogglePlayPause when CanTogglePlayPause == true
        fake.PauseResult = MediaCommandStatus.Rejected;
        fake.ToggleResult = MediaCommandStatus.Succeeded;
        check(await svc.TogglePlayPauseAsync() == MediaCommandStatus.Succeeded &&
              fake.PauseCalls == 1 && fake.ToggleCalls == 1 && fake.RefreshCalls == 0,
            "m4 P1-5 explicit Rejected on Pause falls back once to TogglePlayPause");

        // P1-5: Pause TimedOutOrUnknown -> NEVER falls back to TogglePlayPause, calls RefreshSessionAsync instead!
        fake.PauseCalls = fake.ToggleCalls = fake.RefreshCalls = 0;
        fake.PauseResult = MediaCommandStatus.TimedOutOrUnknown;
        check(await svc.TogglePlayPauseAsync() == MediaCommandStatus.TimedOutOrUnknown &&
              fake.PauseCalls == 1 && fake.ToggleCalls == 0 && fake.RefreshCalls == 1,
            "m4 P1-5 TimedOutOrUnknown skips fallback retry and refreshes state instead");

        // Repeat cycle None -> List -> Track -> None & Shuffle capability rejection
        check(MediaSessionService.NextRepeatMode(MediaRepeatMode.None) == MediaRepeatMode.List &&
              MediaSessionService.NextRepeatMode(MediaRepeatMode.List) == MediaRepeatMode.Track &&
              MediaSessionService.NextRepeatMode(MediaRepeatMode.Track) == MediaRepeatMode.None,
            "m4 repeat mode cycles None -> List -> Track -> None");
        check(await svc.ToggleShuffleAsync() == MediaCommandStatus.Rejected && fake.ShuffleCalls == 0,
            "m4 Shuffle rejected cleanly when CanShuffle is false");
        check(await svc.CycleRepeatModeAsync() == MediaCommandStatus.Succeeded && fake.LastRepeatMode == MediaRepeatMode.None,
            "m4 CycleRepeatMode advances Track -> None");

        // P0-3: No active session but paused sessions still exist -> idle snapshot retains AvailableSessions
        fake.Push(new RawMediaMetadata(
            "", "", "", "", MediaPlaybackState.Closed,
            TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, DateTime.UtcNow, null,
            HasActiveSession: false, SessionGeneration: 2, ActiveSessionKey: "",
            AvailableSessions: [sessions[1]]));
        check(!svc.Current.HasSession && svc.Current.Sessions.Count == 1 && svc.Current.Sessions[0].SessionKey == "s2",
            "m4 P0-3 idle snapshot retains available paused sessions for switching");
    }

    private static async Task RunSystemAudioM4ChecksAsync(Action<bool, string> check)
    {
        var fake = new FakeAudioBackend();
        using var svc = new SystemAudioService(fake);
        var init = await svc.StartAsync();
        check(init.IsAvailable && init.DeviceGeneration == 1 && Math.Abs(init.VolumeScalar - 0.5f) < 0.01f,
            "m4 SystemAudioService initializes device snapshot");

        // Simulate hot-plug switch to device generation 2
        fake.Push(new AudioVolumeSnapshot(true, 0.8f, false, DeviceGeneration: 2));
        check(svc.Current.DeviceGeneration == 2 && Math.Abs(svc.Current.VolumeScalar - 0.8f) < 0.01f,
            "m4 P0-1 default audio endpoint hot-switch advances DeviceGeneration");

        // Late notification from superseded generation 1 MUST be discarded!
        fake.Push(new AudioVolumeSnapshot(true, 0.2f, true, DeviceGeneration: 1));
        check(svc.Current.DeviceGeneration == 2 && Math.Abs(svc.Current.VolumeScalar - 0.8f) < 0.01f && !svc.Current.IsMuted,
            "m4 P0-1 late notification from older device generation is discarded");

        // Write targeting superseded generation 1 MUST be rejected!
        check(!await svc.SetVolumeAsync(0.1f, expectedGeneration: 1) && fake.WriteCalls == 0,
            "m4 P0-1 stale-generation volume write rejected before hitting new endpoint");

        check(await svc.SetVolumeAsync(0.45f, expectedGeneration: 2) && fake.WriteCalls == 1 &&
              Math.Abs(fake.LastWrittenVolume - 0.45f) < 0.01f,
            "m4 current-generation volume write succeeds");

        // Live read-only CoreAudioBackend init & clean ordered disposal smoke test (zero mutations!)
        using var liveAudio = new SystemAudioService();
        var liveSnap = await liveAudio.StartAsync();
        check(liveSnap.DeviceGeneration >= 0, $"m4 live CoreAudioBackend init+dispose succeeded (avail={liveSnap.IsAvailable}, vol={liveSnap.VolumeScalar:P0})");
    }

    private static void RunMediaPlayerWidgetM4Checks(Action<bool, string> check)
    {
        using var player = new MediaPlayerWidget(startTimer: false);
        var fullCaps = new MediaPlaybackCapabilities(true, true, true, true, true, true, true, true);
        var snap = new MediaSnapshot(
            HasSession: true,
            SourceAppId: "cloudmusic.exe",
            SourceDisplayName: "网易云音乐",
            Title: "夜曲",
            Artist: "周杰伦",
            AlbumTitle: "十一月的萧邦",
            PlaybackState: MediaPlaybackState.Playing,
            StartTime: TimeSpan.Zero,
            EndTime: TimeSpan.FromMinutes(4),
            Position: TimeSpan.FromMinutes(1),
            LastUpdatedUtc: DateTime.UtcNow,
            AlbumArt: null,
            DominantTint: Color.FromRgb(40, 80, 130),
            SessionGeneration: 3,
            ActiveSessionKey: "s1",
            MinSeekTime: TimeSpan.Zero,
            MaxSeekTime: TimeSpan.FromMinutes(4),
            IsShuffleActive: true,
            RepeatMode: MediaRepeatMode.Track,
            Capabilities: fullCaps,
            AvailableSessions:
            [
                new("s1", "cloudmusic.exe", "网易云音乐", MediaPlaybackState.Playing, true),
                new("s2", "Spotify.exe", "Spotify", MediaPlaybackState.Paused, false)
            ]);

        player.ApplySettings(0.08, true);
        player.UpdateAudio(new AudioVolumeSnapshot(true, 0.6f, false, 1));
        player.RenderSnapshot(snap);

        // 1. P1-8: Four widths (240, 310, 340, 456) x heights: every visible button strictly within bounds & non-overlapping!
        foreach (var (w, h) in new[] { (240.0, 148.0), (310.0, 148.0), (340.0, 148.0), (456.0, 174.0) })
        {
            player.Width = w;
            player.Height = h;
            player.Measure(new Size(w, h));
            player.Arrange(new Rect(0, 0, w, h));
            player.UpdateLayout();

            var buttons = CollectVisibleButtons(player.ControlsBarElement);
            check(buttons.Count >= 4, $"m4 P1-8 width {w} exposes at least 4 core transport/volume buttons ({buttons.Count})");
            var rects = new List<(Button Btn, Rect R)>();
            foreach (var btn in buttons)
            {
                var tl = btn.TranslatePoint(new Point(0, 0), player);
                var br = btn.TranslatePoint(new Point(btn.ActualWidth, btn.ActualHeight), player);
                check(tl.X >= -0.5 && tl.Y >= -0.5 && br.X <= w + 0.5 && br.Y <= h + 0.5 && btn.ActualWidth >= 20,
                    $"m4 P1-8 button '{btn.ToolTip}' fits strictly inside {w}x{h} (rect={tl.X:0},{tl.Y:0}-{br.X:0},{br.Y:0})");
                var r = new Rect(tl, br);
                foreach (var prev in rects)
                    check(!RectOverlap(prev.R, r),
                        $"m4 P1-8 no overlap at {w}x{h}: '{prev.Btn.ToolTip}'({prev.R.Left:0}-{prev.R.Right:0},m={prev.Btn.Margin.Left}) vs '{btn.ToolTip}'({r.Left:0}-{r.Right:0},m={btn.Margin.Left})");
                rects.Add((btn, r));
            }
        }

        // 2. P0-4: Scrubbing state machine (normal commit ignores late LostMouseCapture; track change cancels drag)
        int seekCount = 0;
        long seekGen = -1;
        TimeSpan seekPos = TimeSpan.Zero;
        player.SeekRequested += (gen, _, pos) => { seekCount++; seekGen = gen; seekPos = pos; };

        player.BeginScrubForTest(0.5);
        check(player.CurrentScrubState == MediaPlayerWidget.ScrubState.Dragging, "m4 P0-4 BeginScrub enters Dragging");
        // Same-track tick during drag must NOT cancel drag
        player.RenderSnapshot(snap with { Position = TimeSpan.FromMinutes(1.2) });
        check(player.CurrentScrubState == MediaPlayerWidget.ScrubState.Dragging, "m4 P0-4 same-track snapshot keeps Dragging active");
        player.UpdateScrubForTest(0.75);
        player.CommitScrubForTest();
        player.SimulateLostCaptureForTest(); // Must NOT double-cancel after Committing!
        check(player.CurrentScrubState == MediaPlayerWidget.ScrubState.Idle &&
              seekCount == 1 && seekGen == 3 && Math.Abs(seekPos.TotalMinutes - 3.0) < 0.05,
            "m4 P0-4 CommitScrub submits once cleanly and resists LostMouseCapture");

        // External LostMouseCapture while Dragging cancels cleanly with zero SeekRequested
        player.BeginScrubForTest(0.25);
        player.SimulateLostCaptureForTest();
        check(player.CurrentScrubState == MediaPlayerWidget.ScrubState.Idle && seekCount == 1,
            "m4 P0-4 unexpected LostMouseCapture during Dragging cancels without submitting");

        // Track switch while Dragging cancels immediately
        player.BeginScrubForTest(0.4);
        player.RenderSnapshot(snap with { Title = "晴天" });
        check(player.CurrentScrubState == MediaPlayerWidget.ScrubState.Idle && seekCount == 1,
            "m4 P0-4 track switch during Dragging cancels old drag immediately");

        // 3. Slider MouseLeftButtonDown marks e.Handled = true (blocks EnableStageDrag bubble!)
        var downProgress = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent,
            Source = player.ProgressHitSurface
        };
        player.ProgressHitSurface.RaiseEvent(downProgress);
        check(downProgress.Handled, "m4 progress bar MouseLeftButtonDown sets Handled=true to prevent stage drag");
        player.SimulateLostCaptureForTest();

        var downVol = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = UIElement.MouseLeftButtonDownEvent,
            Source = player.VolumeHitSurface
        };
        player.VolumeHitSurface.RaiseEvent(downVol);
        check(downVol.Handled, "m4 volume slider MouseLeftButtonDown sets Handled=true to prevent stage drag");
    }

    private static List<Button> CollectVisibleButtons(DependencyObject root)
    {
        var result = new List<Button>();
        void Walk(DependencyObject node)
        {
            if (node is UIElement ui && ui.Visibility != Visibility.Visible) return;
            if (node is Button b) { result.Add(b); return; }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(root);
        return result;
    }

    private static bool RectOverlap(Rect a, Rect b) =>
        a.Left < b.Right - 0.5 && a.Right > b.Left + 0.5 &&
        a.Top < b.Bottom - 0.5 && a.Bottom > b.Top + 0.5;

    private static DecodedWallpaperImage MakeSolidImage(int w, int h, Color c)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R; px[i + 3] = 255; }
        return new DecodedWallpaperImage(new WallpaperDecodeKey(WallpaperSourceKind.SolidColor, "", 0, 0, c, c), w, h, w, h, px, c);
    }

    private static DecodedWallpaperImage MakeSplitImage(int w, int h, Color top, Color bottom)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            var c = y < h / 2 ? top : bottom;
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R; px[i + 3] = 255;
            }
        }
        return new DecodedWallpaperImage(new WallpaperDecodeKey(WallpaperSourceKind.ImageFile, "split", 1, 1, Colors.Black, Colors.Black), w, h, w, h, px, Colors.Black);
    }

    private static DecodedWallpaperImage MakeCheckerImage(int w, int h, Color a, Color b)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var c = ((x / 4 + y / 4) % 2 == 0) ? a : b;
            int i = (y * w + x) * 4;
            px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R; px[i + 3] = 255;
        }
        return new DecodedWallpaperImage(new WallpaperDecodeKey(WallpaperSourceKind.ImageFile, "checker", 1, 1, Colors.Black, Colors.Black), w, h, w, h, px, Colors.Black);
    }

    private static void SaveSplitPng(string path, int w, int h, Color top, Color bottom)
    {
        var img = MakeSplitImage(w, h, top, bottom);
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, img.BgraPixels, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static byte[] CreateSolidPngBytes(int w, int h, Color c)
    {
        var img = MakeSolidImage(w, h, c);
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, img.BgraPixels, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private sealed class FakeWallpaperSource(WallpaperSourceInfo info) : IWallpaperSource
    {
        public WallpaperSourceInfo Info = info;
        public WallpaperSourceInfo QueryPrimary(PixelRect primaryMonitorRectPx) => Info;
    }

    private sealed class FullFakeMediaBackend : IMediaSessionBackend
    {
        internal int PlayCalls, PauseCalls, ToggleCalls, PrevCalls, NextCalls, SeekCalls, ShuffleCalls, RepeatCalls, RefreshCalls;
        internal MediaCommandStatus PauseResult = MediaCommandStatus.Succeeded;
        internal MediaCommandStatus ToggleResult = MediaCommandStatus.Succeeded;
        internal TimeSpan LastSeekTarget;
        internal MediaRepeatMode LastRepeatMode;
        public event Action<RawMediaMetadata?>? SessionUpdated;
        public Task<bool> InitializeAsync(CancellationToken ct) => Task.FromResult(true);
        public void Push(RawMediaMetadata? raw) => SessionUpdated?.Invoke(raw);
        public Task<MediaCommandStatus> TryPlayAsync(long gen, CancellationToken ct) { PlayCalls++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TryPauseAsync(long gen, CancellationToken ct) { PauseCalls++; return Task.FromResult(PauseResult); }
        public Task<MediaCommandStatus> TryTogglePlayPauseAsync(long gen, CancellationToken ct) { ToggleCalls++; return Task.FromResult(ToggleResult); }
        public Task<MediaCommandStatus> TrySkipPreviousAsync(long gen, CancellationToken ct) { PrevCalls++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySkipNextAsync(long gen, CancellationToken ct) { NextCalls++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySeekAsync(long gen, string tk, TimeSpan pos, CancellationToken ct) { SeekCalls++; LastSeekTarget = pos; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySetShuffleAsync(long gen, bool enabled, CancellationToken ct) { ShuffleCalls++; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<MediaCommandStatus> TrySetRepeatModeAsync(long gen, MediaRepeatMode mode, CancellationToken ct) { RepeatCalls++; LastRepeatMode = mode; return Task.FromResult(MediaCommandStatus.Succeeded); }
        public Task<bool> SelectSessionAsync(string? key, CancellationToken ct) => Task.FromResult(true);
        public Task RefreshSessionAsync(long gen, CancellationToken ct) { RefreshCalls++; return Task.CompletedTask; }
        public void Dispose() { }
    }

    private sealed class FakeAudioBackend : ISystemAudioBackend
    {
        internal int WriteCalls;
        internal float LastWrittenVolume;
        public event Action<AudioVolumeSnapshot>? VolumeChanged;
        public Task<AudioVolumeSnapshot> InitializeAsync(CancellationToken ct) =>
            Task.FromResult(new AudioVolumeSnapshot(true, 0.5f, false, 1));
        public void Push(AudioVolumeSnapshot snap) => VolumeChanged?.Invoke(snap);
        public Task<bool> SetVolumeAsync(float scalar, long expectedGen, CancellationToken ct) { WriteCalls++; LastWrittenVolume = scalar; return Task.FromResult(true); }
        public Task<bool> SetMuteAsync(bool muted, long expectedGen, CancellationToken ct) { WriteCalls++; return Task.FromResult(true); }
        public void Dispose() { }
    }
}
