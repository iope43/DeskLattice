namespace DeskFlow.Services;

// All operations touch virtual references only. Companions can have many owners.
internal sealed class LayoutEditor(LayoutDocument doc)
{
    internal FenceRecord? Games => doc.Fences.Find(f => f.Id == "game");
    internal FenceRecord Suggest(ItemRecord item)
    {
        var id = doc.SmartGrouping ? SmartDesktop.Suggest(doc,item) : RuleEngine.Category(item);
        return doc.Fences.Find(f=>f.Id==id) ?? doc.Fences.Find(f=>f.Id=="files") ?? doc.Fences[0];
    }
    internal bool Referenced(string id) => doc.Fences.Any(f => f.DockItemIds.Contains(id)) ||
        doc.Bundles.Values.Any(b => b.PrimaryItemId == id || b.CompanionItemIds.Contains(id));
    internal BundleRecord? Primary(string id) => doc.Bundles.Values.FirstOrDefault(b => b.Mode != "suite" && b.PrimaryItemId == id);
    internal FenceRecord Owner(BundleRecord b) => doc.Fences.First(f => f.OrderedBundleIds.Contains(b.Id));
    internal static IEnumerable<string> Members(BundleRecord b) => b.CompanionItemIds.Prepend(b.PrimaryItemId);
    internal static IEnumerable<string> OrderedTools(BundleRecord b) =>
        b.LaunchChain.Select(s => s.ItemId).Where(b.CompanionItemIds.Contains)
            .Concat(b.CompanionItemIds).Distinct();

    internal FenceRecord Add(string title)
    {
        var f = new FenceRecord { Title = title, Id = title == "游戏" && Games is null ? "game" : Guid.NewGuid().ToString(),
            RelX = 90 + doc.Fences.Count * 17 % 250, RelY = 86 + doc.Fences.Count * 21 % 210 };
        doc.Fences.Add(f);
        return f;
    }

    internal void Remove(FenceRecord f, FenceRecord to)
    {
        if (f == to || !doc.Fences.Contains(to) || !doc.Fences.Remove(f)) return;
        to.OrderedBundleIds.AddRange(f.OrderedBundleIds);
        foreach (var id in f.DockItemIds) Place(id, to);
    }

    private void Forget(BundleRecord bundle)
    {
        foreach (var f in doc.Fences) f.OrderedBundleIds.Remove(bundle.Id);
        doc.Bundles.Remove(bundle.Id);
    }

    private static void Insert(List<string> list, string id, string? before)
    {
        int index = before is null ? -1 : list.IndexOf(before);
        list.Insert(index < 0 ? list.Count : index, id);
    }

    internal void Move(BundleRecord b, FenceRecord to, string? before = null)
    {
        if (before == b.Id || !doc.Bundles.ContainsKey(b.Id) || !doc.Fences.Contains(to)) return;
        foreach (var f in doc.Fences) f.OrderedBundleIds.Remove(b.Id);
        Insert(to.OrderedBundleIds, b.Id, before);
        doc.Inbox.Remove(b.PrimaryItemId);
    }

    internal void Place(string id, FenceRecord to, string? before = null)
    {
        if (!doc.Items.ContainsKey(id) || !doc.Fences.Contains(to)) return;
        foreach (var f in doc.Fences) f.DockItemIds.Remove(id);
        var b = Primary(id) ?? new BundleRecord { PrimaryItemId = id };
        doc.Bundles[b.Id] = b;
        Move(b, to, before);
    }

    internal void Dock(string id, string? before = null)
    {
        if (Games is not { } f || id == before || Primary(id)?.Mode == "paired") return;
        if (Primary(id) is { } single) Forget(single);
        f.DockItemIds.Remove(id);
        Insert(f.DockItemIds, id, before);
        doc.Inbox.Remove(id);
    }

    internal void Attach(BundleRecord target, string id)
    {
        if (!doc.Bundles.ContainsKey(target.Id) || !doc.Items.ContainsKey(id) || Members(target).Contains(id)) return;
        if (Primary(id) is { Mode: "single" } single) Forget(single);
        target.CompanionItemIds.Add(id);
        if (target.Mode != "suite")
        {
            target.Mode = "paired";
            if (target.LaunchChain.Count == 0) target.LaunchChain = [new(id, 0), new(target.PrimaryItemId, 1500)];
            else
            {
                int pos = target.LaunchChain.FindIndex(s => s.ItemId == target.PrimaryItemId);
                target.LaunchChain.Insert(pos < 0 ? target.LaunchChain.Count : pos, new(id, 0));
            }
        }
        doc.Inbox.Remove(id);
    }

    internal void Group(BundleRecord b, string name, IEnumerable<string> ids)
    {
        if (b.Mode == "paired" || !doc.Bundles.ContainsKey(b.Id)) return;
        b.Mode = "suite";
        b.Title = name;
        foreach (var id in ids.ToArray()) Attach(b, id);
    }

    internal void Detach(BundleRecord b, string id)
    {
        if (!doc.Bundles.ContainsKey(b.Id)) return;
        var owner = Owner(b);
        if (b.Mode == "suite" && id == b.PrimaryItemId)
        {
            if (b.CompanionItemIds.Count == 0) { Dissolve(b); return; }
            b.PrimaryItemId = b.CompanionItemIds[0];
            b.CompanionItemIds.RemoveAt(0);
        }
        else if (!b.CompanionItemIds.Remove(id)) return;
        b.LaunchChain.RemoveAll(step => step.ItemId == id);
        if (b.CompanionItemIds.Count == 0)
        {
            b.Mode = "single";
            b.Title = null;
            b.LaunchChain.Clear();
        }
        if (!Referenced(id)) Place(id, owner);
    }

    internal void ForgetExternal(string id)
    {
        if (!doc.Items.TryGetValue(id, out var item) || !item.IsExternal) return;
        foreach (var b in doc.Bundles.Values.ToArray())
        {
            if (b.Mode == "suite" && Members(b).Contains(id)) Detach(b, id);
            else if (b.Mode == "paired" && b.CompanionItemIds.Contains(id)) Detach(b, id);
            else if (b.Mode == "paired" && b.PrimaryItemId == id) Dissolve(b);
        }
        if (Primary(id) is { } standalone) Forget(standalone);
        foreach (var f in doc.Fences) f.DockItemIds.Remove(id);
        doc.Items.Remove(id);
    }

    internal void Dissolve(BundleRecord b)
    {
        if (!doc.Bundles.ContainsKey(b.Id)) return;
        var f = Owner(b);
        var next = f.OrderedBundleIds.SkipWhile(x => x != b.Id).Skip(1).FirstOrDefault();
        Forget(b);
        foreach (var id in Members(b))
            if (!Referenced(id) || (id == b.PrimaryItemId && Primary(id) is null)) Place(id, f, next);
    }
}
