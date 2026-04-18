using System.Text.Json;
using System.Text.Json.Serialization;
using Stowaway.Core.Sync;

namespace Stowaway.Core.Configuration;

/// <summary>
/// Root configuration persisted to disk.
/// </summary>
public sealed class StowawayConfig
{
    public string NasRoot { get; set; } = @"\\192.168.0.75\Backups";
    public string NasHostOrIp { get; set; } = "192.168.0.75";
    public int NetworkProbeIntervalSeconds { get; set; } = 30;
    public int SyncIntervalSeconds { get; set; } = 60;
    public bool SyncOnChange { get; set; } = true;

    // ---- Robustness / safety ----

    /// <summary>Number of parallel file copies per folder (1 = serial).</summary>
    public int MaxParallelCopies { get; set; } = 4;

    /// <summary>Abort delete-mirroring when the proposed deletes exceed this fraction of the NAS-side file count. 0.25 = 25%.</summary>
    public double DeleteSafetyThresholdPercent { get; set; } = 0.25;

    /// <summary>Also require this many absolute deletes before the safety breaker trips. Prevents tiny folders triggering on 2-of-3 removals.</summary>
    public int DeleteSafetyMinAbsoluteDeletes { get; set; } = 25;

    /// <summary>How many days to keep the quarantined-delete folder on the NAS before manual cleanup.</summary>
    public int QuarantineRetentionDays { get; set; } = 30;

    /// <summary>Default exclusion presets applied to new folders.</summary>
    public ExclusionPreset DefaultExclusionPresets { get; set; } = ExclusionPreset.DeveloperDefaults;
    public List<SyncFolder> Folders { get; set; } = new();
    public LoggingOptions Logging { get; set; } = new();
}

public sealed class SyncFolder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string LocalPath { get; set; } = "";
    /// <summary>
    /// Relative path under <see cref="StowawayConfig.NasRoot"/> where the folder is mirrored.
    /// Defaults to the leaf folder name if empty.
    /// </summary>
    public string NasRelativePath { get; set; } = "";
    public bool Enabled { get; set; } = true;
    /// <summary>Preset categories to exclude for this folder (dev-artifact filters).</summary>
    public ExclusionPreset ExclusionPresets { get; set; } = ExclusionPreset.DeveloperDefaults;
    /// <summary>Extra user-defined glob patterns (merged with the preset expansions).</summary>
    public List<string> ExcludeGlobs { get; set; } = new();

    /// <summary>When true, files deleted locally get moved to the NAS quarantine on next sync (subject to the safety breaker).</summary>
    public bool MirrorDeletes { get; set; } = false;

    // ---- Last-known-good snapshot (populated after a successful sync). Drives the safety breaker. ----
    public long LastGoodFileCount { get; set; }
    public long LastGoodBytes { get; set; }
    public DateTime? LastGoodUtc { get; set; }
}

public sealed class LoggingOptions
{
    public string Directory { get; set; } = "logs";
    public int MaxLogSizeMB { get; set; } = 10;
    public int MaxLogFiles { get; set; } = 5;
}

public static class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Shared data folder used by both the Service (running as SYSTEM or service account) and the App.
    /// </summary>
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "Stowaway");

    public static string ConfigPath => Path.Combine(DataDirectory, "config.json");

    public static StowawayConfig Load()
    {
        Directory.CreateDirectory(DataDirectory);
        if (!File.Exists(ConfigPath))
        {
            var fresh = new StowawayConfig();
            Save(fresh);
            return fresh;
        }

        try
        {
            var json = File.ReadAllText(ConfigPath);
            var cfg = JsonSerializer.Deserialize<StowawayConfig>(json, JsonOpts);
            return cfg ?? new StowawayConfig();
        }
        catch
        {
            // Corrupt config - back it up and start fresh so the service keeps running.
            var backup = ConfigPath + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            try { File.Move(ConfigPath, backup); } catch { /* ignore */ }
            var fresh = new StowawayConfig();
            Save(fresh);
            return fresh;
        }
    }

    public static void Save(StowawayConfig config)
    {
        Directory.CreateDirectory(DataDirectory);
        var json = JsonSerializer.Serialize(config, JsonOpts);
        var tmp = ConfigPath + ".tmp";
        File.WriteAllText(tmp, json);
        if (File.Exists(ConfigPath)) File.Replace(tmp, ConfigPath, null);
        else File.Move(tmp, ConfigPath);
    }
}
