using System.Threading;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DeskFlow.Services;

internal sealed record LyricLine(int Ms, string Text, string Chinese);

internal static class Lyrics
{
    private static readonly Regex Stamp = new(@"\[(\d{1,3}):([0-5]\d)(?:[.:](\d{1,3}))?\]", RegexOptions.NonBacktracking);
    private static readonly Regex Offset = new(@"\[offset:\s*([+-]?\d{1,7})\]", RegexOptions.IgnoreCase);
    private static readonly HttpClient Local = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(40), MaxResponseContentBufferSize = 2_000_000 };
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
            if (i > 0 && Math.Abs(translation[i-1].Ms - line.Ms) < Math.Abs(translation[i].Ms - line.Ms)) i--;
            return line with { Chinese = translation[i].Text };
        }).ToArray();

    private static string Read(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 512_000) throw new InvalidDataException("歌词文件不能超过 512 KB");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
        return reader.ReadToEnd();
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

    internal static void Import(string title, string artist, string file, bool translation)
    {
        var text = Read(file);
        if (!Parse(text).Any(x => x.Text.Length > 0)) throw new InvalidDataException("请选择带时间戳的 UTF-8 LRC 歌词。");
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, Key(title, artist) + (translation ? ".zh.lrc" : ".lrc"));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true);
    }

    // Only user-initiated translation. No remote endpoint, proxy or redirect.
    internal static async Task<LyricLine[]> TranslateAsync(LyricLine[] lines, CancellationToken ct)
    {
        var translated = new Dictionary<string,string>();
        foreach (var batch in lines.Where(x => x.Text.Length > 0 && x.Chinese.Length == 0)
                     .Select(x => x.Text).Distinct().Chunk(24))
        {
            using var response = await Local.PostAsJsonAsync("http://127.0.0.1:5000/translate",
                new { q = batch, source = "auto", target = "zh", format = "text" }, ct);
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            var values = result.GetProperty("translatedText").EnumerateArray().ToArray();
            if (values.Length != batch.Length) throw new InvalidDataException();
            for (int i = 0; i < batch.Length; i++) translated[batch[i]] = values[i].GetString() ?? "";
        }
        return lines.Select(x => x.Chinese.Length == 0 && translated.TryGetValue(x.Text, out string? chinese)
            ? x with { Chinese = chinese } : x).ToArray();
    }
}