using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Stowaway.Core.Ipc;
using Stowaway.Core.Logging;

namespace Stowaway.Service;

/// <summary>
/// Listens on a named pipe and brokers messages between the service and any UI clients.
/// Multiple clients can connect simultaneously (one accepting task spawns a handler and then
/// re-accepts). ACL is opened to the local Users group so the UI can connect without admin.
/// </summary>
public sealed class PipeServer
{
    private readonly RollingLogger _log;
    private readonly Func<IpcMessage, IpcMessage?> _handler;
    private readonly Func<StatusPayload> _initialStatus;
    private readonly ConcurrentDictionary<Guid, PipeClient> _clients = new();
    private CancellationTokenSource? _cts;

    public PipeServer(RollingLogger log, Func<IpcMessage, IpcMessage?> handler, Func<StatusPayload> initialStatus)
    {
        _log = log;
        _handler = handler;
        _initialStatus = initialStatus;
    }

    public void Start(CancellationToken stoppingToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public void Broadcast(IpcMessage msg)
    {
        foreach (var c in _clients.Values)
            _ = c.SendAsync(msg);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreatePipe();
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                var client = new PipeClient(server, _log, _handler);
                _clients[client.Id] = client;
                _log.Info("ipc", $"Client connected ({_clients.Count} total).");

                // Send initial status on connect.
                try { await client.SendAsync(IpcFraming.Build(Events.Status, _initialStatus())).ConfigureAwait(false); }
                catch { /* connection may already be dead */ }

                _ = client.RunAsync(ct).ContinueWith(t =>
                {
                    _clients.TryRemove(client.Id, out _);
                    _log.Info("ipc", $"Client disconnected ({_clients.Count} left).");
                }, TaskScheduler.Default);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _log.Warn("ipc", "Accept failed: " + ex.Message);
                server?.Dispose();
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    private static NamedPipeServerStream CreatePipe()
    {
        // Allow any authenticated user to connect.
        var security = new PipeSecurity();
        var usersSid = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        security.AddAccessRule(new PipeAccessRule(
            usersSid,
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance,
            AccessControlType.Allow));
        var selfSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        security.AddAccessRule(new PipeAccessRule(
            selfSid, PipeAccessRights.FullControl, AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            IpcFraming.PipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.WriteThrough,
            inBufferSize: 0,
            outBufferSize: 0,
            pipeSecurity: security);
    }
}

internal sealed class PipeClient
{
    public Guid Id { get; } = Guid.NewGuid();
    private readonly NamedPipeServerStream _stream;
    private readonly RollingLogger _log;
    private readonly Func<IpcMessage, IpcMessage?> _handler;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public PipeClient(NamedPipeServerStream stream, RollingLogger log, Func<IpcMessage, IpcMessage?> handler)
    {
        _stream = stream;
        _log = log;
        _handler = handler;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(_stream, Encoding.UTF8, leaveOpen: true);
            while (_stream.IsConnected && !ct.IsCancellationRequested)
            {
                var msg = await IpcFraming.ReadAsync(reader, ct).ConfigureAwait(false);
                if (msg is null) break;
                var reply = _handler(msg);
                if (reply is not null)
                    await SendAsync(reply).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* client disconnected */ }
        catch (Exception ex) { _log.Warn("ipc", "Client handler: " + ex.Message); }
        finally
        {
            try { _stream.Dispose(); } catch { }
        }
    }

    public async Task SendAsync(IpcMessage msg)
    {
        if (!_stream.IsConnected) return;
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try { await IpcFraming.WriteAsync(_stream, msg, CancellationToken.None).ConfigureAwait(false); }
        catch (IOException) { /* broken pipe */ }
        catch (ObjectDisposedException) { }
        finally { _writeGate.Release(); }
    }
}
