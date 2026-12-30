namespace DeskFlow.Services;

internal sealed record MigrationResult(bool Migrated, string? BackupPath);

internal static class LayoutMigrationService
{
    internal const int CurrentVersion = 3;
    internal const string LegacyBackupProfileName = "M2 自由布局备份";
    internal const string RecycleBinSlotId = "sys:recycle_bin";

    internal static void EnsureCollections(LayoutDocument doc)
    {
        doc.Settings ??= new();
        doc.Stage ??= new();
        doc.Stage.LeftRailSlots ??= [];
        doc.Stage.Favorites ??= [];
        doc.Stage.Weather ??= new();
        doc.Inbox ??= [];
        doc.RecentItems ??= [];
        doc.CategoryRules ??= [];
        doc.SuggestedKeys ??= [];
        doc.HiddenSuggestions ??= [];
        doc.LaunchHistory ??= [];
        doc.Items ??= [];
        doc.Fences ??= [];
        doc.Bundles ??= [];
        doc.Profiles ??= [];
        doc.Settings.BoxOpacity = Math.Clamp(doc.Settings.BoxOpacity, 0, .65);
        doc.Settings.TintStrength = Math.Clamp(doc.Settings.TintStrength, 0, 1.0);
        doc.Settings.BorderStrength = Math.Clamp(doc.Settings.BorderStrength, 0, 1.0);
    }

