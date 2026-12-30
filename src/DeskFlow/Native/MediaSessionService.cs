using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskFlow.Native;

internal enum MediaPlaybackState
{
    Closed = 0,
    Opened = 1,
    Changing = 2,
    Stopped = 3,
    Playing = 4,
    Paused = 5
}

internal enum MediaRepeatMode
{
    None = 0,
    Track = 1,
    List = 2
}

internal enum MediaCommandStatus
{
    Succeeded = 0,
    Rejected = 1,
    TimedOutOrUnknown = 2,
    StaleCancelled = 3
}

internal readonly record struct MediaPlaybackCapabilities(
    bool CanPlay,
    bool CanPause,
    bool CanTogglePlayPause,
    bool CanPrevious,
    bool CanNext,
    bool CanSeek,
    bool CanShuffle,
    bool CanRepeat)
{
    internal static readonly MediaPlaybackCapabilities Basic =
        new(true, true, true, true, true, false, false, false);
    internal static readonly MediaPlaybackCapabilities ReadOnly =
        new(false, false, false, false, false, false, false, false);
}

internal sealed record MediaSessionDescriptor(
    string SessionKey,
    string SourceAppId,
    string SourceDisplayName,
    MediaPlaybackState PlaybackState,
    bool IsActive);

internal sealed record MediaSnapshot(
    bool HasSession,
    string SourceAppId,
    string SourceDisplayName,
    string Title,
    string Artist,
    string AlbumTitle,
    MediaPlaybackState PlaybackState,
    TimeSpan StartTime,
    TimeSpan EndTime,
    TimeSpan Position,
    DateTime LastUpdatedUtc,
    BitmapSource? AlbumArt,
    Color DominantTint,
    long SessionGeneration = 0,
    string ActiveSessionKey = "",
    TimeSpan MinSeekTime = default,
    TimeSpan MaxSeekTime = default,
    bool? IsShuffleActive = null,
    MediaRepeatMode? RepeatMode = null,
    MediaPlaybackCapabilities? Capabilities = null,
    IReadOnlyList<MediaSessionDescriptor>? AvailableSessions = null,
    string? PinnedSessionKey = null)
{
    internal static readonly Color DefaultTint = Color.FromRgb(28, 30, 36);
    internal static readonly IReadOnlyList<MediaSessionDescriptor> NoSessions = Array.Empty<MediaSessionDescriptor>();

    internal MediaPlaybackCapabilities EffectiveCapabilities => Capabilities ?? MediaPlaybackCapabilities.Basic;
    internal IReadOnlyList<MediaSessionDescriptor> Sessions => AvailableSessions ?? NoSessions;

    internal static MediaSnapshot Empty => new(
        false, "", "", "", "", "",
        MediaPlaybackState.Closed,
        TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero,
        DateTime.UtcNow, null, DefaultTint,
        SessionGeneration: 0,
        ActiveSessionKey: "",
        MinSeekTime: TimeSpan.Zero,
        MaxSeekTime: TimeSpan.Zero,
        IsShuffleActive: null,
        RepeatMode: null,
        Capabilities: MediaPlaybackCapabilities.Basic,
        AvailableSessions: NoSessions,
        PinnedSessionKey: null);

    // P0-3: TrackKey includes ActiveSessionKey so identical tracks across distinct sessions never collide!
    internal string TrackKey => $"{ActiveSessionKey}|{SourceAppId}|{Title}|{Artist}|{AlbumTitle}";

    internal TimeSpan EffectiveMinSeek =>
        MaxSeekTime > MinSeekTime ? TimeSpan.FromTicks(Math.Max(StartTime.Ticks, MinSeekTime.Ticks)) : StartTime;

    internal TimeSpan EffectiveMaxSeek =>
        MaxSeekTime > MinSeekTime ? TimeSpan.FromTicks(Math.Min(EndTime.Ticks, MaxSeekTime.Ticks)) : EndTime;

    internal TimeSpan EstimatePosition(DateTime utcNow)
    {
        if (EndTime <= StartTime) return TimeSpan.Zero;
        var pos = Position;
        if (PlaybackState == MediaPlaybackState.Playing && LastUpdatedUtc != default)
        {
            var elapsed = utcNow - LastUpdatedUtc;
            if (elapsed > TimeSpan.Zero && elapsed < TimeSpan.FromHours(6))
                pos += elapsed;
        }
        if (pos < StartTime) return StartTime;
        if (pos > EndTime) return EndTime;
        return pos;
    }
}

internal sealed record RawMediaMetadata(
    string SourceAppId,
    string Title,
    string Artist,
    string AlbumTitle,
    MediaPlaybackState PlaybackState,
    TimeSpan StartTime,
    TimeSpan EndTime,
    TimeSpan Position,
    DateTime LastUpdatedUtc,
    Func<CancellationToken, Task<byte[]?>>? LoadThumbnailAsync,
    bool HasActiveSession = true,
    long SessionGeneration = 0,
    string ActiveSessionKey = "",
    TimeSpan MinSeekTime = default,
    TimeSpan MaxSeekTime = default,
    bool? IsShuffleActive = null,
    MediaRepeatMode? RepeatMode = null,
    MediaPlaybackCapabilities? Capabilities = null,
    IReadOnlyList<MediaSessionDescriptor>? AvailableSessions = null,
    string? PinnedSessionKey = null);

internal interface IMediaSessionBackend : IDisposable
{
    event Action<RawMediaMetadata?>? SessionUpdated;
    Task<bool> InitializeAsync(CancellationToken ct);
    Task<MediaCommandStatus> TryPlayAsync(long expectedSessionGen, CancellationToken ct);
    Task<MediaCommandStatus> TryPauseAsync(long expectedSessionGen, CancellationToken ct);
    Task<MediaCommandStatus> TryTogglePlayPauseAsync(long expectedSessionGen, CancellationToken ct);
    Task<MediaCommandStatus> TrySkipPreviousAsync(long expectedSessionGen, CancellationToken ct);
    Task<MediaCommandStatus> TrySkipNextAsync(long expectedSessionGen, CancellationToken ct);
    Task<MediaCommandStatus> TrySeekAsync(long expectedSessionGen, string expectedTrackKey, TimeSpan position, CancellationToken ct);
    Task<MediaCommandStatus> TrySetShuffleAsync(long expectedSessionGen, bool enabled, CancellationToken ct);
    Task<MediaCommandStatus> TrySetRepeatModeAsync(long expectedSessionGen, MediaRepeatMode mode, CancellationToken ct);
    Task<bool> SelectSessionAsync(string? sessionKey, CancellationToken ct);
    Task RefreshSessionAsync(long expectedSessionGen, CancellationToken ct);
}

/// <summary>
/// Manages system media sessions with:
/// - P1-7 version gating & bounded decoded album-art LRU cache (DecodePixelWidth=160, max 16);
/// - P0-2 stable COM-identity session keys + expected sessionGeneration & trackKey validation on commands;
/// - P0-3 full dynamic state update on same-track fast path + idle available-sessions visibility;
/// - P1-5 tri-state command status with safe Play/Pause fallback (only on explicit Rejected; timeout reconciles state).
/// </summary>
internal sealed class MediaSessionService : IDisposable
{
    internal const int MaxArtCacheEntries = 16;
    internal const int MaxArtDecodeWidth = 160;

    private readonly IMediaSessionBackend backend;
    private readonly object sync = new();
    private readonly LinkedList<string> artLru = new();
    private readonly Dictionary<string, (BitmapSource Art, Color Tint)> artCache = new(StringComparer.Ordinal);

    private long version;
    private CancellationTokenSource? artCts;
    private MediaSnapshot current = MediaSnapshot.Empty;
    private bool started;
    private bool disposed;

    internal event Action<MediaSnapshot>? SnapshotChanged;
    internal MediaSnapshot Current { get { lock (sync) return current; } }

    internal MediaSessionService(IMediaSessionBackend? customBackend = null)
    {
        backend = customBackend ?? new WinRtGsmtcBackend();
        backend.SessionUpdated += OnBackendSessionUpdated;
    }

    internal Task<bool> StartAsync(CancellationToken ct = default)
    {
        lock (sync)
        {
            if (disposed || started) return Task.FromResult(false);
            started = true;
        }
        return backend.InitializeAsync(ct);
    }

    /// <summary>
    /// P1-5: Uses explicit Play/Pause capability first, falling back to TogglePlayPause ONLY on explicit Rejected.
    /// On TimedOutOrUnknown, never blindly retries; triggers a state refresh instead to prevent double-toggles.
    /// </summary>
    internal async Task<MediaCommandStatus> TogglePlayPauseAsync()
    {
        if (disposed) return MediaCommandStatus.StaleCancelled;
        var snap = Current;
        long gen = snap.SessionGeneration;
        var caps = snap.EffectiveCapabilities;
        if (!caps.CanPlay && !caps.CanPause && !caps.CanTogglePlayPause)
            return MediaCommandStatus.Rejected;
        bool isPlaying = snap.PlaybackState == MediaPlaybackState.Playing;

        MediaCommandStatus primary;
        bool triedDirect;
        if (isPlaying)
        {
            if (caps.CanPause)
            {
                triedDirect = true;
                primary = await backend.TryPauseAsync(gen, CancellationToken.None);
            }
            else
            {
                triedDirect = false;
                primary = await backend.TryTogglePlayPauseAsync(gen, CancellationToken.None);
            }
        }
        else
        {
            if (caps.CanPlay)
            {
                triedDirect = true;
                primary = await backend.TryPlayAsync(gen, CancellationToken.None);
            }
            else
            {
                triedDirect = false;
                primary = await backend.TryTogglePlayPauseAsync(gen, CancellationToken.None);
            }
        }

        if (primary == MediaCommandStatus.Succeeded || primary == MediaCommandStatus.StaleCancelled)
            return primary;

        if (primary == MediaCommandStatus.TimedOutOrUnknown)
        {
            await backend.RefreshSessionAsync(gen, CancellationToken.None);
            return MediaCommandStatus.TimedOutOrUnknown;
        }

        // Primary explicitly Rejected: fall back once ONLY if the alternate capability is supported
        if (triedDirect && caps.CanTogglePlayPause)
        {
            var fb = await backend.TryTogglePlayPauseAsync(gen, CancellationToken.None);
            if (fb == MediaCommandStatus.TimedOutOrUnknown)
                await backend.RefreshSessionAsync(gen, CancellationToken.None);
            return fb;
        }

        if (!triedDirect)
        {
            if (isPlaying && caps.CanPause)
            {
                var fb = await backend.TryPauseAsync(gen, CancellationToken.None);
                if (fb == MediaCommandStatus.TimedOutOrUnknown)
                    await backend.RefreshSessionAsync(gen, CancellationToken.None);
                return fb;
            }
            if (!isPlaying && caps.CanPlay)
            {
                var fb = await backend.TryPlayAsync(gen, CancellationToken.None);
                if (fb == MediaCommandStatus.TimedOutOrUnknown)
                    await backend.RefreshSessionAsync(gen, CancellationToken.None);
                return fb;
            }
        }

        return MediaCommandStatus.Rejected;
    }

