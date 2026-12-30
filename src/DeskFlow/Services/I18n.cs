using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace DeskFlow.Services;

internal sealed record LanguageInfo(string Code, string NativeName, string EnglishName, string LibreTranslateCode);

/// <summary>
/// Unified embedded-JSON localization manager for DeskLattice UI.
/// Supports 10 built-in locales with automatic Windows system language detection,
/// English fallback for unsupported locales, instant live switching, and built-in vs custom category resolution.
/// </summary>
internal static class I18n
{
    internal const string AutoCode = "auto";
    internal const string FallbackCode = "en-US";

    internal static readonly IReadOnlyList<LanguageInfo> SupportedLanguages =
    [
        new("zh-CN", "简体中文", "Simplified Chinese", "zh"),
        new("zh-TW", "繁體中文", "Traditional Chinese", "zt"),
        new("en-US", "English", "English", "en"),
        new("ja-JP", "日本語", "Japanese", "ja"),
        new("ko-KR", "한국어", "Korean", "ko"),
        new("de-DE", "Deutsch", "German", "de"),
        new("fr-FR", "Français", "French", "fr"),
        new("es-ES", "Español", "Spanish", "es"),
        new("pt-BR", "Português", "Brazilian Portuguese", "pt"),
        new("ru-RU", "Русский", "Russian", "ru")
    ];

    private static readonly Dictionary<string, LanguageInfo> ByCode =
        SupportedLanguages.ToDictionary(l => l.Code, StringComparer.OrdinalIgnoreCase);

    private static readonly Lazy<Dictionary<string, IReadOnlyDictionary<string, string>>> Catalogs = new(LoadAllCatalogs);
    private static readonly Lazy<Dictionary<string, HashSet<string>>> BuiltInCategoryDefaults = new(BuildCategoryDefaultSets);

    private static readonly object Sync = new();
    private static string? configuredSetting;
    private static string activeCode = ResolveLanguage(null);
    private static CultureInfo activeCulture = SafeCulture(activeCode);

    internal static event Action? LanguageChanged;

    internal static string? ConfiguredSetting { get { lock (Sync) return configuredSetting; } }
    internal static string CurrentCode { get { lock (Sync) return activeCode; } }
    internal static CultureInfo CurrentCulture { get { lock (Sync) return activeCulture; } }
    internal static bool IsChinese => CurrentCode is "zh-CN" or "zh-TW";

    internal static LanguageInfo CurrentLanguage =>
        ByCode.TryGetValue(CurrentCode, out var info) ? info : ByCode[FallbackCode];

    internal static LanguageInfo GetLanguageInfo(string? code)
    {
        string resolved = NormalizeExactCode(code) ?? CurrentCode;
        return ByCode.TryGetValue(resolved, out var info) ? info : ByCode[FallbackCode];
    }

