using Stowaway.Core.Ipc;
using Stowaway.Core.Logging;

namespace Stowaway.Core.Sync;

/// <summary>
/// Archive = verify that every local file under <paramref name="localPath"/> already exists on the NAS
/// with identical size + mtime, then remove the local files (Recycle Bin or permanent).
/// </summary>
public sealed class ArchiveService
{
    private readonly RollingLogger _log;
    private const string Category = "archive";

    public ArchiveService(RollingLogger log) { _log = log; }

    public ArchiveResultPayload Archive(
        string localPath, string nasRoot, bool useRecycleBin, CancellationToken ct)
    {
        var result = new ArchiveResultPayload { LocalPath = localPath };

        if (string.IsNullOrWhiteSpace(localPath) || !Directory.Exists(localPath))
        {
            result.Error = "Local path does not exist.";
            return result;
        }
        if (!Directory.Exists(nasRoot))
        {
            result.Error = "NAS is not reachable.";
            return result;
        }

        // Map local folder onto a NAS folder of the same leaf name — unless the user already placed
        // it somewhere specific by naming, we look for "<nasRoot>\<leaf>".
        var leaf = new DirectoryInfo(localPath).Name;
        var nasFolder = Path.Combine(nasRoot, leaf);
        if (!Directory.Exists(nasFolder))
        {
            result.Error = $"The NAS does not contain a matching folder at '{nasFolder}'. Run a sync first.";
            return result;
        }

        // Build set of local files and verify each one on the NAS.
        var allLocal = new List<(string abs, string rel, long size, DateTime mtime)>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(localPath, "*", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                var rel = Path.GetRelativePath(localPath, f).Replace('\\', '/');
                var fi = new FileInfo(f);
                allLocal.Add((f, rel, fi.Length, fi.LastWriteTimeUtc));
            }
        }
        catch (Exception ex)
        {
            result.Error = "Failed to enumerate local files: " + ex.Message;
            return result;
        }

        foreach (var (_, rel, size, mtime) in allLocal)
        {
            ct.ThrowIfCancellationRequested();
            var nasPath = Path.Combine(nasFolder, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(nasPath))
            {
                result.Error = $"Missing on NAS: {rel}";
                _log.Warn(Category, result.Error);
                return result;
            }
            var nfi = new FileInfo(nasPath);
            if (nfi.Length != size || (nfi.LastWriteTimeUtc - mtime).Duration() > TimeSpan.FromSeconds(2))
            {
                result.Error = $"Out of sync on NAS: {rel}";
                _log.Warn(Category, result.Error);
                return result;
            }
            result.FilesVerified++;
        }

        _log.Info(Category, $"Verified {result.FilesVerified} files. Removing local copy of '{localPath}'.");

        long bytesRemoved = 0;
        long filesRemoved = 0;
        try
        {
            if (useRecycleBin)
            {
                // SHFileOperation via Microsoft.VisualBasic namespace is not available in trimming-friendly setups,
                // so we implement it with the Shell32 helper only if present. Fall back to permanent delete.
                if (!TryMoveDirectoryToRecycleBin(localPath, out bytesRemoved, out filesRemoved))
                {
                    _log.Warn(Category, "Recycle Bin move failed, performing permanent delete.");
                    (bytesRemoved, filesRemoved) = PermanentDeleteDirectory(localPath);
                }
            }
            else
            {
                (bytesRemoved, filesRemoved) = PermanentDeleteDirectory(localPath);
            }
        }
        catch (Exception ex)
        {
            result.Error = "Deletion failed: " + ex.Message;
            _log.Error(Category, result.Error);
            return result;
        }

        result.Success = true;
        result.BytesRemoved = bytesRemoved;
        result.FilesRemoved = filesRemoved;
        _log.Info(Category, $"Archive complete: {filesRemoved} files / {bytesRemoved:N0} bytes removed from '{localPath}'.");
        return result;
    }

    private static (long bytes, long files) PermanentDeleteDirectory(string path)
    {
        long bytes = 0, files = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { bytes += new FileInfo(f).Length; files++; } catch { }
            }
        }
        catch { }
        Directory.Delete(path, recursive: true);
        return (bytes, files);
    }

    private static bool TryMoveDirectoryToRecycleBin(string path, out long bytes, out long files)
    {
        bytes = 0; files = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { bytes += new FileInfo(f).Length; files++; } catch { }
            }
            // Use SHFileOperation via P/Invoke.
            return RecycleBin.MoveToRecycleBin(path);
        }
        catch
        {
            return false;
        }
    }
}