    internal Task<MediaCommandStatus> SkipPreviousAsync()
    {
        if (disposed) return Task.FromResult(MediaCommandStatus.StaleCancelled);
        var snap = Current;
        if (!snap.EffectiveCapabilities.CanPrevious)
            return Task.FromResult(MediaCommandStatus.Rejected);
        return backend.TrySkipPreviousAsync(snap.SessionGeneration, CancellationToken.None);
    }

    internal Task<MediaCommandStatus> SkipNextAsync()
    {
        if (disposed) return Task.FromResult(MediaCommandStatus.StaleCancelled);
        var snap = Current;
        if (!snap.EffectiveCapabilities.CanNext)
            return Task.FromResult(MediaCommandStatus.Rejected);
        return backend.TrySkipNextAsync(snap.SessionGeneration, CancellationToken.None);
    }

    internal Task<MediaCommandStatus> SeekAsync(long expectedSessionGen, string expectedTrackKey, TimeSpan position)
    {
        if (disposed) return Task.FromResult(MediaCommandStatus.StaleCancelled);
        var snap = Current;
        if (!snap.HasSession || snap.SessionGeneration != expectedSessionGen ||
            !string.Equals(snap.TrackKey, expectedTrackKey, StringComparison.Ordinal) ||
            !snap.EffectiveCapabilities.CanSeek)
        {
            return Task.FromResult(MediaCommandStatus.StaleCancelled);
        }

        long clampedTicks = Math.Clamp(position.Ticks, snap.EffectiveMinSeek.Ticks, Math.Max(snap.EffectiveMinSeek.Ticks, snap.EffectiveMaxSeek.Ticks));
        return backend.TrySeekAsync(expectedSessionGen, expectedTrackKey, TimeSpan.FromTicks(clampedTicks), CancellationToken.None);
    }

    internal Task<MediaCommandStatus> ToggleShuffleAsync()
    {
        if (disposed) return Task.FromResult(MediaCommandStatus.StaleCancelled);
        var snap = Current;
        if (!snap.HasSession || !snap.EffectiveCapabilities.CanShuffle)
            return Task.FromResult(MediaCommandStatus.Rejected);
        bool next = !(snap.IsShuffleActive ?? false);
        return backend.TrySetShuffleAsync(snap.SessionGeneration, next, CancellationToken.None);
    }

    internal Task<MediaCommandStatus> CycleRepeatModeAsync()
    {
        if (disposed) return Task.FromResult(MediaCommandStatus.StaleCancelled);
        var snap = Current;
        if (!snap.HasSession || !snap.EffectiveCapabilities.CanRepeat)
            return Task.FromResult(MediaCommandStatus.Rejected);
        var next = NextRepeatMode(snap.RepeatMode ?? MediaRepeatMode.None);
        return backend.TrySetRepeatModeAsync(snap.SessionGeneration, next, CancellationToken.None);
    }

    internal Task<MediaCommandStatus> SetRepeatModeAsync(MediaRepeatMode mode)
    {
        if (disposed) return Task.FromResult(MediaCommandStatus.StaleCancelled);
        var snap = Current;
        if (!snap.HasSession || !snap.EffectiveCapabilities.CanRepeat)
            return Task.FromResult(MediaCommandStatus.Rejected);
        return backend.TrySetRepeatModeAsync(snap.SessionGeneration, mode, CancellationToken.None);
    }

    internal static MediaRepeatMode NextRepeatMode(MediaRepeatMode currentMode) => currentMode switch
    {
        MediaRepeatMode.None => MediaRepeatMode.List,
        MediaRepeatMode.List => MediaRepeatMode.Track,
        _ => MediaRepeatMode.None
    };

    internal Task<bool> SelectSessionAsync(string? sessionKey) =>
        disposed ? Task.FromResult(false) : backend.SelectSessionAsync(sessionKey, CancellationToken.None);

    private void OnBackendSessionUpdated(RawMediaMetadata? raw)
    {
        long myVersion;
        CancellationToken artToken;
        string? trackKey = null;
        (BitmapSource Art, Color Tint)? cachedArt = null;
        MediaSnapshot immediate;

        lock (sync)
        {
            if (disposed) return;

            var sessions = raw?.AvailableSessions ?? MediaSnapshot.NoSessions;
            if (raw is null || !raw.HasActiveSession || raw.PlaybackState == MediaPlaybackState.Closed)
            {
                myVersion = Interlocked.Increment(ref version);
                CancelArtLocked();
                // P0-3: Keep AvailableSessions even when no active session is playing so idle UI can pick a paused player!
                current = MediaSnapshot.Empty with
                {
                    SessionGeneration = raw?.SessionGeneration ?? current.SessionGeneration,
                    AvailableSessions = sessions,
                    PinnedSessionKey = raw?.PinnedSessionKey
                };
                immediate = current;
                SnapshotChanged?.Invoke(immediate);
                return;
            }

            string sourceDisplay = FriendlySourceName(raw.SourceAppId);
            string title = string.IsNullOrWhiteSpace(raw.Title) ? DeskFlow.Services.I18n.T("media.unknown_track") : raw.Title.Trim();
            string artist = raw.Artist?.Trim() ?? "";
            string album = raw.AlbumTitle?.Trim() ?? "";
            string sessionKey = raw.ActiveSessionKey ?? "";
            trackKey = $"{sessionKey}|{raw.SourceAppId}|{title}|{artist}|{album}";
            bool sameTrack = current.HasSession && string.Equals(current.TrackKey, trackKey, StringComparison.Ordinal);

            if (sameTrack && (current.AlbumArt is not null || artCts is not null))
            {
                // P0-3: Reuse decoded/in-flight artwork ONLY; update EVERY dynamic media field!
                current = current with
                {
                    SessionGeneration = raw.SessionGeneration,
                    ActiveSessionKey = sessionKey,
                    SourceDisplayName = sourceDisplay,
                    PlaybackState = raw.PlaybackState,
                    StartTime = raw.StartTime,
                    EndTime = raw.EndTime,
                    MinSeekTime = raw.MinSeekTime,
                    MaxSeekTime = raw.MaxSeekTime,
                    Position = raw.Position,
                    LastUpdatedUtc = raw.LastUpdatedUtc,
                    IsShuffleActive = raw.IsShuffleActive,
                    RepeatMode = raw.RepeatMode,
                    Capabilities = raw.Capabilities ?? MediaPlaybackCapabilities.Basic,
                    AvailableSessions = sessions,
                    PinnedSessionKey = raw.PinnedSessionKey
                };
                immediate = current;
                SnapshotChanged?.Invoke(immediate);
                return;
            }

            // New session or new track: advance version & cancel any stale cover fetch (P1-7)
            myVersion = Interlocked.Increment(ref version);
            CancelArtLocked();

            string artCacheKey = $"{raw.SourceAppId}|{title}|{artist}|{album}";
            if (TryGetCachedArtLocked(artCacheKey, out var hit))
                cachedArt = hit;

            current = new MediaSnapshot(
                HasSession: true,
                SourceAppId: raw.SourceAppId,
                SourceDisplayName: sourceDisplay,
                Title: title,
                Artist: artist,
                AlbumTitle: album,
                PlaybackState: raw.PlaybackState,
                StartTime: raw.StartTime,
                EndTime: raw.EndTime,
                Position: raw.Position,
                LastUpdatedUtc: raw.LastUpdatedUtc,
                AlbumArt: cachedArt?.Art,
                DominantTint: cachedArt?.Tint ?? MediaSnapshot.DefaultTint,
                SessionGeneration: raw.SessionGeneration,
                ActiveSessionKey: sessionKey,
                MinSeekTime: raw.MinSeekTime,
                MaxSeekTime: raw.MaxSeekTime,
                IsShuffleActive: raw.IsShuffleActive,
                RepeatMode: raw.RepeatMode,
                Capabilities: raw.Capabilities ?? MediaPlaybackCapabilities.Basic,
                AvailableSessions: sessions,
                PinnedSessionKey: raw.PinnedSessionKey);
            immediate = current;

            if (cachedArt is not null || raw.LoadThumbnailAsync is null)
            {
                SnapshotChanged?.Invoke(immediate);
                return;
            }

            artCts = new CancellationTokenSource();
            artToken = artCts.Token;
            trackKey = artCacheKey;
        }

        SnapshotChanged?.Invoke(immediate);

        Task<byte[]?> pending;
        try { pending = raw.LoadThumbnailAsync(artToken); }
        catch
        {
            lock (sync) if (version == myVersion) CancelArtLocked();
            return;
        }
        string capturedKey = trackKey!;
        _ = Task.Run(async () =>
        {
            try
            {
                var bytes = await pending;
                if (artToken.IsCancellationRequested || Volatile.Read(ref version) != myVersion) return;
                if (bytes is null || bytes.Length == 0) return;

                var bmp = DecodeThumbnail(bytes, MaxArtDecodeWidth);
                if (bmp is null || artToken.IsCancellationRequested || Volatile.Read(ref version) != myVersion) return;

                var tint = ExtractDominantTint(bmp);
                MediaSnapshot? updated = null;
                lock (sync)
                {
                    if (disposed || Volatile.Read(ref version) != myVersion) return;
                    StoreCachedArtLocked(capturedKey, bmp, tint);
                    current = current with { AlbumArt = bmp, DominantTint = tint };
                    updated = current;
                }
                if (updated is not null) SnapshotChanged?.Invoke(updated);
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                lock (sync)
                {
                    if (version == myVersion)
                    {
                        artCts?.Dispose();
                        artCts = null;
                    }
                }
            }
        }, CancellationToken.None);
    }

