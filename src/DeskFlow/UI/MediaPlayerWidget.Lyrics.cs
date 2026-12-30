using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using DeskFlow.Native;
using DeskFlow.Services;

namespace DeskFlow.UI;

internal sealed partial class MediaPlayerWidget
{
    private CancellationTokenSource? lyricJob;
    private LyricLine[] lyrics = [];
    private bool showLyrics = true;
    private bool translating;
    private TranslationSettingsData? translationConfig;
    private CloudTranslation? cloudTranslation;
    private string lyricStatus = "";
    private string currentLyricSource = "";
    private int displayedIndex = -2;
    private bool showingLyric;
    private int offsetMs;

    // Local playback clock fallback when a supported music player does not report SMTC timeline
    private TimeSpan localClockAccumulated;
    private DateTime? localClockAnchorUtc;
    private TimeSpan localClockDuration;
    private int matchedDurationMs;
    private bool usingEstimatedClock;
    private bool? strictSyncOverride;

    private TranslationSettingsData GetTranslationConfig() =>
        translationConfig ??= TranslationConfigStore.Load();

    private TranslationProviderKind ActiveTranslationKind => GetTranslationConfig().ActiveKind;
    private bool AutoTranslateEnabled => ActiveTranslationKind != TranslationProviderKind.None;
    private string EffectiveTargetTranslationLang => GetTranslationConfig().ResolveEffectiveTargetLanguage();

    private bool StrictSyncEnabled => strictSyncOverride ?? OnlineLyrics.StrictSyncOnly;
    private bool HasRealSmtcTimeline => snapshot.HasSession && snapshot.EndTime > snapshot.StartTime;
    private bool CanUseEstimatedTimeline =>
        snapshot.HasSession && !HasRealSmtcTimeline && OnlineLyrics.IsSupportedPlayer(snapshot) && !StrictSyncEnabled;
    private bool HasEstimatedTimeline() =>
        CanUseEstimatedTimeline && (localClockDuration > TimeSpan.Zero || lyrics.Length > 0);

    internal bool IsUsingEstimatedTimeline => usingEstimatedClock;

    internal void ReloadTranslationConfig(bool retrigger = false)
    {
        translationConfig = TranslationConfigStore.Load();
        cloudTranslation = TranslationConfigStore.CreateRuntimeService(translationConfig, translationConfig.ActiveKind);
        if (retrigger && snapshot.HasSession && OnlineLyrics.IsSupportedPlayer(snapshot))
            LoadLyrics(translate: AutoTranslateEnabled);
    }

    internal void SetStrictSyncForTest(bool? strictOnly)
    {
        strictSyncOverride = strictOnly;
        SyncProgressTimer();
        UpdateProgressVisual(DateTime.UtcNow);
    }

    internal void ApplyLocalClockStateForTest(TimeSpan accumulated, DateTime? anchorUtc, TimeSpan duration)
    {
        localClockAccumulated = accumulated;
        localClockAnchorUtc = anchorUtc;
        localClockDuration = duration;
        SyncProgressTimer();
    }

    private void SyncLocalClockOnSnapshot(MediaSnapshot next, bool trackChanged, bool wasPlaying, DateTime utcNow)
    {
        if (!next.HasSession)
        {
            localClockAccumulated = TimeSpan.Zero;
            localClockAnchorUtc = null;
            localClockDuration = TimeSpan.Zero;
            matchedDurationMs = 0;
            usingEstimatedClock = false;
            return;
        }

        if (trackChanged)
        {
            localClockAccumulated = TimeSpan.Zero;
            localClockDuration = TimeSpan.Zero;
            matchedDurationMs = 0;
            usingEstimatedClock = false;
            localClockAnchorUtc = next.EndTime <= next.StartTime && next.PlaybackState == MediaPlaybackState.Playing
                ? utcNow
                : null;
            return;
        }

        if (next.EndTime > next.StartTime)
        {
            localClockAnchorUtc = null;
            usingEstimatedClock = false;
            return;
        }

        bool nowPlaying = next.PlaybackState == MediaPlaybackState.Playing;
        if (wasPlaying && !nowPlaying)
        {
            if (localClockAnchorUtc is { } anchor)
            {
                var delta = utcNow - anchor;
                if (delta > TimeSpan.Zero && delta < TimeSpan.FromHours(6))
                    localClockAccumulated += delta;
                localClockAnchorUtc = null;
            }
        }
        else if (!wasPlaying && nowPlaying)
        {
            localClockAnchorUtc ??= utcNow;
        }
    }

