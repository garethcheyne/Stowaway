using System.Text.Json;
using System.Text.Json.Serialization;
using Stowaway.Core.Ipc;

namespace Stowaway.Core.Logging;

/// <summary>
/// Persists per-run JSON summaries next to the rolling text log so the user has a
/// reviewable history of what was copied / quarantined / skipped by the safety breaker.
/// </summary>
public sealed class RunLogStore
{
    private readonly string _dir;
    private readonly object _gate = new();

    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public RunLogStore(string rootLogDirectory)
    {
        _dir = Path.Combine(rootLogDirectory, "runs");
        System.IO.Directory.CreateDirectory(_dir);
    }

    public string RunsDirectory => _dir;

    public void Save(SyncRunSummaryPayload run)
    {
        var name = $"{run.StartedUtc:yyyyMMdd-HHmmss}_{run.RunId[..Math.Min(8, run.RunId.Length)]}.json";
        var path = Path.Combine(_dir, name);
        lock (_gate)
        {
            try { File.WriteAllText(path, JsonSerializer.Serialize(run, Opts)); }
            catch { /* never crash on logging */ }
        }
    }

    /// <summary>Returns the N most recent run summaries, newest first.</summary>
    public List<SyncRunSummaryPayload> Recent(int take = 50)
    {
        var list = new List<SyncRunSummaryPayload>();
        try
        {
            foreach (var f in System.IO.Directory.EnumerateFiles(_dir, "*.json")
                         .OrderByDescending(p => p).Take(take))
            {
                try
                {
                    var json = File.ReadAllText(f);
                    var run = JsonSerializer.Deserialize<SyncRunSummaryPayload>(json, Opts);
                    if (run is not null) list.Add(run);
                }
                catch { /* skip corrupt */ }
            }
        }
        catch { /* dir may not exist yet */ }
        return list;
    }

    /// <summary>Deletes run summaries older than the given number of days.</summary>
    public void Prune(int retentionDays)
    {
        if (retentionDays <= 0) return;
        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        try
        {
            foreach (var f in System.IO.Directory.EnumerateFiles(_dir, "*.json"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(f) < cutoff) File.Delete(f);
                }
                catch { /* ignore */ }
            }
        }
        catch { /* dir may not exist */ }
    }
}
