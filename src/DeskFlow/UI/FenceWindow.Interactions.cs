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
        m.Items.Add(ActionItem("速启", Desk.ShowSearch));
        m.Items.Add(ActionItem("收件箱", () => Desk.OpenInbox()));
        m.Items.Add(ActionItem("桌面体检", Desk.Audit));
        m.Items.Add(new Separator());
        m.Items.Add(BuildProfilesSubmenu());
        m.Items.Add(ActionItem("新建分区…", Desk.AddFence));
        m.Items.Add(ActionItem("重命名…", () =>
        {
            if (EditorDialog.NameOf("重命名分区", fence.Title) is { } title)
                Desk.Change(_ => fence.Title = title);
        }));
        if (layout.Fences.Count > 1) m.Items.Add(ActionItem("删除分区…", () => Desk.RemoveFence(fence, this)));
        m.Items.Add(new Separator());
        m.Items.Add(ActionItem("设置…", Desk.OpenSettings));
        m.Items.Add(ActionItem(Desk.IsTakeoverActive ? "还原原生桌面图标" : "隐藏原生桌面图标",
            () => Desk.SetNative(!Desk.IsTakeoverActive)));
        var more = new MenuItem { Header = "桌面" };
        more.Items.Add(ActionItem("重新扫描", () => _ = Desk.Rescan()));
        more.Items.Add(ActionItem("上下留白重置", Desk.ResetPositions));
        more.Items.Add(ActionItem(layout.Settings.HostMode == HostMode.DesktopZOrder ? "取消贴底" : "桌面贴底",
            () => Desk.SetMode(layout.Settings.HostMode != HostMode.DesktopZOrder)));
        more.Items.Add(ActionItem(layout.Settings.ShowBorders ? "隐藏边框" : "显示边框",
            () => { Desk.Options.ShowBorders = !Desk.Options.ShowBorders; Desk.Apply(); }));
        m.Items.Add(more);
        m.Items.Add(ActionItem("退出 DeskLattice", () => _ = Desk.RequestExitAsync()));
        return m;
    }

    private MenuItem BuildProfilesSubmenu()
    {
        var sub = new MenuItem { Header = "布局存档" };
        string? active = layout.ActiveProfileId;

        var gallery = ActionItem("画廊留白（上下三栏）", () => Desk.ApplyProfile(ProfileService.BuiltInGalleryId));
        gallery.IsChecked = active == ProfileService.BuiltInGalleryId;
        var ribbon = ActionItem("顶栏卷起（纯享壁纸）", () => Desk.ApplyProfile(ProfileService.BuiltInRibbonId));
        ribbon.IsChecked = active == ProfileService.BuiltInRibbonId;
        sub.Items.Add(gallery);
        sub.Items.Add(ribbon);

        if (layout.Profiles.Count > 0)
        {
            sub.Items.Add(new Separator());
            foreach (var p in layout.Profiles)
            {
                var id = p.Id;
                var item = ActionItem(p.Name, () => Desk.ApplyProfile(id));
                item.IsChecked = active == id;
                sub.Items.Add(item);
            }
        }

        sub.Items.Add(new Separator());
        sub.Items.Add(ActionItem("保存当前为新存档…", Desk.SaveProfileAs));
        if (active is not null && layout.Profiles.Any(p => p.Id == active))
            sub.Items.Add(ActionItem("覆盖当前存档", Desk.OverwriteActiveProfile));
        sub.Items.Add(ActionItem("管理存档…", Desk.OpenProfiles));
        return sub;
    }

    private ContextMenu ItemMenu(Source source)
    {
        string id = source.Id;
        var m = new ContextMenu();
        var b = source.Bundle;
        if (b?.Mode != "suite") m.Items.Add(ActionItem("打开", () => Desk.Launch(id)));
        if (source.Parent is { } parent)
            m.Items.Add(ActionItem("解除配对", () => Desk.Change(ed => ed.Detach(parent, id))));
        if (b is { Mode: "paired" })
        {
            m.Items.Add(ActionItem("⚡ 联动启动", () => Desk.Launch(id, true)));
            m.Items.Add(ActionItem("编辑启动顺序…", () => { if (EditorDialog.Chain(layout, b)) Desk.RefreshItems(); }));
        }
        if (b != null)
        {
            bool suite = b.Mode == "suite";
            var members = new MenuItem { Header = suite ? "添加成员" : "添加配套工具" };
            members.Items.Add(ActionItem("从已有图标选择…", () => PickMembers(b, false)));
            members.Items.Add(ActionItem("选择外部文件…", async () =>
            {
                var pick = new OpenFileDialog { Multiselect = true, DereferenceLinks = false, CheckFileExists = true };
                if (pick.ShowDialog() == true) await Desk.Import(pick.FileNames, fence, b, false);
            }));
            m.Items.Add(members);
            if (b.Mode != "single")
            {
                var remove = new MenuItem { Header = suite ? "移出成员" : "解除配对" };
                foreach (var member in (suite ? LayoutEditor.Members(b) : b.CompanionItemIds).Where(layout.Items.ContainsKey))
                    remove.Items.Add(ActionItem(layout.Items[member].DisplayName, () => Desk.Change(ed => ed.Detach(b, member))));
                m.Items.Add(remove);
            }
            if (suite)
            {
                m.Items.Add(ActionItem("重命名套件…", () =>
                {
                    if (EditorDialog.NameOf("套件名称", b.Title ?? "") is { } name) Desk.Change(_ => b.Title = name);
                }));
                m.Items.Add(ActionItem("解散套件", () => Desk.Change(ed => ed.Dissolve(b))));
            }
            if (b.Mode == "single") m.Items.Add(ActionItem("组建套件…", () => PickMembers(b, true)));
        }
        if (b?.Mode != "suite")
        {
            var share = new MenuItem { Header = "绑定到游戏" };
            foreach (var game in layout.Bundles.Values.Where(x => x.Mode != "suite" && x.PrimaryItemId != id &&
                !x.CompanionItemIds.Contains(id) && Desk.Active.ContainsKey(x.PrimaryItemId) &&
                (x.Mode == "paired" || Desk.Editor.Games?.OrderedBundleIds.Contains(x.Id) == true)))
                share.Items.Add(ActionItem(layout.Items[game.PrimaryItemId].DisplayName, () => Desk.Change(ed => ed.Attach(game, id))));
            if (share.Items.Count > 0) m.Items.Add(share);
        }
        m.Items.Add(new Separator());
        if (source.Dock) m.Items.Add(ActionItem("移出底座", () => Desk.Change(ed => ed.Place(id, fence))));
        else if (Desk.Editor.Games != null && b?.Mode is null or "single")
            m.Items.Add(ActionItem("放入游戏底座", () => Desk.Change(ed => ed.Dock(id))));
        var move = new MenuItem { Header = source.Parent != null ? "另放图标到" : "移至分区" };
        foreach (var dest in layout.Fences)
            move.Items.Add(ActionItem(dest.Title, () => Desk.Change(ed =>
            {
                if (b != null) ed.Move(b, dest);
                else ed.Place(id, dest);
            })));
        m.Items.Add(move);
        if (b?.Mode != "suite" && layout.Items[id].IsExternal)
            m.Items.Add(ActionItem("移除外部图标…", () => Desk.ForgetExternal(id)));
        return m;
    }

    private void PickMembers(BundleRecord b, bool create)
    {
        var candidates = Desk.Active.Keys.Where(id => !LayoutEditor.Members(b).Contains(id) && Desk.Editor.Primary(id)?.Mode != "paired");
        var picked = EditorDialog.Pick(Desk, "选择应用", candidates);
        if (picked.Count == 0) return;
        if (create)
        {
            if (EditorDialog.NameOf("套件名称", "") is { } name) Desk.Change(ed => ed.Group(b, name, picked));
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
