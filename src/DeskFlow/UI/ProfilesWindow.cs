using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed class ProfilesWindow : Flyout
{
    private readonly App app;
    private readonly StackPanel list = new();

    internal ProfilesWindow(App app) : base(440, "布局存档")
    {
        this.app = app;
        Heading("布局存档");
        Panel.Children.Add(Scroll(list, 360));
        var add = Button("+ 保存当前布局", () => app.SaveProfileAs(), true);
        var bar = Line(new Border(), add);
        bar.Margin = new(0, 12, 0, 0);
        Panel.Children.Add(bar);
        Reload();
    }

    internal void Reload()
    {
        list.Children.Clear();
        string? active = app.Document.ActiveProfileId;

        list.Children.Add(SectionLabel("内置方案"));
        list.Children.Add(BuiltInRow("画廊留白（上下三栏）", ProfileService.BuiltInGalleryId, active == ProfileService.BuiltInGalleryId));
        list.Children.Add(BuiltInRow("顶栏卷起（纯享壁纸）", ProfileService.BuiltInRibbonId, active == ProfileService.BuiltInRibbonId));

        list.Children.Add(new Border { Height = 1, Background = Divider, Margin = new(0, 8, 0, 8) });
        list.Children.Add(SectionLabel("我的存档"));

        if (app.Document.Profiles.Count == 0)
        {
            var empty = Text("尚未保存自定义存档", 12.5, Muted);
            empty.Margin = new(4, 8, 4, 8);
            list.Children.Add(empty);
            return;
        }

        foreach (var p in app.Document.Profiles.ToArray())
            list.Children.Add(UserRow(p, active == p.Id));
    }

    private static TextBlock SectionLabel(string title)
    {
        var tb = Text(title, 11.5, Muted);
        tb.Margin = new(2, 2, 2, 6);
        return tb;
    }

    private Border BuiltInRow(string name, string id, bool isActive)
    {
        var left = Row(Text(name, 13.5, Ink));
        var apply = Button(isActive ? "已应用" : "切换", () => app.ApplyProfile(id), isActive);
        apply.Padding = new(10, 4, 10, 4);
        var row = Line(left, apply);
        return WrapCard(row, isActive);
    }

    private Border UserRow(LayoutProfile p, bool isActive)
    {
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(Text(p.Name, 13.5, Ink));
        info.Children.Add(Text($"{p.UpdatedAtUtc.ToLocalTime():MM/dd HH:mm}  ·  {p.Fences.Count} 分区", 11.5, Muted));

        var actions = Row();
        var apply = Button(isActive ? "当前" : "切换", () => app.ApplyProfile(p.Id), isActive);
        apply.Padding = new(9, 4, 9, 4);
        var update = Button("覆盖", () =>
        {
            ProfileService.Overwrite(app.Document, p.Id);
            app.Apply();
            Reload();
        });
        update.Padding = new(8, 4, 8, 4);
        var more = Button("···", () => { });
        more.Padding = new(7, 4, 7, 4);
        var menu = new ContextMenu();
        var rename = new MenuItem { Header = "重命名…" };
        rename.Click += (_, _) =>
        {
            if (EditorDialog.NameOf("重命名存档", p.Name) is { } next && ProfileService.Rename(app.Document, p.Id, next))
            {
                app.Apply();
                Reload();
            }
        };
        var delete = new MenuItem { Header = "删除存档" };
        delete.Click += (_, _) =>
        {
            if (ProfileService.Delete(app.Document, p.Id))
            {
                app.Apply();
                Reload();
            }
        };
        menu.Items.Add(rename);
        menu.Items.Add(delete);
        more.ContextMenu = menu;
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.IsOpen = true; };

        actions.Children.Add(apply);
        actions.Children.Add(update);
        actions.Children.Add(more);

        return WrapCard(Line(info, actions), isActive);
    }

    private static Border WrapCard(UIElement child, bool active) => new()
    {
        Child = child,
        CornerRadius = new(9),
        Background = active ? SurfaceElevated : Over,
        BorderBrush = active ? Ink : Edge,
        BorderThickness = new(1),
        Padding = new(11, 6, 9, 6),
        Margin = new(0, 0, 0, 6)
    };
}
