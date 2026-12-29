using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskFlow.Services;

internal sealed class SearchIndex
{
    private readonly List<(string Id, string Name, string Initials, string Full)> rows = [];
    // Windows ICU supplies Han transliteration without dictionaries or network queries.
    [DllImport("icu.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint utrans_openU(string id, int len, int direction, nint rules, int size, nint error, ref int status);
    [DllImport("icu.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern void utrans_transUChars(nint tr, [In, Out] char[] text, ref int length, int capacity, int start, ref int limit, ref int status);
    [DllImport("icu.dll")] private static extern void utrans_close(nint tr);

    internal SearchIndex(IEnumerable<ItemRecord> items)
    {
        nint tr = 0;
        try
        {
            int status = 0;
            try { tr = utrans_openU("Han-Latin; Latin-ASCII; Lower", -1, 0, 0, 0, 0, ref status); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
            foreach (var item in items)
            {
                string name = item.DisplayName.ToLowerInvariant();
                var alias = DisplayNames.Alias(item).ToLowerInvariant();
                string full = alias == name ? name : name + " " + alias;
                if (tr != 0 && Regex.IsMatch(full, @"\p{IsCJKUnifiedIdeographs}"))
                {
                    var chars = new char[full.Length * 12 + 64];
                    full.CopyTo(0, chars, 0, full.Length);
                    int length = full.Length, limit = length;
                    status = 0;
                    utrans_transUChars(tr, chars, ref length, chars.Length, 0, ref limit, ref status);
                    if (status <= 0) full = new string(chars, 0, length);
                }
                var initials = string.Concat(Regex.Matches(full, "[a-z0-9]+").Select(m => m.Value[0]));
                rows.Add((item.Id, name, initials, Regex.Replace(full, @"\s+", "")));
            }
        }
        finally { if (tr != 0) utrans_close(tr); }
    }

    internal IEnumerable<string> Find(string query)
    {
        var q = query.Trim().ToLowerInvariant();
        return rows.Select(r => (r.Id, r.Name, Rank: r.Name == q ? 0 : r.Name.StartsWith(q) ? 1 :
            r.Initials.StartsWith(q) ? 2 : r.Name.Contains(q) ? 3 : r.Initials.Contains(q) || r.Full.Contains(q) ? 4 : 5))
            .Where(x => x.Rank < 5).OrderBy(x => x.Rank).ThenBy(x => x.Name).Select(x => x.Id);
    }
}
