using System.Text.RegularExpressions;

namespace DeskFlow.Services;

internal static class RuleEngine
{
    private static readonly (string Id, string Name)[] Categories =
        [("game", "游戏"), ("media", "影像"), ("study", "学习"), ("daily", "日常"), ("tools", "工具"), ("files", "文件")];

    private static readonly (string Main, string[] Tools)[] Pairs =
    [
        (@"cities.*(ii|2)|都市.*(2|Ⅱ|ii)|949230", ["skyve"]),
        (@"europa universalis iv|\beu\s*(iv|4)\b|欧陆风云\s*4|236850", ["mcp.*eu4|eu4.*mcp", "paradox|悖论启动"]),
        (@"crusader kings iii|ck\s*3|十字军之王\s*3|1158310", ["paradox|悖论启动"]),
        (@"counter.strike 2|^cs\s*2$|反恐精英\s*2|rungameid/730$", ["完美世界|完美平台", "悠悠|youpin"])
    ];
    private static readonly (string Title, string Pattern, string Fence)[] Suites =
    [
        ("Sony 影像", "imaging edge|^iedt|^sony.*(edit|viewer|remote)|^(edit|viewer|remote)$|catalyst browse", "media"),
        ("Nikon", "nikon|nx studio|尼康|picture control utility|camera control pro", "media"),
        ("WPS", "wps|金山文档", "study")
    ];

    internal static bool EnsureFences(LayoutDocument doc)
    {
        bool fresh = doc.Fences.Count == 0;
        if (!fresh) return false;
        foreach (var (id, title) in Categories)
            if (!doc.Fences.Any(f => f.Id == id)) doc.Fences.Add(new() { Id = id, Title = title });
        return fresh;
    }

    private static bool Matches(ItemRecord i, string pattern) =>
        Regex.IsMatch(i.DisplayName, pattern, RegexOptions.IgnoreCase) ||
        (i.Kind == "url" && Regex.IsMatch(i.TargetPath, pattern, RegexOptions.IgnoreCase));

    internal static string Category(ItemRecord i)
    {
        if (i.Kind == "folder") return "files";
        if (Matches(i, @"steam://|epicgames://|游戏|game|生化危机|resident evil|星露谷|stardew|minecraft|原神|崩坏|绝区零|英雄联盟|三角洲|^re4|^cs2|counter.?strike|都市天际线|cities.*skylines|europa universalis|crusader kings|bombana|meccha")) return "game";
        if (Matches(i, "sony|nikon|影像|剪映|达芬奇|davinci|resolve|lightroom|premiere|photoshop|adobe|capture one|醒图|obs studio|壹印")) return "media";
        if (Matches(i, "wps|office|word|excel|powerpoint|学习|课堂|词典|有道|notion|onenote|zotero|钉钉|腾讯会议|言灵|antigravity|cc switch|deepseek")) return "study";
        if (Matches(i, "微信|wechat|qq|网易云|音乐|网盘|浏览器|edge|chrome|firefox|哔哩|bilibili|抖音|telegram|discord")) return "daily";
        return i.Kind is "exe" or "lnk" or "bat" or "cmd" or "url" ? "tools" : "files";
    }

    internal static bool MatchesGame(ItemRecord game, ItemRecord tool)
    {
        if (Pairs.Any(p => Matches(game, p.Main) && p.Tools.Any(t => Matches(tool, t)))) return true;
        string Key(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{N}]", "");
        var title = Key(game.DisplayName);
        var shortTitle = Key(DisplayNames.Short(game));
        var name = Key(tool.DisplayName);
        return (title.Length >= 3 && name.Contains(title)) || (shortTitle.Length >= 3 && name.Contains(shortTitle)) ||
            (Regex.IsMatch(name, "修改器|trainer|mod|补丁") && Regex.Matches(game.DisplayName.ToLowerInvariant(), @"[a-z]+\d+|[\u4e00-\u9fff]{2,}")
                .Any(m => name.Contains(m.Value)));
    }

