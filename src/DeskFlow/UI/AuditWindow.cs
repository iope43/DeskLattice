using System.Windows;
using System.Windows.Controls;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed class AuditWindow : Flyout
{
    private readonly App app;
    private readonly StackPanel results = new();
    private readonly TextBlock status = Text(I18n.T("audit.scanning"), 13, Muted);
    private readonly Button recycle, refresh;
    private bool busy;
    private readonly List<AuditFinding> selected = [];

    internal AuditWindow(App app) : base(580, I18n.T("audit.title"))
    {
        this.app = app;
        Heading(Title);
        Panel.Children.Add(Scroll(results, Math.Min(420, SystemParameters.WorkArea.Height * .55)));
        refresh = Button(I18n.T("audit.rescan"), () => _ = Load());
        recycle = Button(I18n.T("audit.recycle"), () => _ = Clean(), true);
        Panel.Children.Add(Line(status, Row(refresh, recycle)));
        Loaded += async (_, _) => await Load();
        Closing += (_, e) => { if (busy && !Dispatcher.HasShutdownStarted) e.Cancel = true; };
    }

    private async Task Load(string prefix = "")
    {
        selected.Clear();
        results.Children.Clear();
        status.Text = I18n.T("audit.scanning");
        refresh.IsEnabled = recycle.IsEnabled = false;
        try
        {
            var findings = await AuditService.Scan();
            foreach (var f in findings)
            {
                var item = f.Entry.Item;
                var box = new CheckBox { IsEnabled = f.CanRecycle, VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0, 10, 0) };
                var details = new StackPanel();
                details.Children.Add(Line(Text(Path.GetFileName(item.FilePath), 14), Text(f.Reason, 12, f.CanRecycle ? Accent : Muted)));
                details.Children.Add(Text(item.FilePath, 12, Muted));
                details.Children.Add(Text(f.Detail, 12, Muted));
                var row = new DockPanel { Margin = new(0, 5, 10, 5), ToolTip = $"{item.FilePath}\n{f.Detail}\n{item.TargetPath} {item.Arguments}\n{item.WorkingDir}".Trim() };
                row.Children.Add(box);
                row.Children.Add(details);
                results.Children.Add(row);
                results.Children.Add(new Border { Height = 1, Background = Edge });
                box.Click += (_, _) =>
                {
                    if (box.IsChecked == true) selected.Add(f); else selected.Remove(f);
                    recycle.IsEnabled = selected.Count > 0;
                    status.Text = I18n.F("audit.selected_count", selected.Count);
                };
            }
            status.Text = prefix + (findings.Count == 0 ? I18n.T("audit.clean") : I18n.F("audit.actionable", findings.Count(f => f.CanRecycle)));
        }
        catch (Exception e) { status.Text = I18n.T("audit.failed"); status.ToolTip = e.Message; }
        finally { refresh.IsEnabled = true; }
    }

    private async Task Clean()
    {
        var entries = selected.ToArray();
        if (entries.Length == 0 || busy) return;
        string paths = string.Join("\n", entries.Select(f => f.Entry.Item.FilePath));
        if (MessageBox.Show(this, I18n.F("audit.confirm_body", entries.Length, paths),
            I18n.T("audit.confirm_title"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        busy = true;
        Panel.IsEnabled = false;
        try
        {
            int count = await AuditService.RecycleConfirmed(entries);
            await app.Rescan();
            await Load(I18n.F("audit.recycled_prefix", count));
            if (count < entries.Length) MessageBox.Show(this, I18n.T("audit.partial_warning"));
        }
        catch (Exception e) { MessageBox.Show(this, e.Message, I18n.T("audit.stopped_title")); }
        finally { busy = false; Panel.IsEnabled = true; }
    }
}