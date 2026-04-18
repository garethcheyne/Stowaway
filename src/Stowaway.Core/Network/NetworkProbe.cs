using System.Net.NetworkInformation;

namespace Stowaway.Core.Network;

/// <summary>
/// Detects whether the user is "at home" — i.e. whether the NAS is reachable.
/// A probe is considered successful when either:
///   - The configured host/IP responds to a ping, OR
///   - The NAS UNC root is enumerable (Directory.Exists on the root succeeds).
/// Pinging alone is cheap; UNC check is authoritative for SMB access.
/// </summary>
public sealed class NetworkProbe
{
    public bool LastReachable { get; private set; }
    public DateTime LastCheckUtc { get; private set; }
    public string? LastDetail { get; private set; }

    public async Task<bool> CheckAsync(string hostOrIp, string nasRoot, CancellationToken ct)
    {
        LastCheckUtc = DateTime.UtcNow;
        try
        {
            // Quick ping. 1s is plenty on a LAN.
            using var ping = new Ping();
            PingReply? reply = null;
            try
            {
                reply = await ping.SendPingAsync(hostOrIp, TimeSpan.FromSeconds(1), cancellationToken: ct)
                                  .ConfigureAwait(false);
            }
            catch (PingException) { /* treated as unreachable */ }

            var pingOk = reply is { Status: IPStatus.Success };

            if (!pingOk)
            {
                LastReachable = false;
                LastDetail = $"Ping to {hostOrIp} failed";
                return false;
            }

            // UNC reachability — the real question we care about.
            var uncOk = await Task.Run(() =>
            {
                try { return Directory.Exists(nasRoot); }
                catch { return false; }
            }, ct).ConfigureAwait(false);

            LastReachable = uncOk;
            LastDetail = uncOk ? "At home" : $"Host pings but {nasRoot} is not accessible";
            return uncOk;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LastReachable = false;
            LastDetail = "Probe error: " + ex.Message;
            return false;
        }
    }
}
