using System.Windows;
using DeskFlow.Native;
using DeskFlow.Services;
using DeskFlow.UI;

namespace DeskFlow;

public partial class App
{
    private SpotlightWindow? spotlight;
    private InboxToastWindow? inbox;
    private AuditWindow? audit;
    private ProfilesWindow? profiles;
    private readonly HashSet<string> launching = [];

    internal string? ActiveKey => hotkey?.Registered;
    internal bool RegisterKey(string chord)
    {
        if (hotkey?.Register(chord) != true) return false;
        Options.SpotlightHotkey = chord;
        QueueSave();
        return true;
    }

    internal void ShowSearch()
    {
        if (spotlight is not null) { spotlight.Close(); return; }
        spotlight = new(this);
        spotlight.Closed += (_, _) => spotlight = null;
        spotlight.Show();
    }

    internal void Audit()
    {
        if (audit is null)
        {
            audit = new(this);
            audit.Closed += (_, _) => audit = null;
            audit.Show();
        }
        else audit.Activate();
    }

    internal void OpenInbox(bool automatic = false)
    {
        inbox?.Close();
        inbox = new(this, automatic);
        inbox.Closed += (_, _) => inbox = null;
        inbox.Show();
    }

    internal void OpenProfiles()
    {
        if (profiles is null)
        {
            profiles = new(this);
            profiles.Closed += (_, _) => profiles = null;
            profiles.Show();
        }
        else { profiles.Reload(); profiles.Activate(); }
    }

    internal void SaveProfileAs()
    {
        string suggested = I18n.F("profiles.default_name", layout.Profiles.Count + 1);
        if (EditorDialog.NameOf(I18n.T("profiles.save_dialog_title"), suggested) is not { } name) return;
        ProfileService.CaptureCurrent(layout, name);
        profiles?.Reload();
        QueueSave();
    }

    internal void OverwriteActiveProfile()
    {
        if (layout.ActiveProfileId is { } id && ProfileService.Overwrite(layout, id))
        {
            profiles?.Reload();
            QueueSave();
        }

    }

    internal void RecordRecent(string id)
    {
        SmartDesktop.Record(layout,id,DateTime.UtcNow);
        if (layout.RecommendFavorites && SmartDesktop.Recommend(layout,Active.Keys.ToHashSet(),DateTime.UtcNow))
            Dispatcher.InvokeAsync(() => LayoutAndRenderStage(true), System.Windows.Threading.DispatcherPriority.Background);
        layout.RecentItems.RemoveAll(x => x == id);
        layout.RecentItems.Insert(0, id);
        if (layout.RecentItems.Count > 6) layout.RecentItems.RemoveRange(6, layout.RecentItems.Count - 6);
        QueueSave();
    }

    internal FenceRecord? FindOwnerFence(string itemId)
    {
        foreach (var f in layout.Fences)
        {
            if (f.DockItemIds.Contains(itemId)) return f;
            foreach (var bid in f.OrderedBundleIds)
            {
                if (layout.Bundles.TryGetValue(bid, out var b) && LayoutEditor.Members(b).Contains(itemId))
                    return f;
            }
        }
        return null;
    }

    internal async void Launch(string id, bool chain = false)
    {
        if (!Active.ContainsKey(id) || !launching.Add(id)) return;
        try
        {
            var bundle = Editor.Primary(id);
            var steps = chain && bundle is { Mode: "paired", LaunchChain.Count: > 0 }
                ? bundle.LaunchChain.ToArray() : [new LaunchStep(id, 0)];
            if (steps.Any(s => !Active.ContainsKey(s.ItemId)))
            {
                Warn(I18n.T("err.chain_unavailable"));
                return;
            }
            RecordRecent(id);
            await ProcessLauncher.Run(layout, steps);
        }
        finally { launching.Remove(id); }
    }

    internal void LaunchSystem(SystemItemSpec spec)
    {
        try { ProcessLauncher.OpenSystem(spec); }
        catch (Exception e) { Warn(I18n.F("err.open_system_failed", spec.LocalizedName, e.Message)); }
    }

