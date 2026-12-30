using DeskFlow.Native;

namespace DeskFlow.Services;

internal sealed record AuditFinding(ScannedDesktopEntry Entry, string Reason, string Detail, bool CanRecycle, string? Keeper = null);

internal static class AuditService
{
    private enum Health { Valid, Missing, Unknown }
    private sealed record Key(string Kind, string Target, string Arguments, string WorkingDir);

    private static string Normalize(string path)
    {
        var value = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(value) || value.Contains('%')) return "";
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)).ToUpperInvariant();
    }

    private static (Health Health, Key? Key) Check(ItemRecord item)
    {
        try
        {
            var target = item.TargetPath;
            if (item.Kind == "url")
            {
                if (!Uri.TryCreate(target, UriKind.Absolute, out var uri)) return (Health.Unknown, null);
                // Preserve case-sensitive URL paths, query strings and fragments. Never request a remote URL.
                if (!uri.IsFile) return (Health.Valid, new("url", target.Trim(), "", ""));
                target = uri.LocalPath;
            }
            var full = Normalize(target);
            var cwd = Normalize(item.WorkingDir);
            if (full.Length == 0 || full.StartsWith(@"\\") || (item.WorkingDir.Length > 0 && cwd.Length == 0))
                return (Health.Unknown, null);
            var drive = new DriveInfo(Path.GetPathRoot(full)!);
            if (drive.DriveType != DriveType.Fixed || !drive.IsReady) return (Health.Unknown, null);
            var key = new Key(item.Kind, full, item.Arguments, cwd);
            try
            {
                var attr = File.GetAttributes(full);
                if ((attr & FileAttributes.Offline) != 0) return (Health.Unknown, null);
                return (Health.Valid, key);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Don't infer deletion through an unavailable mount, junction or cloud placeholder.
                for (var parent = Directory.GetParent(full); parent != null; parent = parent.Parent)
                {
                    try
                    {
                        var flags = File.GetAttributes(parent.FullName);
                        if ((flags & (FileAttributes.Offline | FileAttributes.ReparsePoint)) != 0) return (Health.Unknown, null);
                    }
                    catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
                }
                return (Health.Missing, key);
            }
        }
        catch (Exception) { return (Health.Unknown, null); }
    }

    internal static List<AuditFinding> Evaluate(IEnumerable<ScannedDesktopEntry> entries)
    {
        var findings = new List<AuditFinding>();
        var kept = new Dictionary<Key, string>();
        foreach (var entry in entries.Where(e => !e.Item.IsExternal && e.Item.Kind is "lnk" or "url")
            .OrderBy(e => e.Item.Source == "public" ? 0 : 1).ThenBy(e => e.Item.FilePath.Length).ThenBy(e => e.Item.FilePath))
        {
            var i = entry.Item;
            var (health, key) = Check(i);
            if (health == Health.Unknown)
                findings.Add(new(entry, I18n.T("audit.reason.unverifiable"), i.TargetPath.Length == 0 ? I18n.T("audit.detail.unreadable") : i.TargetPath, false));
            else if (health == Health.Missing)
                findings.Add(new(entry, I18n.T("audit.reason.missing"), i.TargetPath, i.FileIdentity != null));
            else if (key != null && !kept.TryAdd(key, i.FilePath))
                findings.Add(new(entry, I18n.T("audit.reason.duplicate"), I18n.F("audit.detail.keep", kept[key]), i.FileIdentity != null, kept[key]));
        }
        return findings.OrderByDescending(f => f.CanRecycle).ThenBy(f => f.Reason).ToList();
    }

    internal static async Task<List<AuditFinding>> Scan()
    {
        var desktop = await DesktopScanner.Scan([]);
        return await Task.Run(() => Evaluate(desktop));
    }

    private static bool Same(AuditFinding a, AuditFinding b)
    {
        var x = a.Entry.Item;
        var y = b.Entry.Item;
        return a.CanRecycle && b.CanRecycle && x.FilePath == y.FilePath && x.FileIdentity != null &&
            x.FileIdentity == y.FileIdentity && a.Entry.LastWriteTicks == b.Entry.LastWriteTicks &&
            x.TargetPath == y.TargetPath && x.Arguments == y.Arguments && x.WorkingDir == y.WorkingDir &&
            a.Reason == b.Reason && a.Keeper == b.Keeper;
    }

    internal static async Task<int> RecycleConfirmed(IEnumerable<AuditFinding> selected)
    {
        int count = 0;
        foreach (var finding in selected.Where(f => f.CanRecycle))
        {
            var fresh = await Scan();
            if (!fresh.Any(f => Same(finding, f))) continue;
            var file = finding.Entry.Item.FilePath;
            bool Recheck()
            {
                var info = new FileInfo(file);
                return info.Exists && info.Length < 1024 * 1024 &&
                    (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0 &&
                    info.LastWriteTimeUtc.Ticks == finding.Entry.LastWriteTicks &&
                    DesktopScanner.Inspect(info, finding.Entry.Item.Source).Item.FileIdentity == finding.Entry.Item.FileIdentity;
            }
            if (RecycleOnly.TrySend(file, Recheck)) count++;
        }
        return count;
    }
}
