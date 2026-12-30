using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskFlow.Native;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// Independent transparent window hosting the left 20-icon Windows-style shortcut rail.
/// Root window and inter-icon gaps use Background=null so empty desktop areas remain 100% click-through (P0-4).
/// </summary>
internal sealed class ShortcutRailWindow : Window
{
    private const string DragSlotFormat = "DeskFlow.RailSlotIndex";

    private readonly App app;
    private readonly Action onFallback;
    private readonly Grid root = new() { Background = null };
    private DesktopHostAdapter? host;
    private HostMode? appliedMode;
    private nint hwnd;
    private bool closed;
    private LeftRailMetrics currentMetrics;
    private Point dragOrigin;
    private int dragSourceIndex = -1;

    internal bool IsClosed => closed;

    internal ShortcutRailWindow(App app, Action onFallback)
    {
        this.app = app;
        this.onFallback = onFallback;
        Title = "DeskLattice Rail";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent; // Layered alpha=0 is OS-level click-through; root Grid remains Background=null (P0-4)
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontFamily = TileVisuals.StageTextFont;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Content = root;
        PreviewKeyDown += (_, e) => app.HandleScopedLayoutUndoKey(e);

        currentMetrics = ResponsiveLayoutEngine.Compute(1707, 1019).Left;

        SourceInitialized += (_, _) =>
        {
            hwnd = new WindowInteropHelper(this).Handle;
            host = new DesktopHostAdapter(this, this.onFallback, restoreBounds: () => Place(currentMetrics));
            ApplyHostMode();
            Place(currentMetrics);
        };
        Loaded += (_, _) =>
        {
            ApplyHostMode();
            Place(currentMetrics);
        };
    }

    internal void ApplyLanguage()
    {
        if (app.Active.Count > 0 || app.Document.Stage.LeftRailSlots.Count > 0)
            Render(currentMetrics, app.Images, app.SystemIcons);
    }

    internal void ApplyPalette()
    {
        if (app.Active.Count > 0 || app.Document.Stage.LeftRailSlots.Count > 0)
            Render(currentMetrics, app.Images, app.SystemIcons);
    }

    internal void ApplyHostMode()
    {
        if (host is null) return;
        var mode = app.Options.HostMode;
        if (appliedMode != mode)
        {
            appliedMode = mode;
            host.Apply(mode);
        }
    }

    internal void RefreshZOrder() => host?.RefreshZOrder();

    internal void Place(LeftRailMetrics metrics, MonitorLayoutService.DisplayInfo? display = null)
    {
        currentMetrics = metrics;
        Width = metrics.Bounds.Width;
        Height = metrics.Bounds.Height;
        if (hwnd != 0)
            MonitorLayoutService.PlaceStageRect(hwnd, metrics.Bounds, display);
    }

    internal void Render(
        LeftRailMetrics metrics,
        IReadOnlyDictionary<string, Task<BitmapSource?>> itemIcons,
        IReadOnlyDictionary<string, Task<BitmapSource?>> systemIcons)
    {
        currentMetrics = metrics;
        root.Children.Clear();

        var grid = BuildSlotGrid(metrics, itemIcons, systemIcons);
        if (metrics.NeedsScroll)
        {
            var scroll = new ScrollViewer
            {
                Background = null,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = grid
            };
            root.Children.Add(scroll);
        }
        else
        {
            root.Children.Add(grid);
        }
    }