    private TimeSpan GetEstimatedTotalDuration()
    {
        if (localClockDuration > TimeSpan.Zero) return localClockDuration;
        if (matchedDurationMs > 0) return TimeSpan.FromMilliseconds(matchedDurationMs);
        if (lyrics.Length > 0)
        {
            int lastMs = lyrics[^1].Ms;
            if (lastMs > 0) return TimeSpan.FromMilliseconds(lastMs + 10_000);
        }
        return TimeSpan.FromSeconds(1);
    }

    private TimeSpan EstimateLocalClockPosition(DateTime utcNow, TimeSpan maxDuration)
    {
        var pos = localClockAccumulated;
        if (snapshot.PlaybackState == MediaPlaybackState.Playing && localClockAnchorUtc is { } anchor)
        {
            var elapsed = utcNow - anchor;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(6))
                pos += elapsed;
        }
        if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
        if (maxDuration > TimeSpan.Zero && pos > maxDuration) pos = maxDuration;
        return pos;
    }

    private void ResetEstimatedClock()
    {
        localClockAccumulated = TimeSpan.Zero;
        localClockAnchorUtc = snapshot.HasSession && !HasRealSmtcTimeline && snapshot.PlaybackState == MediaPlaybackState.Playing
            ? DateTime.UtcNow
            : null;
        offsetMs = 0;
        displayedIndex = -2;
        UpdateProgressVisual(DateTime.UtcNow);
    }

    private void StopLyrics()
    {
        lyricJob?.Cancel();
        lyricJob?.Dispose();
        lyricJob = null;
        translating = false;
        lyricStatus = "";
        currentLyricSource = "";
        lyrics = [];
        matchedDurationMs = 0;
        localClockDuration = TimeSpan.Zero;
        displayedIndex = -2;
        showingLyric = false;
        StopAllMarquees();
    }

    private static string LocalizeMissingReason(string reason) => reason switch
    {
        "" or "未匹配" => I18n.T("lyrics.status.unmatched"),
        "词源标记为纯音乐" => I18n.T("lyrics.status.instrumental"),
        "暂无同步歌词" => I18n.T("lyrics.status.no_synced"),
        "未开启在线词源" => I18n.T("lyrics.status.no_online"),
        _ => reason
    };

    private static string LocalizeSourceName(string source) => source switch
    {
        "网易云音乐" => I18n.T("lyrics.source.netease"),
        "QQ 音乐" => I18n.T("lyrics.source.qq"),
        "酷狗音乐" => I18n.T("lyrics.source.kugou"),
        "LRCLIB" => I18n.T("lyrics.source.lrclib"),
        "Musixmatch" => I18n.T("lyrics.source.musixmatch"),
        _ => source
    };

    private async void LoadLyrics(
        bool translate = false,
        bool report = false,
        bool forceRematch = false,
        bool forceRetranslate = false,
        LyricMatchResult? preselectedMatch = null)
    {
        if (lyrics.Length > 0) { displayedIndex = -2; DisplayLine(TimeSpan.MinValue); }
        StopLyrics();
        var song = snapshot;
        if (!OnlineLyrics.IsSupportedPlayer(song) ||
            string.IsNullOrWhiteSpace(song.Title) ||
            song.Title == "未知曲目" ||
            song.Title == I18n.T("media.unknown_track"))
            return;
        if (!timerEnabled && !report && !translate && !forceRematch && !forceRetranslate && preselectedMatch is null)
            return;

        lyricJob = new CancellationTokenSource();
        var ct = lyricJob.Token;
        var cfg = GetTranslationConfig();
        string targetLang = cfg.ResolveEffectiveTargetLanguage();

        try
        {
            LyricLine[] lines;
            if (preselectedMatch is { HasLyrics: true } manual)
            {
                lines = manual.Lines;
                matchedDurationMs = manual.DurationMs;
                currentLyricSource = LocalizeSourceName(manual.Source);
                lyricStatus = manual.HasWordByWord
                    ? $"{currentLyricSource} · {I18n.T("lyrics.mgr.tag_word")}"
                    : currentLyricSource;
                var opts = OnlineLyrics.BuildDefaultOptions(targetTranslationLang: targetLang);
                OnlineLyrics.SaveManualSelectionToCache(song, manual, opts);
            }
            else
            {
                lines = forceRematch
                    ? Array.Empty<LyricLine>()
                    : await Task.Run(() => Lyrics.LoadLibraries(song.Title, song.Artist), ct);
                if (ct.IsCancellationRequested) return;

                if (lines.Length > 0)
                {
                    currentLyricSource = I18n.T("lyrics.status.local_lrc");
                    lyricStatus = currentLyricSource;
                    matchedDurationMs = lines[^1].Ms > 0 ? lines[^1].Ms + 10_000 : 0;
                }
                else if (timerEnabled && OnlineLyrics.AnyOnlineSourceEnabled)
                {
                    lyricStatus = forceRematch ? I18n.T("lyrics.status.rematching") : I18n.T("lyrics.status.matching");
                    try
                    {
                        if (!forceRematch)
                            await Task.Delay(380, ct);
                        var opts = OnlineLyrics.BuildDefaultOptions(bypassCache: forceRematch, targetTranslationLang: targetLang);
                        var match = await OnlineLyrics.SearchAsync(snapshot, ct, opts);
                        if (ct.IsCancellationRequested) return;

                        lines = match.Lines;
                        matchedDurationMs = match.DurationMs;
                        if (match.HasLyrics)
                        {
                            currentLyricSource = LocalizeSourceName(match.Source);
                            lyricStatus = match.FromCache
                                ? $"{currentLyricSource} · {I18n.T("lyrics.status.cached")}"
                                : (match.HasWordByWord ? $"{currentLyricSource} · {I18n.T("lyrics.mgr.tag_word")}" : currentLyricSource);
                        }
                        else
                        {
                            lyricStatus = LocalizeMissingReason(match.MissingReason);
                        }
                    }
                    catch (Exception error) when (!ct.IsCancellationRequested)
                    {
                        lyricStatus = error switch
                        {
                            OperationCanceledException => I18n.T("lyrics.status.timeout"),
                            System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => I18n.T("lyrics.status.rate_limit"),
                            System.Net.Http.HttpRequestException { StatusCode: { } code } => I18n.F("lyrics.status.http_error", (int)code),
                            System.Net.Http.HttpRequestException => I18n.T("lyrics.status.network_error"),
                            System.Text.Json.JsonException => I18n.T("lyrics.status.json_error"),
                            _ => I18n.T("lyrics.status.failed")
                        };
                        if (forceRematch && report)
                            MessageBox.Show(I18n.F("lyrics.err.rematch_failed", lyricStatus), I18n.T("app.title"));
                        return;
                    }

                    if (lines.Length > 0)
                        lines = await Task.Run(() => Lyrics.WithImportedTranslation(song.Title, song.Artist, lines), ct);
                    if (ct.IsCancellationRequested) return;
                }
                else if (forceRematch && report)
                {
                    MessageBox.Show(I18n.T("lyrics.err.no_source_enabled"), I18n.T("app.title"));
                    return;
                }
            }

            lyrics = lines;
            localClockDuration = matchedDurationMs > 0
                ? TimeSpan.FromMilliseconds(matchedDurationMs)
                : (lines.Length > 0 && lines[^1].Ms > 0 ? TimeSpan.FromMilliseconds(lines[^1].Ms + 10_000) : TimeSpan.Zero);
            SyncProgressTimer();
            UpdateProgressVisual(DateTime.UtcNow);

            if (lines.Length == 0) return;

            // Step 1: Always check permanent local translation cache even if online API is currently OFF,
            // so previously translated songs stay bilingual offline at zero cost!
            bool hasImported = Lyrics.HasImportedTranslationFile(song.Title, song.Artist);
            var activeKind = (translate || forceRetranslate || AutoTranslateEnabled)
                ? cfg.ActiveKind
                : TranslationProviderKind.None;

            if (activeKind != TranslationProviderKind.None && activeKind != TranslationProviderKind.LocalLibreTranslate)
            {
                if (cloudTranslation is null || cloudTranslation.Kind != activeKind)
                    cloudTranslation = TranslationConfigStore.CreateRuntimeService(cfg, activeKind);
                if (cloudTranslation is not null)
                    cloudTranslation.TargetLanguageCode = targetLang;
            }

            string? localBaseUrl = cfg.GetProfile(TranslationProviderKind.LocalLibreTranslate)?.BaseUrl;

            translating = activeKind != TranslationProviderKind.None;
            var runResult = await TranslationCache.TranslateWithCacheAsync(
                song.Title,
                song.Artist,
                lines,
                targetLang,
                activeKind,
                cloudTranslation,
                localBaseUrl,
                ct,
                forceRetranslate: forceRetranslate,
                hasImportedLocalTranslation: hasImported);

            if (ct.IsCancellationRequested) return;
            lyrics = runResult.Lines;
            if (runResult.UsedCache && !runResult.CalledApi && !string.IsNullOrEmpty(lyricStatus) &&
                !lyricStatus.Contains(I18n.T("trans.status.cached"), StringComparison.Ordinal))
            {
                lyricStatus += " · " + I18n.T("trans.status.cached");
            }
            displayedIndex = -2;
            UpdateProgressVisual(DateTime.UtcNow);
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            if (translating)
            {
                bool isLocal = cfg.ActiveKind == TranslationProviderKind.LocalLibreTranslate;
                string localUrl = cfg.GetProfile(TranslationProviderKind.LocalLibreTranslate)?.BaseUrl ?? Lyrics.DefaultLocalLibreTranslateUrl;
                string reason = CloudTranslation.DescribeError(ex, isLocal, localUrl);

                cfg.ActiveProvider = nameof(TranslationProviderKind.None);
                TranslationConfigStore.Save(cfg);
                cloudTranslation = null;
                lyricStatus += " · " + I18n.T("lyrics.status.trans_stopped");
                MessageBox.Show(I18n.F("trans.err.stopped", reason), I18n.T("app.title"));
            }
            else if (report || translate)
            {
                MessageBox.Show(I18n.T("lyrics.err.read_failed"), I18n.T("app.title"));
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested) translating = false;
        }
    }

    private void DisplayLine(TimeSpan position)
    {
        if (lyrics.Length == 0)
        {
            RestoreTrackHeaderIfShowingLyric();
            return;
        }
        bool timelineReady = HasRealSmtcTimeline || HasEstimatedTimeline();
        int index = position != TimeSpan.MinValue && showLyrics && timelineReady
            ? Lyrics.Find(lyrics, position.TotalMilliseconds + offsetMs)
            : -1;
        if (index == displayedIndex) return;
        displayedIndex = index;
        var line = index >= 0 && lyrics[index].Text.Length > 0 ? lyrics[index] : null;
        showingLyric = line is not null;
        StopAllMarquees();
        sourceText.Text = line is null ? snapshot.SourceDisplayName : snapshot.Title;
        titleText.FontSize = line is null ? 17.5 : 15;
        titleText.Text = line?.Text ?? snapshot.Title;
        titleText.ToolTip = titleText.Text;
        artistText.Text = line is null
            ? (string.IsNullOrWhiteSpace(snapshot.Artist) ? snapshot.AlbumTitle : snapshot.Artist)
            : line.Chinese.Length > 0 ? line.Chinese : snapshot.Artist;
        artistText.ToolTip = artistText.Text;
        var artistVis = artistText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        artistText.Visibility = artistVis;
        artistClipHost.Visibility = artistVis;

        if (line is not null)
            ScheduleLyricAutoScroll(ComputeLineDurationMs(index));
    }

    private void RestoreTrackHeaderIfShowingLyric()
    {
        if (!showingLyric) return;
        showingLyric = false;
        displayedIndex = -2;
        StopAllMarquees();
        sourceText.Text = snapshot.SourceDisplayName;
        titleText.FontSize = 17.5;
        titleText.Text = snapshot.Title;
        titleText.ToolTip = snapshot.Title;
        artistText.Text = string.IsNullOrWhiteSpace(snapshot.Artist) ? snapshot.AlbumTitle : snapshot.Artist;
        artistText.ToolTip = artistText.Text;
        var vis = artistText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        artistText.Visibility = vis;
        artistClipHost.Visibility = vis;
    }

    private double ComputeLineDurationMs(int index)
    {
        if (index < 0 || index >= lyrics.Length) return 5000;
        int currentMs = lyrics[index].Ms;
        if (index + 1 < lyrics.Length && lyrics[index + 1].Ms > currentMs)
            return lyrics[index + 1].Ms - currentMs;
        double totalMs = HasRealSmtcTimeline
            ? (snapshot.EndTime - snapshot.StartTime).TotalMilliseconds
            : GetEstimatedTotalDuration().TotalMilliseconds;
        double remaining = totalMs - (currentMs - offsetMs);
        return remaining > 500 ? remaining : 5000;
    }

    private async void ImportLyrics(bool translation)
    {
        var song = snapshot;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = translation ? I18n.T("lyrics.import_translation_title") : I18n.T("lyrics.import_original_title"),
            Filter = I18n.T("lyrics.import_filter"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            string file = dialog.FileName;
            await Task.Run(() => Lyrics.Import(song.Title, song.Artist, file, translation));
            if (song.TrackKey != snapshot.TrackKey) return;
            showLyrics = true;
            LoadLyrics(report: true);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, I18n.T("app.title")); }
    }

    private void ExportBilingualLyrics(MediaSnapshot song)
    {
        if (lyrics.Length == 0) return;
        string rawName = string.IsNullOrWhiteSpace(song.Artist) ? song.Title : $"{song.Artist} - {song.Title}";
        string safeName = string.Concat(rawName.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        if (safeName.Length == 0) safeName = "lyrics";

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = I18n.T("lyrics.export_bilingual_title"),
            Filter = I18n.T("lyrics.import_filter"),
            FileName = safeName + ".lrc",
            DefaultExt = ".lrc",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            Lyrics.ExportBilingualLrc(dialog.FileName, lyrics, song.Title, song.Artist);
            MessageBox.Show(I18n.F("lyrics.export_done", dialog.FileName), I18n.T("app.title"));
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, I18n.T("app.title")); }
    }

    private void ShowText(MediaSnapshot song)
    {
        var body = new StackPanel { Margin = new Thickness(20, 10, 20, 20) };
        if (!string.IsNullOrWhiteSpace(currentLyricSource))
        {
            body.Children.Add(new TextBlock
            {
                Text = I18n.F("lyrics.current_source", currentLyricSource),
                FontSize = 12,
                Foreground = SurfaceKit.Muted,
                Margin = new Thickness(0, 0, 0, 8)
            });
        }
        FrameworkElement? current = null;
        for (int i = 0; i < lyrics.Length; i++)
        {
            var line = lyrics[i];
            if (line.Text.Length == 0) continue;
            var original = new TextBlock
            {
                Text = line.Text,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 16,
                Foreground = i == displayedIndex ? SurfaceKit.HighlightBlue : SurfaceKit.Ink,
                Margin = new Thickness(0, 12, 0, 0)
            };
            if (i == displayedIndex) current = original;
            body.Children.Add(original);
            if (line.Chinese.Length > 0)
                body.Children.Add(new TextBlock
                {
                    Text = line.Chinese,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14,
                    Foreground = SurfaceKit.Muted,
                    Margin = new Thickness(0, 3, 0, 0)
                });
        }
        var view = new Window
        {
            Title = song.Title + " · " + I18n.T("app.title"),
            Width = Math.Min(440, SystemParameters.WorkArea.Width),
            Height = Math.Min(560, SystemParameters.WorkArea.Height),
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = SurfaceKit.Surface,
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        view.Loaded += (_, _) => current?.BringIntoView();
        view.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) view.Close(); };
        view.Show();
    }

    private void OpenTranslationConfig(TranslationProviderKind? provider = null)
    {
        var dlg = new TranslationConfigWindow(provider);
        if (dlg.ShowDialog() == true && dlg.Changed)
        {
            ReloadTranslationConfig(retrigger: dlg.ActivatedNow || AutoTranslateEnabled);
        }
    }

    private void SelectTranslationProvider(TranslationProviderKind kind)
    {
        var cfg = GetTranslationConfig();
        if (kind == TranslationProviderKind.None)
        {
            cfg.ActiveProvider = nameof(TranslationProviderKind.None);
            TranslationConfigStore.Save(cfg);
            cloudTranslation = null;
            LoadLyrics();
            return;
        }

        if (kind == TranslationProviderKind.LocalLibreTranslate)
        {
            if (MessageBox.Show(
                    I18n.T("trans.dialog.local_hint") + "\n\n" + I18n.T("trans.dialog.save_enable") + "?",
                    I18n.T("trans.provider.local"),
                    MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.Yes) != MessageBoxResult.Yes)
                return;
            cfg.ActiveProvider = nameof(TranslationProviderKind.LocalLibreTranslate);
            TranslationConfigStore.Save(cfg);
            cloudTranslation = null;
            showLyrics = true;
            LoadLyrics(translate: true);
            return;
        }

        if (!cfg.IsConfigured(kind))
        {
            OpenTranslationConfig(kind);
            return;
        }

        if (TranslationProviderCatalog.IsOnline(kind) && !cfg.OnlinePrivacyAccepted)
        {
            string name = TranslationProviderCatalog.DisplayName(kind);
            if (MessageBox.Show(
                    I18n.F("trans.dialog.privacy_prompt", name),
                    I18n.T("trans.dialog.privacy_title"),
                    MessageBoxButton.YesNo, MessageBoxImage.Information, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            cfg.OnlinePrivacyAccepted = true;
        }

        cfg.ActiveProvider = kind.ToString();
        TranslationConfigStore.Save(cfg);
        cloudTranslation = TranslationConfigStore.CreateRuntimeService(cfg, kind);
        showLyrics = true;
        LoadLyrics(translate: true);
    }

    private void SelectTranslationTargetLanguage(string targetCode)
    {
        var cfg = GetTranslationConfig();
        cfg.TargetLanguage = targetCode;
        TranslationConfigStore.Save(cfg);
        if (cloudTranslation is not null)
            cloudTranslation.TargetLanguageCode = cfg.ResolveEffectiveTargetLanguage();
        LoadLyrics(translate: AutoTranslateEnabled);
    }

    private void OpenLyricsManager(bool startOnSearchTab)
    {
        var song = snapshot;
        var dlg = new LyricsManagerWindow(song, currentLyricSource, startOnSearchTab);
        if (dlg.ShowDialog() != true) return;
        if (dlg.SelectedManualMatch is { HasLyrics: true } chosen && song.TrackKey == snapshot.TrackKey)
        {
            showLyrics = true;
            LoadLyrics(preselectedMatch: chosen);
        }
        else if (dlg.SettingsChanged && song.TrackKey == snapshot.TrackKey)
        {
            showLyrics = true;
            LoadLyrics(forceRematch: true);
        }
    }

    private void OpenTranslationCacheManager()
    {
        var dlg = new TranslationCacheWindow();
        dlg.ShowDialog();
        if (dlg.Changed && snapshot.HasSession && OnlineLyrics.IsSupportedPlayer(snapshot))
            LoadLyrics();
    }

    private void AddLyricsMenu(ContextMenu menu)
    {
        var song = snapshot;
        if (!OnlineLyrics.IsSupportedPlayer(song)) return;

        bool ready = lyrics.Length > 0;
        bool hasTranslation = ready && lyrics.Any(l => !string.IsNullOrWhiteSpace(l.Chinese));
        bool named = !string.IsNullOrWhiteSpace(song.Title) &&
                     song.Title != "未知曲目" &&
                     song.Title != I18n.T("media.unknown_track");
        bool strict = StrictSyncEnabled;
        bool estActive = !HasRealSmtcTimeline && HasEstimatedTimeline();

        string badge = translating
            ? I18n.T("lyrics.status.translating")
            : !ready
                ? (lyricStatus.Length > 0 ? lyricStatus : I18n.T("lyrics.status.import_lrc"))
                : !showLyrics
                    ? I18n.T("lyrics.status.closed")
                    : !HasRealSmtcTimeline && strict
                        ? I18n.T("lyrics.status.no_progress")
                        : estActive
                            ? (lyricStatus.Length > 0 ? $"{lyricStatus} · {I18n.T("lyrics.status.estimated")}" : I18n.T("lyrics.status.estimated"))
                            : (lyricStatus.Length > 0 ? lyricStatus : (Lyrics.HasChineseText(lyrics) ? I18n.T("lyrics.status.bilingual") : I18n.T("lyrics.status.original")));

        var group = new MenuItem { Header = I18n.T("lyrics.menu"), InputGestureText = badge };
        MenuItem Add(MenuItem parent, string text, Action action, bool enabled = true, bool check = false, string? tip = null, string? gesture = null)
        {
            var item = new MenuItem
            {
                Header = text,
                IsEnabled = enabled,
                IsChecked = check,
                ToolTip = tip,
                InputGestureText = gesture ?? ""
            };
            item.Click += (_, _) => { if (song.TrackKey == snapshot.TrackKey) action(); };
            parent.Items.Add(item);
            return item;
        }

        void UpdateSource(Action change)
        {
            try { change(); showLyrics = true; LoadLyrics(); }
            catch (Exception ex) { MessageBox.Show(ex.Message, I18n.T("app.title")); }
        }

        // High-frequency primary actions (4 items)
        Add(group, I18n.T("lyrics.show"), () =>
        {
            showLyrics = !showLyrics;
            SyncProgressTimer();
            UpdateProgressVisual(DateTime.UtcNow);
        }, ready, showLyrics && ready);
        Add(group, I18n.T("lyrics.full_text"), () => ShowText(song), ready);
        Add(group, I18n.T("lyrics.rematch"), () =>
        {
            showLyrics = true;
            LoadLyrics(report: true, forceRematch: true);
        }, named, tip: I18n.T("lyrics.rematch_tip"));
        Add(group, I18n.T("lyrics.manual_search"), () => OpenLyricsManager(startOnSearchTab: true), named);

        group.Items.Add(new Separator());

        // Grouped Submenu 1: Lyrics Source (在线词源管理 + 本地歌词库)
        int activeSources =
            (OnlineLyrics.LrclibEnabled ? 1 : 0) +
            (OnlineLyrics.SourceOn(LyricsSourceCatalog.Musixmatch) ? 1 : 0) +
            (OnlineLyrics.SourceOn(LyricsSourceCatalog.NetEase) ? 1 : 0) +
            (OnlineLyrics.SourceOn(LyricsSourceCatalog.Qq) ? 1 : 0) +
            (OnlineLyrics.SourceOn(LyricsSourceCatalog.Kugou) ? 1 : 0) +
            (OnlineLyrics.LoadCustomProvider() is { Enabled: true } ? 1 : 0);

        string sourceSummary = !string.IsNullOrWhiteSpace(currentLyricSource)
            ? currentLyricSource
            : (activeSources == 0 ? I18n.T("lyrics.local_only") : I18n.F("lyrics.enabled_count", activeSources));

        var sourceGroup = new MenuItem { Header = I18n.T("lyrics.sources_group"), InputGestureText = sourceSummary };
        Add(sourceGroup, I18n.T("lyrics.sources_manager"), () => OpenLyricsManager(startOnSearchTab: false));
        var extra = Lyrics.ExtraFolder;
        Add(sourceGroup, I18n.T("lyrics.local_library"), () =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = I18n.T("lyrics.local_library_pick") };
            if (picker.ShowDialog() != true) return;
            if (picker.FolderName.StartsWith(@"\\"))
            {
                MessageBox.Show(I18n.T("lyrics.local_library_local_only"), I18n.T("app.title"));
                return;
            }
            UpdateSource(() => Lyrics.ExtraFolder = picker.FolderName);
        }, true, extra.Length > 0, extra.Length > 0 ? extra : I18n.T("lyrics.local_library_tip"));
        if (extra.Length > 0)
            Add(sourceGroup, I18n.T("lyrics.local_library_disconnect"), () => UpdateSource(() => Lyrics.ExtraFolder = ""));
        group.Items.Add(sourceGroup);

        // Grouped Submenu 2: Lyrics Translation (自动翻译 + 条件展示重新翻译/清除译文 + 缓存管理)
        var transCfg = GetTranslationConfig();
        var activeKind = transCfg.ActiveKind;
        string transSummary = activeKind == TranslationProviderKind.None
            ? I18n.T("trans.provider.none")
            : TranslationProviderCatalog.DisplayName(activeKind);

        var transGroup = new MenuItem { Header = I18n.T("lyrics.translation_group"), InputGestureText = transSummary };
        var autoTranslateSub = new MenuItem { Header = I18n.T("trans.menu"), InputGestureText = transSummary };
        Add(autoTranslateSub, I18n.T("trans.provider.none"), () => SelectTranslationProvider(TranslationProviderKind.None),
            check: activeKind == TranslationProviderKind.None);
        Add(autoTranslateSub, I18n.T("trans.provider.local"), () => SelectTranslationProvider(TranslationProviderKind.LocalLibreTranslate),
            check: activeKind == TranslationProviderKind.LocalLibreTranslate,
            tip: I18n.T("trans.dialog.local_hint"),
            gesture: I18n.T("trans.badge.need_model"));
        autoTranslateSub.Items.Add(new Separator());

        foreach (var kind in new[]
        {
            TranslationProviderKind.DeepSeek,
            TranslationProviderKind.Qwen,
            TranslationProviderKind.OpenAI,
            TranslationProviderKind.Gemini,
            TranslationProviderKind.CustomOpenAi
        })
        {
            bool configured = transCfg.IsConfigured(kind);
            Add(autoTranslateSub, TranslationProviderCatalog.DisplayName(kind), () => SelectTranslationProvider(kind),
                check: activeKind == kind,
                gesture: configured ? I18n.T("trans.badge.configured") : I18n.T("trans.badge.need_key"));
        }

        autoTranslateSub.Items.Add(new Separator());
        string currentTargetCode = transCfg.ResolveEffectiveTargetLanguage();
        bool isFollowApp = I18n.NormalizeExactCode(transCfg.TargetLanguage) is null;
        var targetSub = new MenuItem
        {
            Header = I18n.T("trans.target_lang"),
            InputGestureText = isFollowApp
                ? I18n.T("app.auto")
                : I18n.GetLanguageInfo(currentTargetCode).NativeName
        };
        Add(targetSub, I18n.F("trans.follow_app_lang", I18n.CurrentLanguage.NativeName),
            () => SelectTranslationTargetLanguage(I18n.AutoCode), check: isFollowApp);
        targetSub.Items.Add(new Separator());
        foreach (var lang in I18n.SupportedLanguages)
        {
            string code = lang.Code;
            Add(targetSub, lang.NativeName, () => SelectTranslationTargetLanguage(code),
                check: !isFollowApp && string.Equals(currentTargetCode, code, StringComparison.OrdinalIgnoreCase));
        }
        autoTranslateSub.Items.Add(targetSub);
        Add(autoTranslateSub, I18n.T("trans.manage"), () => OpenTranslationConfig());
        transGroup.Items.Add(autoTranslateSub);

        if (AutoTranslateEnabled)
        {
            Add(transGroup, I18n.T("lyrics.retranslate_song"), () =>
            {
                showLyrics = true;
                LoadLyrics(translate: true, forceRetranslate: true);
            }, ready);
        }
        if (hasTranslation)
        {
            Add(transGroup, I18n.T("lyrics.clear_song_trans"), () =>
            {
                TranslationCache.DeleteTrack(song.Title, song.Artist, EffectiveTargetTranslationLang);
                LoadLyrics();
            }, named);
        }
        Add(transGroup, I18n.T("lyrics.trans_cache_mgr"), OpenTranslationCacheManager);
        group.Items.Add(transGroup);

        // Grouped Submenu 3: Timing Sync (仅精确同步 + 提前/延后/重置偏移)
        string offsetBadge = $"{offsetMs / 1000.0:+0.0;-0.0;0.0}s";
        var timingGroup = new MenuItem { Header = I18n.T("lyrics.timing_group"), InputGestureText = offsetBadge };
        Add(timingGroup, I18n.T("lyrics.strict_sync"), () =>
        {
            try
            {
                bool nextStrict = !strict;
                if (strictSyncOverride.HasValue) strictSyncOverride = nextStrict;
                else OnlineLyrics.SetStrictSyncOnly(nextStrict);
                SyncProgressTimer();
                UpdateProgressVisual(DateTime.UtcNow);
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, I18n.T("app.title")); }
        }, true, strict, I18n.T("lyrics.strict_sync_tip"));
        timingGroup.Items.Add(new Separator());
        void Shift(int ms) { offsetMs = Math.Clamp(ms, -30000, 30000); UpdateProgressVisual(DateTime.UtcNow); }
        Add(timingGroup, I18n.T("lyrics.shift_earlier"), () => Shift(offsetMs + 500), ready);
        Add(timingGroup, I18n.T("lyrics.shift_later"), () => Shift(offsetMs - 500), ready);
        Add(timingGroup, I18n.F("lyrics.reset_offset", $"{offsetMs / 1000.0:+0.0;-0.0;0}"), () => Shift(0), ready && offsetMs != 0);
        if (ready && !HasRealSmtcTimeline && !strict)
            Add(timingGroup, I18n.T("lyrics.reset_clock"), ResetEstimatedClock, true, false, I18n.T("lyrics.reset_clock_tip"));
        group.Items.Add(timingGroup);

        group.Items.Add(new Separator());

        // Grouped Submenu 4: Manage Lyrics (导入 + 条件导出双语 + 打开目录 + 重新加载 + 清空缓存)
        var manageGroup = new MenuItem { Header = I18n.T("lyrics.manage_group") };
        Add(manageGroup, I18n.T("lyrics.import_original"), () => ImportLyrics(false), named);
        Add(manageGroup, I18n.T("lyrics.import_translation"), () => ImportLyrics(true), ready);
        if (hasTranslation)
            Add(manageGroup, I18n.T("lyrics.export_bilingual"), () => ExportBilingualLyrics(song), ready);
        manageGroup.Items.Add(new Separator());
        Add(manageGroup, I18n.T("lyrics.open_folder"), () =>
        {
            try
            {
                Directory.CreateDirectory(Lyrics.Folder);
                Process.Start(new ProcessStartInfo(Lyrics.Folder) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, I18n.T("app.title")); }
        });
        Add(manageGroup, I18n.T("lyrics.reload"), () => LoadLyrics(report: true), named);
        Add(manageGroup, I18n.T("lyrics.clear_cache"), () =>
        {
            OnlineLyrics.ClearCache();
            if (named) LoadLyrics();
        }, true, false, I18n.T("lyrics.clear_cache_tip"));
        group.Items.Add(manageGroup);

        menu.Items.Add(group);

        if (OnlineLyrics.IsSpotify(song))
        {
            var liked = new MenuItem { Header = I18n.T("media.spotify_liked"), InputGestureText = "Spotify ↗" };
            liked.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("spotify:collection:tracks") { UseShellExecute = true }); }
                catch
                {
                    try { Process.Start(new ProcessStartInfo("https://open.spotify.com/collection/tracks") { UseShellExecute = true }); }
                    catch (Exception ex) { MessageBox.Show(ex.Message, I18n.T("app.title")); }
                }
            };
            menu.Items.Add(liked);
        }
    }
}