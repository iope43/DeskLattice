using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using DeskFlow.Native;

namespace DeskFlow.Services;

internal sealed record LyricMatchResult(
    LyricLine[] Lines,
    string Source,
    int DurationMs,
    bool FromCache = false,
    string MissingReason = "",
    bool HasWordByWord = false,
    bool IsSynced = true)
{
    internal static LyricMatchResult Empty(string reason = "未匹配", bool fromCache = false) =>
        new([], "", 0, fromCache, reason);

    internal bool HasLyrics => Lines.Length > 0;
    internal bool HasChinese => Lyrics.HasChineseText(Lines);
}

internal sealed record LyricCandidate(
    string SourceKey,
    string SourceName,
    string TrackTitle,
    string Artist,
    string Album,
    int DurationMs,
    bool HasSynced,
    bool HasWordByWord,
    bool HasTranslation,
    double Score,
    LyricLine[]? PreloadedLines = null,
    string? ProviderTrackId = null,
    string? ProviderAccessKey = null);

internal sealed record CustomLyricsProviderConfig(
    bool Enabled,
    string Name,
    string SearchUrl,
    string? AuthHeader = null,
    string? AuthValue = null);

internal sealed record LyricSearchOptions(
    bool UseLrclib,
    bool UseDomesticSources,
    CustomLyricsProviderConfig? CustomProvider = null,
    string? CacheDir = null,
    bool BypassCache = false,
    bool WriteCache = true,
    bool UseQq = false,
    bool? UseKugou = null,
    string FirstSource = "",
    bool UseMusixmatch = false,
    string? MusixmatchApiKey = null,
    bool AutoOrder = true,
    IReadOnlyList<string>? SourceOrder = null,
    LyricMatchLevel MinMatchLevel = LyricMatchLevel.Medium,
    bool PreferWordByWord = true,
    bool PreferSynced = true,
    bool PreferBilingual = true,
    string? UiLanguageOverride = null,
    string? TargetTranslationLang = null)
{
    internal bool Kugou => UseKugou ?? UseDomesticSources;
    internal bool NetEase => UseDomesticSources;
    internal bool Musixmatch => UseMusixmatch && !string.IsNullOrWhiteSpace(MusixmatchApiKey);
}

