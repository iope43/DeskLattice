using System.Windows;
using System.Windows.Controls;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed class AuditWindow : Flyout
{
    private readonly App app;
    private readonly StackPanel results = new();
    private readonly TextBlock status = Text("正在检查…", 13, Muted);
    private readonly Button recycle, refresh;
    private bool busy;
    private readonly List<AuditFinding> selected = [];

    internal AuditWindow(App app) : base(580, "桌面体检")
    {
        this.app = app;
        Heading(Title);
        Panel.Children.Add(Scroll(results, Math.Min(420, SystemParameters.WorkArea.Height * .55)));
        refresh = Button("重新检查", () => _ = Load());
        recycle = Button("移入回收站", () => _ = Clean(), true);
        Panel.Children.Add(Line(status, Row(refresh, recycle)));
        Loaded += async (_, _) => await Load();
        Closing += (_, e) => { if (busy && !Dispatcher.HasShutdownStarted) e.Cancel = true; };
    }

    private async Task Load(string prefix = "")
    {
        selected.Clear();
        results.Children.Clear();
        status.Text = "正在检查…";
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
                    status.Text = $"已选 {selected.Count} 项";
                };
            }
            status.Text = prefix + (findings.Count == 0 ? "未发现问题" : $"可处理 {findings.Count(f => f.CanRecycle)} 项");
        }
        catch (Exception e) { status.Text = "检查失败"; status.ToolTip = e.Message; }
        finally { refresh.IsEnabled = true; }
    }

    private async Task Clean()
    {
        var entries = selected.ToArray();
        if (entries.Length == 0 || busy) return;
        string paths = string.Join("\n", entries.Select(f => f.Entry.Item.FilePath));
        if (MessageBox.Show(this, $"将以下 {entries.Length} 个快捷方式移入系统回收站？\n\n{paths}",
            "确认清理", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        busy = true;
        Panel.IsEnabled = false;
        try
        {
            int count = await AuditService.RecycleConfirmed(entries);
            await app.Rescan();
            await Load($"已回收 {count} 项 · ");
            if (count < entries.Length) MessageBox.Show(this, "部分项目已变化或系统未确认回收，请复查。");
        }
        catch (Exception e) { MessageBox.Show(this, e.Message, "清理已停止"); }
        finally { busy = false; Panel.IsEnabled = true; }
    }
}
