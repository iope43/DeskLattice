using System.Text;
using System.Text.Json;

namespace DeskFlow.Services;

internal enum LyricMatchLevel
{
    VeryLow = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Strict = 4
}

internal enum TrackLanguageHint
{
    Unknown,
    Chinese,
    Japanese,
    Korean,
    Foreign
}

internal sealed record LyricsSourceDescriptor(
    string Id,
    string RegionKey,
    bool IsDomestic,
    bool IsAvailable,
    bool RequiresApiKey,
    bool SupportsWordByWord,
    bool SupportsBilingual);

internal sealed class LyricsSourceSettings
{
    public int SchemaVersion { get; set; } = 1;
    public bool AutoOrder { get; set; } = true;
    public List<string> SourceOrder { get; set; } = ["lrclib", "musixmatch", "netease", "qq", "kugou", "custom"];
    public Dictionary<string, bool> EnabledSources { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string EncryptedMusixmatchApiKey { get; set; } = "";
    public LyricMatchLevel MinMatchLevel { get; set; } = LyricMatchLevel.Medium;
    public bool PreferWordByWord { get; set; } = true;
    public bool PreferSynced { get; set; } = true;
    public bool PreferBilingual { get; set; } = true;
}

internal static class LyricsSourceCatalog
{
    internal const string Lrclib = "lrclib";
    internal const string Musixmatch = "musixmatch";
    internal const string NetEase = "netease";
    internal const string Qq = "qq";
    internal const string Kugou = "kugou";
    internal const string Custom = "custom";

    internal static readonly IReadOnlyList<LyricsSourceDescriptor> Configurable =
    [
        new(Lrclib, "lyrics.region.overseas", IsDomestic: false, IsAvailable: true, RequiresApiKey: false, SupportsWordByWord: false, SupportsBilingual: false),
        new(Musixmatch, "lyrics.region.overseas", IsDomestic: false, IsAvailable: true, RequiresApiKey: true, SupportsWordByWord: false, SupportsBilingual: false),
        new(NetEase, "lyrics.region.domestic", IsDomestic: true, IsAvailable: true, RequiresApiKey: false, SupportsWordByWord: true, SupportsBilingual: true),
        new(Qq, "lyrics.region.domestic", IsDomestic: true, IsAvailable: true, RequiresApiKey: false, SupportsWordByWord: false, SupportsBilingual: true),
        new(Kugou, "lyrics.region.domestic", IsDomestic: true, IsAvailable: true, RequiresApiKey: false, SupportsWordByWord: false, SupportsBilingual: false),
        new(Custom, "lyrics.region.custom", IsDomestic: false, IsAvailable: true, RequiresApiKey: false, SupportsWordByWord: false, SupportsBilingual: true)
    ];

    internal static readonly string[] DomesticOrder = [NetEase, Qq, Kugou, Lrclib, Musixmatch];
    internal static readonly string[] OverseasOrder = [Lrclib, Musixmatch, NetEase, Qq, Kugou];

    internal static string DisplayName(string sourceId) => sourceId switch
    {
        Lrclib => I18n.T("lyrics.source.lrclib"),
        Musixmatch => I18n.T("lyrics.source.musixmatch"),
        NetEase => I18n.T("lyrics.source.netease"),
        Qq => I18n.T("lyrics.source.qq"),
        Kugou => I18n.T("lyrics.source.kugou"),
        Custom => I18n.T("lyrics.source.custom"),
        _ => sourceId
    };

    internal static string DefaultPath => Path.Combine(Lyrics.Folder, "lyrics-sources.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    internal static LyricsSourceSettings Load(string? path = null)
    {
        string file = path ?? DefaultPath;
        LyricsSourceSettings data;
        if (File.Exists(file))
        {
            try
            {
                data = JsonSerializer.Deserialize<LyricsSourceSettings>(File.ReadAllText(file, Encoding.UTF8), JsonOptions)
                       ?? new LyricsSourceSettings();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                data = new LyricsSourceSettings();
            }
        }
        else
        {
            data = new LyricsSourceSettings();
        }

        // Enforce DPAPI invariant for Musixmatch API key
        if (!string.IsNullOrEmpty(data.EncryptedMusixmatchApiKey) &&
            !DpapiSecretStore.IsProtected(data.EncryptedMusixmatchApiKey))
        {
            data.EncryptedMusixmatchApiKey = "";
        }

        // Normalize source order to contain all configurable sources without duplicates
        var knownIds = Configurable.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<string>();
        foreach (string id in data.SourceOrder ?? [])
        {
            string lower = id.Trim().ToLowerInvariant();
            if (knownIds.Contains(lower) && !normalized.Contains(lower))
                normalized.Add(lower);
        }
        foreach (var spec in Configurable)
        {
            if (!normalized.Contains(spec.Id))
                normalized.Add(spec.Id);
        }
        data.SourceOrder = normalized;
        data.EnabledSources ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // When reading the default user store, reconcile with legacy .pref/.enabled flags
        if (path is null)
        {
            data.EnabledSources[Lrclib] = OnlineLyrics.LrclibEnabled;
            data.EnabledSources[NetEase] = OnlineLyrics.SourceOn(NetEase);
            data.EnabledSources[Qq] = OnlineLyrics.SourceOn(Qq);
            data.EnabledSources[Kugou] = OnlineLyrics.SourceOn(Kugou);
            if (!data.EnabledSources.ContainsKey(Musixmatch))
                data.EnabledSources[Musixmatch] = DpapiSecretStore.IsProtected(data.EncryptedMusixmatchApiKey);
            data.EnabledSources[Custom] = OnlineLyrics.LoadCustomProvider() is { Enabled: true };
        }

        return data;
    }

    internal static void Save(LyricsSourceSettings data, string? path = null)
    {
        if (!string.IsNullOrEmpty(data.EncryptedMusixmatchApiKey) &&
            !DpapiSecretStore.IsProtected(data.EncryptedMusixmatchApiKey))
            throw new InvalidOperationException("Refusing to write plaintext Musixmatch API key to disk.");

        string file = path ?? DefaultPath;
        string? dir = Path.GetDirectoryName(file);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data, JsonOptions), new UTF8Encoding(false));
        File.Move(temp, file, true);

        if (path is null)
        {
            if (data.EnabledSources.TryGetValue(Lrclib, out bool lrclib))
                OnlineLyrics.SetLrclibEnabled(lrclib);
            if (data.EnabledSources.TryGetValue(NetEase, out bool ne))
                OnlineLyrics.SavePreference(NetEase, ne ? "on" : "off");
            if (data.EnabledSources.TryGetValue(Qq, out bool qq))
                OnlineLyrics.SavePreference(Qq, qq ? "on" : "off");
            if (data.EnabledSources.TryGetValue(Kugou, out bool kg))
                OnlineLyrics.SavePreference(Kugou, kg ? "on" : "off");
        }
    }

    internal static void SaveMusixmatchApiKey(LyricsSourceSettings data, string? plaintextKey, string? path = null)
    {
        data.EncryptedMusixmatchApiKey = string.IsNullOrWhiteSpace(plaintextKey)
            ? ""
            : DpapiSecretStore.Protect(plaintextKey.Trim());
        if (!string.IsNullOrEmpty(data.EncryptedMusixmatchApiKey))
            data.EnabledSources[Musixmatch] = true;
        else
            data.EnabledSources[Musixmatch] = false;
        Save(data, path);
    }

    internal static string DecryptMusixmatchApiKey(LyricsSourceSettings data) =>
        DpapiSecretStore.Unprotect(data.EncryptedMusixmatchApiKey);
}