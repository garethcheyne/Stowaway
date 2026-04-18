using Stowaway.Core.Configuration;
using Stowaway.Core.Ipc;

namespace Stowaway.Core.Sync;

/// <summary>
/// Scans drives + folders to compute the usage snapshot shown on the dashboard.
/// </summary>
public static class StorageScanner
{
    public static StoragePayload Scan(StowawayConfig config, bool nasReachable, CancellationToken ct)
    {
        var payload = new StoragePayload();

        // Local drive — use the drive of the first enabled folder, or C:.
        var sampleLocal = config.Folders.FirstOrDefault(f => f.Enabled && !string.IsNullOrWhiteSpace(f.LocalPath))?.LocalPath;
        try
        {
            var localRootPath = Path.GetPathRoot(sampleLocal ?? @"C:\") ?? @"C:\";
            var di = new DriveInfo(localRootPath);
            if (di.IsReady)
            {
                payload.LocalDrive = new DriveUsage
                {
                    Path = di.Name,
                    TotalBytes = di.TotalSize,
                    FreeBytes = di.AvailableFreeSpace,
                };
            }
        }
        catch { /* ignore */ }

        // NAS — DriveInfo doesn't work reliably for UNC paths. Sum size instead when reachable.
        if (nasReachable && Directory.Exists(config.NasRoot))
        {
            try
            {
                var (bytes, _) = MeasureDirectory(config.NasRoot, null, ct, maxDepth: 2);
                payload.NasDrive = new DriveUsage
                {
                    Path = config.NasRoot,
                    TotalBytes = bytes, // best-effort: used only
                    FreeBytes = 0,
                };
            }
            catch { /* ignore */ }
        }

        foreach (var f in config.Folders)
        {
            ct.ThrowIfCancellationRequested();
            var matcher = new GlobMatcher(
                ExclusionPresets.Expand(f.ExclusionPresets).Concat(f.ExcludeGlobs ?? new()));

            var nasPath = Path.Combine(config.NasRoot, string.IsNullOrWhiteSpace(f.NasRelativePath)
                ? (string.IsNullOrWhiteSpace(f.LocalPath) ? f.Name : new DirectoryInfo(f.LocalPath).Name)
                : f.NasRelativePath);

            long localBytes = 0, localCount = 0, nasBytes = 0, nasCount = 0;
            if (!string.IsNullOrWhiteSpace(f.LocalPath) && Directory.Exists(f.LocalPath))
                (localBytes, localCount) = MeasureDirectory(f.LocalPath, matcher, ct);
            if (nasReachable && Directory.Exists(nasPath))
                (nasBytes, nasCount) = MeasureDirectory(nasPath, null, ct);

            payload.Folders.Add(new FolderUsage
            {
                Id = f.Id,
                Name = f.Name,
                LocalPath = f.LocalPath,
                NasPath = nasPath,
                LocalBytes = localBytes,
                LocalFileCount = localCount,
                NasBytes = nasBytes,
                NasFileCount = nasCount,
                InSync = localBytes == nasBytes && localCount == nasCount,
            });
        }

        return payload;
    }

    public static (long bytes, long files) MeasureDirectory(
        string root, GlobMatcher? matcher, CancellationToken ct, int maxDepth = int.MaxValue)
    {
        long bytes = 0, files = 0;
        var stack = new Stack<(string abs, string rel, int depth)>();
        stack.Push((root, "", 0));

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (abs, rel, depth) = stack.Pop();
            if (depth > maxDepth) continue;

            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(abs); }
            catch { continue; }

            foreach (var entry in entries)
            {
                var name = Path.GetFileName(entry);
                var childRel = string.IsNullOrEmpty(rel) ? name : rel + "/" + name;

                FileAttributes attrs;
                try { attrs = File.GetAttributes(entry); } catch { continue; }
                if ((attrs & FileAttributes.ReparsePoint) != 0) continue;

                if ((attrs & FileAttributes.Directory) != 0)
                {
                    if (matcher is not null && matcher.ShouldSkipDirectory(name, rel)) continue;
                    stack.Push((entry, childRel, depth + 1));
                    continue;
                }

                if (matcher is not null && matcher.IsExcluded(childRel)) continue;

                try { bytes += new FileInfo(entry).Length; files++; } catch { }
            }
        }
        return (bytes, files);
    }
}
