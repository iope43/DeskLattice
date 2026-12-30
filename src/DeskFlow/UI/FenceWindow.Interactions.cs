using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DeskFlow.Services;
using Microsoft.Win32;

namespace DeskFlow.UI;

public partial class FenceWindow
{
    private static App Desk => (App)Application.Current;
    private Border? armed;
    private Point origin;
    private static readonly string DragKey = "DeskFlow." + Guid.NewGuid().ToString("N");
    private sealed record Source(string Id, BundleRecord? Bundle, bool Dock, BundleRecord? Parent);
    private static Source? dragging;
    private Border? marker;
    private Brush? previous;
    private enum DropMode { Move, Attach, Dock }
    private sealed record Destination(DropMode Mode, string? Before, BundleRecord? Target);

    private static MenuItem ActionItem(string title, Action click)
    {
        var item = new MenuItem { Header = title, Padding = new(6, 5, 8, 5) };
        item.Click += (_, _) => click();
        return item;
    }

    private ContextMenu BuildHeaderMenu()
    {
        var m = new ContextMenu();
        m.Items.Add(ActionItem(I18n.T("tray.search"), Desk.ShowSearch));
        m.Items.Add(ActionItem(I18n.T("tray.inbox"), () => Desk.OpenInbox()));
        m.Items.Add(ActionItem(I18n.T("audit.title"), Desk.Audit));
        m.Items.Add(new Separator());
        m.Items.Add(BuildProfilesSubmenu());
        m.Items.Add(ActionItem(I18n.T("menu.new_fence"), Desk.AddFence));
        m.Items.Add(ActionItem(I18n.T("menu.rename_ellipsis"), () =>
        {
            if (EditorDialog.NameOf(I18n.T("dialog.rename_fence_title"), I18n.CategoryTitle(fence)) is { } title)
                Desk.Change(_ => fence.Title = title);
        }));
        if (layout.Fences.Count > 1) m.Items.Add(ActionItem(I18n.T("menu.delete_fence"), () => Desk.RemoveFence(fence, this)));
        m.Items.Add(new Separator());
        m.Items.Add(ActionItem(I18n.T("tray.settings"), Desk.OpenSettings));
        m.Items.Add(ActionItem(Desk.IsTakeoverActive ? I18n.T("menu.restore_native_icons") : I18n.T("settings.hide_native"),
            () => Desk.SetNative(!Desk.IsTakeoverActive)));
        var more = new MenuItem { Header = I18n.T("menu.desktop_submenu") };
        more.Items.Add(ActionItem(I18n.T("menu.rescan"), () => _ = Desk.Rescan()));
        more.Items.Add(ActionItem(I18n.T("tray.reset_fence_pos"), Desk.ResetPositions));
        more.Items.Add(ActionItem(layout.Settings.HostMode == HostMode.DesktopZOrder ? I18n.T("menu.cancel_bottom") : I18n.T("tray.desktop_bottom"),
            () => Desk.SetMode(layout.Settings.HostMode != HostMode.DesktopZOrder)));
        more.Items.Add(ActionItem(layout.Settings.ShowBorders ? I18n.T("menu.hide_borders") : I18n.T("menu.show_borders"),
            () => { Desk.Options.ShowBorders = !Desk.Options.ShowBorders; Desk.Apply(); }));
        m.Items.Add(more);
        m.Items.Add(ActionItem(I18n.T("tray.exit"), () => _ = Desk.RequestExitAsync()));
        return m;
    }