    internal int CachedArtCount { get { lock (sync) return artCache.Count; } }

    private bool TryGetCachedArtLocked(string key, out (BitmapSource Art, Color Tint) entry)
    {
        if (artCache.TryGetValue(key, out entry))
        {
            artLru.Remove(key);
            artLru.AddFirst(key);
            return true;
        }
        return false;
    }

    private void StoreCachedArtLocked(string key, BitmapSource art, Color tint)
    {
        if (artCache.ContainsKey(key))
        {
            artCache[key] = (art, tint);
            artLru.Remove(key);
            artLru.AddFirst(key);
            return;
        }
        artCache[key] = (art, tint);
        artLru.AddFirst(key);
        while (artCache.Count > MaxArtCacheEntries && artLru.Last is { } oldest)
        {
            artCache.Remove(oldest.Value);
            artLru.RemoveLast();
        }
    }

    private void CancelArtLocked()
    {
        try { artCts?.Cancel(); } catch { }
        try { artCts?.Dispose(); } catch { }
        artCts = null;
    }

    internal static BitmapSource? DecodeThumbnail(byte[] bytes, int maxWidth = MaxArtDecodeWidth)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            img.DecodePixelWidth = maxWidth;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    internal static Color ExtractDominantTint(BitmapSource source)
    {
        try
        {
            var formatted = source.Format == PixelFormats.Bgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int w = formatted.PixelWidth;
            int h = formatted.PixelHeight;
            if (w <= 0 || h <= 0) return MediaSnapshot.DefaultTint;

            int stride = w * 4;
            var pixels = new byte[stride * h];
            formatted.CopyPixels(pixels, stride, 0);

            int stepX = Math.Max(1, w / 24);
            int stepY = Math.Max(1, h / 24);
            double sumR = 0, sumG = 0, sumB = 0, weightSum = 0;

            for (int y = 0; y < h; y += stepY)
            {
                int row = y * stride;
                for (int x = 0; x < w; x += stepX)
                {
                    int i = row + x * 4;
                    byte b = pixels[i], g = pixels[i + 1], r = pixels[i + 2], a = pixels[i + 3];
                    if (a < 180) continue;

                    double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
                    double max = Math.Max(rf, Math.Max(gf, bf));
                    double min = Math.Min(rf, Math.Min(gf, bf));
                    double lum = (max + min) / 2.0;
                    double sat = max - min;

                    double wPixel = 0.25 + sat * 2.2;
                    if (lum < 0.08 || lum > 0.92) wPixel *= 0.25;
                    sumR += rf * wPixel;
                    sumG += gf * wPixel;
                    sumB += bf * wPixel;
                    weightSum += wPixel;
                }
            }

            if (weightSum <= 0.01) return MediaSnapshot.DefaultTint;
            RgbToHsl(sumR / weightSum, sumG / weightSum, sumB / weightSum, out double hue, out double s, out double l);

            double targetS = Math.Clamp(s * 0.65, 0.14, 0.44);
            double targetL = Math.Clamp(l * 0.42, 0.14, 0.23);
            return HslToRgb(hue, targetS, targetL);
        }
        catch { return MediaSnapshot.DefaultTint; }
    }

    private static void RgbToHsl(double r, double g, double b, out double h, out double s, out double l)
    {
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) / 2.0;
        double d = max - min;
        if (d < 1e-6) { h = 0; s = 0; return; }
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (Math.Abs(max - r) < 1e-6) h = ((g - b) / d + (g < b ? 6 : 0)) / 6.0;
        else if (Math.Abs(max - g) < 1e-6) h = ((b - r) / d + 2) / 6.0;
        else h = ((r - g) / d + 4) / 6.0;
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        static double Hue2Rgb(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6.0) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2.0) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6;
            return p;
        }
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        byte r = (byte)Math.Round(Math.Clamp(Hue2Rgb(p, q, h + 1.0 / 3.0), 0, 1) * 255);
        byte g = (byte)Math.Round(Math.Clamp(Hue2Rgb(p, q, h), 0, 1) * 255);
        byte b = (byte)Math.Round(Math.Clamp(Hue2Rgb(p, q, h - 1.0 / 3.0), 0, 1) * 255);
        return Color.FromRgb(r, g, b);
    }

    internal static bool IsDomesticMusic(string id) => FriendlySourceName(id) is
        "网易云音乐" or "QQ 音乐" or "酷狗音乐" or "酷我音乐" or "汽水音乐" or "咪咕音乐";

    internal static bool IsBrowser(string? id) => FriendlySourceName(id) is
        "Microsoft Edge" or "Google Chrome" or "Firefox" or "Brave" or "Opera" or
        "Vivaldi" or "Arc" or "Waterfox" or "Zen" or "360 浏览器" or "QQ 浏览器" or "夸克浏览器";

    private static readonly string[] DomesticTitleSuffixes =
    [
        " - 网易云音乐", " - QQ音乐", " - QQ 音乐", " - 酷狗音乐", " - 酷我音乐", " - 汽水音乐", " - 咪咕音乐"
    ];

    internal static (string Title, string Artist) NormalizeTrack(string id, string title, string artist)
    {
        if (!IsDomesticMusic(id) || !string.IsNullOrWhiteSpace(artist)) return (title, artist);
        string cleaned = title.Trim();
        foreach (string suffix in DomesticTitleSuffixes)
        {
            if (cleaned.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && cleaned.Length > suffix.Length)
            {
                cleaned = cleaned[..^suffix.Length].Trim();
                break;
            }
        }
        int split = cleaned.LastIndexOf(" - ", StringComparison.Ordinal);
        return split > 0 && split + 3 < cleaned.Length
            ? (cleaned[..split].Trim(), cleaned[(split + 3)..].Trim()) : (cleaned, artist);
    }

    internal static string FriendlySourceName(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return DeskFlow.Services.I18n.T("media.system_media");
        string lower = aumid.ToLowerInvariant();
        if (lower.Contains("cloudmusic") || lower.Contains("netease") || lower.Contains("网易云音乐")) return "网易云音乐";
        if (lower.Contains("qqmusic") || lower.Contains("qq 音乐") || lower.Contains("qq音乐") || lower.Contains("qq music")) return "QQ 音乐";
        if (lower.Contains("qishui") || lower.Contains("sodamusic") || lower.Contains("汽水音乐")) return "汽水音乐";
        if (lower.Contains("migumusic") || lower.Contains("咪咕音乐")) return "咪咕音乐";
        if (lower.Contains("spotify")) return "Spotify";
        if (lower.Contains("msedge") || lower.Contains("edge")) return "Microsoft Edge";
        if (lower.Contains("360chrome") || lower.Contains("360se")) return "360 浏览器";
        if (lower.Contains("qqbrowser")) return "QQ 浏览器";
        if (lower.Contains("quark")) return "夸克浏览器";
        if (lower.Contains("chrome")) return "Google Chrome";
        if (lower.Contains("firefox") || lower.Contains("mozilla") ||
            lower.Contains("308046b0af4a39cb") || lower.Contains("e7cf176e110c211b")) return "Firefox";
        if (lower.Contains("brave")) return "Brave";
        if (lower.Contains("opera")) return "Opera";
        if (lower.Contains("vivaldi")) return "Vivaldi";
        if (lower.Contains("waterfox")) return "Waterfox";
        if (lower is "arc" or "arc.exe" || lower.Contains("thebrowsercompany")) return "Arc";
        if (lower is "zen" or "zen.exe" || lower.Contains("zen-browser")) return "Zen";
        if (lower.Contains("kugou") || lower.Contains("酷狗")) return "酷狗音乐";
        if (lower.Contains("kuwo") || lower.Contains("kwmusic") || lower.Contains("酷我")) return "酷我音乐";
        if (lower.Contains("applemusic") || lower.Contains("itunes")) return "Apple Music";
        if (lower.Contains("bilibili")) return "哔哩哔哩";
        if (lower.Contains("potplayer")) return "PotPlayer";
        if (lower.Contains("vlc")) return "VLC";
        if (lower.Contains("foobar")) return "foobar2000";
        if (lower.Contains("musicbee")) return "MusicBee";

        string trimmed = Path.GetFileNameWithoutExtension(aumid);
        int bang = trimmed.IndexOf('!');
        if (bang > 0) trimmed = trimmed[..bang];
        int underscore = trimmed.IndexOf('_');
        if (underscore > 0) trimmed = trimmed[..underscore];
        return string.IsNullOrWhiteSpace(trimmed) ? DeskFlow.Services.I18n.T("media.system_media") : trimmed;
    }

    internal readonly record struct SessionCandidate(
        string Key,
        string SourceAppId,
        string DisplayName,
        MediaPlaybackState State,
        bool IsGsmtc,
        bool IsSystemCurrent);

    /// <summary>
    /// Deterministic target session selector shared by GSMTC + local WASAPI fallback:
    /// 1. Explicit user pin always wins (and migrates smoothly if a pinned local:* source upgrades to GSMTC);
    /// 2. Auto mode keeps Windows GetCurrentSession() when it is actively Playing;
    /// 3. Otherwise promotes an actively Playing source (music apps, Spotify, or browsers) over Paused/Stopped ones;
    /// 4. When multiple sources are Playing simultaneously, prefers the previous active source or dedicated music apps over browsers;
    /// 5. When nothing is Playing, retains Windows current session, previous active session, or first available session.
    /// </summary>
    internal static int SelectTargetSession(
        IReadOnlyList<SessionCandidate> candidates,
        ref string? pinnedSessionKey,
        string previousActiveKey,
        string? previousPinnedDisplayName = null)
    {
        if (candidates.Count == 0)
        {
            pinnedSessionKey = null;
            return -1;
        }

        if (pinnedSessionKey is not null)
        {
            for (int i = 0; i < candidates.Count; i++)
                if (string.Equals(candidates[i].Key, pinnedSessionKey, StringComparison.Ordinal))
                    return i;

            // Smooth upgrade: if a pinned local:* source started reporting GSMTC, keep the pin on its GSMTC key!
            if (!string.IsNullOrWhiteSpace(previousPinnedDisplayName))
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (candidates[i].IsGsmtc &&
                        string.Equals(candidates[i].DisplayName, previousPinnedDisplayName, StringComparison.OrdinalIgnoreCase))
                    {
                        pinnedSessionKey = candidates[i].Key;
                        return i;
                    }
                }
            }

            pinnedSessionKey = null;
        }

        int sysIdx = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].IsSystemCurrent) { sysIdx = i; break; }
        }
        if (sysIdx >= 0 && candidates[sysIdx].State == MediaPlaybackState.Playing)
            return sysIdx;

        var playingIdx = new List<int>();
        for (int i = 0; i < candidates.Count; i++)
            if (candidates[i].State == MediaPlaybackState.Playing) playingIdx.Add(i);

        if (playingIdx.Count == 1)
            return playingIdx[0];

        if (playingIdx.Count > 1)
        {
            // Keep current active source if still playing
            if (!string.IsNullOrEmpty(previousActiveKey))
            {
                foreach (int idx in playingIdx)
                    if (string.Equals(candidates[idx].Key, previousActiveKey, StringComparison.Ordinal))
                        return idx;
            }
            // Prefer dedicated music/media apps over browsers
            foreach (int idx in playingIdx)
                if (!IsBrowser(candidates[idx].SourceAppId))
                    return idx;
            // Otherwise prefer GSMTC over local fallback
            foreach (int idx in playingIdx)
                if (candidates[idx].IsGsmtc)
                    return idx;
            return playingIdx[0];
        }

        if (sysIdx >= 0) return sysIdx;
        if (!string.IsNullOrEmpty(previousActiveKey))
        {
            for (int i = 0; i < candidates.Count; i++)
                if (string.Equals(candidates[i].Key, previousActiveKey, StringComparison.Ordinal))
                    return i;
        }
        return 0;
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            Interlocked.Increment(ref version);
            CancelArtLocked();
            artCache.Clear();
            artLru.Clear();
        }
        backend.SessionUpdated -= OnBackendSessionUpdated;
        backend.Dispose();
    }
}

