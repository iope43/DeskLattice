using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using DeskFlow.Services;

namespace DeskFlow.UI;

/// <summary>
/// Right-side 2-column collapsible category pills with single-expand full-width accordion drawers.
/// Preserves game launcher dock, paired game capsules (18-20 DIP companion icons + hover ⚡),
/// 2x2 app suites, full drag-drop, and context menus while maintaining P0-4 gap click-through.
/// </summary>
internal sealed class CollapsibleCategoryPanel : Grid
{
    private const string DragStageItemFormat = "DeskFlow.StageItemId";
    private const string DragStageBundleFormat = "DeskFlow.StageBundleId";

    private readonly App? app;
    private readonly Window? hostWindow;
    private readonly StackPanel rowsStack = new() { Background = null };
    private readonly ScrollViewer outerScroll;

    private LayoutDocument doc = null!;
    private ISet<string> activeIds = new HashSet<string>();
    private IReadOnlyDictionary<string, Task<BitmapSource?>> itemIcons = new Dictionary<string, Task<BitmapSource?>>();
    private RightStageMetrics metrics = ResponsiveLayoutEngine.Compute(1707, 1019).Right;
    private double boxOpacity = 0.08;
    private bool showBorders = true;
    private Point dragOrigin;
    private string? dragItemId;
    private string? dragBundleId;
    private Border? armedSuiteTile;
    private string? renderedCategory;
    private ScrollViewer? drawerScroll;

    internal event Action<string?>? ExpandedCategoryChanged;

    internal CollapsibleCategoryPanel(App? app, Window? hostWindow = null)
    {
        this.app = app;
        this.hostWindow = hostWindow;
        Background = null; // Strict P0-4: gaps between category pills stay click-through

        outerScroll = new ScrollViewer
        {
            Background = null,
            Content = rowsStack,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden
        };
        Children.Add(outerScroll);
    }

    internal void ApplySettings(double opacity, bool borders)
    {
        boxOpacity = opacity;
        showBorders = borders;
        if (doc is not null)
            Render(doc, activeIds, itemIcons, metrics);
    }

    internal double EstimateExpandedBodyHeight(LayoutDocument document, ISet<string> active, string? expandedId, double drawerWidth)
    {
        if (string.IsNullOrWhiteSpace(expandedId)) return 0;
        var fence = document.Fences.FirstOrDefault(f => f.Id == expandedId);
        if (fence is null) return 0;

        bool hasDock = fence.Id == "game" || fence.DockItemIds.Any(active.Contains);
        double headerH = hasDock ? 34 : 0;

        double innerW = Math.Max(180, drawerWidth - 22);
        double x = 0;
        int rows = 1;
        int visibleUnits = 0;
        foreach (var bid in fence.OrderedBundleIds)
        {
            if (!document.Bundles.TryGetValue(bid, out var b)) continue;
            bool isPaired = b.Mode == "paired" && b.CompanionItemIds.Any(active.Contains);
            bool hasLive = b.Mode == "suite"
                ? LayoutEditor.Members(b).Any(active.Contains)
                : active.Contains(b.PrimaryItemId) || b.CompanionItemIds.Any(active.Contains);
            if (!hasLive) continue;
            visibleUnits++;
            double w = isPaired ? 148 : 80;
            if (x > 0 && x + w > innerW) { rows++; x = w; }
            else x += w;
        }

        if (visibleUnits == 0) return Math.Max(110, headerH + 68);
        return Math.Clamp(headerH + rows * 84 + 20, 130, 340);
    }

    internal void Render(
        LayoutDocument document,
        ISet<string> liveItemIds,
        IReadOnlyDictionary<string, Task<BitmapSource?>> icons,
        RightStageMetrics rightMetrics)
    {
        doc = document;
        activeIds = liveItemIds;
        itemIcons = icons;
        metrics = rightMetrics;

        outerScroll.VerticalScrollBarVisibility = rightMetrics.CategoriesNeedScroll
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Hidden;

        bool changed = renderedCategory != doc.Stage.ExpandedCategoryId;
        double offset = changed ? 0 : drawerScroll?.VerticalOffset ?? 0;
        drawerScroll = null;
        renderedCategory = doc.Stage.ExpandedCategoryId;
        rowsStack.Children.Clear();
        var fences = doc.Fences;
        if (fences.Count == 0) return;

        string? expandedId = doc.Stage.ExpandedCategoryId;
        int cols = Math.Max(1, rightMetrics.CategoryColumns);

        for (int rowStart = 0; rowStart < fences.Count; rowStart += cols)
        {
            var rowGrid = new Grid
            {
                Background = null,
                Margin = new Thickness(0, rowStart == 0 ? 0 : rightMetrics.PillGapY, 0, 0)
            };

            FenceRecord? expandedInThisRow = null;
            for (int c = 0; c < cols; c++)
            {
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                if (c < cols - 1)
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(rightMetrics.PillGapX) });

                int idx = rowStart + c;
                if (idx >= fences.Count) continue;
                var fence = fences[idx];
                bool isExpanded = string.Equals(fence.Id, expandedId, StringComparison.OrdinalIgnoreCase);
                if (isExpanded) expandedInThisRow = fence;

                var pill = BuildCategoryPill(fence, isExpanded, rightMetrics.PillHeight);
                Grid.SetColumn(pill, c * 2);
                rowGrid.Children.Add(pill);
            }

