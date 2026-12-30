using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed class SpotlightWindow : Flyout
{
    private readonly TextBox search = new();
    private readonly TextBlock placeholder = new();
    private readonly Button clearBtn;
    private readonly ListBox results = new()
    {
        Background = Brushes.Transparent,
        BorderThickness = new(0),
        MaxHeight = 360,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Padding = new(6, 4, 6, 4)
    };
    private readonly TextBlock footerHint;
    private readonly Button centerBtn;
    private readonly App app;
    private SearchIndex? index;
    private nint hwnd;

    internal SpotlightWindow(App app) : base(588, I18n.T("spotlight.title"), true, new Thickness(0))
    {
        this.app = app;
        WindowStartupLocation = WindowStartupLocation.Manual;

        // Top subtle drag handle bar
        var gripBar = new Grid { Height = 14, Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        gripBar.Children.Add(new Border
        {
            Width = 34,
            Height = 3,
            CornerRadius = new(1.5),
            Background = Edge,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new(0, 5, 0, 0)
        });
        gripBar.MouseLeftButtonDown += (_, e) => BeginDrag(e);
        Panel.Children.Add(gripBar);

        // Clean Raycast / Linear monochrome search header (left-aligned, draggable on non-input area)
        var searchBar = new DockPanel { Margin = new(14, 2, 14, 10), Background = Brushes.Transparent };
        searchBar.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource != search) BeginDrag(e); };

        var magnifier = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M10.5,3 A7.5,7.5 0 1,1 3,10.5 A7.5,7.5 0 0,1 10.5,3 M16.1,16.1 L20.5,20.5"),
            Stroke = Muted,
            StrokeThickness = 1.65,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Width = 17,
            Height = 17,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new(2, 0, 12, 0),
            Cursor = Cursors.SizeAll
        };
        magnifier.MouseLeftButtonDown += (_, e) => BeginDrag(e);
        searchBar.Children.Add(magnifier);

        // Right-side ESC keycap + clear button
        var escBadge = new Border
        {
            BorderBrush = Edge,
            BorderThickness = new(1),
            CornerRadius = new(5),
            Padding = new(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new(8, 0, 0, 0),
            Cursor = Cursors.SizeAll,
            Child = Text("ESC", 10.5, Muted)
        };
        escBadge.MouseLeftButtonDown += (_, e) => BeginDrag(e);
        DockPanel.SetDock(escBadge, Dock.Right);
        searchBar.Children.Add(escBadge);

        clearBtn = Button("×", () => { search.Clear(); search.Focus(); });
        clearBtn.Padding = new(6, 1, 6, 2);
        clearBtn.Background = Brushes.Transparent;
        clearBtn.BorderThickness = new(0);
        clearBtn.Foreground = Muted;
        clearBtn.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(clearBtn, Dock.Right);
        searchBar.Children.Add(clearBtn);

        // Left-aligned input with inline placeholder (no floating tooltip)
        var inputWrap = new Grid();
        placeholder.Text = I18n.T("spotlight.placeholder");
        placeholder.FontSize = 15.5;
        placeholder.Foreground = Placeholder;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.IsHitTestVisible = false;

        search.FontSize = 15.5;
        search.Background = Brushes.Transparent;
        search.BorderThickness = new(0);
        search.Foreground = Ink;
        search.CaretBrush = Ink;
        search.SelectionBrush = ColorBrush(IsLight ? "#30000000" : "#38FFFFFF");
        search.VerticalContentAlignment = VerticalAlignment.Center;
        search.Padding = new(0, 4, 0, 4);

        inputWrap.Children.Add(placeholder);
        inputWrap.Children.Add(search);
        searchBar.Children.Add(inputWrap);
        Panel.Children.Add(searchBar);

        Panel.Children.Add(new Border { Height = 1, Background = Divider });
        Panel.Children.Add(results);
        ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);

        // Slim monochrome footer bar
        Panel.Children.Add(new Border { Height = 1, Background = Divider });
        var footer = new DockPanel { Margin = new(14, 7, 12, 8), Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        footer.MouseLeftButtonDown += (_, e) => BeginDrag(e);

        centerBtn = Button(I18n.T("spotlight.center"), () =>
        {
            app.ResetSpotlightPosition();
            PlaceAtSavedOrCenter();
            UpdateCenterButton();
        });
        centerBtn.Padding = new(7, 2, 7, 2);
        centerBtn.FontSize = 11.5;
        centerBtn.Foreground = Muted;
        centerBtn.Background = Brushes.Transparent;
        centerBtn.BorderThickness = new(0);
        DockPanel.SetDock(centerBtn, Dock.Right);
        footer.Children.Add(centerBtn);

        footerHint = Text(I18n.T("spotlight.hint_open"), 11.5, Muted);
        footer.Children.Add(footerHint);
        Panel.Children.Add(footer);

        var headerMenu = new ContextMenu();
        var centerMenu = new MenuItem { Header = I18n.T("spotlight.reset_center") };
        centerMenu.Click += (_, _) => { app.ResetSpotlightPosition(); PlaceAtSavedOrCenter(); UpdateCenterButton(); };
        headerMenu.Items.Add(centerMenu);
        gripBar.ContextMenu = headerMenu;
        footer.ContextMenu = headerMenu;

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            PlaceAtSavedOrCenter();
        };
        Loaded += (_, _) =>
        {
            PlaceAtSavedOrCenter();
            UpdateCenterButton();
            Activate();
            search.Focus();
            Reload();
        };
        search.TextChanged += (_, _) =>
        {
            placeholder.Visibility = string.IsNullOrEmpty(search.Text) ? Visibility.Visible : Visibility.Collapsed;
            clearBtn.Visibility = string.IsNullOrEmpty(search.Text) ? Visibility.Collapsed : Visibility.Visible;
            Filter();
        };
        results.SelectionChanged += (_, _) => UpdateFooterHint();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up)
            {
                MoveSelection(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
            }
            if (e.Key == Key.Enter && results.SelectedItem is ListBoxItem { Tag: string id })
            {
                e.Handled = true;
                Launch(id, Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            }
        };
    }

    private void BeginDrag(MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        e.Handled = true;
        SafeDrag(() =>
        {
            MonitorLayoutService.CaptureFlyout(hwnd, app.Options);
            app.Apply();
            UpdateCenterButton();
        });
        search.Focus();
    }

    private void PlaceAtSavedOrCenter()
    {
        if (hwnd == 0) return;
        double h = ActualHeight > 40 ? ActualHeight : 440;
        MonitorLayoutService.PlaceFlyout(hwnd, app.Options, Width, h);
    }

    private void UpdateCenterButton()
    {
        centerBtn.Visibility = app.Options.SpotlightRelX.HasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MoveSelection(int delta)
    {
        int count = results.Items.Count;
        if (count == 0) return;
        int start = results.SelectedIndex;
        for (int step = 1; step <= count; step++)
        {
            int next = ((start < 0 ? (delta > 0 ? -1 : 0) : start) + delta * step % count + count) % count;
            if (results.Items[next] is ListBoxItem { IsEnabled: true, Tag: string })
            {
                results.SelectedIndex = next;
                results.ScrollIntoView(results.SelectedItem);
                return;
            }
        }
    }

    private void UpdateFooterHint()
    {
        if (results.SelectedItem is ListBoxItem { Tag: string id } && app.Editor.Primary(id) is { Mode: "paired" })
            footerHint.Text = I18n.T("spotlight.hint_chain");
        else
            footerHint.Text = I18n.T("spotlight.hint_open");
    }

    private int revision;
    internal async void Reload()
    {
        var n = ++revision;
        var items = app.Active.Values.Select(e => e.Item).ToArray();
        var next = await Task.Run(() => new SearchIndex(items));
        if (n == revision && IsVisible) { index = next; Filter(); }
    }

    private void Launch(string id, bool chain)
    {
        Close();
        app.Launch(id, chain);
    }

    private ListBoxItem SectionHeader(string label)
    {
        var tb = Text(label, 11.5, Muted);
        tb.Margin = new(10, 6, 10, 3);
        return new ListBoxItem { Content = tb, IsEnabled = false, Focusable = false };
    }

    private ListBoxItem DividerItem() => new()
    {
        Content = new Border { Height = 1, Background = Divider, Margin = new(8, 4, 8, 4) },
        IsEnabled = false,
        Focusable = false
    };

    private ListBoxItem BuildRow(string id)
    {
        var item = app.Document.Items[id];
        var line = new DockPanel { Height = 40 };

        var image = SurfaceKit.Icon(app, id, 22);
        image.Margin = new(0, 0, 12, 0);
        line.Children.Add(image);

        // Right-aligned muted metadata tag (matching reference Image 2: category name + optional ⚡)
        var right = Row();
        if (app.Editor.Primary(id) is { Mode: "paired" })
        {
            var chain = Button("⚡", () => Launch(id, true));
            chain.ToolTip = I18n.T("spotlight.chain_tip");
            chain.Padding = new(6, 2, 6, 2);
            chain.Margin = new(0, 0, 6, 0);
            chain.FontSize = 11.5;
            right.Children.Add(chain);
        }
        var ownerFence = app.FindOwnerFence(id);
        var owner = ownerFence is not null ? I18n.CategoryTitle(ownerFence) : null;
        if (!string.IsNullOrEmpty(owner))
        {
            var tag = Text(owner, 12, Muted);
            tag.Margin = new(6, 0, 2, 0);
            right.Children.Add(tag);
        }
        DockPanel.SetDock(right, Dock.Right);
        line.Children.Add(right);

        line.Children.Add(Text(item.DisplayName, 13.5, Ink));

        var row = new ListBoxItem
        {
            Content = line,
            Tag = id,
            ToolTip = item.FilePath,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Style = (Style)FindResource(IsLight ? "SearchRowLight" : "SearchRow")
        };
        row.MouseLeftButtonUp += (_, e) => { if (!e.Handled && IsVisible) Launch(id, false); };
        return row;
    }

    private void Filter()
    {
        results.Items.Clear();
        if (index == null) return;

        string q = search.Text.Trim();
        if (string.IsNullOrEmpty(q))
        {
            var recent = app.Document.RecentItems.Where(app.Active.ContainsKey).Take(4).ToList();
            if (recent.Count > 0)
            {
                results.Items.Add(SectionHeader(I18n.T("spotlight.recent")));
                foreach (var id in recent) results.Items.Add(BuildRow(id));
                results.Items.Add(DividerItem());
            }
            var recentSet = recent.ToHashSet();
            var rest = index.Find("").Where(id => app.Active.ContainsKey(id) && !recentSet.Contains(id)).ToList();
            if (rest.Count > 0 && recent.Count > 0) results.Items.Add(SectionHeader(I18n.T("spotlight.all")));
            foreach (var id in rest) results.Items.Add(BuildRow(id));
        }
        else
        {
            foreach (var id in index.Find(q).Where(app.Active.ContainsKey))
                results.Items.Add(BuildRow(id));
        }

        var firstSelectable = results.Items.OfType<ListBoxItem>().FirstOrDefault(r => r.IsEnabled && r.Tag is string);
        if (firstSelectable != null)
        {
            results.SelectedItem = firstSelectable;
            results.ScrollIntoView(firstSelectable);
        }
        else
        {
            results.Items.Add(new ListBoxItem { Content = Text(I18n.T("spotlight.no_match"), 12.5, Muted), Margin = new(10, 12, 10, 12), IsEnabled = false });
        }
        UpdateFooterHint();
    }
}