/// <summary>
/// Zero-dependency WinRT COM interop backend for Windows GlobalSystemMediaTransportControls (GSMTC).
/// All IIDs, PIIDs, and vtable slots verified directly against Windows 11 WinMetadata.
/// Runs exclusively on a dedicated background MTA thread with canonical IUnknown session identity,
/// sessionGeneration + trackKey validation on commands, and explicit event unsubscription & COM Release.
/// </summary>
internal sealed class WinRtGsmtcBackend : IMediaSessionBackend
{
    private static readonly Guid IidIUnknown = new("00000000-0000-0000-c000-000000000046");
    private static readonly Guid IidIAgileObject = new("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
    private static readonly Guid IidSessionManagerStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
    private static readonly Guid IidIAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    private static readonly Guid IidIBufferFactory = new("71af914d-c10f-484b-bc50-14bc623b3a27");
    private static readonly Guid IidIBufferByteAccess = new("905a0fef-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidIInputStream = new("905a0fe2-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid IidIRandomAccessStream = new("905a0fe1-bc53-11df-8c49-001e4fc686da");

    // Verified Parameterized Async & Event Handler IIDs
    private static readonly Guid IidCompletedSessionManager = new("10f0074e-923d-5510-8f4a-dde37754ca0e");
    private static readonly Guid IidCompletedMediaProps = new("84593a3d-951a-55b6-8353-5205e577797b");
    private static readonly Guid IidCompletedStreamWithType = new("3dddecf4-1d39-58e8-83b1-dbed541c7f35");
    private static readonly Guid IidCompletedBool = new("c1d3d1a2-ae17-5a5f-b5a2-bdcc8844889a");
    private static readonly Guid IidCompletedReadBuffer = new("06386a7a-e009-5b0b-ab68-a8e48b516647");
    private static readonly Guid IidCurrentSessionChanged = new("228bd0ed-1fa2-5e9b-a6ec-42566173103b");
    private static readonly Guid IidSessionsChanged = new("2e2a8630-dc8c-530a-9746-bc984d4b029e");
    private static readonly Guid IidMediaPropsChanged = new("0f2ce2b7-afa7-5ed0-8cb6-8c40cf9b3a5f");
    private static readonly Guid IidPlaybackInfoChanged = new("2bdf1426-d41f-5896-897f-efc0b0fa7392");
    private static readonly Guid IidTimelinePropsChanged = new("e8bf62af-fac1-5fff-9053-0bf191ae777e");

    private const int RoInitMultithreaded = 1;
    private const uint MaxThumbnailBytes = 4 * 1024 * 1024;
    private static readonly DateTime WinRtEpoch = new(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread worker;
    private readonly ILocalMediaProbe localProbe;
    private System.Threading.Timer? localPollTimer;
    private int localPollQueued;
    private volatile bool disposed;

    // Owned exclusively by MTA worker thread
    private nint managerPtr;
    private long currentSessionToken;
    private long sessionsChangedToken;
    private nint sessionPtr;
    private string activeSessionKey = "";
    private string activeTrackKey = "";
    private string? pinnedSessionKey;
    private string? pinnedDisplayName;
    private LocalMediaSession? activeLocalSession;
    private string lastEmittedSignature = "";
    private long mediaPropsToken, playbackInfoToken, timelinePropsToken;
    private long sessionGeneration;
    private IReadOnlyList<MediaSessionDescriptor> latestSessions = MediaSnapshot.NoSessions;

    public event Action<RawMediaMetadata?>? SessionUpdated;

    internal WinRtGsmtcBackend(ILocalMediaProbe? customLocalProbe = null)
    {
        localProbe = customLocalProbe ?? new WindowsLocalMediaProbe();
        worker = new Thread(WorkerLoop) { IsBackground = true, Name = "DeskFlow.GsmtcWorker" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    public Task<bool> InitializeAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
        {
            try
            {
                if (ct.IsCancellationRequested || disposed) { tcs.TrySetResult(false); return; }
                tcs.TrySetResult(InitializeOnWorker());
            }
            catch { tcs.TrySetResult(false); }
        }))
        {
            tcs.TrySetResult(false);
        }
        return tcs.Task;
    }

    public Task<MediaCommandStatus> TryPlayAsync(long expectedSessionGen, CancellationToken ct) =>
        InvokeSessionCommandAsync(expectedSessionGen, null, () => CallOutPtr(sessionPtr, 10, out nint op) >= 0 ? op : 0, ct);

    public Task<MediaCommandStatus> TryPauseAsync(long expectedSessionGen, CancellationToken ct) =>
        InvokeSessionCommandAsync(expectedSessionGen, null, () => CallOutPtr(sessionPtr, 11, out nint op) >= 0 ? op : 0, ct);

    public Task<MediaCommandStatus> TryTogglePlayPauseAsync(long expectedSessionGen, CancellationToken ct) =>
        InvokeSessionCommandAsync(expectedSessionGen, null, () => CallOutPtr(sessionPtr, 20, out nint op) >= 0 ? op : 0, ct);

    public Task<MediaCommandStatus> TrySkipPreviousAsync(long expectedSessionGen, CancellationToken ct) =>
        InvokeSessionCommandAsync(expectedSessionGen, null, () => CallOutPtr(sessionPtr, 17, out nint op) >= 0 ? op : 0, ct);

    public Task<MediaCommandStatus> TrySkipNextAsync(long expectedSessionGen, CancellationToken ct) =>
        InvokeSessionCommandAsync(expectedSessionGen, null, () => CallOutPtr(sessionPtr, 16, out nint op) >= 0 ? op : 0, ct);

    public Task<MediaCommandStatus> TrySeekAsync(long expectedSessionGen, string expectedTrackKey, TimeSpan position, CancellationToken ct) =>
        InvokeSessionCommandAsync(expectedSessionGen, expectedTrackKey,
            () => CallInt64OutPtr(sessionPtr, 24, position.Ticks, out nint op) >= 0 ? op : 0, ct);

    public Task<MediaCommandStatus> TrySetShuffleAsync(long expectedSessionGen, bool enabled, CancellationToken ct) =>
        InvokeSessionCommandAsync(expectedSessionGen, null,
            () => CallByteOutPtr(sessionPtr, 23, enabled ? (byte)1 : (byte)0, out nint op) >= 0 ? op : 0, ct);

    public Task<MediaCommandStatus> TrySetRepeatModeAsync(long expectedSessionGen, MediaRepeatMode mode, CancellationToken ct) =>
        InvokeSessionCommandAsync(expectedSessionGen, null,
            () => CallInt32OutPtr(sessionPtr, 21, (int)mode, out nint op) >= 0 ? op : 0, ct);

    public Task<bool> SelectSessionAsync(string? sessionKey, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
        {
            if (disposed || ct.IsCancellationRequested || managerPtr == 0)
            {
                tcs.TrySetResult(false);
                return;
            }
            pinnedSessionKey = string.IsNullOrWhiteSpace(sessionKey) ? null : sessionKey;
            pinnedDisplayName = pinnedSessionKey is null
                ? null
                : latestSessions.FirstOrDefault(s => string.Equals(s.SessionKey, pinnedSessionKey, StringComparison.Ordinal))?.SourceDisplayName;
            BindTargetSessionOnWorker(forceEmit: true);
            tcs.TrySetResult(true);
        }))
        {
            tcs.TrySetResult(false);
        }
        return tcs.Task;
    }

