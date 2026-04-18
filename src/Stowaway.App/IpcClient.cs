using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows;
using Stowaway.Core.Ipc;

namespace Stowaway.App;

/// <summary>
/// Connects to the Stowaway service over a named pipe, auto-reconnects, dispatches replies by
/// correlation id, and raises events for unsolicited server messages.
/// </summary>
public sealed class IpcClient
{
    private NamedPipeClientStream? _stream;
    private StreamReader? _reader;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource<IpcMessage>> _pending = new();

    public event Action? Connected;
    public event Action? Disconnected;
    public event Action<StatusPayload>? StatusChanged;
    public event Action<ProgressPayload>? Progress;
    public event Action<LogPayload>? LogReceived;
    public event Action<StoragePayload>? StorageChanged;
    public event Action<SyncRunSummaryPayload>? RunCompleted;

    public bool IsConnected => _stream?.IsConnected == true;

    public async Task StartAsync()
    {
        _cts = new CancellationTokenSource();
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                _stream = new NamedPipeClientStream(".", IpcFraming.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await _stream.ConnectAsync(2000, _cts.Token).ConfigureAwait(false);
                _reader = new StreamReader(_stream, Encoding.UTF8, leaveOpen: true);
                OnUi(() => Connected?.Invoke());
                await ReadLoopAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { /* connection failed */ }
            finally
            {
                OnUi(() => Disconnected?.Invoke());
                try { _stream?.Dispose(); } catch { }
                _stream = null; _reader = null;
            }
            // Backoff before reconnect.
            try { await Task.Delay(1500, _cts.Token).ConfigureAwait(false); } catch { break; }
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _stream?.Dispose(); } catch { }
    }

    public async Task<IpcMessage> RequestAsync(string kind, object? payload = null, TimeSpan? timeout = null)
    {
        if (_stream is null || !_stream.IsConnected) throw new InvalidOperationException("Not connected to service.");
        var cid = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<IpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[cid] = tcs;

        var msg = IpcFraming.Build(kind, payload, cid);
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try { await IpcFraming.WriteAsync(_stream, msg, CancellationToken.None).ConfigureAwait(false); }
        finally { _writeGate.Release(); }

        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(30));
        using var reg = cts.Token.Register(() => tcs.TrySetCanceled());
        try { return await tcs.Task.ConfigureAwait(false); }
        finally { _pending.TryRemove(cid, out _); }
    }

    public async Task FireAndForgetAsync(string kind, object? payload = null)
    {
        if (_stream is null || !_stream.IsConnected) return;
        var msg = IpcFraming.Build(kind, payload);
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try { await IpcFraming.WriteAsync(_stream, msg, CancellationToken.None).ConfigureAwait(false); }
        catch { /* connection dropped */ }
        finally { _writeGate.Release(); }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _reader is not null && _stream is { IsConnected: true })
        {
            var msg = await IpcFraming.ReadAsync(_reader, ct).ConfigureAwait(false);
            if (msg is null) return;

            if (!string.IsNullOrEmpty(msg.CorrelationId)
                && _pending.TryRemove(msg.CorrelationId!, out var tcs))
            {
                tcs.TrySetResult(msg);
                // Also continue to dispatch below so status/etc still update the UI.
            }

            switch (msg.Kind)
            {
                case Events.Status:
                {
                    var p = IpcFraming.DeserializePayload<StatusPayload>(msg);
                    if (p is not null) OnUi(() => StatusChanged?.Invoke(p));
                    break;
                }
                case Events.Progress:
                {
                    var p = IpcFraming.DeserializePayload<ProgressPayload>(msg);
                    if (p is not null) OnUi(() => Progress?.Invoke(p));
                    break;
                }
                case Events.Log:
                {
                    var p = IpcFraming.DeserializePayload<LogPayload>(msg);
                    if (p is not null) OnUi(() => LogReceived?.Invoke(p));
                    break;
                }
                case Events.Storage:
                {
                    var p = IpcFraming.DeserializePayload<StoragePayload>(msg);
                    if (p is not null) OnUi(() => StorageChanged?.Invoke(p));
                    break;
                }
                case Events.RunCompleted:
                {
                    var p = IpcFraming.DeserializePayload<SyncRunSummaryPayload>(msg);
                    if (p is not null) OnUi(() => RunCompleted?.Invoke(p));
                    break;
                }
            }
        }
    }

    private static void OnUi(Action action)
    {
        var app = Application.Current;
        if (app is null) return;
        if (app.Dispatcher.CheckAccess()) action();
        else app.Dispatcher.BeginInvoke(action);
    }
}
