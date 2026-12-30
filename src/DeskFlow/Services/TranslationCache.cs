using System.Text;
using System.Text.Json;

namespace DeskFlow.Services;

internal sealed class TranslationCacheFileData
{
    public int SchemaVersion { get; set; } = 1;
    public string TrackKey { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string TargetLang { get; set; } = "";
    public string Provider { get; set; } = "";
    public string Model { get; set; } = "";
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public Dictionary<string, string> Lines { get; set; } = new(StringComparer.Ordinal);
}

internal sealed record TranslationCacheItemInfo(
    string FilePath,
    string TrackKey,
    string Title,
    string Artist,
    string TargetLang,
    string Provider,
    string Model,
    int LineCount,
    long SizeBytes,
    DateTime UpdatedAtUtc);

internal sealed record TranslationCacheSummary(
    int SongCount,
    int EntryCount,
    long TotalBytes,
    IReadOnlyList<TranslationCacheItemInfo> Items);

/// <summary>
/// Permanent local per-track, per-target-language lyrics translation cache.
/// Core invariant: one track + one target language is translated once and reused permanently,
/// translating only newly added or modified lyric lines when lyrics change.
/// </summary>
internal static class TranslationCache
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly object Sync = new();

    internal static string DefaultFolder => Path.Combine(Lyrics.Folder, "TranslationCache");

    internal static string GetEntryPath(string title, string artist, string targetLangCode, string? cacheDir = null)
    {
        string dir = cacheDir ?? DefaultFolder;
        string trackKey = Lyrics.Key(title, artist);
        string lang = I18n.GetLanguageInfo(targetLangCode).Code;
        return Path.Combine(dir, $"{trackKey}.{lang}.json");
    }

    internal static Dictionary<string, string> Load(string title, string artist, string targetLangCode, string? cacheDir = null)
    {
        string file = GetEntryPath(title, artist, targetLangCode, cacheDir);
        lock (Sync)
        {
            if (!File.Exists(file)) return new Dictionary<string, string>(StringComparer.Ordinal);
            try
            {
                var fi = new FileInfo(file);
                if (fi.Length == 0 || fi.Length > 2_000_000) return new Dictionary<string, string>(StringComparer.Ordinal);
                var data = JsonSerializer.Deserialize<TranslationCacheFileData>(File.ReadAllText(file, Encoding.UTF8), JsonOptions);
                if (data?.Lines is null) return new Dictionary<string, string>(StringComparer.Ordinal);
                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (k, v) in data.Lines)
                {
                    if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                        result[k] = v;
                }
                return result;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }
    }

