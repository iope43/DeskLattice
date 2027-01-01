using System.Windows;
using System.Windows.Controls;
using DeskFlow.Services;
using static DeskFlow.UI.SurfaceKit;

namespace DeskFlow.UI;

internal sealed record CitySelectionResult(CityOption? City, string? TypedName, bool AutoLocate);

internal sealed class EditorDialog : Flyout
{
    private EditorDialog(string title, double width = 370) : base(width, title) => Heading(title);

    private void Finish(Action save)
    {
        var ok = Button(I18n.T("app.done"), save, true);
        ok.IsDefault = true;
        var bar = Row(Button(I18n.T("app.cancel"), Close), ok);
        bar.HorizontalAlignment = HorizontalAlignment.Right;
        bar.Margin = new(0, 10, 0, 0);
        Panel.Children.Add(bar);
    }

    internal static bool Categories(App app, bool first, Func<EditorDialog,bool?>? present = null)
    {
        var doc = app.Document;
        var dlg = new EditorDialog(I18n.F("dialog.categories_title", app.Active.Count), 500);
        var options = SmartDesktop.Names.ToDictionary(p => p.Key, p => I18n.CategoryTitle(p.Key, p.Value));
        foreach (var fence in doc.Fences) options[fence.Id] = I18n.CategoryTitle(fence);
        var smart = new CheckBox { Content=I18n.T("dialog.auto_classify_new"), Foreground=Ink, IsChecked=doc.SmartGrouping, Margin=new(0,6,22,8) };
        var recommend = new CheckBox { Content=I18n.T("dialog.recommend_favorites"), Foreground=Ink, IsChecked=doc.RecommendFavorites,
            ToolTip=I18n.T("dialog.recommend_tip"), Margin=new(0,6,0,8) };
        if (app.Options.WorkspaceMode == WorkspaceMode.ClassicFences) recommend.Visibility = Visibility.Collapsed;
        dlg.Panel.Children.Add(Row(smart,recommend));
        var list = new StackPanel();
        var edits = new List<(BundleRecord Bundle, string From, ComboBox Choice)>();
        foreach (var f in doc.Fences.OrderByDescending(x=>x.Id=="review"))
        {
            var children = new StackPanel();
            foreach (var id in f.DockItemIds.Where(app.Active.ContainsKey))
                children.Children.Add(Text(doc.Items[id].DisplayName,13,Muted));
            foreach (var key in f.OrderedBundleIds)
            {
                if (!doc.Bundles.TryGetValue(key,out var b) || !LayoutEditor.Members(b).Any(app.Active.ContainsKey) ||
                    !doc.Items.TryGetValue(b.PrimaryItemId,out var item)) continue;
                var name = Text(b.Title ?? item.DisplayName);
                name.Width=245;
                name.TextWrapping=TextWrapping.NoWrap;
                name.TextTrimming=TextTrimming.CharacterEllipsis;
                name.ToolTip=item.FilePath;
                var choice=new ComboBox { ItemsSource=options, DisplayMemberPath="Value", SelectedValuePath="Key",
                    SelectedValue=f.Id, Width=126, Margin=new(0,3,0,3), ToolTip=I18n.T("dialog.change_cat_tip") };
                edits.Add((b,f.Id,choice));
                children.Children.Add(Row(name,choice));
            }
            if (children.Children.Count>0)
                list.Children.Add(new Expander { Header=$"{I18n.CategoryTitle(f)}   {children.Children.Count}", Foreground=Ink, FontSize=14,
                    Content=children, IsExpanded=f.Id=="review", Padding=new(10,4,0,4), Margin=new(0,5,0,5) });
        }
        if (list.Children.Count==0) list.Children.Add(Text(I18n.T("dialog.desktop_empty"),13,Muted));
        dlg.Panel.Children.Add(Scroll(list,Math.Clamp(SystemParameters.WorkArea.Height-220,100,520)));
        var apply = Button(first ? I18n.T("dialog.apply_takeover") : I18n.T("app.save"), ()=>dlg.DialogResult=true,true);
        var buttons=Row(Button(first ? I18n.T("dialog.keep_native") : I18n.T("app.cancel"), dlg.Close),apply);
        if (!first)
        {
            var suggest=Button(I18n.T("dialog.prefill_suggest"),()=>
            {
                foreach (var (bundle,_,choice) in edits)
                    if (bundle.Mode=="single" && doc.Items.TryGetValue(bundle.PrimaryItemId,out var item))
                    {
                        var target=SmartDesktop.Suggest(doc,item);
                        if (target!="review") choice.SelectedValue=target;
                    }
            });
            suggest.ToolTip=I18n.T("dialog.prefill_tip");
            buttons.Children.Insert(0,suggest);
        }
        buttons.HorizontalAlignment=HorizontalAlignment.Right;
        buttons.Margin=new(0,14,0,0);
        dlg.Panel.Children.Add(buttons);
        if ((present==null ? dlg.ShowDialog() : present(dlg))!=true) return false;
        doc.SmartGrouping=smart.IsChecked==true;
        doc.RecommendFavorites=recommend.IsChecked==true;
        if (!doc.RecommendFavorites) { doc.LaunchHistory.Clear(); doc.SuggestedKeys.Clear(); }
        var editor=new LayoutEditor(doc);
        foreach (var (b,from,choice) in edits)
        {
            if (choice.SelectedValue is not string to || to==from || !doc.Bundles.ContainsKey(b.Id) ||
                !doc.Items.TryGetValue(b.PrimaryItemId,out var item) ||
                (!doc.Fences.Any(f=>f.Id==to) && !SmartDesktop.Names.ContainsKey(to))) continue;
            editor.Move(b,SmartDesktop.Ensure(doc,to));
            if (b.Mode=="single") doc.CategoryRules[SmartDesktop.RuleKey(item)]=to;
        }
        if (doc.RecommendFavorites) SmartDesktop.Recommend(doc,app.Active.Keys.ToHashSet(),DateTime.UtcNow);
        return true;
    }

