using System.Text.RegularExpressions;

namespace DeskFlow.Services;

internal static class SmartDesktop
{
    internal static readonly Dictionary<string,string> Names = new()
    {
        ["game"]="游戏", ["media"]="影像", ["study"]="学习", ["daily"]="日常", ["office"]="办公",
        ["dev"]="开发", ["ai"]="AI", ["design"]="设计", ["social"]="社交", ["play"]="影音",
        ["download"]="下载", ["tools"]="工具", ["files"]="文件", ["review"]="待整理"
    };
    private static readonly (string Id,Regex Pattern)[] Library = new Dictionary<string,string>
    {
        ["ai"]=@"chatgpt|deepseek|claude|gemini|copilot|ollama|lm studio|豆包|通义千问|元宝|文心一言|kimi\b|codex\b|言灵 AI|cc switch",
        ["dev"]=@"^code$|visual studio|vscode|github desktop|githubdesktop|pycharm|idea64|intellij|jetbrains|android studio|docker|postman|sublime text|cursor\b|antigravity|devenv|datagrip|dbeaver|navicat|mysql|powershell|windows terminal|git bash|wsl\b|node\.js|python|eclipse|webstorm|rustrover|xcode",
        ["design"]=@"autocad|^acad$|blender|figma|sketchup|solidworks|illustrator|indesign|coreldraw|rhino\b|revit|inkscape|canva|unity hub|unreal editor",
        ["office"]=@"office|winword|\bword\b|excel|powerpoint|powerpnt|outlook|wps|金山文档|飞书|钉钉|腾讯会议|teams\b|zoom\b|acrobat|foxit|企业微信|印象笔记",
        ["play"]=@"spotify|cloudmusic|qqmusic|网易云音乐|酷狗|酷我|汽水音乐|音乐|bilibili|哔哩|抖音|potplayer|vlc\b|腾讯视频|爱奇艺|优酷|itunes|foobar2000|mpv\b",
        ["social"]=@"微信|wechat|weixin|\bqq\b|discord|telegram|slack|whatsapp|\btim\b",
        ["download"]=@"迅雷|thunder\b|网盘|baidunetdisk|qbittorrent|aria2|idm\b|idman|motrix|internet download manager",
        ["game"]=@"steamapps|steam://|epicgames://|wegame|battle\.net|ubisoft connect|riot games|ea app|minecraft|valorant|无畏契约|永劫无间|米哈游|鸣潮|战网|hoyoplay|欧陆风云|十字军之王|^cs\s*2$|^ck\s*(iii|3)$|^eu\s*(iv|4)$",
        ["media"]=@"photoshop|lightroom|davinci|premiere|afterfx|after effects|剪映|capcut|obs64|obs studio|capture one|audition|final cut|影像|尼康|索尼",
        ["daily"]=@"chrome|msedge|firefox|浏览器|brave\b|opera\b|vivaldi|邮箱|日历",
        ["study"]=@"notion|obsidian|zotero|onenote|anki\b|课堂|学习|有道|词典|课程|幕布",
        ["tools"]=@"7-?zip|7zfm|winrar|bandizip|everything|powertoys|snipaste|clash|向日葵|todesk|teamviewer|geek uninstaller|电脑管家|terminal|记事本|notepad|计算器|截图|压缩|工具箱"
    }.Select(p=>(p.Key,new Regex(p.Value,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking))).ToArray();

    private static string Target(ItemRecord i) => i.Kind == "exe" ? i.FilePath : i.TargetPath;
    internal static string RuleKey(ItemRecord i) =>
        Target(i).EndsWith(".exe",StringComparison.OrdinalIgnoreCase) && i.Arguments.Length == 0
            ? "exe:"+Target(i).ToUpperInvariant() : "item:"+i.Id;

    internal static string Suggest(LayoutDocument doc, ItemRecord i)
    {
        if (doc.CategoryRules.TryGetValue(RuleKey(i), out var saved) && doc.Fences.Any(f=>f.Id==saved)) return saved;
        if (i.Kind is not ("exe" or "lnk" or "cmd" or "bat" or "url")) return "files";
        var path = Target(i);
        if (i.Kind=="url" && (path.StartsWith("steam://",StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("epicgames://",StringComparison.OrdinalIgnoreCase))) return "game";
        if (i.Kind=="lnk" && Path.GetExtension(path).ToLowerInvariant() is ".pdf" or ".docx" or ".xlsx" or ".pptx" or ".txt") return "files";
        string exe = path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(path) : "";
        foreach (var value in new[] {exe, i.ProductInfo, i.DisplayName, exe.Length>0 ? Path.GetFileName(Path.GetDirectoryName(path)) : null})
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            foreach (var (id,pattern) in Library) if (pattern.IsMatch(value)) return id;
        }
        if (path.Contains(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) ||
            i.DisplayName.Contains("Skyve",StringComparison.OrdinalIgnoreCase) ||
            exe.Equals("Steam",StringComparison.OrdinalIgnoreCase)) return "game";
        return RuleEngine.Category(i) switch { "tools"=>"review", var id=>id };
    }