    internal static void Save(
        string title,
        string artist,
        string targetLangCode,
        string provider,
        string model,
        IReadOnlyDictionary<string, string> translations,
        string? cacheDir = null)
    {
        if (translations.Count == 0) return;
        string dir = cacheDir ?? DefaultFolder;
        string lang = I18n.GetLanguageInfo(targetLangCode).Code;
        string trackKey = Lyrics.Key(title, artist);
        string file = Path.Combine(dir, $"{trackKey}.{lang}.json");

        lock (Sync)
        {
            Directory.CreateDirectory(dir);
            var clean = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in translations)
            {
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                    clean[k] = v.Trim();
            }
            if (clean.Count == 0) return;

            var payload = new TranslationCacheFileData
            {
                SchemaVersion = 1,
                TrackKey = trackKey,
                Title = title.Trim(),
                Artist = artist.Trim(),
                TargetLang = lang,
                Provider = provider.Trim(),
                Model = model.Trim(),
                UpdatedAtUtc = DateTime.UtcNow,
                Lines = clean
            };

            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(payload, JsonOptions), new UTF8Encoding(false));
            File.Move(temp, file, true);
        }
    }

    /// <summary>
    /// Merges cached translations onto lyric lines and returns only the distinct lyric texts
    /// that still need API translation (diff-only incremental translation).
    /// </summary>
    internal static (LyricLine[] Merged, string[] MissingTexts) ApplyCached(
        LyricLine[] lines,
        IReadOnlyDictionary<string, string> cached,
        bool overwriteExisting)
    {
        var merged = new LyricLine[lines.Length];
        var missing = new List<string>();
        var seenMissing = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line.Text))
            {
                merged[i] = line;
                continue;
            }

            if (!overwriteExisting && line.Chinese.Length > 0)
            {
                merged[i] = line;
                continue;
            }

            if (cached.TryGetValue(line.Text, out string? hit) && !string.IsNullOrWhiteSpace(hit))
            {
                merged[i] = line with { Chinese = hit };
            }
            else
            {
                merged[i] = overwriteExisting ? line with { Chinese = "" } : line;
                if (seenMissing.Add(line.Text))
                    missing.Add(line.Text);
            }
        }

        return (merged, missing.ToArray());
    }

    internal static int DeleteTrack(string title, string artist, string? targetLangCode = null, string? cacheDir = null)
    {
        string dir = cacheDir ?? DefaultFolder;
        string trackKey = Lyrics.Key(title, artist);
        lock (Sync)
        {
            if (!Directory.Exists(dir)) return 0;
            int deleted = 0;
            if (!string.IsNullOrWhiteSpace(targetLangCode))
            {
                string file = Path.Combine(dir, $"{trackKey}.{I18n.GetLanguageInfo(targetLangCode).Code}.json");
                if (File.Exists(file))
                {
                    try { File.Delete(file); deleted++; } catch { }
                }
                return deleted;
            }

            foreach (string file in Directory.EnumerateFiles(dir, trackKey + ".*.json"))
            {
                try { File.Delete(file); deleted++; } catch { }
            }
            return deleted;
        }
    }

    internal static bool DeleteEntryFile(string filePath)
    {
        lock (Sync)
        {
            try
            {
                if (!File.Exists(filePath)) return false;
                File.Delete(filePath);
                return true;
            }
            catch { return false; }
        }
    }

    internal static int ClearAll(string? cacheDir = null)
    {
        string dir = cacheDir ?? DefaultFolder;
        lock (Sync)
        {
            if (!Directory.Exists(dir)) return 0;
            int deleted = 0;
            foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
            {
                try { File.Delete(file); deleted++; } catch { }
            }
            return deleted;
        }
    }

    internal static TranslationCacheSummary GetSummary(string? cacheDir = null)
    {
        string dir = cacheDir ?? DefaultFolder;
        lock (Sync)
        {
            if (!Directory.Exists(dir))
                return new TranslationCacheSummary(0, 0, 0, []);

            var items = new List<TranslationCacheItemInfo>();
            var uniqueTracks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long totalBytes = 0;

            foreach (var fi in new DirectoryInfo(dir).GetFiles("*.json"))
            {
                totalBytes += fi.Length;
                try
                {
                    var data = JsonSerializer.Deserialize<TranslationCacheFileData>(File.ReadAllText(fi.FullName, Encoding.UTF8), JsonOptions);
                    if (data is null) continue;
                    string key = string.IsNullOrWhiteSpace(data.TrackKey)
                        ? Path.GetFileNameWithoutExtension(fi.Name).Split('.')[0]
                        : data.TrackKey;
                    uniqueTracks.Add(key);
                    items.Add(new TranslationCacheItemInfo(
                        fi.FullName,
                        key,
                        string.IsNullOrWhiteSpace(data.Title) ? key[..Math.Min(8, key.Length)] : data.Title,
                        data.Artist ?? "",
                        string.IsNullOrWhiteSpace(data.TargetLang) ? "?" : data.TargetLang,
                        data.Provider ?? "",
                        data.Model ?? "",
                        data.Lines?.Count ?? 0,
                        fi.Length,
                        data.UpdatedAtUtc == default ? fi.LastWriteTimeUtc : data.UpdatedAtUtc));
                }
                catch { }
            }

            items.Sort((a, b) => b.UpdatedAtUtc.CompareTo(a.UpdatedAtUtc));
            return new TranslationCacheSummary(uniqueTracks.Count, items.Count, totalBytes, items);
        }
    }

