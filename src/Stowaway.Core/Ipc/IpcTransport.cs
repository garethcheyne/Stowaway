using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Stowaway.Core.Ipc;

/// <summary>
/// Low-level framing: one JSON object per line. Use with any Stream (NamedPipeServerStream / ClientStream).
/// </summary>
public static class IpcFraming
{
    public const string PipeName = "Stowaway.Service.Pipe";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static async Task WriteAsync(Stream stream, IpcMessage msg, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(msg, JsonOpts);
        var bytes = Encoding.UTF8.GetBytes(json + "\n");
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<IpcMessage?> ReadAsync(StreamReader reader, CancellationToken ct)
    {
        var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        if (line is null) return null;
        return JsonSerializer.Deserialize<IpcMessage>(line, JsonOpts);
    }

    public static T? DeserializePayload<T>(IpcMessage msg) where T : class
    {
        if (string.IsNullOrEmpty(msg.PayloadJson)) return null;
        return JsonSerializer.Deserialize<T>(msg.PayloadJson, JsonOpts);
    }

    public static IpcMessage Build(string kind, object? payload = null, string? correlationId = null)
    {
        return new IpcMessage
        {
            Kind = kind,
            CorrelationId = correlationId,
            PayloadJson = payload is null ? null : JsonSerializer.Serialize(payload, JsonOpts),
        };
    }
}