    internal static string? NameOf(string title, string current)
    {
        var dialog = new EditorDialog(title);
        var field = Input(current);
        field.MaxLength = 32;
        dialog.Panel.Children.Add(field);
        dialog.Loaded += (_, _) => { field.Focus(); field.SelectAll(); };
        dialog.Finish(() => { if (!string.IsNullOrWhiteSpace(field.Text)) dialog.DialogResult = true; });
        return dialog.ShowDialog() == true ? field.Text.Trim() : null;
    }

    internal static List<string> Pick(App app, string title, IEnumerable<string> candidates, List<string>? initial=null, int required=0)
    {
        var dlg = new EditorDialog(title, 410);
        var filter = Input();
        filter.ToolTip = I18n.T("dialog.filter_name");
        dlg.Panel.Children.Add(filter);
        var list = new StackPanel();
        var boxes = candidates.Distinct().Where(app.Active.ContainsKey)
            .OrderBy(id => app.Document.Items[id].DisplayName).Select(id =>
            {
                var item = app.Document.Items[id];
                var check = new CheckBox { Content = item.DisplayName, Tag = id, ToolTip = item.FilePath,
                    Foreground = Ink, Margin = new(5, 7, 5, 7), FontSize = 13 };
                list.Children.Add(check);
                return check;
            }).ToList();
        if (boxes.Count == 0) list.Children.Add(Text(I18n.T("dialog.no_addable"), 13, Muted));
        filter.TextChanged += (_, _) =>
        {
            foreach (var box in boxes) box.Visibility = ((string)box.Content).Contains(filter.Text, StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible : Visibility.Collapsed;
        };
        dlg.Panel.Children.Add(Scroll(list, 310));
        if(required>0)
        {
            void UpdateCount()=>dlg.Title=$"{title}   {boxes.Count(b=>b.IsChecked==true)} / {required}";
            var count=Text("",13,Muted);
            dlg.Panel.Children.Add(count);
            foreach(var box in boxes)
            {
                box.IsChecked=initial?.Contains((string)box.Tag)==true;
                box.Click+=(_,_)=>{
                    if(required==1) foreach(var other in boxes.Where(x=>x!=box)) other.IsChecked=false;
                    UpdateCount(); count.Text=dlg.Title;
                };
            }
            UpdateCount(); count.Text=dlg.Title;
        }
        dlg.Finish(() => {
            if(required>0 && boxes.Count(b=>b.IsChecked==true)!=required) { Alert(dlg, I18n.F("dialog.pick_exact_count", required), title); return; }
            dlg.DialogResult=true;
        });
        return dlg.ShowDialog() == true ? boxes.Where(b => b.IsChecked == true).Select(b => (string)b.Tag).ToList() : [];
    }

    internal static bool Chain(LayoutDocument doc, BundleRecord b)
    {
        var dlg = new EditorDialog(I18n.T("dialog.chain_title"), 584);
        var list = new StackPanel();
        dlg.Panel.Children.Add(Scroll(list, 340));
        var rows = new List<(string Id, CheckBox Enabled, TextBox Delay, ComboBox Mode, StackPanel Row)>();
        foreach (var id in b.LaunchChain.Select(s => s.ItemId).Concat(LayoutEditor.Members(b)).Distinct().Where(doc.Items.ContainsKey))
        {
            var step = b.LaunchChain.Find(s => s.ItemId == id);
            var enabled = new CheckBox { Content = Text(doc.Items[id].DisplayName), Width = 150, IsChecked = step != null,
                ToolTip = doc.Items[id].FilePath, VerticalContentAlignment = VerticalAlignment.Center };
            var delay = Input((step?.DelayMs ?? 0).ToString());
            delay.Width = 68;
            delay.ToolTip = I18n.T("dialog.delay_tip");
            var mode = new ComboBox { ItemsSource = new[] { I18n.T("dialog.wait_delay"), I18n.T("dialog.wait_idle"), I18n.T("dialog.wait_confirm") }, Width = 148,
                SelectedIndex = step?.Wait switch { "idle" => 1, "confirm" => 2, _ => 0 }, Margin = new(6, 0, 6, 0) };
            var line = Row(enabled, delay, Text(" ms", 11, Muted), mode);
            line.Children.Add(Button("↑", () => Move(-1)));
            line.Children.Add(Button("↓", () => Move(1)));
            rows.Add((id, enabled, delay, mode, line));
            list.Children.Add(line);
            void Move(int delta)
            {
                int index = rows.FindIndex(r => r.Id == id);
                int at = index + delta;
                if (at < 0 || at >= rows.Count) return;
                (rows[index], rows[at]) = (rows[at], rows[index]);
                list.Children.Remove(line);
                list.Children.Insert(at, line);
            }
        }
        dlg.Finish(() =>
        {
            var steps = new List<LaunchStep>();
            foreach (var r in rows.Where(r => r.Enabled.IsChecked == true))
            {
                if (!int.TryParse(r.Delay.Text, out int ms) || ms is < 0 or > 600000)
                {
                    Alert(dlg, I18n.T("dialog.delay_range_err"), I18n.T("dialog.chain_title"));
                    r.Delay.Focus();
                    return;
                }
                steps.Add(new(r.Id, ms, r.Mode.SelectedIndex switch { 1 => "idle", 2 => "confirm", _ => "delay" }));
            }
            if (steps.All(s => s.ItemId != b.PrimaryItemId)) { Alert(dlg, I18n.T("dialog.primary_required"), I18n.T("dialog.chain_title")); return; }
            b.LaunchChain = steps;
            dlg.DialogResult = true;
        });
        return dlg.ShowDialog() == true;
    }

    internal static CitySelectionResult? PickCity(WeatherService weather, WeatherConfig current)
    {
        var dlg = new EditorDialog(I18n.T("dialog.city_title"), 400);
        var query = Input(current.AutoLocate ? "" : current.CityName);
        query.ToolTip = I18n.T("dialog.city_hint");
        query.IsEnabled = !current.AutoLocate;
        dlg.Panel.Children.Add(query);

        var list = new StackPanel { Margin = new Thickness(0, 8, 0, 4) };
        var listScroll = Scroll(list, 260);
        listScroll.IsEnabled = !current.AutoLocate;
        listScroll.Opacity = current.AutoLocate ? 0.45 : 1.0;
        dlg.Panel.Children.Add(listScroll);

        var autoCheck = new CheckBox
        {
            Content = I18n.T("dialog.city_auto_check"),
            IsChecked = current.AutoLocate,
            Foreground = Ink,
            Margin = new Thickness(2, 6, 2, 2),
            FontSize = 12.5
        };
        dlg.Panel.Children.Add(autoCheck);

        CityOption? chosen = !current.AutoLocate && !string.IsNullOrWhiteSpace(current.CityName) &&
                             current.Latitude is { } lat && current.Longitude is { } lon
            ? new CityOption(current.CityName, "", lat, lon)
            : null;
        System.Threading.CancellationTokenSource? searchCts = null;

        void RenderCities(IEnumerable<CityOption> cities)
        {
            list.Children.Clear();
            int count = 0;
            foreach (var c in cities)
            {
                count++;
                var opt = c;
                var row = Button(opt.DisplayLabel, () =>
                {
                    autoCheck.IsChecked = false;
                    chosen = opt;
                    dlg.DialogResult = true;
                });
                row.HorizontalContentAlignment = HorizontalAlignment.Left;
                row.HorizontalAlignment = HorizontalAlignment.Stretch;
                row.Margin = new Thickness(0, 2, 0, 2);
                list.Children.Add(row);
            }
            if (count == 0) list.Children.Add(Text(I18n.T("dialog.city_not_found"), 12.5, Muted));
        }

        RenderCities(WeatherService.SearchBuiltIn(query.Text).Take(24));

        autoCheck.Click += (_, _) =>
        {
            bool auto = autoCheck.IsChecked == true;
            query.IsEnabled = !auto;
            listScroll.IsEnabled = !auto;
            listScroll.Opacity = auto ? 0.45 : 1.0;
            if (auto) chosen = null;
            else { query.Focus(); query.SelectAll(); }
        };

        query.TextChanged += async (_, _) =>
        {
            // P1 fix: editing text clears previous city selection so Enter/OK never falls back to stale city!
            chosen = null;
            searchCts?.Cancel();
            searchCts?.Dispose();
            searchCts = new System.Threading.CancellationTokenSource();
            var ct = searchCts.Token;
            string text = query.Text.Trim();
            RenderCities(WeatherService.SearchBuiltIn(text).Take(24));
            if (text.Length < 2) return;
            try
            {
                await Task.Delay(260, ct);
                var results = await weather.SearchCitiesAsync(text, ct);
                if (!ct.IsCancellationRequested && dlg.IsLoaded)
                    RenderCities(results);
            }
            catch (OperationCanceledException) { }
        };

        dlg.Loaded += (_, _) => { if (query.IsEnabled) { query.Focus(); query.SelectAll(); } };
        dlg.Closed += (_, _) => { searchCts?.Cancel(); searchCts?.Dispose(); };
        dlg.Finish(() =>
        {
            if (autoCheck.IsChecked == true)
            {
                chosen = null;
                dlg.DialogResult = true;
                return;
            }
            string typed = query.Text.Trim();
            if (chosen is null && !string.IsNullOrWhiteSpace(typed))
            {
                var matches = WeatherService.SearchBuiltIn(typed);
                chosen = matches.FirstOrDefault(c => string.Equals(c.Name, typed, StringComparison.OrdinalIgnoreCase))
                         ?? matches.FirstOrDefault();
            }
            dlg.DialogResult = true;
        });

        if (dlg.ShowDialog() != true) return null;
        return ResolveCitySelection(autoCheck.IsChecked == true, chosen, query.Text);
    }

    internal static CitySelectionResult ResolveCitySelection(bool autoLocate, CityOption? chosen, string rawQuery)
    {
        if (autoLocate) return new CitySelectionResult(null, null, true);
        string typed = rawQuery?.Trim() ?? "";
        if (chosen is not null && (string.IsNullOrWhiteSpace(typed) ||
            string.Equals(chosen.Name, typed, StringComparison.OrdinalIgnoreCase)))
            return new CitySelectionResult(chosen, chosen.Name, false);
        if (!string.IsNullOrWhiteSpace(typed))
        {
            var matches = WeatherService.SearchBuiltIn(typed);
            var resolved = matches.FirstOrDefault(c => string.Equals(c.Name, typed, StringComparison.OrdinalIgnoreCase))
                           ?? matches.FirstOrDefault();
            return new CitySelectionResult(resolved, typed, false);
        }
        return new CitySelectionResult(null, null, false);
    }

    internal static RailSlotRef? PickRailReplacement(App app)
    {
        var dlg = new EditorDialog(I18n.T("dialog.replace_rail_title"), 410);
        var filter = Input();
        dlg.Panel.Children.Add(filter);
        var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        RailSlotRef? chosen = null;

        var rows = new List<(string Label, Button Row)>();
        foreach (var sys in SystemItems.All)
        {
            var s = sys;
            var btn = Button(I18n.F("sys.prefix", s.LocalizedName), () =>
            {
                chosen = new RailSlotRef { Kind = "system", TargetId = s.Id };
                dlg.DialogResult = true;
            });
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            rows.Add((s.LocalizedName, btn));
            list.Children.Add(btn);
        }

        foreach (var id in app.Active.Keys.OrderBy(id => app.Document.Items[id].DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = app.Document.Items[id];
            var captured = id;
            var btn = Button(item.DisplayName, () =>
            {
                chosen = new RailSlotRef { Kind = "item", TargetId = captured };
                dlg.DialogResult = true;
            });
            btn.HorizontalContentAlignment = HorizontalAlignment.Left;
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            rows.Add((item.DisplayName, btn));
            list.Children.Add(btn);
        }

        filter.TextChanged += (_, _) =>
        {
            foreach (var (label, row) in rows)
                row.Visibility = label.Contains(filter.Text, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible : Visibility.Collapsed;
        };
        dlg.Panel.Children.Add(Scroll(list, 320));
        return dlg.ShowDialog() == true ? chosen : null;
    }

    internal static List<RailSlotRef>? ManageRailSlots(App app)
    {
        int cap = LeftRailService.TargetSlotCount;
        var dlg = new EditorDialog(I18n.F("dialog.manage_rail_title", cap), 420);
        var filter = Input();
        dlg.Panel.Children.Add(filter);
        var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        var countText = Text("", 12.5, Muted);
        countText.Margin = new Thickness(2, 6, 2, 0);

        var currentKeys = app.Document.Stage.LeftRailSlots
            .Select(s => $"{s.Kind}:{s.TargetId}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var boxes = new List<(RailSlotRef Slot, CheckBox Box)>();

        void AddOption(RailSlotRef slot, string label, string tip)
        {
            var box = new CheckBox
            {
                Content = label,
                ToolTip = tip,
                IsChecked = currentKeys.Contains($"{slot.Kind}:{slot.TargetId}"),
                Foreground = Ink,
                Margin = new Thickness(4, 6, 4, 6),
                FontSize = 13
            };
            boxes.Add((slot, box));
            list.Children.Add(box);
        }

        foreach (var sys in SystemItems.All)
            AddOption(new RailSlotRef { Kind = "system", TargetId = sys.Id }, I18n.F("sys.prefix", sys.LocalizedName), sys.ParsingPath);

        foreach (var id in app.Active.Keys.OrderBy(id => app.Document.Items[id].DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = app.Document.Items[id];
            AddOption(new RailSlotRef { Kind = "item", TargetId = id }, item.DisplayName, item.FilePath);
        }

        void RefreshCount() => countText.Text = I18n.F("dialog.selected_ratio", boxes.Count(x => x.Box.IsChecked == true), cap);
        foreach (var (_, box) in boxes)
        {
            box.Click += (_, _) =>
            {
                if (box.IsChecked == true && boxes.Count(x => x.Box.IsChecked == true) > cap)
                {
                    box.IsChecked = false;
                    return;
                }
                RefreshCount();
            };
        }
        RefreshCount();

        filter.TextChanged += (_, _) =>
        {
            foreach (var (_, box) in boxes)
                box.Visibility = ((string)box.Content).Contains(filter.Text, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible : Visibility.Collapsed;
        };

        dlg.Panel.Children.Add(Scroll(list, 300));
        dlg.Panel.Children.Add(countText);
        dlg.Finish(() => dlg.DialogResult = true);

        if (dlg.ShowDialog() != true) return null;

        // Preserve existing relative order for still-selected slots, then append newly checked ones
        var selected = boxes.Where(x => x.Box.IsChecked == true).Select(x => x.Slot).ToList();
        var selectedSet = selected.Select(s => $"{s.Kind}:{s.TargetId}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ordered = app.Document.Stage.LeftRailSlots
            .Where(s => selectedSet.Contains($"{s.Kind}:{s.TargetId}"))
            .ToList();
        var orderedSet = ordered.Select(s => $"{s.Kind}:{s.TargetId}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in selected)
        {
            if (ordered.Count >= cap) break;
            if (orderedSet.Add($"{s.Kind}:{s.TargetId}")) ordered.Add(s);
        }
        return ordered;
    }

    internal static List<FavoriteRef>? ManageFavorites(App app)
    {
        var dlg = new EditorDialog(I18n.T("dialog.manage_favorites_title"), 420);
        var filter = Input();
        dlg.Panel.Children.Add(filter);
        var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };

        var currentKeys = app.Document.Stage.Favorites
            .Select(FavoritesService.KeyOf)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var boxes = new List<(FavoriteRef Ref, CheckBox Box)>();
        var coveredPrimaryIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Offer suites and paired bundles first
        foreach (var b in app.Document.Bundles.Values
            .Where(b => b.Mode is "suite" or "paired" && LayoutEditor.Members(b).Any(app.Active.ContainsKey))
            .OrderBy(b => b.Mode == "suite" ? 0 : 1)
            .ThenBy(b => b.Title ?? (app.Document.Items.TryGetValue(b.PrimaryItemId, out var pi) ? pi.DisplayName : "")))
        {
            string name = b.Mode == "suite"
                ? I18n.F("dialog.prefix_suite", b.Title)
                : I18n.F("dialog.prefix_paired", app.Document.Items.TryGetValue(b.PrimaryItemId, out var pi) ? pi.DisplayName : b.Title);
            if (b.Mode == "paired") coveredPrimaryIds.Add(b.PrimaryItemId);

            var r = new FavoriteRef { RefType = "bundle", RefId = b.Id };
            var box = new CheckBox
            {
                Content = name,
                IsChecked = currentKeys.Contains(FavoritesService.KeyOf(r)) ||
                    (b.Mode == "paired" && currentKeys.Contains($"item:{b.PrimaryItemId}")),
                Foreground = Ink,
                Margin = new Thickness(4, 6, 4, 6),
                FontSize = 13
            };
            boxes.Add((r, box));
            list.Children.Add(box);
        }

        foreach (var id in app.Active.Keys
            .Where(id => !coveredPrimaryIds.Contains(id))
            .OrderBy(id => app.Document.Items[id].DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = app.Document.Items[id];
            var r = new FavoriteRef { RefType = "item", RefId = id };
            var box = new CheckBox
            {
                Content = item.DisplayName,
                ToolTip = item.FilePath,
                IsChecked = currentKeys.Contains(FavoritesService.KeyOf(r)),
                Foreground = Ink,
                Margin = new Thickness(4, 6, 4, 6),
                FontSize = 13
            };
            boxes.Add((r, box));
            list.Children.Add(box);
        }

        filter.TextChanged += (_, _) =>
        {
            foreach (var (_, box) in boxes)
                box.Visibility = ((string)box.Content).Contains(filter.Text, StringComparison.OrdinalIgnoreCase)
                    ? Visibility.Visible : Visibility.Collapsed;
        };

        dlg.Panel.Children.Add(Scroll(list, 310));
        dlg.Finish(() => dlg.DialogResult = true);

        if (dlg.ShowDialog() != true) return null;

        var selected = boxes.Where(x => x.Box.IsChecked == true).Select(x => x.Ref).ToList();
        var selectedKeys = selected.Select(FavoritesService.KeyOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ordered = app.Document.Stage.Favorites
            .Where(f => selectedKeys.Contains(FavoritesService.KeyOf(f)))
            .ToList();
        var orderedKeys = ordered.Select(FavoritesService.KeyOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in selected)
        {
            if (orderedKeys.Add(FavoritesService.KeyOf(s))) ordered.Add(s);
        }
        return ordered;
    }
}
