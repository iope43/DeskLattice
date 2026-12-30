using System.Runtime.InteropServices;
using System.Threading;
using DeskFlow.Native;
using static DeskFlow.Native.NativeMethods;

namespace DeskFlow.Services;

internal sealed record DesktopScanStats(int TotalItems, int CacheReused, int ShortcutsResolved, double WorkerMs);

internal static class DesktopScanner
{
    private static readonly (Guid Id, string Source)[] Roots =
    [
        (new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), "user"),
        (new("C4AA340D-F20F-4863-AFEF-F87EF2E6BA25"), "public")
    ];

    internal static IEnumerable<string> Directories()
    {
        foreach (var (id, _) in Roots)
        {
            Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(id, 0, 0, out var path));
            yield return path;
        }
    }

    internal static Task<List<ScannedDesktopEntry>> Scan(
        IEnumerable<ItemRecord> external,
        IReadOnlyDictionary<string, ItemRecord>? cachedByPath = null,
        Action<DesktopScanStats>? onStats = null)
    {
        var done = new TaskCompletionSource<List<ScannedDesktopEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var entries = new List<ScannedDesktopEntry>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int reused = 0, resolved = 0;

                using var shortcutSession = new ShortcutResolver.BatchSession();
                foreach (var (id, source) in Roots)
                {
                    Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(id, 0, 0, out var root));
                    foreach (var file in new DirectoryInfo(root).EnumerateFileSystemInfos())
                    {
                        try
                        {
                            if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 ||
                                file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                                file.Extension.ToLowerInvariant() is ".crdownload" or ".part" or ".tmp" or ".download" ||
                                !seen.Add(file.FullName)) continue;

                            entries.Add(Inspect(file, source, shortcutSession, cachedByPath, ref reused, ref resolved));
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                    }
                }
                foreach (var item in external)
                    if (seen.Add(item.FilePath) && Path.Exists(item.FilePath))
                    {
                        long ticks = File.GetLastWriteTimeUtc(item.FilePath).Ticks;
                        item.LastWriteTicks = ticks;
                        entries.Add(new(item, ticks));
                    }

                onStats?.Invoke(new DesktopScanStats(entries.Count, reused, resolved, timer.Elapsed.TotalMilliseconds));
                done.SetResult(entries);
            }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true, Name = "DeskFlow.Scan" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return done.Task;
    }

    internal static ScannedDesktopEntry Inspect(FileSystemInfo file, string source)
    {
        int reused = 0, resolved = 0;
        using var session = new ShortcutResolver.BatchSession();
        return Inspect(file, source, session, null, ref reused, ref resolved);
    }

    private static ScannedDesktopEntry Inspect(
        FileSystemInfo file,
        string source,
        ShortcutResolver.BatchSession shortcutSession,
        IReadOnlyDictionary<string, ItemRecord>? cachedByPath,
        ref int reusedCount,
        ref int resolvedCount)
    {
        var path = file.FullName;
        var kind = file is DirectoryInfo ? "folder" : file.Extension.TrimStart('.').ToLowerInvariant();
        var name = kind is "url" or "lnk" or "exe" or "bat" or "cmd" ? Path.GetFileNameWithoutExtension(path) : file.Name;
        long lastWriteTicks = file.LastWriteTimeUtc.Ticks;

        using var handle = CreateFileW(path, 0, 7, 0, 3, 0x02200000, 0); // metadata only, open reparse point
        string? identity = null;
        if (!handle.IsInvalid && GetFileInformationByHandle(handle, out var info) && (info.IndexHigh | info.IndexLow) != 0)
            identity = $"{info.Volume:X8}-{info.IndexHigh:X8}{info.IndexLow:X8}-{info.CreationHigh:X8}{info.CreationLow:X8}";

        ShortcutInfo link;
        if (kind is "lnk" or "url" &&
            cachedByPath is not null &&
            cachedByPath.TryGetValue(path, out var prior) &&
            prior.LastWriteTicks == lastWriteTicks &&
            lastWriteTicks != 0 &&
            !string.IsNullOrEmpty(identity) &&
            string.Equals(prior.FileIdentity, identity, StringComparison.Ordinal) &&
            string.Equals(prior.Kind, kind, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(prior.TargetPath))
        {
            link = new ShortcutInfo(prior.TargetPath, prior.Arguments ?? "", prior.WorkingDir ?? "");
            reusedCount++;
        }
        else
        {
            link = shortcutSession.Read(path, kind);
            if (kind is "lnk" or "url") resolvedCount++;
        }

        string target = kind == "exe" ? path : link.Target;
        string product = "";
        if (kind is "exe" or "lnk" && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            Path.IsPathFullyQualified(target) && char.IsAsciiLetter(target[0]))
        {
            try
            {
                if (cachedByPath != null && cachedByPath.TryGetValue(path, out var oldItem) &&
                    oldItem.LastWriteTicks == lastWriteTicks && oldItem.ProductInfo.Length > 0)
                    product = oldItem.ProductInfo;
                else if (new DriveInfo(target[..1]).DriveType == DriveType.Fixed &&
                    (File.GetAttributes(target) & (FileAttributes.Offline | FileAttributes.ReparsePoint)) == 0)
                {
                    var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(target);
                    product = $"{version.ProductName} {version.FileDescription} {version.CompanyName}";
                }
            }
            catch (Exception) { /* Metadata is optional. */ }
        }
        return new(new ItemRecord
        {
            ProductInfo = product,
            FilePath = path, DisplayName = name, Kind = kind, Source = source, FileIdentity = identity,
            LastWriteTicks = lastWriteTicks,
            TargetPath = link.Target, Arguments = link.Arguments, WorkingDir = link.WorkingDir,
            Fingerprint = $"{kind}|{link.Target}|{name}".ToLowerInvariant()
        }, lastWriteTicks);
    }

    internal static Dictionary<string, ScannedDesktopEntry> Align(LayoutDocument doc, List<ScannedDesktopEntry> entries)
    {
        // Match in passes so a renamed entry cannot steal another entry's exact match.
        var old = doc.Items.Values.Where(i => !i.IsExternal || entries.Any(e => !e.Item.IsExternal && string.Equals(i.FilePath, e.Item.FilePath, StringComparison.OrdinalIgnoreCase))).ToList();
        var pending = entries.Where(e => !e.Item.IsExternal).Select(e => e.Item).ToList();
        void Match(Func<ItemRecord, string?> key)
        {
            var byKey = old.Where(i => !string.IsNullOrEmpty(key(i))).ToLookup(key);
            foreach (var group in pending.GroupBy(key).ToList())
            {
                if (string.IsNullOrEmpty(group.Key) || group.Count() != 1 || byKey[group.Key].Count() != 1) continue;
                var prior = byKey[group.Key].Single();
                var current = group.Single();
                current.Id = prior.Id;
                pending.Remove(current);
                old.Remove(prior);
            }
        }
        Match(i => i.FileIdentity);
        Match(i => i.FilePath.ToUpperInvariant());
        Match(i => $"{i.Fingerprint}|{i.Arguments}|{i.WorkingDir}");
        Match(i => i.Kind is "url" or "lnk" && i.TargetPath.Length > 0
            ? $"{i.Kind}|{i.TargetPath}|{i.Arguments}|{i.WorkingDir}" : null);
        foreach (var entry in entries) doc.Items[entry.Item.Id] = entry.Item;
        // Keep offline records and references for future rematches. Render only live entries.
        return entries.ToDictionary(e => e.Item.Id);
    }
}
