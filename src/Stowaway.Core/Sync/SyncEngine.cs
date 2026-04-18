using Stowaway.Core.Configuration;
using Stowaway.Core.Ipc;
using Stowaway.Core.Logging;

namespace Stowaway.Core.Sync;

public interface ISyncEngineCallbacks
{
    void OnProgress(ProgressPayload payload);
    void OnFolderCompleted(string folderId, SyncFolderRunSummary summary);
}

/// <summary>
/// One-way mirror Local -> NAS. Fast size+mtime compare, parallel copies with retry,
/// optional delete-mirroring (via NAS quarantine) and a safety circuit breaker that
/// refuses to propagate a pathological delete wave — e.g. "my hard drive was wiped".
/// </summary>
public sealed class SyncEngine
{
    private readonly RollingLogger _log;
    private const string Category = "sync";
    private const string QuarantineDirName = ".stowaway-trash";

    public SyncEngine(RollingLogger log) { _log = log; }

    public async Task<SyncFolderRunSummary> SyncFolderAsync(
        SyncFolder folder,
        StowawayConfig config,
        ISyncEngineCallbacks callbacks,
        CancellationToken ct)
    {
        var summary = new SyncFolderRunSummary { FolderId = folder.Id, FolderName = folder.Name };

        if (string.IsNullOrWhiteSpace(folder.LocalPath) || !Directory.Exists(folder.LocalPath))
        {
            _log.Warn(Category, $"Skipping '{folder.Name}' — local path missing: {folder.LocalPath}");
            summary.SafetyTripped = true;
            summary.SafetyReason  = "Local path missing or inaccessible.";
            callbacks.OnFolderCompleted(folder.Id, summary);
            return summary;
        }

        var nasRoot = config.NasRoot;
        var nasFolder = Path.Combine(nasRoot, string.IsNullOrWhiteSpace(folder.NasRelativePath)
            ? new DirectoryInfo(folder.LocalPath).Name
            : folder.NasRelativePath);
        Directory.CreateDirectory(nasFolder);

        var matcher = new GlobMatcher(
            ExclusionPresets.Expand(folder.ExclusionPresets).Concat(folder.ExcludeGlobs ?? new()));

        _log.Info(Category, $"Scanning '{folder.Name}' ({folder.LocalPath})");
        var plan = BuildPlan(folder.LocalPath, nasFolder, matcher, ct);
        _log.Info(Category,
            $"Plan for '{folder.Name}': copy {plan.ToCopy.Count} file(s) ({plan.CopyBytes:N0} bytes); "
            + $"delete {plan.ToDelete.Count} NAS-only file(s).");

        callbacks.OnProgress(new ProgressPayload
        {
            FolderId   = folder.Id,
            FolderName = folder.Name,
            FilesTotal = plan.ToCopy.Count,
            BytesTotal = plan.CopyBytes,
        });

        // ---------- Copy (parallel with retry + atomic rename) ----------
        var maxPar = Math.Max(1, config.MaxParallelCopies);
        long filesDone = 0, bytesDone = 0, copyErrors = 0;

        using (var gate = new SemaphoreSlim(maxPar, maxPar))
        {
            var tasks = new List<Task>(plan.ToCopy.Count);
            foreach (var item in plan.ToCopy)
            {
                ct.ThrowIfCancellationRequested();
                await gate.WaitAsync(ct).ConfigureAwait(false);

                tasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
                        await CopyFileWithRetryAsync(item.Source, item.Destination, ct).ConfigureAwait(false);
                        Interlocked.Add(ref bytesDone, item.Size);
                        var doneCount = Interlocked.Increment(ref filesDone);

                        callbacks.OnProgress(new ProgressPayload
                        {
                            FolderId    = folder.Id,
                            FolderName  = folder.Name,
                            CurrentFile = item.Relative,
                            FilesDone   = doneCount,
                            FilesTotal  = plan.ToCopy.Count,
                            BytesDone   = Interlocked.Read(ref bytesDone),
                            BytesTotal  = plan.CopyBytes,
                        });
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        Interlocked.Increment(ref copyErrors);
                        _log.Error(Category, $"Copy failed: {item.Relative} -> {ex.Message}");
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, ct));
            }

            try { await Task.WhenAll(tasks).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
        }

        summary.FilesCopied = filesDone;
        summary.BytesCopied = bytesDone;
        summary.CopyErrors  = copyErrors;

