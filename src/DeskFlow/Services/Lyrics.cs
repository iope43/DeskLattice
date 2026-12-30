using System.Threading;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeskFlow.Services;

internal sealed record LyricLine(int Ms, string Text, string Chinese);
internal sealed record LocalLibreTranslateCheckResult(int InstalledCount, bool HasTargetLanguage, string TargetCode);

internal static class Lyrics
{
    private static readonly Regex Stamp = new(@"\[(\d{1,3}):([0-5]\d)(?:[.:](\d{1,3})\d*)?\]", RegexOptions.NonBacktracking);
    private static readonly Regex Offset = new(@"\[offset:\s*([+-]?\d{1,7})\]", RegexOptions.IgnoreCase);
    private static readonly HttpClient Local = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(40), MaxResponseContentBufferSize = 2_000_000 };
    internal const string DefaultLocalLibreTranslateUrl = "http://127.0.0.1:5000";
    internal static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskLattice", "Lyrics");

    internal static string Key(string title, string artist) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((artist.Trim() + "\n" + title.Trim()).ToUpperInvariant())));

    internal static LyricLine[] Parse(string raw)
    {
        if (raw.Length > 512_000) throw new InvalidDataException("歌词文件过大");
        int.TryParse(Offset.Match(raw).Groups[1].Value, out int offset);
        var lines = new List<(int Ms, string Text)>();
        foreach (var row in raw.Split('\n'))
        {
            if (row.Length > 4096) continue;
            var stamps = Stamp.Matches(row);
            if (stamps.Count == 0) continue;
            var last = stamps[stamps.Count - 1];
            string text = row[(last.Index + last.Length)..].Trim();
            foreach (Match m in stamps)
            {
                if (lines.Count >= 4000) throw new InvalidDataException("歌词时间点过多");
                int ms = (int.Parse(m.Groups[1].Value) * 60 + int.Parse(m.Groups[2].Value)) * 1000
                    + int.Parse(m.Groups[3].Value.PadRight(3, '0')) - offset;
                lines.Add((ms, text));
            }
        }
        return lines.GroupBy(x => x.Ms).OrderBy(g => g.Key).Select(g =>
        {
            var pair = g.Select(x => x.Text).Where(t => t.Length > 0).Distinct().Take(2).ToArray();
            return new LyricLine(g.Key, pair.ElementAtOrDefault(0) ?? "", pair.ElementAtOrDefault(1) ?? "");
        }).ToArray();
    }

    internal static int Find(LyricLine[] lines, double ms)
    {
        int lo = 0, hi = lines.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (lines[mid].Ms <= ms) lo = mid + 1;
            else hi = mid;
        }
        return lo - 1;
    }

    internal static LyricLine[] Merge(LyricLine[] original, LyricLine[] translation) =>
        original.Select(line =>
        {
            int i = Find(translation, line.Ms + 350);
            if (i < 0 || Math.Abs(translation[i].Ms - line.Ms) > 350) return line;
            if (i > 0 && Math.Abs(translation[i - 1].Ms - line.Ms) < Math.Abs(translation[i].Ms - line.Ms)) i--;
            string zh = translation[i].Text.Trim();
            if (zh.Length == 0 || zh == "//") return line;
            return line with { Chinese = zh };
        }).ToArray();

    private static string Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 512_000) throw new InvalidDataException("歌词文件不能超过 512 KB");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
        return reader.ReadToEnd();
    }

    private static readonly string ExtraPath = Path.Combine(Folder, "local-library.pref");
    internal static string ExtraFolder
    {
        get
        {
            try { return File.ReadAllText(ExtraPath); }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }
        set { Directory.CreateDirectory(Folder); File.WriteAllText(ExtraPath, value); }
    }

    internal static LyricLine[] LoadLibraries(string title, string artist, string? primary = null, string? extra = null)
    {
        var lines = Load(title, artist, primary);
        if (lines.Length > 0) return lines;
        extra ??= ExtraFolder;
        if (!Path.IsPathFullyQualified(extra) || extra.StartsWith(@"\\")) return [];
        try
        {
            var other = Load(title, artist, extra);
            return other.Length == 0 ? other : WithImportedTranslation(title, artist, other, primary);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException) { return []; }
    }

    internal static LyricLine[] Load(string title, string artist, string? folder = null)
    {
        folder ??= Folder;
        string prefix = Path.Combine(folder, Key(title, artist));
        string imported = prefix + ".zh.lrc";
        string name = (artist.Length == 0 ? title : $"{artist} - {title}");
        if (!File.Exists(prefix + ".lrc") && name.Length is > 0 and < 190 &&
            name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
            prefix = Path.Combine(folder, name);
        if (!File.Exists(prefix + ".lrc")) return [];
        var original = Parse(Read(prefix + ".lrc"));
        string translated = File.Exists(imported) ? imported : prefix + ".zh.lrc";
        return File.Exists(translated) ? Merge(original, Parse(Read(translated))) : original;
    }

    internal static bool HasImportedTranslationFile(string title, string artist, string? folder = null)
    {
        folder ??= Folder;
        return File.Exists(Path.Combine(folder, Key(title, artist) + ".zh.lrc"));
    }

    internal static LyricLine[] WithImportedTranslation(string title, string artist, LyricLine[] lines, string? folder = null)
    {
        folder ??= Folder;
        var path = Path.Combine(folder, Key(title, artist) + ".zh.lrc");
        return File.Exists(path) ? Merge(lines, Parse(Read(path))) : lines;
    }

    internal static bool HasChineseText(LyricLine[] lines) =>
        lines.Any(l => l.Chinese.Length > 0);

    internal static bool LooksChineseOriginal(LyricLine[] lines)
    {
        int cjk = 0, letters = 0;
        foreach (var line in lines)
        {
            foreach (char ch in line.Text)
            {
                if (ch is >= '\u4E00' and <= '\u9FFF') { cjk++; letters++; }
                else if (char.IsLetter(ch)) letters++;
            }
        }
        return letters > 0 && cjk * 100 / letters >= 35;
    }

    internal static bool LooksTargetLanguage(LyricLine[] lines, string? targetLangCode)
    {
        string code = I18n.GetLanguageInfo(targetLangCode).Code;
        if (code is "zh-CN" or "zh-TW")
            return LooksChineseOriginal(lines);

        int matched = 0, letters = 0;
        foreach (var line in lines)
        {
            foreach (char ch in line.Text)
            {
                if (!char.IsLetter(ch)) continue;
                letters++;
                if (code == "ja-JP" && ch is (>= '\u3040' and <= '\u309F') or (>= '\u30A0' and <= '\u30FF'))
                    matched++;
                else if (code == "ko-KR" && ch is (>= '\uAC00' and <= '\uD7AF') or (>= '\u1100' and <= '\u11FF') or (>= '\u3130' and <= '\u318F'))
                    matched++;
                else if (code == "ru-RU" && ch is >= '\u0400' and <= '\u04FF')
                    matched++;
            }
        }
        if (letters == 0) return false;
        return code switch
        {
            "ja-JP" => matched * 100 / letters >= 20,
            "ko-KR" => matched * 100 / letters >= 30,
            "ru-RU" => matched * 100 / letters >= 35,
            _ => false
        };
    }

    internal static string NormalizeLocalLibreTranslateBaseUrl(string? baseUrl)
    {
        string raw = string.IsNullOrWhiteSpace(baseUrl) ? DefaultLocalLibreTranslateUrl : baseUrl.Trim();
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !uri.IsLoopback ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ArgumentException("Local LibreTranslate URL must be a loopback address (http://127.0.0.1:5000).");
        }
        string clean = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        if (clean.EndsWith("/translate", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^"/translate".Length];
        else if (clean.EndsWith("/languages", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^"/languages".Length];
        return clean.TrimEnd('/');
    }

    internal static void Import(string title, string artist, string file, bool translation)
    {
        var text = Read(file);
        if (!Parse(text).Any(x => x.Text.Length > 0)) throw new InvalidDataException(I18n.T("lyrics.err.invalid_lrc"));
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, Key(title, artist) + (translation ? ".zh.lrc" : ".lrc"));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true);
    }

    internal static string FormatBilingualLrc(LyricLine[] lines, string title, string artist)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(title))
            sb.AppendLine($"[ti:{title.Trim()}]");
        if (!string.IsNullOrWhiteSpace(artist))
            sb.AppendLine($"[ar:{artist.Trim()}]");
        sb.AppendLine("[by:DeskLattice]");
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text)) continue;
            int totalMs = Math.Max(0, line.Ms);
            int mins = totalMs / 60_000;
            int secs = (totalMs % 60_000) / 1000;
            int cs = (totalMs % 1000) / 10;
            string stamp = $"[{mins:00}:{secs:00}.{cs:00}]";
            sb.Append(stamp).AppendLine(line.Text.Trim());
            if (!string.IsNullOrWhiteSpace(line.Chinese))
                sb.Append(stamp).AppendLine(line.Chinese.Trim());
        }
        return sb.ToString();
    }

    internal static void ExportBilingualLrc(string filePath, LyricLine[] lines, string title, string artist)
    {
        string content = FormatBilingualLrc(lines, title, artist);
        string? dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string temp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        File.Move(temp, filePath, true);
    }

    internal static LyricLine[] ParseNetEaseYrc(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 512_000) return [];
        var list = new List<LyricLine>();
        var linePattern = new Regex(@"^\[(\d+),(\d+)\](.*)$", RegexOptions.NonBacktracking);
        var wordPattern = new Regex(@"\(\d+,\d+,\d+\)", RegexOptions.NonBacktracking);
        foreach (var row in raw.Split('\n'))
        {
            string trimmed = row.Trim();
            if (trimmed.Length == 0 || trimmed.Length > 4096 || trimmed.StartsWith('{')) continue;
            var m = linePattern.Match(trimmed);
            if (!m.Success) continue;
            if (!int.TryParse(m.Groups[1].Value, out int ms)) continue;
            string text = wordPattern.Replace(m.Groups[3].Value, "").Trim();
            if (text.Length == 0) continue;
            list.Add(new LyricLine(ms, text, ""));
            if (list.Count >= 4000) break;
        }
        return list.OrderBy(l => l.Ms).ToArray();
    }

    internal static LyricLine[] ParsePlainLyrics(string raw, int durationMs)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 512_000) return [];
        var rows = raw.Split('\n')
            .Select(r => r.Trim())
            .Where(r => r.Length > 0 && !r.StartsWith("*******", StringComparison.Ordinal))
            .Take(400)
            .ToArray();
        if (rows.Length == 0) return [];
        int spanMs = durationMs > 10_000 ? durationMs - 4000 : rows.Length * 3000;
        int step = Math.Max(1500, spanMs / Math.Max(1, rows.Length));
        return rows.Select((t, idx) => new LyricLine(idx * step, t, "")).ToArray();
    }

    internal static async Task<LocalLibreTranslateCheckResult> TestLocalLibreTranslateAsync(
        string? baseUrl,
        string? targetLangCode,
        CancellationToken ct,
        HttpClient? transport = null)
    {
        ct.ThrowIfCancellationRequested();
        string root = NormalizeLocalLibreTranslateBaseUrl(baseUrl);
        var info = I18n.GetLanguageInfo(targetLangCode);
        using var response = await (transport ?? Local).GetAsync(root + "/languages", ct);
        response.EnsureSuccessStatusCode();
        var rootEl = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (rootEl.ValueKind != JsonValueKind.Array)
            throw new JsonException("Expected JSON array from /languages");

        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in rootEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("code", out var codeEl))
            {
                var c = codeEl.GetString()?.Trim();
                if (!string.IsNullOrEmpty(c)) installed.Add(c);
            }
        }
        bool hasTarget = installed.Contains(info.LibreTranslateCode) ||
                         (info.Code == "zh-TW" && (installed.Contains("zh-Hant") || installed.Contains("zh")));
        return new LocalLibreTranslateCheckResult(installed.Count, hasTarget, info.LibreTranslateCode);
    }

    // Only user-initiated translation. Loopback-only, no proxy or redirect.
    internal static async Task<LyricLine[]> TranslateAsync(
        LyricLine[] lines,
        CancellationToken ct,
        string? targetLangCode = null,
        string? baseUrl = null,
        HttpClient? transport = null,
        bool overwriteExisting = false)
    {
        ct.ThrowIfCancellationRequested();
        var info = I18n.GetLanguageInfo(targetLangCode ?? "zh-CN");
        if (LooksTargetLanguage(lines, info.Code)) return lines;
        string root = NormalizeLocalLibreTranslateBaseUrl(baseUrl);
        var translated = new Dictionary<string, string>();
        foreach (var batch in lines
                     .Where(x => x.Text.Length > 0 && (overwriteExisting || x.Chinese.Length == 0))
                     .Select(x => x.Text).Distinct().Chunk(24))
        {
            string bodyJson = JsonSerializer.Serialize(new { q = batch, source = "auto", target = info.LibreTranslateCode, format = "text" });
            using var content = new StringContent(bodyJson, Encoding.UTF8, "application/json");
            using var response = await (transport ?? Local).PostAsync(root + "/translate", content, ct);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            var values = result.GetProperty("translatedText").EnumerateArray().ToArray();
            if (values.Length != batch.Length) throw new InvalidDataException();
            for (int i = 0; i < batch.Length; i++) translated[batch[i]] = values[i].GetString() ?? "";
        }
        return lines.Select(x => (overwriteExisting || x.Chinese.Length == 0) && translated.TryGetValue(x.Text, out string? tr)
            ? x with { Chinese = tr } : x).ToArray();
    }
}