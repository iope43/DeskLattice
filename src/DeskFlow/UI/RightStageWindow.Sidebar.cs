using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using DeskFlow.Services;

namespace DeskFlow.UI;

internal sealed partial class RightStageWindow
{
    private readonly Border glass = new() { CornerRadius = new(19), BorderThickness = new(1) };
    private readonly Border frost = new() { IsHitTestVisible = false,
        Effect = new BlurEffect { Radius = 28, KernelType = KernelType.Gaussian } };
    private readonly Grid backing = new() { IsHitTestVisible = false };
    private readonly Grid launcher = new() { Margin = new(12, 12, 12, 10) };
    private readonly TextBox query = new() { Background = Brushes.Transparent, Foreground = Brushes.White,
        BorderThickness = new(0), FontSize = 13, CaretBrush = Brushes.White, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly WrapPanel tabs = new();
    private readonly WrapPanel tiles = new();
    private readonly ScrollViewer viewport = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private TextBlock? searchHint;
    private string? selected, firstHit;
    private SearchIndex? search;
    private DecodedWallpaperImage? wallpaper;
    private BitmapSource? source;
    private static SolidColorBrush White(byte alpha) => new(Color.FromArgb(alpha,255,255,255));

    internal static StageLayoutPlan SidebarLayout(StageLayoutPlan p)
    {
        double w = Math.Min(444, Math.Min(p.WorkW - 24, Math.Max(340, Math.Round(p.WorkW * .275))));
        double mediaHeight = p.Right.MediaLocalRect.Height > 100 && p.WorkH >= 760 ? 194 : p.Right.MediaLocalRect.Height;
        double h = Math.Min(p.WorkH - 32, mediaHeight + (w >= 400 ? 400 : 362));
        double inset = Math.Clamp(p.WorkW * .026, 12, 48);
        var right = p.Right with {
            Bounds = new DipRect(p.WorkW - inset - w, (p.WorkH - h)*.42, w, h),
            MediaLocalRect = p.Right.MediaLocalRect with { Width = w, Height = mediaHeight }, MediaToCategoriesGap = 0
        };
        var center = p.Center with {
            Bounds = new DipRect(inset, Math.Min(56, p.WorkH * .06), Math.Min(310, Math.Max(180,p.WorkW-w-3*inset)), 160),
            ClockFontSize = p.WorkW < 1000 ? 50 : 68, WeatherIconSize = 18, WeatherFontSize = 14,
            ClockWeatherGap = 4, WeatherFavoritesGap = 0,
            ClockLocalRect = new DipRect(0,0,190,80)
        };
        return p with { Center = center, Right = right };
    }

    private void BuildSidebar()
    {
        backing.Children.Add(frost);
        backing.Children.Add(glass);
        Grid.SetRowSpan(backing,3);
        root.Children.Insert(0,backing);
        Grid.SetRow(launcher,2);
        root.Children.Add(launcher);
        backing.Visibility = launcher.Visibility = Visibility.Collapsed;
        launcher.RowDefinitions.Add(new() { Height = GridLength.Auto });
        launcher.RowDefinitions.Add(new() { Height = GridLength.Auto });
        launcher.RowDefinitions.Add(new());
        var line = new Grid();
        var lens = new System.Windows.Shapes.Path { Data = Geometry.Parse("M 11,6 A 5,5 0 1 1 1,6 A 5,5 0 1 1 11,6 M 10,10 L 14,14"),
            Stroke = White(205), StrokeThickness = 1.3, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        searchHint = new TextBlock { Text = I18n.T("stage.search_placeholder"), Foreground = White(190), FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Margin = new(23,0,0,0) };
        line.Children.Add(lens);
        line.Children.Add(searchHint);
        query.Margin = new(20,0,0,0);
        line.Children.Add(query);
        var bar = new Border { Child = line, Height = 32, Padding = new(11,0,8,0), Background = White(23),
            BorderBrush = White(36), BorderThickness = new(1), CornerRadius = new(16), Margin = new(4,0,4,0) };
        bar.MouseLeftButtonDown += (_,_) => query.Focus();
        launcher.Children.Add(bar);
        tabs.Margin = new(0,10,0,8);
        Grid.SetRow(tabs,1);
        launcher.Children.Add(tabs);
        viewport.Content = tiles;
        Grid.SetRow(viewport,2);
        launcher.Children.Add(viewport);
        query.TextChanged += (_,_) => {
            if (searchHint is not null) searchHint.Visibility = query.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
            if (app.Sidebar && search != null) DrawTiles();
        };
        query.PreviewKeyDown += (_,e) => {
            if (e.Key == Key.Escape) { query.Clear(); Keyboard.ClearFocus(); e.Handled = true; }
            if (e.Key == Key.Enter && firstHit != null) { app.Launch(firstHit); query.Clear(); e.Handled = true; }
        };
        launcher.ContextMenuOpening += (_, _) => launcher.ContextMenu = BuildSidebarContextMenu();
        launcher.ContextMenu = BuildSidebarContextMenu();
    }

    private ContextMenu BuildSidebarContextMenu()
    {
        var menu = new ContextMenu();
        var manage = new MenuItem { Header = I18n.T("tray.manage_favorites") };
        manage.Click += (_, _) => app.ManageFavoritesInteractive();
        menu.Items.Add(manage);
        var system = new MenuItem { Header = I18n.T("sys.locations") };
        foreach (var spec in SystemItems.All)
        {
            var s = spec;
            var item = new MenuItem { Header = s.LocalizedName };
            item.Click += (_, _) => app.LaunchSystem(s);
            system.Items.Add(item);
        }
        menu.Items.Add(system);
        return menu;
    }

    private void ApplySidebarLanguage()
    {
        if (searchHint is not null) searchHint.Text = I18n.T("stage.search_placeholder");
        launcher.ContextMenu = BuildSidebarContextMenu();
        if (app.Sidebar) ReloadSidebar();
    }

    private void SetSidebar(RightStageMetrics m)
    {
        categories.Visibility = app.Sidebar ? Visibility.Collapsed : Visibility.Visible;
        backing.Visibility = launcher.Visibility = app.Sidebar ? Visibility.Visible : Visibility.Collapsed;
        if (!app.Sidebar) return;
        backing.Clip = new RectangleGeometry(new Rect(0,0,Width,Height),19,19);
        PaintGlass();
    }

    private void PaintGlass()
    {
        glass.BorderBrush = app.Options.ShowBorders ? White(38) : Brushes.Transparent;
        glass.Background = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(136 + app.Options.BoxOpacity * 135,136,232),15,20,25));
        var img = app.CurrentDecodedWallpaper;
        if (img == null) { frost.Background = null; wallpaper = null; return; }
        if (!ReferenceEquals(img,wallpaper))
        {
            wallpaper = img;
            source = BitmapSource.Create(img.PixelWidth,img.PixelHeight,96,96,PixelFormats.Bgra32,null,img.BgraPixels,img.PixelWidth*4);
            source.Freeze();
        }
        var d = MonitorLayoutService.PrimaryDisplay();
        var b = currentMetrics.Bounds;
        var screen = d.Screen.Bounds;
        var work = d.Screen.WorkingArea;
        double scale = Math.Max((double)screen.Width/img.PixelWidth,(double)screen.Height/img.PixelHeight);
        double w = img.PixelWidth*scale, h = img.PixelHeight*scale;
        frost.Background = new ImageBrush(source) { Stretch = Stretch.Fill, Viewbox = new Rect(
            (work.Left-screen.Left+b.X*d.Scale+(w-screen.Width)/2)/w,
            (work.Top-screen.Top+b.Y*d.Scale+(h-screen.Height)/2)/h,b.Width*d.Scale/w,b.Height*d.Scale/h) };
    }

