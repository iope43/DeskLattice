using System.Text.RegularExpressions;

namespace DeskFlow.Services;

internal static class DisplayNames
{
    private static readonly Dictionary<string, string> Shortcuts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Europa Universalis IV"] = "EU IV",
        ["Crusader Kings III"] = "CK III",
        ["Counter-Strike 2"] = "CS 2",
        ["Counter-Strike Condition Zero"] = "CS:CZ",
        ["Counter-Strike Condition Zero Deleted Scenes"] = "CS:CZ DS",
        ["MECCHA CHAMELEON"] = "MECCHA",
        ["BOMBANANA! Demo"] = "BOMBANANA",
        ["Resident Evil 4"] = "RE 4",
        ["Stardew Valley"] = "星露谷",
        ["DaVinci Resolve"] = "DaVinci",
        ["Adobe Premiere Pro"] = "Premiere",
        ["剪映专业版"] = "剪映"
    };

    internal static string Short(ItemRecord item)
    {
        if (item.Kind is not ("lnk" or "exe" or "url")) return item.DisplayName;
        var name = Regex.Replace(item.DisplayName, @"(\.exe)?\s*-\s*(快捷方式|Shortcut)$", "", RegexOptions.IgnoreCase);
        if (name.StartsWith("Cities Skylines II", StringComparison.OrdinalIgnoreCase)) return "Cities II";
        return Shortcuts.GetValueOrDefault(name, name);
    }

    internal static string Alias(ItemRecord item) => Short(item) switch
    {
        "EU IV" => "eu4 欧陆风云4", "CK III" => "ck3 十字军之王3",
        "CS 2" => "cs2", "RE 4" => "re4 生化危机4",
        "城市天际线" or "Cities II" => "都市天际线2", "DaVinci" => "达芬奇",
        var text => text
    };
}
