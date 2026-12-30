using System.Windows;
using System.Windows.Controls;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed class SuitePopoverWindow : Flyout
{
    internal SuitePopoverWindow(App app, BundleRecord bundle, Point point) : base(358, bundle.Title ?? I18n.T("stage.suite_default"), true)
    {
        Heading(Title);
        var tiles = new WrapPanel();
        foreach (var id in LayoutEditor.Members(bundle).Where(app.Active.ContainsKey))
        {
            var item = app.Document.Items[id];
            var content = new StackPanel { Width = 78 };
            content.Children.Add(SurfaceKit.Icon(app, id, 36));
            var name = Text(item.DisplayName, 12);
            name.Margin = new(0, 7, 0, 0);
            name.TextAlignment = TextAlignment.Center;
            content.Children.Add(name);
            var tile = Button("", () => { Close(); app.Launch(id); });
            tile.Content = content;
            tile.ToolTip = item.DisplayName;
            tile.Padding = new(6, 10, 6, 10);
            tiles.Children.Add(tile);
        }
        Panel.Children.Add(Scroll(tiles, 278));
        Anchor(point);
    }
}