    /// <summary>
    /// Builds the pure visual grid (also reusable for offscreen verification rendering).
    /// Strictly uses Background=null on containers so gaps between icon tiles pass clicks through.
    /// </summary>
    internal FrameworkElement BuildSlotGrid(
        LeftRailMetrics metrics,
        IReadOnlyDictionary<string, Task<BitmapSource?>> itemIcons,
        IReadOnlyDictionary<string, Task<BitmapSource?>> systemIcons)
    {
        var grid = new Grid { Background = null };
        for (int c = 0; c < metrics.Columns; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(metrics.CellWidth) });
            if (c < metrics.Columns - 1 && metrics.CellGapX > 0)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(metrics.CellGapX) });
        }
        for (int r = 0; r < metrics.Rows; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(metrics.CellHeight) });
            if (r < metrics.Rows - 1 && metrics.CellGapY > 0)
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(metrics.CellGapY) });
        }

        var slots = app.Document.Stage.LeftRailSlots;
        int colStep = metrics.CellGapX > 0 ? 2 : 1;
        int rowStep = metrics.CellGapY > 0 ? 2 : 1;
        int visibleCount = Math.Min(slots.Count, LeftRailService.TargetSlotCount);

        // Windows-style top-to-bottom column-major fill (column 0 rows 0..9, then column 1 rows 0..9)
        for (int i = 0; i < visibleCount; i++)
        {
            var slot = slots[i];
            var tile = CreateSlotTile(slot, i, metrics, itemIcons, systemIcons);
            if (tile is null) continue;
            int col = i / metrics.Rows;
            int row = i % metrics.Rows;
            if (col >= metrics.Columns) break;
            Grid.SetColumn(tile, col * colStep);
            Grid.SetRow(tile, row * rowStep);
            grid.Children.Add(tile);
        }

        return grid;
    }

    private Border? CreateSlotTile(
        RailSlotRef slot,
        int slotIndex,
        LeftRailMetrics metrics,
        IReadOnlyDictionary<string, Task<BitmapSource?>> itemIcons,
        IReadOnlyDictionary<string, Task<BitmapSource?>> systemIcons)
    {
        string label;
        string tooltip;
        Task<BitmapSource?>? iconTask;
        bool isSystem = string.Equals(slot.Kind, "system", StringComparison.OrdinalIgnoreCase);

        if (isSystem)
        {
            if (!SystemItems.TryGet(slot.TargetId, out var spec)) return null;
            label = spec.LocalizedName;
            tooltip = spec.LocalizedName;
            systemIcons.TryGetValue(spec.Id, out iconTask);
        }
        else
        {
            if (!app.Active.ContainsKey(slot.TargetId) || !app.Document.Items.TryGetValue(slot.TargetId, out var item))
                return null;
            label = DisplayNames.Short(item);
            tooltip = item.DisplayName;
            itemIcons.TryGetValue(slot.TargetId, out iconTask);
        }

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var iconHost = TileVisuals.CreateAsyncIcon(iconTask, metrics.IconSize);
        iconHost.HorizontalAlignment = HorizontalAlignment.Center;
        iconHost.Margin = new Thickness(0, 2, 0, 4);
        stack.Children.Add(iconHost);

        int maxLines = metrics.CellHeight >= metrics.IconSize + 36 ? 2 : 1;
        var text = TileVisuals.CreateIconLabel(label, metrics.FontSize, metrics.CellWidth - 6, maxLines);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(text);

        var tile = new Border
        {
            Child = stack,
            Width = metrics.CellWidth,
            Height = metrics.CellHeight,
            CornerRadius = new CornerRadius(8),
            ToolTip = tooltip,
            Cursor = Cursors.Hand,
            AllowDrop = true
        };
        TileVisuals.AttachHoverLift(tile);

        tile.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            dragOrigin = e.GetPosition(this);
            dragSourceIndex = slotIndex;
            if (e.ClickCount == 2)
            {
                dragSourceIndex = -1;
                if (isSystem && SystemItems.TryGet(slot.TargetId, out var spec))
                    app.LaunchSystem(spec);
                else
                    app.Launch(slot.TargetId);
            }
        };

        tile.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || dragSourceIndex != slotIndex) return;
            var pos = e.GetPosition(this);
            if ((pos - dragOrigin).Length < 7) return;
            dragSourceIndex = -1;
            var data = new DataObject();
            data.SetData(DragSlotFormat, slotIndex);
            if (!isSystem) data.SetData("DeskFlow.StageItemId", slot.TargetId);
            DragDrop.DoDragDrop(tile, data, DragDropEffects.Move | DragDropEffects.Copy);
        };

        tile.MouseLeftButtonUp += (_, _) => dragSourceIndex = -1;

        tile.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DragSlotFormat) || e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = e.Data.GetDataPresent(DragSlotFormat) ? DragDropEffects.Move : DragDropEffects.Copy;
                tile.Background = TileVisuals.DropHighlightBg;
                tile.BorderBrush = TileVisuals.DropHighlightRim;
                e.Handled = true;
            }
        };

        tile.DragLeave += (_, _) =>
        {
            tile.Background = Brushes.Transparent;
            tile.BorderBrush = Brushes.Transparent;
        };

        tile.Drop += async (_, e) =>
        {
            tile.Background = Brushes.Transparent;
            tile.BorderBrush = Brushes.Transparent;
            if (e.Data.GetDataPresent(DragSlotFormat) && e.Data.GetData(DragSlotFormat) is int fromIndex)
            {
                e.Handled = true;
                app.MoveRailSlot(fromIndex, slotIndex);
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                e.Handled = true;
                await app.ImportToRailSlotAsync(files[0], slotIndex);
            }
        };

        tile.ContextMenu = BuildSlotMenu(slot, slotIndex, isSystem);
        return tile;
    }

    private ContextMenu BuildSlotMenu(RailSlotRef slot, int slotIndex, bool isSystem)
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = I18n.T("app.open") };
        open.Click += (_, _) =>
        {
            if (isSystem && SystemItems.TryGet(slot.TargetId, out var spec)) app.LaunchSystem(spec);
            else app.Launch(slot.TargetId);
        };
        menu.Items.Add(open);

        if (!isSystem && !FavoritesService.Represents(app.Document, "item", slot.TargetId))
        {
            var addFav = new MenuItem { Header = I18n.T("menu.add_to_favorites") };
            addFav.Click += (_, _) => app.AddFavorite("item", slot.TargetId);
            menu.Items.Add(addFav);
        }

        menu.Items.Add(new Separator());

        var replace = new MenuItem { Header = I18n.T("menu.replace_slot") };
        replace.Click += (_, _) => app.ReplaceRailSlotInteractive(slotIndex);
        menu.Items.Add(replace);

        var addSys = new MenuItem { Header = I18n.T("menu.add_system_icon") };
        foreach (var spec in SystemItems.All)
        {
            var s = spec;
            var item = new MenuItem { Header = s.LocalizedName };
            item.Click += (_, _) => app.AddSystemIconToRail(s.Id);
            addSys.Items.Add(item);
        }
        menu.Items.Add(addSys);

        var remove = new MenuItem { Header = I18n.T("menu.remove_slot_backfill") };
        remove.Click += (_, _) => app.RemoveRailSlot(slotIndex);
        menu.Items.Add(remove);

        menu.Items.Add(new Separator());

        var manage = new MenuItem { Header = I18n.T("tray.manage_left_rail") };
        manage.Click += (_, _) => app.ManageLeftRailInteractive();
        menu.Items.Add(manage);

        var settings = new MenuItem { Header = I18n.T("tray.settings") };
        settings.Click += (_, _) => app.OpenSettings();
        menu.Items.Add(settings);

        return menu;
    }

    internal void Stop()
    {
        if (!closed) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        host?.Dispose();
        base.OnClosed(e);
    }
}