    private MenuItem BuildProfilesSubmenu()
    {
        var sub = new MenuItem { Header = I18n.T("tray.profiles") };
        string? active = layout.ActiveProfileId;

        var gallery = ActionItem(I18n.T("layout.gallery_preset"), () => Desk.ApplyProfile(ProfileService.BuiltInGalleryId));
        gallery.IsChecked = active == ProfileService.BuiltInGalleryId;
        var ribbon = ActionItem(I18n.T("layout.ribbon_preset"), () => Desk.ApplyProfile(ProfileService.BuiltInRibbonId));
        ribbon.IsChecked = active == ProfileService.BuiltInRibbonId;
        sub.Items.Add(gallery);
        sub.Items.Add(ribbon);

        var visible = ProfileService.Visible(layout).ToArray();
        if (visible.Length > 0)
        {
            sub.Items.Add(new Separator());
            foreach (var p in visible)
            {
                var id = p.Id;
                var item = ActionItem(p.Name, () => Desk.ApplyProfile(id));
                item.IsChecked = active == id;
                sub.Items.Add(item);
            }
        }

        sub.Items.Add(new Separator());
        sub.Items.Add(ActionItem(I18n.T("tray.save_profile_as"), Desk.SaveProfileAs));
        if (active is not null && visible.Any(p => p.Id == active))
            sub.Items.Add(ActionItem(I18n.T("tray.overwrite_profile"), Desk.OverwriteActiveProfile));
        sub.Items.Add(ActionItem(I18n.T("tray.manage_profiles"), Desk.OpenProfiles));
        return sub;
    }

    private ContextMenu ItemMenu(Source source)
    {
        string id = source.Id;
        var m = new ContextMenu();
        var b = source.Bundle;
        if (b?.Mode != "suite") m.Items.Add(ActionItem(I18n.T("app.open"), () => Desk.Launch(id)));
        if (source.Parent is { } parent)
            m.Items.Add(ActionItem(I18n.T("menu.detach_companion"), () => Desk.Change(ed => ed.Detach(parent, id))));
        if (b is { Mode: "paired" })
        {
            m.Items.Add(ActionItem(I18n.T("stage.pair_launch_icon"), () => Desk.Launch(id, true)));
            m.Items.Add(ActionItem(I18n.T("menu.edit_chain"), () => { if (EditorDialog.Chain(layout, b)) Desk.RefreshItems(); }));
        }
        if (b != null)
        {
            bool suite = b.Mode == "suite";
            var members = new MenuItem { Header = suite ? I18n.T("menu.add_member_group") : I18n.T("menu.add_companion_group") };
            members.Items.Add(ActionItem(I18n.T("menu.pick_existing"), () => PickMembers(b, false)));
            members.Items.Add(ActionItem(I18n.T("menu.pick_external"), async () =>
            {
                var pick = new OpenFileDialog { Multiselect = true, DereferenceLinks = false, CheckFileExists = true };
                if (pick.ShowDialog() == true) await Desk.Import(pick.FileNames, fence, b, false);
            }));
            m.Items.Add(members);
            if (b.Mode != "single")
            {
                var remove = new MenuItem { Header = suite ? I18n.T("menu.remove_member") : I18n.T("menu.detach_companion") };
                foreach (var member in (suite ? LayoutEditor.Members(b) : b.CompanionItemIds).Where(layout.Items.ContainsKey))
                    remove.Items.Add(ActionItem(layout.Items[member].DisplayName, () => Desk.Change(ed => ed.Detach(b, member))));
                m.Items.Add(remove);
            }
            if (suite)
            {
                m.Items.Add(ActionItem(I18n.T("menu.rename_suite"), () =>
                {
                    if (EditorDialog.NameOf(I18n.T("dialog.suite_name"), b.Title ?? "") is { } name) Desk.Change(_ => b.Title = name);
                }));
                m.Items.Add(ActionItem(I18n.T("menu.dissolve_suite"), () => Desk.Change(ed => ed.Dissolve(b))));
            }
            if (b.Mode == "single") m.Items.Add(ActionItem(I18n.T("menu.group_suite"), () => PickMembers(b, true)));
        }
        if (b?.Mode != "suite")
        {
            var share = new MenuItem { Header = I18n.T("menu.bind_game") };
            foreach (var game in layout.Bundles.Values.Where(x => x.Mode != "suite" && x.PrimaryItemId != id &&
                !x.CompanionItemIds.Contains(id) && Desk.Active.ContainsKey(x.PrimaryItemId) &&
                (x.Mode == "paired" || Desk.Editor.Games?.OrderedBundleIds.Contains(x.Id) == true)))
                share.Items.Add(ActionItem(layout.Items[game.PrimaryItemId].DisplayName, () => Desk.Change(ed => ed.Attach(game, id))));
            if (share.Items.Count > 0) m.Items.Add(share);
        }
        m.Items.Add(new Separator());
        if (source.Dock) m.Items.Add(ActionItem(I18n.T("menu.undock_game"), () => Desk.Change(ed => ed.Place(id, fence))));
        else if (Desk.Editor.Games != null && b?.Mode is null or "single")
            m.Items.Add(ActionItem(I18n.T("menu.dock_game"), () => Desk.Change(ed => ed.Dock(id))));
        var move = new MenuItem { Header = source.Parent != null ? I18n.T("menu.place_also_to") : I18n.T("menu.move_to_fence") };
        foreach (var dest in layout.Fences)
            move.Items.Add(ActionItem(I18n.CategoryTitle(dest), () => Desk.Change(ed =>
            {
                if (b != null) ed.Move(b, dest);
                else ed.Place(id, dest);
            })));
        m.Items.Add(move);
        if (b?.Mode != "suite" && layout.Items[id].IsExternal)
            m.Items.Add(ActionItem(I18n.T("menu.remove_external"), () => Desk.ForgetExternal(id)));
        return m;
    }

