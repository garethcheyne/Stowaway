using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Stowaway.Core.Configuration;
using Stowaway.Core.Ipc;
using Stowaway.Core.Logging;
using Stowaway.Core.Network;
using Stowaway.Core.Sync;

namespace Stowaway.Service;

/// <summary>
/// Main service worker. Owns the config, sync engine, network probe, pipe server, and scheduling.
/// </summary>
public sealed class StowawayWorker : BackgroundService, ISyncEngineCallbacks
{
    private readonly ILogger<StowawayWorker> _hostLog;
    private readonly RollingLogger _log;
    private readonly RunLogStore _runs;
    private readonly NetworkProbe _probe = new();
    private readonly SyncEngine _sync;
    private readonly ArchiveService _archive;
    private readonly PipeServer _pipe;

    private StowawayConfig _config;
    private ServiceState _state = ServiceState.Starting;
    private string? _currentFolderName;
    private DateTime? _lastSyncUtc;
    private DateTime? _nextSyncUtc;
    private bool _paused;
    private readonly ManualResetEventSlim _syncNow = new(false);
    private readonly SemaphoreSlim _syncGate = new(1, 1);

    public StowawayWorker(ILogger<StowawayWorker> hostLog)
    {
        _hostLog = hostLog;
        _config = ConfigStore.Load();
        _log = new RollingLogger(
            Path.IsPathRooted(_config.Logging.Directory)
                ? _config.Logging.Directory
                : Path.Combine(ConfigStore.DataDirectory, _config.Logging.Directory),
            _config.Logging.MaxLogSizeMB, _config.Logging.MaxLogFiles);
        _runs = new RunLogStore(
            Path.IsPathRooted(_config.Logging.Directory)
                ? _config.Logging.Directory
                : Path.Combine(ConfigStore.DataDirectory, _config.Logging.Directory));
        _sync = new SyncEngine(_log);
        _archive = new ArchiveService(_log);
        _pipe = new PipeServer(_log, HandleCommand, () => BuildStatus());
        _log.Written += entry =>
        {
            // Forward log lines to any connected UI clients.
            _pipe.Broadcast(IpcFraming.Build(Events.Log, new LogPayload
            {
                Timestamp = entry.Timestamp,
                Level = entry.Level.ToString(),
                Category = entry.Category,
                Message = entry.Message,
            }));
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _log.Info("service", "Stowaway service starting.");
        _pipe.Start(stoppingToken);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // 1) Probe the network.
                var reachable = await _probe.CheckAsync(_config.NasHostOrIp, _config.NasRoot, stoppingToken)
                                            .ConfigureAwait(false);

                if (_paused)
                {
                    SetState(ServiceState.Paused, reachable, "Paused by user.");
                }
                else if (!reachable)
                {
                    SetState(ServiceState.AwayFromHome, reachable, _probe.LastDetail ?? "NAS unreachable.");
                }
                else
                {
                    // 2) Run a sync cycle.
                    await RunSyncCycleAsync(stoppingToken).ConfigureAwait(false);
                }

                // 3) Wait until either the probe interval elapses, a sync-now is requested, or we're cancelled.
                _nextSyncUtc = DateTime.UtcNow.AddSeconds(_config.NetworkProbeIntervalSeconds);
                BroadcastStatus();
                var waitMs = _config.NetworkProbeIntervalSeconds * 1000;
                var signalled = await Task.Run(() => _syncNow.Wait(waitMs, stoppingToken), stoppingToken)
                                          .ConfigureAwait(false);
                if (signalled) _syncNow.Reset();
            }
        }
        catch (OperationCanceledException) { /* normal shutdown */ }
        catch (Exception ex)
        {
            _log.Error("service", "Worker crashed: " + ex);
            _hostLog.LogError(ex, "Worker crashed.");
        }