            rowsStack.Children.Add(rowGrid);

            if (expandedInThisRow is not null && rightMetrics.ExpandedBodyHeight > 0)
            {
                var drawer = BuildExpandedDrawer(expandedInThisRow, rightMetrics.ExpandedBodyHeight, changed);
                if (offset > 0) drawerScroll?.ScrollToVerticalOffset(offset);
                drawer.Margin = new Thickness(0, rightMetrics.PillGapY, 0, 0);
                rowsStack.Children.Add(drawer);
            }
        }
    }

    private Border BuildCategoryPill(FenceRecord fence, bool isExpanded, double height)
    {
        int liveCount = CountLiveItems(fence);
        double alpha = isExpanded
            ? TileVisuals.ExpandedCategoryAlpha(boxOpacity)
            : TileVisuals.CollapsedCategoryAlpha(boxOpacity);
        var idleBg = TileVisuals.PanelGlass(alpha);
        var hoverBg = alpha <= 0.001
            ? TileVisuals.DynamicHoverBg()
            : TileVisuals.PanelGlass(Math.Min(0.62, alpha + 0.08));
        var idleBorder = isExpanded
            ? TileVisuals.DynamicAccentBorder()
            : TileVisuals.DynamicCardBorder(showBorders);

        var dock = new DockPanel
        {
            Margin = new Thickness(13, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        // Right side: count + animated chevron
        var rightStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (liveCount > 0)
        {
            rightStack.Children.Add(new TextBlock
            {
                Text = liveCount.ToString(),
                FontFamily = TileVisuals.StageTextFont,
                FontSize = 11.5,
                Foreground = TileVisuals.DynamicMutedInk(),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 7, 0)
            });
        }

        var chevron = new Viewbox
        {
            Width = 12,
            Height = 12,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(isExpanded ? 180 : 0),
            Child = new Canvas
            {
                Width = 16,
                Height = 16,
                Children =
                {
                    new System.Windows.Shapes.Path
                    {
                        Data = Geometry.Parse("M3.5,6 L8,10.5 L12.5,6"),
                        Stroke = isExpanded ? TileVisuals.DynamicAccentBrush() : TileVisuals.DynamicSecondaryInk(),
                        StrokeThickness = 1.7,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        StrokeLineJoin = PenLineJoin.Round
                    }
                }
            }
        };
        rightStack.Children.Add(chevron);
        DockPanel.SetDock(rightStack, Dock.Right);
        dock.Children.Add(rightStack);

        // Left side: crisp category vector icon + title
        var leftStack = new DockPanel
        {
            VerticalAlignment = VerticalAlignment.Center
        };
        var catIcon = BuildCategoryVectorIcon(fence.Id, isExpanded ? TileVisuals.DynamicAccentBrush() : TileVisuals.DynamicPrimaryInk());
        catIcon.Margin = new Thickness(0, 0, 9, 0);
        DockPanel.SetDock(catIcon, Dock.Left);
        leftStack.Children.Add(catIcon);
        string catTitle = I18n.CategoryTitle(fence);
        leftStack.Children.Add(new TextBlock
        {
            Text = catTitle,
            FontFamily = TileVisuals.StageTextFont,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TileVisuals.DynamicPrimaryInk(),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Effect = TileVisuals.CardLabelShadow(),
            ToolTip = catTitle
        });
        dock.Children.Add(leftStack);

        var pill = new Border
        {
            Child = dock,
            Height = height,
            CornerRadius = new CornerRadius(13),
            Background = idleBg,
            BorderBrush = idleBorder,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            AllowDrop = true
        };

        pill.MouseEnter += (_, _) => pill.Background = hoverBg;
        pill.MouseLeave += (_, _) => pill.Background = idleBg;
        if (app is not null && hostWindow is not null)
            app.EnableStageDrag(pill, hostWindow, StageRegion.Right, preserveCursor: true);
        pill.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            e.Handled = true;
            string? next = isExpanded ? null : fence.Id;
            ExpandedCategoryChanged?.Invoke(next);
        };

        // Drag onto any collapsed/expanded category pill to move items across categories!
        pill.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DragStageItemFormat) || e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.Move;
                pill.BorderBrush = TileVisuals.DropHighlightRim;
                pill.Background = TileVisuals.DropHighlightBg;
                e.Handled = true;
            }
        };
        pill.DragLeave += (_, _) =>
        {
            pill.BorderBrush = idleBorder;
            pill.Background = idleBg;
        };
        pill.Drop += async (_, e) =>
        {
            pill.BorderBrush = idleBorder;
            pill.Background = idleBg;
            if (app is null) return;
            if (e.Data.GetDataPresent(DragStageItemFormat) && e.Data.GetData(DragStageItemFormat) is string itemId)
            {
                e.Handled = true;
                app.Change(ed => ed.Place(itemId, fence));
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                e.Handled = true;
                await app.Import(files, fence, null, dock: false);
            }
        };

        if (app is not null) pill.ContextMenu = BuildCategoryMenu(fence);
        return pill;
    }

    private Border BuildExpandedDrawer(FenceRecord fence, double bodyHeight, bool animate)
    {
        var drawerGrid = new Grid();
        drawerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        drawerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Top compact Game Launcher / Accelerator Dock strip (for Game fence or any fence with docked items)
        var liveDock = fence.DockItemIds.Where(activeIds.Contains).ToList();
        if (fence.Id == "game" || liveDock.Count > 0)
        {
            var dockBar = new DockPanel
            {
                Height = 32,
                Margin = new Thickness(12, 4, 10, 2),
                Background = Brushes.Transparent,
                AllowDrop = true
            };

            var dockItems = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            foreach (var did in liveDock)
                dockItems.Children.Add(CreateDockMiniTile(did, fence));

            var dockScroll = new ScrollViewer
            {
                Content = dockItems,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            dockScroll.PreviewMouseWheel += (_, e) =>
            {
                dockScroll.ScrollToHorizontalOffset(dockScroll.HorizontalOffset - Math.Sign(e.Delta) * 28);
                e.Handled = true;
            };
            DockPanel.SetDock(dockScroll, Dock.Right);
            dockBar.Children.Add(dockScroll);

            dockBar.Children.Add(new TextBlock
            {
                Text = I18n.CategoryTitle(fence),
                FontFamily = TileVisuals.StageTextFont,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = TileVisuals.DynamicSecondaryInk(),
                VerticalAlignment = VerticalAlignment.Center
            });

            dockBar.DragOver += (_, e) =>
            {
                if (fence.Id == "game" && (e.Data.GetDataPresent(DragStageItemFormat) || e.Data.GetDataPresent(DataFormats.FileDrop)))
                {
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;
                }
            };
            dockBar.Drop += async (_, e) =>
            {
                if (app is null || fence.Id != "game") return;
                if (e.Data.GetDataPresent(DragStageItemFormat) && e.Data.GetData(DragStageItemFormat) is string id)
                {
                    e.Handled = true;
                    app.Change(ed => ed.Dock(id));
                }
                else if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                {
                    e.Handled = true;
                    await app.Import(files, fence, null, dock: true);
                }
            };

            var headerWrap = new StackPanel();
            headerWrap.Children.Add(dockBar);
            headerWrap.Children.Add(new Border { Height = 1, Background = TileVisuals.DynamicDivider(), Margin = new Thickness(12, 0, 12, 0) });
            Grid.SetRow(headerWrap, 0);
            drawerGrid.Children.Add(headerWrap);
        }

        // Scrollable tile wrap panel
        var tiles = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(8, 6, 8, 8)
        };

        foreach (var bid in fence.OrderedBundleIds)
        {
            if (!doc.Bundles.TryGetValue(bid, out var bundle)) continue;
            var companions = (bundle.Mode == "paired" ? LayoutEditor.OrderedTools(bundle) : bundle.CompanionItemIds)
                .Where(activeIds.Contains).ToList();
            string main = bundle.PrimaryItemId;

            if (bundle.Mode == "suite")
            {
                var members = companions.Prepend(main).Where(activeIds.Contains).Distinct().ToList();
                if (members.Count > 0)
                    tiles.Children.Add(CreateSuiteTile(fence, bundle, members));
            }
            else if (activeIds.Contains(main))
            {
                tiles.Children.Add(bundle.Mode == "paired" && companions.Count > 0
                    ? CreatePairedGameCapsule(fence, bundle, companions)
                    : CreateSingleTile(fence, main, bundle));
            }
            else
            {
                foreach (var cid in companions)
                    tiles.Children.Add(CreateSingleTile(fence, cid, bundle));
            }
        }

        if (tiles.Children.Count == 0)
        {
            tiles.Children.Add(new TextBlock
            {
                Text = I18n.T("app.none_items"),
                FontFamily = TileVisuals.StageTextFont,
                FontSize = 12,
                Foreground = TileVisuals.DynamicMutedInk(),
                Margin = new Thickness(10, 12, 0, 12)
            });
        }

        var scroll = new ScrollViewer
        {
            Content = tiles,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Brushes.Transparent
        };
        drawerScroll = scroll;
        Grid.SetRow(scroll, 1);
        drawerGrid.Children.Add(scroll);

        var drawer = new Border
        {
            Child = drawerGrid,
            Height = bodyHeight,
            CornerRadius = new CornerRadius(14),
            Background = TileVisuals.PanelGlass(TileVisuals.ExpandedCategoryAlpha(boxOpacity)),
            BorderBrush = TileVisuals.DynamicGlassRim(showBorders),
            BorderThickness = new Thickness(1),
            AllowDrop = true
        };

        drawer.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DragStageItemFormat) || e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.Move;
                e.Handled = true;
            }
        };
        drawer.Drop += async (_, e) =>
        {
            if (app is null) return;
            if (e.Data.GetDataPresent(DragStageItemFormat) && e.Data.GetData(DragStageItemFormat) is string id)
            {
                e.Handled = true;
                app.Change(ed => ed.Place(id, fence));
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                e.Handled = true;
                await app.Import(files, fence, null, dock: false);
            }
        };

        // Smooth 200ms fade-in + gentle slide on live attach (keep Opacity=1 before Loaded for offscreen/instant renders)
        if (animate && SystemParameters.ClientAreaAnimation)
        {
            var slide = new TranslateTransform();
            drawer.RenderTransform = slide;
            drawer.Loaded += (_, _) =>
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                drawer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190)) { EasingFunction = ease });
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease });
            };
        }

        return drawer;
    }

    private Border CreateDockMiniTile(string id, FenceRecord fence)
    {
        itemIcons.TryGetValue(id, out var iconTask);
        string name = doc.Items.TryGetValue(id, out var item) ? item.DisplayName : id;
        var tile = new Border
        {
            Child = TileVisuals.CreateAsyncIcon(iconTask, 20),
            Padding = new Thickness(3),
            Margin = new Thickness(1.5, 0, 1.5, 0),
            CornerRadius = new CornerRadius(6),
            ToolTip = name,
            Cursor = Cursors.Hand
        };
        TileVisuals.AttachHoverLift(tile);
        WireDragAndLaunch(tile, id, null, isSuite: false, fence, isDock: true);
        if (app is not null) tile.ContextMenu = BuildItemMenu(fence, id, null, isDock: true);
        return tile;
    }

    private Border CreateSingleTile(FenceRecord fence, string id, BundleRecord? bundle)
    {
        itemIcons.TryGetValue(id, out var iconTask);
        var item = doc.Items[id];
        var stack = new StackPanel
        {
            Width = 74,
            Height = 76,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var icon = TileVisuals.CreateAsyncIcon(iconTask, 40);
        icon.Margin = new Thickness(0, 4, 0, 4);
        stack.Children.Add(icon);
        stack.Children.Add(TileVisuals.CreateIconLabel(DisplayNames.Short(item), 11.5, 68, maxLines: 2, forCard: true));

        var tile = new Border
        {
            Child = stack,
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(2, 2, 2, 2),
            ToolTip = item.DisplayName,
            Cursor = Cursors.Hand,
            AllowDrop = true
        };
        TileVisuals.AttachHoverLift(tile);
        WireDragAndLaunch(tile, id, bundle, isSuite: false, fence, isDock: false);
        WireBundleTileDrop(tile, fence, bundle);
        if (app is not null) tile.ContextMenu = BuildItemMenu(fence, id, bundle, isDock: false);
        return tile;
    }

    private Border CreateSuiteTile(FenceRecord fence, BundleRecord bundle, List<string> memberIds)
    {
        var tasks = memberIds.Select(id => itemIcons.TryGetValue(id, out var t) ? t : null);
        var stack = new StackPanel
        {
            Width = 74,
            Height = 76,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var thumb = TileVisuals.CreateSuiteThumbnail(tasks, 40);
        thumb.Margin = new Thickness(0, 4, 0, 4);
        stack.Children.Add(thumb);
        string suiteName = bundle.Title ?? I18n.CategoryTitle(fence);
        stack.Children.Add(TileVisuals.CreateIconLabel(suiteName, 11.5, 68, maxLines: 2, forCard: true));

        var tile = new Border
        {
            Child = stack,
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(2, 2, 2, 2),
            ToolTip = I18n.F("stage.suite_count", suiteName, memberIds.Count),
            Cursor = Cursors.Hand,
            AllowDrop = true
        };
        TileVisuals.AttachHoverLift(tile);
        WireDragAndLaunch(tile, bundle.PrimaryItemId, bundle, isSuite: true, fence, isDock: false);
        WireBundleTileDrop(tile, fence, bundle);
        if (app is not null) tile.ContextMenu = BuildItemMenu(fence, bundle.PrimaryItemId, bundle, isDock: false);
        return tile;
    }

    private Border CreatePairedGameCapsule(FenceRecord fence, BundleRecord bundle, List<string> companions)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var primary = CreateSingleTile(fence, bundle.PrimaryItemId, bundle);
        primary.Margin = new Thickness(1);
        row.Children.Add(primary);

        // Crisp vertical hairline divider separating game and companion tools
        row.Children.Add(new Border
        {
            Width = 1,
            Background = TileVisuals.DynamicDivider(),
            Margin = new Thickness(2, 12, 4, 12)
        });

        // 20 DIP companion micro-icons (Astra review note: 18-20 DIP, independent tooltip & direct launch)
        var compPanel = new WrapPanel
        {
            Orientation = Orientation.Vertical,
            Height = Math.Clamp(companions.Count, 1, 2) * 28,
            VerticalAlignment = VerticalAlignment.Center
        };
        foreach (var cid in companions)
        {
            var capturedCid = cid;
            itemIcons.TryGetValue(capturedCid, out var cTask);
            string cName = doc.Items.TryGetValue(capturedCid, out var ci) ? ci.DisplayName : capturedCid;
            var mini = new Border
            {
                Child = TileVisuals.CreateAsyncIcon(cTask, 20),
                Opacity = bundle.LaunchChain.Any(s => s.ItemId == cid) ? 1 : .55,
                Padding = new Thickness(3),
                Margin = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                ToolTip = cName,
                Cursor = Cursors.Hand
            };
            TileVisuals.AttachHoverLift(mini);
            WireDragAndLaunch(mini, capturedCid, bundle, isSuite: false, fence, isDock: false);
            if (app is not null) mini.ContextMenu = BuildItemMenu(fence, capturedCid, bundle, isDock: false);
            compPanel.Children.Add(mini);
        }
        row.Children.Add(compPanel);

        // Hover ⚡ launch chain button
        var bolt = new Border
        {
            Child = new TextBlock
            {
                Text = "⚡",
                FontSize = 13.5,
                Foreground = TileVisuals.LightningGold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            },
            Width = 24,
            Height = 26,
            CornerRadius = new CornerRadius(7),
            Margin = new Thickness(2, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            ToolTip = I18n.T("stage.pair_launch"),
            Visibility = Visibility.Hidden,
            Cursor = Cursors.Hand
        };
        bolt.MouseEnter += (_, _) => bolt.Background = TileVisuals.TileHoverBg;
        bolt.MouseLeave += (_, _) => bolt.Background = Brushes.Transparent;
        bolt.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            dragItemId = null;
            app?.Launch(bundle.PrimaryItemId, chain: true);
        };
        row.Children.Add(bolt);

        var frame = new Border
        {
            Child = row,
            CornerRadius = new CornerRadius(11),
            Background = TileVisuals.Palette.IsLightGlass
                ? new SolidColorBrush(Color.FromArgb(24, 18, 22, 30))
                : new SolidColorBrush(Color.FromArgb(20, 255, 255, 255)),
            BorderBrush = TileVisuals.DynamicCardBorder(),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(2, 2, 2, 2),
            AllowDrop = true
        };
        frame.MouseEnter += (_, _) => { if (bundle.LaunchChain.Count > 0) bolt.Visibility = Visibility.Visible; };
        frame.MouseLeave += (_, _) => bolt.Visibility = Visibility.Hidden;
        WireBundleTileDrop(frame, fence, bundle);
        return frame;
    }

    private void WireDragAndLaunch(Border tile, string itemId, BundleRecord? bundle, bool isSuite, FenceRecord fence, bool isDock)
    {
        tile.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            dragOrigin = e.GetPosition(this);
            dragItemId = itemId;
            dragBundleId = bundle?.Id;
            armedSuiteTile = isSuite ? tile : null;

            if (!isSuite && e.ClickCount == 2)
            {
                dragItemId = null;
                app?.Launch(itemId);
            }
        };

        tile.MouseLeftButtonUp += (_, e) =>
        {
            bool triggerSuite = isSuite && armedSuiteTile == tile && bundle is not null && app is not null;
            armedSuiteTile = null;
            dragItemId = null;
            if (triggerSuite)
            {
                e.Handled = true;
                new SuitePopoverWindow(app!, bundle!,
                    tile.PointToScreen(new Point(tile.ActualWidth / 2, tile.ActualHeight))).Show();
            }
        };

        tile.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || dragItemId != itemId) return;
            if ((e.GetPosition(this) - dragOrigin).Length < 7) return;
            dragItemId = null;
            armedSuiteTile = null;
            var data = new DataObject();
            data.SetData(DragStageItemFormat, itemId);
            if (!isDock && dragBundleId is not null) data.SetData(DragStageBundleFormat, dragBundleId);
            DragDrop.DoDragDrop(tile, data, DragDropEffects.Move | DragDropEffects.Copy);
        };
    }

    private void WireBundleTileDrop(Border tile, FenceRecord fence, BundleRecord? targetBundle)
    {
        tile.DragOver += (_, e) =>
        {
            if (e.Data.GetDataPresent(DragStageItemFormat) || e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.Move;
                e.Handled = true;
            }
        };

        tile.Drop += async (_, e) =>
        {
            if (app is null || targetBundle is null) return;
            var pos = e.GetPosition(tile);
            bool centerZone = pos.X > tile.ActualWidth * 0.25 && pos.X < tile.ActualWidth * 0.75;

            if (e.Data.GetDataPresent(DragStageItemFormat) && e.Data.GetData(DragStageItemFormat) is string sourceId)
            {
                e.Handled = true;
                if (centerZone && fence.Id == "game" && targetBundle.Mode != "suite" && sourceId != targetBundle.PrimaryItemId)
                {
                    app.Change(ed => ed.Attach(targetBundle, sourceId));
                }
                else
                {
                    bool after = pos.X >= tile.ActualWidth / 2;
                    int idx = fence.OrderedBundleIds.IndexOf(targetBundle.Id);
                    string? beforeId = !after
                        ? targetBundle.Id
                        : (idx >= 0 && idx + 1 < fence.OrderedBundleIds.Count ? fence.OrderedBundleIds[idx + 1] : null);
                    app.Change(ed => ed.Place(sourceId, fence, beforeId));
                }
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                e.Handled = true;
                await app.Import(files, fence, centerZone && fence.Id == "game" ? targetBundle : null, dock: false);
            }
        };
    }

    internal ContextMenu BuildItemMenu(FenceRecord fence, string id, BundleRecord? bundle, bool isDock)
    {
        var menu = new ContextMenu();
        var item = doc.Items[id];
        bool isSuite = bundle?.Mode == "suite";

        if (!isSuite)
        {
            var open = new MenuItem { Header = I18n.T("app.open") };
            open.Click += (_, _) => app!.Launch(id);
            menu.Items.Add(open);
        }

        if (bundle is { Mode: "paired", LaunchChain.Count: > 0 } && bundle.PrimaryItemId == id)
        {
            var chain = new MenuItem { Header = I18n.T("stage.pair_launch_icon") };
            chain.Click += (_, _) => app!.Launch(id, chain: true);
            menu.Items.Add(chain);

            var editChain = new MenuItem { Header = I18n.T("menu.edit_chain") };
            editChain.Click += (_, _) => { if (EditorDialog.Chain(doc, bundle)) app!.RefreshItems(); };
            menu.Items.Add(editChain);
        }

        string favType = isSuite || (bundle is { Mode: "paired" } && bundle.PrimaryItemId == id) ? "bundle" : "item";
        string favId = favType == "bundle" ? bundle!.Id : id;
        if (!FavoritesService.Represents(doc, favType, favId))
        {
            var pinFav = new MenuItem { Header = I18n.T("menu.add_to_favorites") };
            pinFav.Click += (_, _) => app!.AddFavorite(favType, favId);
            menu.Items.Add(pinFav);
        }

        int actions = menu.Items.Count;
        bool companion = bundle is { Mode: "paired" } && bundle.PrimaryItemId != id && bundle.CompanionItemIds.Contains(id);
        if (!isDock && bundle is not null && !isSuite && (fence.Id == "game" || bundle.Mode == "paired"))
        {
            if (bundle.PrimaryItemId == id)
            {
                var pair = new MenuItem { Header = I18n.T("menu.add_companion") };
                pair.Click += (_, _) => app!.PickCompanions(bundle);
                menu.Items.Add(pair);
                var detach = new MenuItem { Header = I18n.T("menu.detach_companion") };
                foreach (var tool in LayoutEditor.OrderedTools(bundle).Where(doc.Items.ContainsKey))
                {
                    var choice = new MenuItem { Header = doc.Items[tool].DisplayName };
                    choice.Click += (_, _) => app!.Change(ed => ed.Detach(bundle, tool));
                    detach.Items.Add(choice);
                }
                if (detach.HasItems) menu.Items.Add(detach);
            }
            else if (bundle.CompanionItemIds.Contains(id))
            {
                var unpair = new MenuItem { Header = I18n.T("menu.detach_companion") };
                unpair.Click += (_, _) => app!.Change(ed => ed.Detach(bundle, id));
                menu.Items.Add(unpair);
            }
        }

        if (isSuite && bundle is not null)
        {
            var addMember = new MenuItem { Header = I18n.T("menu.add_member") };
            addMember.Click += (_, _) =>
            {
                var existing = LayoutEditor.Members(bundle).ToHashSet();
                var picked = EditorDialog.Pick(app!, I18n.T("dialog.add_suite_members"), app!.Active.Keys.Where(x => !existing.Contains(x)));
                if (picked.Count > 0) app.Change(ed => { foreach (var p in picked) ed.Attach(bundle, p); });
            };
            menu.Items.Add(addMember);

            var dissolve = new MenuItem { Header = I18n.T("menu.dissolve_suite") };
            dissolve.Click += (_, _) => app!.Change(ed => ed.Dissolve(bundle));
            menu.Items.Add(dissolve);
        }
        else if (!isDock && bundle is not null && bundle.Mode == "single")
        {
            var group = new MenuItem { Header = I18n.T("menu.group_suite") };
            group.Click += (_, _) =>
            {
                var picked = EditorDialog.Pick(app!, I18n.T("dialog.pick_suite_members"), app!.Active.Keys.Where(x => x != id));
                if (picked.Count == 0) return;
                if (EditorDialog.NameOf(I18n.T("dialog.suite_name"), DisplayNames.Short(item)) is { } name)
                    app.Change(ed => ed.Group(bundle, name, picked));
            };
            menu.Items.Add(group);
        }

        var moveMenu = new MenuItem { Header = companion ? I18n.T("menu.place_also_to") : I18n.T("menu.move_to_category") };
        foreach (var target in doc.Fences.Where(f => f != fence))
        {
            var dest = target;
            var mi = new MenuItem { Header = I18n.CategoryTitle(dest) };
            mi.Click += (_, _) => app!.Change(ed =>
            {
                if (isSuite) ed.Move(bundle!, dest);
                else ed.Place(id, dest);
                if (doc.SmartGrouping && bundle?.Mode=="single") doc.CategoryRules[SmartDesktop.RuleKey(item)]=dest.Id;
            });
            moveMenu.Items.Add(mi);
        }
        if (moveMenu.Items.Count > 0) menu.Items.Add(moveMenu);

        if (fence.Id == "game" && (isDock || bundle?.Mode == "single"))
        {
            var dockItem = new MenuItem { Header = isDock ? I18n.T("menu.undock_game") : I18n.T("menu.dock_game") };
            dockItem.Click += (_, _) => app!.Change(ed => { if (isDock) ed.Place(id, fence); else ed.Dock(id); });
            menu.Items.Add(dockItem);
        }

        if (actions > 0 && menu.Items.Count > actions) menu.Items.Insert(actions, new Separator());
        if (item.IsExternal && !isSuite)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            var forget = new MenuItem { Header = I18n.T("menu.remove_external") };
            forget.Click += (_, _) => app!.ForgetExternal(id);
            menu.Items.Add(forget);
        }

        return menu;
    }

    internal ContextMenu BuildCategoryMenu(FenceRecord fence)
    {
        var menu = new ContextMenu();
        var rename = new MenuItem { Header = I18n.T("menu.rename_category") };
        rename.Click += (_, _) =>
        {
            if (EditorDialog.NameOf(I18n.T("dialog.rename_category_title"), I18n.CategoryTitle(fence)) is { } name)
                app!.Change(_ => fence.Title = name);
        };
        menu.Items.Add(rename);

        var add = new MenuItem { Header = I18n.T("tray.new_category") };
        add.Click += (_, _) => app!.AddFence();
        menu.Items.Add(add);

        if (doc.Fences.Count > 1)
        {
            var del = new MenuItem { Header = I18n.T("menu.delete_category") };
            del.Click += (_, _) => app!.RemoveFenceByRecord(fence);
            menu.Items.Add(del);
        }

        menu.Items.Add(new Separator());
        bool locked = app!.Document.Stage.LockPositions;
        var resetRight = new MenuItem
        {
            Header = I18n.T("menu.reset_right_pos"),
            IsEnabled = !locked && app.Document.Stage.RightPosition is not null
        };
        resetRight.Click += (_, _) => app.ResetRightPosition();
        menu.Items.Add(resetRight);
        if (app.CanUndoLayout)
        {
            var undo = new MenuItem { Header = I18n.T("media.undo_pos"), InputGestureText = "Ctrl+Z" };
            undo.Click += (_, _) => app.UndoLastLayoutOperation();
            menu.Items.Add(undo);
        }

        menu.Items.Add(new Separator());
        var settings = new MenuItem { Header = I18n.T("tray.settings") };
        settings.Click += (_, _) => app.OpenSettings();
        menu.Items.Add(settings);
        return menu;
    }

    private int CountLiveItems(FenceRecord fence)
    {
        int count = fence.DockItemIds.Count(activeIds.Contains);
        foreach (var bid in fence.OrderedBundleIds)
        {
            if (!doc.Bundles.TryGetValue(bid, out var b)) continue;
            if (b.Mode == "suite")
            {
                if (LayoutEditor.Members(b).Any(activeIds.Contains)) count++;
            }
            else if (activeIds.Contains(b.PrimaryItemId))
            {
                count++;
            }
        }
        return count;
    }

    internal static Viewbox BuildCategoryVectorIcon(string fenceId, Brush? strokeOverride = null)
    {
        string geom = fenceId switch
        {
            // Gamepad
            "game" => "M6,9 H18 A4,4 0 0,1 21.8,14.2 L21,17.2 A2.2,2.2 0 0,1 17.2,17.8 L15.2,15.5 H8.8 L6.8,17.8 A2.2,2.2 0 0,1 3,17.2 L2.2,14.2 A4,4 0 0,1 6,9 Z M7.5,11 V14 M6,12.5 H9 M16.5,11.5 H16.6 M18.3,13.2 H18.4",
            // Camera / Film
            "media" => "M4,7 H8 L9.8,4.8 H14.2 L16,7 H20 A1.8,1.8 0 0,1 21.8,8.8 V18.2 A1.8,1.8 0 0,1 20,20 H4 A1.8,1.8 0 0,1 2.2,18.2 V8.8 A1.8,1.8 0 0,1 4,7 Z M12,9.8 A3.6,3.6 0 1,0 12,17 A3.6,3.6 0 1,0 12,9.8 Z",
            // Open Book
            "study" => "M3,6.2 C6,5.2 9.5,5.6 12,7.5 C14.5,5.6 18,5.2 21,6.2 V18.5 C18,17.5 14.5,17.8 12,19.6 C9.5,17.8 6,17.5 3,18.5 Z M12,7.5 V19.5",
            // Daily / Spark Grid
            "daily" => "M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z",
            // Wrench / Sliders
            "tools" => "M4,7 H20 M4,12 H20 M4,17 H20 M9,5 V9 M15,10 V14 M11,15 V19",
            // Folder
            "files" => "M3,7 A1.6,1.6 0 0,1 4.6,5.4 H9.5 L11.4,7.4 H19.4 A1.6,1.6 0 0,1 21,9 V17.4 A1.6,1.6 0 0,1 19.4,19 H4.6 A1.6,1.6 0 0,1 3,17.4 Z",
            // Default custom category tag
            _ => "M5,5 H19 A1.5,1.5 0 0,1 20.5,6.5 V17.5 A1.5,1.5 0 0,1 19,19 H5 A1.5,1.5 0 0,1 3.5,17.5 V6.5 A1.5,1.5 0 0,1 5,5 Z M8,10 H16 M8,14 H13"
        };

        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(geom),
            Stroke = strokeOverride ?? TileVisuals.DynamicPrimaryInk(),
            StrokeThickness = 1.65,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        });
        return new Viewbox
        {
            Width = 16,
            Height = 16,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas
        };
    }
}
