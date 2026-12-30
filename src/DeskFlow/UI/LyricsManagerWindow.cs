using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DeskFlow.Native;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed class LyricsManagerWindow : Flyout
{
    private sealed record MatchLevelItem(LyricMatchLevel Level, string Label);

    private readonly LyricsSourceSettings settings;
    private readonly MediaSnapshot currentSong;
    private readonly string currentSourceText;
    private readonly Button tabSourcesBtn;
    private readonly Button tabSearchBtn;
    private readonly UIElement sourcesView;
    private readonly UIElement searchView;

    // Sources tab controls
    private readonly CheckBox autoOrderCheck;
    private readonly StackPanel sourceListPanel;
    private readonly ComboBox minMatchBox;
    private readonly CheckBox preferWordCheck;
    private readonly CheckBox preferSyncedCheck;
    private readonly CheckBox preferBilingualCheck;
    private string? draggingSourceId;
    private Point dragStartPoint;

    // Manual Search tab controls
    private readonly TextBox searchTitleBox;
    private readonly TextBox searchArtistBox;
    private readonly Button searchBtn;
    private readonly TextBlock searchStatusText;
    private readonly StackPanel resultsPanel;
    private CancellationTokenSource? searchCts;

    internal bool SettingsChanged { get; private set; }
    internal LyricMatchResult? SelectedManualMatch { get; private set; }

    internal LyricsManagerWindow(MediaSnapshot song, string currentSource, bool startOnSearchTab = false)
        : base(540, I18n.T("lyrics.mgr.title"))
    {
        currentSong = song;
        currentSourceText = currentSource;
        settings = LyricsSourceCatalog.Load();

        Heading(I18n.T("lyrics.mgr.title"));

        // Current source status bar
        string srcLine = string.IsNullOrWhiteSpace(currentSourceText)
            ? I18n.T("lyrics.current_source_none")
            : I18n.F("lyrics.current_source", currentSourceText);
        var srcBadge = Text(srcLine, 12.5, Muted);
        srcBadge.Margin = new Thickness(0, 0, 0, 10);
        Panel.Children.Add(srcBadge);

        // Segmented tab bar
        tabSourcesBtn = Button(I18n.T("lyrics.mgr.tab_sources"), () => SelectTab(0));
        tabSearchBtn = Button(I18n.T("lyrics.mgr.tab_search"), () => SelectTab(1));
        tabSearchBtn.Margin = new Thickness(8, 0, 0, 0);
        var tabBar = Row(tabSourcesBtn, tabSearchBtn);
        tabBar.Margin = new Thickness(0, 0, 0, 12);
        Panel.Children.Add(tabBar);

        // --- TAB 1: Sources & Matching ---
        var sourcesRoot = new StackPanel();
        autoOrderCheck = new CheckBox
        {
            Content = I18n.T("lyrics.mgr.auto_order"),
            IsChecked = settings.AutoOrder,
            Foreground = Ink,
            FontSize = 13,
            ToolTip = I18n.T("lyrics.mgr.auto_order_tip"),
            Margin = new Thickness(0, 0, 0, 10)
        };
        autoOrderCheck.Click += (_, _) =>
        {
            settings.AutoOrder = autoOrderCheck.IsChecked == true;
            if (settings.AutoOrder)
                OnlineLyrics.SavePreference("priority", "");
            RebuildSourceRows();
        };
        sourcesRoot.Children.Add(autoOrderCheck);

        sourceListPanel = new StackPanel { AllowDrop = true };
        sourcesRoot.Children.Add(Scroll(sourceListPanel, 250));

        // Match preferences card
        var prefPanel = new StackPanel();
        var levelItems = new List<MatchLevelItem>
        {
            new(LyricMatchLevel.VeryLow, I18n.T("lyrics.mgr.match_very_low")),
            new(LyricMatchLevel.Low, I18n.T("lyrics.mgr.match_low")),
            new(LyricMatchLevel.Medium, I18n.T("lyrics.mgr.match_medium")),
            new(LyricMatchLevel.High, I18n.T("lyrics.mgr.match_high")),
            new(LyricMatchLevel.Strict, I18n.T("lyrics.mgr.match_strict"))
        };
        minMatchBox = new ComboBox
        {
            ItemsSource = levelItems,
            DisplayMemberPath = nameof(MatchLevelItem.Label),
            SelectedValuePath = nameof(MatchLevelItem.Level),
            SelectedValue = settings.MinMatchLevel,
            Width = 156,
            Height = 32
        };
        prefPanel.Children.Add(Line(Text(I18n.T("lyrics.mgr.min_match"), 13, Ink), minMatchBox));

        preferWordCheck = new CheckBox { Content = I18n.T("lyrics.mgr.prefer_word"), IsChecked = settings.PreferWordByWord, Foreground = Ink, FontSize = 12.5, Margin = new Thickness(0, 8, 16, 0) };
        preferSyncedCheck = new CheckBox { Content = I18n.T("lyrics.mgr.prefer_synced"), IsChecked = settings.PreferSynced, Foreground = Ink, FontSize = 12.5, Margin = new Thickness(0, 8, 16, 0) };
        preferBilingualCheck = new CheckBox { Content = I18n.T("lyrics.mgr.prefer_bilingual"), IsChecked = settings.PreferBilingual, Foreground = Ink, FontSize = 12.5, Margin = new Thickness(0, 8, 0, 0) };
        var checksWrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        checksWrap.Children.Add(preferWordCheck);
        checksWrap.Children.Add(preferSyncedCheck);
        checksWrap.Children.Add(preferBilingualCheck);
        prefPanel.Children.Add(checksWrap);

        sourcesRoot.Children.Add(new Border
        {
            Background = SurfaceElevated,
            BorderBrush = Divider,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 10, 0, 0),
            Child = prefPanel
        });

        var cancelBtn = Button(I18n.T("app.cancel"), Close);
        cancelBtn.IsCancel = true;
        var saveBtn = Button(I18n.T("app.save"), SaveSourcesAndClose, primary: true);
        saveBtn.Margin = new Thickness(8, 0, 0, 0);
        var srcFooter = Row(cancelBtn, saveBtn);
        srcFooter.HorizontalAlignment = HorizontalAlignment.Right;
        srcFooter.Margin = new Thickness(0, 12, 0, 0);
        sourcesRoot.Children.Add(srcFooter);
        sourcesView = sourcesRoot;

        // --- TAB 2: Manual Search & Switch Match ---
        var searchRoot = new StackPanel();
        var inputGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        inputGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tCol = new StackPanel();
        tCol.Children.Add(Text(I18n.T("lyrics.mgr.search_title_label"), 11.5, Muted));
        searchTitleBox = Input(song.HasSession ? song.Title : "");
        searchTitleBox.Margin = new Thickness(0, 3, 0, 0);
        tCol.Children.Add(searchTitleBox);
        Grid.SetColumn(tCol, 0);

        var aCol = new StackPanel();
        aCol.Children.Add(Text(I18n.T("lyrics.mgr.search_artist_label"), 11.5, Muted));
        searchArtistBox = Input(song.HasSession ? song.Artist : "");
        searchArtistBox.Margin = new Thickness(0, 3, 0, 0);
        aCol.Children.Add(searchArtistBox);
        Grid.SetColumn(aCol, 2);

        searchBtn = Button(I18n.T("lyrics.mgr.search_btn"), () => _ = RunManualSearchAsync(), primary: true);
        searchBtn.VerticalAlignment = VerticalAlignment.Bottom;
        searchBtn.Height = 33;
        Grid.SetColumn(searchBtn, 4);

        inputGrid.Children.Add(tCol);
        inputGrid.Children.Add(aCol);
        inputGrid.Children.Add(searchBtn);
        searchRoot.Children.Add(inputGrid);

        searchStatusText = Text("", 12, Muted);
        searchStatusText.Margin = new Thickness(0, 0, 0, 8);
        searchRoot.Children.Add(searchStatusText);

        resultsPanel = new StackPanel();
        searchRoot.Children.Add(Scroll(resultsPanel, 310));

        var closeSearchBtn = Button(I18n.T("app.close"), Close);
        closeSearchBtn.HorizontalAlignment = HorizontalAlignment.Right;
        closeSearchBtn.Margin = new Thickness(0, 10, 0, 0);
        searchRoot.Children.Add(closeSearchBtn);
        searchView = searchRoot;

        Panel.Children.Add(sourcesView);
        Panel.Children.Add(searchView);

        RebuildSourceRows();
        SelectTab(startOnSearchTab ? 1 : 0);

        Loaded += (_, _) =>
        {
            if (startOnSearchTab && !string.IsNullOrWhiteSpace(searchTitleBox.Text))
                _ = RunManualSearchAsync();
        };
        Closed += (_, _) =>
        {
            searchCts?.Cancel();
            searchCts?.Dispose();
        };
    }

    private void SelectTab(int index)
    {
        bool onSources = index == 0;
        sourcesView.Visibility = onSources ? Visibility.Visible : Visibility.Collapsed;
        searchView.Visibility = onSources ? Visibility.Collapsed : Visibility.Visible;

        tabSourcesBtn.Background = onSources ? Accent : Over;
        tabSourcesBtn.Foreground = onSources ? AccentInk : Ink;
        tabSearchBtn.Background = onSources ? Over : Accent;
        tabSearchBtn.Foreground = onSources ? Ink : AccentInk;
    }

    private void RebuildSourceRows()
    {
        sourceListPanel.Children.Clear();
        var byId = LyricsSourceCatalog.Configurable.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < settings.SourceOrder.Count; i++)
        {
            string id = settings.SourceOrder[i];
            if (!byId.TryGetValue(id, out var spec)) continue;
            sourceListPanel.Children.Add(BuildConfigurableRow(spec, i));
        }
    }

    private Border BuildConfigurableRow(LyricsSourceDescriptor spec, int index)
    {
        string id = spec.Id;
        bool isEnabled = settings.EnabledSources.TryGetValue(id, out bool on) && on;

        var handle = Text("☰", 13, Muted);
        handle.Margin = new Thickness(0, 0, 8, 0);
        handle.Cursor = Cursors.SizeNS;

        var check = new CheckBox
        {
            IsChecked = isEnabled,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        check.Click += (_, _) =>
        {
            if (id == LyricsSourceCatalog.Musixmatch && check.IsChecked == true &&
                !DpapiSecretStore.IsProtected(settings.EncryptedMusixmatchApiKey))
            {
                if (!PromptMusixmatchKey())
                {
                    check.IsChecked = false;
                    return;
                }
            }
            if (id == LyricsSourceCatalog.Custom && check.IsChecked == true &&
                OnlineLyrics.LoadCustomProvider() is not { Enabled: true })
            {
                OpenCustomProviderFile();
                check.IsChecked = OnlineLyrics.LoadCustomProvider() is { Enabled: true };
                return;
            }
            settings.EnabledSources[id] = check.IsChecked == true;
        };

        var title = Text(LyricsSourceCatalog.DisplayName(id), 13, Ink);
        var regionPill = new Border
        {
            Background = Over,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(8, 0, 0, 0),
            Child = Text(I18n.T(spec.RegionKey), 11, Muted)
        };

        var left = Row(handle, check, title, regionPill);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (id == LyricsSourceCatalog.Musixmatch)
        {
            bool hasKey = DpapiSecretStore.IsProtected(settings.EncryptedMusixmatchApiKey);
            var keyBtn = Button(hasKey ? I18n.T("trans.badge.configured") : I18n.T("lyrics.mgr.configure_key"), () =>
            {
                if (PromptMusixmatchKey()) RebuildSourceRows();
            });
            keyBtn.Padding = new Thickness(8, 3, 8, 3);
            keyBtn.Margin = new Thickness(0, 0, 6, 0);
            right.Children.Add(keyBtn);
        }
        else if (id == LyricsSourceCatalog.Custom)
        {
            var cfgBtn = Button(I18n.T("lyrics.mgr.configure_source"), OpenCustomProviderFile);
            cfgBtn.Padding = new Thickness(8, 3, 8, 3);
            cfgBtn.Margin = new Thickness(0, 0, 6, 0);
            right.Children.Add(cfgBtn);
        }

        var upBtn = Button("↑", () => MoveSource(id, -1));
        upBtn.Padding = new Thickness(7, 2, 7, 2);
        upBtn.IsEnabled = index > 0;
        var downBtn = Button("↓", () => MoveSource(id, 1));
        downBtn.Padding = new Thickness(7, 2, 7, 2);
        downBtn.Margin = new Thickness(4, 0, 0, 0);
        downBtn.IsEnabled = index < settings.SourceOrder.Count - 1;
        right.Children.Add(upBtn);
        right.Children.Add(downBtn);

        var card = new Border
        {
            Background = SurfaceElevated,
            BorderBrush = Divider,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 5),
            AllowDrop = true,
            Child = Line(left, right)
        };

        // Drag-and-drop reordering
        handle.PreviewMouseLeftButtonDown += (_, e) =>
        {
            dragStartPoint = e.GetPosition(this);
            draggingSourceId = id;
        };
        handle.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed && draggingSourceId == id)
            {
                var pos = e.GetPosition(this);
                if (Math.Abs(pos.Y - dragStartPoint.Y) > 6)
                    DragDrop.DoDragDrop(card, id, DragDropEffects.Move);
            }
        };
        card.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.StringFormat) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        card.Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.StringFormat) is string draggedId && draggedId != id)
                ReorderSource(draggedId, id);
            draggingSourceId = null;
            e.Handled = true;
        };

        return card;
    }

    private void MoveSource(string id, int delta)
    {
        int idx = settings.SourceOrder.IndexOf(id);
        int target = idx + delta;
        if (idx < 0 || target < 0 || target >= settings.SourceOrder.Count) return;
        settings.SourceOrder.RemoveAt(idx);
        settings.SourceOrder.Insert(target, id);
        settings.AutoOrder = false;
        autoOrderCheck.IsChecked = false;
        RebuildSourceRows();
    }

    private void ReorderSource(string sourceId, string targetId)
    {
        int from = settings.SourceOrder.IndexOf(sourceId);
        int to = settings.SourceOrder.IndexOf(targetId);
        if (from < 0 || to < 0 || from == to) return;
        settings.SourceOrder.RemoveAt(from);
        settings.SourceOrder.Insert(to, sourceId);
        settings.AutoOrder = false;
        autoOrderCheck.IsChecked = false;
        RebuildSourceRows();
    }

    private sealed class KeyPromptDialog(string title) : Flyout(420, title)
    {
        internal StackPanel Body => Panel;
        internal void AddHeader(string text) => Heading(text);
    }

    private bool PromptMusixmatchKey()
    {
        var dlg = new KeyPromptDialog(I18n.T("lyrics.mgr.musixmatch_title"));
        dlg.AddHeader(I18n.T("lyrics.mgr.musixmatch_title"));
        var hint = Text(I18n.T("lyrics.mgr.musixmatch_hint"), 12, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, 0, 0, 10);
        dlg.Body.Children.Add(hint);

        var pw = new PasswordBox
        {
            BorderThickness = new Thickness(1),
            BorderBrush = Edge,
            Background = Over,
            Foreground = Ink,
            CaretBrush = Ink,
            Padding = new Thickness(8, 6, 8, 6),
            MaxLength = 256
        };
        dlg.Body.Children.Add(pw);

        bool saved = false;
        var clearBtn = Button(I18n.T("app.delete"), () =>
        {
            settings.EncryptedMusixmatchApiKey = "";
            settings.EnabledSources[LyricsSourceCatalog.Musixmatch] = false;
            saved = true;
            dlg.DialogResult = true;
        });
        clearBtn.IsEnabled = DpapiSecretStore.IsProtected(settings.EncryptedMusixmatchApiKey);
        var cancel = Button(I18n.T("app.cancel"), dlg.Close);
        cancel.IsCancel = true;
        var ok = Button(I18n.T("app.save"), () =>
        {
            string val = pw.Password.Trim();
            if (val.Length > 0)
            {
                settings.EncryptedMusixmatchApiKey = DpapiSecretStore.Protect(val);
                settings.EnabledSources[LyricsSourceCatalog.Musixmatch] = true;
                saved = true;
            }
            dlg.DialogResult = true;
        }, primary: true);
        ok.Margin = new Thickness(8, 0, 0, 0);

        var bar = Line(clearBtn, Row(cancel, ok));
        bar.Margin = new Thickness(0, 14, 0, 0);
        dlg.Body.Children.Add(bar);

        dlg.Loaded += (_, _) => pw.Focus();
        dlg.Owner = this;
        bool? res = dlg.ShowDialog();
        pw.Clear();
        return res == true && saved;
    }

    private void OpenCustomProviderFile()
    {
        try
        {
            string path = OnlineLyrics.EnsureCustomProviderTemplate();
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, I18n.T("app.title")); }
    }

    private void SaveSourcesAndClose()
    {
        settings.AutoOrder = autoOrderCheck.IsChecked == true;
        settings.MinMatchLevel = minMatchBox.SelectedValue is LyricMatchLevel lvl ? lvl : LyricMatchLevel.Medium;
        settings.PreferWordByWord = preferWordCheck.IsChecked == true;
        settings.PreferSynced = preferSyncedCheck.IsChecked == true;
        settings.PreferBilingual = preferBilingualCheck.IsChecked == true;
        LyricsSourceCatalog.Save(settings);
        if (!settings.AutoOrder)
            OnlineLyrics.SavePreference("priority", "");
        SettingsChanged = true;
        DialogResult = true;
        Close();
    }

    private async Task RunManualSearchAsync()
    {
        string title = searchTitleBox.Text.Trim();
        string artist = searchArtistBox.Text.Trim();
        if (title.Length == 0) return;

        searchCts?.Cancel();
        searchCts?.Dispose();
        searchCts = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var ct = searchCts.Token;

        searchBtn.IsEnabled = false;
        searchStatusText.Text = I18n.T("lyrics.mgr.searching");
        resultsPanel.Children.Clear();

        try
        {
            var opts = OnlineLyrics.BuildDefaultOptions(bypassCache: true);
            // Allow manual search across LRCLIB even if user hasn't enabled any online source yet? No, respect enabled sources!
            double durSec = currentSong.EndTime > currentSong.StartTime ? (currentSong.EndTime - currentSong.StartTime).TotalSeconds : 0;
            var candidates = await OnlineLyrics.SearchCandidatesAsync(title, artist, durSec, opts, ct);
            if (ct.IsCancellationRequested) return;

            if (candidates.Count == 0)
            {
                searchStatusText.Text = I18n.T("lyrics.mgr.no_results");
                return;
            }

            searchStatusText.Text = I18n.F("app.count_items", candidates.Count);
            foreach (var cand in candidates)
            {
                var c = cand;
                var infoCol = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
                string headline = string.IsNullOrWhiteSpace(c.Artist) ? c.TrackTitle : $"{c.TrackTitle} — {c.Artist}";
                var titleBlock = Text(headline, 13, Ink);
                titleBlock.ToolTip = headline;
                infoCol.Children.Add(titleBlock);

                var tags = new List<string> { c.SourceName };
                if (c.DurationMs > 0)
                {
                    var ts = TimeSpan.FromMilliseconds(c.DurationMs);
                    tags.Add($"{(int)ts.TotalMinutes:00}:{ts.Seconds:00}");
                }
                if (c.HasWordByWord) tags.Add(I18n.T("lyrics.mgr.tag_word"));
                else if (c.HasSynced) tags.Add(I18n.T("lyrics.mgr.tag_synced"));
                else tags.Add(I18n.T("lyrics.mgr.tag_plain"));
                if (c.HasTranslation) tags.Add(I18n.T("lyrics.mgr.tag_bilingual"));
                if (!string.IsNullOrWhiteSpace(c.Album)) tags.Add(c.Album);

                infoCol.Children.Add(Text(string.Join(" · ", tags), 11.5, Muted));

                var useBtn = Button(I18n.T("lyrics.mgr.use_match"), () => _ = ApplyCandidateAsync(c, opts), primary: false);
                useBtn.Padding = new Thickness(10, 4, 10, 4);

                resultsPanel.Children.Add(new Border
                {
                    Background = SurfaceElevated,
                    BorderBrush = Divider,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(10, 7, 10, 7),
                    Margin = new Thickness(0, 0, 0, 5),
                    Child = Line(infoCol, useBtn)
                });
            }
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
                searchStatusText.Text = ex.Message;
        }
        finally
        {
            searchBtn.IsEnabled = true;
        }
    }

    private async Task ApplyCandidateAsync(LyricCandidate candidate, LyricSearchOptions opts)
    {
        searchBtn.IsEnabled = false;
        searchStatusText.Text = I18n.T("lyrics.status.matching");
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var match = await OnlineLyrics.FetchCandidateLyricsAsync(candidate, opts, cts.Token);
            if (!match.HasLyrics)
            {
                searchStatusText.Text = I18n.T("lyrics.mgr.no_results");
                return;
            }
            SelectedManualMatch = match;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            searchStatusText.Text = ex.Message;
        }
        finally
        {
            searchBtn.IsEnabled = true;
        }
    }
}