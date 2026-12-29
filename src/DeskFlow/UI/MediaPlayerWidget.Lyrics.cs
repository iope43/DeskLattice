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
    private bool autoTranslate;
    private int displayedIndex = -2;
    private int offsetMs;

    private void StopLyrics()
    {
        lyricJob?.Cancel();
        lyricJob?.Dispose();
        lyricJob = null;
        translating = false;
        lyrics = [];
        displayedIndex = -2;
    }

    private async void LoadLyrics(bool translate = false, bool report = false)
    {
        if (lyrics.Length > 0) { displayedIndex = -2; DisplayLine(TimeSpan.MinValue); }
        StopLyrics();
        var song = snapshot;
        if (!song.HasSession || song.Title is "" or "未知曲目") return;
        lyricJob = new CancellationTokenSource();
        var ct = lyricJob.Token;
        try
        {
            var lines = await Task.Run(() => Lyrics.Load(song.Title, song.Artist), ct);
            if (ct.IsCancellationRequested) return;
            lyrics = lines;
            SyncProgressTimer();
            UpdateProgressVisual(DateTime.UtcNow);
            if ((!translate && !autoTranslate) || !lines.Any(x => x.Text.Length > 0 && x.Chinese.Length == 0)) return;
            translating = true;
            var translated = await Lyrics.TranslateAsync(lines, ct);
            if (ct.IsCancellationRequested) return;
            lyrics = translated;
            displayedIndex = -2;
            UpdateProgressVisual(DateTime.UtcNow);
        }
        catch (Exception)
        {
            if (!ct.IsCancellationRequested && translate) autoTranslate = false;
            if (!ct.IsCancellationRequested && (report || translate))
                MessageBox.Show(translate ? "请先启动本机 LibreTranslate（127.0.0.1:5000），并安装中文翻译模型。" :
                    "无法读取歌词，请检查 UTF-8 编码和文件大小。", "DeskLattice");
        }
        finally { if (!ct.IsCancellationRequested) translating = false; }
    }

    private void DisplayLine(TimeSpan position)
    {
        if (lyrics.Length == 0) return;
        int index = position != TimeSpan.MinValue && showLyrics && snapshot.EndTime > snapshot.StartTime ?
            Lyrics.Find(lyrics, position.TotalMilliseconds + offsetMs) : -1;
        if (index == displayedIndex) return;
        displayedIndex = index;
        var line = index >= 0 && lyrics[index].Text.Length > 0 ? lyrics[index] : null;
        ResetTitleMarquee();
        sourceText.Text = line is null ? snapshot.SourceDisplayName : snapshot.Title;
        titleText.FontSize = line is null ? 17.5 : 15;
        titleText.Text = line?.Text ?? snapshot.Title;
        titleText.ToolTip = titleText.Text;
        artistText.Text = line is null ? (string.IsNullOrWhiteSpace(snapshot.Artist) ? snapshot.AlbumTitle : snapshot.Artist)
            : line.Chinese.Length > 0 ? line.Chinese : snapshot.Artist;
        artistText.ToolTip = artistText.Text;
        artistText.Visibility = artistText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ImportLyrics(bool chinese)
    {
        var song = snapshot;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = chinese ? "选择中文译词" : "选择原文或双语歌词",
            Filter = "LRC 歌词 (*.lrc)|*.lrc", CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            string file = dialog.FileName;
            await Task.Run(() => Lyrics.Import(song.Title, song.Artist, file, chinese));
            if (song.TrackKey != snapshot.TrackKey) return;
            showLyrics = true;
            LoadLyrics(report: true);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "DeskLattice"); }
    }

    private void ShowText(MediaSnapshot song)
    {
        var body = new StackPanel { Margin = new Thickness(20, 10, 20, 20) };
        FrameworkElement? current = null;
        for (int i = 0; i < lyrics.Length; i++)
        {
            var line = lyrics[i];
            if (line.Text.Length == 0) continue;
            var original = new TextBlock
            {
                Text = line.Text, TextWrapping = TextWrapping.Wrap, FontSize = 16,
                Foreground = i == displayedIndex ? SurfaceKit.HighlightBlue : SurfaceKit.Ink,
                Margin = new Thickness(0, 12, 0, 0)
            };
            if (i == displayedIndex) current = original;
            body.Children.Add(original);
            if (line.Chinese.Length > 0) body.Children.Add(new TextBlock
            {
                Text = line.Chinese, TextWrapping = TextWrapping.Wrap, FontSize = 14,
                Foreground = SurfaceKit.Muted, Margin = new Thickness(0, 3, 0, 0)
            });
        }
        var view = new Window
        {
            Title = song.Title + " · DeskLattice", Width = Math.Min(420, SystemParameters.WorkArea.Width),
            Height = Math.Min(560, SystemParameters.WorkArea.Height),
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = SurfaceKit.Surface,
            Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        view.Loaded += (_, _) => current?.BringIntoView();
        view.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) view.Close(); };
        view.Show();
    }

    private void AddLyricsMenu(ContextMenu menu)
    {
        var song = snapshot;
        var group = new MenuItem { Header = "歌词", InputGestureText = translating ? "翻译中…" :
            song.EndTime <= song.StartTime ? "无播放进度" : lyrics.Length == 0 ? "导入 LRC" :
            !showLyrics ? "已关闭" : lyrics.Any(x => x.Chinese.Length > 0) ? "双语" : "原文" };
        void Add(string text, Action action, bool enabled = true, bool check = false)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled, IsChecked = check };
            item.Click += (_, _) => { if (song.TrackKey == snapshot.TrackKey) action(); };
            group.Items.Add(item);
        }
        bool ready = lyrics.Length > 0;
        bool named = song.Title is not ("" or "未知曲目");
        Add("显示歌词", () => { showLyrics = !showLyrics; SyncProgressTimer(); UpdateProgressVisual(DateTime.UtcNow); }, ready, showLyrics && ready);
        Add("查看全文", () => ShowText(song), ready);
        Add("导入原文或双语…", () => ImportLyrics(false), named);
        Add("导入中文译词…", () => ImportLyrics(true), ready);
        Add("本机自动翻译 · 本次运行", () =>
        {
            autoTranslate = !autoTranslate;
            showLyrics = true;
            LoadLyrics(translate: autoTranslate);
        }, true, autoTranslate);
        Add("打开歌词目录", () =>
        {
            try
            {
                Directory.CreateDirectory(Lyrics.Folder);
                Process.Start(new ProcessStartInfo(Lyrics.Folder) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(ex.Message, "DeskLattice"); }
        });
        Add("重新加载", () => LoadLyrics(report: true), named);
        if (ready)
        {
            group.Items.Add(new Separator());
            void Shift(int ms) { offsetMs = Math.Clamp(ms, -10000, 10000); UpdateProgressVisual(DateTime.UtcNow); }
            Add("提前 0.5 秒", () => Shift(offsetMs + 500));
            Add("延后 0.5 秒", () => Shift(offsetMs - 500));
            Add($"重置偏移（{offsetMs / 1000.0:+0.0;-0.0;0} 秒）", () => Shift(0), offsetMs != 0);
        }
        menu.Items.Add(group);
        if (song.SourceDisplayName == "Spotify")
        {
            var liked = new MenuItem { Header = "打开已点赞歌曲", InputGestureText = "Spotify ↗" };
            liked.Click += (_, _) =>
            {
                try { Process.Start(new ProcessStartInfo("spotify:collection:tracks") { UseShellExecute = true }); }
                catch
                {
                    try { Process.Start(new ProcessStartInfo("https://open.spotify.com/collection/tracks") { UseShellExecute = true }); }
                    catch (Exception ex) { MessageBox.Show(ex.Message, "DeskLattice"); }
                }
            };
            menu.Items.Add(liked);
        }
    }
}