    internal void ReloadSidebar()
    {
        var doc = app.Document;
        var fences = doc.Fences.Where(f=> !doc.SmartGrouping || !SmartDesktop.Names.ContainsKey(f.Id) ||
            f.DockItemIds.Any(app.Active.ContainsKey) || f.OrderedBundleIds.Any(id=>doc.Bundles.TryGetValue(id,out var b)
                && LayoutEditor.Members(b).Any(app.Active.ContainsKey))).ToList();
        if (!fences.Any(f=>f.Id==selected)) selected=null;
        search = new SearchIndex(app.Active.Values.Select(a=>a.Item));
        tabs.Children.Clear();
        void Tab(string? id, string title)
        {
            var chip = new Border { CornerRadius = new(13), Height = 25, Margin = new(2,2,2,2),
                MinWidth = Math.Max(42, Math.Floor((Width-24)/Math.Min(7,fences.Count+1))-5),
                MaxWidth = 118, Padding = new(9,0,9,0),
                Cursor = Cursors.Hand, Tag = id, ToolTip = title, BorderThickness = new(1),
                Child = new TextBlock { Text = title, FontSize = 12, Foreground = Brushes.White,
                    TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center } };
            chip.MouseLeftButtonDown += (_,e) => {
                selected = id;
                if (query.Text.Length > 0) query.Clear(); else DrawTiles();
                e.Handled = true;
            };
            if (id != null) chip.ContextMenu = categories.BuildCategoryMenu(doc.Fences.First(f=>f.Id==id));
            tabs.Children.Add(chip);
        }
        Tab(null, I18n.T("stage.favorites"));
        foreach(var f in fences) Tab(f.Id, I18n.CategoryTitle(f));
        DrawTiles();
    }

