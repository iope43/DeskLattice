using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskFlow.Native;
using DeskFlow.Services;
using DeskFlow.UI;

namespace DeskFlow;

public partial class App : Application, IDesktopOverlaySurface
{
    private readonly List<FenceWindow> windows = [];
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Mutex? instance;
    private EventWaitHandle? showSettings;
    private RegisteredWaitHandle? settingsWait;

    private static void StartupLog(string message)
    {
        try
        {
            Directory.CreateDirectory(LayoutStore.Root);
            var file = Path.Combine(LayoutStore.Root, "startup.log");
            if (new FileInfo(file) is { Exists: true, Length: > 131072 })
                File.Move(file, file + ".old", true);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Environment.ProcessId}] {message}\n");
        }
        catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
    }
    private LayoutDocument layout = null!;
    private IconExtractorService extractor = null!;
    private StartupMetrics? startupMetrics;
    private WeatherService? weather;
    private MediaSessionService? media;
    private SystemAudioService? systemAudio;
    private ShortcutRailWindow? railWindow;
    private CenterStageWindow? centerWindow;
    private RightStageWindow? rightWindow;
    private MediaStageWindow? mediaWindow;
    private StageLayoutPlan? lastStagePlan;
    private bool lastMediaActive;
    private DesktopSessionCoordinator? coordinator;
    private TrayHost? tray;
    private Task<bool>? activeScanTask;
    private bool running, scanned, pending, overlayShown, exiting, cleanExitDone, backgroundStarted, firstPaintLogged;
    private DesktopWatcher? watcher;
    private HotkeyService? hotkey;

    internal LayoutDocument Document => layout;
    internal LayoutEditor Editor => new(layout);
    internal StartupMetrics? Metrics => startupMetrics;
    internal Dictionary<string, ScannedDesktopEntry> Active { get; private set; } = [];
    internal Dictionary<string, Task<System.Windows.Media.Imaging.BitmapSource?>> Images { get; private set; } = [];
    internal Dictionary<string, Task<System.Windows.Media.Imaging.BitmapSource?>> SystemIcons { get; private set; } = [];
    internal WeatherService? Weather => weather;
    internal string? KeyFailure => hotkey?.Failure;
    internal SessionPhase SessionPhase => coordinator?.Phase ?? SessionPhase.Bootstrapping;
    internal bool IsTakeoverActive => coordinator?.Phase is SessionPhase.ActiveManaged or SessionPhase.RecoveryPending;
    internal void Warn(string text) => tray?.Notify(text);
    internal Settings Options => layout.Settings;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length > 0)
        {
            // Read-only preflight. No tray, startup migration, desktop changes or media commands.
            if (e.Args is ["--check-integrity"]) { Shutdown(ProcessIntegrity.CanManageDesktop() ? 0 : 5); return; }
            if (e.Args is ["--check-media"])
            {
                int result = 3;
                try
                {
                    using var service = new MediaSessionService();
                    if (await service.StartAsync().WaitAsync(TimeSpan.FromSeconds(10)))
                        result = service.Current.HasSession ? 0 : 4;
                }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
                Shutdown(result);
                return;
            }
            // CLI modes (--restore-native / --watchdog) never touch StartupService registry entries.
            int code = e.Args switch
            {
                ["--restore-native"] => NativeDesktopIconController.ExternalRestoreCommand() ? 0 : 1,
                ["--watchdog", var arg] when int.TryParse(arg, out var pid) && pid > 0 =>
                    NativeDesktopIconController.Watch(pid, 0),
                ["--watchdog", var arg, var ticksArg] when int.TryParse(arg, out var pid) && pid > 0 &&
                    long.TryParse(ticksArg, out var startTicks) =>
                    NativeDesktopIconController.Watch(pid, startTicks),
                _ => 2
            };
            Shutdown(code);
            return;
        }

        try
        {
            I18n.Initialize(null);
            if (!ProcessIntegrity.CanManageDesktop())
            {
                MessageBox.Show(I18n.T("dialog.low_integrity"), I18n.T("app.title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(5);
                return;
            }
            startupMetrics = new StartupMetrics();
            StartupLog("Starting");
            showSettings = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DeskFlow.OpenSettings");
            instance = new Mutex(false, @"Local\DeskFlow.Main", out bool created);
            if (!created)
            {
                StartupLog("Already running; requesting settings");
                showSettings.Set();
                Shutdown();
                return;
            }
            AppDomain.CurrentDomain.UnhandledException += (_, err) => StartupLog(err.ExceptionObject.ToString() ?? "Unhandled error");
            // P1-5: Only migrates an already-enabled known DeskFlow path when running as an eligible Release build.
            StartupService.ReconcileExistingEntry();

            layout = LayoutStore.Load();
            I18n.Initialize(layout.Settings.UiLanguage);
            if (layout.Stage.Sidebar is null) SwapStage(true);
            if (RuleEngine.EnsureFences(layout)) MonitorLayoutService.Reset(layout.Fences);
            SurfaceKit.SyncMenuResources();
            RestoreCachedStagePalette();
            startupMetrics.Mark("config");

            extractor = new();
            RefreshSystemIcons();
            saveTimer.Tick += (_, _) => Save();
            tray = new(this);
            startupMetrics.Mark("tray");
            running = true;
            settingsWait = ThreadPool.RegisterWaitForSingleObject(showSettings, (_, _) =>
                OnUi(() => { if (running && !exiting) OpenSettings(); }), null, Timeout.Infinite, false);

            // Start desktop scan immediately on background thread so it overlaps with window setup & shell baseline checks.
            // Strict P0 gate still holds: PrepareOverlayAsync awaits this exact scan and blocks takeover if it fails.
            var initialScan = RescanAsync();

            if (Options.WorkspaceMode == WorkspaceMode.ClassicFences)
                EnsureClassicFenceWindows();

            railWindow = new ShortcutRailWindow(this, Fallback);
            centerWindow = new CenterStageWindow(this, Fallback);
            rightWindow = new RightStageWindow(this, Fallback);
            mediaWindow = new MediaStageWindow(this, Fallback);
            startupMetrics.Mark("windows");

            SystemEvents.DisplaySettingsChanged += ScreensChanged;
            hotkey = new HotkeyService(ShowSearch);
            if (!hotkey.Register(Options.SpotlightHotkey))
                Warn(I18n.F("err.hotkey_fallback", hotkey.Failure));

            var bridge = new Win32DesktopBridge(Dispatcher);
            coordinator = new DesktopSessionCoordinator(bridge, this);
            await coordinator.StartAsync(Options.HideNativeDesktopIcons);
            StartDeferredBackgroundServices();
            if (layout.PreviewPending && await initialScan && running && !exiting && !overlayShown)
                PreviewCategories();
            else if (running && !exiting && !overlayShown && coordinator?.Phase == SessionPhase.FallbackNative)
                OpenSettings();
        }
        catch (Exception ex)
        {
            StartupLog(ex.ToString());
            MessageBox.Show(ex.Message, "DeskLattice", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void EnsureClassicFenceWindows()
    {
        if (windows.Count == layout.Fences.Count && windows.All(w => !w.IsClosed)) return;
        foreach (var w in windows) w.Stop();
        windows.Clear();
        foreach (var fence in layout.Fences)
            windows.Add(new FenceWindow(layout, fence, QueueSave, Fallback));
    }

    private void StartDeferredBackgroundServices()
    {
        if (backgroundStarted || !running || exiting) return;
        backgroundStarted = true;

        watcher = new DesktopWatcher(() => RescanAsync(), Warn);

        // Batch 1: Wallpaper theme refresh right after first screen is visible (cached palette already prevented flash)
        StartWallpaperTheme();
        if (wallpaperTheme is not null)
        {
            _ = wallpaperTheme.RefreshAsync(forceRequerySource: true).ContinueWith(_ =>
                startupMetrics?.Mark("bgWallpaper"), TaskScheduler.Default);
        }

        // Batch 2: Weather, Media, System Audio asynchronously off the critical takeover path
        weather = new WeatherService();
        weather.StateChanged += (state, snap) => OnUi(() =>
        {
            centerWindow?.UpdateWeather(snap, state);
            tray?.Refresh();
        });
        weather.AutoLocated += city => OnUi(() =>
        {
            if (!running || !layout.Stage.Weather.AutoLocate) return;
            layout.Stage.Weather.WindowsLocation = true;
            layout.Stage.Weather.LastAutoCityName = city.Name;
            layout.Stage.Weather.LastAutoLatitude = city.Latitude;
            layout.Stage.Weather.LastAutoLongitude = city.Longitude;
            QueueSave();
        });
        _ = weather.ApplyConfigAsync(layout.Stage.Weather).ContinueWith(_ =>
            startupMetrics?.Mark("bgWeather"), TaskScheduler.Default);

        media = new MediaSessionService();
        media.SnapshotChanged += _ => OnUi(() => OnMediaSnapshotChanged(media?.Current ?? MediaSnapshot.Empty));
        _ = media.StartAsync().ContinueWith(_ =>
            startupMetrics?.Mark("bgMedia"), TaskScheduler.Default);

        systemAudio = new SystemAudioService();
        systemAudio.VolumeChanged += snap => OnUi(() => mediaWindow?.UpdateAudio(snap));
        _ = systemAudio.StartAsync().ContinueWith(_ =>
            startupMetrics?.Mark("bgAudio"), TaskScheduler.Default);
    }

    internal Task Rescan() => RescanAsync();

    internal Task<bool> RescanAsync()
    {
        if (!running) return Task.FromResult(false);
        if (activeScanTask is not null)
        {
            pending = true;
            return activeScanTask;
        }
        activeScanTask = RunRescanLoopAsync();
        return activeScanTask;
    }

    private async Task<bool> RunRescanLoopAsync()
    {
        bool lastSucceeded = false;
        try
        {
            do
            {
                pending = false;
                lastSucceeded = await ExecuteSingleScanAsync();
            }
            while (pending && running);
            return lastSucceeded;
        }
        finally
        {
            activeScanTask = null;
        }
    }

    private async Task<bool> ExecuteSingleScanAsync()
    {
        if (!running) return false;
        try
        {
            bool isInitialScan = !scanned;
            var priorByPath = new Dictionary<string, ItemRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in layout.Items.Values)
            {
                if (!string.IsNullOrEmpty(item.FilePath))
                    priorByPath[item.FilePath] = item;
            }
            DesktopScanStats? stats = null;
            var entries = await DesktopScanner.Scan(
                layout.Items.Values.Where(i => i.IsExternal).ToArray(),
                priorByPath,
                s => stats = s);
            if (!running) return false;
            entries.RemoveAll(e => e.Item.IsExternal && !layout.Items.ContainsKey(e.Item.Id));
            var known = layout.Items.Keys.ToHashSet();
            var active = DesktopScanner.Align(layout, entries);
            var existingFences = layout.Fences.ToHashSet();
            RuleEngine.Assign(layout, active.Values.Select(e => e.Item));
            if (layout.SmartGrouping)
            {
                if (layout.PreviewPending && known.Count == 0) MonitorLayoutService.Reset(layout.Fences);
                else foreach (var addedFence in layout.Fences.Where(f => !existingFences.Contains(f)))
                    MonitorLayoutService.FindSpace(addedFence, layout.Fences);
                if (Options.WorkspaceMode == WorkspaceMode.ClassicFences && !existingFences.SetEquals(layout.Fences))
                {
                    EnsureClassicFenceWindows();
                    if (overlayShown) ShowActiveModeOverlay();
                }
            }
            LayoutMigrationService.SeedInitialStageContent(layout, active.Keys.ToHashSet());
            LeftRailService.Normalize(layout, active.Keys.ToHashSet());

            // Prioritize first-screen visible items (left rail + favorites) so they resolve before hidden categories
            var firstScreenIds = CollectFirstScreenItemIds(active.Keys.ToHashSet());
            var nextImages = new Dictionary<string, Task<System.Windows.Media.Imaging.BitmapSource?>>(active.Count);
            foreach (var p in active.OrderByDescending(kv => firstScreenIds.Contains(kv.Key)))
            {
                Task<System.Windows.Media.Imaging.BitmapSource?>? previous = null;
                bool reuse = Active.TryGetValue(p.Key, out var old) &&
                    old.Item.FilePath == p.Value.Item.FilePath &&
                    old.LastWriteTicks == p.Value.LastWriteTicks &&
                    Images.TryGetValue(p.Key, out previous);
                nextImages[p.Key] = reuse && previous is not null ? previous : extractor.Get(p.Value, highPriority: firstScreenIds.Contains(p.Key));
            }
            Images = nextImages;
            RefreshSystemIcons();
            Active = active;
            var added = active.Keys.Where(id => !known.Contains(id) && !layout.Items[id].IsExternal).ToList();
            layout.Inbox.RemoveAll(id => !active.ContainsKey(id));
            if (scanned || known.Count > 0) layout.Inbox.AddRange(added);
            scanned = true;
            if (isInitialScan && stats is not null)
                startupMetrics?.Mark("scan", $"items={stats.TotalItems},reused={stats.CacheReused},lnk={stats.ShortcutsResolved},worker={stats.WorkerMs:0.0}ms");

            // On initial pre-takeover scan, skip premature double-rendering; ShowActiveModeOverlay renders once on show.
            if (overlayShown)
                RefreshItems();
            else
                QueueSave();

            if (Options.ShowInbox && added.Count > 0 && layout.Inbox.Count > 0) OpenInbox(true);
            return true;
        }
        catch (Exception ex)
        {
            StartupLog(ex.ToString());
            if (running) tray?.Notify(I18n.F("err.scan_failed", ex.Message));
            return false;
        }
    }

    private HashSet<string> CollectFirstScreenItemIds(ISet<string> activeIds)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in layout.Stage.LeftRailSlots)
            if (string.Equals(slot.Kind, "item", StringComparison.OrdinalIgnoreCase) && activeIds.Contains(slot.TargetId))
                ids.Add(slot.TargetId);
        foreach (var fav in FavoritesService.ResolveLive(layout, activeIds))
        {
            if (activeIds.Contains(fav.PrimaryItemId)) ids.Add(fav.PrimaryItemId);
            foreach (var m in fav.LiveMemberIds) if (activeIds.Contains(m)) ids.Add(m);
        }
        return ids;
    }

    internal async void SetNative(bool hide)
    {
        if (coordinator is null || !running || exiting) return;
        bool ok = await coordinator.SetTakeoverEnabledAsync(hide);
        if (!running) return;
        if (ok)
        {
            Options.HideNativeDesktopIcons = hide;
            Save();
        }
        tray?.Refresh();
    }

    /// <summary>
    /// P0-3: Bounded asynchronous exit flow.
    /// Restores native desktop icons off the UI thread BEFORE closing overlay windows;
    /// if restore fails, keeps overlay visible and asks user before forcing watchdog-backed exit.
    /// </summary>
    internal async Task RequestExitAsync()
    {
        if (!running || exiting) return;
        exiting = true;
        bool wasActive = IsTakeoverActive;
        try
        {
            bool restoredCleanly = coordinator is null ||
                await coordinator.ShutdownAsync(Options.RestoreNativeOnExit);

            if (!restoredCleanly)
            {
                var choice = MessageBox.Show(
                    I18n.T("dialog.exit_restore_pending"),
                    I18n.T("app.title"),
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning,
                    MessageBoxResult.Cancel);

                if (choice != MessageBoxResult.OK)
                {
                    exiting = false;
                    if (coordinator is not null)
                        await coordinator.CancelExitAndResumeAsync(resumeTakeover: wasActive);
                    return;
                }
                coordinator?.ForceTeardownForWatchdog();
            }

            cleanExitDone = true;
            Shutdown();
        }
        catch
        {
            exiting = false;
        }
    }

    internal void OpenSettings() => tray?.Open();

    internal void SetMode(bool desktop)
    {
        Options.HostMode = desktop ? HostMode.DesktopZOrder : HostMode.NormalNonTopmost;
        Apply();
    }

    private void Fallback()
    {
        if (!running || Options.HostMode != HostMode.DesktopZOrder) return;
        if (Environment.TickCount64 - lastLayerWarning < 60000) return;
        lastLayerWarning = Environment.TickCount64;
        StartupLog("Desktop layer adjustment delayed. Will retry on the next shell event.");
        tray?.Notify(I18n.T("err.layer_delayed"));
    }

    internal void SetUiLanguage(string? code)
    {
        string? normalized = I18n.NormalizeExactCode(code);
        Options.UiLanguage = normalized;
        I18n.SetLanguage(normalized);
        ApplyLanguageLive();
        QueueSave();
    }

    internal void ApplyLanguageLive()
    {
        if (!running) return;
        spotlight?.Close();
        inbox?.Close();
        audit?.Close();
        profiles?.Close();
        foreach (var w in windows) w.RenderItems(Images);
        if (Options.WorkspaceMode == WorkspaceMode.ThreeColumnStage)
        {
            LayoutAndRenderStage(rerenderContent: true);
            centerWindow?.ApplyLanguage();
            rightWindow?.ApplyLanguage();
            mediaWindow?.ApplyLanguage();
            railWindow?.ApplyLanguage();
        }
        tray?.RebuildForLanguage();
    }

    internal void OpenTranslationSettings()
    {
        var dlg = new TranslationConfigWindow();
        if (dlg.ShowDialog() == true && dlg.Changed)
            mediaWindow?.ReloadTranslationConfig(retrigger: dlg.ActivatedNow);
    }

    internal void OpenLyricsSourcesSettings()
    {
        var dlg = new LyricsManagerWindow(media?.Current ?? MediaSnapshot.Empty, "");
        if (dlg.ShowDialog() == true && (dlg.SettingsChanged || dlg.SelectedManualMatch is not null))
            mediaWindow?.ReloadTranslationConfig(retrigger: true);
    }

    internal void OpenTranslationCacheSettings()
    {
        var dlg = new TranslationCacheWindow();
        dlg.ShowDialog();
        if (dlg.Changed)
            mediaWindow?.ReloadTranslationConfig(retrigger: true);
    }

    private long lastLayerWarning = -60000;

    internal bool CanRefreshDisplay => running && overlayShown && !exiting && IsTakeoverActive;

    internal void RefreshDisplay()
    {
        if (!CanRefreshDisplay) return;
        RefreshWallpaperTheme(forceRequerySource: true);
        if (Options.WorkspaceMode == WorkspaceMode.ThreeColumnStage)
        {
            LayoutAndRenderStage(false);
            railWindow?.RefreshZOrder();
            centerWindow?.RefreshZOrder();
            rightWindow?.RefreshZOrder();
            mediaWindow?.RefreshZOrder();
        }
        else
        {
            foreach (var w in windows.Where(w => w.IsVisible)) { w.Place(); w.RefreshZOrder(); }
        }
    }

    internal void TogglePositionLock()
    {
        layout.Stage.LockPositions = !layout.Stage.LockPositions;
        profiles?.Reload();
        tray?.Refresh();
        QueueSave();
    }

    internal void Apply()
    {
        SurfaceKit.SyncMenuResources();
        foreach (var w in windows) w.ApplySettings();
        railWindow?.ApplyHostMode();
        centerWindow?.ApplySettings();
        rightWindow?.ApplySettings();
        mediaWindow?.ApplySettings();
        tray?.Refresh();
        QueueSave();
    }

    internal bool Sidebar => layout.Stage.Sidebar == true;
    internal CenterStageWindow TileFactory => centerWindow!;
    private void SwapStage(bool sidebar)
    {
        layoutUndoStack.Clear();
        var s = layout.Stage;
        (s.CenterPosition, s.OtherClock) = (s.OtherClock, s.CenterPosition);
        (s.RightPosition, s.OtherPanel) = (s.OtherPanel, s.RightPosition);
        (s.MediaPosition, s.OtherMedia) = (s.OtherMedia, s.MediaPosition);
        s.Sidebar = sidebar;
    }

    internal void SelectStage(bool sidebar)
    {
        if (Sidebar != sidebar) SwapStage(sidebar);
        Options.WorkspaceMode = WorkspaceMode.ThreeColumnStage;
        profiles?.Reload();
        if (overlayShown) ShowActiveModeOverlay();
        tray?.Refresh();
        QueueSave();
    }

    internal void SetWorkspaceMode(WorkspaceMode mode)
    {
        if (Options.WorkspaceMode == mode) return;
        Options.WorkspaceMode = mode;
        profiles?.Reload();
        if (overlayShown) ShowActiveModeOverlay();
        tray?.Refresh();
        QueueSave();
    }

    private void ScreensChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(Reposition, DispatcherPriority.Background);

    private void Reposition()
    {
        if (!running) return;
        foreach (var w in windows) w.Place();
        LayoutAndRenderStage(rerenderContent: true);
        RefreshWallpaperTheme(forceRequerySource: false);
        QueueSave();
    }

    private void RefreshSystemIcons()
    {
        var map = new Dictionary<string, Task<System.Windows.Media.Imaging.BitmapSource?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in SystemItems.All)
        {
            // Recycle bin icon reflects empty/full state so always refresh on rescan; cache others
            if (spec.Id != SystemItems.RecycleBinId && SystemIcons.TryGetValue(spec.Id, out var cached))
                map[spec.Id] = cached;
            else
                map[spec.Id] = extractor.GetParsingPath(spec.ParsingPath);
        }
        SystemIcons = map;
    }

    private void OnMediaSnapshotChanged(MediaSnapshot snap)
    {
        if (!running || mediaWindow is null) return;
        mediaWindow.UpdateMedia(snap);
        bool nowActive = snap.HasSession;
        if (nowActive != lastMediaActive)
        {
            lastMediaActive = nowActive;
            // Re-layout media card height (compact idle vs active) and default unmoved stack positions.
            RefreshRightStage();
        }
    }

    internal StageLayoutPlan ComputeCurrentStagePlan(out MonitorLayoutService.DisplayInfo display)
    {
        display = MonitorLayoutService.PrimaryDisplay();
        var liveFavs = FavoritesService.ResolveLive(layout, Active.Keys.ToHashSet());
        int slotCount = Math.Clamp(layout.Stage.LeftRailSlots.Count, 1, LeftRailService.TargetSlotCount);
        int? expandedIdx = null;
        if (!string.IsNullOrWhiteSpace(layout.Stage.ExpandedCategoryId))
        {
            int idx = layout.Fences.FindIndex(f =>
                string.Equals(f.Id, layout.Stage.ExpandedCategoryId, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) expandedIdx = idx;
            else layout.Stage.ExpandedCategoryId = null;
        }
        bool mediaActive = layout.Stage.ShowMediaPlayer && media?.Current.HasSession == true;
        bool showDateRow = layout.Stage.Weather.ShowDate || layout.Stage.Weather.ShowWeekday;
        var preliminary = ResponsiveLayoutEngine.Compute(
            display.Width,
            display.Height,
            new StageLayoutInput(
                LeftSlotCount: slotCount,
                CategoryCount: layout.Fences.Count,
                ExpandedCategoryIndex: expandedIdx,
                ExpandedContentDesiredHeight: 260,
                MediaActive: mediaActive,
                FavoritesCount: liveFavs.Count,
                ShowDateRow: showDateRow,
                ShowMediaPlayer: layout.Stage.ShowMediaPlayer,
                CenterFavoritesCollapsed: layout.Stage.CenterFavoritesCollapsed));

        if (Sidebar)
            return RightStageWindow.SidebarLayout(preliminary, rightWindow?.IsSidebarEffectivelyCollapsed ?? layout.Stage.SidebarIconsCollapsed);
        double desiredBodyH = expandedIdx is not null && rightWindow is not null
            ? rightWindow.EstimateExpandedBodyHeight(layout.Stage.ExpandedCategoryId, preliminary.Right.Bounds.Width)
            : 0;

        return ResponsiveLayoutEngine.Compute(
            display.Width,
            display.Height,
            new StageLayoutInput(
                LeftSlotCount: slotCount,
                CategoryCount: layout.Fences.Count,
                ExpandedCategoryIndex: expandedIdx,
                ExpandedContentDesiredHeight: desiredBodyH,
                MediaActive: mediaActive,
                FavoritesCount: liveFavs.Count,
                ShowDateRow: showDateRow,
                ShowMediaPlayer: layout.Stage.ShowMediaPlayer,
                CenterFavoritesCollapsed: layout.Stage.CenterFavoritesCollapsed));
    }

    internal void LayoutAndRenderStage(bool rerenderContent)
    {
        if (!running || railWindow is null || centerWindow is null || rightWindow is null || mediaWindow is null) return;
        var plan = PositionStage(ComputeCurrentStagePlan(out var display), layout.Stage);
        lastStagePlan = plan;

        railWindow.Place(plan.Left, display);
        centerWindow.Place(plan.Center, display);
        rightWindow.Place(plan.Right, display);
        mediaWindow.Place(plan.Media, display);

        if (rerenderContent)
        {
            railWindow.Render(plan.Left, Images, SystemIcons);
            centerWindow.RenderFavorites(plan.Center, Images);
            centerWindow.UpdateWeather(weather?.Current);
            mediaWindow.UpdateMedia(media?.Current ?? MediaSnapshot.Empty);
            mediaWindow.UpdateAudio(systemAudio?.Current ?? AudioVolumeSnapshot.Unavailable);
            rightWindow.RenderCategories(plan.Right, Images);
        }
    }

    private void ShowActiveModeOverlay()
    {
        if (Options.WorkspaceMode == WorkspaceMode.ThreeColumnStage)
        {
            foreach (var w in windows)
                if (w.IsVisible) w.Hide();

            LayoutAndRenderStage(rerenderContent: true);
            if (Sidebar && railWindow?.IsVisible == true) railWindow.Hide();
            if (!Sidebar && railWindow is not null && !railWindow.IsClosed)
            {
                if (!railWindow.IsVisible) railWindow.Show();
                if (lastStagePlan is not null) railWindow.Place(lastStagePlan.Left);
                railWindow.ApplyHostMode();
                railWindow.RefreshZOrder();
            }
            if (centerWindow is not null && !centerWindow.IsClosed)
            {
                if (!centerWindow.IsVisible) centerWindow.Show();
                if (lastStagePlan is not null) centerWindow.Place(lastStagePlan.Center);
                centerWindow.ApplySettings();
                centerWindow.RefreshZOrder();
            }
            if (rightWindow is not null && !rightWindow.IsClosed)
            {
                if (!rightWindow.IsVisible) rightWindow.Show();
                if (lastStagePlan is not null) rightWindow.Place(lastStagePlan.Right);
                rightWindow.ApplySettings();
                rightWindow.RefreshZOrder();
            }
            if (mediaWindow is not null && !mediaWindow.IsClosed)
            {
                bool showMedia = lastStagePlan?.Media.Visible == true;
                if (showMedia)
                {
                    if (!mediaWindow.IsVisible) mediaWindow.Show();
                    if (lastStagePlan is not null) mediaWindow.Place(lastStagePlan.Media);
                    mediaWindow.ApplySettings();
                    mediaWindow.RefreshZOrder();
                }
                else if (mediaWindow.IsVisible)
                {
                    mediaWindow.Hide();
                }
            }
        }
        else
        {
            if (railWindow?.IsVisible == true) railWindow.Hide();
            if (centerWindow?.IsVisible == true) centerWindow.Hide();
            if (rightWindow?.IsVisible == true) rightWindow.Hide();
            if (mediaWindow?.IsVisible == true) mediaWindow.Hide();
            EnsureClassicFenceWindows();
            foreach (var w in windows)
            {
                w.RenderItems(Images);
                if (!w.IsVisible) w.Show();
                w.Place();
                w.ApplySettings();
                w.RefreshZOrder();
            }
        }
        TrackFirstInteractivePaint();
    }

    private void TrackFirstInteractivePaint()
    {
        if (firstPaintLogged || !running) return;
        firstPaintLogged = true;
        var visibleIconTasks = CollectFirstScreenItemIds(Active.Keys.ToHashSet())
            .Where(Images.ContainsKey)
            .Select(id => (Task)Images[id])
            .Concat(SystemIcons.Values)
            .ToArray();
        var allIconTasks = Images.Values.Cast<Task>().ToArray();

        _ = Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (visibleIconTasks.Length > 0)
                    await Task.WhenAny(Task.WhenAll(visibleIconTasks), Task.Delay(1500));
            }
            catch { }
            startupMetrics?.Mark("firstInteractive");
            if (startupMetrics is not null)
                StartupLog(startupMetrics.BuildSummaryLine());

            if (allIconTasks.Length > 0)
            {
                _ = Task.WhenAll(allIconTasks).ContinueWith(_ =>
                    startupMetrics?.Mark("bgIcons"), TaskScheduler.Default);
            }
        }, DispatcherPriority.Loaded);
    }

    internal void ResetPositions()
    {
        if (Options.WorkspaceMode == WorkspaceMode.ThreeColumnStage)
        {
            if (layout.Stage.LockPositions) return;
            if (layout.Stage.CenterPosition is not null || layout.Stage.RightPosition is not null || layout.Stage.MediaPosition is not null)
                PushLayoutUndoSnapshot(layout.Stage.CenterPosition, layout.Stage.RightPosition, layout.Stage.MediaPosition);
            layout.Stage.CenterPosition = layout.Stage.RightPosition = layout.Stage.MediaPosition = null;
            LayoutAndRenderStage(false);
            RefreshWallpaperTheme(forceRequerySource: false);
            QueueSave();
            return;
        }
        ProfileService.Apply(layout, ProfileService.BuiltInGalleryId);
        Reposition();
    }

    internal void ApplyProfile(string profileId)
    {
        var before = (layout.Stage.CenterPosition, layout.Stage.RightPosition, layout.Stage.MediaPosition);
        if (!ProfileService.Apply(layout, profileId)) return;
        rightWindow?.SyncSidebarCollapseState();
        RefreshWallpaperTheme(forceRequerySource: false);
        if (before != (layout.Stage.CenterPosition, layout.Stage.RightPosition, layout.Stage.MediaPosition))
            PushLayoutUndoSnapshot(before.CenterPosition, before.RightPosition, before.MediaPosition);
        foreach (var w in windows) { w.Place(); w.ApplySettings(); }
        if (overlayShown) ShowActiveModeOverlay();
        else Apply();
        tray?.Refresh();
        profiles?.Reload();
        QueueSave();
    }

    internal void ResetSpotlightPosition()
    {
        Options.SpotlightMonitorKey = null;
        Options.SpotlightRelX = null;
        Options.SpotlightRelY = null;
        QueueSave();
    }

    private void QueueSave()
    {
        saveTimer.Stop();
        saveTimer.Start();
    }

    private void Save()
    {
        saveTimer.Stop();
        try { LayoutStore.Save(layout); }
        catch (Exception e) { tray?.Notify(I18n.F("err.save_failed", e.Message)); }
    }

    // --- IDesktopOverlaySurface implementation ---

    /// <summary>
    /// P0-2: Strictly verifies first scan, layout fences, and overlay windows are ready.
    /// Returns false if Rescan fails or any invariant is broken so takeover never proceeds blindly.
    /// </summary>
    async Task<bool> IDesktopOverlaySurface.PrepareOverlayAsync(CancellationToken ct)
    {
        if (!running || layout is null || layout.Fences.Count == 0) return false;
        if (Options.WorkspaceMode == WorkspaceMode.ClassicFences)
        {
            EnsureClassicFenceWindows();
            if (windows.Count != layout.Fences.Count || windows.Any(w => w.IsClosed)) return false;
        }
        if (railWindow is null || railWindow.IsClosed ||
            centerWindow is null || centerWindow.IsClosed ||
            rightWindow is null || rightWindow.IsClosed ||
            mediaWindow is null || mediaWindow.IsClosed) return false;

        if (!scanned)
        {
            // Joining the initial scan must not enqueue a second scan like a file change does.
            bool ok = await (activeScanTask ?? RescanAsync());
            if (!ok || !scanned || !running || ct.IsCancellationRequested) return false;
        }
        startupMetrics?.Mark("prepare");
        bool classicReady = Options.WorkspaceMode != WorkspaceMode.ClassicFences ||
            (windows.Count == layout.Fences.Count && windows.All(w => !w.IsClosed));
        return layout.Fences.Count > 0 && classicReady &&
               !railWindow.IsClosed && !centerWindow.IsClosed && !rightWindow.IsClosed && !mediaWindow.IsClosed;
    }

    void IDesktopOverlaySurface.ShowOverlay() => OnUi(() =>
    {
        if (!running) return;
        overlayShown = true;
        ShowActiveModeOverlay();
        StartDeferredBackgroundServices();
    });

    void IDesktopOverlaySurface.HideOverlay() => OnUi(() =>
    {
        overlayShown = false;
        if (railWindow?.IsVisible == true) railWindow.Hide();
        if (centerWindow?.IsVisible == true) centerWindow.Hide();
        if (rightWindow?.IsVisible == true) rightWindow.Hide();
        if (mediaWindow?.IsVisible == true) mediaWindow.Hide();
        foreach (var w in windows)
            if (w.IsVisible) w.Hide();
    });

    void IDesktopOverlaySurface.OnExplorerRestarted() => OnUi(() =>
    {
        if (!running) return;
        tray?.ReattachAfterExplorerRestart();
    });

    void IDesktopOverlaySurface.OnPhaseChanged(SessionPhase phase, bool persistPreference, bool desiredTakeover) => OnUi(() =>
    {
        if (!running) return;
        if (phase == SessionPhase.ActiveManaged)
            startupMetrics?.Mark("takeover");
        StartupLog($"Desktop: {phase}, overlay={overlayShown}");
        if (persistPreference)
        {
            bool changed = Options.HideNativeDesktopIcons != desiredTakeover;
            Options.HideNativeDesktopIcons = desiredTakeover;
            if (changed) QueueSave();
        }
        tray?.Refresh();
    });

    void IDesktopOverlaySurface.Notify(string message)
    {
        StartupLog(message);
        OnUi(() => tray?.Notify(message));
    }

    private void OnUi(Action action)
    {
        if (Dispatcher.HasShutdownStarted) return;
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.InvokeAsync(action);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (running)
        {
            running = false;
            watcher?.Dispose();
            hotkey?.Dispose();
            SystemEvents.DisplaySettingsChanged -= ScreensChanged;
            StopWallpaperTheme();

            // P0-3: NEVER block UI thread synchronously on RestoreOwnedSync().
            // If exited via RequestExitAsync(), ShutdownAsync already completed async restore cleanly.
            // If exited unexpectedly (OS logoff / forced close), ForceTeardownForWatchdog leaves session_state.json
            // intact so the independent watchdog process immediately restores native icons!
            if (!cleanExitDone)
                coordinator?.ForceTeardownForWatchdog();
            coordinator = null;

            Save();
            weather?.Dispose();
            weather = null;
            media?.Dispose();
            media = null;
            systemAudio?.Dispose();
            systemAudio = null;
            railWindow?.Stop();
            centerWindow?.Stop();
            rightWindow?.Stop();
            mediaWindow?.Stop();
            foreach (var w in windows) w.Stop();
            extractor.Dispose();
            tray?.Dispose();
        }
        settingsWait?.Unregister(null);
        showSettings?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