internal sealed record TranslationRunResult(
    LyricLine[] Lines,
    bool UsedCache,
    bool CalledApi,
    int TranslatedLineCount);

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    /// <summary>
    /// End-to-end persistent cached translation pipeline:
    /// 1) Skips when lyrics are already in target language.
    /// 2) Preserves existing target-language bilingual translations without wasting API quota.
    /// 3) Loads permanent per-(track, targetLang) cache unless forceRetranslate is true.
    /// 4) Sends ONLY missing or modified lyric lines to the configured translation backend.
    /// 5) Saves merged translations back to permanent disk cache.
    /// </summary>
    internal static async Task<TranslationRunResult> TranslateWithCacheAsync(
        string title,
        string artist,
        LyricLine[] lines,
        string targetLangCode,
        TranslationProviderKind providerKind,
        CloudTranslation? cloudService,
        string? localBaseUrl,
        System.Threading.CancellationToken ct,
        bool forceRetranslate = false,
        bool hasImportedLocalTranslation = false,
        string? cacheDir = null,
        System.Net.Http.HttpClient? transport = null)
    {
        ct.ThrowIfCancellationRequested();
        string resolvedTarget = I18n.GetLanguageInfo(targetLangCode).Code;
        if (lines.Length == 0 || Lyrics.LooksTargetLanguage(lines, resolvedTarget))
            return new TranslationRunResult(lines, UsedCache: false, CalledApi: false, TranslatedLineCount: 0);

        bool targetIsChinese = resolvedTarget is "zh-CN" or "zh-TW";
        // Existing bilingual translations from NetEase/QQ/LRC are Chinese; preserve them when target is Chinese.
        // For non-Chinese targets (e.g., en-US, ja-JP), translate the original text unless user imported a custom translation file.
        bool overwriteExisting = forceRetranslate || (!targetIsChinese && !hasImportedLocalTranslation);

        var cached = forceRetranslate
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : Load(title, artist, resolvedTarget, cacheDir);

        var (merged, missing) = ApplyCached(lines, cached, overwriteExisting);
        bool usedAnyCache = cached.Count > 0 && merged.Any(l => !string.IsNullOrEmpty(l.Chinese));

        if (missing.Length == 0)
            return new TranslationRunResult(merged, UsedCache: usedAnyCache, CalledApi: false, TranslatedLineCount: 0);

        if (providerKind == TranslationProviderKind.None)
            return new TranslationRunResult(merged, UsedCache: usedAnyCache, CalledApi: false, TranslatedLineCount: 0);

        // Build minimal diff lines containing ONLY missing/changed sentences
        var diffLines = missing.Select((t, i) => new LyricLine(i * 1000, t, "")).ToArray();
        LyricLine[] translatedDiff;
        string providerLabel;
        string modelLabel;

        if (providerKind == TranslationProviderKind.LocalLibreTranslate)
        {
            translatedDiff = await Lyrics.TranslateAsync(
                diffLines, ct, resolvedTarget, localBaseUrl, transport, overwriteExisting: true).ConfigureAwait(false);
            providerLabel = "LibreTranslate";
            modelLabel = "local";
        }
        else
        {
            if (cloudService is null)
                throw new InvalidOperationException("Translation service is not configured.");
            translatedDiff = await cloudService.TranslateAsync(
                diffLines, ct, transport, targetLangOverride: resolvedTarget, overwriteExisting: true).ConfigureAwait(false);
            providerLabel = providerKind.ToString();
            modelLabel = cloudService.Model;
        }

        ct.ThrowIfCancellationRequested();

        var updatedMap = new Dictionary<string, string>(cached, StringComparer.Ordinal);
        int newlyTranslated = 0;
        foreach (var dl in translatedDiff)
        {
            if (!string.IsNullOrWhiteSpace(dl.Text) && !string.IsNullOrWhiteSpace(dl.Chinese))
            {
                updatedMap[dl.Text] = dl.Chinese.Trim();
                newlyTranslated++;
            }
        }

        if (updatedMap.Count > 0)
            Save(title, artist, resolvedTarget, providerLabel, modelLabel, updatedMap, cacheDir);

        var (finalLines, _) = ApplyCached(lines, updatedMap, overwriteExisting);
        return new TranslationRunResult(finalLines, UsedCache: usedAnyCache, CalledApi: true, TranslatedLineCount: newlyTranslated);
    }
}