    private void DrawTiles()
    {
        var doc = app.Document;
        var live = app.Active.Keys.ToHashSet();
        bool filtering = !string.IsNullOrWhiteSpace(query.Text);
        foreach(Border chip in tabs.Children)
        {
            bool on = !filtering && Equals(chip.Tag,selected);
            chip.Background = on ? new SolidColorBrush(Color.FromRgb(29,119,153)) : White(18);
            chip.BorderBrush = White(on ? (byte)78 : (byte)25);
        }
        tiles.Children.Clear();
        firstHit = null;
        viewport.ScrollToTop();
        double width = Math.Floor((Width - 45)/4);
        tiles.Width = width*4;
        // Allow each tile to round up independently on fractional DPI displays.
        width -= 1;
        tiles.HorizontalAlignment = HorizontalAlignment.Center;
        void Add(ResolvedFavorite entry, FenceRecord? fence = null, bool dock = false)
        {
            var tile = app.TileFactory.CreateFavoriteTile(entry,width,Width>=400 ? 96 : 84,Width>=400 ? 44 : 38,
                app.Images, !filtering && selected==null);
            if (fence != null)
            {
                tile.ContextMenu = categories.BuildItemMenu(fence,entry.PrimaryItemId,entry.Bundle,dock);
            }
            else if (filtering)
            {
                // A search result refers to a single item, possibly shared by several groups.
                var id = entry.PrimaryItemId;
                var menu = new ContextMenu();
                var open = new MenuItem { Header = I18n.T("app.open") };
                open.Click += (_, _) => app.Launch(id);
                menu.Items.Add(open);
                if (!FavoritesService.Represents(doc, "item", id))
                {
                    var add = new MenuItem { Header = I18n.T("menu.add_to_favorites") };
                    add.Click += (_, _) => app.AddFavorite("item", id);
                    menu.Items.Add(add);
                }
                tile.ContextMenu = menu;
            }
            tiles.Children.Add(tile);
        }
        void Single(string id,FenceRecord? fence = null,bool dock = false)
        {
            if (!live.Contains(id) || !doc.Items.TryGetValue(id,out var item)) return;
            Add(new ResolvedFavorite(new FavoriteRef { RefId=id },"item:"+id,DisplayNames.Short(item),id,null,[id]),fence,dock);
        }
        if (filtering)
        {
            foreach(var id in search!.Find(query.Text)) { firstHit ??= id; Single(id); }
        }
        else if (doc.Fences.FirstOrDefault(f=>f.Id==selected) is { } fence)
        {
            foreach(var id in fence.DockItemIds) Single(id,fence,true);
            foreach(var key in fence.OrderedBundleIds)
            {
                if (!doc.Bundles.TryGetValue(key,out var bundle)) continue;
                var members = LayoutEditor.Members(bundle).Where(live.Contains).Distinct().ToList();
                if (members.Count == 0) continue;
                if (!live.Contains(bundle.PrimaryItemId) && bundle.Mode!="suite")
                {
                    foreach(var id in members) Single(id,fence);
                    continue;
                }
                var main = members[0];
                string name = bundle.Mode=="suite" && !string.IsNullOrWhiteSpace(bundle.Title) ? bundle.Title : DisplayNames.Short(doc.Items[main]);
                Add(new ResolvedFavorite(new FavoriteRef { RefType="bundle",RefId=key },"bundle:"+key,name,main,bundle,members),fence);
            }
        }
        else foreach(var fav in FavoritesService.ResolveLive(doc,live)) Add(fav);
        if (tiles.Children.Count == 0)
        {
            var empty = new TextBlock { Width=tiles.Width, TextAlignment=TextAlignment.Center, Margin=new(0,24,0,0),
                Text=filtering ? I18n.T("stage.no_match") : selected==null ? I18n.T("stage.add_favorite_btn") : I18n.T("app.none_items"), Foreground=White(205) };
            if (!filtering && selected==null) { empty.Cursor=Cursors.Hand; empty.MouseLeftButtonDown+=(_,_)=>app.ManageFavoritesInteractive(); }
            tiles.Children.Add(empty);
        }
    }
}
