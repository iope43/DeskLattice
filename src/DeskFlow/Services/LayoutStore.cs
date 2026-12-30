using System.Text.Json;

namespace DeskFlow.Services;

internal static class LayoutStore
{
    internal static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskFlow");
    private static readonly string Layout = Path.Combine(Root, "layout.json");
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private static bool recovered;

    internal static LayoutDocument Load() => LoadFrom(Layout, out _);

    internal static LayoutDocument LoadFrom(string layoutPath, out MigrationResult migration)
    {
        string backup = layoutPath + ".bak";
        foreach (var path in new[] { layoutPath, backup })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var doc = JsonSerializer.Deserialize<LayoutDocument>(File.ReadAllBytes(path), Json);
                if (doc is null) throw new JsonException();
                if (doc.Version is < 2 or > LayoutMigrationService.CurrentVersion)
                    throw new InvalidDataException($"布局版本 v{doc.Version} 不兼容，已保留原文件。");
                if (doc.Settings is null || doc.Items is null || doc.Fences is null || doc.Bundles is null)
                    throw new JsonException();
                recovered = path != layoutPath;
                migration = LayoutMigrationService.MigrateIfNeeded(doc, path);
                if (migration.Migrated)
                {
                    AtomicWrite(layoutPath, doc, backup: !recovered);
                    recovered = false;
                }
                return doc;
            }
            catch (JsonException) { }
        }
        if (File.Exists(layoutPath) || File.Exists(backup))
            throw new InvalidDataException("布局及备份无法读取，已保留原文件。");
        var fresh = new LayoutDocument { SmartGrouping = true, RecommendFavorites = true, PreviewPending = true };
        LayoutMigrationService.EnsureCollections(fresh);
        migration = new(false, null);
        return fresh;
    }

    internal static void Save(LayoutDocument doc) => SaveTo(Layout, doc);

    internal static void SaveTo(string layoutPath, LayoutDocument doc)
    {
        AtomicWrite(layoutPath, doc, !recovered);
        recovered = false;
    }

    internal static void AtomicWrite<T>(string path, T value, bool backup = false)
    {
        string dir = Path.GetDirectoryName(path) ?? Root;
        Directory.CreateDirectory(dir);
        string temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, value, Json);
            stream.Flush(true);
        }
        if (File.Exists(path)) File.Replace(temp, path, backup ? path + ".bak" : null);
        else File.Move(temp, path);
    }
}
