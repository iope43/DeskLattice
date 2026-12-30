namespace DeskFlow.Services;

internal sealed record ResolvedFavorite(
    FavoriteRef Ref,
    string Key,
    string DisplayName,
    string PrimaryItemId,
    BundleRecord? Bundle,
    List<string> LiveMemberIds);

/// <summary>
/// Manages shared-reference favorites for the center "常用" card without ever mutating
/// original category ownership in FenceRecord.OrderedBundleIds or BundleRecord.
/// </summary>
internal static class FavoritesService
{
    internal static string KeyOf(FavoriteRef r) => $"{r.RefType}:{r.RefId}";

    internal static List<ResolvedFavorite> ResolveLive(LayoutDocument doc, ISet<string> activeItemIds)
    {
        LayoutMigrationService.EnsureCollections(doc);
        var result = new List<ResolvedFavorite>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var fav in doc.Stage.Favorites)
        {
            if (string.IsNullOrWhiteSpace(fav.RefId)) continue;
            string key = KeyOf(fav);
            if (!seen.Add(key)) continue;

            if (string.Equals(fav.RefType, "bundle", StringComparison.OrdinalIgnoreCase))
            {
                if (!doc.Bundles.TryGetValue(fav.RefId, out var bundle)) continue;
                var members = LayoutEditor.Members(bundle).Where(activeItemIds.Contains).Distinct().ToList();
                if (members.Count == 0) continue;

                string primary = activeItemIds.Contains(bundle.PrimaryItemId) ? bundle.PrimaryItemId : members[0];
                string label = bundle.Mode == "suite" && !string.IsNullOrWhiteSpace(bundle.Title)
                    ? bundle.Title!
                    : doc.Items.TryGetValue(primary, out var pi) ? DisplayNames.Short(pi) : bundle.Title ?? "";

                result.Add(new ResolvedFavorite(fav, key, label, primary, bundle, members));
            }
            else
            {
                if (!activeItemIds.Contains(fav.RefId) || !doc.Items.TryGetValue(fav.RefId, out var item)) continue;
                // Automatically surface paired bundle visual if this item is the primary of a paired game bundle
                var paired = doc.Bundles.Values.FirstOrDefault(b => b.Mode == "paired" && b.PrimaryItemId == fav.RefId);
                var members = paired is not null
                    ? LayoutEditor.Members(paired).Where(activeItemIds.Contains).Distinct().ToList()
                    : [fav.RefId];
                result.Add(new ResolvedFavorite(fav, key, DisplayNames.Short(item), fav.RefId, paired, members));
            }
        }

        return result;
    }

    internal static bool Contains(LayoutDocument doc, string refType, string refId)
    {
        LayoutMigrationService.EnsureCollections(doc);
        return doc.Stage.Favorites.Any(f =>
            string.Equals(f.RefType, refType, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(f.RefId, refId, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool Represents(LayoutDocument doc, string type, string id)
    {
        if (Contains(doc, type, id)) return true;
        if (type == "bundle")
            return doc.Bundles.TryGetValue(id, out var b) && b.Mode == "paired" && Contains(doc, "item", b.PrimaryItemId);
        return doc.Stage.Favorites.Any(f => f.RefType == "bundle" && doc.Bundles.TryGetValue(f.RefId, out var pair)
            && pair.Mode == "paired" && pair.PrimaryItemId == id);
    }

    internal static bool Add(LayoutDocument doc, string refType, string refId)
    {
        LayoutMigrationService.EnsureCollections(doc);
        if (string.IsNullOrWhiteSpace(refId)) return false;
        string normalizedType = string.Equals(refType, "bundle", StringComparison.OrdinalIgnoreCase) ? "bundle" : "item";

        if (normalizedType == "bundle" && !doc.Bundles.ContainsKey(refId)) return false;
        if (normalizedType == "item" && !doc.Items.ContainsKey(refId)) return false;

        // Avoid duplicating an item already represented by its bundle or vice-versa
        if (Contains(doc, normalizedType, refId)) return false;
        if (normalizedType == "item")
        {
            var owningBundle = doc.Bundles.Values.FirstOrDefault(b => b.Mode == "paired" && b.PrimaryItemId == refId);
            if (owningBundle is not null && Contains(doc, "bundle", owningBundle.Id)) return false;
        }
        else if (doc.Bundles.TryGetValue(refId, out var b) && b.Mode == "paired")
        {
            doc.Stage.Favorites.RemoveAll(f =>
                string.Equals(f.RefType, "item", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(f.RefId, b.PrimaryItemId, StringComparison.OrdinalIgnoreCase));
        }

        doc.Stage.Favorites.Add(new FavoriteRef { RefType = normalizedType, RefId = refId });
        doc.HiddenSuggestions.Remove($"{normalizedType}:{refId}");
        doc.Stage.FavoritesInitialized = true;
        return true;
    }

    internal static bool Remove(LayoutDocument doc, string refType, string refId)
    {
        LayoutMigrationService.EnsureCollections(doc);
        int removed = doc.Stage.Favorites.RemoveAll(f =>
            string.Equals(f.RefType, refType, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(f.RefId, refId, StringComparison.OrdinalIgnoreCase));
        if (removed > 0) doc.Stage.FavoritesInitialized = true;
        if (removed > 0 && doc.RecommendFavorites)
        {
            doc.SuggestedKeys.Remove($"{refType}:{refId}");
            doc.HiddenSuggestions.Add($"{refType}:{refId}");
        }
        return removed > 0;
    }

    internal static bool Reorder(LayoutDocument doc, string sourceKey, string targetKey, bool insertAfter)
    {
        LayoutMigrationService.EnsureCollections(doc);
        var list = doc.Stage.Favorites;
        int from = list.FindIndex(f => string.Equals(KeyOf(f), sourceKey, StringComparison.OrdinalIgnoreCase));
        int to = list.FindIndex(f => string.Equals(KeyOf(f), targetKey, StringComparison.OrdinalIgnoreCase));
        if (from < 0 || to < 0 || from == to) return false;

        var moved = list[from];
        list.RemoveAt(from);
        to = list.FindIndex(f => string.Equals(KeyOf(f), targetKey, StringComparison.OrdinalIgnoreCase));
        if (to < 0) { list.Add(moved); return true; }
        int dest = Math.Clamp(to + (insertAfter ? 1 : 0), 0, list.Count);
        list.Insert(dest, moved);
        doc.SuggestedKeys.Remove(sourceKey);
        doc.Stage.FavoritesInitialized = true;
        return true;
    }
}
