using Windows.Devices.Geolocation;
using System.Globalization;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace DeskFlow.Services;

internal sealed record CityOption(string Name, string Admin, double Latitude, double Longitude)
{
    internal string DisplayLabel => string.IsNullOrWhiteSpace(Admin) || Admin == Name ? Name : $"{Name} · {Admin}";
}

internal enum WeatherIconKind
{
    ClearDay,
    ClearNight,
    PartlyCloudyDay,
    PartlyCloudyNight,
    Cloudy,
    Fog,
    Rain,
    Snow,
    Thunder,
    Unknown
}

internal enum WeatherStateKind
{
    Unconfigured = 0,
    Loading = 1,
    Ready = 2,
    Failed = 3
}

internal sealed class WeatherSnapshot
{
    public string CityName { get; set; } = "";
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double TemperatureC { get; set; }
    public double ApparentC { get; set; }
    public int HumidityPercent { get; set; }
    public double WindKmh { get; set; }
    public int WeatherCode { get; set; }
    public bool IsDay { get; set; } = true;
    public DateTime FetchedAtUtc { get; set; } = DateTime.UtcNow;
    public string Provider { get; set; } = "";
    public bool IsStale { get; set; }
    public bool IsAutoLocated { get; set; }

    internal string ConditionText => WeatherService.DescribeWmo(WeatherCode);
    internal WeatherIconKind IconKind => WeatherService.MapWmoIcon(WeatherCode, IsDay);
    internal string CompactLabel => $"{ConditionText} {Math.Round(TemperatureC):0}°";
}

internal interface IWeatherFetcher
{
    Task<WeatherSnapshot?> FetchAsync(string cityName, double lat, double lon, CancellationToken ct);
    Task<CityOption?> AutoLocateAsync(CancellationToken ct);
    Task<List<CityOption>> SearchOnlineAsync(string query, CancellationToken ct);
}

/// <summary>
/// Asynchronous weather service with strict privacy defaults (manual city by default, opt-in auto-locate),
/// immediate cancellation on city switches, per-city disk caching, 30-min TTL, and offline graceful fallback.
/// Never blocks the UI thread or throws unhandled exceptions.
/// </summary>
internal sealed class WeatherService : IDisposable
{
    internal static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan[] BackoffSteps =
    [
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromMinutes(30)
    ];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string cacheDir;
    private readonly IWeatherFetcher fetcher;
    private readonly Func<DateTime> utcNow;
    private readonly object sync = new();

    private CancellationTokenSource? inflightCts;
    private Timer? refreshTimer;
    private long requestVersion;
    private int consecutiveFailures;
    private WeatherConfig activeConfig = new();
    private WeatherSnapshot? current;
    private WeatherStateKind currentState = WeatherStateKind.Unconfigured;
    private bool disposed;

    internal event Action<WeatherSnapshot?>? Updated;
    internal event Action<WeatherStateKind, WeatherSnapshot?>? StateChanged;
    internal event Action<CityOption>? AutoLocated;
    internal WeatherSnapshot? Current => current;
    internal WeatherStateKind CurrentState => currentState;

    internal WeatherService(string? cacheDirectory = null, IWeatherFetcher? customFetcher = null, Func<DateTime>? clock = null)
    {
        cacheDir = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeskFlow", "weather_cache");
        fetcher = customFetcher ?? new DefaultWeatherFetcher();
        utcNow = clock ?? (() => DateTime.UtcNow);
    }

    internal void Start(WeatherConfig config)
    {
        ApplyConfig(config, forceRefresh: false);
    }

    internal Task ApplyConfigAsync(WeatherConfig config, bool forceRefresh = false)
    {
        ApplyConfig(config, forceRefresh, out var task);
        return task;
    }

    internal void ApplyConfig(WeatherConfig config, bool forceRefresh = false) =>
        ApplyConfig(config, forceRefresh, out _);

