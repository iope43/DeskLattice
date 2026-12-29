namespace DeskFlow.Services;

/// <summary>
/// Maintains the left Windows-style shortcut rail at up to TargetSlotCount (30) live slots
/// (strictly 30 when >= 30 candidates exist, or all available when < 30), while preserving user-chosen order.
/// </summary>
internal static class LeftRailService
{
    internal const int TargetSlotCount = 30;

    internal static bool Normalize(
        LayoutDocument doc,
        ISet<string> activeItemIds,
        int targetCount = TargetSlotCount,
        string? avoidKey = null)
    {
        LayoutMigrationService.EnsureCollections(doc);
        int desired = Math.Clamp(targetCount, 1, TargetSlotCount);
        var before = doc.Stage.LeftRailSlots.Select(KeyOf).ToList();

        var kept = new List<RailSlotRef>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var slot in doc.Stage.LeftRailSlots)
        {
            if (kept.Count >= desired) break;
            if (!IsSlotLive(slot, doc, activeItemIds)) continue;
            if (seen.Add(KeyOf(slot)))
                kept.Add(new RailSlotRef { Kind = slot.Kind, TargetId = slot.TargetId });
        }

        if (kept.Count < desired)
        {
            // Backfill candidates in deterministic priority order:
            // 1. Recycle Bin if rail is empty
            // 2. Recently launched live items
            // 3. Desktop app shortcuts (.lnk/.exe/.url) sorted by name
            // 4. Remaining live desktop items
            // 5. Remaining Windows system virtual icons (if desktop has < 20 items)
            var candidates = new List<RailSlotRef>();
            if (kept.Count == 0)
                candidates.Add(new RailSlotRef { Kind = "system", TargetId = SystemItems.RecycleBinId });

            foreach (var id in doc.RecentItems.Where(activeItemIds.Contains))
                candidates.Add(new RailSlotRef { Kind = "item", TargetId = id });

            foreach (var item in doc.Items.Values
                .Where(i => activeItemIds.Contains(i.Id))
                .OrderBy(i => i.Kind is "lnk" or "exe" or "url" ? 0 : 1)
                .ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            {
                candidates.Add(new RailSlotRef { Kind = "item", TargetId = item.Id });
            }

            foreach (var sys in SystemItems.All)
                candidates.Add(new RailSlotRef { Kind = "system", TargetId = sys.Id });

            RailSlotRef? deferredAvoid = null;
            foreach (var cand in candidates)
            {
                if (kept.Count >= desired) break;
                string key = KeyOf(cand);
                if (seen.Contains(key)) continue;
                if (avoidKey is not null && string.Equals(key, avoidKey, StringComparison.OrdinalIgnoreCase))
                {
                    deferredAvoid ??= cand;
                    continue;
                }
                if (seen.Add(key)) kept.Add(cand);
            }

            // Only re-use avoided item if there literally aren't enough other candidates to keep 20 filled
            if (kept.Count < desired && deferredAvoid is not null && seen.Add(KeyOf(deferredAvoid)))
                kept.Add(deferredAvoid);
        }

        doc.Stage.LeftRailSlots = kept;
        if (kept.Count > 0) doc.Stage.LeftRailInitialized = true;

        var after = kept.Select(KeyOf).ToList();
        return !before.SequenceEqual(after, StringComparer.OrdinalIgnoreCase);
    }

    internal static bool RemoveAndBackfill(LayoutDocument doc, int slotIndex, ISet<string> activeItemIds)
    {
        LayoutMigrationService.EnsureCollections(doc);
        var slots = doc.Stage.LeftRailSlots;
        if (slotIndex < 0 || slotIndex >= slots.Count) return false;
        string removedKey = KeyOf(slots[slotIndex]);
        slots.RemoveAt(slotIndex);
        Normalize(doc, activeItemIds, TargetSlotCount, avoidKey: removedKey);
        return true;
    }

    internal static bool IsSlotLive(RailSlotRef slot, LayoutDocument doc, ISet<string> activeItemIds)
    {
        if (string.IsNullOrWhiteSpace(slot.TargetId)) return false;
        if (string.Equals(slot.Kind, "system", StringComparison.OrdinalIgnoreCase))
            return SystemItems.TryGet(slot.TargetId, out _);
        return activeItemIds.Contains(slot.TargetId) && doc.Items.ContainsKey(slot.TargetId);
    }

    internal static string KeyOf(RailSlotRef slot) => $"{slot.Kind}:{slot.TargetId}";
}