    /// <summary>
    /// Lossless, rollback-safe v2 -> v3 migration.
    /// Creates an untouched raw-byte backup of the pre-migration layout.json before changing version or fields.
    /// Never overwrites user fence coordinates, pairings, suites, launch chains, or existing profiles.
    /// </summary>
    internal static MigrationResult MigrateIfNeeded(LayoutDocument doc, string? sourceLayoutPath)
    {
        EnsureCollections(doc);
        if (doc.Version >= CurrentVersion) return new(false, null);
        if (doc.Version != 2)
            throw new InvalidDataException($"不支持的布局版本 v{doc.Version}，已保留原文件。");

        string? backupPath = null;
        if (!string.IsNullOrWhiteSpace(sourceLayoutPath) && File.Exists(sourceLayoutPath))
        {
            string dir = Path.GetDirectoryName(sourceLayoutPath)!;
            string candidate = Path.Combine(dir, "layout.v2.pre-m3.bak.json");
            if (File.Exists(candidate))
                candidate = Path.Combine(dir, $"layout.v2.pre-m3.{DateTime.UtcNow:yyyyMMddHHmmss}.bak.json");
            string temp = candidate + ".tmp";
            File.Copy(sourceLayoutPath, temp, overwrite: true);
            File.Move(temp, candidate);
            backupPath = candidate;
        }

        // Preserve pre-M3 free-fence geometry as a named profile without touching ActiveProfileId or FenceRecords.
        if (doc.Fences.Count > 0 && !doc.Profiles.Any(p => p.Name == LegacyBackupProfileName))
        {
            doc.Profiles.Add(new LayoutProfile
            {
                Name = LegacyBackupProfileName,
                UpdatedAtUtc = DateTime.UtcNow,
                BoxOpacity = doc.Settings.BoxOpacity,
                ShowBorders = doc.Settings.ShowBorders,
                Fences = doc.Fences.Select(f => new FenceSnapshot
                {
                    Id = f.Id,
                    Title = f.Title,
                    MonitorKey = f.MonitorKey,
                    RelX = f.RelX,
                    RelY = f.RelY,
                    Width = f.Width,
                    Height = f.Height,
                    Collapsed = f.Collapsed
                }).ToList()
            });
        }

        // Carry over legacy LeftPins if any existed from pre-M3 experiments.
        if (doc.Settings.LeftPins is { Count: > 0 } legacyPins && doc.Stage.LeftRailSlots.Count == 0)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pin in legacyPins)
            {
                if (string.IsNullOrWhiteSpace(pin) || !seen.Add(pin)) continue;
                doc.Stage.LeftRailSlots.Add(new RailSlotRef { Kind = "item", TargetId = pin });
                if (doc.Stage.LeftRailSlots.Count >= LeftRailService.TargetSlotCount) break;
            }
            if (doc.Stage.LeftRailSlots.Count > 0) doc.Stage.LeftRailInitialized = true;
        }
        doc.Settings.LeftPins = null;

        doc.Version = CurrentVersion;
        return new(true, backupPath);
    }

    /// <summary>
    /// Idempotently seeds initial left-rail 20 slots and center favorites on first scan after migration,
    /// without ever mutating fences, bundles, or overwriting user-edited selections.
    /// </summary>
    internal static bool SeedInitialStageContent(LayoutDocument doc, ISet<string> activeItemIds)
    {
        EnsureCollections(doc);
        bool changed = false;

        if (!doc.Stage.LeftRailInitialized && activeItemIds.Count > 0)
        {
            var slots = new List<RailSlotRef>();
            var usedItems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Preserve any already-added slots first.
            foreach (var existing in doc.Stage.LeftRailSlots)
            {
                if (slots.Count >= LeftRailService.TargetSlotCount) break;
                if (existing.Kind == "system" || activeItemIds.Contains(existing.TargetId))
                {
                    slots.Add(existing);
                    if (existing.Kind == "item") usedItems.Add(existing.TargetId);
                }
            }

            // Ensure Recycle Bin leads the Windows-style left rail by default.
            if (!slots.Any(s => s.Kind == "system" && s.TargetId == RecycleBinSlotId))
                slots.Insert(0, new RailSlotRef { Kind = "system", TargetId = RecycleBinSlotId });

            var candidates = doc.RecentItems
                .Concat(doc.Items.Values
                    .OrderBy(i => i.Kind is "lnk" or "exe" or "url" ? 0 : 1)
                    .ThenBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .Select(i => i.Id))
                .Where(id => activeItemIds.Contains(id) && usedItems.Add(id));

            foreach (var id in candidates)
            {
                if (slots.Count >= LeftRailService.TargetSlotCount) break;
                slots.Add(new RailSlotRef { Kind = "item", TargetId = id });
            }

            doc.Stage.LeftRailSlots = slots.Take(LeftRailService.TargetSlotCount).ToList();
            doc.Stage.LeftRailInitialized = true;
            changed = true;
        }

        if (doc.RecommendFavorites && activeItemIds.Count > 0)
            return SmartDesktop.Recommend(doc, activeItemIds, DateTime.UtcNow) || changed;
        if (!doc.Stage.FavoritesInitialized && activeItemIds.Count > 0)
        {
            var favs = new List<FavoriteRef>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAdd(string refType, string refId)
            {
                if (favs.Count >= 16) return;
                if (seenKeys.Add($"{refType}:{refId}"))
                    favs.Add(new FavoriteRef { RefType = refType, RefId = refId });
            }

            // Prefer recent launches first (upgrading to their bundle if paired/suite).
            foreach (var id in doc.RecentItems.Where(activeItemIds.Contains))
            {
                var bundle = doc.Bundles.Values.FirstOrDefault(b => b.Mode is "paired" or "suite" && b.PrimaryItemId == id);
                if (bundle != null) TryAdd("bundle", bundle.Id);
                else TryAdd("item", id);
            }

            // Fill remaining slots up to 10 with live paired games / suites / top apps.
            foreach (var b in doc.Bundles.Values.Where(b => b.Mode is "paired" or "suite" && activeItemIds.Contains(b.PrimaryItemId)))
                TryAdd("bundle", b.Id);

            foreach (var id in doc.Items.Values
                .Where(i => activeItemIds.Contains(i.Id) && i.Kind is "lnk" or "exe" or "url")
                .OrderBy(i => i.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .Select(i => i.Id))
                TryAdd("item", id);

            doc.Stage.Favorites = favs;
            doc.Stage.FavoritesInitialized = true;
            changed = true;
        }

        return changed;
    }

    internal static bool Rollback(string backupPath, string targetLayoutPath)
    {
        if (!File.Exists(backupPath)) return false;
        string dir = Path.GetDirectoryName(targetLayoutPath)!;
        Directory.CreateDirectory(dir);
        string temp = targetLayoutPath + ".rollback.tmp";
        File.Copy(backupPath, temp, overwrite: true);
        if (File.Exists(targetLayoutPath)) File.Replace(temp, targetLayoutPath, null);
        else File.Move(temp, targetLayoutPath);
        return true;
    }
}