    internal static string? NormalizeExactCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        string trimmed = code.Trim();
        if (trimmed.Equals(AutoCode, StringComparison.OrdinalIgnoreCase)) return null;
        return ByCode.TryGetValue(trimmed, out var info) ? info.Code : null;
    }

    internal static string ResolveLanguage(string? configured, CultureInfo? systemCulture = null)
    {
        if (NormalizeExactCode(configured) is { } exact)
            return exact;
        return ResolveSystemCulture(systemCulture ?? CultureInfo.CurrentUICulture);
    }

    internal static string ResolveSystemCulture(CultureInfo culture)
    {
        string name = culture?.Name ?? "";
        if (string.IsNullOrWhiteSpace(name)) return FallbackCode;
        if (ByCode.TryGetValue(name, out var direct)) return direct.Code;

        string lower = name.ToLowerInvariant();
        if (lower.StartsWith("zh", StringComparison.Ordinal))
        {
            if (lower.Contains("hant") || lower.Contains("-tw") || lower.Contains("-hk") || lower.Contains("-mo"))
                return "zh-TW";
            return "zh-CN";
        }
        if (lower.StartsWith("en", StringComparison.Ordinal)) return "en-US";
        if (lower.StartsWith("ja", StringComparison.Ordinal)) return "ja-JP";
        if (lower.StartsWith("ko", StringComparison.Ordinal)) return "ko-KR";
        if (lower.StartsWith("de", StringComparison.Ordinal)) return "de-DE";
        if (lower.StartsWith("fr", StringComparison.Ordinal)) return "fr-FR";
        if (lower.StartsWith("es", StringComparison.Ordinal)) return "es-ES";
        if (lower.StartsWith("pt", StringComparison.Ordinal)) return "pt-BR";
        if (lower.StartsWith("ru", StringComparison.Ordinal)) return "ru-RU";
        return FallbackCode;
    }

    internal static void Initialize(string? configured, CultureInfo? systemCulture = null) =>
        SetLanguage(configured, notify: false, systemCulture: systemCulture);

    internal static bool SetLanguage(string? configured, bool notify = true, CultureInfo? systemCulture = null)
    {
        string? normalizedSetting = NormalizeExactCode(configured);
        string resolved = ResolveLanguage(normalizedSetting, systemCulture);
        bool changed;
        lock (Sync)
        {
            changed = !string.Equals(activeCode, resolved, StringComparison.Ordinal) ||
                      !string.Equals(configuredSetting, normalizedSetting, StringComparison.Ordinal);
            configuredSetting = normalizedSetting;
            activeCode = resolved;
            activeCulture = SafeCulture(resolved);
        }
        if (changed && notify)
            LanguageChanged?.Invoke();
        return changed;
    }

    internal static string T(string key) => Lookup(CurrentCode, key);

    internal static string TFor(string localeCode, string key) => Lookup(NormalizeExactCode(localeCode) ?? FallbackCode, key);

    internal static string F(string key, params object?[] args)
    {
        string template = T(key);
        try { return string.Format(CurrentCulture, template, args); }
        catch (FormatException) { return template; }
    }

    internal static IReadOnlyDictionary<string, string> GetCatalog(string code)
    {
        string norm = NormalizeExactCode(code) ?? FallbackCode;
        return Catalogs.Value.TryGetValue(norm, out var dict) ? dict : Catalogs.Value[FallbackCode];
    }

    internal static string CategoryTitle(FenceRecord fence) =>
        CategoryTitle(fence.Id, fence.Title);

    internal static string CategoryTitle(string id, string? storedTitle)
    {
        if (!string.IsNullOrWhiteSpace(id) && SmartDesktop.Names.ContainsKey(id))
        {
            if (string.IsNullOrWhiteSpace(storedTitle) || IsDefaultBuiltInCategoryTitle(id, storedTitle))
                return T("cat." + id);
        }
        return string.IsNullOrWhiteSpace(storedTitle) ? id : storedTitle;
    }

    internal static bool IsDefaultBuiltInCategoryTitle(string id, string title)
    {
        if (!BuiltInCategoryDefaults.Value.TryGetValue(id, out var set)) return false;
        return set.Contains(title.Trim());
    }

    private static string Lookup(string code, string key)
    {
        var all = Catalogs.Value;
        if (all.TryGetValue(code, out var primary) && primary.TryGetValue(key, out var val) && val.Length > 0)
            return val;
        if (all.TryGetValue(FallbackCode, out var en) && en.TryGetValue(key, out var enVal) && enVal.Length > 0)
            return enVal;
        if (all.TryGetValue("zh-CN", out var zh) && zh.TryGetValue(key, out var zhVal) && zhVal.Length > 0)
            return zhVal;
        return key;
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>> LoadAllCatalogs()
    {
        var asm = Assembly.GetExecutingAssembly();
        var map = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var lang in SupportedLanguages)
        {
            string resName = $"Locales.{lang.Code}.json";
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream is null)
            {
                map[lang.Code] = new Dictionary<string, string>(StringComparer.Ordinal);
                continue;
            }
            using var doc = JsonDocument.Parse(stream);
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        dict[prop.Name] = prop.Value.GetString() ?? "";
                }
            }
            map[lang.Code] = dict;
        }
        return map;
    }

    private static Dictionary<string, HashSet<string>> BuildCategoryDefaultSets()
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, defaultZh) in SmartDesktop.Names)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { defaultZh };
            string key = "cat." + id;
            foreach (var dict in Catalogs.Value.Values)
            {
                if (dict.TryGetValue(key, out var localized) && !string.IsNullOrWhiteSpace(localized))
                    set.Add(localized.Trim());
            }
            result[id] = set;
        }
        return result;
    }

    private static CultureInfo SafeCulture(string code)
    {
        try { return CultureInfo.GetCultureInfo(code); }
        catch { return CultureInfo.InvariantCulture; }
    }
}
