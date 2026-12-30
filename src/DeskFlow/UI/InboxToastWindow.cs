using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed class InboxToastWindow : Flyout
{
    private readonly App app;
    private readonly bool toast;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(9) };

    internal InboxToastWindow(App app, bool automatic) : base(420, I18n.T("inbox.title"))
    {
        this.app = app;
        toast = automatic;
        if (toast)
        {
            Topmost = true;
            ShowActivated = false;
            Anchor();
            timer.Tick += (_, _) => Close();
            MouseEnter += (_, _) => timer.Stop();
            MouseLeave += (_, _) => timer.Start();
            Closed += (_, _) => timer.Stop();
            timer.Start();
        }
        Reload();
    }

    internal void Reload()
    {
        Panel.Children.Clear();
        var ids = app.Document.Inbox.Where(app.Active.ContainsKey).Reverse().ToArray();
        if (ids.Length == 0 && IsVisible) { Close(); return; }
        Heading(ids.Length > 0 ? $"{I18n.T("inbox.title")}   {ids.Length}" : I18n.T("inbox.title"));
        var stack = new StackPanel();
        if (ids.Length == 0) stack.Children.Add(Text(I18n.T("inbox.empty"), 13, Muted));
        foreach (var id in ids.Take(toast ? 2 : int.MaxValue))
        {
            var item = app.Document.Items[id];
            var suggestion = app.Editor.Suggest(item);
            var games = app.Document.Bundles.Values.Where(b => b.Mode != "suite" && b.PrimaryItemId != id &&
                app.Active.ContainsKey(b.PrimaryItemId) && (b.Mode == "paired" || app.Editor.Games?.OrderedBundleIds.Contains(b.Id) == true))
                .OrderByDescending(b => RuleEngine.MatchesGame(app.Document.Items[b.PrimaryItemId], item)).ToList();
            var title = Text(item.DisplayName, 14);
            title.ToolTip = item.FilePath;
            var image = SurfaceKit.Icon(app, id, 24);
            image.Margin = new(0, 0, 9, 0);
            var top = new DockPanel();
            top.Children.Add(image);
            top.Children.Add(title);
            var choice = Button(I18n.F("inbox.move_to", I18n.CategoryTitle(suggestion)), () => app.Change(ed => ed.Place(id, suggestion)), true);
            var actions = Row(choice);
            if (games.FirstOrDefault() is { } match && RuleEngine.MatchesGame(app.Document.Items[match.PrimaryItemId], item))
            {
                var bind = Button(I18n.F("inbox.bind_to", app.Document.Items[match.PrimaryItemId].DisplayName), () => app.Change(ed => ed.Attach(match, id)));
                bind.MaxWidth = 170;
                bind.ToolTip = app.Document.Items[match.PrimaryItemId].DisplayName;
                actions.Children.Add(bind);
            }
            var more = Button("···", () => { });
            more.ContextMenu = new ContextMenu();
            foreach (var f in app.Document.Fences)
                more.ContextMenu.Items.Add(Command(I18n.F("inbox.move_to", I18n.CategoryTitle(f)), () => app.Change(ed => ed.Place(id, f))));
            foreach (var b in games)
                more.ContextMenu.Items.Add(Command(I18n.F("inbox.bind_to", app.Document.Items[b.PrimaryItemId].DisplayName), () => app.Change(ed => ed.Attach(b, id))));
            more.Click += (_, _) => { timer.Stop(); more.ContextMenu.PlacementTarget = more; more.ContextMenu.IsOpen = true; };
            actions.Children.Add(more);
            stack.Children.Add(top);
            stack.Children.Add(Line(new Border(), actions));
        }
        Panel.Children.Add(Scroll(stack, 330));
        if (ids.Length > 1)
            Panel.Children.Add(Line(Button(I18n.T("inbox.confirm_all"), () => app.Change(_ => app.Document.Inbox.Clear())),
                toast ? Button(I18n.T("inbox.view_all"), () => app.OpenInbox()) : new Border()));
    }

    private static MenuItem Command(string title, Action action)
    {
        var menu = new MenuItem { Header = title };
        menu.Click += (_, _) => action();
        return menu;
    }
}