    private void PickMembers(BundleRecord b, bool create)
    {
        var candidates = Desk.Active.Keys.Where(id => !LayoutEditor.Members(b).Contains(id) && Desk.Editor.Primary(id)?.Mode != "paired");
        var picked = EditorDialog.Pick(Desk, I18n.T("dialog.pick_apps"), candidates);
        if (picked.Count == 0) return;
        if (create)
        {
            if (EditorDialog.NameOf(I18n.T("dialog.suite_name"), "") is { } name) Desk.Change(ed => ed.Group(b, name, picked));
        }
        else Desk.Change(ed => { foreach (var id in picked) ed.Attach(b, id); });
    }

    private Border Draggable(Border tile, string id, BundleRecord? bundle, bool dock = false, BundleRecord? parent = null)
    {
        var source = new Source(id, bundle, dock, parent);
        tile.Tag = source;
        tile.ContextMenu = new ContextMenu();
        tile.ContextMenuOpening += (_, e) =>
        {
            if (e.Handled) return;
            tile.ContextMenu = ItemMenu(source);
            e.Handled = true;
            tile.ContextMenu.PlacementTarget = tile;
            tile.ContextMenu.IsOpen = true;
        };
        tile.PreviewMouseLeftButtonDown += (_, e) => { origin = e.GetPosition(this); armed = tile; };
        tile.PreviewMouseMove += (_, e) =>
        {
            if (armed != tile || e.LeftButton != MouseButtonState.Pressed) return;
            var delta = e.GetPosition(this) - origin;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            armed = null;
            dragging = source;
            try { DragDrop.DoDragDrop(tile, new DataObject(DragKey, id), DragDropEffects.Move | DragDropEffects.Link); }
            finally { dragging = null; ClearMarker(); }
        };
        return tile;
    }

    private void ClearMarker()
    {
        if (marker != null) marker.Background = previous;
        marker = null;
        HeaderBar.Background = SurfaceKit.ColorBrush("#01000000");
        Frame.BorderBrush = layout.Settings.ShowBorders ? BrushesForFence.Line : Brushes.Transparent;
    }