    private void ApplyConfig(WeatherConfig config, bool forceRefresh, out Task refreshTask)
    {
        CancellationTokenSource cts;
        long version;
        WeatherConfig snapshotConfig = new()
        {
            CityName = config.CityName?.Trim() ?? "",
            Latitude = config.Latitude,
            Longitude = config.Longitude,
            AutoLocate = config.AutoLocate,
            LastAutoCityName = config.WindowsLocation ? config.LastAutoCityName?.Trim() : null,
            WindowsLocation = config.WindowsLocation,
            LastAutoLatitude = config.LastAutoLatitude,
            LastAutoLongitude = config.LastAutoLongitude,
            ShowCityName = config.ShowCityName,
            ShowDate = config.ShowDate,
            ShowWeekday = config.ShowWeekday
        };

        lock (sync)
        {
            if (disposed) { refreshTask = Task.CompletedTask; return; }
            activeConfig = snapshotConfig;
            CancelInflightLocked();
            refreshTimer?.Dispose();
            refreshTimer = null;
            consecutiveFailures = 0;

            version = ++requestVersion;
            cts = new CancellationTokenSource();
            inflightCts = cts;
        }

        // P1-8 Privacy invariant: if no city is configured and AutoLocate is OFF, make ZERO network calls.
        if (string.IsNullOrWhiteSpace(snapshotConfig.CityName) && !snapshotConfig.AutoLocate)
        {
            PublishIfCurrent(version, WeatherStateKind.Unconfigured, null);
            refreshTask = Task.CompletedTask;
            return;
        }

        // AutoLocate mode: show last known auto-located city & cached weather immediately, then refresh in background.
        if (snapshotConfig.AutoLocate && string.IsNullOrWhiteSpace(snapshotConfig.CityName))
        {
            WeatherSnapshot? autoCached = null;
            string? lastCity = snapshotConfig.LastAutoCityName;
            double? lastLat = snapshotConfig.LastAutoLatitude;
            double? lastLon = snapshotConfig.LastAutoLongitude;

            if (string.IsNullOrWhiteSpace(lastCity))
            {
                var diskAuto = ReadAutoLastCity();
                if (diskAuto is not null)
                {
                    lastCity = diskAuto.Name;
                    lastLat = diskAuto.Latitude;
                    lastLon = diskAuto.Longitude;
                }
            }

            if (!string.IsNullOrWhiteSpace(lastCity))
            {
                string normalizedLast = NormalizeCityDisplayName(lastCity, lastLat, lastLon);
                autoCached = ReadCache(normalizedLast, lastLat, lastLon)
                    ?? (!string.Equals(normalizedLast, lastCity, StringComparison.Ordinal) ? ReadCache(lastCity, lastLat, lastLon) : null);
                if (autoCached is not null)
                {
                    autoCached.CityName = NormalizeCityDisplayName(autoCached.CityName, autoCached.Latitude, autoCached.Longitude);
                    autoCached.IsAutoLocated = true;
                    // A recent forecast does not establish that the user is still there.
                    autoCached.IsStale = true;
                    PublishIfCurrent(version, WeatherStateKind.Ready, autoCached);
                }
            }

            if (autoCached is null)
                PublishIfCurrent(version, WeatherStateKind.Loading, null);

            refreshTask = Task.Run(() => RefreshAsync(snapshotConfig, autoCached, version, cts.Token));
            return;
        }

        // Manual city mode: resolve built-in coordinates if city name is set without lat/lon
        if (!string.IsNullOrWhiteSpace(snapshotConfig.CityName) &&
            (snapshotConfig.Latitude is null || snapshotConfig.Longitude is null))
        {
            string normalized = NormalizeCityDisplayName(snapshotConfig.CityName);
            var matched = BuiltInCities.FirstOrDefault(c =>
                string.Equals(c.Name, normalized, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                snapshotConfig.CityName = matched.Name;
                snapshotConfig.Latitude = matched.Latitude;
                snapshotConfig.Longitude = matched.Longitude;
            }
        }

        // Instant per-city cache read
        WeatherSnapshot? cached = null;
        if (!string.IsNullOrWhiteSpace(snapshotConfig.CityName))
        {
            cached = ReadCache(snapshotConfig.CityName, snapshotConfig.Latitude, snapshotConfig.Longitude);
            if (cached is not null)
            {
                cached.CityName = NormalizeCityDisplayName(cached.CityName, cached.Latitude, cached.Longitude);
                bool stale = utcNow() - cached.FetchedAtUtc >= CacheTtl;
                cached.IsStale = stale;
                PublishIfCurrent(version, WeatherStateKind.Ready, cached);
                if (!forceRefresh && !stale)
                {
                    var remaining = CacheTtl - (utcNow() - cached.FetchedAtUtc);
                    ScheduleNext(version, remaining < TimeSpan.FromSeconds(15) ? TimeSpan.FromSeconds(15) : remaining);
                    refreshTask = Task.CompletedTask;
                    return;
                }
            }
            else
            {
                PublishIfCurrent(version, WeatherStateKind.Loading, null);
            }
        }

        refreshTask = Task.Run(() => RefreshAsync(snapshotConfig, cached, version, cts.Token));
    }

    internal Task RefreshNowAsync() => ApplyConfigAsync(activeConfig, forceRefresh: true);

    internal async Task<List<CityOption>> SearchCitiesAsync(string query, CancellationToken ct = default)
    {
        string q = query?.Trim() ?? "";
        var local = SearchBuiltIn(q);
        if (string.IsNullOrWhiteSpace(q)) return local.Take(24).ToList();

        var merged = new List<CityOption>(local);
        try
        {
            var online = await fetcher.SearchOnlineAsync(q, ct);
            foreach (var c in online)
            {
                if (!merged.Any(m => string.Equals(m.Name, c.Name, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs(m.Latitude - c.Latitude) < 0.25 && Math.Abs(m.Longitude - c.Longitude) < 0.25))
                    merged.Add(c);
            }
        }
        catch { /* offline fallback uses local catalog cleanly */ }
        return merged.Take(24).ToList();
    }

    internal static List<CityOption> SearchBuiltIn(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return BuiltInCities.ToList();
        return BuiltInCities
            .Where(c => c.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        c.Admin.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private async Task RefreshAsync(WeatherConfig cfg, WeatherSnapshot? fallbackCache, long version, CancellationToken ct)
    {
        try
        {
            string city = cfg.CityName;
            double? lat = cfg.Latitude;
            double? lon = cfg.Longitude;
            bool isAuto = string.IsNullOrWhiteSpace(city) && cfg.AutoLocate;

            if (isAuto)
            {
                var located = await fetcher.AutoLocateAsync(ct);
                if (ct.IsCancellationRequested || !IsCurrentVersion(version)) return;
                if (located is not null)
                {
                    city = NormalizeCityDisplayName(located.Name, located.Latitude, located.Longitude);
                    lat = located.Latitude;
                    lon = located.Longitude;
                    var normalizedOption = located with { Name = city };
                    WriteAutoLastCity(normalizedOption);
                    if (IsCurrentVersion(version))
                    {
                        lock (sync)
                        {
                            if (requestVersion == version)
                            {
                                activeConfig.WindowsLocation = true;
                                activeConfig.LastAutoCityName = city;
                                activeConfig.LastAutoLatitude = lat;
                                activeConfig.LastAutoLongitude = lon;
                            }
                        }
                        AutoLocated?.Invoke(normalizedOption);
                    }
                    fallbackCache = ReadCache(city, lat, lon);
                }
            }
            else if (!string.IsNullOrWhiteSpace(city) && (lat is null || lon is null))
            {
                var matches = await fetcher.SearchOnlineAsync(city, ct);
                if (ct.IsCancellationRequested || !IsCurrentVersion(version)) return;
                var first = matches.FirstOrDefault();
                if (first is not null)
                {
                    lat = first.Latitude;
                    lon = first.Longitude;
                }
            }

            if (string.IsNullOrWhiteSpace(city) || lat is null || lon is null)
            {
                HandleFailure(fallbackCache, version);
                return;
            }

            string displayCity = NormalizeCityDisplayName(city, lat, lon);
            var live = await fetcher.FetchAsync(displayCity, lat.Value, lon.Value, ct);
            if (ct.IsCancellationRequested || !IsCurrentVersion(version)) return;

            if (live is not null)
            {
                live.CityName = displayCity;
                live.Latitude = lat.Value;
                live.Longitude = lon.Value;
                live.IsStale = false;
                live.IsAutoLocated = isAuto;
                if (live.FetchedAtUtc == default) live.FetchedAtUtc = utcNow();
                WriteCache(live);
                lock (sync) consecutiveFailures = 0;
                PublishIfCurrent(version, WeatherStateKind.Ready, live);
                ScheduleNext(version, CacheTtl);
            }
            else
            {
                HandleFailure(fallbackCache, version);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch
        {
            if (!ct.IsCancellationRequested) HandleFailure(fallbackCache, version);
        }
    }

    private void HandleFailure(WeatherSnapshot? fallbackCache, long version)
    {
        if (!IsCurrentVersion(version)) return;
        if (fallbackCache is not null)
        {
            fallbackCache.IsStale = true;
            PublishIfCurrent(version, WeatherStateKind.Ready, fallbackCache);
        }
        else
        {
            // Never stay stuck indefinitely in "定位中…": transition explicitly to Failed so UI shows "选择城市".
            PublishIfCurrent(version, WeatherStateKind.Failed, null);
        }
        int step;
        lock (sync)
        {
            step = Math.Min(consecutiveFailures, BackoffSteps.Length - 1);
            consecutiveFailures++;
        }
        ScheduleNext(version, BackoffSteps[step]);
    }

    private void ScheduleNext(long version, TimeSpan delay)
    {
        lock (sync)
        {
            if (disposed || requestVersion != version) return;
            refreshTimer?.Dispose();
            refreshTimer = new Timer(_ =>
            {
                WeatherConfig cfg;
                CancellationToken token;
                WeatherSnapshot? existing;
                lock (sync)
                {
                    if (disposed || requestVersion != version || inflightCts is null) return;
                    cfg = activeConfig;
                    token = inflightCts.Token;
                    existing = current;
                }
                var cache = !string.IsNullOrWhiteSpace(cfg.CityName)
                    ? ReadCache(cfg.CityName, cfg.Latitude, cfg.Longitude)
                    : (existing ?? (!string.IsNullOrWhiteSpace(cfg.LastAutoCityName)
                        ? ReadCache(cfg.LastAutoCityName, cfg.LastAutoLatitude, cfg.LastAutoLongitude)
                        : null));
                _ = Task.Run(() => RefreshAsync(cfg, cache, version, token));
            }, null, delay, Timeout.InfiniteTimeSpan);
        }
    }

    private bool IsCurrentVersion(long version)
    {
        lock (sync) return !disposed && requestVersion == version;
    }

    private void PublishIfCurrent(long version, WeatherStateKind state, WeatherSnapshot? snapshot)
    {
        lock (sync)
        {
            if (disposed || requestVersion != version) return;
            currentState = state;
            current = snapshot;
        }
        Updated?.Invoke(snapshot);
        StateChanged?.Invoke(state, snapshot);
    }

    private CityOption? ReadAutoLastCity()
    {
        try
        {
            string path = Path.Combine(cacheDir, "windows_last_city.json");
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<CityOption>(File.ReadAllText(path));
        }
        catch { return null; }
    }

    private void WriteAutoLastCity(CityOption city)
    {
        try
        {
            Directory.CreateDirectory(cacheDir);
            string path = Path.Combine(cacheDir, "windows_last_city.json");
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(city, JsonOptions));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    /// <summary>
    /// Maps well-known English/pinyin city names to Chinese using the built-in city catalog and reliable aliases.
    /// Preserves the original name whenever no reliable mapping exists (never guesses or makes extra network calls).
    /// </summary>
    internal static string NormalizeCityDisplayName(string? rawName, double? lat = null, double? lon = null)
    {
        string trimmed = rawName?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(trimmed)) return "";
        if (trimmed == "附近") return I18n.T("weather.nearby");
        if (!I18n.IsChinese) return trimmed;

        var exact = BuiltInCities.FirstOrDefault(c =>
            string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact.Name;

        string candidate = trimmed;
        if (candidate.EndsWith(" City", StringComparison.OrdinalIgnoreCase))
            candidate = candidate[..^5].Trim();
        else if (candidate.EndsWith(" Shi", StringComparison.OrdinalIgnoreCase))
            candidate = candidate[..^4].Trim();

        if (ReliableCityAliases.TryGetValue(candidate, out var zhName))
        {
            if (lat.HasValue && lon.HasValue)
            {
                var builtIn = BuiltInCities.FirstOrDefault(c => c.Name == zhName);
                if (builtIn is not null)
                {
                    double dLat = Math.Abs(builtIn.Latitude - lat.Value);
                    double dLon = Math.Abs(builtIn.Longitude - lon.Value);
                    if (dLat > 2.5 || dLon > 2.5)
                        return trimmed; // Ambiguous namesake in a different region — keep original name
                }
            }
            return zhName;
        }

        return trimmed;
    }

    private static readonly Dictionary<string, string> ReliableCityAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Beijing"] = "北京", ["Peking"] = "北京",
        ["Shanghai"] = "上海",
        ["Guangzhou"] = "广州", ["Canton"] = "广州",
        ["Shenzhen"] = "深圳",
        ["Wuhan"] = "武汉",
        ["Chengdu"] = "成都",
        ["Hangzhou"] = "杭州",
        ["Chongqing"] = "重庆",
        ["Nanjing"] = "南京",
        ["Xi'an"] = "西安", ["Xian"] = "西安", ["Xi’an"] = "西安",
        ["Suzhou"] = "苏州",
        ["Tianjin"] = "天津",
        ["Changsha"] = "长沙",
        ["Zhengzhou"] = "郑州",
        ["Qingdao"] = "青岛",
        ["Hefei"] = "合肥",
        ["Ningbo"] = "宁波",
        ["Xiamen"] = "厦门",
        ["Fuzhou"] = "福州",
        ["Jinan"] = "济南",
        ["Wuxi"] = "无锡",
        ["Dongguan"] = "东莞",
        ["Foshan"] = "佛山",
        ["Shenyang"] = "沈阳",
        ["Dalian"] = "大连",
        ["Harbin"] = "哈尔滨",
        ["Changchun"] = "长春",
        ["Kunming"] = "昆明",
        ["Guiyang"] = "贵阳",
        ["Nanning"] = "南宁",
        ["Nanchang"] = "南昌",
        ["Taiyuan"] = "太原",
        ["Shijiazhuang"] = "石家庄",
        ["Lanzhou"] = "兰州",
        ["Hohhot"] = "呼和浩特",
        ["Urumqi"] = "乌鲁木齐", ["Ürümqi"] = "乌鲁木齐",
        ["Yinchuan"] = "银川",
        ["Xining"] = "西宁",
        ["Lhasa"] = "拉萨",
        ["Haikou"] = "海口",
        ["Sanya"] = "三亚",
        ["Zhuhai"] = "珠海",
        ["Wenzhou"] = "温州",
        ["Changzhou"] = "常州",
        ["Quanzhou"] = "泉州",
        ["Nantong"] = "南通",
        ["Jiaxing"] = "嘉兴",
        ["Shaoxing"] = "绍兴",
        ["Jinhua"] = "金华",
        ["Yantai"] = "烟台",
        ["Xuzhou"] = "徐州",
        ["Yangzhou"] = "扬州",
        ["Luoyang"] = "洛阳",
        ["Yichang"] = "宜昌",
        ["Xiangyang"] = "襄阳",
        ["Mianyang"] = "绵阳",
        ["Wuhu"] = "芜湖",
        ["Guilin"] = "桂林",
        ["Hong Kong"] = "香港",
        ["Macau"] = "澳门", ["Macao"] = "澳门",
        ["Taipei"] = "台北",
        ["Tokyo"] = "东京",
        ["Singapore"] = "新加坡",
        ["Seoul"] = "首尔",
        ["London"] = "伦敦",
        ["New York"] = "纽约",
        ["Los Angeles"] = "洛杉矶",
        ["Sydney"] = "悉尼"
    };

    internal string CachePathFor(string cityName, double? lat, double? lon)
    {
        string key = lat.HasValue && lon.HasValue
            ? $"{cityName.Trim().ToLowerInvariant()}_{lat.Value:F2}_{lon.Value:F2}"
            : cityName.Trim().ToLowerInvariant();
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        return Path.Combine(cacheDir, $"city_{hash}.json");
    }

    private WeatherSnapshot? ReadCache(string cityName, double? lat, double? lon)
    {
        try
        {
            string path = CachePathFor(cityName, lat, lon);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<WeatherSnapshot>(File.ReadAllText(path));
        }
        catch { return null; }
    }

    private void WriteCache(WeatherSnapshot snapshot)
    {
        try
        {
            Directory.CreateDirectory(cacheDir);
            string path = CachePathFor(snapshot.CityName, snapshot.Latitude, snapshot.Longitude);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOptions));
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }

    private void CancelInflightLocked()
    {
        try { inflightCts?.Cancel(); } catch { }
        try { inflightCts?.Dispose(); } catch { }
        inflightCts = null;
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            CancelInflightLocked();
            refreshTimer?.Dispose();
            refreshTimer = null;
        }
    }

    internal static string DescribeWmo(int code) => code switch
    {
        0 => I18n.T("weather.wmo.clear"),
        1 => I18n.T("weather.wmo.mostly_clear"),
        2 => I18n.T("weather.wmo.partly_cloudy"),
        3 => I18n.T("weather.wmo.overcast"),
        45 or 48 => I18n.T("weather.wmo.fog"),
        51 or 53 or 55 => I18n.T("weather.wmo.drizzle"),
        56 or 57 => I18n.T("weather.wmo.freezing_rain"),
        61 => I18n.T("weather.wmo.light_rain"),
        63 => I18n.T("weather.wmo.moderate_rain"),
        65 => I18n.T("weather.wmo.heavy_rain"),
        66 or 67 => I18n.T("weather.wmo.freezing_rain"),
        71 => I18n.T("weather.wmo.light_snow"),
        73 => I18n.T("weather.wmo.moderate_snow"),
        75 => I18n.T("weather.wmo.heavy_snow"),
        77 => I18n.T("weather.wmo.snow_grains"),
        80 or 81 or 82 => I18n.T("weather.wmo.showers"),
        85 or 86 => I18n.T("weather.wmo.snow_showers"),
        95 or 96 or 99 => I18n.T("weather.wmo.thunderstorm"),
        _ => I18n.T("weather.wmo.partly_cloudy")
    };

    internal static WeatherIconKind MapWmoIcon(int code, bool isDay) => code switch
    {
        0 or 1 => isDay ? WeatherIconKind.ClearDay : WeatherIconKind.ClearNight,
        2 => isDay ? WeatherIconKind.PartlyCloudyDay : WeatherIconKind.PartlyCloudyNight,
        3 => WeatherIconKind.Cloudy,
        45 or 48 => WeatherIconKind.Fog,
        >= 51 and <= 67 or 80 or 81 or 82 => WeatherIconKind.Rain,
        >= 71 and <= 77 or 85 or 86 => WeatherIconKind.Snow,
        >= 95 => WeatherIconKind.Thunder,
        _ => WeatherIconKind.Unknown
    };

    private sealed class DefaultWeatherFetcher : IWeatherFetcher
    {
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("DeskLattice/0.2");
            return client;
        }

        public async Task<WeatherSnapshot?> FetchAsync(string cityName, double lat, double lon, CancellationToken ct)
        {
            var primary = await TryOpenMeteoAsync(cityName, lat, lon, ct);
            if (primary is not null) return primary;
            return await TryWttrFallbackAsync(cityName, lat, lon, ct);
        }

        private static async Task<WeatherSnapshot?> TryOpenMeteoAsync(string cityName, double lat, double lon, CancellationToken ct)
        {
            try
            {
                string url = string.Format(CultureInfo.InvariantCulture,
                    "https://api.open-meteo.com/v1/forecast?latitude={0:F4}&longitude={1:F4}&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,is_day&timezone=auto",
                    lat, lon);
                using var resp = await Http.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode) return null;
                using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (!doc.RootElement.TryGetProperty("current", out var cur)) return null;

                return new WeatherSnapshot
                {
                    CityName = cityName,
                    Latitude = lat,
                    Longitude = lon,
                    TemperatureC = cur.TryGetProperty("temperature_2m", out var t) ? t.GetDouble() : 0,
                    ApparentC = cur.TryGetProperty("apparent_temperature", out var a) ? a.GetDouble() : 0,
                    HumidityPercent = cur.TryGetProperty("relative_humidity_2m", out var h) ? h.GetInt32() : 0,
                    WindKmh = cur.TryGetProperty("wind_speed_10m", out var w) ? w.GetDouble() : 0,
                    WeatherCode = cur.TryGetProperty("weather_code", out var c) ? c.GetInt32() : 2,
                    IsDay = !cur.TryGetProperty("is_day", out var d) || d.GetInt32() == 1,
                    FetchedAtUtc = DateTime.UtcNow,
                    Provider = "Open-Meteo"
                };
            }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        private static async Task<WeatherSnapshot?> TryWttrFallbackAsync(string cityName, double lat, double lon, CancellationToken ct)
        {
            try
            {
                string query = string.Format(CultureInfo.InvariantCulture, "{0:F3},{1:F3}", lat, lon);
                using var resp = await Http.GetAsync($"https://wttr.in/{Uri.EscapeDataString(query)}?format=j1", ct);
                if (!resp.IsSuccessStatusCode) return null;
                using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (!doc.RootElement.TryGetProperty("current_condition", out var arr) || arr.GetArrayLength() == 0) return null;
                var cur = arr[0];
                double temp = double.TryParse(cur.GetProperty("temp_C").GetString(), CultureInfo.InvariantCulture, out var tv) ? tv : 0;
                double feels = double.TryParse(cur.GetProperty("FeelsLikeC").GetString(), CultureInfo.InvariantCulture, out var fv) ? fv : temp;
                int hum = int.TryParse(cur.GetProperty("humidity").GetString(), out var hv) ? hv : 0;
                double wind = double.TryParse(cur.GetProperty("windspeedKmph").GetString(), CultureInfo.InvariantCulture, out var wv) ? wv : 0;
                int wwo = int.TryParse(cur.GetProperty("weatherCode").GetString(), out var cv) ? cv : 116;
                int hour = DateTime.Now.Hour;

                return new WeatherSnapshot
                {
                    CityName = cityName,
                    Latitude = lat,
                    Longitude = lon,
                    TemperatureC = temp,
                    ApparentC = feels,
                    HumidityPercent = hum,
                    WindKmh = wind,
                    WeatherCode = MapWwoToWmo(wwo),
                    IsDay = hour is >= 6 and < 19,
                    FetchedAtUtc = DateTime.UtcNow,
                    Provider = "wttr.in"
                };
            }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        public async Task<CityOption?> AutoLocateAsync(CancellationToken ct)
        {
            try
            {
                var locator = new Geolocator { DesiredAccuracyInMeters = 1000 };
                var position = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10))
                    .AsTask(ct).ConfigureAwait(false);
                var c = position.Coordinate;
                var point = c.Point.Position;
                return ResolveLocation(c.PositionSource, point.Latitude, point.Longitude, c.Accuracy,
                    DateTimeOffset.UtcNow - c.Timestamp);
            }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        public async Task<List<CityOption>> SearchOnlineAsync(string query, CancellationToken ct)
        {
            var list = new List<CityOption>();
            try
            {
                string geoLang = I18n.CurrentCode switch
                {
                    "zh-CN" or "zh-TW" => "zh",
                    "ja-JP" => "ja",
                    "ko-KR" => "ko",
                    "de-DE" => "de",
                    "fr-FR" => "fr",
                    "es-ES" => "es",
                    "pt-BR" => "pt",
                    "ru-RU" => "ru",
                    _ => "en"
                };
                string url = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query)}&count=10&language={geoLang}&format=json";
                using var resp = await Http.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode) return list;
                using var stream = await resp.Content.ReadAsStreamAsync(ct);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                if (!doc.RootElement.TryGetProperty("results", out var results)) return list;
                foreach (var item in results.EnumerateArray())
                {
                    string name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    string admin = item.TryGetProperty("admin1", out var a) ? a.GetString() ?? "" : "";
                    string country = item.TryGetProperty("country", out var co) ? co.GetString() ?? "" : "";
                    double lat = item.GetProperty("latitude").GetDouble();
                    double lon = item.GetProperty("longitude").GetDouble();
                    list.Add(new CityOption(name, string.IsNullOrWhiteSpace(admin) ? country : admin, lat, lon));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
            return list;
        }

        private static int MapWwoToWmo(int wwo) => wwo switch
        {
            113 => 0,
            116 => 2,
            119 or 122 => 3,
            143 or 248 or 260 => 45,
            176 or 263 or 266 or 293 or 296 or 353 => 61,
            299 or 302 or 305 or 308 or 356 or 359 => 63,
            179 or 227 or 230 or 323 or 326 or 329 or 332 or 335 or 338 or 368 or 371 => 73,
            200 or 386 or 389 or 392 or 395 => 95,
            _ => 2
        };
    }

    private static readonly Lazy<CityOption[]> LocationPoints = new(LoadLocationPoints);

    private static CityOption[] LoadLocationPoints()
    {
        using var stream = typeof(WeatherService).Assembly.GetManifestResourceStream("CityPoints.csv");
        if (stream is null) return BuiltInCities.ToArray();
        using var reader = new StreamReader(stream);
        var points = BuiltInCities.ToList();
        while (reader.ReadLine() is { } row)
        {
            var fields = row.Split(',');
            if (fields.Length == 3 && double.TryParse(fields[1], CultureInfo.InvariantCulture, out double lat)
                && double.TryParse(fields[2], CultureInfo.InvariantCulture, out double lon))
                points.Add(new CityOption(fields[0], "", lat, lon));
        }
        return points.ToArray();
    }

    // Use a coarse weather grid even if Windows returns a precise point. Never send the raw fix.
    internal static CityOption? ResolveLocation(PositionSource source, double lat, double lon, double accuracy, TimeSpan age)
    {
        if (source is not (PositionSource.Satellite or PositionSource.WiFi or PositionSource.Cellular) ||
            !(accuracy is > 0 and <= 5000) || !(lat is >= -90 and <= 90) || !(lon is >= -180 and <= 180) ||
            age > TimeSpan.FromMinutes(10) || age < TimeSpan.FromMinutes(-1)) return null;

        double DistanceKm(CityOption city)
        {
            double y = city.Latitude - lat;
            double x = (city.Longitude - lon) * Math.Cos(lat * Math.PI / 180);
            return Math.Sqrt(x * x + y * y) * 111.2;
        }
        var near = LocationPoints.Value.Where(c => Math.Abs(c.Latitude - lat) < 0.35)
            .Select(c => (City: c, Km: DistanceKm(c))).OrderBy(c => c.Km)
            .DistinctBy(c => c.City.Name).Take(2).ToArray();
        double uncertainty = accuracy / 1000;
        bool clear = near.Length > 0 && near[0].Km + uncertainty <= 16 &&
            (near.Length == 1 || near[1].Km - near[0].Km > 2 * uncertainty + 1);
        return new CityOption(clear ? near[0].City.Name : "附近", clear ? near[0].City.Admin : "",
            Math.Round(lat * 20) / 20, Math.Round(lon * 20) / 20);
    }

    internal static readonly IReadOnlyList<CityOption> BuiltInCities =
    [
        new("北京", "北京", 39.9042, 116.4074),
        new("上海", "上海", 31.2304, 121.4737),
        new("广州", "广东", 23.1291, 113.2644),
        new("深圳", "广东", 22.5431, 114.0579),
        new("武汉", "湖北", 30.5928, 114.3055),
        new("成都", "四川", 30.5728, 104.0668),
        new("杭州", "浙江", 30.2741, 120.1551),
        new("重庆", "重庆", 29.5630, 106.5516),
        new("南京", "江苏", 32.0603, 118.7969),
        new("西安", "陕西", 34.3416, 108.9398),
        new("苏州", "江苏", 31.2989, 120.5853),
        new("天津", "天津", 39.0842, 117.2009),
        new("长沙", "湖南", 28.2282, 112.9388),
        new("郑州", "河南", 34.7466, 113.6254),
        new("青岛", "山东", 36.0671, 120.3826),
        new("合肥", "安徽", 31.8206, 117.2272),
        new("宁波", "浙江", 29.8683, 121.5440),
        new("厦门", "福建", 24.4798, 118.0894),
        new("福州", "福建", 26.0745, 119.2965),
        new("济南", "山东", 36.6512, 117.1201),
        new("无锡", "江苏", 31.4912, 120.3119),
        new("东莞", "广东", 23.0207, 113.7518),
        new("佛山", "广东", 23.0215, 113.1214),
        new("沈阳", "辽宁", 41.8057, 123.4315),
        new("大连", "辽宁", 38.9140, 121.6147),
        new("哈尔滨", "黑龙江", 45.8038, 126.5350),
        new("长春", "吉林", 43.8171, 125.3235),
        new("昆明", "云南", 25.0389, 102.7183),
        new("贵阳", "贵州", 26.6470, 106.6302),
        new("南宁", "广西", 22.8170, 108.3665),
        new("南昌", "江西", 28.6820, 115.8579),
        new("太原", "山西", 37.8706, 112.5489),
        new("石家庄", "河北", 38.0428, 114.5149),
        new("兰州", "甘肃", 36.0611, 103.8343),
        new("呼和浩特", "内蒙古", 40.8424, 111.7492),
        new("乌鲁木齐", "新疆", 43.8256, 87.6168),
        new("银川", "宁夏", 38.4872, 106.2309),
        new("西宁", "青海", 36.6171, 101.7782),
        new("拉萨", "西藏", 29.6500, 91.1000),
        new("海口", "海南", 20.0440, 110.1999),
        new("三亚", "海南", 18.2528, 109.5120),
        new("珠海", "广东", 22.2707, 113.5767),
        new("温州", "浙江", 28.0006, 120.6994),
        new("常州", "江苏", 31.8112, 119.9741),
        new("泉州", "福建", 24.8741, 118.6757),
        new("南通", "江苏", 31.9802, 120.8943),
        new("嘉兴", "浙江", 30.7468, 120.7555),
        new("绍兴", "浙江", 30.0303, 120.5802),
        new("金华", "浙江", 29.0791, 119.6474),
        new("烟台", "山东", 37.4638, 121.4479),
        new("徐州", "江苏", 34.2044, 117.2841),
        new("扬州", "江苏", 32.3942, 119.4129),
        new("洛阳", "河南", 34.6197, 112.4540),
        new("宜昌", "湖北", 30.6919, 111.2865),
        new("襄阳", "湖北", 32.0089, 112.1224),
        new("绵阳", "四川", 31.4675, 104.6791),
        new("芜湖", "安徽", 31.3529, 118.4329),
        new("桂林", "广西", 25.2740, 110.2993),
        new("香港", "香港", 22.3193, 114.1694),
        new("澳门", "澳门", 22.1987, 113.5439),
        new("台北", "台湾", 25.0330, 121.5654),
        new("东京", "日本", 35.6762, 139.6503),
        new("新加坡", "新加坡", 1.3521, 103.8198),
        new("首尔", "韩国", 37.5665, 126.9780),
        new("伦敦", "英国", 51.5072, -0.1276),
        new("纽约", "美国", 40.7128, -74.0060),
        new("洛杉矶", "美国", 34.0522, -118.2437),
        new("悉尼", "澳大利亚", -33.8688, 151.2093)
    ];
}