/// <summary>
/// Multi-source synced lyrics matcher & persistent cache for international and domestic music players.
/// Supports local LRC, LRCLIB, optional official Musixmatch API (user DPAPI key), NetEase/QQ/Kugou,
/// and user-authorized custom HTTPS/localhost providers. Never injects or reads other processes' memory.
/// </summary>
internal static class OnlineLyrics
{
    private const int MaxMemoryPositiveEntries = 48;
    private const int MaxMemoryNegativeEntries = 64;
    private const int MaxDiskCacheFiles = 200;
    private const int MaxDiskCacheBytes = 600_000;
    private const int MaxLrcChars = 512_000;
    private static readonly TimeSpan DiskCacheTtl = TimeSpan.FromDays(30);
    private static readonly TimeSpan NegativeCacheTtl = TimeSpan.FromMinutes(15);

    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    })
    {
        Timeout = TimeSpan.FromSeconds(9),
        MaxResponseContentBufferSize = 2_000_000
    };

    private static readonly string LrclibPrefFile = Path.Combine(Lyrics.Folder, "spotify-lrclib.enabled");
    private static readonly string DomesticPrefFile = Path.Combine(Lyrics.Folder, "domestic-sources.enabled");
    private static readonly string StrictSyncPrefFile = Path.Combine(Lyrics.Folder, "strict-sync.enabled");
    internal static readonly string CustomProviderFile = Path.Combine(Lyrics.Folder, "custom-provider.json");
    internal static readonly string DefaultCacheFolder = Path.Combine(Lyrics.Folder, "Cache");

    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, (LyricMatchResult Result, DateTime StoredUtc)> MemoryPositive = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, (string Reason, DateTime ExpiresUtc)> MemoryNegative = new(StringComparer.Ordinal);

    internal static bool LrclibEnabled => File.Exists(LrclibPrefFile);
    internal static bool SourceOn(string key)
    {
        if (key == LyricsSourceCatalog.Musixmatch)
        {
            var cfg = LyricsSourceCatalog.Load();
            return cfg.EnabledSources.TryGetValue(LyricsSourceCatalog.Musixmatch, out bool on) && on &&
                   DpapiSecretStore.IsProtected(cfg.EncryptedMusixmatchApiKey);
        }
        var file = Path.Combine(Lyrics.Folder, key + ".pref");
        try
        {
            return File.Exists(file)
                ? File.ReadAllText(file) == "on"
                : (key is "netease" or "kugou") && File.Exists(DomesticPrefFile);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static string FirstSource
    {
        get
        {
            try { return File.ReadAllText(Path.Combine(Lyrics.Folder, "priority.pref")).Trim(); }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }
    }

    internal static void SavePreference(string key, string value)
    {
        if (key is not ("netease" or "kugou" or "qq" or "priority")) throw new ArgumentException(nameof(key));
        Directory.CreateDirectory(Lyrics.Folder);
        File.WriteAllText(Path.Combine(Lyrics.Folder, key + ".pref"), value);
    }

    internal static bool StrictSyncOnly => File.Exists(StrictSyncPrefFile);

    internal static bool AnyOnlineSourceEnabled =>
        LrclibEnabled ||
        SourceOn("musixmatch") ||
        SourceOn("netease") ||
        SourceOn("kugou") ||
        SourceOn("qq") ||
        LoadCustomProvider() is { Enabled: true };

    internal static void SetLrclibEnabled(bool enabled) => WriteMarker(LrclibPrefFile, enabled);
    internal static void SetStrictSyncOnly(bool enabled) => WriteMarker(StrictSyncPrefFile, enabled);

    private static void WriteMarker(string path, bool enabled)
    {
        if (enabled)
        {
            Directory.CreateDirectory(Lyrics.Folder);
            using var marker = File.Open(path, FileMode.OpenOrCreate, FileAccess.Write);
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    internal static LyricSearchOptions BuildDefaultOptions(bool bypassCache = false, string? targetTranslationLang = null)
    {
        var cfg = LyricsSourceCatalog.Load();
        string mmKey = LyricsSourceCatalog.DecryptMusixmatchApiKey(cfg);
        bool mmOn = cfg.EnabledSources.TryGetValue(LyricsSourceCatalog.Musixmatch, out bool m) && m && mmKey.Length > 0;
        return new(
            UseLrclib: LrclibEnabled,
            UseDomesticSources: SourceOn("netease"),
            CustomProvider: LoadCustomProvider(),
            CacheDir: DefaultCacheFolder,
            BypassCache: bypassCache,
            WriteCache: true,
            UseQq: SourceOn("qq"),
            UseKugou: SourceOn("kugou"),
            FirstSource: FirstSource,
            UseMusixmatch: mmOn,
            MusixmatchApiKey: mmKey,
            AutoOrder: cfg.AutoOrder,
            SourceOrder: cfg.SourceOrder,
            MinMatchLevel: cfg.MinMatchLevel,
            PreferWordByWord: cfg.PreferWordByWord,
            PreferSynced: cfg.PreferSynced,
            PreferBilingual: cfg.PreferBilingual,
            UiLanguageOverride: I18n.CurrentCode,
            TargetTranslationLang: targetTranslationLang);
    }

    internal static bool IsSpotify(MediaSnapshot song) =>
        song.HasSession && song.SourceDisplayName.Equals("Spotify", StringComparison.OrdinalIgnoreCase);

    internal static bool IsDomesticMusic(MediaSnapshot song) =>
        song.HasSession &&
        (MediaSessionService.IsDomesticMusic(song.SourceAppId) ||
         MediaSessionService.IsDomesticMusic(song.SourceDisplayName));

    private static bool IsDedicatedInternationalMusicPlayer(MediaSnapshot song)
    {
        if (!song.HasSession) return false;
        string app = (song.SourceAppId + " " + song.SourceDisplayName).ToLowerInvariant();
        return app.Contains("applemusic") ||
               app.Contains("apple music") ||
               app.Contains("itunes") ||
               app.Contains("tidal") ||
               app.Contains("foobar2000") ||
               app.Contains("musicbee") ||
               app.Contains("aimp") ||
               app.Contains("amazon music") ||
               app.Contains("amazonmusic") ||
               app.Contains("qobuz") ||
               app.Contains("deezer");
    }

    internal static bool IsSupportedPlayer(MediaSnapshot song) =>
        IsSpotify(song) || IsDomesticMusic(song) || IsDedicatedInternationalMusicPlayer(song);

    /// <summary>
    /// Detects the likely language script of a song from its title & artist metadata.
    /// </summary>
    internal static TrackLanguageHint DetectTrackLanguageHint(MediaSnapshot song)
    {
        string text = $"{song.Title} {song.Artist}";
        int cjk = 0, kana = 0, hangul = 0, otherLetters = 0;
        foreach (char ch in text)
        {
            if (ch is (>= '\u3040' and <= '\u309F') or (>= '\u30A0' and <= '\u30FF'))
                kana++;
            else if (ch is (>= '\uAC00' and <= '\uD7AF') or (>= '\u1100' and <= '\u11FF') or (>= '\u3130' and <= '\u318F'))
                hangul++;
            else if (ch is >= '\u4E00' and <= '\u9FFF')
                cjk++;
            else if (char.IsLetter(ch))
                otherLetters++;
        }

        if (kana > 0) return TrackLanguageHint.Japanese;
        if (hangul > 0) return TrackLanguageHint.Korean;
        if (cjk > 0)
        {
            // Check title script specifically so e.g. "Lemon" by "米津玄师" isn't misread as Chinese
            int titleCjk = 0, titleLatin = 0;
            foreach (char ch in song.Title)
            {
                if (ch is >= '\u4E00' and <= '\u9FFF') titleCjk++;
                else if (char.IsLetter(ch)) titleLatin++;
            }
            if (titleCjk > 0) return TrackLanguageHint.Chinese;
            if (titleLatin > 0) return TrackLanguageHint.Foreign;
            return TrackLanguageHint.Chinese;
        }
        return otherLetters > 0 ? TrackLanguageHint.Foreign : TrackLanguageHint.Unknown;
    }

    /// <summary>
    /// Resolves source evaluation order combining user manual priority, UI language, and song language.
    /// </summary>
    internal static string[] ResolveSourceOrder(MediaSnapshot song, LyricSearchOptions opts)
    {
        string uiLang = I18n.NormalizeExactCode(opts.UiLanguageOverride) ?? I18n.CurrentCode;
        bool isSimplifiedChineseUi = uiLang.Equals("zh-CN", StringComparison.OrdinalIgnoreCase);
        var trackHint = DetectTrackLanguageHint(song);

        string[] baseOrder;
        if (!opts.AutoOrder && opts.SourceOrder is { Count: > 0 })
        {
            // User manually arranged source priority: always highest priority
            baseOrder = opts.SourceOrder
                .Where(s => s is LyricsSourceCatalog.Lrclib or LyricsSourceCatalog.Musixmatch or LyricsSourceCatalog.NetEase or LyricsSourceCatalog.Qq or LyricsSourceCatalog.Kugou)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (baseOrder.Length == 0)
                baseOrder = LyricsSourceCatalog.OverseasOrder;
        }
        else
        {
            bool domesticFirst = trackHint switch
            {
                TrackLanguageHint.Chinese => true,
                TrackLanguageHint.Japanese or TrackLanguageHint.Korean or TrackLanguageHint.Foreign =>
                    isSimplifiedChineseUi && IsDomesticMusic(song),
                _ => isSimplifiedChineseUi
            };
            baseOrder = domesticFirst
                ? LyricsSourceCatalog.DomesticOrder
                : LyricsSourceCatalog.OverseasOrder;
        }

        if (!string.IsNullOrWhiteSpace(opts.FirstSource))
        {
            string pinned = opts.FirstSource.Trim().ToLowerInvariant();
            baseOrder = baseOrder.OrderByDescending(k => k.Equals(pinned, StringComparison.OrdinalIgnoreCase)).ToArray();
        }
        return baseOrder;
    }

    private static bool ShouldEnrichChineseTranslation(LyricSearchOptions opts)
    {
        if (!opts.PreferBilingual || !opts.NetEase) return false;
        string target = I18n.NormalizeExactCode(opts.TargetTranslationLang) ??
                        I18n.NormalizeExactCode(opts.UiLanguageOverride) ??
                        I18n.CurrentCode;
        return target is "zh-CN" or "zh-TW";
    }

    private static double GetMaxDurationDeltaSeconds(LyricMatchLevel level, double mediumDefault) => level switch
    {
        LyricMatchLevel.Strict => Math.Min(1.5, mediumDefault),
        LyricMatchLevel.High => Math.Min(2.5, mediumDefault),
        LyricMatchLevel.Medium => mediumDefault,
        LyricMatchLevel.Low => Math.Max(10.0, mediumDefault),
        LyricMatchLevel.VeryLow => Math.Max(20.0, mediumDefault),
        _ => mediumDefault
    };

    internal static CustomLyricsProviderConfig? LoadCustomProvider(string? path = null)
    {
        path ??= CustomProviderFile;
        try
        {
            if (!File.Exists(path)) return null;
            var fi = new FileInfo(path);
            if (fi.Length == 0 || fi.Length > 32_768) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            bool enabled = root.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True;
            string name = ReadString(root, "name");
            if (string.IsNullOrWhiteSpace(name)) name = I18n.T("lyrics.source.custom");
            string url = ReadString(root, "searchUrl");
            string? authHeader = ReadString(root, "authHeader");
            string? authValue = ReadString(root, "authValue");
            var cfg = new CustomLyricsProviderConfig(
                enabled,
                name.Trim(),
                url.Trim(),
                string.IsNullOrWhiteSpace(authHeader) ? null : authHeader.Trim(),
                string.IsNullOrWhiteSpace(authValue) ? null : authValue.Trim());
            return IsValidCustomProvider(cfg) ? cfg : cfg with { Enabled = false };
        }
        catch { return null; }
    }

    internal static string EnsureCustomProviderTemplate(string? path = null)
    {
        path ??= CustomProviderFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            const string template = """
            {
              "enabled": false,
              "name": "Custom Authorized Source",
              "searchUrl": "https://example.com/api/search?track_name={title}&artist_name={artist}&duration={duration}",
              "authHeader": "Authorization",
              "authValue": "Bearer REPLACE_WITH_YOUR_TOKEN"
            }
            """;
            File.WriteAllText(path, template, new UTF8Encoding(false));
        }
        return path;
    }

    internal static bool IsValidCustomProvider(CustomLyricsProviderConfig? cfg)
    {
        if (cfg is null || string.IsNullOrWhiteSpace(cfg.SearchUrl)) return false;
        string probe = cfg.SearchUrl
            .Replace("{title}", "test", StringComparison.OrdinalIgnoreCase)
            .Replace("{artist}", "demo", StringComparison.OrdinalIgnoreCase)
            .Replace("{album}", "album", StringComparison.OrdinalIgnoreCase)
            .Replace("{duration}", "180", StringComparison.OrdinalIgnoreCase);
        if (!Uri.TryCreate(probe, UriKind.Absolute, out var uri)) return false;
        bool safeScheme = uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && uri.IsLoopback);
        if (!safeScheme) return false;
        if (cfg.AuthHeader is not null &&
            (cfg.AuthHeader.Contains('\r') || cfg.AuthHeader.Contains('\n') || cfg.AuthHeader.Contains(':')))
            return false;
        if (cfg.AuthValue is not null &&
            (cfg.AuthValue.Contains('\r') || cfg.AuthValue.Contains('\n')))
            return false;
        return true;
    }

    internal static void ClearCache(string? cacheDir = null)
    {
        lock (CacheLock)
        {
            MemoryPositive.Clear();
            MemoryNegative.Clear();
        }
        string dir = cacheDir ?? DefaultCacheFolder;
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
            {
                try { File.Delete(file); } catch { }
            }
        }
        catch { }
    }

    internal static void SaveManualSelectionToCache(MediaSnapshot song, LyricMatchResult match, LyricSearchOptions? options = null)
    {
        var opts = options ?? BuildDefaultOptions();
        bool hasCustom = opts.CustomProvider is { Enabled: true } cp && IsValidCustomProvider(cp);
        string normTitle = Normalize(song.Title);
        string normArtist = Normalize(song.Artist);
        double durationSec = song.EndTime > song.StartTime ? (song.EndTime - song.StartTime).TotalSeconds : 0;
        long roundedSec = durationSec > 0 ? (long)Math.Round(durationSec) : 0;
        string fingerprint = BuildProviderFingerprint(opts, hasCustom);
        string memKey = $"{normTitle}|{normArtist}|{roundedSec}|{fingerprint}";
        string diskKey = ComputeDiskKey(normTitle, normArtist, fingerprint);
        StoreMemoryHit(memKey, match);
        if (opts.CacheDir is not null)
            WriteDiskCache(opts.CacheDir, diskKey, match);
    }

    internal static async Task<LyricMatchResult> SearchAsync(
        MediaSnapshot song,
        CancellationToken token,
        LyricSearchOptions? options = null,
        HttpClient? transport = null)
    {
        if (!IsSupportedPlayer(song) || string.IsNullOrWhiteSpace(song.Artist) || string.IsNullOrWhiteSpace(song.Title) ||
            song.Title == "未知曲目" || song.Title == I18n.T("media.unknown_track") ||
            song.Title.Length > 300 || song.Artist.Length > 300)
            return LyricMatchResult.Empty();

        token.ThrowIfCancellationRequested();
        var opts = options ?? BuildDefaultOptions();
        bool hasCustom = opts.CustomProvider is { Enabled: true } cp && IsValidCustomProvider(cp);
        if (!opts.UseLrclib && !opts.Musixmatch && !opts.NetEase && !opts.Kugou && !opts.UseQq && !hasCustom)
            return LyricMatchResult.Empty("未开启在线词源");

        string normTitle = Normalize(song.Title);
        string normArtist = Normalize(song.Artist);
        double durationSec = song.EndTime > song.StartTime ? (song.EndTime - song.StartTime).TotalSeconds : 0;
        long roundedSec = durationSec > 0 ? (long)Math.Round(durationSec) : 0;
        string fingerprint = BuildProviderFingerprint(opts, hasCustom);
        string memKey = $"{normTitle}|{normArtist}|{roundedSec}|{fingerprint}";
        string diskKey = ComputeDiskKey(normTitle, normArtist, fingerprint);
        string? cacheDir = opts.CacheDir;
        bool useCache = transport is null || cacheDir is not null;

        if (opts.BypassCache)
        {
            InvalidateTrackCache(normTitle, normArtist, fingerprint, diskKey, cacheDir);
        }
        else if (useCache)
        {
            if (TryGetMemoryHit(memKey, durationSec, out var memHit))
                return memHit;
            if (TryGetMemoryNegative(memKey, out var negReason))
                return LyricMatchResult.Empty(negReason, fromCache: true);
            if (cacheDir is not null && TryReadDiskCache(cacheDir, diskKey, durationSec, out var diskHit))
            {
                StoreMemoryHit(memKey, diskHit);
                return diskHit;
            }
        }

        var client = transport ?? Client;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(24));

        var result = await ExecuteProviderPipelineAsync(song, opts, hasCustom, client, limit.Token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        if (opts.WriteCache && useCache)
        {
            if (result.HasLyrics)
            {
                StoreMemoryHit(memKey, result);
                if (cacheDir is not null)
                    WriteDiskCache(cacheDir, diskKey, result);
            }
            else if (result.MissingReason is "未匹配" or "暂无同步歌词" or "词源标记为纯音乐")
            {
                StoreMemoryNegative(memKey, result.MissingReason);
            }
        }
        return result;
    }

    /// <summary>
    /// Searches all enabled providers for manual user selection & switching.
    /// </summary>
    internal static async Task<IReadOnlyList<LyricCandidate>> SearchCandidatesAsync(
        string title,
        string artist,
        double durationSec,
        LyricSearchOptions opts,
        CancellationToken ct,
        HttpClient? transport = null)
    {
        if (string.IsNullOrWhiteSpace(title)) return [];
        var client = transport ?? Client;
        var probe = MediaSnapshot.Empty with
        {
            HasSession = true,
            SourceAppId = "Spotify.exe",
            SourceDisplayName = "Spotify",
            Title = title.Trim(),
            Artist = artist.Trim(),
            AlbumTitle = "",
            PlaybackState = MediaPlaybackState.Playing,
            StartTime = TimeSpan.Zero,
            EndTime = durationSec > 0 ? TimeSpan.FromSeconds(durationSec) : TimeSpan.Zero
        };

        var tasks = new List<Task<List<LyricCandidate>>>();
        if (opts.UseLrclib) tasks.Add(SafeCandidates(() => SearchLrclibCandidatesAsync(probe, opts, client, ct)));
        if (opts.Musixmatch) tasks.Add(SafeCandidates(() => SearchMusixmatchCandidatesAsync(probe, opts, client, ct)));
        if (opts.NetEase) tasks.Add(SafeCandidates(() => SearchNetEaseCandidatesAsync(probe, client, ct)));
        if (opts.UseQq) tasks.Add(SafeCandidates(() => SearchQqCandidatesAsync(probe, client, ct)));
        if (opts.Kugou) tasks.Add(SafeCandidates(() => SearchKugouCandidatesAsync(probe, client, ct)));

        var all = new List<LyricCandidate>();
        foreach (var batch in await Task.WhenAll(tasks).ConfigureAwait(false))
            all.AddRange(batch);

        return all
            .OrderByDescending(c => (opts.PreferSynced && c.HasSynced ? 10 : 0) +
                                    (opts.PreferWordByWord && c.HasWordByWord ? 4 : 0) +
                                    (opts.PreferBilingual && c.HasTranslation ? 3 : 0) + c.Score)
            .Take(24)
            .ToList();
    }

    internal static async Task<LyricMatchResult> FetchCandidateLyricsAsync(
        LyricCandidate candidate,
        LyricSearchOptions opts,
        CancellationToken ct,
        HttpClient? transport = null)
    {
        if (candidate.PreloadedLines is { Length: > 0 } pre)
            return new LyricMatchResult(pre, candidate.SourceName, candidate.DurationMs, HasWordByWord: candidate.HasWordByWord, IsSynced: candidate.HasSynced);

        var client = transport ?? Client;
        return candidate.SourceKey switch
        {
            LyricsSourceCatalog.NetEase when long.TryParse(candidate.ProviderTrackId, out long neId) =>
                await FetchNetEaseByIdAsync(neId, candidate.DurationMs, opts.PreferWordByWord, client, ct).ConfigureAwait(false),
            LyricsSourceCatalog.Qq when long.TryParse(candidate.ProviderTrackId, out long qqId) =>
                await FetchQqByIdAsync(qqId, candidate.DurationMs, client, ct).ConfigureAwait(false),
            LyricsSourceCatalog.Kugou when !string.IsNullOrEmpty(candidate.ProviderTrackId) && !string.IsNullOrEmpty(candidate.ProviderAccessKey) =>
                await FetchKugouByIdAsync(candidate.ProviderTrackId, candidate.ProviderAccessKey, candidate.DurationMs, client, ct).ConfigureAwait(false),
            LyricsSourceCatalog.Musixmatch when !string.IsNullOrEmpty(candidate.ProviderTrackId) && opts.Musixmatch =>
                await FetchMusixmatchByTrackIdAsync(candidate.ProviderTrackId, candidate.DurationMs, opts, client, ct).ConfigureAwait(false),
            _ => LyricMatchResult.Empty()
        };
    }

    private static async Task<List<LyricCandidate>> SafeCandidates(Func<Task<List<LyricCandidate>>> fn)
    {
        try { return await fn().ConfigureAwait(false); }
        catch { return []; }
    }

    private static async Task<LyricMatchResult> ExecuteProviderPipelineAsync(
        MediaSnapshot song,
        LyricSearchOptions opts,
        bool hasCustom,
        HttpClient client,
        CancellationToken ct)
    {
        int enabledCount = (hasCustom ? 1 : 0) + (opts.UseLrclib ? 1 : 0) + (opts.Musixmatch ? 1 : 0) +
                           (opts.NetEase ? 1 : 0) + (opts.Kugou ? 1 : 0) + (opts.UseQq ? 1 : 0);
        Exception? lastError = null;
        string bestReason = "未匹配";
        bool anyCompletedCleanly = false;

        async Task<LyricMatchResult> TryStage(Func<CancellationToken, Task<LyricMatchResult>> stage)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (enabledCount > 1) deadline.CancelAfter(TimeSpan.FromSeconds(21.0 / enabledCount));
                var r = await stage(deadline.Token).ConfigureAwait(false);
                anyCompletedCleanly = true;
                if (!r.HasLyrics && !string.IsNullOrWhiteSpace(r.MissingReason) &&
                    (bestReason == "未匹配" || r.MissingReason == "词源标记为纯音乐"))
                    bestReason = r.MissingReason;
                return r;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                if (enabledCount == 1) throw;
                return LyricMatchResult.Empty();
            }
        }

        // 1. User-authorized custom provider first when explicitly configured & enabled
        if (hasCustom)
        {
            var custom = await TryStage(t => SearchCustomProviderAsync(song, opts.CustomProvider!, opts, client, t)).ConfigureAwait(false);
            if (custom.HasLyrics)
            {
                if (ShouldEnrichChineseTranslation(opts) && !custom.HasChinese && !Lyrics.LooksChineseOriginal(custom.Lines))
                    return await TryEnrichWithNetEaseChineseAsync(song, custom, opts, client, ct).ConfigureAwait(false);
                return custom;
            }
        }

        var order = ResolveSourceOrder(song, opts);
        bool triedNetEase = false;
        foreach (var key in order)
        {
            Func<CancellationToken, Task<LyricMatchResult>>? lookup = key switch
            {
                LyricsSourceCatalog.Lrclib when opts.UseLrclib => t => SearchLrclibAsync(song, opts, client, t),
                LyricsSourceCatalog.Musixmatch when opts.Musixmatch => t => SearchMusixmatchAsync(song, opts, client, t),
                LyricsSourceCatalog.NetEase when opts.NetEase => t => SearchNetEaseAsync(song, opts, client, t),
                LyricsSourceCatalog.Qq when opts.UseQq => t => SearchQqAsync(song, opts, client, t),
                LyricsSourceCatalog.Kugou when opts.Kugou => t => SearchKugouAsync(song, opts, client, t),
                _ => null
            };
            if (lookup == null) continue;
            if (key == LyricsSourceCatalog.NetEase) triedNetEase = true;
            var hit = await TryStage(lookup).ConfigureAwait(false);
            if (!hit.HasLyrics) continue;
            if (!triedNetEase && ShouldEnrichChineseTranslation(opts) && !hit.HasChinese && !Lyrics.LooksChineseOriginal(hit.Lines))
                return await TryEnrichWithNetEaseChineseAsync(song, hit, opts, client, ct).ConfigureAwait(false);
            return hit;
        }

        if (!anyCompletedCleanly && lastError is not null)
            throw lastError;

        return LyricMatchResult.Empty(bestReason);
    }

    private static async Task<LyricMatchResult> TryEnrichWithNetEaseChineseAsync(
        MediaSnapshot song, LyricMatchResult primary, LyricSearchOptions opts, HttpClient client, CancellationToken ct)
    {
        try
        {
            var probeSong = song.EndTime > song.StartTime || primary.DurationMs <= 0
                ? song
                : song with { StartTime = TimeSpan.Zero, EndTime = TimeSpan.FromMilliseconds(primary.DurationMs) };
            var netease = await SearchNetEaseAsync(probeSong, opts, client, ct).ConfigureAwait(false);
            if (!netease.HasLyrics || !netease.HasChinese) return primary;

            var zhLines = netease.Lines
                .Where(l => l.Chinese.Length > 0)
                .Select(l => new LyricLine(l.Ms, l.Chinese, ""))
                .ToArray();
            if (zhLines.Length == 0) return primary;

            var merged = Lyrics.Merge(primary.Lines, zhLines);
            int originalCount = primary.Lines.Count(l => l.Text.Length > 0);
            int translatedCount = merged.Count(l => l.Chinese.Length > 0);
            if (originalCount > 0 && translatedCount * 100 / originalCount >= 35)
                return primary with { Lines = merged, Source = primary.Source + "+译词" };

            if (primary.DurationMs <= 0 || netease.DurationMs <= 0 ||
                Math.Abs(primary.DurationMs - netease.DurationMs) <= 4000)
                return netease;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { }
        return primary;
    }

    // --- Provider 1: LRCLIB (Overseas Open Synced Lyrics) ---

    private static async Task<LyricMatchResult> SearchLrclibAsync(MediaSnapshot song, LyricSearchOptions opts, HttpClient client, CancellationToken ct)
    {
        var artist = Normalize(song.Artist);
        var title = Normalize(song.Title);
        var url = "https://lrclib.net/api/search?track_name=" + Uri.EscapeDataString(song.Title.Trim()) +
                  "&artist_name=" + Uri.EscapeDataString(Lead(artist));
        var fallback = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(BaseTitle(title) + " " + Lead(artist));

        bool retried = false;
        string reason = "未匹配";
        void Note(string status) => reason = status;

        foreach (var query in new[] { url, fallback })
        {
            LyricMatchResult found;
            try
            {
                found = await FetchLrclibAsync(song, query, opts, client, ct, Note, "LRCLIB", null, null).ConfigureAwait(false);
            }
            catch (Exception ex) when (!retried && !ct.IsCancellationRequested && IsTransientError(ex))
            {
                retried = true;
                await Task.Delay(650, ct).ConfigureAwait(false);
                found = await FetchLrclibAsync(song, query, opts, client, ct, Note, "LRCLIB", null, null).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            if (found.HasLyrics) return found;
        }
        return LyricMatchResult.Empty(reason);
    }

    private static async Task<List<LyricCandidate>> SearchLrclibCandidatesAsync(MediaSnapshot song, LyricSearchOptions opts, HttpClient client, CancellationToken ct)
    {
        string q = string.IsNullOrWhiteSpace(song.Artist)
            ? song.Title.Trim()
            : $"{song.Title.Trim()} {Lead(song.Artist.Trim())}";
        string url = "https://lrclib.net/api/search?q=" + Uri.EscapeDataString(q);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("DeskLattice/" + typeof(OnlineLyrics).Assembly.GetName().Version);
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return [];
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var list = new List<LyricCandidate>();
        var qTitle = Normalize(song.Title);
        var qArtist = Normalize(song.Artist);
        foreach (var row in doc.RootElement.EnumerateArray().Take(12))
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            string synced = ReadString(row, "syncedLyrics");
            string plain = ReadString(row, "plainLyrics");
            double dur = row.TryGetProperty("duration", out var d) && d.TryGetDouble(out var dv) && dv > 0 ? dv : 0;
            int durMs = (int)Math.Round(dur * 1000);
            LyricLine[] lines = [];
            bool isSynced = false;
            if (!string.IsNullOrWhiteSpace(synced))
            {
                lines = TryParseSafe(synced);
                isSynced = lines.Length > 0;
            }
            else if (!opts.PreferSynced && !string.IsNullOrWhiteSpace(plain))
            {
                lines = Lyrics.ParsePlainLyrics(plain, durMs);
            }
            if (lines.Length == 0) continue;

            string tr = ReadString(row, "trackName");
            string ar = ReadString(row, "artistName");
            string al = ReadString(row, "albumName");
            double score = (Normalize(tr) == qTitle ? 5 : 1) + (qArtist.Length > 0 && Normalize(ar).Contains(Lead(qArtist)) ? 4 : 0);
            list.Add(new LyricCandidate(
                LyricsSourceCatalog.Lrclib, "LRCLIB", tr, ar, al,
                InferDurationMs(lines, durMs), isSynced, false, Lyrics.HasChineseText(lines), score, PreloadedLines: lines));
        }
        return list;
    }

    private static async Task<LyricMatchResult> FetchLrclibAsync(
        MediaSnapshot song,
        string url,
        LyricSearchOptions opts,
        HttpClient client,
        CancellationToken token,
        Action<string> note,
        string providerName,
        string? authHeader,
        string? authValue)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("DeskLattice/" + typeof(OnlineLyrics).Assembly.GetName().Version);
        if (!string.IsNullOrWhiteSpace(authHeader) && !string.IsNullOrWhiteSpace(authValue))
            request.Headers.TryAddWithoutValidation(authHeader, authValue);

        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        if (bytes.Length == 0) return LyricMatchResult.Empty();

        if (providerName != "LRCLIB")
        {
            string raw = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            if (raw.StartsWith('[') && !raw.StartsWith("[{", StringComparison.Ordinal) && !raw.StartsWith("[\"", StringComparison.Ordinal))
            {
                var parsedRaw = TryParseSafe(raw);
                if (parsedRaw.Length > 0)
                    return new LyricMatchResult(parsedRaw, providerName, InferDurationMs(parsedRaw, 0));
            }
        }

        using var doc = JsonDocument.Parse(bytes);
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
            return EvaluateLrclibObject(song, doc.RootElement, providerName, note);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException();

        var seconds = song.EndTime > song.StartTime ? (song.EndTime - song.StartTime).TotalSeconds : 0;
        var title = Normalize(song.Title);
        var artist = Normalize(song.Artist);
        var album = Normalize(song.AlbumTitle);
        double maxDelta = GetMaxDurationDeltaSeconds(opts.MinMatchLevel, 4.0);

        LyricLine[] best = [];
        int bestDurationMs = 0;
        bool bestSynced = true;
        double bestScore = double.NegativeInfinity;

        foreach (var row in doc.RootElement.EnumerateArray().Take(30))
        {
            token.ThrowIfCancellationRequested();
            if (row.ValueKind != JsonValueKind.Object) continue;
            var text = ReadString(row, "syncedLyrics");
            var plain = ReadString(row, "plainLyrics");
            var track = Normalize(ReadString(row, "trackName"));
            bool exactTitle = track == title;
            bool baseTitleMatch = BaseTitle(track) == BaseTitle(title);
            bool looseTitleMatch = opts.MinMatchLevel <= LyricMatchLevel.Low &&
                                   (track.Contains(BaseTitle(title), StringComparison.Ordinal) || BaseTitle(title).Contains(track, StringComparison.Ordinal));
            if (text.Length > MaxLrcChars || (!exactTitle && !baseTitleMatch && !looseTitleMatch)) continue;

            var candidate = Normalize(ReadString(row, "artistName"));
            bool exact = candidate == artist;
            bool leadMatch = Lead(candidate) == Lead(artist);
            bool sameAlbum = album.Length > 0 && Normalize(ReadString(row, "albumName")) == album;

            double duration = 0;
            bool hasDuration = row.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number &&
                               d.TryGetDouble(out duration) && double.IsFinite(duration) && duration > 0;
            double delta = 0;
            if (seconds > 0)
            {
                if (!hasDuration) continue;
                delta = Math.Abs(duration - seconds);
                if (delta > maxDelta) continue;
            }

            if (opts.MinMatchLevel == LyricMatchLevel.Strict && (!exactTitle || !exact)) continue;
            if (!exactTitle && opts.MinMatchLevel >= LyricMatchLevel.Medium && (seconds <= 0 || delta > Math.Min(2.0, maxDelta))) continue;
            if (!exact)
            {
                if (!leadMatch && opts.MinMatchLevel >= LyricMatchLevel.Medium) continue;
                if (seconds > 0 && opts.MinMatchLevel >= LyricMatchLevel.Medium && (delta > 2 || (!sameAlbum && delta > 1))) continue;
                if (seconds <= 0 && !exactTitle && opts.MinMatchLevel >= LyricMatchLevel.Medium) continue;
            }

            bool isSynced = !string.IsNullOrWhiteSpace(text);
            if (!isSynced)
            {
                if (exactTitle && exact)
                    note(row.TryGetProperty("instrumental", out var flag) && flag.ValueKind == JsonValueKind.True
                        ? "词源标记为纯音乐" : "暂无同步歌词");
                if (opts.PreferSynced || string.IsNullOrWhiteSpace(plain))
                    continue;
            }

            var lines = isSynced
                ? TryParseSafe(text)
                : Lyrics.ParsePlainLyrics(plain, hasDuration ? (int)Math.Round(duration * 1000) : 0);
            if (lines.Length == 0) continue;

            string transText = ReadString(row, "translatedLyrics");
            if (string.IsNullOrWhiteSpace(transText)) transText = ReadString(row, "tlyric");
            if (!string.IsNullOrWhiteSpace(transText) && transText.Length <= MaxLrcChars)
            {
                var zh = TryParseSafe(transText);
                if (zh.Length > 0) lines = Lyrics.Merge(lines, zh);
            }

            double score = (exactTitle ? 5 : 0) + (exact ? 6 : 0) + (sameAlbum ? 3 : 0) + (isSynced ? 4 : 0) - delta;
            if (seconds <= 0 && hasDuration)
                score += duration >= 60 ? 2.0 : -3.0;
            if (opts.PreferBilingual && Lyrics.HasChineseText(lines)) score += 2.0;

            if (score <= bestScore) continue;
            best = lines;
            bestDurationMs = InferDurationMs(lines, hasDuration ? (int)Math.Round(duration * 1000) : 0);
            bestSynced = isSynced;
            bestScore = score;
        }

        return best.Length > 0
            ? new LyricMatchResult(best, providerName, bestDurationMs, IsSynced: bestSynced)
            : LyricMatchResult.Empty();
    }

    private static LyricMatchResult EvaluateLrclibObject(
        MediaSnapshot song, JsonElement row, string providerName, Action<string> note)
    {
        var text = ReadString(row, "syncedLyrics");
        if (string.IsNullOrWhiteSpace(text)) text = ReadString(row, "lrc");
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLrcChars)
        {
            if (row.TryGetProperty("instrumental", out var flag) && flag.ValueKind == JsonValueKind.True)
                note("词源标记为纯音乐");
            return LyricMatchResult.Empty();
        }
        var lines = TryParseSafe(text);
        if (lines.Length == 0) return LyricMatchResult.Empty();

        string trans = ReadString(row, "translatedLyrics");
        if (string.IsNullOrWhiteSpace(trans)) trans = ReadString(row, "tlyric");
        if (!string.IsNullOrWhiteSpace(trans) && trans.Length <= MaxLrcChars)
        {
            var zh = TryParseSafe(trans);
            if (zh.Length > 0) lines = Lyrics.Merge(lines, zh);
        }

        int durMs = 0;
        if (row.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number &&
            d.TryGetDouble(out var dur) && double.IsFinite(dur) && dur > 0)
            durMs = (int)Math.Round(dur > 1000 ? dur : dur * 1000);

        return new LyricMatchResult(lines, providerName, InferDurationMs(lines, durMs));
    }

    // --- Provider 2: Musixmatch Official Licensed API (User DPAPI API Key) ---

    private static async Task<LyricMatchResult> SearchMusixmatchAsync(MediaSnapshot song, LyricSearchOptions opts, HttpClient client, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(opts.MusixmatchApiKey))
            return LyricMatchResult.Empty();

        double seconds = song.EndTime > song.StartTime ? (song.EndTime - song.StartTime).TotalSeconds : 0;
        int roundedSec = seconds > 0 ? (int)Math.Round(seconds) : 0;
        int maxDev = (int)Math.Ceiling(GetMaxDurationDeltaSeconds(opts.MinMatchLevel, 5.0));

        var url = new StringBuilder("https://api.musixmatch.com/ws/1.1/matcher.subtitle.get?subtitle_format=lrc&q_track=");
        url.Append(Uri.EscapeDataString(song.Title.Trim()));
        url.Append("&q_artist=").Append(Uri.EscapeDataString(Lead(song.Artist.Trim())));
        if (roundedSec > 0)
            url.Append("&f_subtitle_length=").Append(roundedSec).Append("&f_subtitle_length_max_deviation=").Append(maxDev);
        url.Append("&apikey=").Append(Uri.EscapeDataString(opts.MusixmatchApiKey.Trim()));

        using var req = new HttpRequestMessage(HttpMethod.Get, url.ToString());
        req.Headers.UserAgent.ParseAdd("DeskLattice/" + typeof(OnlineLyrics).Assembly.GetName().Version);
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));

        if (!doc.RootElement.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
            return LyricMatchResult.Empty();
        int statusCode = msg.TryGetProperty("header", out var hdr) && hdr.TryGetProperty("status_code", out var sc) && sc.TryGetInt32(out int code)
            ? code : 0;
        if (statusCode == 401 || statusCode == 402 || statusCode == 403)
            throw new HttpRequestException("Musixmatch API authorization error", null, (HttpStatusCode)statusCode);
        if (statusCode == 429)
            throw new HttpRequestException("Musixmatch rate limit", null, HttpStatusCode.TooManyRequests);
        if (statusCode != 200)
            return LyricMatchResult.Empty();

        if (!msg.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("subtitle", out var sub) || sub.ValueKind != JsonValueKind.Object)
            return LyricMatchResult.Empty("暂无同步歌词");

        string lrc = ReadString(sub, "subtitle_body");
        if (string.IsNullOrWhiteSpace(lrc) || lrc.Length > MaxLrcChars)
            return LyricMatchResult.Empty("暂无同步歌词");
        var lines = TryParseSafe(lrc);
        if (lines.Length == 0) return LyricMatchResult.Empty("暂无同步歌词");

        int subLenMs = sub.TryGetProperty("subtitle_length", out var sl) && sl.TryGetInt32(out int slSec) && slSec > 0
            ? slSec * 1000 : 0;
        return new LyricMatchResult(lines, "Musixmatch", InferDurationMs(lines, subLenMs));
    }

    private static async Task<List<LyricCandidate>> SearchMusixmatchCandidatesAsync(MediaSnapshot song, LyricSearchOptions opts, HttpClient client, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(opts.MusixmatchApiKey)) return [];
        string url = "https://api.musixmatch.com/ws/1.1/track.search?page_size=8&f_has_subtitles=1&s_track_rating=desc&q_track=" +
                     Uri.EscapeDataString(song.Title.Trim()) +
                     "&q_artist=" + Uri.EscapeDataString(Lead(song.Artist.Trim())) +
                     "&apikey=" + Uri.EscapeDataString(opts.MusixmatchApiKey.Trim());
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return [];
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        if (!doc.RootElement.TryGetProperty("message", out var msg) ||
            !msg.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("track_list", out var tracks) || tracks.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<LyricCandidate>();
        foreach (var entry in tracks.EnumerateArray().Take(10))
        {
            if (!entry.TryGetProperty("track", out var t) || t.ValueKind != JsonValueKind.Object) continue;
            string id = t.TryGetProperty("track_id", out var idEl) && idEl.TryGetInt64(out long tid) ? tid.ToString() : "";
            if (id.Length == 0) continue;
            string tr = ReadString(t, "track_name");
            string ar = ReadString(t, "artist_name");
            string al = ReadString(t, "album_name");
            int durMs = t.TryGetProperty("track_length", out var len) && len.TryGetInt32(out int s) && s > 0 ? s * 1000 : 0;
            bool hasSub = t.TryGetProperty("has_subtitles", out var hs) && hs.TryGetInt32(out int hsi) && hsi > 0;
            list.Add(new LyricCandidate(LyricsSourceCatalog.Musixmatch, "Musixmatch", tr, ar, al, durMs, hasSub, false, false, 4.0, ProviderTrackId: id));
        }
        return list;
    }

    private static async Task<LyricMatchResult> FetchMusixmatchByTrackIdAsync(string trackId, int durationMs, LyricSearchOptions opts, HttpClient client, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(opts.MusixmatchApiKey)) return LyricMatchResult.Empty();
        string url = $"https://api.musixmatch.com/ws/1.1/track.subtitle.get?subtitle_format=lrc&track_id={Uri.EscapeDataString(trackId)}&apikey={Uri.EscapeDataString(opts.MusixmatchApiKey.Trim())}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return LyricMatchResult.Empty();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        if (!doc.RootElement.TryGetProperty("message", out var msg) ||
            !msg.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("subtitle", out var sub) || sub.ValueKind != JsonValueKind.Object)
            return LyricMatchResult.Empty();
        var lines = TryParseSafe(ReadString(sub, "subtitle_body"));
        return lines.Length > 0 ? new LyricMatchResult(lines, "Musixmatch", InferDurationMs(lines, durationMs)) : LyricMatchResult.Empty();
    }

    // --- Provider 3: NetEase Cloud Music (synced + optional word-by-word yrc + Chinese tlyric) ---

    private static async Task<LyricMatchResult> SearchNetEaseAsync(MediaSnapshot song, LyricSearchOptions opts, HttpClient client, CancellationToken ct)
    {
        var title = Normalize(song.Title);
        var artist = Normalize(song.Artist);
        var album = Normalize(song.AlbumTitle);
        double seconds = song.EndTime > song.StartTime ? (song.EndTime - song.StartTime).TotalSeconds : 0;
        double maxDelta = GetMaxDurationDeltaSeconds(opts.MinMatchLevel, 5.0);

        string keyword = $"{song.Title.Trim()} {Lead(song.Artist.Trim())}";
        string searchUrl = "https://music.163.com/api/search/get/web?s=" + Uri.EscapeDataString(keyword) + "&type=1&limit=8";

        using var searchReq = new HttpRequestMessage(HttpMethod.Get, searchUrl);
        searchReq.Headers.Referrer = new Uri("https://music.163.com/");
        searchReq.Headers.UserAgent.ParseAdd("DeskLattice/" + typeof(OnlineLyrics).Assembly.GetName().Version);

        using var searchResp = await client.SendAsync(searchReq, ct).ConfigureAwait(false);
        searchResp.EnsureSuccessStatusCode();
        var searchBytes = await searchResp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        using var searchDoc = JsonDocument.Parse(searchBytes);

        if (!searchDoc.RootElement.TryGetProperty("result", out var res) || res.ValueKind != JsonValueKind.Object ||
            !res.TryGetProperty("songs", out var songsEl) || songsEl.ValueKind != JsonValueKind.Array)
            return LyricMatchResult.Empty();

        var candidates = new List<(long Id, int DurationMs, double Score)>();
        foreach (var item in songsEl.EnumerateArray().Take(12))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            if (!item.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out long id) || id <= 0) continue;

            string track = Normalize(ReadString(item, "name"));
            bool exactTitle = track == title;
            if (!exactTitle && BaseTitle(track) != BaseTitle(title)) continue;
            if (HasUnwantedAdaptationTag(track, title)) continue;

            var artistNames = new List<string>();
            if (item.TryGetProperty("artists", out var artsEl) && artsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in artsEl.EnumerateArray())
                {
                    string n = Normalize(ReadString(a, "name"));
                    if (n.Length > 0) artistNames.Add(n);
                }
            }
            if (artistNames.Count == 0) continue;
            string joinedArtists = string.Join(", ", artistNames);
            bool exactArtist = joinedArtists == artist || (artistNames.Count == 1 && artistNames[0] == artist);
            bool leadArtist = Lead(joinedArtists) == Lead(artist) || artistNames.Any(a => a == Lead(artist));
            if (!exactArtist && !leadArtist) continue;
            if (opts.MinMatchLevel == LyricMatchLevel.Strict && (!exactTitle || !exactArtist)) continue;

            int candDurMs = item.TryGetProperty("duration", out var durEl) && durEl.ValueKind == JsonValueKind.Number &&
                            durEl.TryGetDouble(out double dMs) && double.IsFinite(dMs) && dMs > 0
                ? (int)Math.Round(dMs)
                : 0;
            double delta = 0;
            if (seconds > 0)
            {
                if (candDurMs <= 0) continue;
                delta = Math.Abs(candDurMs / 1000.0 - seconds);
                if (delta > maxDelta) continue;
                if (!exactTitle && delta > Math.Min(2.5, maxDelta)) continue;
                if (!exactArtist && delta > Math.Min(3.0, maxDelta)) continue;
            }
            else if (!exactTitle && opts.MinMatchLevel >= LyricMatchLevel.Medium)
            {
                continue;
            }

            string candAlbum = item.TryGetProperty("album", out var albEl) && albEl.ValueKind == JsonValueKind.Object
                ? Normalize(ReadString(albEl, "name"))
                : "";
            bool sameAlbum = album.Length > 0 && candAlbum == album;

            double score = (exactTitle ? 5 : 0) + (exactArtist ? 6 : 3) + (sameAlbum ? 3 : 0) - delta;
            if (seconds <= 0 && candDurMs > 0)
                score += candDurMs >= 60_000 ? 2.0 : -3.0;
            candidates.Add((id, candDurMs, score));
        }

        string reason = "未匹配";
        foreach (var cand in candidates.OrderByDescending(c => c.Score).Take(3))
        {
            ct.ThrowIfCancellationRequested();
            var fetched = await FetchNetEaseByIdAsync(cand.Id, cand.DurationMs, opts.PreferWordByWord, client, ct).ConfigureAwait(false);
            if (fetched.HasLyrics) return fetched;
            if (!string.IsNullOrWhiteSpace(fetched.MissingReason)) reason = fetched.MissingReason;
        }

        return LyricMatchResult.Empty(reason);
    }

    private static async Task<List<LyricCandidate>> SearchNetEaseCandidatesAsync(MediaSnapshot song, HttpClient client, CancellationToken ct)
    {
        string keyword = string.IsNullOrWhiteSpace(song.Artist) ? song.Title.Trim() : $"{song.Title.Trim()} {Lead(song.Artist.Trim())}";
        string searchUrl = "https://music.163.com/api/search/get/web?s=" + Uri.EscapeDataString(keyword) + "&type=1&limit=8";
        using var req = new HttpRequestMessage(HttpMethod.Get, searchUrl);
        req.Headers.Referrer = new Uri("https://music.163.com/");
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return [];
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        if (!doc.RootElement.TryGetProperty("result", out var res) ||
            !res.TryGetProperty("songs", out var songsEl) || songsEl.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<LyricCandidate>();
        foreach (var item in songsEl.EnumerateArray().Take(8))
        {
            if (!item.TryGetProperty("id", out var idEl) || !idEl.TryGetInt64(out long id) || id <= 0) continue;
            string name = ReadString(item, "name");
            var arts = item.TryGetProperty("artists", out var aEl) && aEl.ValueKind == JsonValueKind.Array
                ? string.Join(", ", aEl.EnumerateArray().Select(a => ReadString(a, "name")).Where(n => n.Length > 0))
                : "";
            string alb = item.TryGetProperty("album", out var alEl) && alEl.ValueKind == JsonValueKind.Object ? ReadString(alEl, "name") : "";
            int durMs = item.TryGetProperty("duration", out var dEl) && dEl.TryGetInt32(out int dm) ? dm : 0;
            list.Add(new LyricCandidate(LyricsSourceCatalog.NetEase, "网易云音乐", name, arts, alb, durMs, true, true, true, 4.0, ProviderTrackId: id.ToString()));
        }
        return list;
    }

    private static async Task<LyricMatchResult> FetchNetEaseByIdAsync(long songId, int durationMs, bool preferWordByWord, HttpClient client, CancellationToken ct)
    {
        string lyricUrl = $"https://music.163.com/api/song/lyric?id={songId}&lv=1&tv=1&yv=1";
        using var lyricReq = new HttpRequestMessage(HttpMethod.Get, lyricUrl);
        lyricReq.Headers.Referrer = new Uri("https://music.163.com/");
        lyricReq.Headers.UserAgent.ParseAdd("DeskLattice/" + typeof(OnlineLyrics).Assembly.GetName().Version);

        using var lyricResp = await client.SendAsync(lyricReq, ct).ConfigureAwait(false);
        if (!lyricResp.IsSuccessStatusCode) return LyricMatchResult.Empty();
        var lyricBytes = await lyricResp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        using var lyricDoc = JsonDocument.Parse(lyricBytes);
        var root = lyricDoc.RootElement;

        if (root.TryGetProperty("pureMusic", out var pm) && pm.ValueKind == JsonValueKind.True)
            return LyricMatchResult.Empty("词源标记为纯音乐");

        LyricLine[] lines = [];
        bool hasWordByWord = false;
        if (preferWordByWord && root.TryGetProperty("yrc", out var yrcEl) && yrcEl.ValueKind == JsonValueKind.Object)
        {
            string rawYrc = ReadString(yrcEl, "lyric");
            if (!string.IsNullOrWhiteSpace(rawYrc) && rawYrc.Length <= MaxLrcChars)
            {
                lines = Lyrics.ParseNetEaseYrc(rawYrc);
                hasWordByWord = lines.Length > 0;
            }
        }

        if (lines.Length == 0)
        {
            string rawLrc = root.TryGetProperty("lrc", out var lrcEl) && lrcEl.ValueKind == JsonValueKind.Object
                ? ReadString(lrcEl, "lyric") : "";
            if (string.IsNullOrWhiteSpace(rawLrc) || rawLrc.Length > MaxLrcChars)
                return LyricMatchResult.Empty("暂无同步歌词");
            lines = TryParseSafe(rawLrc);
        }

        if (lines.Length == 0)
            return LyricMatchResult.Empty("暂无同步歌词");

        string rawTrans = root.TryGetProperty("tlyric", out var tEl) && tEl.ValueKind == JsonValueKind.Object
            ? ReadString(tEl, "lyric") : "";
        if (!string.IsNullOrWhiteSpace(rawTrans) && rawTrans.Length <= MaxLrcChars)
        {
            var zh = TryParseSafe(rawTrans);
            if (zh.Length > 0) lines = Lyrics.Merge(lines, zh);
        }

        return new LyricMatchResult(lines, "网易云音乐", InferDurationMs(lines, durationMs), HasWordByWord: hasWordByWord);
    }

    // --- Provider 4: Kugou Music ---

    private static async Task<LyricMatchResult> SearchKugouAsync(MediaSnapshot song, LyricSearchOptions opts, HttpClient client, CancellationToken ct)
    {
        var title = Normalize(song.Title);
        var artist = Normalize(song.Artist);
        double seconds = song.EndTime > song.StartTime ? (song.EndTime - song.StartTime).TotalSeconds : 0;
        int durQueryMs = seconds > 0 ? (int)Math.Round(seconds * 1000) : 0;
        double maxDelta = GetMaxDurationDeltaSeconds(opts.MinMatchLevel, 5.0);

        string keyword = $"{song.Title.Trim()} {Lead(song.Artist.Trim())}";
        string searchUrl = "https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword=" + Uri.EscapeDataString(keyword) +
                           (durQueryMs > 0 ? $"&duration={durQueryMs}" : "");

        using var searchReq = new HttpRequestMessage(HttpMethod.Get, searchUrl);
        searchReq.Headers.UserAgent.ParseAdd("DeskLattice/" + typeof(OnlineLyrics).Assembly.GetName().Version);

        using var searchResp = await client.SendAsync(searchReq, ct).ConfigureAwait(false);
        searchResp.EnsureSuccessStatusCode();
        var searchBytes = await searchResp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        using var searchDoc = JsonDocument.Parse(searchBytes);

        if (!searchDoc.RootElement.TryGetProperty("candidates", out var candsEl) || candsEl.ValueKind != JsonValueKind.Array)
            return LyricMatchResult.Empty();

        var ranked = new List<(string Id, string Key, int DurationMs, double Score)>();
        foreach (var item in candsEl.EnumerateArray().Take(15))
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string id = ReadString(item, "id");
            string accessKey = ReadString(item, "accesskey");
            if (id.Length == 0 || accessKey.Length == 0) continue;

            string candTitle = Normalize(ReadString(item, "song"));
            string candArtist = Normalize(ReadString(item, "singer"));
            bool exactTitle = candTitle == title;
            if (!exactTitle && BaseTitle(candTitle) != BaseTitle(title)) continue;
            if (HasUnwantedAdaptationTag(candTitle, title)) continue;

            bool exactArtist = candArtist == artist;
            bool leadArtist = Lead(candArtist) == Lead(artist);
            if (!exactArtist && !leadArtist) continue;
            if (opts.MinMatchLevel == LyricMatchLevel.Strict && (!exactTitle || !exactArtist)) continue;

            int candDurMs = item.TryGetProperty("duration", out var durEl) && durEl.ValueKind == JsonValueKind.Number &&
                            durEl.TryGetDouble(out double dMs) && double.IsFinite(dMs) && dMs > 0
                ? (int)Math.Round(dMs)
                : 0;
            double delta = 0;
            if (seconds > 0)
            {
                if (candDurMs <= 0) continue;
                delta = Math.Abs(candDurMs / 1000.0 - seconds);
                if (delta > maxDelta) continue;
            }
            else if (!exactTitle && opts.MinMatchLevel >= LyricMatchLevel.Medium)
            {
                continue;
            }

            int kgScore = item.TryGetProperty("score", out var scEl) && scEl.ValueKind == JsonValueKind.Number &&
                          scEl.TryGetInt32(out int sc) ? sc : 0;
            bool official = ReadString(item, "product_from").Contains("官方", StringComparison.Ordinal);

            double score = (exactTitle ? 5 : 0) + (exactArtist ? 6 : 3) + (official ? 2 : 0) + Math.Clamp(kgScore / 30.0, 0, 2.5) - delta;
            if (seconds <= 0 && candDurMs > 0)
                score += candDurMs >= 150_000 ? 3.5 : candDurMs >= 90_000 ? 1.5 : -4.0;
            ranked.Add((id, accessKey, candDurMs, score));
        }

        foreach (var cand in ranked.OrderByDescending(c => c.Score).Take(3))
        {
            ct.ThrowIfCancellationRequested();
            var fetched = await FetchKugouByIdAsync(cand.Id, cand.Key, cand.DurationMs, client, ct).ConfigureAwait(false);
            if (fetched.HasLyrics) return fetched;
        }

        return LyricMatchResult.Empty();
    }

    private static async Task<List<LyricCandidate>> SearchKugouCandidatesAsync(MediaSnapshot song, HttpClient client, CancellationToken ct)
    {
        string keyword = string.IsNullOrWhiteSpace(song.Artist) ? song.Title.Trim() : $"{song.Title.Trim()} {Lead(song.Artist.Trim())}";
        string searchUrl = "https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&keyword=" + Uri.EscapeDataString(keyword);
        using var req = new HttpRequestMessage(HttpMethod.Get, searchUrl);
        using var resp = await client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return [];
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        if (!doc.RootElement.TryGetProperty("candidates", out var candsEl) || candsEl.ValueKind != JsonValueKind.Array) return [];

        var list = new List<LyricCandidate>();
        foreach (var item in candsEl.EnumerateArray().Take(8))
        {
            string id = ReadString(item, "id");
            string key = ReadString(item, "accesskey");
            if (id.Length == 0 || key.Length == 0) continue;
            int durMs = item.TryGetProperty("duration", out var dEl) && dEl.TryGetInt32(out int dm) ? dm : 0;
            list.Add(new LyricCandidate(LyricsSourceCatalog.Kugou, "酷狗音乐", ReadString(item, "song"), ReadString(item, "singer"), "", durMs, true, false, false, 3.0, ProviderTrackId: id, ProviderAccessKey: key));
        }
        return list;
    }

    private static async Task<LyricMatchResult> FetchKugouByIdAsync(string id, string accessKey, int durationMs, HttpClient client, CancellationToken ct)
    {
        string dlUrl = $"https://lyrics.kugou.com/download?ver=1&client=pc&id={Uri.EscapeDataString(id)}&accesskey={Uri.EscapeDataString(accessKey)}&fmt=lrc&charset=utf8";
        using var dlReq = new HttpRequestMessage(HttpMethod.Get, dlUrl);
        dlReq.Headers.UserAgent.ParseAdd("DeskLattice/" + typeof(OnlineLyrics).Assembly.GetName().Version);

        using var dlResp = await client.SendAsync(dlReq, ct).ConfigureAwait(false);
        if (!dlResp.IsSuccessStatusCode) return LyricMatchResult.Empty();
        var dlBytes = await dlResp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        using var dlDoc = JsonDocument.Parse(dlBytes);
        string b64 = ReadString(dlDoc.RootElement, "content");
        if (b64.Length == 0 || b64.Length > MaxLrcChars * 2) return LyricMatchResult.Empty();

        byte[] decoded;
        try { decoded = Convert.FromBase64String(b64); }
        catch (FormatException) { return LyricMatchResult.Empty(); }
        if (decoded.Length > MaxLrcChars) return LyricMatchResult.Empty();

        string rawLrc = Encoding.UTF8.GetString(decoded).TrimStart('\uFEFF');
        var lines = TryParseSafe(rawLrc);
        return lines.Length > 0 ? new LyricMatchResult(lines, "酷狗音乐", InferDurationMs(lines, durationMs)) : LyricMatchResult.Empty();
    }

    // --- Provider 5: QQ Music ---

    private static async Task<JsonElement> QueryQqAsync(HttpClient client, string module, string method, object param, CancellationToken ct)
    {
        var data = JsonSerializer.Serialize(new { comm = new { ct = 24, cv = 0 }, req = new { module, method, param } });
        var url = "https://u.y.qq.com/cgi-bin/musicu.fcg?data=" + Uri.EscapeDataString(data);
        using var doc = JsonDocument.Parse(await client.GetByteArrayAsync(url, ct).ConfigureAwait(false));
        var req = doc.RootElement.GetProperty("req");
        return req.GetProperty("code").GetInt32() == 0 ? req.GetProperty("data").Clone() : default;
    }

    private static LyricLine[] DecodeQqLrc(string raw)
    {
        if (raw.Length == 0 || raw.Length > MaxLrcChars * 2) return [];
        try
        {
            var text = raw.TrimStart().StartsWith('[') ? raw : Encoding.UTF8.GetString(Convert.FromBase64String(raw));
            return text.Length <= MaxLrcChars ? TryParseSafe(WebUtility.HtmlDecode(text)) : [];
        }
        catch (FormatException) { return []; }
    }

    private static async Task<LyricMatchResult> SearchQqAsync(MediaSnapshot song, LyricSearchOptions opts, HttpClient client, CancellationToken ct)
    {
        var artist = Lead(Normalize(song.Artist));
        if (artist.Length == 0) return LyricMatchResult.Empty();
        var result = await QueryQqAsync(client, "music.search.SearchCgiService", "DoSearchForQQMusicDesktop",
            new { search_type = 0, query = song.Title.Trim() + " " + Lead(song.Artist), page_num = 1, num_per_page = 10 }, ct).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Object) return LyricMatchResult.Empty();
        var title = Normalize(song.Title);
        double seconds = (song.EndTime - song.StartTime).TotalSeconds;
        double maxDelta = GetMaxDurationDeltaSeconds(opts.MinMatchLevel, 3.0);
        var matches = new List<(long Id, int Duration, double Delta)>();
        foreach (var row in result.GetProperty("body").GetProperty("song").GetProperty("list").EnumerateArray().Take(10))
        {
            var name = Normalize(ReadString(row, "name"));
            if (BaseTitle(name) != BaseTitle(title) || HasUnwantedAdaptationTag(name, title) ||
                HasUnwantedAdaptationTag(Normalize(ReadString(row, "title")), title) ||
                !row.GetProperty("singer").EnumerateArray().Any(a => Normalize(ReadString(a, "name")) == artist)) continue;
            var duration = row.GetProperty("interval").GetInt32();
            var id = row.GetProperty("id").GetInt64();
            double delta = seconds > 0 ? Math.Abs(duration - seconds) : 0;
            if (duration is > 0 and < 86400 && id > 0 && delta <= maxDelta) matches.Add((id, duration, delta));
        }
        foreach (var candidate in matches.OrderBy(m => m.Delta).Take(3))
        {
            var fetched = await FetchQqByIdAsync(candidate.Id, candidate.Duration * 1000, client, ct).ConfigureAwait(false);
            if (fetched.HasLyrics) return fetched;
        }
        return LyricMatchResult.Empty();
    }

    private static async Task<List<LyricCandidate>> SearchQqCandidatesAsync(MediaSnapshot song, HttpClient client, CancellationToken ct)
    {
        string q = string.IsNullOrWhiteSpace(song.Artist) ? song.Title.Trim() : $"{song.Title.Trim()} {Lead(song.Artist.Trim())}";
        var result = await QueryQqAsync(client, "music.search.SearchCgiService", "DoSearchForQQMusicDesktop",
            new { search_type = 0, query = q, page_num = 1, num_per_page = 8 }, ct).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Object) return [];
        var list = new List<LyricCandidate>();
        foreach (var row in result.GetProperty("body").GetProperty("song").GetProperty("list").EnumerateArray().Take(8))
        {
            long id = row.TryGetProperty("id", out var idEl) && idEl.TryGetInt64(out long v) ? v : 0;
            if (id <= 0) continue;
            string name = ReadString(row, "name");
            string arts = row.TryGetProperty("singer", out var sEl) && sEl.ValueKind == JsonValueKind.Array
                ? string.Join(", ", sEl.EnumerateArray().Select(a => ReadString(a, "name")).Where(n => n.Length > 0))
                : "";
            string alb = row.TryGetProperty("album", out var aEl) && aEl.ValueKind == JsonValueKind.Object ? ReadString(aEl, "name") : "";
            int durMs = row.TryGetProperty("interval", out var iv) && iv.TryGetInt32(out int s) ? s * 1000 : 0;
            list.Add(new LyricCandidate(LyricsSourceCatalog.Qq, "QQ 音乐", name, arts, alb, durMs, true, false, true, 3.8, ProviderTrackId: id.ToString()));
        }
        return list;
    }

    private static async Task<LyricMatchResult> FetchQqByIdAsync(long songId, int durationMs, HttpClient client, CancellationToken ct)
    {
        var data = await QueryQqAsync(client, "music.musichallSong.PlayLyricInfo", "GetPlayLyricInfo",
            new { songID = songId, trans = 1, qrc = 0, roma = 0, crypt = 0 }, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Object || data.GetProperty("songID").GetInt64() != songId) return LyricMatchResult.Empty();
        var lines = DecodeQqLrc(ReadString(data, "lyric"));
        if (lines.Length == 0) return LyricMatchResult.Empty();
        var zh = DecodeQqLrc(ReadString(data, "trans"));
        return new(zh.Length > 0 ? Lyrics.Merge(lines, zh) : lines, "QQ 音乐", InferDurationMs(lines, durationMs));
    }

    // --- User-Authorized Custom Provider ---

    private static async Task<LyricMatchResult> SearchCustomProviderAsync(
        MediaSnapshot song, CustomLyricsProviderConfig cfg, LyricSearchOptions opts, HttpClient client, CancellationToken ct)
    {
        if (!IsValidCustomProvider(cfg)) return LyricMatchResult.Empty();
        int durSec = song.EndTime > song.StartTime ? (int)Math.Round((song.EndTime - song.StartTime).TotalSeconds) : 0;
        string url = cfg.SearchUrl
            .Replace("{title}", Uri.EscapeDataString(song.Title.Trim()), StringComparison.OrdinalIgnoreCase)
            .Replace("{artist}", Uri.EscapeDataString(song.Artist.Trim()), StringComparison.OrdinalIgnoreCase)
            .Replace("{album}", Uri.EscapeDataString(song.AlbumTitle.Trim()), StringComparison.OrdinalIgnoreCase)
            .Replace("{duration}", durSec > 0 ? durSec.ToString() : "", StringComparison.OrdinalIgnoreCase);

        string reason = "未匹配";
        var found = await FetchLrclibAsync(song, url, opts, client, ct, r => reason = r, cfg.Name, cfg.AuthHeader, cfg.AuthValue)
            .ConfigureAwait(false);
        return found.HasLyrics ? found : LyricMatchResult.Empty(reason);
    }

    // --- Persistent Disk + Memory Cache Helpers ---

    private static string BuildProviderFingerprint(LyricSearchOptions opts, bool hasCustom)
    {
        var sb = new StringBuilder(32);
        if (opts.UseLrclib) sb.Append('L');
        if (opts.Musixmatch) sb.Append('M');
        if (opts.NetEase) sb.Append('N');
        if (opts.Kugou) sb.Append('K');
        if (opts.UseQq) sb.Append('Q');
        sb.Append(':').Append(opts.AutoOrder ? 'A' : 'U');
        sb.Append(':').Append((int)opts.MinMatchLevel);
        sb.Append(opts.PreferWordByWord ? 'W' : '-');
        sb.Append(opts.PreferSynced ? 'S' : '-');
        sb.Append(opts.PreferBilingual ? 'B' : '-');
        if (!opts.AutoOrder && opts.SourceOrder is { Count: > 0 })
            sb.Append(':').Append(string.Join(",", opts.SourceOrder));
        if (opts.FirstSource.Length > 0) sb.Append(':').Append(opts.FirstSource);
        if (hasCustom && opts.CustomProvider is not null)
        {
            var h = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(opts.CustomProvider.SearchUrl)))[..8];
            sb.Append('C').Append(h);
        }
        return sb.ToString();
    }

    private static string ComputeDiskKey(string normTitle, string normArtist, string fingerprint) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{normArtist}\n{normTitle}\n{fingerprint}")));

    private static bool IsDurationCompatible(int cachedDurationMs, double expectedSeconds) =>
        expectedSeconds <= 0 || cachedDurationMs <= 0 || Math.Abs(cachedDurationMs / 1000.0 - expectedSeconds) <= 6.0;

    private static bool TryGetMemoryHit(string memKey, double expectedSeconds, out LyricMatchResult result)
    {
        lock (CacheLock)
        {
            if (MemoryPositive.TryGetValue(memKey, out var entry) &&
                IsDurationCompatible(entry.Result.DurationMs, expectedSeconds))
            {
                result = entry.Result with { FromCache = true };
                return true;
            }
        }
        result = LyricMatchResult.Empty();
        return false;
    }

    private static bool TryGetMemoryNegative(string memKey, out string reason)
    {
        lock (CacheLock)
        {
            if (MemoryNegative.TryGetValue(memKey, out var entry))
            {
                if (DateTime.UtcNow <= entry.ExpiresUtc)
                {
                    reason = entry.Reason;
                    return true;
                }
                MemoryNegative.Remove(memKey);
            }
        }
        reason = "";
        return false;
    }

    private static void StoreMemoryHit(string memKey, LyricMatchResult result)
    {
        lock (CacheLock)
        {
            MemoryNegative.Remove(memKey);
            if (MemoryPositive.Count >= MaxMemoryPositiveEntries && !MemoryPositive.ContainsKey(memKey))
            {
                string oldest = MemoryPositive.OrderBy(kv => kv.Value.StoredUtc).First().Key;
                MemoryPositive.Remove(oldest);
            }
            MemoryPositive[memKey] = (result with { FromCache = false }, DateTime.UtcNow);
        }
    }

    private static void StoreMemoryNegative(string memKey, string reason)
    {
        lock (CacheLock)
        {
            if (MemoryNegative.Count >= MaxMemoryNegativeEntries && !MemoryNegative.ContainsKey(memKey))
            {
                string oldest = MemoryNegative.OrderBy(kv => kv.Value.ExpiresUtc).First().Key;
                MemoryNegative.Remove(oldest);
            }
            MemoryNegative[memKey] = (reason, DateTime.UtcNow.Add(NegativeCacheTtl));
        }
    }

    private static void InvalidateTrackCache(string normTitle, string normArtist, string fingerprint, string diskKey, string? cacheDir)
    {
        string prefix = $"{normTitle}|{normArtist}|";
        string suffix = $"|{fingerprint}";
        lock (CacheLock)
        {
            foreach (string k in MemoryPositive.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.EndsWith(suffix, StringComparison.Ordinal)).ToArray())
                MemoryPositive.Remove(k);
            foreach (string k in MemoryNegative.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && k.EndsWith(suffix, StringComparison.Ordinal)).ToArray())
                MemoryNegative.Remove(k);
        }
        if (cacheDir is not null)
        {
            try
            {
                string file = Path.Combine(cacheDir, diskKey + ".json");
                if (File.Exists(file)) File.Delete(file);
            }
            catch { }
        }
    }

    private static bool TryReadDiskCache(string cacheDir, string diskKey, double expectedSeconds, out LyricMatchResult result)
    {
        result = LyricMatchResult.Empty();
        try
        {
            string file = Path.Combine(cacheDir, diskKey + ".json");
            if (!File.Exists(file)) return false;
            var fi = new FileInfo(file);
            if (fi.Length == 0 || fi.Length > MaxDiskCacheBytes) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (root.TryGetProperty("cachedAtUtc", out var tsEl) && tsEl.ValueKind == JsonValueKind.String &&
                DateTime.TryParse(tsEl.GetString(), out var cachedAt) &&
                DateTime.UtcNow - cachedAt.ToUniversalTime() > DiskCacheTtl)
            {
                try { File.Delete(file); } catch { }
                return false;
            }

            string source = ReadString(root, "source");
            int durationMs = root.TryGetProperty("durationMs", out var dEl) && dEl.TryGetInt32(out int dm) ? dm : 0;
            if (!IsDurationCompatible(durationMs, expectedSeconds)) return false;

            if (!root.TryGetProperty("lines", out var linesEl) || linesEl.ValueKind != JsonValueKind.Array)
                return false;

            var list = new List<LyricLine>();
            foreach (var row in linesEl.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) continue;
                int ms = row.TryGetProperty("ms", out var mEl) && mEl.TryGetInt32(out int mv) ? mv : 0;
                string text = ReadString(row, "text");
                string zh = ReadString(row, "chinese");
                list.Add(new LyricLine(ms, text, zh));
            }
            if (!list.Any(l => l.Text.Length > 0)) return false;

            result = new LyricMatchResult(list.ToArray(), string.IsNullOrWhiteSpace(source) ? "缓存" : source, durationMs, FromCache: true);
            return true;
        }
        catch { return false; }
    }

    private static void WriteDiskCache(string cacheDir, string diskKey, LyricMatchResult match)
    {
        try
        {
            Directory.CreateDirectory(cacheDir);
            string file = Path.Combine(cacheDir, diskKey + ".json");
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var payload = new
            {
                source = match.Source,
                durationMs = match.DurationMs,
                cachedAtUtc = DateTime.UtcNow.ToString("O"),
                lines = match.Lines.Select(l => new { ms = l.Ms, text = l.Text, chinese = l.Chinese })
            };
            File.WriteAllText(temp, JsonSerializer.Serialize(payload), new UTF8Encoding(false));
            File.Move(temp, file, true);
            PruneDiskCache(cacheDir);
        }
        catch { }
    }

    private static void PruneDiskCache(string cacheDir)
    {
        try
        {
            var files = new DirectoryInfo(cacheDir).GetFiles("*.json");
            if (files.Length <= MaxDiskCacheFiles) return;
            foreach (var old in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - (MaxDiskCacheFiles - 20)))
            {
                try { old.Delete(); } catch { }
            }
        }
        catch { }
    }

    // --- Normalization & Parsing Helpers ---

    internal static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string simplified = ToSimplifiedChinese(text);
        return string.Join(" ", simplified.Normalize(NormalizationForm.FormKC)
            .Replace('’', '\'').Replace('‘', '\'').Replace('–', '-').Replace('—', '-')
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
    }

    internal static string Lead(string artist) =>
        artist.Split([", ", "; ", " & ", " / ", "/", "、", ",", " FEAT. ", " FT. "], 2, StringSplitOptions.None)[0].Trim();

    internal static string BaseTitle(string title)
    {
        foreach (var tag in new[] { " (FEAT. ", " (FT. ", " [FEAT. ", " (FEATURING ", " - FEAT. " })
        {
            int i = title.IndexOf(tag, StringComparison.Ordinal);
            if (i > 0) return title[..i].TrimEnd();
        }
        return title;
    }

    private static bool HasUnwantedAdaptationTag(string candidateTitle, string queryTitle)
    {
        string[] tags = ["(LIVE", "(REMIX", "(COVER", "(DJ", "(钢琴", "(吉他", "(伴奏", "(翻自", "(治愈版", "(纯音乐", "(PIANO", "(INSTRUMENTAL"];
        foreach (string tag in tags)
        {
            if (candidateTitle.Contains(tag, StringComparison.Ordinal) &&
                !queryTitle.Contains(tag, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static LyricLine[] TryParseSafe(string raw)
    {
        try
        {
            var parsed = Lyrics.Parse(raw);
            return parsed.Any(l => l.Text.Length > 0) ? parsed : [];
        }
        catch (InvalidDataException) { return []; }
        catch (FormatException) { return []; }
    }

    private static int InferDurationMs(LyricLine[] lines, int providerDurationMs)
    {
        if (providerDurationMs > 0) return providerDurationMs;
        if (lines.Length == 0) return 0;
        int lastMs = lines[^1].Ms;
        return lastMs > 0 ? lastMs + 10_000 : 0;
    }

    private static bool IsTransientError(Exception ex) =>
        ex is OperationCanceledException or JsonException ||
        (ex is HttpRequestException http && (http.StatusCode is null or HttpStatusCode.RequestTimeout || (int)http.StatusCode >= 500));

    private static string ReadString(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private const uint LcmapSimplifiedChinese = 0x02000000;

    internal static string ToSimplifiedChinese(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        bool hasCjk = false;
        foreach (char c in input)
        {
            if (c >= '\u3400' && c <= '\u9FFF') { hasCjk = true; break; }
        }
        if (!hasCjk) return input;
        try
        {
            int len = LCMapStringEx("zh-CN", LcmapSimplifiedChinese, input, input.Length, null, 0, 0, 0, 0);
            if (len <= 0) return input;
            var buf = new char[len];
            int written = LCMapStringEx("zh-CN", LcmapSimplifiedChinese, input, input.Length, buf, buf.Length, 0, 0, 0);
            return written > 0 ? new string(buf, 0, written) : input;
        }
        catch { return input; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int LCMapStringEx(
        string lpLocaleName, uint dwMapFlags,
        string lpSrcStr, int cchSrc,
        [Out] char[]? lpDestStr, int cchDest,
        nint lpVersionInformation, nint lpReserved, nint sortHandle);
}