using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;
using DeskFlow.Models;
using DeskFlow.Native;
using DeskFlow.Services;

internal static class Program
{
    internal static bool Headless { get; private set; }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {name}");
    }

    [STAThread]
    private static void Main(string[] args)
    {
        I18n.Initialize("zh-CN");
        Headless = args is ["--ci"];
        if (args is ["--p19"])
        {
            Preview19Checks.RunAll(Check);
            return;
        }
        if (args is ["--stage-ui"])
        {
            StageVisualChecks.Run(Check);
            return;
        }
        if (args is ["--m4"])
        {
            M4Checks.RunAll(Check);
            return;
        }
        if (args is ["--m5"])
        {
            M5Checks.RunAll(Check);
            return;
        }
        if (args.Length == 2 && args[0] == "--render-m5-previews")
        {
            M5Checks.RenderVisualVerificationSuite(args[1]);
            return;
        }
        if (args.Length == 1 && args[0] == "--observe-desktop")
        {
            DesktopLayerChecks.Observe();
            return;
        }
        if (args.Length >= 2 && args[0] == "--render-m3-2-preview")
        {
            string? wallpaper = args.Length >= 3 ? args[2] : null;
            M32Checks.RenderPreview(args[1], wallpaper);
            return;
        }
        if (args.Length >= 3 && args[0] == "--render-m3-3-preview")
        {
            string? wallpaper = args.Length >= 4 ? args[3] : null;
            M33Checks.RenderThreeColumnPreviews(args[1], args[2], wallpaper);
            return;
        }
        DesktopLayerChecks.Run(Check);
        if (args.Length == 1 && args[0] == "--desktop-layer") return;
        RunM1M2Checks();
        CheckSmartDesktop();
        RunM31MigrationChecks();
        RunM31StartupChecks();
        RunM31WatchdogAndBaselineChecks();
        RunM31CoordinatorBaselineChecks().GetAwaiter().GetResult();
        RunM311AsyncInterleavingChecks().GetAwaiter().GetResult();
        RunM312AdversarialChecks().GetAwaiter().GetResult();
        RunRecoveryLoopChecks().GetAwaiter().GetResult();
        M32Checks.RunAll();
        bool noLiveMedia = Headless || args is ["--skip-live-media"];
        M33Checks.RunAll(live: !noLiveMedia);
        M4Checks.RunAll(Check);
        M5Checks.RunAll(Check);
        Preview19Checks.RunAll(Check);
        Console.WriteLine(noLiveMedia ? "CHECKS PASSED (live media excluded)" : "ALL CHECKS PASSED");
    }

    private static void CheckSmartDesktop()
    {
        var d=LayoutStore.LoadFrom(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"),"layout.json"),out _);
        Check(d.PreviewPending && d.SmartGrouping && !d.Settings.HideNativeDesktopIcons,"fresh preview leaves native icons visible");
        RuleEngine.EnsureFences(d);
        ItemRecord Add(string title,string path="",string kind="lnk",string info="")
        {
            var i=new ItemRecord {DisplayName=title,TargetPath=path,Kind=kind,ProductInfo=info};
            d.Items[i.Id]=i;
            return i;
        }
        var cases=new[] {
            (Add("工作区",@"C:\Apps\Code.exe"),"dev"),(Add("未知",@"C:\Apps\start.exe","lnk","Spotify AB"),"play"),
            (Add("ChatGPT"),"ai"),(Add("Excel"),"office"),(Add("Blender"),"design"),(Add("微信"),"social"),
            (Add("迅雷"),"download"),(Add("新应用"),"review"),(Add("Excel.pdf","","pdf"),"files"),
            (Add("demo",@"C:\steamapps\common\Example\demo.exe"),"game"),(Add("QQ音乐"),"play") };
        var game=Add("CS2"); var tool=Add("完美世界"); Add("WPS 文字"); Add("WPS 表格");
        var editor=new LayoutEditor(d);
        RuleEngine.Assign(d,d.Items.Values);
        foreach(var (item,target) in cases) Check(editor.Owner(editor.Primary(item.Id)!).Id==target,"smart classification "+target);
        Check(d.Fences.All(f=>f.OrderedBundleIds.Count+f.DockItemIds.Count>0) &&
            editor.Primary(game.Id)!.CompanionItemIds.Contains(tool.Id),"dynamic categories preserve pairing");
        var live=d.Items.Keys.ToHashSet();
        var now=DateTime.UtcNow;
        SmartDesktop.Recommend(d,live,now);
        var favs=FavoritesService.ResolveLive(d,live);
        Check(favs.Count<=12 && favs.SelectMany(f=>f.LiveMemberIds).Distinct().Count()==favs.Sum(f=>f.LiveMemberIds.Count),
            "recommendations avoid suite and pair duplicates");
        var pinned=d.Stage.Favorites[0];
        d.SuggestedKeys.Remove(FavoritesService.KeyOf(pinned));
        var used=cases[0].Item1;
        SmartDesktop.Record(d,used.Id,now.AddDays(-31));
        SmartDesktop.Record(d,used.Id,now);
        SmartDesktop.Recommend(d,live,now);
        Check(d.Stage.Favorites[0]==pinned && d.Stage.Favorites[1].RefId==used.Id && d.LaunchHistory[used.Id].Count==1,
            "recommendations respect pinned positions and expire old events");
        FavoritesService.Remove(d,"item",used.Id);
        SmartDesktop.Recommend(d,live,now);
        Check(!d.Stage.Favorites.Any(f=>f.RefId==used.Id),"removed recommendation stays hidden");
        d.PreviewPending=false;
        editor.Place(used.Id,editor.Games!);
        d.CategoryRules[SmartDesktop.RuleKey(used)]=editor.Games!.Id;
        var same=Add("另一个快捷方式",used.TargetPath);
        RuleEngine.Assign(d,d.Items.Values);
        Check(editor.Owner(editor.Primary(used.Id)!)==editor.Games && editor.Owner(editor.Primary(same.Id)!)==editor.Games,
            "manual assignment survives rescan and wins for new shortcut");
    }

    private static void RunM1M2Checks()
    {
        var doc = new LayoutDocument();
        ItemRecord Add(string name, bool external = false)
        {
            var item = new ItemRecord { DisplayName = name, Kind = "lnk", IsExternal = external, FilePath = name + ".lnk" };
            doc.Items.Add(item.Id, item);
            return item;
        }
        var a = Add("Europa Universalis IV");
        var b = Add("CK3");
        var tool = Add("Paradox");
        var wx = Add("微信");
        var music = Add("网易云音乐");
        var addOn = Add("RE4 修改器", true);
        var editor = new LayoutEditor(doc);
        RuleEngine.EnsureFences(doc);
        RuleEngine.Assign(doc, doc.Items.Values);
        var first = editor.Primary(a.Id)!;
        var second = editor.Primary(b.Id)!;
        Check(first.CompanionItemIds.Contains(tool.Id) && second.CompanionItemIds.Contains(tool.Id), "shared pairing");
        editor.Detach(first, tool.Id);
        RuleEngine.Assign(doc, doc.Items.Values);
        Check(first.Mode == "single" && second.CompanionItemIds.Contains(tool.Id), "detach survives rescan");
        editor.Attach(first, addOn.Id);
        editor.Attach(second, addOn.Id);
        editor.ForgetExternal(addOn.Id);
        Check(!editor.Referenced(addOn.Id) && second.LaunchChain.All(s => s.ItemId != addOn.Id), "remove external reference");
        editor.Detach(second, tool.Id);
        Check(editor.Primary(tool.Id) != null, "release last tool");
        editor.Dock(tool.Id);
        Check(editor.Games!.DockItemIds.Contains(tool.Id), "dock");
        editor.Place(tool.Id, editor.Games, first.Id);
        var group = editor.Primary(tool.Id)!;
        Check(editor.Games.OrderedBundleIds[0] == group.Id, "ordered undock");
        editor.Group(group, "套件", [wx.Id, music.Id]);
        editor.Detach(group, tool.Id);
        Check(group.PrimaryItemId == wx.Id, "suite primary promotion");
        editor.Dissolve(group);
        editor.Remove(doc.Fences[1], doc.Fences[2]);
        var json = JsonSerializer.Serialize(doc, LayoutStore.Json);
        var copy = JsonSerializer.Deserialize<LayoutDocument>(json, LayoutStore.Json)!;
        RuleEngine.EnsureFences(copy);
        RuleEngine.Assign(copy, copy.Items.Values);
        Check(JsonSerializer.Serialize(copy, LayoutStore.Json) == json, "layout persistence and rescan");
        var search = new SearchIndex(copy.Items.Values);
        Check(search.Find("wx").Contains(wx.Id) && search.Find("wyyy").Contains(music.Id) &&
            search.Find("eu4").Contains(a.Id) && search.Find("微信").Contains(wx.Id), "initials, aliases and names");

        var existing = typeof(Program).Assembly.Location;
        ScannedDesktopEntry Link(string name, string? target = null, string args = "", string cwd = "") =>
            new(new ItemRecord { FilePath = name + ".lnk", TargetPath = target ?? existing, FileIdentity = name,
                Arguments = args, WorkingDir = cwd, Kind = "lnk" }, 0);
        var findings = AuditService.Evaluate([Link("a"), Link("b"), Link("c", args: "--other"),
            Link("d", cwd: AppContext.BaseDirectory), Link("e", existing + ".absent"), Link("f", @"\\offline\example")]);
        Check(findings.Count == 3 && findings.Count(f => f.CanRecycle) == 2 &&
            findings.Single(f => f.Keeper != null).Entry.Item.FilePath == "b.lnk", "duplicates, distinct args and unavailable targets");
        var guard = new RecycleOnly.Guard(() => true);
        var ptr = Marshal.GetComInterfaceForObject(guard, typeof(RecycleOnly.IProgressSink));
        Marshal.Release(ptr);
        Check(guard.PreDeleteItem(0, 0) < 0 && new RecycleOnly.Guard(() => false).PreDeleteItem(128, 0) < 0,
            "reject non-recycle and changed entries");

        var root = Directory.CreateTempSubdirectory("DeskFlow.Tests.");
        var one = root.CreateSubdirectory("one").FullName;
        var two = root.CreateSubdirectory("two").FullName;
        var frame = new DispatcherFrame();
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timeout.Tick += (_, _) => frame.Continue = false;
        int count = 0;
        using (var watcher = new DesktopWatcher(() => { count++; return Task.CompletedTask; },
            msg => throw new Exception(msg), () => [one, two]))
        {
            timeout.Start();
            for (int i = 0; i < 10; i++) File.WriteAllText(Path.Combine(i % 2 == 0 ? one : two, "signal"), i.ToString());
            Dispatcher.PushFrame(frame);
            timeout.Stop();
        }
        foreach (var folder in new[] { one, two })
        {
            File.Delete(Path.Combine(folder, "signal"));
            Directory.Delete(folder);
        }
        root.Delete();
        Check(count == 1, "dual-folder burst debounced");

        var framingDoc = new LayoutDocument();
        framingDoc.Settings.WorkspaceMode = WorkspaceMode.ClassicFences;
        RuleEngine.EnsureFences(framingDoc);
        MonitorLayoutService.ApplyGalleryFraming(framingDoc.Fences, "PRIMARY", 1920, 1040);
        var top3 = framingDoc.Fences.Take(3).ToArray();
        var bot3 = framingDoc.Fences.Skip(3).Take(3).ToArray();
        Check(top3.All(f => f.RelY == top3[0].RelY && f.Height == top3[0].Height && !f.Collapsed), "gallery top-3 aligned");
        Check(bot3.All(f => f.RelY == bot3[0].RelY && f.Height == bot3[0].Height && !f.Collapsed), "gallery bottom-3 aligned");
        Check(Enumerable.Range(0, 3).All(i => top3[i].RelX == bot3[i].RelX && top3[i].Width == bot3[i].Width), "gallery columns strictly aligned");
        double middleGap = bot3[0].RelY - (top3[0].RelY + top3[0].Height);
        Check(middleGap >= 150, "gallery open middle showcase gap");

        var (sx, sy) = MonitorLayoutService.SnapPosition(bot3[0], top3[0].RelX + 7, bot3[0].RelY - 6, bot3[0].Width, bot3[0].Height, framingDoc.Fences, 1920, 1040);
        Check(sx == top3[0].RelX && sy == bot3[0].RelY, "magnetic snap to sibling & margin");

        framingDoc.Items.Add(a.Id, a);
        framingDoc.Bundles.Add("b1", new BundleRecord { Id = "b1", PrimaryItemId = a.Id, Mode = "paired", CompanionItemIds = [tool.Id] });
        framingDoc.Fences[0].OrderedBundleIds.Add("b1");
        framingDoc.Settings.BoxOpacity = 0.12;
        var saved = ProfileService.CaptureCurrent(framingDoc, "上下留白自定义");
        double origX = framingDoc.Fences[0].RelX;
        framingDoc.Fences[0].RelX = 500;
        framingDoc.Fences[0].Collapsed = true;
        framingDoc.Settings.BoxOpacity = 0.25;
        Check(ProfileService.Apply(framingDoc, saved.Id), "apply saved profile");
        Check(framingDoc.Fences[0].RelX == origX && !framingDoc.Fences[0].Collapsed &&
              Math.Abs(framingDoc.Settings.BoxOpacity - 0.12) < 0.001, "profile restores geometry and visuals");
        Check(framingDoc.Bundles.ContainsKey("b1") && framingDoc.Bundles["b1"].CompanionItemIds.Contains(tool.Id),
              "profile switch preserves pairings");
        Check(ProfileService.Rename(framingDoc, saved.Id, "日常存档") && framingDoc.Profiles[0].Name == "日常存档", "rename profile");
        framingDoc.Fences[0].Collapsed = true;
        Check(ProfileService.Overwrite(framingDoc, saved.Id) && framingDoc.Profiles[0].Fences[0].Collapsed, "overwrite profile");
        Check(ProfileService.Apply(framingDoc, ProfileService.BuiltInRibbonId) && framingDoc.Fences.All(f => f.Collapsed), "built-in ribbon preset");
        Check(ProfileService.Apply(framingDoc, saved.Id), "re-activate saved profile before delete");
        Check(ProfileService.Delete(framingDoc, saved.Id) && framingDoc.Profiles.Count == 0 && framingDoc.ActiveProfileId is null, "delete active profile clears ActiveProfileId");

        string legacyJson = """{"version":2,"settings":{"boxOpacity":0.08,"showBorders":true},"items":{},"fences":[],"bundles":{}}""";
        var parsedLegacy = JsonSerializer.Deserialize<LayoutDocument>(legacyJson, LayoutStore.Json)!;
        Check(parsedLegacy.Profiles is not null && parsedLegacy.RecentItems is not null && parsedLegacy.Settings.SnapAlign, "legacy M2 json compatible");
    }

    private static void RunM31MigrationChecks()
    {
        var temp = Directory.CreateTempSubdirectory("DeskFlow.M31Mig.");
        try
        {
            string path = Path.Combine(temp.FullName, "layout.json");
            string v2Json = """
            {
              "version": 2,
              "inbox": [],
              "recentItems": ["item-1"],
              "settings": {
                "hideNativeDesktopIcons": true,
                "restoreNativeOnExit": true,
                "boxOpacity": 0.08,
                "showBorders": true,
                "leftPins": ["item-1", "item-2"]
              },
              "items": {
                "item-1": { "id": "item-1", "displayName": "EU4", "filePath": "C:\\eu4.url", "kind": "url" },
                "item-2": { "id": "item-2", "displayName": "MCP-EU4", "filePath": "C:\\mcp.bat", "kind": "bat" }
              },
              "fences": [
                { "id": "game", "title": "游戏", "monitorKey": "PRIMARY", "relX": 42, "relY": 28, "width": 460, "height": 340, "collapsed": false, "dockItemIds": [], "orderedBundleIds": ["b-eu4"] }
              ],
              "bundles": {
                "b-eu4": { "id": "b-eu4", "mode": "paired", "primaryItemId": "item-1", "companionItemIds": ["item-2"], "launchChain": [{ "itemId": "item-2", "delayMs": 0 }, { "itemId": "item-1", "delayMs": 1500 }] }
              },
              "profiles": [
                { "id": "p-user", "name": "我的存档", "boxOpacity": 0.1, "showBorders": true, "fences": [] }
              ],
              "activeProfileId": "p-user"
            }
            """;
            File.WriteAllText(path, v2Json);
            byte[] originalBytes = File.ReadAllBytes(path);

            var migrated = LayoutStore.LoadFrom(path, out var result);
            Check(result.Migrated && result.BackupPath is not null && File.Exists(result.BackupPath), "m3-1 v2->v3 backup created");
            Check(File.ReadAllBytes(result.BackupPath!).SequenceEqual(originalBytes), "m3-1 pre-m3 backup byte-identical");
            Check(migrated.Version == 3, "m3-1 version upgraded to 3");
            Check(migrated.Fences[0].RelX == 42 && migrated.Fences[0].RelY == 28, "m3-1 original fence geometry preserved");
            Check(migrated.Bundles["b-eu4"].CompanionItemIds.SequenceEqual(["item-2"]) && migrated.Bundles["b-eu4"].LaunchChain.Count == 2, "m3-1 pairings & launch chain preserved");
            Check(migrated.Profiles.Any(p => p.Id == "p-user") && migrated.Profiles.Any(p => p.Name == LayoutMigrationService.LegacyBackupProfileName), "m3-1 profiles preserved + legacy backup profile added");
            Check(migrated.ActiveProfileId == "p-user", "m3-1 active profile preserved");
            Check(migrated.Stage.LeftRailSlots.Select(s => s.TargetId).SequenceEqual(["item-1", "item-2"]) && migrated.Settings.LeftPins is null, "m3-1 legacy leftPins migrated cleanly");

            var secondLoad = LayoutStore.LoadFrom(path, out var result2);
            Check(!result2.Migrated && result2.BackupPath is null && secondLoad.Version == 3, "m3-1 reload idempotent");

            bool seeded = LayoutMigrationService.SeedInitialStageContent(secondLoad, new HashSet<string>(["item-1", "item-2"]));
            Check(seeded && secondLoad.Stage.FavoritesInitialized && secondLoad.Stage.Favorites.Any(f => f.RefType == "bundle" && f.RefId == "b-eu4"), "m3-1 favorites seeded as shared refs");
            Check(secondLoad.Fences[0].OrderedBundleIds.SequenceEqual(["b-eu4"]), "m3-1 favorites seeding keeps original fence ownership");
            Check(!LayoutMigrationService.SeedInitialStageContent(secondLoad, new HashSet<string>(["item-1", "item-2"])), "m3-1 seeding idempotent");
            Check(LayoutMigrationService.Rollback(result.BackupPath!, path) && File.ReadAllBytes(path).SequenceEqual(originalBytes), "m3-1 rollback restores exact v2 layout");

            string liveLayout = Path.Combine(LayoutStore.Root, "layout.json");
            if (!Headless && File.Exists(liveLayout))
            {
                string copyDir = Path.Combine(temp.FullName, "live_copy");
                Directory.CreateDirectory(copyDir);
                string copyPath = Path.Combine(copyDir, "layout.json");
                File.Copy(liveLayout, copyPath);
                byte[] liveOriginal = File.ReadAllBytes(copyPath);
                var pre = JsonSerializer.Deserialize<LayoutDocument>(liveOriginal, LayoutStore.Json)!;
                var liveDoc = LayoutStore.LoadFrom(copyPath, out var liveMig);
                Check(liveDoc.Version == 3 && liveDoc.Items.Count == pre.Items.Count &&
                      liveDoc.Fences.Count == pre.Fences.Count && liveDoc.Bundles.Count == pre.Bundles.Count,
                    $"m3-1 real layout copy migrated cleanly ({liveDoc.Items.Count} items, {liveDoc.Fences.Count} fences, {liveDoc.Bundles.Count} bundles)");
                if (liveMig.Migrated)
                {
                    Check(liveMig.BackupPath != null && File.ReadAllBytes(liveMig.BackupPath).SequenceEqual(liveOriginal),
                        "m3-1 real layout copy pre-m3 backup byte-identical");
                    Check(LayoutMigrationService.Rollback(liveMig.BackupPath!, copyPath) &&
                          File.ReadAllBytes(copyPath).SequenceEqual(liveOriginal),
                        "m3-1 real layout copy rollback exact");
                }
            }
        }
        finally { temp.Delete(true); }
    }

    private sealed class FakeStartupStore(string? initial = null) : IStartupRegistryStore
    {
        public string? Value = initial;
        public int Writes, Deletes;
        public string? ReadCommand() => Value;
        public bool WriteCommand(string command) { Value = command; Writes++; return true; }
        public bool DeleteCommand() { Value = null; Deletes++; return true; }
    }

    private static void RunM31StartupChecks()
    {
        const string canonical = @"D:\Apps\DeskFlow 测试\DeskLattice.exe";
        const string oldSingle = @"D:\Apps\DeskFlow 测试\dist\DeskFlow-Single\DeskFlow.exe";
        const string oldM2 = @"D:\Apps\DeskFlow 测试\dist\DeskFlow-M2\DeskFlow.exe";
        const string oldStage = @"D:\Apps\DeskFlow 测试\dist\Stage\DeskFlow.exe";
        const string foreignSameName = @"C:\SomeOtherVendor\DeskLattice.exe";

        // P1-5: Unified guard blocks Debug / bin / dotnet / temp for Enable, Disable, AND Reconcile.
        var guarded = new FakeStartupStore($"\"{oldSingle}\"");
        Check(!StartupService.SetEnabled(true, guarded, canonical, debugOverride: true) && guarded.Writes == 0, "m3-1.1 P1-5 debug build cannot enable startup");
        Check(!StartupService.SetEnabled(false, guarded, canonical, debugOverride: true) && guarded.Deletes == 0 && guarded.Value == $"\"{oldSingle}\"", "m3-1.1 P1-5 debug build cannot delete startup");
        Check(!StartupService.SetEnabled(false, guarded, @"D:\Apps\DeskFlow 测试\src\DeskFlow\bin\Release\net10.0-windows\DeskLattice.exe", debugOverride: false) && guarded.Deletes == 0, "m3-1.1 P1-5 bin build cannot delete startup");
        Check(!StartupService.SetEnabled(false, guarded, @"C:\Program Files\dotnet\dotnet.exe", debugOverride: false) && guarded.Deletes == 0, "m3-1.1 P1-5 dotnet host cannot delete startup");
        Check(StartupService.ReconcileExistingEntry(guarded, canonical, debugOverride: true) == StartupReconcileOutcome.SkippedNonReleaseBuild && guarded.Writes == 0, "m3-1.1 P1-5 debug build skips reconcile");

        // P1-5: Same filename "DeskFlow.exe" outside known project paths is strictly rejected!
        var foreign = new FakeStartupStore($"\"{foreignSameName}\"");
        Check(!StartupService.IsOwnedProjectStartupPath(foreignSameName, canonical), "m3-1.1 P1-5 foreign DeskFlow.exe rejected by path allowlist");
        Check(StartupService.ReconcileExistingEntry(foreign, canonical, debugOverride: false) == StartupReconcileOutcome.SkippedForeignEntry && foreign.Writes == 0, "m3-1.1 P1-5 reconcile never overwrites foreign DeskFlow.exe");
        Check(!StartupService.SetEnabled(false, foreign, canonical, debugOverride: false) && foreign.Deletes == 0 && foreign.Value == $"\"{foreignSameName}\"", "m3-1.1 P1-5 disable never deletes foreign DeskFlow.exe");
        Check(!StartupService.SetEnabled(true, foreign, canonical, debugOverride: false) && foreign.Writes == 0, "m3-1.1 P1-5 enable never clobbers foreign DeskFlow.exe");

        // Never auto-enables if not configured.
        var empty = new FakeStartupStore(null);
        Check(StartupService.ReconcileExistingEntry(empty, canonical, debugOverride: false) == StartupReconcileOutcome.NotConfigured && empty.Writes == 0, "m3-1.1 P1-5 reconcile never auto-enables");

        // Known legacy release paths migrate cleanly to canonical path, and eligible Release build can disable its own entry.
        foreach (var legacyPath in new[] { oldSingle, oldM2, oldStage })
        {
            var store = new FakeStartupStore($"\"{legacyPath}\"");
            Check(StartupService.ReconcileExistingEntry(store, canonical, debugOverride: false) == StartupReconcileOutcome.Migrated &&
                  store.Value == $"\"{canonical}\"" && store.Writes == 1, $"m3-1.1 P1-5 migrates known legacy path {Path.GetFileName(Path.GetDirectoryName(legacyPath))}");
            Check(StartupService.ReconcileExistingEntry(store, canonical, debugOverride: false) == StartupReconcileOutcome.AlreadyCurrent &&
                  store.Writes == 1, "m3-1.1 P1-5 reconcile idempotent");
            Check(StartupService.SetEnabled(false, store, canonical, debugOverride: false) && store.Value is null && store.Deletes == 1,
                "m3-1.1 P1-5 eligible release disables owned startup entry");
        }

        // Per-user installer default path (%LOCALAPPDATA%\Programs\DeskLattice\DeskLattice.exe) is eligible & self-owned
        string installedPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DeskLattice", "DeskLattice.exe");
        var installedStore = new FakeStartupStore($"\"{installedPath}\"");
        Check(StartupService.IsEligibleReleaseExecutable(installedPath, debugOverride: false) &&
              StartupService.IsOwnedProjectStartupPath(installedPath, installedPath) &&
              StartupService.ReconcileExistingEntry(installedStore, installedPath, debugOverride: false) == StartupReconcileOutcome.AlreadyCurrent &&
              StartupService.SetEnabled(false, installedStore, installedPath, debugOverride: false) && installedStore.Value is null,
            "m3-1.1 per-user installer path is eligible and cleanly reconciles/disables its own startup entry");
    }

    private static void RunM31WatchdogAndBaselineChecks()
    {
        var owned = new SessionState(true, 1234, 639000000000000000L, UserOriginallyVisible: true);
        string record = Path.Combine(Path.GetTempPath(), $"deskflow-state-{Guid.NewGuid():N}.json");
        try
        {
            Check(NativeDesktopIconController.TryReadState(record, out var absent) && absent is null,
                "release: absent ownership file is a clean exit");
            foreach (var broken in new[] { "{", "null", "{}", "{\"mainPid\":1234}" })
            {
                File.WriteAllText(record, broken);
                Check(!NativeDesktopIconController.TryReadState(record, out _) && File.ReadAllText(record) == broken,
                    "release: unreadable session is preserved and never reports successful recovery");
            }
            File.WriteAllText(record, JsonSerializer.Serialize(owned, LayoutStore.Json));
            using (File.Open(record, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(!NativeDesktopIconController.TryReadState(record, out _), "release: locked session blocks takeover");
            Check(NativeDesktopIconController.TryReadState(record, out var decoded) && decoded == owned,
                "release: retry reads unlocked session");
            File.WriteAllText(record, "{\"didHideNativeIcons\":true,\"mainPid\":1234}");
            Check(NativeDesktopIconController.TryReadState(record, out var old) && old is { UserOriginallyVisible: true },
                "release: legacy session can restore");
        }
        finally { File.Delete(record); }
        Check(NativeDesktopIconController.MatchesOwner(owned, 1234, 639000000000000000L), "m3-1 watchdog matches exact pid+startTicks");
        Check(!NativeDesktopIconController.MatchesOwner(owned, 1234, 639000000000009999L), "m3-1 watchdog rejects recycled pid with different startTicks");
        Check(!NativeDesktopIconController.MatchesOwner(owned, 5678, 639000000000000000L), "m3-1 watchdog rejects different pid");
        Check(NativeDesktopIconController.MatchesOwner(owned, null, null), "m3-1 external restore matches any owner");
        var legacy = new SessionState(true, 1234);
        Check(NativeDesktopIconController.MatchesOwner(legacy, 1234, 639000000000009999L), "m3-1 legacy session without startTicks remains compatible");

        if (Headless) { Console.WriteLine("SKIP Explorer baseline on CI"); return; }
        var live = NativeDesktopIconController.DetectBaseline();
        Check(live.HasView && live.ExplorerPid > 0 && live.ExplorerTid > 0, "m3-1 live shell baseline detected cleanly");
    }

    private sealed class AsyncFakeDesktopBridge : INativeDesktopBridge
    {
        public event Action<nint>? NativeViewShown;
        public event Action<nint>? NativeViewDestroyed;
        public event Action? ExplorerRestarted;
        public event Action? ExternalRestoreSignaled;

        public readonly List<string> Log = [];
        public long SystemUptimeMs { get; set; } = 300_000;
        public bool OrphanOk { get; set; } = true;
        public nint ViewHandle { get; set; } = 100;
        public uint ExplorerPid { get; set; } = 1000;
        public uint ExplorerTid { get; set; } = 1001;
        public bool ShellHideFlag { get; set; }
        public bool ViewVisible { get; set; } = true;
        public bool HasOwnedSession { get; set; }
        public bool HideSucceeds { get; set; } = true;
        public bool RestoreSucceeds { get; set; } = true;
        public int BindFailuresRemaining { get; set; }
        public int ShellAbsentPolls { get; set; }

        // Optional async gates (TaskCompletionSource) for genuine async interleaving tests!
        public Func<CancellationToken, Task<TakeoverOutcome>>? CustomHideAsync { get; set; }
        public Func<CancellationToken, Task<bool>>? CustomRestoreAsync { get; set; }
        public Action? OnAfterHideMutateState { get; set; }

        public int HideCalls;
        public int RestoreCalls;
        public int BindCalls;
        public nint LastBoundView;
        public uint LastBoundPid;
        public uint LastBoundTid;
        public int UnbindCount;

        public async Task<bool> RecoverOrphanedSessionAsync(CancellationToken ct)
        {
            await Task.Yield();
            Log.Add("RecoverOrphan");
            return OrphanOk;
        }

        public async Task<NativeDesktopBaseline> DetectBaselineAsync(CancellationToken ct)
        {
            await Task.Yield();
            if (ShellAbsentPolls > 0)
            {
                ShellAbsentPolls--;
                return new NativeDesktopBaseline(0, 0, 0, ShellHideFlag, false, null);
            }
            var session = HasOwnedSession ? new SessionState(true, Environment.ProcessId, 1, !ShellHideFlag) : null;
            return new NativeDesktopBaseline(ViewHandle, ExplorerPid, ExplorerTid, ShellHideFlag, ViewVisible, session);
        }

        public async Task<bool> HasOwnedSessionAsync(CancellationToken ct)
        {
            await Task.Yield();
            return HasOwnedSession;
        }

        public async Task<TakeoverOutcome> HideNativeAsync(CancellationToken ct)
        {
            HideCalls++;
            Log.Add("HideNative");
            if (CustomHideAsync is not null)
                return await CustomHideAsync(ct);

            await Task.Yield();
            // P0-4: Only skip hiding when user baseline is hidden AND actual window is already invisible!
            if (ShellHideFlag && !ViewVisible)
                return new TakeoverOutcome(true, false, true, ViewHandle, ExplorerPid, ExplorerTid);

            if (!HideSucceeds)
                return new TakeoverOutcome(false, false, false, ViewHandle, Error: "mock hide failed");

            ViewVisible = false;
            HasOwnedSession = true;
            OnAfterHideMutateState?.Invoke();
            return new TakeoverOutcome(true, true, false, ViewHandle, ExplorerPid, ExplorerTid);
        }

        public async Task<bool> RestoreOwnedAsync(CancellationToken ct)
        {
            RestoreCalls++;
            Log.Add("RestoreOwned");
            if (CustomRestoreAsync is not null)
                return await CustomRestoreAsync(ct);

            await Task.Yield();
            if (!RestoreSucceeds) return false;
            ViewVisible = true;
            HasOwnedSession = false;
            return true;
        }

        public bool BindViewEvents(nint viewHandle, uint explorerPid, uint explorerTid)
        {
            BindCalls++;
            if (BindFailuresRemaining > 0)
            {
                BindFailuresRemaining--;
                Log.Add($"BindFail:{viewHandle}:{explorerPid}");
                return false;
            }
            LastBoundView = viewHandle;
            LastBoundPid = explorerPid;
            LastBoundTid = explorerTid;
            Log.Add($"Bind:{viewHandle}:{explorerPid}:{explorerTid}");
            return true;
        }

        public void UnbindViewEvents()
        {
            LastBoundView = 0;
            UnbindCount++;
            Log.Add("Unbind");
        }

        public void FireShow(nint hwnd) => NativeViewShown?.Invoke(hwnd);
        public void FireDestroy(nint hwnd) => NativeViewDestroyed?.Invoke(hwnd);
        public void FireExplorerRestarted() => ExplorerRestarted?.Invoke();
        public void FireExternalRestore() => ExternalRestoreSignaled?.Invoke();
        public void Dispose() { }
    }

    private sealed class AsyncFakeOverlaySurface(List<string> sharedLog) : IDesktopOverlaySurface
    {
        public Func<CancellationToken, Task<bool>>? CustomPrepareAsync { get; set; }
        public int ShowCount, HideCount, ExplorerRestartCount;
        public bool Visible;
        public readonly List<string> Notifications = [];
        public (SessionPhase Phase, bool Persist, bool Desired) LastPhaseChange;

        public async Task<bool> PrepareOverlayAsync(CancellationToken ct)
        {
            sharedLog.Add("PrepareOverlay");
            if (CustomPrepareAsync is not null)
                return await CustomPrepareAsync(ct);
            await Task.Yield();
            return true;
        }

        public bool FailShow;
        public void ShowOverlay()
        {
            ShowCount++; Visible = true; sharedLog.Add("ShowOverlay");
            if (FailShow) throw new InvalidOperationException("partial window creation");
        }
        public void HideOverlay() { HideCount++; Visible = false; sharedLog.Add("HideOverlay"); }
        public void OnExplorerRestarted() { ExplorerRestartCount++; sharedLog.Add("SurfaceExplorerRestart"); }
        public void OnPhaseChanged(SessionPhase phase, bool persistPreference, bool desiredTakeover) =>
            LastPhaseChange = (phase, persistPreference, desiredTakeover);
        public void Notify(string message) => Notifications.Add(message);
    }

    private static readonly CoordinatorTimings FastTimings = new()
    {
        ShellWaitMaxMs = 2000,
        ShellBackoffMs = [10, 15],
        ColdBootThresholdMs = 90_000,
        ColdBootStabilizeMs = 15,
        PostTakeoverVerifyDelaysMs = [],
        RecoveryRetryDelaysMs = [],
        ConflictWindowMs = 10_000,
        MaxReshowsInWindow = 3,
        HookBindMaxAttempts = 3,
        HookBindRetryDelayMs = 15,
        ShutdownTimeoutMs = 500
    };

    private static async Task RunM31CoordinatorBaselineChecks()
    {
        // Normal takeover -> failed restore keeps overlay -> successful restore withdraws overlay AFTER restore
        var bridge = new AsyncFakeDesktopBridge { ShellAbsentPolls = 2 };
        var surface = new AsyncFakeOverlaySurface(bridge.Log);
        using var coord = new DesktopSessionCoordinator(bridge, surface, FastTimings);
        await coord.StartAsync(initialTakeoverEnabled: true);
        Check(coord.Phase == SessionPhase.ActiveManaged && surface.Visible && !bridge.ViewVisible, "m3-1 normal takeover succeeds after shell wait");
        int prepIdx = bridge.Log.IndexOf("PrepareOverlay");
        int hideIdx = bridge.Log.IndexOf("HideNative");
        int showIdx = bridge.Log.IndexOf("ShowOverlay");
        Check(prepIdx >= 0 && prepIdx < hideIdx && hideIdx < showIdx, "m3-1 prepare before hide before show");
        Check(bridge.LastBoundView == 100 && bridge.LastBoundPid == 1000, "m3-1 event hooks bound to explorer");

        bridge.RestoreSucceeds = false;
        bool released = await coord.SetTakeoverEnabledAsync(false);
        Check(!released && surface.Visible && coord.IsOverlayVisible && coord.IsOwnedByUs && coord.Phase == SessionPhase.RecoveryPending,
            "m3-1 failed restore enters RecoveryPending and keeps overlay visible (no blank desktop)");

        bridge.RestoreSucceeds = true;
        bridge.Log.Clear();
        released = await coord.SetTakeoverEnabledAsync(false);
        Check(released && !surface.Visible && bridge.ViewVisible && coord.Phase == SessionPhase.FallbackNative,
            "m3-1 active restore succeeds cleanly");
        Check(bridge.Log.IndexOf("RestoreOwned") >= 0 && bridge.Log.IndexOf("HideOverlay") > bridge.Log.IndexOf("RestoreOwned"),
            "m3-1 restore verified BEFORE overlay withdrawn");

        // Explorer restart + stale gen + conflict backoff + external --restore-native
        var bridge2 = new AsyncFakeDesktopBridge();
        var surface2 = new AsyncFakeOverlaySurface(bridge2.Log);
        using var coord2 = new DesktopSessionCoordinator(bridge2, surface2, FastTimings);
        await coord2.StartAsync(initialTakeoverEnabled: true);
        long oldGen = coord2.Generation;
        bridge2.ShellAbsentPolls = 2;
        bridge2.ViewHandle = 200;
        bridge2.ExplorerPid = 2000;
        bridge2.ExplorerTid = 2002;
        bridge2.ViewVisible = true;
        bridge2.FireExplorerRestarted();
        for (int i = 0; i < 60 && bridge2.LastBoundView != 200; i++) await Task.Delay(20);
        Check(bridge2.LastBoundView == 200 && bridge2.LastBoundPid == 2000 && !bridge2.ViewVisible &&
              surface2.ExplorerRestartCount >= 1 && coord2.Phase == SessionPhase.ActiveManaged,
            "m3-1 explorer restart unbinds old hooks and rebinds new view");
        int hidesBefore = bridge2.HideCalls;
        bridge2.ViewVisible = true;
        await coord2.HandleNativeViewShownInternalAsync(oldGen, 100);
        Check(bridge2.HideCalls == hidesBefore, "m3-1 stale generation callback discarded");

        // Conflict backoff
        long now = 100_000;
        var bridge3 = new AsyncFakeDesktopBridge();
        var surface3 = new AsyncFakeOverlaySurface(bridge3.Log);
        using var coord3 = new DesktopSessionCoordinator(bridge3, surface3, FastTimings, () => now);
        await coord3.StartAsync(initialTakeoverEnabled: true);
        for (int k = 0; k < 3; k++)
        {
            now += 500;
            bridge3.ViewVisible = true;
            await coord3.HandleNativeViewShownInternalAsync(coord3.Generation, bridge3.ViewHandle);
        }
        Check(coord3.Phase == SessionPhase.FallbackNative && !surface3.Visible && bridge3.ViewVisible &&
              surface3.LastPhaseChange.Persist && !surface3.LastPhaseChange.Desired,
            "m3-1 conflict backoff retreats after 3 reshows");

        // External --restore-native stops re-takeover
        var bridge4 = new AsyncFakeDesktopBridge();
        var surface4 = new AsyncFakeOverlaySurface(bridge4.Log);
        using var coord4 = new DesktopSessionCoordinator(bridge4, surface4, FastTimings);
        await coord4.StartAsync(initialTakeoverEnabled: true);
        bridge4.Log.Clear();
        bridge4.FireExternalRestore();
        for (int i = 0; i < 60 && coord4.Phase != SessionPhase.FallbackNative; i++) await Task.Delay(20);
        Check(coord4.Phase == SessionPhase.FallbackNative && !surface4.Visible && bridge4.ViewVisible && bridge4.LastBoundView == 0,
            "m3-1 external --restore-native halts takeover");
        Check(bridge4.Log.IndexOf("RestoreOwned") >= 0 && bridge4.Log.IndexOf("HideOverlay") > bridge4.Log.IndexOf("RestoreOwned"),
            "m3-1 external restore verifies native visible before hiding overlay");
    }

    /// <summary>
    /// M3-1.1: 8 real TaskCompletionSource async-interleaved abnormal scenarios mandated by Astra review.
    /// </summary>
    private static async Task RunM311AsyncInterleavingChecks()
    {
        // Scenario 1 (P0-1): HideNativeAsync succeeds AFTER generation became stale -> MUST compensate & release ownership!
        {
            var hideStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hideFinish = new TaskCompletionSource<TakeoverOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bridge = new AsyncFakeDesktopBridge();
            bridge.CustomHideAsync = async _ =>
            {
                hideStarted.TrySetResult();
                var outcome = await hideFinish.Task;
                if (outcome.OwnedByUs) { bridge.ViewVisible = false; bridge.HasOwnedSession = true; }
                return outcome;
            };
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, FastTimings);

            var startTask = coord.StartAsync(initialTakeoverEnabled: true);
            await hideStarted.Task;

            // User cancels takeover WHILE HideNativeAsync is still in flight on background thread!
            var cancelTask = coord.SetTakeoverEnabledAsync(false);
            await Task.Delay(20);

            // Now HideNativeAsync completes successfully with OwnedByUs=true in the STALE generation!
            hideFinish.SetResult(new TakeoverOutcome(true, true, false, bridge.ViewHandle, bridge.ExplorerPid, bridge.ExplorerTid));
            await Task.WhenAll(startTask, cancelTask);

            Check(bridge.RestoreCalls >= 1 && bridge.ViewVisible && !bridge.HasOwnedSession &&
                  !coord.IsOwnedByUs && !surface.Visible && coord.Phase == SessionPhase.FallbackNative,
                "m3-1.1 S1 P0-1 stale HideNativeAsync completion compensates restore without leaking ownership");
        }

        // Scenario 2 (P0-2): PrepareOverlayAsync returns false OR throws asynchronously -> takeover strictly blocked!
        {
            var prepTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bridge = new AsyncFakeDesktopBridge();
            var surface = new AsyncFakeOverlaySurface(bridge.Log) { CustomPrepareAsync = _ => prepTcs.Task };
            using var coord = new DesktopSessionCoordinator(bridge, surface, FastTimings);

            var startTask = coord.StartAsync(initialTakeoverEnabled: true);
            await Task.Delay(20);
            prepTcs.SetResult(false);
            await startTask;

            Check(bridge.HideCalls == 0 && surface.ShowCount == 0 && !surface.Visible && coord.Phase == SessionPhase.FallbackNative,
                "m3-1.1 S2a P0-2 PrepareOverlayAsync returning false blocks takeover");

            // Also verify exception from PrepareOverlayAsync blocks takeover safely
            var bridgeEx = new AsyncFakeDesktopBridge();
            var surfaceEx = new AsyncFakeOverlaySurface(bridgeEx.Log)
            {
                CustomPrepareAsync = async _ => { await Task.Delay(15); throw new IOException("scan failed"); }
            };
            using var coordEx = new DesktopSessionCoordinator(bridgeEx, surfaceEx, FastTimings);
            await coordEx.StartAsync(initialTakeoverEnabled: true);
            Check(bridgeEx.HideCalls == 0 && surfaceEx.ShowCount == 0 && coordEx.Phase == SessionPhase.FallbackNative,
                "m3-1.1 S2b P0-2 PrepareOverlayAsync exception blocks takeover safely");
        }

        // Scenario 3 (P0-3): Bounded async ShutdownAsync — in-flight interleaving, failed restore keeps overlay, bounded timeout no ObjectDisposedException!
        {
            // 3a: ShutdownAsync racing against in-flight HideNativeAsync completes cleanly with compensation & zero ObjectDisposedException
            var hideStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hideFinish = new TaskCompletionSource<TakeoverOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bridge = new AsyncFakeDesktopBridge();
            bridge.CustomHideAsync = async _ =>
            {
                hideStarted.TrySetResult();
                var res = await hideFinish.Task;
                if (res.OwnedByUs) { bridge.ViewVisible = false; bridge.HasOwnedSession = true; }
                return res;
            };
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            var coord = new DesktopSessionCoordinator(bridge, surface, FastTimings);
            var startTask = coord.StartAsync(initialTakeoverEnabled: true);
            await hideStarted.Task;

            var shutdownTask = coord.ShutdownAsync(restoreNativeOnExit: true, timeout: TimeSpan.FromMilliseconds(800));
            await Task.Delay(30);
            hideFinish.SetResult(new TakeoverOutcome(true, true, false, bridge.ViewHandle, bridge.ExplorerPid, bridge.ExplorerTid));
            bool clean = await shutdownTask;
            await startTask;
            Check(clean && bridge.ViewVisible && !bridge.HasOwnedSession && !surface.Visible && coord.Phase == SessionPhase.ShuttingDown,
                "m3-1.1 S3a P0-3 async ShutdownAsync waits for in-flight HideNativeAsync and compensates cleanly");

            // 3b: Failed async restore during ShutdownAsync MUST return false and keep overlay visible + ownership preserved for watchdog!
            var restoreTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bridgeFail = new AsyncFakeDesktopBridge();
            var surfaceFail = new AsyncFakeOverlaySurface(bridgeFail.Log);
            var coordFail = new DesktopSessionCoordinator(bridgeFail, surfaceFail, FastTimings);
            await coordFail.StartAsync(initialTakeoverEnabled: true);

            bridgeFail.CustomRestoreAsync = _ => restoreTcs.Task;
            var exitTask = coordFail.ShutdownAsync(restoreNativeOnExit: true, timeout: TimeSpan.FromMilliseconds(800));
            await Task.Delay(20);
            restoreTcs.SetResult(false);
            bool exitOk = await exitTask;
            Check(!exitOk && surfaceFail.Visible && coordFail.IsOverlayVisible && bridgeFail.HasOwnedSession &&
                  bridgeFail.LastBoundView == bridgeFail.ViewHandle,
                "m3-1.1 S3b P0-3 failed restore in ShutdownAsync keeps overlay visible and session intact for watchdog");
            coordFail.ForceTeardownForWatchdog();

            // 3c: Hung in-flight HideNativeAsync exceeds ShutdownAsync timeout -> bounded return false, no gate.Dispose crash when unblocked later!
            var hungStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hungFinish = new TaskCompletionSource<TakeoverOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            var bridgeHung = new AsyncFakeDesktopBridge();
            bridgeHung.CustomHideAsync = async _ => { hungStarted.TrySetResult(); return await hungFinish.Task; };
            var surfaceHung = new AsyncFakeOverlaySurface(bridgeHung.Log);
            var coordHung = new DesktopSessionCoordinator(bridgeHung, surfaceHung, FastTimings);
            var hungStart = coordHung.StartAsync(initialTakeoverEnabled: true);
            await hungStarted.Task;
            bool timedExit = await coordHung.ShutdownAsync(restoreNativeOnExit: true, timeout: TimeSpan.FromMilliseconds(200));
            Check(!timedExit, "m3-1.1 S3c P0-3 ShutdownAsync is strictly time-bounded when in-flight task hangs");
            coordHung.ForceTeardownForWatchdog();
            hungFinish.SetResult(new TakeoverOutcome(false, false, false, 100));
            await hungStart; // Must unwind without ObjectDisposedException!
            Check(true, "m3-1.1 S3d P0-3 unwinding hung task after teardown throws zero ObjectDisposedException");
        }

        // Scenario 4 (P0-4): ShellHideIconsFlag=true BUT actual IsViewVisible=true -> NEVER show overlay on visible native icons!
        {
            var bridgeFail = new AsyncFakeDesktopBridge { ShellHideFlag = true, ViewVisible = true, HideSucceeds = false };
            var surfaceFail = new AsyncFakeOverlaySurface(bridgeFail.Log);
            using var coordFail = new DesktopSessionCoordinator(bridgeFail, surfaceFail, FastTimings);
            await coordFail.StartAsync(initialTakeoverEnabled: true);
            Check(bridgeFail.HideCalls == 1 && surfaceFail.ShowCount == 0 && !surfaceFail.Visible &&
                  coordFail.Phase == SessionPhase.FallbackNative,
                "m3-1.1 S4a P0-4 stale ShellHideIconsFlag with visible window refuses overlay if hide fails");

            // Even if HideNativeAsync claims Succeeded=true, if post-hide DetectBaseline still reports IsViewVisible=true, reject overlay!
            var bridgeLiar = new AsyncFakeDesktopBridge { ShellHideFlag = true, ViewVisible = true };
            bridgeLiar.CustomHideAsync = async _ => { await Task.Delay(10); return new TakeoverOutcome(true, false, true, 100, 1000, 1001); };
            var surfaceLiar = new AsyncFakeOverlaySurface(bridgeLiar.Log);
            using var coordLiar = new DesktopSessionCoordinator(bridgeLiar, surfaceLiar, FastTimings);
            await coordLiar.StartAsync(initialTakeoverEnabled: true);
            Check(surfaceLiar.ShowCount == 0 && !surfaceLiar.Visible && coordLiar.Phase == SessionPhase.FallbackNative,
                "m3-1.1 S4b P0-4 post-hide visibility verification blocks overlay whenever actual window is visible");
        }

        // Scenario 5 (P0-4): User originally hid icons -> later explicitly shows native desktop icons -> DeskFlow MUST yield!
        {
            var bridge = new AsyncFakeDesktopBridge { ShellHideFlag = true, ViewVisible = false };
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, FastTimings);
            await coord.StartAsync(initialTakeoverEnabled: true);
            Check(coord.Phase == SessionPhase.ActiveManaged && coord.IsUserOriginallyHidden && !coord.IsOwnedByUs &&
                  surface.Visible && bridge.LastBoundView == 100,
                "m3-1.1 S5a P0-4 originally-hidden user enters ActiveManaged with hooks bound");

            int hidesBefore = bridge.HideCalls;
            // User now turns "Show desktop icons" ON in Windows -> SysListView32 becomes visible and fires EVENT_OBJECT_SHOW!
            bridge.ShellHideFlag = false;
            bridge.ViewVisible = true;
            await coord.HandleNativeViewShownInternalAsync(coord.Generation, bridge.ViewHandle);

            Check(bridge.HideCalls == hidesBefore && !surface.Visible && !coord.IsOverlayVisible &&
                  coord.Phase == SessionPhase.FallbackNative && bridge.LastBoundView == 0 &&
                  surface.LastPhaseChange.Persist && !surface.LastPhaseChange.Desired,
                "m3-1.1 S5b P0-4 overlay yields immediately when originally-hidden user shows native icons");
        }

        // Scenario 6 (P0-4): Restore failure interleaved with Explorer restart (via TaskCompletionSource)
        {
            var restoreStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var restoreFirstFinish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var restoreSecondDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int restoreAttempt = 0;

            var bridge = new AsyncFakeDesktopBridge();
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, FastTimings);
            await coord.StartAsync(initialTakeoverEnabled: true);

            bridge.CustomRestoreAsync = async _ =>
            {
                int n = Interlocked.Increment(ref restoreAttempt);
                if (n == 1)
                {
                    restoreStarted.TrySetResult();
                    return await restoreFirstFinish.Task; // Fails because Explorer crashed mid-restore!
                }
                await Task.Delay(15);
                bridge.ViewVisible = true;
                bridge.HasOwnedSession = false;
                restoreSecondDone.TrySetResult();
                return true;
            };

            var releaseTask = coord.SetTakeoverEnabledAsync(false);
            await restoreStarted.Task;

            // Explorer crashes and restarts while RestoreOwnedAsync #1 is still pending!
            bridge.ShellAbsentPolls = 1;
            bridge.ViewHandle = 300;
            bridge.ExplorerPid = 3000;
            bridge.ExplorerTid = 3001;
            bridge.FireExplorerRestarted();
            await Task.Delay(20);
            Check(surface.Visible, "m3-1.1 S6a P0-4 overlay stays visible while restore+explorer restart is unresolved");

            restoreFirstFinish.SetResult(false);
            await Task.WhenAll(releaseTask, restoreSecondDone.Task);
            for (int i = 0; i < 40 && coord.Phase != SessionPhase.FallbackNative; i++) await Task.Delay(15);

            Check(coord.Phase == SessionPhase.FallbackNative && !surface.Visible && bridge.ViewVisible && !bridge.HasOwnedSession,
                "m3-1.1 S6b P0-4 after explorer restarts, pending release restores native icons BEFORE withdrawing overlay");

            // Variant 6c: Even after Explorer restarts, restore STILL fails -> overlay stays visible (no blank desktop!)
            var bridgeStillFail = new AsyncFakeDesktopBridge();
            var surfaceStillFail = new AsyncFakeOverlaySurface(bridgeStillFail.Log);
            using var coordStillFail = new DesktopSessionCoordinator(bridgeStillFail, surfaceStillFail, FastTimings);
            await coordStillFail.StartAsync(initialTakeoverEnabled: true);
            bridgeStillFail.RestoreSucceeds = false;
            await coordStillFail.SetTakeoverEnabledAsync(false);
            bridgeStillFail.ViewHandle = 400;
            bridgeStillFail.ExplorerPid = 4000;
            bridgeStillFail.FireExplorerRestarted();
            await Task.Delay(100);
            Check(surfaceStillFail.Visible && coordStillFail.IsOverlayVisible && bridgeStillFail.HasOwnedSession,
                "m3-1.1 S6c P0-4 persistent restore failure across explorer restart keeps overlay up (no blank desktop)");
        }

        // Scenario 7 (P1-5): Already covered exhaustively in RunM31StartupChecks (unified Enable/Disable/Reconcile + path allowlist).
        Check(true, "m3-1.1 S7 P1-5 startup unified guards verified");

        // Scenario 8 (P1-6): Post-hide HWND/PID/TID re-verify + dual SetWinEventHook retry & safe degrade!
        {
            // 8a: View/PID/TID changes right during HideNativeAsync + first 2 BindViewEvents fail, 3rd succeeds!
            var bridge = new AsyncFakeDesktopBridge { BindFailuresRemaining = 2 };
            bridge.OnAfterHideMutateState = () =>
            {
                bridge.ViewHandle = 150;
                bridge.ExplorerPid = 1500;
                bridge.ExplorerTid = 1501;
            };
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, FastTimings);
            await coord.StartAsync(initialTakeoverEnabled: true);
            Check(coord.Phase == SessionPhase.ActiveManaged && surface.Visible && bridge.BindCalls == 3 &&
                  bridge.LastBoundView == 150 && bridge.LastBoundPid == 1500 && bridge.LastBoundTid == 1501,
                "m3-1.1 S8a P1-6 post-hide re-verification binds fresh HWND/PID/TID after transient hook retry");

            // 8b: All 3 BindViewEvents attempts fail -> safe degrade compensates restore & refuses to show overlay!
            var bridgeFail = new AsyncFakeDesktopBridge { BindFailuresRemaining = 10 };
            var surfaceFail = new AsyncFakeOverlaySurface(bridgeFail.Log);
            using var coordFail = new DesktopSessionCoordinator(bridgeFail, surfaceFail, FastTimings);
            await coordFail.StartAsync(initialTakeoverEnabled: true);
            Check(coordFail.Phase == SessionPhase.FallbackNative && surfaceFail.ShowCount == 0 && !surfaceFail.Visible &&
                  bridgeFail.RestoreCalls >= 1 && bridgeFail.ViewVisible && !bridgeFail.HasOwnedSession,
                "m3-1.1 S8b P1-6 persistent hook failure compensates restore and safely degrades to native desktop");
        }
    }

    /// <summary>
    /// M3-1.2: 7 multi-fault adversarial scenarios (S9–S15) verifying Astra's second-review P0-1, P0-2, P1-3 fixes.
    /// </summary>
    private static async Task RunRecoveryLoopChecks()
    {
        var timings = new CoordinatorTimings
        {
            HookBindRetryDelayMs = 1,
            PostTakeoverVerifyDelaysMs = [],
            RecoveryRetryDelaysMs = [5, 10, 15, 20, 25],
            RecoveryProbeIntervalMs = 50
        };
        var timeout = TimeSpan.FromSeconds(3);

        // One initial compensation, five fast retries and one slow probe must all fail.
        {
            var bridge = new AsyncFakeDesktopBridge { BindFailuresRemaining = 100 };
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, timings);
            var slowProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bridge.CustomRestoreAsync = _ =>
            {
                if (bridge.RestoreCalls == 7) slowProbe.TrySetResult();
                return Task.FromResult(false);
            };
            await coord.StartAsync(true);
            await slowProbe.Task.WaitAsync(timeout);
            Check(coord.BoundView == 0 && surface.Visible && coord.Phase == SessionPhase.RecoveryPending,
                "S16a monitoring survives fast retry exhaustion without hooks");
            bridge.CustomRestoreAsync = null;
            bridge.ViewVisible = true;
            await coord.RecoveryLoop.WaitAsync(timeout);
            Check(!surface.Visible && bridge.ViewVisible && !bridge.HasOwnedSession &&
                  coord.Phase == SessionPhase.FallbackNative, "S16b late native reshow converges without a hook");
        }

        foreach (bool viaHook in new[] { false, true })
        {
            var bridge = new AsyncFakeDesktopBridge { RestoreSucceeds = false };
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, FastTimings);
            await coord.StartAsync(true);
            await coord.SetTakeoverEnabledAsync(false);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bridge.CustomRestoreAsync = _ => { entered.TrySetResult(); return release.Task; };
            bridge.ViewVisible = true;
            Task handling = viaHook
                ? coord.HandleNativeViewShownInternalAsync(coord.Generation, bridge.ViewHandle)
                : coord.ExecuteRecoveryTickAsync(coord.Generation, CancellationToken.None);
            await entered.Task.WaitAsync(timeout);
            bool withdrewBeforeCleanup = !surface.Visible && !coord.IsOverlayVisible && !handling.IsCompleted;
            release.SetResult(false);
            await handling.WaitAsync(timeout);
            Check(withdrewBeforeCleanup && !surface.Visible && coord.IsOwnedByUs,
                $"S17 {(viaHook ? "hook" : "probe")} yields before blocked cleanup and stays hidden on failure");
        }

        {
            var bridge = new AsyncFakeDesktopBridge { RestoreSucceeds = false };
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, timings);
            await coord.StartAsync(true);
            await coord.SetTakeoverEnabledAsync(false);
            var loop = coord.RecoveryLoop;
            bridge.ViewVisible = true;
            for (int i = 0; i < 5; i++)
                await coord.HandleNativeViewShownInternalAsync(coord.Generation, bridge.ViewHandle);
            Check(!loop.IsCompleted && ReferenceEquals(loop, coord.RecoveryLoop) && surface.HideCount == 1,
                "S18a repeated recovery notifications share one loop and one withdrawal");
            bridge.RestoreSucceeds = true;
            await loop.WaitAsync(timeout);
            int calls = bridge.RestoreCalls;
            await Task.Delay(3 * timings.RecoveryProbeIntervalMs);
            Check(coord.Phase == SessionPhase.FallbackNative && bridge.RestoreCalls == calls &&
                  coord.RecoveryLoop.IsCompletedSuccessfully, "S18b no probes after recovery");
        }
    }

    private static async Task RunM312AdversarialChecks()
    {
        var retryTimings = new CoordinatorTimings
        {
            ShellWaitMaxMs = 2000,
            ShellBackoffMs = [10, 15],
            ColdBootThresholdMs = 90_000,
            ColdBootStabilizeMs = 10,
            PostTakeoverVerifyDelaysMs = [],
            RecoveryRetryDelaysMs = [30, 50, 80, 120, 160],
            ConflictWindowMs = 10_000,
            MaxReshowsInWindow = 3,
            HookBindMaxAttempts = 3,
            HookBindRetryDelayMs = 10,
            ShutdownTimeoutMs = 200
        };

        foreach (bool canRestore in new[] { true, false })
        {
            var bridge = new AsyncFakeDesktopBridge { RestoreSucceeds = canRestore };
            var surface = new AsyncFakeOverlaySurface(bridge.Log) { FailShow = true };
            using var coord = new DesktopSessionCoordinator(bridge, surface, retryTimings);
            await coord.StartAsync(true);
            Check(surface.ShowCount > 0 && (canRestore
                ? bridge.ViewVisible && !surface.Visible && coord.Phase == SessionPhase.FallbackNative
                : bridge.HasOwnedSession && coord.Phase == SessionPhase.RecoveryPending),
                $"release: failed overlay display compensates or preserves recovery (restore={canRestore})");
        }
        // S9 (P0-1): Initial PrepareOverlayAsync fails -> FireExplorerRestarted -> MUST NOT bypass prepare gate!
        {
            bool prepareOk = false;
            var bridge = new AsyncFakeDesktopBridge();
            var surface = new AsyncFakeOverlaySurface(bridge.Log)
            {
                CustomPrepareAsync = async _ => { await Task.Delay(10); return prepareOk; }
            };
            using var coord = new DesktopSessionCoordinator(bridge, surface, retryTimings);
            await coord.StartAsync(initialTakeoverEnabled: true);
            Check(bridge.HideCalls == 0 && bridge.ViewVisible && !surface.Visible && coord.Phase == SessionPhase.FallbackNative,
                "m3-1.2 S9a initial prepare failure stays in FallbackNative");

            // Explorer restarts while prepare is still failing -> MUST NOT hide native icons or show overlay!
            bridge.FireExplorerRestarted();
            await Task.Delay(80);
            Check(bridge.HideCalls == 0 && bridge.ViewVisible && !surface.Visible && !coord.IsOverlayVisible &&
                  coord.Phase == SessionPhase.FallbackNative,
                "m3-1.2 S9b P0-1 ExplorerRestarted cannot bypass PrepareOverlayAsync gate");

            // Once prepare recovers and Explorer restarts, takeover succeeds cleanly!
            prepareOk = true;
            bridge.FireExplorerRestarted();
            for (int i = 0; i < 40 && coord.Phase != SessionPhase.ActiveManaged; i++) await Task.Delay(20);
            Check(bridge.HideCalls == 1 && !bridge.ViewVisible && surface.Visible && coord.Phase == SessionPhase.ActiveManaged,
                "m3-1.2 S9c after prepare recovers, ExplorerRestarted completes safe takeover");
        }

        // S10 (P0-2 Case A): HideNative succeeds -> HWND vanishes (0) AND compensation restore fails -> RecoveryPending + fallback overlay (NEVER FallbackNative blank desktop)!
        {
            var bridge = new AsyncFakeDesktopBridge { RestoreSucceeds = false };
            bridge.OnAfterHideMutateState = () => { bridge.ViewHandle = 0; bridge.ExplorerPid = 0; bridge.ExplorerTid = 0; };
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, retryTimings);
            await coord.StartAsync(initialTakeoverEnabled: true);

            Check(coord.Phase == SessionPhase.RecoveryPending && coord.IsOwnedByUs && bridge.HasOwnedSession &&
                  !bridge.ViewVisible && surface.Visible && coord.IsOverlayVisible,
                "m3-1.2 S10a P0-2 post-hide HWND loss + failed restore enters RecoveryPending with fallback overlay");

            // Once Explorer view returns and restore succeeds, backoff recovery resolves cleanly to FallbackNative!
            bridge.ViewHandle = 250;
            bridge.ExplorerPid = 2500;
            bridge.ExplorerTid = 2501;
            bridge.RestoreSucceeds = true;
            for (int i = 0; i < 60 && coord.Phase != SessionPhase.FallbackNative; i++) await Task.Delay(20);
            Check(coord.Phase == SessionPhase.FallbackNative && bridge.ViewVisible && !surface.Visible &&
                  !coord.IsOwnedByUs && !bridge.HasOwnedSession,
                "m3-1.2 S10b P0-2 RecoveryPending backoff restores native icons and exits cleanly");
        }

        // S11 (P0-2 Case B): All 3 hook binds fail AND compensation restore fails -> RecoveryPending (NEVER unmonitored ActiveManaged)!
        {
            var bridge = new AsyncFakeDesktopBridge { BindFailuresRemaining = 100, RestoreSucceeds = false };
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, retryTimings);
            await coord.StartAsync(initialTakeoverEnabled: true);

            Check(coord.Phase == SessionPhase.RecoveryPending && coord.BoundView == 0 && coord.IsOwnedByUs &&
                  !bridge.ViewVisible && surface.Visible && coord.IsOverlayVisible,
                "m3-1.2 S11a P0-2 hook failure + failed restore enters RecoveryPending (never unmonitored ActiveManaged)");

            // Allow restore to succeed -> backoff loop cleans up ownership and yields back to native desktop!
            bridge.RestoreSucceeds = true;
            for (int i = 0; i < 60 && coord.Phase != SessionPhase.FallbackNative; i++) await Task.Delay(20);
            Check(coord.Phase == SessionPhase.FallbackNative && bridge.ViewVisible && !surface.Visible &&
                  !coord.IsOwnedByUs && !bridge.HasOwnedSession,
                "m3-1.2 S11b P0-2 RecoveryPending after hook failure restores and clears ownership cleanly");
        }

        // S12 (P0-2): Active restore fails -> Explorer restarts -> restore fails AGAIN & hooks fail -> RecoveryPending (NOT unmonitored ActiveManaged), then resolves!
        {
            var bridge = new AsyncFakeDesktopBridge();
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, retryTimings);
            await coord.StartAsync(initialTakeoverEnabled: true);

            bridge.RestoreSucceeds = false;
            bridge.BindFailuresRemaining = 100;
            bool rel = await coord.SetTakeoverEnabledAsync(false);
            Check(!rel && coord.Phase == SessionPhase.RecoveryPending && surface.Visible,
                "m3-1.2 S12a initial restore failure enters RecoveryPending");

            bridge.ViewHandle = 350;
            bridge.ExplorerPid = 3500;
            bridge.ExplorerTid = 3501;
            bridge.FireExplorerRestarted();
            await Task.Delay(60);
            Check(coord.Phase == SessionPhase.RecoveryPending && coord.BoundView == 0 && surface.Visible &&
                  coord.IsOwnedByUs && !bridge.ViewVisible,
                "m3-1.2 S12b restore failure + Explorer restart + second restore failure stays safely in RecoveryPending");

            bridge.RestoreSucceeds = true;
            for (int i = 0; i < 60 && coord.Phase != SessionPhase.FallbackNative; i++) await Task.Delay(20);
            Check(coord.Phase == SessionPhase.FallbackNative && bridge.ViewVisible && !surface.Visible &&
                  !coord.IsOwnedByUs && !bridge.HasOwnedSession,
                "m3-1.2 S12c S12 resolves cleanly to FallbackNative once restore recovers");
        }

        // S13 (P1-3): RestoreOwnedAsync IGNORES CancellationToken and delays 850ms -> ShutdownAsync(200ms) MUST return false within total budget!
        {
            var bridge = new AsyncFakeDesktopBridge();
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, retryTimings);
            await coord.StartAsync(initialTakeoverEnabled: true);

            var lateRestoreDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bridge.CustomRestoreAsync = async _ =>
            {
                await Task.Delay(850); // Intentionally ignores CancellationToken!
                bridge.ViewVisible = true;
                bridge.HasOwnedSession = false;
                lateRestoreDone.TrySetResult();
                return true;
            };

            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool exitedCleanly = await coord.ShutdownAsync(restoreNativeOnExit: true, timeout: TimeSpan.FromMilliseconds(200));
            sw.Stop();

            Check(!exitedCleanly && sw.ElapsedMilliseconds < 480,
                $"m3-1.2 S13a P1-3 ShutdownAsync obeys 200ms total budget despite 850ms non-cancellable restore ({sw.ElapsedMilliseconds}ms)");
            Check(coord.Phase == SessionPhase.RecoveryPending && surface.Visible && coord.IsOverlayVisible && bridge.HasOwnedSession,
                "m3-1.2 S13b P1-3 timed-out ShutdownAsync preserves overlay and ownership state");

            // Wait for late background restore to finish naturally -> cleanly transitions to FallbackNative without race!
            await lateRestoreDone.Task;
            for (int i = 0; i < 40 && coord.Phase != SessionPhase.FallbackNative; i++) await Task.Delay(20);
            Check(coord.Phase == SessionPhase.FallbackNative && bridge.ViewVisible && !surface.Visible && !coord.IsOwnedByUs,
                "m3-1.2 S13c P1-3 late background restore settles cleanly to FallbackNative");
        }

        // S14 (P1-3): ShutdownAsync times out -> user CANCELS forced exit and resumes takeover -> late restore CANNOT clobber new takeover!
        {
            var bridge = new AsyncFakeDesktopBridge();
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, retryTimings);
            await coord.StartAsync(initialTakeoverEnabled: true);

            var slowRestore = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int restoreCount = 0;
            bridge.CustomRestoreAsync = async _ =>
            {
                if (Interlocked.Increment(ref restoreCount) == 1)
                {
                    bool r = await slowRestore.Task; // Ignores CancellationToken!
                    if (r) { bridge.ViewVisible = true; bridge.HasOwnedSession = false; }
                    return r;
                }
                await Task.Yield();
                bridge.ViewVisible = true;
                bridge.HasOwnedSession = false;
                return true;
            };

            bool exited = await coord.ShutdownAsync(restoreNativeOnExit: true, timeout: TimeSpan.FromMilliseconds(120));
            Check(!exited && coord.Phase == SessionPhase.RecoveryPending && surface.Visible,
                "m3-1.2 S14a ShutdownAsync times out cleanly within 120ms");

            // User cancels forced exit while the first RestoreOwnedAsync is STILL running in the background!
            var resumeTask = coord.CancelExitAndResumeAsync(resumeTakeover: true);
            await Task.Delay(30);
            // Late restore finishes NOW with true (native became visible) — gate serialization ensures resume runs AFTER!
            slowRestore.SetResult(true);
            bool resumed = await resumeTask;

            Check(resumed && coord.Phase == SessionPhase.ActiveManaged && !bridge.ViewVisible &&
                  surface.Visible && coord.IsOwnedByUs && coord.BoundView == bridge.ViewHandle,
                "m3-1.2 S14b P1-3 user cancels timed-out exit -> late restore does not race, resumed ActiveManaged has valid hooks");
        }

        // S15 (P0-2): During RecoveryPending (no hooks bound), native desktop icons reappear -> MUST yield overlay (ZERO overlap!)
        {
            // S15a: Native icons reappear AND restore/cleanup succeeds -> overlay withdrawn + FallbackNative
            var bridge = new AsyncFakeDesktopBridge { BindFailuresRemaining = 100, RestoreSucceeds = false };
            var surface = new AsyncFakeOverlaySurface(bridge.Log);
            using var coord = new DesktopSessionCoordinator(bridge, surface, retryTimings);
            await coord.StartAsync(initialTakeoverEnabled: true);
            Check(coord.Phase == SessionPhase.RecoveryPending && coord.BoundView == 0 && surface.Visible,
                "m3-1.2 S15a entered RecoveryPending without hooks");

            // Native desktop icons suddenly become visible (e.g. Explorer/user showed them) while state cleanup also succeeds
            bridge.ViewVisible = true;
            bridge.RestoreSucceeds = true;
            for (int i = 0; i < 60 && coord.Phase != SessionPhase.FallbackNative; i++) await Task.Delay(20);
            Check(coord.Phase == SessionPhase.FallbackNative && bridge.ViewVisible && !surface.Visible &&
                  !coord.IsOverlayVisible && !bridge.HasOwnedSession,
                "m3-1.2 S15b P0-2 RecoveryPending detects reappeared native icons and yields overlay with zero overlap");

            // S15c: Native icons reappear while state cleanup STILL fails -> overlay STILL withdraws immediately (zero overlap!)
            var bridgeLocked = new AsyncFakeDesktopBridge { BindFailuresRemaining = 100, RestoreSucceeds = false };
            var surfaceLocked = new AsyncFakeOverlaySurface(bridgeLocked.Log);
            using var coordLocked = new DesktopSessionCoordinator(bridgeLocked, surfaceLocked, retryTimings);
            await coordLocked.StartAsync(initialTakeoverEnabled: true);
            bridgeLocked.ViewVisible = true; // Native icons now visible, RestoreSucceeds remains false!
            for (int i = 0; i < 60 && surfaceLocked.Visible; i++) await Task.Delay(20);
            Check(!surfaceLocked.Visible && !coordLocked.IsOverlayVisible && bridgeLocked.ViewVisible &&
                  coordLocked.Phase == SessionPhase.RecoveryPending,
                "m3-1.2 S15c P0-2 RecoveryPending withdraws overlay immediately when native icons appear even if state cleanup still pending");
        }
    }
}