    internal static FenceRecord Ensure(LayoutDocument doc,string id)
    {
        var f=doc.Fences.Find(x=>x.Id==id);
        if (f!=null) return f;
        f=new FenceRecord {Id=id, Title=Names[id]};
        doc.Fences.Add(f);
        return f;
    }

    internal static void Assign(LayoutDocument doc,List<ItemRecord> live)
    {
        var editor=new LayoutEditor(doc);
        bool first=doc.PreviewPending && doc.Bundles.Count==0 && doc.Fences.All(f=>f.DockItemIds.Count==0);
        if (first)
        {
            // Preserve built-in game pairings, launchers and suites on the initial import.
            RuleEngine.AssignBase(doc,live);
            foreach (var b in doc.Bundles.Values.ToArray())
            {
                if (b.Mode=="suite" && b.Title=="WPS") editor.Move(b,Ensure(doc,"office"));
                if (b.Mode!="single") continue;
                var item=doc.Items[b.PrimaryItemId];
                var id=Suggest(doc,item);
                if (id=="review" && editor.Owner(b).Id=="game") continue;
                if (editor.Owner(b).Id!=id) editor.Move(b,Ensure(doc,id));
            }
            if (live.Count>0) doc.Fences.RemoveAll(f=>f.OrderedBundleIds.Count==0 && f.DockItemIds.Count==0);
        }
        else foreach(var item in live.Where(i=>!editor.Referenced(i.Id)))
            editor.Place(item.Id,Ensure(doc,Suggest(doc,item)));
    }

    internal static void Record(LayoutDocument doc,string id,DateTime now)
    {
        if (!doc.RecommendFavorites) return;
        if (!doc.LaunchHistory.TryGetValue(id,out var history)) doc.LaunchHistory[id]=history=[];
        history.Add(now);
        if (history.Count>256) history.RemoveRange(0,history.Count-256);
    }

    internal static bool Recommend(LayoutDocument doc,ISet<string> live,DateTime now)
    {
        foreach(var pair in doc.LaunchHistory.ToArray())
        {
            pair.Value.RemoveAll(t=>t<now.AddDays(-30));
            if (pair.Value.Count==0) doc.LaunchHistory.Remove(pair.Key);
        }
        var list=doc.Stage.Favorites;
        var before=list.Select(FavoritesService.KeyOf).ToArray();
        var occupied=new HashSet<string>();
        var grouped=new HashSet<string>();
        var candidates=new List<(FavoriteRef Ref,int Score,DateTime Last,string Name)>();
        void Offer(FavoriteRef fav,IEnumerable<string> ids,bool bundle)
        {
            var members=ids.Where(live.Contains).ToList();
            if (members.Count==0) return;
            var launches=members.SelectMany(id=>doc.LaunchHistory.GetValueOrDefault(id)??[]).ToArray();
            var score=launches.Length+launches.Count(t=>t>=now.AddDays(-7))*3+(bundle?1:0);
            candidates.Add((fav,score,launches.DefaultIfEmpty().Max(),doc.Items[members[0]].DisplayName));
        }
        foreach(var fav in list.Where(f=>!doc.SuggestedKeys.Contains(FavoritesService.KeyOf(f))))
        {
            if (fav.RefType=="bundle" && doc.Bundles.TryGetValue(fav.RefId,out var b)) occupied.UnionWith(LayoutEditor.Members(b));
            else occupied.Add(fav.RefId);
        }
        foreach(var b in doc.Bundles.Values.Where(b=>b.Mode is "paired" or "suite"))
        {
            var ids=LayoutEditor.Members(b).ToList();
            grouped.UnionWith(ids);
            if (!ids.Any(occupied.Contains) && live.Contains(b.PrimaryItemId))
                Offer(new FavoriteRef {RefType="bundle",RefId=b.Id},ids,true);
        }
        foreach(var i in doc.Items.Values.Where(i=>live.Contains(i.Id) && !i.IsExternal && !occupied.Contains(i.Id) &&
            !grouped.Contains(i.Id) && i.Kind is "exe" or "lnk" or "url"))
            Offer(new FavoriteRef {RefId=i.Id},[i.Id],false);
        var next=new Queue<FavoriteRef>(candidates.Where(c=>!doc.HiddenSuggestions.Contains(FavoritesService.KeyOf(c.Ref)))
            .OrderByDescending(c=>c.Score).ThenByDescending(c=>c.Last).ThenBy(c=>c.Name).Select(c=>c.Ref));
        var auto=new HashSet<string>();
        for (int n=0;n<list.Count;)
        {
            if (!doc.SuggestedKeys.Contains(FavoritesService.KeyOf(list[n]))) { n++; continue; }
            if (!next.TryDequeue(out var fav)) { list.RemoveAt(n); continue; }
            list[n++]=fav;
            auto.Add(FavoritesService.KeyOf(fav));
        }
        while (list.Count<12 && next.TryDequeue(out var fav)) { list.Add(fav); auto.Add(FavoritesService.KeyOf(fav)); }
        doc.SuggestedKeys=auto;
        doc.Stage.FavoritesInitialized=true;
        return !before.SequenceEqual(list.Select(FavoritesService.KeyOf));
    }
}