    public Task RefreshSessionAsync(long expectedSessionGen, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
        {
            try
            {
                if (!disposed && !ct.IsCancellationRequested && Volatile.Read(ref sessionGeneration) == expectedSessionGen)
                    RefreshActiveSessionOnWorker(expectedSessionGen);
            }
            finally { tcs.TrySetResult(); }
        }))
        {
            tcs.TrySetResult();
        }
        return tcs.Task;
    }

    private Task<MediaCommandStatus> InvokeSessionCommandAsync(
        long expectedSessionGen,
        string? expectedTrackKey,
        Func<nint> invokeWinRtOp,
        CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<MediaCommandStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!TryPost(() =>
        {
            try
            {
                // P0-2: Validate session generation (and trackKey for Seek) on the MTA worker BEFORE invoking COM!
                if (disposed || ct.IsCancellationRequested ||
                    Volatile.Read(ref sessionGeneration) != expectedSessionGen)
                {
                    tcs.TrySetResult(MediaCommandStatus.StaleCancelled);
                    return;
                }
                // Never forward commands to a detached or local read-only fallback session!
                if (activeLocalSession is not null || sessionPtr == 0)
                {
                    tcs.TrySetResult(MediaCommandStatus.Rejected);
                    return;
                }
                if (expectedTrackKey is not null &&
                    !string.Equals(activeTrackKey, expectedTrackKey, StringComparison.Ordinal))
                {
                    tcs.TrySetResult(MediaCommandStatus.StaleCancelled);
                    return;
                }

                nint opPtr = invokeWinRtOp();
                if (opPtr == 0)
                {
                    tcs.TrySetResult(MediaCommandStatus.TimedOutOrUnknown);
                    return;
                }
                try
                {
                    var status = AwaitAsyncOperationStatus(opPtr, IidCompletedBool, TimeSpan.FromSeconds(3));
                    tcs.TrySetResult(status);
                }
                finally { SafeRelease(ref opPtr); }
            }
            catch { tcs.TrySetResult(MediaCommandStatus.TimedOutOrUnknown); }
        }))
        {
            tcs.TrySetResult(MediaCommandStatus.StaleCancelled);
        }
        return tcs.Task;
    }

    private void WorkerLoop()
    {
        bool comInit = RoInitialize(RoInitMultithreaded) >= 0;
        try
        {
            foreach (var job in queue.GetConsumingEnumerable())
            {
                try { job(); }
                catch { }
            }
        }
        finally
        {
            DetachSessionOnWorker();
            DetachManagerOnWorker();
            if (comInit) RoUninitialize();
            queue.Dispose();
        }
    }

    private bool InitializeOnWorker()
    {
        nint factory = 0;
        nint opPtr = 0;
        try
        {
            factory = GetActivationFactory("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager", IidSessionManagerStatics);
            if (factory == 0) return false;

            if (CallOutPtr(factory, 6, out opPtr) < 0 || opPtr == 0) return false;
            managerPtr = AwaitAsyncOperationPtr(opPtr, IidCompletedSessionManager, TimeSpan.FromSeconds(4));
            if (managerPtr == 0) return false;

            var curCb = WinRtComCallback.Create(IidCurrentSessionChanged, (_, _) => TryPost(() => BindTargetSessionOnWorker(forceEmit: true)));
            try
            {
                if (CallAddEvent(managerPtr, 8, curCb.ComPtr, out long tok) >= 0) currentSessionToken = tok;
            }
            finally { curCb.ReleaseInitialRef(); }

            var listCb = WinRtComCallback.Create(IidSessionsChanged, (_, _) => TryPost(() => BindTargetSessionOnWorker(forceEmit: true)));
            try
            {
                if (CallAddEvent(managerPtr, 10, listCb.ComPtr, out long tok) >= 0) sessionsChangedToken = tok;
            }
            finally { listCb.ReleaseInitialRef(); }

            BindTargetSessionOnWorker(forceEmit: true);
            localPollTimer = new System.Threading.Timer(_ =>
            {
                if (disposed || Interlocked.Exchange(ref localPollQueued, 1) != 0) return;
                if (!TryPost(() =>
                {
                    Interlocked.Exchange(ref localPollQueued, 0);
                    BindTargetSessionOnWorker(forceEmit: false);
                }))
                {
                    Interlocked.Exchange(ref localPollQueued, 0);
                }
            }, null, TimeSpan.FromMilliseconds(1200), TimeSpan.FromMilliseconds(1200));
            return true;
        }
        finally
        {
            SafeRelease(ref opPtr);
            SafeRelease(ref factory);
        }
    }

    private void BindTargetSessionOnWorker(bool forceEmit = false)
    {
        if (disposed || managerPtr == 0) return;

        // 1. Enumerate all Windows GSMTC sessions with deterministic AUMID-based keys.
        // Note: Windows GSMTC returns a fresh WinRT COM proxy (different IUnknown*) on every
        // GetSessions() / GetCurrentSession() call, so COM pointer identity CANNOT be used as a stable key.
        var liveGsmtc = new List<(nint Ptr, string StableKey, string AppId, string DisplayName, MediaPlaybackState State)>();
        var appCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        nint vectorPtr = 0;
        try
        {
            if (CallOutPtr(managerPtr, 7, out vectorPtr) >= 0 && vectorPtr != 0 &&
                CallOutUInt32(vectorPtr, 7, out uint count) >= 0)
            {
                for (uint i = 0; i < count; i++)
                {
                    if (CallUInt32OutPtr(vectorPtr, 6, i, out nint sPtr) < 0 || sPtr == 0) continue;
                    string appId = ReadSourceAppId(sPtr);
                    appCounts.TryGetValue(appId, out int occ);
                    appCounts[appId] = occ + 1;
                    string key = occ == 0 ? $"gsmtc:{appId}" : $"gsmtc:{appId}#{occ}";
                    string display = MediaSessionService.FriendlySourceName(appId);
                    var st = ReadPlaybackStateOnly(sPtr);
                    liveGsmtc.Add((sPtr, key, appId, display, st));
                }
            }
        }
        finally
        {
            SafeRelease(ref vectorPtr);
        }

        // 2. Identify Windows' GetCurrentSession() and match it into liveGsmtc by AppId (+ State tie-break).
        string? sysCurrentKey = null;
        nint extraCurrentPtr = 0;
        if (CallOutPtr(managerPtr, 6, out nint curPtr) >= 0 && curPtr != 0)
        {
            string curAppId = ReadSourceAppId(curPtr);
            var curState = ReadPlaybackStateOnly(curPtr);
            int matchIdx = -1;
            var sameApp = new List<int>();
            for (int i = 0; i < liveGsmtc.Count; i++)
            {
                if (string.Equals(liveGsmtc[i].AppId, curAppId, StringComparison.OrdinalIgnoreCase))
                    sameApp.Add(i);
            }
            if (sameApp.Count == 1)
            {
                matchIdx = sameApp[0];
            }
            else if (sameApp.Count > 1)
            {
                matchIdx = sameApp.FirstOrDefault(i => liveGsmtc[i].State == curState);
                if (liveGsmtc[matchIdx].State != curState) matchIdx = sameApp[0];
            }

            if (matchIdx >= 0)
            {
                sysCurrentKey = liveGsmtc[matchIdx].StableKey;
                SafeRelease(ref curPtr);
            }
            else
            {
                // Rare case: GetCurrentSession() is not yet listed in GetSessions()
                string key = $"gsmtc:{curAppId}";
                liveGsmtc.Add((curPtr, key, curAppId, MediaSessionService.FriendlySourceName(curAppId), curState));
                sysCurrentKey = key;
            }
        }

        // 3. Collect deduplicated local WASAPI + window fallback sessions (only for apps NOT already in GSMTC!).
        var gsmtcSources = new HashSet<string>(liveGsmtc.Select(x => x.DisplayName), StringComparer.OrdinalIgnoreCase);
        var localSessions = new List<LocalMediaSession>();
        try
        {
            foreach (var loc in localProbe.Snapshot())
            {
                if (!gsmtcSources.Contains(loc.SourceDisplayName))
                    localSessions.Add(loc);
            }
        }
        catch { }

        // 4. Build unified candidate list & run deterministic selection.
        var candidates = new List<MediaSessionService.SessionCandidate>(liveGsmtc.Count + localSessions.Count);
        foreach (var g in liveGsmtc)
        {
            candidates.Add(new MediaSessionService.SessionCandidate(
                g.StableKey, g.AppId, g.DisplayName, g.State, IsGsmtc: true,
                IsSystemCurrent: sysCurrentKey is not null && string.Equals(g.StableKey, sysCurrentKey, StringComparison.Ordinal)));
        }
        foreach (var loc in localSessions)
        {
            candidates.Add(new MediaSessionService.SessionCandidate(
                loc.SessionKey, loc.SourceAppId, loc.SourceDisplayName, loc.PlaybackState, IsGsmtc: false, IsSystemCurrent: false));
        }

        int chosenIdx = MediaSessionService.SelectTargetSession(candidates, ref pinnedSessionKey, activeSessionKey, pinnedDisplayName);
        if (pinnedSessionKey is not null && chosenIdx >= 0)
            pinnedDisplayName = candidates[chosenIdx].DisplayName;
        else if (pinnedSessionKey is null)
            pinnedDisplayName = null;

        string chosenKey = chosenIdx >= 0 ? candidates[chosenIdx].Key : "";
        nint selectedGsmtcPtr = 0;
        LocalMediaSession? selectedLocal = null;
        if (chosenIdx >= 0)
        {
            if (chosenIdx < liveGsmtc.Count)
            {
                selectedGsmtcPtr = liveGsmtc[chosenIdx].Ptr;
                var entry = liveGsmtc[chosenIdx];
                liveGsmtc[chosenIdx] = (0, entry.StableKey, entry.AppId, entry.DisplayName, entry.State);
            }
            else
            {
                selectedLocal = localSessions[chosenIdx - liveGsmtc.Count];
            }
        }

        // Release all unclaimed temporary GSMTC pointers and build immutable session descriptors.
        var descriptors = new List<MediaSessionDescriptor>(candidates.Count);
        for (int i = 0; i < candidates.Count; i++)
        {
            var c = candidates[i];
            descriptors.Add(new MediaSessionDescriptor(
                c.Key, c.SourceAppId, c.DisplayName, c.State,
                IsActive: i == chosenIdx));
        }
        foreach (var g in liveGsmtc)
        {
            nint toFree = g.Ptr;
            SafeRelease(ref toFree);
        }
        SafeRelease(ref extraCurrentPtr);

        bool sessionsChanged = !SessionsEqual(latestSessions, descriptors);
        latestSessions = descriptors;

        // 5a. Selected target is a GSMTC session
        if (selectedGsmtcPtr != 0)
        {
            activeLocalSession = null;
            bool canReuse = string.Equals(chosenKey, activeSessionKey, StringComparison.Ordinal) &&
                            sessionPtr != 0 &&
                            ReadPlaybackStateOnly(sessionPtr) != MediaPlaybackState.Closed;
            if (canReuse)
            {
                SafeRelease(ref selectedGsmtcPtr);
                if (forceEmit || sessionsChanged)
                    RefreshActiveSessionOnWorker(Volatile.Read(ref sessionGeneration));
                return;
            }

            DetachSessionOnWorker();
            long gen = Interlocked.Increment(ref sessionGeneration);
            sessionPtr = selectedGsmtcPtr;
            activeSessionKey = chosenKey;
            lastEmittedSignature = "";
            SubscribeSessionEvents(gen);
            RefreshActiveSessionOnWorker(gen);
            return;
        }

        // 5b. Selected target is a Local WASAPI/window fallback session (strictly detach any GSMTC sessionPtr!)
        if (selectedLocal is not null)
        {
            bool switching = !string.Equals(activeSessionKey, selectedLocal.SessionKey, StringComparison.Ordinal) || sessionPtr != 0;
            DetachSessionOnWorker();
            long gen = switching ? Interlocked.Increment(ref sessionGeneration) : Volatile.Read(ref sessionGeneration);
            activeSessionKey = selectedLocal.SessionKey;
            activeLocalSession = selectedLocal;
            activeTrackKey = $"{activeSessionKey}|{selectedLocal.SourceAppId}|{selectedLocal.Title}|{selectedLocal.Artist}|";

            string sig = BuildLocalSignature(selectedLocal, descriptors, pinnedSessionKey);
            if (!forceEmit && !switching && !sessionsChanged && string.Equals(sig, lastEmittedSignature, StringComparison.Ordinal))
                return;

            lastEmittedSignature = sig;
            SessionUpdated?.Invoke(new RawMediaMetadata(
                selectedLocal.SourceAppId,
                selectedLocal.Title,
                selectedLocal.Artist,
                "",
                selectedLocal.PlaybackState,
                TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero,
                DateTime.UtcNow,
                null,
                HasActiveSession: true,
                SessionGeneration: gen,
                ActiveSessionKey: activeSessionKey,
                Capabilities: MediaPlaybackCapabilities.ReadOnly,
                AvailableSessions: latestSessions,
                PinnedSessionKey: pinnedSessionKey));
            return;
        }

        // 5c. No active session at all
        bool hadSession = sessionPtr != 0 || activeLocalSession is not null || !string.IsNullOrEmpty(activeSessionKey);
        DetachSessionOnWorker();
        activeLocalSession = null;
        if (!forceEmit && !hadSession && !sessionsChanged) return;

        long emptyGen = hadSession ? Interlocked.Increment(ref sessionGeneration) : Volatile.Read(ref sessionGeneration);
        activeSessionKey = "";
        activeTrackKey = "";
        lastEmittedSignature = "EMPTY";
        SessionUpdated?.Invoke(new RawMediaMetadata(
            "", "", "", "", MediaPlaybackState.Closed,
            TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, DateTime.UtcNow, null,
            HasActiveSession: false,
            SessionGeneration: emptyGen,
            ActiveSessionKey: "",
            AvailableSessions: latestSessions,
            PinnedSessionKey: pinnedSessionKey));
    }

    private static bool SessionsEqual(IReadOnlyList<MediaSessionDescriptor> a, IReadOnlyList<MediaSessionDescriptor> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    private static string BuildLocalSignature(LocalMediaSession loc, IReadOnlyList<MediaSessionDescriptor> sessions, string? pinned)
    {
        var sb = new System.Text.StringBuilder(160);
        sb.Append(loc.SessionKey).Append('|').Append(loc.Title).Append('|').Append(loc.Artist)
          .Append('|').Append((int)loc.PlaybackState).Append('|').Append(pinned ?? "");
        foreach (var s in sessions)
            sb.Append(';').Append(s.SessionKey).Append(':').Append((int)s.PlaybackState).Append(':').Append(s.IsActive ? '1' : '0');
        return sb.ToString();
    }

    private void SubscribeSessionEvents(long gen)
    {
        if (sessionPtr == 0) return;

        int queued = 0;
        void QueueRefresh(bool rebindOnPause = false)
        {
            if (Volatile.Read(ref sessionGeneration) != gen ||
                Interlocked.Exchange(ref queued, 1) != 0) return;
            if (!TryPost(() =>
            {
                Interlocked.Exchange(ref queued, 0);
                if (Volatile.Read(ref sessionGeneration) != gen || sessionPtr == 0) return;
                if (rebindOnPause && pinnedSessionKey is null &&
                    ReadPlaybackStateOnly(sessionPtr) is MediaPlaybackState.Paused or MediaPlaybackState.Stopped or MediaPlaybackState.Closed)
                {
                    BindTargetSessionOnWorker(forceEmit: true);
                    return;
                }
                RefreshActiveSessionOnWorker(gen);
            })) Interlocked.Exchange(ref queued, 0);
        }

        void Hook(int addSlot, Guid iid, out long token, bool rebindOnPause = false)
        {
            token = 0;
            var cb = WinRtComCallback.Create(iid, (_, _) => QueueRefresh(rebindOnPause));
            try
            {
                if (CallAddEvent(sessionPtr, addSlot, cb.ComPtr, out long t) >= 0) token = t;
            }
            finally { cb.ReleaseInitialRef(); }
        }

        Hook(29, IidMediaPropsChanged, out mediaPropsToken);
        Hook(27, IidPlaybackInfoChanged, out playbackInfoToken, rebindOnPause: true);
        Hook(25, IidTimelinePropsChanged, out timelinePropsToken);
    }

    private void RefreshActiveSessionOnWorker(long expectedGen)
    {
        if (disposed || sessionPtr == 0 || Volatile.Read(ref sessionGeneration) != expectedGen) return;

        string sourceId = ReadSourceAppId(sessionPtr);
        MediaPlaybackState state = MediaPlaybackState.Closed;
        bool? shuffleActive = null;
        MediaRepeatMode? repeatMode = null;
        var caps = MediaPlaybackCapabilities.Basic;

        // [9] GetPlaybackInfo()
        if (CallOutPtr(sessionPtr, 9, out nint playbackPtr) >= 0 && playbackPtr != 0)
        {
            try
            {
                if (CallOutInt32(playbackPtr, 7, out int statusVal) >= 0)
                    state = (MediaPlaybackState)Math.Clamp(statusVal, 0, 5);

                // [6] get_Controls() -> PlaybackControls
                if (CallOutPtr(playbackPtr, 6, out nint ctrlPtr) >= 0 && ctrlPtr != 0)
                {
                    try
                    {
                        bool ReadFlag(int slot) => CallOutByte(ctrlPtr, slot, out byte b) >= 0 && b != 0;
                        caps = new MediaPlaybackCapabilities(
                            CanPlay: ReadFlag(6),
                            CanPause: ReadFlag(7),
                            CanTogglePlayPause: ReadFlag(16),
                            CanPrevious: ReadFlag(13),
                            CanNext: ReadFlag(12),
                            CanSeek: ReadFlag(20),
                            CanShuffle: ReadFlag(17),
                            CanRepeat: ReadFlag(18));
                    }
                    finally { SafeRelease(ref ctrlPtr); }
                }

                // [9] get_AutoRepeatMode() -> IReference<MediaPlaybackAutoRepeatMode>*
                if (CallOutPtr(playbackPtr, 9, out nint repRef) >= 0 && repRef != 0)
                {
                    try
                    {
                        if (CallOutInt32(repRef, 6, out int repVal) >= 0 && repVal is >= 0 and <= 2)
                            repeatMode = (MediaRepeatMode)repVal;
                    }
                    finally { SafeRelease(ref repRef); }
                }

                // [11] get_IsShuffleActive() -> IReference<bool>*
                if (CallOutPtr(playbackPtr, 11, out nint shufRef) >= 0 && shufRef != 0)
                {
                    try
                    {
                        if (CallOutByte(shufRef, 6, out byte shufVal) >= 0)
                            shuffleActive = shufVal != 0;
                    }
                    finally { SafeRelease(ref shufRef); }
                }
            }
            finally { SafeRelease(ref playbackPtr); }
        }

        // [8] GetTimelineProperties()
        TimeSpan start = TimeSpan.Zero, end = TimeSpan.Zero, minSeek = TimeSpan.Zero, maxSeek = TimeSpan.Zero, pos = TimeSpan.Zero;
        DateTime updatedUtc = DateTime.UtcNow;
        if (CallOutPtr(sessionPtr, 8, out nint timelinePtr) >= 0 && timelinePtr != 0)
        {
            try
            {
                if (CallOutInt64(timelinePtr, 6, out long stTicks) >= 0) start = TimeSpan.FromTicks(Math.Max(0, stTicks));
                if (CallOutInt64(timelinePtr, 7, out long endTicks) >= 0) end = TimeSpan.FromTicks(Math.Max(0, endTicks));
                if (CallOutInt64(timelinePtr, 8, out long minTicks) >= 0) minSeek = TimeSpan.FromTicks(Math.Max(0, minTicks));
                if (CallOutInt64(timelinePtr, 9, out long maxTicks) >= 0) maxSeek = TimeSpan.FromTicks(Math.Max(0, maxTicks));
                if (CallOutInt64(timelinePtr, 10, out long posTicks) >= 0) pos = TimeSpan.FromTicks(Math.Max(0, posTicks));
                if (CallOutInt64(timelinePtr, 11, out long dtTicks) >= 0 && dtTicks > 0)
                {
                    try { updatedUtc = WinRtEpoch.AddTicks(dtTicks); }
                    catch { updatedUtc = DateTime.UtcNow; }
                }
            }
            finally { SafeRelease(ref timelinePtr); }
        }

        // [7] TryGetMediaPropertiesAsync()
        string title = "", artist = "", album = "";
        nint thumbRef = 0, propsOp = 0, propsPtr = 0;
        try
        {
            if (CallOutPtr(sessionPtr, 7, out propsOp) >= 0 && propsOp != 0)
            {
                propsPtr = AwaitAsyncOperationPtr(propsOp, IidCompletedMediaProps, TimeSpan.FromSeconds(3));
                if (propsPtr != 0)
                {
                    if (CallOutPtr(propsPtr, 6, out nint hTitle) >= 0 && hTitle != 0) title = ConsumeHString(hTitle);
                    if (CallOutPtr(propsPtr, 9, out nint hArtist) >= 0 && hArtist != 0) artist = ConsumeHString(hArtist);
                    if (string.IsNullOrWhiteSpace(artist) && CallOutPtr(propsPtr, 8, out nint hAlbumArtist) >= 0 && hAlbumArtist != 0)
                        artist = ConsumeHString(hAlbumArtist);
                    if (CallOutPtr(propsPtr, 10, out nint hAlbum) >= 0 && hAlbum != 0) album = ConsumeHString(hAlbum);
                    if (CallOutPtr(propsPtr, 15, out nint tRef) >= 0 && tRef != 0) thumbRef = tRef;
                }
            }
        }
        finally
        {
            SafeRelease(ref propsPtr);
            SafeRelease(ref propsOp);
        }

        if (disposed || Volatile.Read(ref sessionGeneration) != expectedGen)
        {
            SafeRelease(ref thumbRef);
            return;
        }

        (title, artist) = MediaSessionService.NormalizeTrack(sourceId, title, artist);
        string normTitle = string.IsNullOrWhiteSpace(title) ? "未知曲目" : title.Trim();
        string normArtist = artist.Trim();
        string normAlbum = album.Trim();
        activeTrackKey = $"{activeSessionKey}|{sourceId}|{normTitle}|{normArtist}|{normAlbum}";

        Func<CancellationToken, Task<byte[]?>>? thumbLoader = null;
        if (thumbRef != 0)
        {
            thumbLoader = ct =>
            {
                nint capturedRef = Interlocked.Exchange(ref thumbRef, 0);
                if (capturedRef == 0) return Task.FromResult<byte[]?>(null);
                var tcs = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!TryPost(() =>
                {
                    try
                    {
                        if (disposed || ct.IsCancellationRequested || Volatile.Read(ref sessionGeneration) != expectedGen)
                        {
                            tcs.TrySetResult(null);
                            return;
                        }
                        tcs.TrySetResult(ReadThumbnailBytesOnWorker(capturedRef));
                    }
                    catch { tcs.TrySetResult(null); }
                    finally { SafeRelease(ref capturedRef); }
                }))
                {
                    SafeRelease(ref capturedRef);
                    tcs.TrySetResult(null);
                }
                return tcs.Task;
            };
        }

        if (latestSessions.Count > 0)
        {
            var updatedList = new List<MediaSessionDescriptor>(latestSessions.Count);
            foreach (var s in latestSessions)
                updatedList.Add(string.Equals(s.SessionKey, activeSessionKey, StringComparison.Ordinal)
                    ? s with { PlaybackState = state, IsActive = true }
                    : s with { IsActive = false });
            latestSessions = updatedList;
        }

        try
        {
            SessionUpdated?.Invoke(new RawMediaMetadata(
                sourceId, title, artist, album, state, start, end, pos, updatedUtc, thumbLoader,
                HasActiveSession: true,
                SessionGeneration: expectedGen,
                ActiveSessionKey: activeSessionKey,
                MinSeekTime: minSeek,
                MaxSeekTime: maxSeek,
                IsShuffleActive: shuffleActive,
                RepeatMode: repeatMode,
                Capabilities: caps,
                AvailableSessions: latestSessions,
                PinnedSessionKey: pinnedSessionKey));
        }
        finally
        {
            SafeRelease(ref thumbRef);
        }
    }

    private static string ReadSourceAppId(nint ptr) =>
        CallOutPtr(ptr, 6, out nint hSource) >= 0 && hSource != 0 ? ConsumeHString(hSource) : "";

    private static MediaPlaybackState ReadPlaybackStateOnly(nint ptr)
    {
        if (CallOutPtr(ptr, 9, out nint playbackPtr) < 0 || playbackPtr == 0) return MediaPlaybackState.Closed;
        try
        {
            return CallOutInt32(playbackPtr, 7, out int v) >= 0
                ? (MediaPlaybackState)Math.Clamp(v, 0, 5)
                : MediaPlaybackState.Closed;
        }
        finally { SafeRelease(ref playbackPtr); }
    }

    private static byte[]? ReadThumbnailBytesOnWorker(nint streamRefPtr)
    {
        nint openOp = 0, streamPtr = 0, rasPtr = 0, inputPtr = 0, bufFactory = 0, ibufPtr = 0, readOp = 0, outBufPtr = 0, byteAccessPtr = 0;
        try
        {
            if (CallOutPtr(streamRefPtr, 6, out openOp) < 0 || openOp == 0) return null;
            streamPtr = AwaitAsyncOperationPtr(openOp, IidCompletedStreamWithType, TimeSpan.FromSeconds(3));
            if (streamPtr == 0) return null;

            if (Marshal.QueryInterface(streamPtr, in IidIRandomAccessStream, out rasPtr) < 0 || rasPtr == 0) return null;
            if (CallOutUInt64(rasPtr, 6, out ulong size) < 0 || size == 0 || size > MaxThumbnailBytes) return null;
            uint count = (uint)size;

            if (Marshal.QueryInterface(streamPtr, in IidIInputStream, out inputPtr) < 0 || inputPtr == 0) return null;

            bufFactory = GetActivationFactory("Windows.Storage.Streams.Buffer", IidIBufferFactory);
            if (bufFactory == 0) return null;
            if (CallUInt32OutPtr(bufFactory, 6, count, out ibufPtr) < 0 || ibufPtr == 0) return null;

            if (CallReadAsync(inputPtr, 6, ibufPtr, count, 0u, out readOp) < 0 || readOp == 0) return null;
            outBufPtr = AwaitAsyncOpWithProgressPtr(readOp, IidCompletedReadBuffer, TimeSpan.FromSeconds(3));
            if (outBufPtr == 0) return null;

            if (CallOutUInt32(outBufPtr, 7, out uint actualLen) < 0 || actualLen == 0 || actualLen > count) return null;
            if (Marshal.QueryInterface(outBufPtr, in IidIBufferByteAccess, out byteAccessPtr) < 0 || byteAccessPtr == 0) return null;

            if (CallOutPtr(byteAccessPtr, 3, out nint dataPtr) < 0 || dataPtr == 0) return null;

            var bytes = new byte[actualLen];
            Marshal.Copy(dataPtr, bytes, 0, (int)actualLen);
            return bytes;
        }
        finally
        {
            SafeRelease(ref byteAccessPtr);
            SafeRelease(ref outBufPtr);
            SafeRelease(ref readOp);
            SafeRelease(ref ibufPtr);
            SafeRelease(ref bufFactory);
            SafeRelease(ref inputPtr);
            SafeRelease(ref rasPtr);
            SafeRelease(ref streamPtr);
            SafeRelease(ref openOp);
        }
    }

    private void DetachSessionOnWorker()
    {
        if (sessionPtr == 0) return;
        if (mediaPropsToken != 0) { CallRemoveEvent(sessionPtr, 30, mediaPropsToken); mediaPropsToken = 0; }
        if (playbackInfoToken != 0) { CallRemoveEvent(sessionPtr, 28, playbackInfoToken); playbackInfoToken = 0; }
        if (timelinePropsToken != 0) { CallRemoveEvent(sessionPtr, 26, timelinePropsToken); timelinePropsToken = 0; }
        SafeRelease(ref sessionPtr);
        activeTrackKey = "";
    }

    private void DetachManagerOnWorker()
    {
        if (managerPtr == 0) return;
        if (currentSessionToken != 0) { CallRemoveEvent(managerPtr, 9, currentSessionToken); currentSessionToken = 0; }
        if (sessionsChangedToken != 0) { CallRemoveEvent(managerPtr, 11, sessionsChangedToken); sessionsChangedToken = 0; }
        SafeRelease(ref managerPtr);
    }

    private bool TryPost(Action action)
    {
        if (disposed) return false;
        try { queue.Add(action); return true; }
        catch { return false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Interlocked.Increment(ref sessionGeneration);
        try { localPollTimer?.Dispose(); } catch { }
        localPollTimer = null;
        try { queue.CompleteAdding(); } catch { }
        if (Thread.CurrentThread != worker) worker.Join(TimeSpan.FromSeconds(1.5));
    }

    // --- Event-driven WinRT IAsyncOperation helpers ---

    private static nint AwaitAsyncOperationPtr(nint opPtr, Guid handlerIid, TimeSpan timeout)
    {
        if (!WaitWinRtAsync(opPtr, putCompletedSlot: 6, handlerIid, timeout)) return 0;
        return CallOutPtr(opPtr, 8, out nint result) >= 0 ? result : 0;
    }

    private static MediaCommandStatus AwaitAsyncOperationStatus(nint opPtr, Guid handlerIid, TimeSpan timeout)
    {
        if (!WaitWinRtAsync(opPtr, putCompletedSlot: 6, handlerIid, timeout))
            return MediaCommandStatus.TimedOutOrUnknown;
        if (CallOutByte(opPtr, 8, out byte result) < 0)
            return MediaCommandStatus.TimedOutOrUnknown;
        return result != 0 ? MediaCommandStatus.Succeeded : MediaCommandStatus.Rejected;
    }

    private static nint AwaitAsyncOpWithProgressPtr(nint opPtr, Guid handlerIid, TimeSpan timeout)
    {
        if (!WaitWinRtAsync(opPtr, putCompletedSlot: 8, handlerIid, timeout)) return 0;
        return CallOutPtr(opPtr, 10, out nint result) >= 0 ? result : 0;
    }

    private static bool WaitWinRtAsync(nint opPtr, int putCompletedSlot, Guid handlerIid, TimeSpan timeout)
    {
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cb = WinRtComCallback.Create(handlerIid, (_, statusArg) =>
        {
            done.TrySetResult((int)statusArg);
        });
        try
        {
            if (CallInPtr(opPtr, putCompletedSlot, cb.ComPtr) < 0) return false;
        }
        finally
        {
            cb.ReleaseInitialRef();
        }

        if (!done.Task.Wait(timeout))
        {
            if (Marshal.QueryInterface(opPtr, in IidIAsyncInfo, out nint info) >= 0 && info != 0)
            {
                try { CallVoid(info, 9); }
                finally { SafeRelease(ref info); }
            }
            return false;
        }
        if (done.Task.Result == 1) return true;
        if (Marshal.QueryInterface(opPtr, in IidIAsyncInfo, out nint details) >= 0 && details != 0)
        {
            try
            {
                if (CallOutInt32(details, 8, out int error) >= 0)
                    System.Diagnostics.Trace.WriteLine($"WinRT media operation failed: 0x{error:X8}");
            }
            finally { SafeRelease(ref details); }
        }
        return false;
    }

    private static nint GetActivationFactory(string className, Guid iid)
    {
        if (WindowsCreateString(className, (uint)className.Length, out nint hstr) < 0 || hstr == 0) return 0;
        try
        {
            return RoGetActivationFactory(hstr, in iid, out nint factory) >= 0 ? factory : 0;
        }
        finally
        {
            WindowsDeleteString(hstr);
        }
    }

    private static string ConsumeHString(nint hstr)
    {
        try
        {
            nint buf = WindowsGetStringRawBuffer(hstr, out uint len);
            return buf == 0 || len == 0 ? "" : Marshal.PtrToStringUni(buf, (int)len) ?? "";
        }
        finally
        {
            WindowsDeleteString(hstr);
        }
    }

    private static void SafeRelease(ref nint ptr)
    {
        nint p = Interlocked.Exchange(ref ptr, 0);
        if (p != 0) Marshal.Release(p);
    }

    // --- Vtable delegate invokers (zero unsafe code) ---

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnVoid(nint self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnInPtr(nint self, nint arg);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOutPtr(nint self, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOutByte(nint self, out byte result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOutInt32(nint self, out int result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOutUInt32(nint self, out uint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOutInt64(nint self, out long result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnOutUInt64(nint self, out ulong result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnByteOutPtr(nint self, byte arg, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnInt32OutPtr(nint self, int arg, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnUInt32OutPtr(nint self, uint arg, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnInt64OutPtr(nint self, long arg, out nint result);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnAddEvent(nint self, nint handler, out long token);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnRemoveEvent(nint self, long token);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int FnReadAsync(nint self, nint buf, uint count, uint options, out nint op);

    private static nint VtableSlot(nint comPtr, int slot)
    {
        nint vtable = Marshal.ReadIntPtr(comPtr);
        return Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
    }

    private static int CallVoid(nint ptr, int slot) => Marshal.GetDelegateForFunctionPointer<FnVoid>(VtableSlot(ptr, slot))(ptr);
    private static int CallInPtr(nint ptr, int slot, nint arg) => Marshal.GetDelegateForFunctionPointer<FnInPtr>(VtableSlot(ptr, slot))(ptr, arg);
    private static int CallOutPtr(nint ptr, int slot, out nint res) => Marshal.GetDelegateForFunctionPointer<FnOutPtr>(VtableSlot(ptr, slot))(ptr, out res);
    private static int CallOutByte(nint ptr, int slot, out byte res) => Marshal.GetDelegateForFunctionPointer<FnOutByte>(VtableSlot(ptr, slot))(ptr, out res);
    private static int CallOutInt32(nint ptr, int slot, out int res) => Marshal.GetDelegateForFunctionPointer<FnOutInt32>(VtableSlot(ptr, slot))(ptr, out res);
    private static int CallOutUInt32(nint ptr, int slot, out uint res) => Marshal.GetDelegateForFunctionPointer<FnOutUInt32>(VtableSlot(ptr, slot))(ptr, out res);
    private static int CallOutInt64(nint ptr, int slot, out long res) => Marshal.GetDelegateForFunctionPointer<FnOutInt64>(VtableSlot(ptr, slot))(ptr, out res);
    private static int CallOutUInt64(nint ptr, int slot, out ulong res) => Marshal.GetDelegateForFunctionPointer<FnOutUInt64>(VtableSlot(ptr, slot))(ptr, out res);
    private static int CallByteOutPtr(nint ptr, int slot, byte a, out nint res) => Marshal.GetDelegateForFunctionPointer<FnByteOutPtr>(VtableSlot(ptr, slot))(ptr, a, out res);
    private static int CallInt32OutPtr(nint ptr, int slot, int a, out nint res) => Marshal.GetDelegateForFunctionPointer<FnInt32OutPtr>(VtableSlot(ptr, slot))(ptr, a, out res);
    private static int CallUInt32OutPtr(nint ptr, int slot, uint a, out nint res) => Marshal.GetDelegateForFunctionPointer<FnUInt32OutPtr>(VtableSlot(ptr, slot))(ptr, a, out res);
    private static int CallInt64OutPtr(nint ptr, int slot, long a, out nint res) => Marshal.GetDelegateForFunctionPointer<FnInt64OutPtr>(VtableSlot(ptr, slot))(ptr, a, out res);
    private static int CallAddEvent(nint ptr, int slot, nint handler, out long token) => Marshal.GetDelegateForFunctionPointer<FnAddEvent>(VtableSlot(ptr, slot))(ptr, handler, out token);
    private static int CallRemoveEvent(nint ptr, int slot, long token) => Marshal.GetDelegateForFunctionPointer<FnRemoveEvent>(VtableSlot(ptr, slot))(ptr, token);
    private static int CallReadAsync(nint ptr, int slot, nint buf, uint count, uint opts, out nint op) => Marshal.GetDelegateForFunctionPointer<FnReadAsync>(VtableSlot(ptr, slot))(ptr, buf, count, opts, out op);

    [DllImport("combase.dll")] private static extern int RoInitialize(int initType);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint activatableClassId, in Guid iid, out nint factory);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string source, uint length, out nint hstring);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint hstring);
    [DllImport("combase.dll")] private static extern nint WindowsGetStringRawBuffer(nint hstring, out uint length);

    private sealed class WinRtComCallback
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int QiFn(nint self, in Guid riid, out nint ppv);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint AddRefFn(nint self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate uint ReleaseFn(nint self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int InvokeFn(nint self, nint arg1, nint arg2);

        private readonly Guid targetIid;
        private readonly Action<nint, nint> onInvoke;
        private readonly QiFn qiDel;
        private readonly AddRefFn addRefDel;
        private readonly ReleaseFn releaseDel;
        private readonly InvokeFn invokeDel;
        private GCHandle selfPin;
        private nint vtablePtr;
        private nint objPtr;
        private int refCount = 1;

        internal nint ComPtr => objPtr;

        private WinRtComCallback(Guid targetIid, Action<nint, nint> onInvoke)
        {
            this.targetIid = targetIid;
            this.onInvoke = onInvoke;
            qiDel = QueryInterface;
            addRefDel = AddRef;
            releaseDel = Release;
            invokeDel = Invoke;

            vtablePtr = Marshal.AllocHGlobal(IntPtr.Size * 4);
            Marshal.WriteIntPtr(vtablePtr, 0 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(qiDel));
            Marshal.WriteIntPtr(vtablePtr, 1 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(addRefDel));
            Marshal.WriteIntPtr(vtablePtr, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(releaseDel));
            Marshal.WriteIntPtr(vtablePtr, 3 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(invokeDel));

            objPtr = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(objPtr, vtablePtr);
            selfPin = GCHandle.Alloc(this);
        }

        internal static WinRtComCallback Create(Guid iid, Action<nint, nint> onInvoke) => new(iid, onInvoke);

        internal void ReleaseInitialRef() => Release(objPtr);

        private int QueryInterface(nint self, in Guid riid, out nint ppv)
        {
            if (riid == IidIUnknown || riid == IidIAgileObject || riid == targetIid)
            {
                ppv = self;
                AddRef(self);
                return 0;
            }
            ppv = 0;
            return unchecked((int)0x80004002);
        }

        private uint AddRef(nint self) => (uint)Interlocked.Increment(ref refCount);

        private uint Release(nint self)
        {
            int next = Interlocked.Decrement(ref refCount);
            if (next == 0)
            {
                nint o = Interlocked.Exchange(ref objPtr, 0);
                nint v = Interlocked.Exchange(ref vtablePtr, 0);
                if (o != 0) Marshal.FreeHGlobal(o);
                if (v != 0) Marshal.FreeHGlobal(v);
                if (selfPin.IsAllocated) selfPin.Free();
            }
            return (uint)Math.Max(0, next);
        }

        private int Invoke(nint self, nint arg1, nint arg2)
        {
            try { onInvoke(arg1, arg2); }
            catch { }
            return 0;
        }
    }
}