    internal static void Assign(LayoutDocument doc, IEnumerable<ItemRecord> live)
    {
        if (doc.SmartGrouping) SmartDesktop.Assign(doc, live.Where(x => !x.IsExternal).ToList());
        else AssignBase(doc, live);
    }

    internal static void AssignBase(LayoutDocument doc, IEnumerable<ItemRecord> live)
    {
        var fences = doc.Fences.ToDictionary(f => f.Id);
        // Initial grouping is a one-time import. Subsequent scans never rewrite manual decisions.
        if (doc.Bundles.Count > 0 || doc.Fences.Any(f => f.DockItemIds.Count > 0) || Categories.Any(c => !fences.ContainsKey(c.Id)))
        {
            var editor = new LayoutEditor(doc);
            foreach (var item in live.Where(i => !i.IsExternal && !editor.Referenced(i.Id)))
                editor.Place(item.Id, editor.Suggest(item));
            return;
        }
        var items = live.OrderBy(i => i.DisplayName).ToList();
        var used = doc.Fences.SelectMany(f => f.DockItemIds).ToHashSet();
        foreach (var b in doc.Bundles.Values.Where(b => b.Mode != "single"))
        {
            used.Add(b.PrimaryItemId);
            used.UnionWith(b.CompanionItemIds);
        }

        void Put(BundleRecord b, string fence)
        {
            doc.Bundles.Add(b.Id, b);
            fences[fence].OrderedBundleIds.Add(b.Id);
            if (b.Mode != "single") used.Add(b.PrimaryItemId);
            used.UnionWith(b.CompanionItemIds);
        }

        var available = items.Where(i => !i.IsExternal && i.Kind is "lnk" or "url" or "exe" or "cmd" or "bat").ToList();
        foreach (var i in available.Where(i => !used.Contains(i.Id) && Matches(i, @"^steam$|^wegame|小黑盒|uu加速|网易uu|radmin|epic games launcher")))
        {
            fences["game"].DockItemIds.Add(i.Id);
            used.Add(i.Id);
        }

        foreach (var (main, tools) in Pairs)
        {
            var companions = tools.Select(p =>
                    available.Where(i => Matches(i, p))
                        .OrderByDescending(i => i.DisplayName.Contains("CS-II", StringComparison.OrdinalIgnoreCase) || i.Kind == "lnk")
                        .FirstOrDefault())
                .OfType<ItemRecord>().Distinct().ToList();
            foreach (var game in available.Where(i => !used.Contains(i.Id) && !companions.Contains(i) && Matches(i, main)))
            {
                if (companions.Count == 0)
                {
                    if (!doc.Bundles.Values.Any(b => b.PrimaryItemId == game.Id))
                        Put(new() { PrimaryItemId = game.Id }, "game");
                    continue;
                }
                Put(new()
                {
                    Mode = "paired", PrimaryItemId = game.Id, CompanionItemIds = companions.Select(c => c.Id).ToList(),
                    LaunchChain = [new(companions[0].Id, 0), new(game.Id, 1500)]
                }, "game");
            }
        }

        foreach (var (title, pattern, fence) in Suites)
        {
            var members = available.Where(i => !used.Contains(i.Id) && Matches(i, pattern)).ToList();
            if (members.Count < 2) continue;
            Put(new() { Mode = "suite", Title = title, PrimaryItemId = members[0].Id,
                CompanionItemIds = members.Skip(1).Select(i => i.Id).ToList() }, fence);
        }

        foreach (var single in doc.Bundles.Values.Where(b => b.Mode == "single").ToList())
        {
            if (!used.Add(single.PrimaryItemId))
            {
                foreach (var f in doc.Fences) f.OrderedBundleIds.Remove(single.Id);
                doc.Bundles.Remove(single.Id);
            }
        }
        foreach (var i in items.Where(i => !i.IsExternal && !used.Contains(i.Id)))
            Put(new() { PrimaryItemId = i.Id }, Category(i));
    }
}
