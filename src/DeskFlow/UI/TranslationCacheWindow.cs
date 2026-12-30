using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed class TranslationCacheWindow : Flyout
{
    private readonly TextBlock summaryText;
    private readonly StackPanel listPanel;
    private readonly Button clearAllBtn;

    internal bool Changed { get; private set; }

    internal TranslationCacheWindow() : base(520, I18n.T("trans.cache.title"))
    {
        Heading(I18n.T("trans.cache.title"));

        summaryText = Text("", 13, Muted);
        summaryText.Margin = new Thickness(0, 0, 0, 10);
        Panel.Children.Add(summaryText);

        listPanel = new StackPanel();
        Panel.Children.Add(Scroll(listPanel, 340));

        var openFolderBtn = Button(I18n.T("trans.cache.open_folder"), () =>
        {
            try
            {
                Directory.CreateDirectory(TranslationCache.DefaultFolder);
                Process.Start(new ProcessStartInfo(TranslationCache.DefaultFolder) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, I18n.T("app.title")); }
        });

        clearAllBtn = Button(I18n.T("trans.cache.clear_all"), ClearAll);
        clearAllBtn.Margin = new Thickness(8, 0, 0, 0);

        var closeBtn = Button(I18n.T("app.close"), Close, primary: true);
        closeBtn.IsCancel = true;

        var footer = Line(Row(openFolderBtn, clearAllBtn), closeBtn);
        footer.Margin = new Thickness(0, 12, 0, 0);
        Panel.Children.Add(footer);

        Render();
    }

    private void Render()
    {
        var summary = TranslationCache.GetSummary();
        summaryText.Text = I18n.F("trans.cache.summary", summary.SongCount, summary.EntryCount, TranslationCache.FormatBytes(summary.TotalBytes));
        clearAllBtn.IsEnabled = summary.EntryCount > 0;
        listPanel.Children.Clear();

        if (summary.Items.Count == 0)
        {
            var empty = Text(I18n.T("trans.cache.empty"), 13, Muted);
            empty.Margin = new Thickness(4, 18, 4, 18);
            listPanel.Children.Add(empty);
            return;
        }

        foreach (var item in summary.Items)
        {
            var entry = item;
            var left = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            string headline = string.IsNullOrWhiteSpace(entry.Artist) ? entry.Title : $"{entry.Title} — {entry.Artist}";
            var titleBlock = Text(headline, 13, Ink);
            titleBlock.ToolTip = headline;
            left.Children.Add(titleBlock);

            string langName = I18n.GetLanguageInfo(entry.TargetLang).NativeName;
            string meta = $"{langName} · {I18n.F("trans.cache.lines_count", entry.LineCount)} · {TranslationCache.FormatBytes(entry.SizeBytes)}";
            if (!string.IsNullOrWhiteSpace(entry.Provider))
                meta += $" · {entry.Provider}";
            left.Children.Add(Text(meta, 11.5, Muted));

            var delBtn = Button(I18n.T("app.delete"), () =>
            {
                if (TranslationCache.DeleteEntryFile(entry.FilePath))
                {
                    Changed = true;
                    Render();
                }
            });
            delBtn.Padding = new Thickness(10, 4, 10, 4);

            var row = Line(left, delBtn);
            listPanel.Children.Add(new Border
            {
                Background = SurfaceElevated,
                BorderBrush = Divider,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Child = row
            });
        }
    }

    private void ClearAll()
    {
        var summary = TranslationCache.GetSummary();
        if (summary.EntryCount == 0) return;
        if (MessageBox.Show(this, I18n.F("trans.cache.clear_confirm", summary.EntryCount),
                I18n.T("trans.cache.title"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        TranslationCache.ClearAll();
        Changed = true;
        Render();
    }
}