    internal void RefreshItems()
    {
        if (Options.WorkspaceMode == WorkspaceMode.ClassicFences)
            foreach (var window in windows) window.RenderItems(Images);
        LayoutAndRenderStage(rerenderContent: true);
        spotlight?.Reload();
        inbox?.Reload();
        tray?.Refresh();
        QueueSave();
    }

    internal void MoveRailSlot(int fromIndex, int toIndex)
    {
        var slots = layout.Stage.LeftRailSlots;
        if (fromIndex < 0 || fromIndex >= slots.Count || toIndex < 0 || toIndex >= slots.Count || fromIndex == toIndex) return;
        var moved = slots[fromIndex];
        slots.RemoveAt(fromIndex);
        slots.Insert(toIndex, moved);
        layout.Stage.LeftRailInitialized = true;
        LayoutAndRenderStage(rerenderContent: true);
        QueueSave();
    }

    internal void RemoveRailSlot(int slotIndex)
    {
        if (!LeftRailService.RemoveAndBackfill(layout, slotIndex, Active.Keys.ToHashSet())) return;
        LayoutAndRenderStage(rerenderContent: true);
        QueueSave();
    }

    internal void AddSystemIconToRail(string sysId)
    {
        if (!SystemItems.TryGet(sysId, out _)) return;
        var slots = layout.Stage.LeftRailSlots;
        if (slots.Any(s => string.Equals(s.Kind, "system", StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(s.TargetId, sysId, StringComparison.OrdinalIgnoreCase)))
            return;
        if (slots.Count >= LeftRailService.TargetSlotCount)
            slots[slots.Count - 1] = new RailSlotRef { Kind = "system", TargetId = sysId };
        else
            slots.Add(new RailSlotRef { Kind = "system", TargetId = sysId });
        layout.Stage.LeftRailInitialized = true;
        LeftRailService.Normalize(layout, Active.Keys.ToHashSet());
        LayoutAndRenderStage(rerenderContent: true);
        QueueSave();
    }

    internal void ReplaceRailSlotInteractive(int slotIndex)
    {
        var slots = layout.Stage.LeftRailSlots;
        if (slotIndex < 0 || slotIndex >= slots.Count) return;
        if (EditorDialog.PickRailReplacement(this) is not { } replacement) return;
        // If already present at another slot, swap cleanly rather than duplicating
        int existing = slots.FindIndex(s =>
            string.Equals(s.Kind, replacement.Kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(s.TargetId, replacement.TargetId, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0 && existing != slotIndex)
            (slots[slotIndex], slots[existing]) = (slots[existing], slots[slotIndex]);
        else
            slots[slotIndex] = replacement;
        layout.Stage.LeftRailInitialized = true;
        LeftRailService.Normalize(layout, Active.Keys.ToHashSet());
        LayoutAndRenderStage(rerenderContent: true);
        QueueSave();
    }

    internal void ManageLeftRailInteractive()
    {
        if (EditorDialog.ManageRailSlots(this) is not { } updated) return;
        layout.Stage.LeftRailSlots = updated.Take(LeftRailService.TargetSlotCount).ToList();
        layout.Stage.LeftRailInitialized = true;
        LeftRailService.Normalize(layout, Active.Keys.ToHashSet());
        LayoutAndRenderStage(rerenderContent: true);
        QueueSave();
    }

    internal async Task ImportToRailSlotAsync(string path, int targetSlotIndex)
    {
        var itemId = await EnsureImportedItemAsync(path);
        if (itemId is null) return;
        var slots = layout.Stage.LeftRailSlots;
        if (slots.Any(s => s.Kind == "item" && s.TargetId == itemId)) return;
        var entry = new RailSlotRef { Kind = "item", TargetId = itemId };
        if (targetSlotIndex >= 0 && targetSlotIndex < slots.Count && slots.Count >= LeftRailService.TargetSlotCount)
            slots[targetSlotIndex] = entry;
        else if (targetSlotIndex >= 0 && targetSlotIndex <= slots.Count && slots.Count < LeftRailService.TargetSlotCount)
            slots.Insert(targetSlotIndex, entry);
        else if (slots.Count < LeftRailService.TargetSlotCount)
            slots.Add(entry);
        layout.Stage.LeftRailInitialized = true;
        RefreshItems();
    }

    internal void AddFavorite(string refType, string refId)
    {
        if (!FavoritesService.Add(layout, refType, refId)) return;
        LayoutAndRenderStage(rerenderContent: true);
        QueueSave();
    }

    internal void RemoveFavorite(string refType, string refId)
    {
        if (!FavoritesService.Remove(layout, refType, refId)) return;
        LayoutAndRenderStage(rerenderContent: true);
        QueueSave();
    }

    internal void ReorderFavorite(string sourceKey, string targetKey, bool insertAfter)
    {
        if (!FavoritesService.Reorder(layout, sourceKey, targetKey, insertAfter)) return;
        LayoutAndRenderStage(rerenderContent: true);
        QueueSave();
    }

    internal void ManageFavoritesInteractive()
    {
        if (EditorDialog.ManageFavorites(this) is not { } updated) return;
        if (layout.RecommendFavorites)
        {
            var keep = updated.Select(FavoritesService.KeyOf).ToHashSet();
            layout.HiddenSuggestions.UnionWith(layout.Stage.Favorites.Select(FavoritesService.KeyOf).Except(keep));
            layout.HiddenSuggestions.ExceptWith(keep);
            layout.SuggestedKeys.Clear();
        }
        layout.Stage.Favorites = updated;
        layout.Stage.FavoritesInitialized = true;
        LayoutAndRenderStage(rerenderContent: true);
        QueueSave();
    }

    internal async Task ImportToFavoritesAsync(IEnumerable<string> paths)
    {
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var id = await EnsureImportedItemAsync(path);
            if (id is not null) FavoritesService.Add(layout, "item", id);
        }
        RefreshItems();
    }

    private async Task<string?> EnsureImportedItemAsync(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var found = layout.Items.Values.FirstOrDefault(i => string.Equals(i.FilePath, full, StringComparison.OrdinalIgnoreCase));
            if (found is not null && Active.ContainsKey(found.Id)) return found.Id;

            var entry = await Task.Run(() =>
            {
                FileSystemInfo file = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
                if (!file.Exists) throw new FileNotFoundException(I18n.T("err.file_not_found"), full);
                var root = DesktopScanner.Directories().FirstOrDefault(d => string.Equals(d, Path.GetDirectoryName(full), StringComparison.OrdinalIgnoreCase));
                var read = DesktopScanner.Inspect(file, root is null ? "external" : "desktop");
                read.Item.IsExternal = root is null;
                return read;
            });
            if (!running) return null;
            var existing = layout.Items.Values.FirstOrDefault(i => string.Equals(i.FilePath, full, StringComparison.OrdinalIgnoreCase));
            found = entry.Item;
            if (existing is not null) found.Id = existing.Id;
            layout.Items[found.Id] = found;
            Active[found.Id] = entry;
            Images[found.Id] = extractor.Get(entry);
            if (activeScanTask is not null) pending = true;
            return found.Id;
        }
        catch (Exception e)
        {
            Warn(I18n.F("err.add_item_failed", Path.GetFileName(path), e.Message));
            return null;
        }
    }

    internal void OpenWeatherCityPicker()
    {
        if (weather is null) return;
        if (EditorDialog.PickCity(weather, layout.Stage.Weather) is not { } picked) return;
        ApplyWeatherSelection(layout.Stage.Weather, picked);
        weather.ApplyConfig(layout.Stage.Weather, forceRefresh: true);
        centerWindow?.UpdateWeather(weather.Current);
        tray?.Refresh();
        QueueSave();
    }

    internal static void ApplyWeatherSelection(WeatherConfig target, CitySelectionResult picked)
    {
        if (picked.AutoLocate)
        {
            target.AutoLocate = true;
            target.CityName = "";
            target.Latitude = null;
            target.Longitude = null;
            return;
        }

        target.AutoLocate = false;
        if (picked.City is { } city)
        {
            target.CityName = city.Name;
            target.Latitude = city.Latitude;
            target.Longitude = city.Longitude;
        }
        else if (!string.IsNullOrWhiteSpace(picked.TypedName))
        {
            target.CityName = picked.TypedName.Trim();
            target.Latitude = null;
            target.Longitude = null;
        }
        else
        {
            target.CityName = "";
            target.Latitude = null;
            target.Longitude = null;
        }
    }

    internal void SetWeatherAutoLocate(bool enabled)
    {
        layout.Stage.Weather.AutoLocate = enabled;
        if (enabled)
        {
            // P1: AutoLocate and manual city are mutually exclusive; clear manual city so auto-locate actually runs.
            layout.Stage.Weather.CityName = "";
            layout.Stage.Weather.Latitude = null;
            layout.Stage.Weather.Longitude = null;
        }
        weather?.ApplyConfig(layout.Stage.Weather, forceRefresh: enabled);
        centerWindow?.UpdateWeather(weather?.Current);
        tray?.Refresh();
        QueueSave();
    }

    internal Task RefreshWeatherNowAsync() =>
        weather is null ? Task.CompletedTask : weather.RefreshNowAsync();

    internal void SetWeatherDisplayOptions(bool? showCity = null, bool? showDate = null, bool? showWeekday = null)
    {
        var w = layout.Stage.Weather;
        if (showCity.HasValue) w.ShowCityName = showCity.Value;
        if (showDate.HasValue) w.ShowDate = showDate.Value;
        if (showWeekday.HasValue) w.ShowWeekday = showWeekday.Value;
        LayoutAndRenderStage(rerenderContent: false);
        centerWindow?.UpdateWeather(weather?.Current, weather?.CurrentState);
        tray?.Refresh();
        QueueSave();
    }

    internal void SetShowMediaPlayer(bool show)
    {
        if (layout.Stage.ShowMediaPlayer == show) return;
        layout.Stage.ShowMediaPlayer = show;
        LayoutAndRenderStage(rerenderContent: true);
        if (overlayShown && Options.WorkspaceMode == WorkspaceMode.ThreeColumnStage && mediaWindow is not null && !mediaWindow.IsClosed)
        {
            if (show)
            {
                if (!mediaWindow.IsVisible) mediaWindow.Show();
                if (lastStagePlan is not null) mediaWindow.Place(lastStagePlan.Media);
                mediaWindow.ApplySettings();
                mediaWindow.RefreshZOrder();
            }
            else if (mediaWindow.IsVisible)
            {
                mediaWindow.Hide();
            }
        }
        tray?.Refresh();
        QueueSave();
    }

    internal void SetSidebarIconsCollapsed(bool collapsed)
    {
        if (layout.Stage.SidebarIconsCollapsed == collapsed) return;
        layout.Stage.SidebarIconsCollapsed = collapsed;
        rightWindow?.SyncSidebarCollapseState();
        RefreshSidebarGeometry();
        QueueSave();
    }

    internal void RefreshSidebarGeometry()
    {
        if (!running || rightWindow is null) return;
        var plan = PositionStage(ComputeCurrentStagePlan(out var display), layout.Stage);
        lastStagePlan = plan;
        rightWindow.Place(plan.Right, display);
    }

    internal void SetCenterFavoritesCollapsed(bool collapsed)
    {
        if (layout.Stage.CenterFavoritesCollapsed == collapsed) return;
        layout.Stage.CenterFavoritesCollapsed = collapsed;
        if (running && centerWindow is not null)
        {
            var plan = PositionStage(ComputeCurrentStagePlan(out var display), layout.Stage);
            lastStagePlan = plan;
            centerWindow.Place(plan.Center, display);
            centerWindow.RenderFavorites(plan.Center, Images);
        }
        QueueSave();
    }

    internal void SetExpandedCategory(string? categoryId)
    {
        if (layout.Stage.ExpandedCategoryId == categoryId) return;
        layout.Stage.ExpandedCategoryId = categoryId;
        RefreshRightStage();
        QueueSave();
    }

    private void RefreshRightStage()
    {
        if (!running || rightWindow is null) return;
        var plan = PositionStage(ComputeCurrentStagePlan(out var display), layout.Stage);
        lastStagePlan = plan;
        if (mediaWindow is not null && !mediaWindow.IsClosed)
            mediaWindow.Place(plan.Media, display);
        rightWindow.Place(plan.Right, display);
        rightWindow.RenderCategories(plan.Right, Images);
    }

    internal Task ToggleMediaPlayPauseAsync() =>
        media is null ? Task.CompletedTask : media.TogglePlayPauseAsync();

    internal Task SkipMediaPreviousAsync() =>
        media is null ? Task.CompletedTask : media.SkipPreviousAsync();

    internal Task SkipMediaNextAsync() =>
        media is null ? Task.CompletedTask : media.SkipNextAsync();

    internal Task SeekMediaAsync(long expectedSessionGen, string expectedTrackKey, TimeSpan position) =>
        media is null ? Task.CompletedTask : media.SeekAsync(expectedSessionGen, expectedTrackKey, position);

    internal Task ToggleMediaShuffleAsync() =>
        media is null ? Task.CompletedTask : media.ToggleShuffleAsync();

    internal Task CycleMediaRepeatModeAsync() =>
        media is null ? Task.CompletedTask : media.CycleRepeatModeAsync();

    internal Task SetMediaRepeatModeAsync(MediaRepeatMode mode) =>
        media is null ? Task.CompletedTask : media.SetRepeatModeAsync(mode);

    internal Task SelectMediaSessionAsync(string? sessionKey) =>
        media is null ? Task.CompletedTask : media.SelectSessionAsync(sessionKey);

    internal Task SetSystemVolumeAsync(float scalar, long expectedGeneration) =>
        systemAudio is null ? Task.CompletedTask : systemAudio.SetVolumeAsync(scalar, expectedGeneration);

    internal Task SetSystemMuteAsync(bool muted, long expectedGeneration) =>
        systemAudio is null ? Task.CompletedTask : systemAudio.SetMuteAsync(muted, expectedGeneration);

    internal Task StepSystemVolumeAsync(float delta) =>
        systemAudio is null ? Task.CompletedTask : systemAudio.StepVolumeAsync(delta);

    internal void RemoveFenceByRecord(FenceRecord fence)
    {
        if (layout.Fences.Count < 2) return;
        int idx = layout.Fences.IndexOf(fence);
        if (idx < 0) return;
        if (string.Equals(layout.Stage.ExpandedCategoryId, fence.Id, StringComparison.OrdinalIgnoreCase))
            layout.Stage.ExpandedCategoryId = null;
        if (idx < windows.Count)
        {
            RemoveFence(fence, windows[idx]);
            return;
        }
        var target = layout.Fences.Find(f => f != fence && f.Id == "files") ?? layout.Fences.First(f => f != fence);
        if (MessageBox.Show(I18n.F("dialog.delete_fence_body", I18n.CategoryTitle(fence), I18n.CategoryTitle(target)), I18n.T("dialog.delete_fence_title"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        Editor.Remove(fence, target);
        RefreshItems();
    }

    private bool previewOpen;
    internal void PreviewCategories()
    {
        if (previewOpen || !scanned || exiting) return;
        previewOpen = true;
        try
        {
            bool first = layout.PreviewPending && !overlayShown;
            var previous = layout.Fences.ToHashSet();
            bool applied = EditorDialog.Categories(this,first);
            if (!running || exiting) return;
            layout.PreviewPending = false;
            QueueSave();
            if (!applied) return;
            foreach (var f in layout.Fences.Where(f=>!previous.Contains(f))) MonitorLayoutService.FindSpace(f,layout.Fences);
            if (Options.WorkspaceMode == WorkspaceMode.ClassicFences && !previous.SetEquals(layout.Fences))
            {
                EnsureClassicFenceWindows();
                if (overlayShown) ShowActiveModeOverlay();
            }
            RefreshItems();
            if (first && !overlayShown) SetNative(true);
        }
        finally { previewOpen = false; }
    }

    internal void PickCompanions(BundleRecord bundle)
    {
        var id = bundle.PrimaryItemId;
        if (!layout.Items.TryGetValue(id, out var item)) return;
        var picked = EditorDialog.Pick(this, I18n.F("dialog.pick_companions_for", item.DisplayName),
            Active.Keys.Where(x => x != id && !bundle.CompanionItemIds.Contains(x)));
        if (picked.Count > 0) Change(ed => { foreach (var p in picked) ed.Attach(bundle, p); });
    }

    internal void Change(Action<LayoutEditor> update)
    {
        update(Editor);
        RefreshItems();
    }

    internal void AddFence()
    {
        if (EditorDialog.NameOf(Options.WorkspaceMode == WorkspaceMode.ClassicFences ? I18n.T("dialog.new_fence_title") : I18n.T("dialog.new_category_title"), "") is not { } title) return;
        var fence = Editor.Add(title);
        MonitorLayoutService.FindSpace(fence, layout.Fences);
        if (Options.WorkspaceMode == WorkspaceMode.ClassicFences || windows.Count > 0)
        {
            var window = new FenceWindow(layout, fence, QueueSave, Fallback);
            windows.Add(window);
            if (overlayShown && Options.WorkspaceMode == WorkspaceMode.ClassicFences)
                window.Show();
        }
        RefreshItems();
    }

    internal void RemoveFence(FenceRecord fence, FenceWindow window)
    {
        if (layout.Fences.Count < 2) return;
        var target = layout.Fences.Find(f => f != fence && f.Id == "files") ?? layout.Fences.First(f => f != fence);
        if (MessageBox.Show(I18n.F("dialog.delete_fence_body", I18n.CategoryTitle(fence), I18n.CategoryTitle(target)), I18n.T("dialog.delete_fence_title"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        Editor.Remove(fence, target);
        windows.Remove(window);
        window.Stop();
        RefreshItems();
    }

    internal void ForgetExternal(string id)
    {
        if (!layout.Items.TryGetValue(id, out var item) || !item.IsExternal) return;
        if (MessageBox.Show(I18n.F("dialog.remove_external_body", item.DisplayName), I18n.T("dialog.remove_external_title"),
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        Editor.ForgetExternal(id);
        Images.Remove(id);
        Active.Remove(id);
        RefreshItems();
    }

    internal async Task Import(IEnumerable<string> paths, FenceRecord destination, BundleRecord? target, bool dock)
    {
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var full = Path.GetFullPath(path);
                var found = layout.Items.Values.FirstOrDefault(i => string.Equals(i.FilePath, full, StringComparison.OrdinalIgnoreCase));
                if (found is null || !Active.ContainsKey(found.Id))
                {
                    var entry = await Task.Run(() =>
                    {
                        FileSystemInfo file = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
                        if (!file.Exists) throw new FileNotFoundException("找不到文件", full);
                        var root = DesktopScanner.Directories().FirstOrDefault(d => string.Equals(d, Path.GetDirectoryName(full), StringComparison.OrdinalIgnoreCase));
                        var read = DesktopScanner.Inspect(file, root is null ? "external" : "desktop");
                        read.Item.IsExternal = root is null;
                        return read;
                    });
                    if (!running || !layout.Fences.Contains(destination) || (target != null && !layout.Bundles.ContainsKey(target.Id))) return;
                    var existing = layout.Items.Values.FirstOrDefault(i => string.Equals(i.FilePath, full, StringComparison.OrdinalIgnoreCase));
                    found = entry.Item;
                    if (existing != null) found.Id = existing.Id;
                    layout.Items[found.Id] = found;
                    Active[found.Id] = entry;
                    Images[found.Id] = extractor.Get(entry);
                    if (activeScanTask is not null) pending = true;
                }
                if (target is not null) Editor.Attach(target, found.Id);
                else if (dock) Editor.Dock(found.Id);
                else Editor.Place(found.Id, destination);
            }
            catch (Exception e) { Warn(I18n.F("err.add_item_failed", Path.GetFileName(path), e.Message)); }
        }
        RefreshItems();
    }
}
