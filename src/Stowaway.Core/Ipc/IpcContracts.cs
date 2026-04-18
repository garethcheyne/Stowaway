using System.Text.Json.Serialization;

namespace Stowaway.Core.Ipc;

/// <summary>
/// Envelope used for every message on the named pipe. Kind discriminates the body type.
/// Messages are line-delimited JSON (one JSON object per line) so both ends can read them easily.
/// </summary>
public sealed class IpcMessage
{
    public string Kind { get; set; } = "";
    public string? CorrelationId { get; set; }
    public string? PayloadJson { get; set; }
}

// ---------- Commands (App -> Service) ----------
public static class Commands
{
    public const string GetStatus = "cmd.getStatus";
    public const string GetConfig = "cmd.getConfig";
    public const string SaveConfig = "cmd.saveConfig";
    public const string Pause = "cmd.pause";
    public const string Resume = "cmd.resume";
    public const string SyncNow = "cmd.syncNow";
    public const string GetStorage = "cmd.getStorage";
    public const string ArchiveFolder = "cmd.archiveFolder";
    public const string GetRecentLogs = "cmd.getRecentLogs";
    public const string GetRecentRuns = "cmd.getRecentRuns";
}

// ---------- Events (Service -> App, unsolicited or as replies) ----------
public static class Events
{
    public const string Status = "evt.status";
    public const string Progress = "evt.progress";
    public const string Log = "evt.log";
    public const string Storage = "evt.storage";
    public const string Config = "evt.config";
    public const string RecentLogs = "evt.recentLogs";
    public const string RecentRuns = "evt.recentRuns";
    public const string RunCompleted = "evt.runCompleted";
    public const string ArchiveResult = "evt.archiveResult";
    public const string Ack = "evt.ack";
    public const string Error = "evt.error";
}

// ---------- Payloads ----------

public enum ServiceState
{
    Starting,
    Idle,
    Syncing,
    Paused,
    AwayFromHome,
    Error,
}

public sealed class StatusPayload
{
    public ServiceState State { get; set; }
    public bool NasReachable { get; set; }
    public string? CurrentFolder { get; set; }
    public string? Message { get; set; }
    public DateTime? LastSyncUtc { get; set; }
    public DateTime? NextSyncUtc { get; set; }
}

public sealed class ProgressPayload
{
    public string FolderId { get; set; } = "";
    public string FolderName { get; set; } = "";
    public string? CurrentFile { get; set; }
    public long FilesDone { get; set; }
    public long FilesTotal { get; set; }
    public long BytesDone { get; set; }
    public long BytesTotal { get; set; }
    public bool Completed { get; set; }
}

public sealed class LogPayload
{
    public DateTime Timestamp { get; set; }
    public string Level { get; set; } = "Info";
    public string Category { get; set; } = "";
    public string Message { get; set; } = "";
}

public sealed class StoragePayload
{
    public DriveUsage? LocalDrive { get; set; }
    public DriveUsage? NasDrive { get; set; }
    public List<FolderUsage> Folders { get; set; } = new();
}

public sealed class DriveUsage
{
    public string Path { get; set; } = "";
    public long TotalBytes { get; set; }
    public long FreeBytes { get; set; }
    public long UsedBytes => TotalBytes - FreeBytes;
}

public sealed class FolderUsage
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string LocalPath { get; set; } = "";
    public string NasPath { get; set; } = "";
    public long LocalBytes { get; set; }
    public long NasBytes { get; set; }
    public long LocalFileCount { get; set; }
    public long NasFileCount { get; set; }
    public bool InSync { get; set; }
}

public sealed class ArchiveRequestPayload
{
    public string LocalPath { get; set; } = "";
    /// <summary>If true, files are moved to the Recycle Bin. Otherwise deleted permanently.</summary>
    public bool UseRecycleBin { get; set; } = true;
}

public sealed class ArchiveResultPayload
{
    public bool Success { get; set; }
    public string LocalPath { get; set; } = "";
    public long FilesVerified { get; set; }
    public long FilesRemoved { get; set; }
    public long BytesRemoved { get; set; }
    public string? Error { get; set; }
}

public sealed class AckPayload
{
    public bool Ok { get; set; } = true;
    public string? Message { get; set; }
}

public sealed class ErrorPayload
{
    public string Message { get; set; } = "";
    public string? Detail { get; set; }
}

// ---- Run summaries (delete-safety, quarantine, parallel copy metrics) ----

public sealed class SyncRunSummaryPayload
{
    public string RunId { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime StartedUtc { get; set; }
    public DateTime FinishedUtc { get; set; }
    public List<SyncFolderRunSummary> Folders { get; set; } = new();
}

public sealed class SyncFolderRunSummary
{
    public string FolderId { get; set; } = "";
    public string FolderName { get; set; } = "";
    public long FilesCopied { get; set; }
    public long BytesCopied { get; set; }
    public long FilesQuarantined { get; set; }
    public long BytesQuarantined { get; set; }
    public long CopyErrors { get; set; }
    public bool SafetyTripped { get; set; }
    public string? SafetyReason { get; set; }
    /// <summary>UTC-dated subfolder under the NAS .stowaway-trash used for this run's quarantined deletes.</summary>
    public string? QuarantineRoot { get; set; }
}