        // ---------- Delete mirroring (via quarantine) with safety breaker ----------
        if (folder.MirrorDeletes && plan.ToDelete.Count > 0)
        {
            var breakerReason = EvaluateDeleteSafetyBreaker(folder, plan, config);
            if (breakerReason is not null)
            {
                summary.SafetyTripped = true;
                summary.SafetyReason  = breakerReason;
                _log.Warn(Category,
                    $"SAFETY BREAKER tripped for '{folder.Name}': {breakerReason} "
                    + $"Skipping {plan.ToDelete.Count} delete(s) on NAS.");
            }
            else
            {
                var quarantineRoot = Path.Combine(
                    nasRoot, QuarantineDirName,
                    DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "_" + SafeName(folder.Name));
                Directory.CreateDirectory(quarantineRoot);
                summary.QuarantineRoot = quarantineRoot;

                long qFiles = 0, qBytes = 0;
                foreach (var d in plan.ToDelete)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var qDst = Path.Combine(quarantineRoot, d.Relative.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(qDst)!);
                        // Within-share move is normally a metadata op; across shares SMB falls back to copy+delete.
                        try { File.Move(d.NasPath, qDst, overwrite: true); }
                        catch (IOException)
                        {
                            File.Copy(d.NasPath, qDst, overwrite: true);
                            File.Delete(d.NasPath);
                        }
                        qFiles++;
                        qBytes += d.Size;
                    }
                    catch (Exception ex)
                    {
                        _log.Error(Category, $"Quarantine failed for {d.Relative}: {ex.Message}");
                    }
                }
                summary.FilesQuarantined = qFiles;
                summary.BytesQuarantined = qBytes;
                _log.Info(Category,
                    $"Quarantined {qFiles} file(s) ({qBytes:N0} bytes) for '{folder.Name}' at {quarantineRoot}");
            }
        }

        if (config.QuarantineRetentionDays > 0)
            TryPurgeOldQuarantine(nasRoot, config.QuarantineRetentionDays);

        callbacks.OnProgress(new ProgressPayload
        {
            FolderId   = folder.Id,
            FolderName = folder.Name,
            FilesDone  = filesDone,
            FilesTotal = plan.ToCopy.Count,
            BytesDone  = bytesDone,
            BytesTotal = plan.CopyBytes,
            Completed  = true,
        });
        callbacks.OnFolderCompleted(folder.Id, summary);

        _log.Info(Category,
            $"Completed '{folder.Name}': copied {filesDone}/{plan.ToCopy.Count}, "
            + $"quarantined {summary.FilesQuarantined}, errors {copyErrors}"
            + (summary.SafetyTripped ? " [SAFETY TRIPPED]" : ""));
        return summary;
    }

    // ---------- planning ----------

    private sealed record CopyItem(string Source, string Destination, string Relative, long Size);
    private sealed record DeleteItem(string NasPath, string Relative, long Size);

    private sealed class Plan
    {
        public List<CopyItem>   ToCopy   { get; } = new();
        public List<DeleteItem> ToDelete { get; } = new();
        public long NasFileCount;
        public long CopyBytes;
    }

    private static Plan BuildPlan(string localRoot, string nasRoot, GlobMatcher matcher, CancellationToken ct)
    {
        var plan = new Plan();

        // 1) Walk local. Build the "expected" relative-path set and schedule copies.
        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<(string absolute, string rel)>();
        stack.Push((localRoot, ""));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (absolute, rel) = stack.Pop();

            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(absolute); }
            catch (UnauthorizedAccessException) { continue; }
            catch (IOException) { continue; }

            foreach (var entry in entries)
            {
                var name = Path.GetFileName(entry);
                var childRel = string.IsNullOrEmpty(rel) ? name : rel + "/" + name;

                FileAttributes attrs;
                try { attrs = File.GetAttributes(entry); }
                catch { continue; }
                if ((attrs & FileAttributes.ReparsePoint) != 0) continue;

                if ((attrs & FileAttributes.Directory) != 0)
                {
                    if (matcher.ShouldSkipDirectory(name, rel)) continue;
                    stack.Push((entry, childRel));
                    continue;
                }

                if (matcher.IsExcluded(childRel)) continue;
                expected.Add(childRel);

                var fi = new FileInfo(entry);
                var dst = Path.Combine(nasRoot, childRel.Replace('/', Path.DirectorySeparatorChar));
                if (NeedsCopy(fi, dst))
                {
                    plan.ToCopy.Add(new CopyItem(entry, dst, childRel, fi.Length));
                    plan.CopyBytes += fi.Length;
                }
            }
        }

        // 2) Walk the NAS side once; anything not in `expected` is a candidate delete.
        //    The quarantine dir at the NAS root is never touched.
        if (Directory.Exists(nasRoot))
        {
            var nasStack = new Stack<(string absolute, string rel)>();
            nasStack.Push((nasRoot, ""));
            while (nasStack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var (absolute, rel) = nasStack.Pop();

                IEnumerable<string> entries;
                try { entries = Directory.EnumerateFileSystemEntries(absolute); }
                catch (UnauthorizedAccessException) { continue; }
                catch (IOException) { continue; }

                foreach (var entry in entries)
                {
                    var name = Path.GetFileName(entry);
                    if (rel == "" && string.Equals(name, QuarantineDirName, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var childRel = string.IsNullOrEmpty(rel) ? name : rel + "/" + name;

                    FileAttributes attrs;
                    try { attrs = File.GetAttributes(entry); }
                    catch { continue; }

                    if ((attrs & FileAttributes.Directory) != 0)
                    {
                        nasStack.Push((entry, childRel));
                        continue;
                    }

                    plan.NasFileCount++;
                    if (matcher.IsExcluded(childRel)) continue;
                    if (expected.Contains(childRel))  continue;

                    long len = 0;
                    try { len = new FileInfo(entry).Length; } catch { }
                    plan.ToDelete.Add(new DeleteItem(entry, childRel, len));
                }
            }
        }

        return plan;
    }

    private static bool NeedsCopy(FileInfo src, string dst)
    {
        if (!File.Exists(dst)) return true;
        var dfi = new FileInfo(dst);
        if (dfi.Length != src.Length) return true;
        var delta = (src.LastWriteTimeUtc - dfi.LastWriteTimeUtc).Duration();
        return delta > TimeSpan.FromSeconds(2);
    }

    // ---------- copy with retry + atomic rename ----------

    private static async Task CopyFileWithRetryAsync(string src, string dst, CancellationToken ct)
    {
        const int maxAttempts = 4;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await CopyFileAtomicAsync(src, dst, ct).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) { throw; }
            catch (IOException) when (attempt < maxAttempts)
            {
                // Exponential back-off: 250ms, 1s, 4s.
                var delayMs = 250 * (int)Math.Pow(4, attempt - 1);
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task CopyFileAtomicAsync(string src, string dst, CancellationToken ct)
    {
        const int bufSize = 1 << 20; // 1 MB
        var tmp = dst + ".stowaway-tmp";

        await using (var input  = new FileStream(src, FileMode.Open,   FileAccess.Read,  FileShare.Read,  bufSize, useAsync: true))
        await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, bufSize, useAsync: true))
        {
            await input.CopyToAsync(output, bufSize, ct).ConfigureAwait(false);
            await output.FlushAsync(ct).ConfigureAwait(false);
        }

        try { File.SetLastWriteTimeUtc(tmp, File.GetLastWriteTimeUtc(src)); } catch { /* best effort */ }

        if (File.Exists(dst))
        {
            try { File.Replace(tmp, dst, destinationBackupFileName: null, ignoreMetadataErrors: true); }
            catch (PlatformNotSupportedException)
            {
                File.Delete(dst);
                File.Move(tmp, dst);
            }
        }
        else
        {
            File.Move(tmp, dst);
        }
    }

    // ---------- safety breaker ----------

    private static string? EvaluateDeleteSafetyBreaker(SyncFolder folder, Plan plan, StowawayConfig cfg)
    {
        // Guard 1: local went from "lots of files" to near-empty.
        long localExpected = plan.NasFileCount - plan.ToDelete.Count;
        if (folder.LastGoodFileCount > 100 && localExpected < folder.LastGoodFileCount / 5)
            return $"Local file count dropped below 20% of last known good ({localExpected:N0} vs {folder.LastGoodFileCount:N0}).";

        // Guard 2: too many deletes (absolute AND percentage).
        if (plan.ToDelete.Count >= cfg.DeleteSafetyMinAbsoluteDeletes &&
            plan.NasFileCount > 0 &&
            (double)plan.ToDelete.Count / plan.NasFileCount > cfg.DeleteSafetyThresholdPercent)
        {
            var pct = 100.0 * plan.ToDelete.Count / plan.NasFileCount;
            return $"{plan.ToDelete.Count:N0} deletes = {pct:F1}% of NAS files (threshold {cfg.DeleteSafetyThresholdPercent:P0}).";
        }

        return null;
    }

    // ---------- quarantine housekeeping ----------

    private void TryPurgeOldQuarantine(string nasRoot, int retentionDays)
    {
        try
        {
            var qRoot = Path.Combine(nasRoot, QuarantineDirName);
            if (!Directory.Exists(qRoot)) return;
            var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
            foreach (var dir in Directory.EnumerateDirectories(qRoot))
            {
                try
                {
                    var info = new DirectoryInfo(dir);
                    if (info.CreationTimeUtc < cutoff && info.LastWriteTimeUtc < cutoff)
                    {
                        Directory.Delete(dir, recursive: true);
                        _log.Info(Category, $"Purged expired quarantine: {dir}");
                    }
                }
                catch (Exception ex)
                {
                    _log.Warn(Category, $"Quarantine purge skipped for {dir}: {ex.Message}");
                }
            }
        }
        catch { /* best effort */ }
    }

    private static string SafeName(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.Length == 0 ? "folder" : s;
    }
}
