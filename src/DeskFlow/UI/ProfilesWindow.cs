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

    internal ProfilesWindow(App app) : base(460, I18n.T("profiles.title"))
    {
        this.app = app;
        Heading(I18n.T("profiles.title"));
        Panel.Children.Add(Scroll(list, 360));
        var add = Button(I18n.T("profiles.save_current"), () => app.SaveProfileAs(), true);
        var bar = Line(new Border(), add);
        bar.Margin = new(0, 12, 0, 0);
        Panel.Children.Add(bar);
        Reload();
    }

    internal void Reload()
    {
        list.Children.Clear();
        string? active = app.Document.ActiveProfileId;

        if (ProfileService.Scope(app.Document) is null)
        {
            list.Children.Add(SectionLabel(I18n.T("profiles.builtin")));
            list.Children.Add(BuiltInRow(I18n.T("layout.gallery_preset"), ProfileService.BuiltInGalleryId, active == ProfileService.BuiltInGalleryId));
            list.Children.Add(BuiltInRow(I18n.T("layout.ribbon_preset"), ProfileService.BuiltInRibbonId, active == ProfileService.BuiltInRibbonId));
            list.Children.Add(new Border { Height = 1, Background = Divider, Margin = new(0, 8, 0, 8) });
        }
        var visible = ProfileService.Visible(app.Document).ToArray();
        list.Children.Add(SectionLabel(I18n.F("profiles.mine", ProfileService.LayoutName(app.Document))));

        if (visible.Length == 0)
        {
            var empty = Text(I18n.T("profiles.empty"), 12.5, Muted);
            empty.Margin = new(4, 8, 4, 8);
            list.Children.Add(empty);
            return;
        }

        foreach (var p in visible)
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
        var apply = Button(isActive ? I18n.T("profiles.applied") : I18n.T("profiles.switch"), () => app.ApplyProfile(id), isActive);
        apply.Padding = new(10, 4, 10, 4);
        var row = Line(left, apply);
        return WrapCard(row, isActive);
    }

    private Border UserRow(LayoutProfile p, bool isActive)
    {
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(Text(p.Name, 13.5, Ink));
        info.Children.Add(Text($"{p.UpdatedAtUtc.ToLocalTime():MM/dd HH:mm}" + (p.Sidebar is null ? $"  ·  {I18n.F("profiles.fences_count", p.Fences.Count)}" : ""), 11.5, Muted));

        var actions = Row();
        var apply = Button(isActive ? I18n.T("profiles.current") : I18n.T("profiles.switch"), () => app.ApplyProfile(p.Id), isActive);
        apply.Padding = new(9, 4, 9, 4);
        apply.IsEnabled = p.Sidebar is null || !app.Document.Stage.LockPositions;
        var update = Button(I18n.T("profiles.overwrite"), () =>
        {
            ProfileService.Overwrite(app.Document, p.Id);
            app.Apply();
            Reload();
        });
        update.Padding = new(8, 4, 8, 4);
        var more = Button("···", () => { });
        more.Padding = new(7, 4, 7, 4);
        var menu = new ContextMenu();
        var rename = new MenuItem { Header = I18n.T("menu.rename_ellipsis") };
        rename.Click += (_, _) =>
        {
            if (EditorDialog.NameOf(I18n.T("profiles.rename_title"), p.Name) is { } next && ProfileService.Rename(app.Document, p.Id, next))
            {
                app.Apply();
                Reload();
            }
        };
        var delete = new MenuItem { Header = I18n.T("profiles.delete") };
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