    private Destination? Locate(DragEventArgs e)
    {
        ClearMarker();
        if (dragging is null ? !e.Data.GetDataPresent(DataFormats.FileDrop) : !e.Data.GetDataPresent(DragKey)) return null;
        Frame.BorderBrush = SurfaceKit.ColorBrush("#CCFFFFFF");
        if (e.GetPosition(this).Y < MonitorLayoutService.Header && fence.Id == "game")
        {
            if (dragging?.Bundle?.Mode is "suite" or "paired") return null;
            HeaderBar.Background = SurfaceKit.ColorBrush("#28FFFFFF");
            var target = Dock.Children.OfType<Border>().FirstOrDefault(t => e.GetPosition(t).X < t.ActualWidth / 2);
            return new(DropMode.Dock, (target?.Tag as Source)?.Id, null);
        }
        foreach (var tile in Tiles.Children.OfType<Border>())
        {
            if (tile.Tag is not Source { Bundle: { } b }) continue;
            Point pt = e.GetPosition(tile);
            if (pt.Y < 0 || pt.Y > tile.ActualHeight || pt.X < 0 || pt.X > tile.ActualWidth) continue;
            marker = tile;
            previous = tile.Background;
            bool middle = pt.X > tile.ActualWidth * .23 && pt.X < tile.ActualWidth * .77;
            if (middle && (b.Mode is "paired" or "suite" || fence.Id == "game") &&
                dragging?.Bundle?.Mode is not ("paired" or "suite") && dragging?.Id != b.PrimaryItemId)
            {
                tile.Background = SurfaceKit.ColorBrush("#3CFFFFFF");
                return new(DropMode.Attach, null, b);
            }
            bool after = pt.X > tile.ActualWidth / 2;
            var line = new LinearGradientBrush();
            line.StartPoint = new(after ? 1 : 0, 0);
            line.EndPoint = new(after ? 0 : 1, 0);
            line.GradientStops.Add(new(Color.FromArgb(230, 245, 245, 247), 0));
            line.GradientStops.Add(new(Colors.Transparent, .08));
            tile.Background = line;
            int next = fence.OrderedBundleIds.IndexOf(b.Id) + (after ? 1 : 0);
            return new(DropMode.Move, fence.OrderedBundleIds.ElementAtOrDefault(next), null);
        }
        return new(DropMode.Move, null, null);
    }

    private void EnableDrops()
    {
        AllowDrop = true;
        long lastScroll = 0;
        PreviewDragOver += (_, e) =>
        {
            var position = e.GetPosition(Body);
            if (Body.Child is ScrollViewer scroll && Environment.TickCount64 - lastScroll > 75 && position.Y > 0)
            {
                if (position.Y < 22) scroll.LineUp();
                else if (position.Y > Body.ActualHeight - 22) scroll.LineDown();
                lastScroll = Environment.TickCount64;
            }
            var dest = Locate(e);
            e.Handled = true;
            e.Effects = dest is null ? DragDropEffects.None : dragging == null
                ? (e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy)
                : dest.Mode == DropMode.Attach ? DragDropEffects.Link : DragDropEffects.Move;
        };
        PreviewDragLeave += (_, _) => ClearMarker();
        PreviewDrop += async (_, e) =>
        {
            var dest = Locate(e);
            ClearMarker();
            e.Handled = true;
            e.Effects = DragDropEffects.None;
            if (dest == null) return;
            if (dragging is { } source)
            {
                e.Effects = dest.Mode == DropMode.Attach ? DragDropEffects.Link : DragDropEffects.Move;
                Desk.Change(ed =>
                {
                    if (dest.Target != null) ed.Attach(dest.Target, source.Id);
                    else if (dest.Mode == DropMode.Dock) ed.Dock(source.Id, dest.Before);
                    else if (source.Bundle != null) ed.Move(source.Bundle, fence, dest.Before);
                    else ed.Place(source.Id, fence, dest.Before);
                });
            }
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                // The shell must never interpret this drop as a request to move originals.
                e.Effects = e.AllowedEffects.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : e.AllowedEffects & DragDropEffects.Copy;
                if (e.Effects != DragDropEffects.None) await Desk.Import(files, fence, dest.Target, dest.Mode == DropMode.Dock);
            }
        };
    }
}