        _log.Info("service", "Stowaway service stopping.");
    }

    private async Task RunSyncCycleAsync(CancellationToken ct)
    {
        if (!await _syncGate.WaitAsync(0, ct).ConfigureAwait(false)) return;
        try
        {
            SetState(ServiceState.Syncing, true, "Syncing…");

            var run = new SyncRunSummaryPayload { StartedUtc = DateTime.UtcNow };

            foreach (var folder in _config.Folders.Where(f => f.Enabled))
            {
                ct.ThrowIfCancellationRequested();
                _currentFolderName = folder.Name;
                BroadcastStatus();
                try
                {
                    var summary = await _sync.SyncFolderAsync(folder, _config, this, ct).ConfigureAwait(false);
                    run.Folders.Add(summary);

                    // Update last-known-good when the run was clean (no safety trip, no copy errors).
                    if (!summary.SafetyTripped && summary.CopyErrors == 0)
                    {
                        try
                        {
                            var scan = StorageScanner.Scan(_config, true, ct);
                            var usage = scan.Folders.FirstOrDefault(f => f.Id == folder.Id);
                            if (usage is not null)
                            {
                                folder.LastGoodFileCount = usage.LocalFileCount;
                                folder.LastGoodBytes = usage.LocalBytes;
                                folder.LastGoodUtc = DateTime.UtcNow;
                            }
                        }
                        catch { /* non-fatal */ }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    _log.Error("sync", $"Folder '{folder.Name}' failed: {ex.Message}");
                    run.Folders.Add(new SyncFolderRunSummary
                    {
                        FolderId = folder.Id,
                        FolderName = folder.Name,
                        CopyErrors = 1,
                        SafetyReason = ex.Message,
                    });
                }
            }

            run.FinishedUtc = DateTime.UtcNow;
            _lastSyncUtc = run.FinishedUtc;
            _currentFolderName = null;

            // Persist: updated last-good snapshots on config, and the run JSON.
            try { ConfigStore.Save(_config); } catch (Exception ex) { _log.Warn("config", "Save failed: " + ex.Message); }
            _runs.Save(run);
            _runs.Prune(Math.Max(_config.QuarantineRetentionDays, 30));
            _pipe.Broadcast(IpcFraming.Build(Events.RunCompleted, run));

            SetState(ServiceState.Idle, true, "Idle");

            try
            {
                var storage = StorageScanner.Scan(_config, true, ct);
                _pipe.Broadcast(IpcFraming.Build(Events.Storage, storage));
            }
            catch { /* non-fatal */ }
        }
        finally
        {
            _syncGate.Release();
        }
    }

    // ---------- state / status ----------

    private void SetState(ServiceState state, bool nasReachable, string? message)
    {
        _state = state;
        BroadcastStatus(nasReachable, message);
    }

    private StatusPayload BuildStatus(bool? nasReachable = null, string? message = null)
        => new()
        {
            State = _state,
            NasReachable = nasReachable ?? _probe.LastReachable,
            CurrentFolder = _currentFolderName,
            Message = message,
            LastSyncUtc = _lastSyncUtc,
            NextSyncUtc = _nextSyncUtc,
        };

    private void BroadcastStatus(bool? nasReachable = null, string? message = null)
    {
        _pipe.Broadcast(IpcFraming.Build(Events.Status, BuildStatus(nasReachable, message)));
    }

    // ---------- ISyncEngineCallbacks ----------

    public void OnProgress(ProgressPayload payload)
        => _pipe.Broadcast(IpcFraming.Build(Events.Progress, payload));

    public void OnFolderCompleted(string folderId, SyncFolderRunSummary summary) { /* aggregated at run level */ }

    // ---------- IPC handler ----------

    private IpcMessage? HandleCommand(IpcMessage cmd)
    {
        switch (cmd.Kind)
        {
            case Commands.GetStatus:
                return IpcFraming.Build(Events.Status, BuildStatus(), cmd.CorrelationId);

            case Commands.GetConfig:
                return IpcFraming.Build(Events.Config, _config, cmd.CorrelationId);

            case Commands.SaveConfig:
            {
                var newCfg = IpcFraming.DeserializePayload<StowawayConfig>(cmd);
                if (newCfg is null)
                    return IpcFraming.Build(Events.Error, new ErrorPayload { Message = "Invalid config" }, cmd.CorrelationId);
                _config = newCfg;
                ConfigStore.Save(_config);
                _log.Info("config", "Configuration updated.");
                _syncNow.Set();
                return IpcFraming.Build(Events.Ack, new AckPayload { Ok = true }, cmd.CorrelationId);
            }

            case Commands.Pause:
                _paused = true;
                _log.Info("service", "Paused.");
                BroadcastStatus();
                return IpcFraming.Build(Events.Ack, new AckPayload { Ok = true }, cmd.CorrelationId);

            case Commands.Resume:
                _paused = false;
                _log.Info("service", "Resumed.");
                _syncNow.Set();
                return IpcFraming.Build(Events.Ack, new AckPayload { Ok = true }, cmd.CorrelationId);

            case Commands.SyncNow:
                _syncNow.Set();
                return IpcFraming.Build(Events.Ack, new AckPayload { Ok = true, Message = "Sync requested" }, cmd.CorrelationId);

            case Commands.GetStorage:
            {
                var storage = StorageScanner.Scan(_config, _probe.LastReachable, CancellationToken.None);
                return IpcFraming.Build(Events.Storage, storage, cmd.CorrelationId);
            }

            case Commands.ArchiveFolder:
            {
                var req = IpcFraming.DeserializePayload<ArchiveRequestPayload>(cmd);
                if (req is null)
                    return IpcFraming.Build(Events.Error, new ErrorPayload { Message = "Invalid archive request" }, cmd.CorrelationId);
                var result = _archive.Archive(req.LocalPath, _config.NasRoot, req.UseRecycleBin, CancellationToken.None);
                return IpcFraming.Build(Events.ArchiveResult, result, cmd.CorrelationId);
            }

            case Commands.GetRecentLogs:
            {
                var recent = _log.RecentSnapshot()
                    .Select(e => new LogPayload
                    {
                        Timestamp = e.Timestamp,
                        Level = e.Level.ToString(),
                        Category = e.Category,
                        Message = e.Message,
                    })
                    .ToList();
                return IpcFraming.Build(Events.RecentLogs, recent, cmd.CorrelationId);
            }

            case Commands.GetRecentRuns:
            {
                var runs = _runs.Recent(50);
                return IpcFraming.Build(Events.RecentRuns, runs, cmd.CorrelationId);
            }

            default:
                return IpcFraming.Build(Events.Error,
                    new ErrorPayload { Message = "Unknown command: " + cmd.Kind }, cmd.CorrelationId);
        }
    }
}
