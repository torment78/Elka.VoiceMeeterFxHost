using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;

namespace Elka.VoiceMeeterFxHost.App;

internal sealed class RemoteFault(string code, string message) : Exception(message)
{
    internal string Code => code;
}

internal readonly record struct RemoteRequest(string Type, string Id, JsonElement Payload)
{
    public const int MaxBytes = 1024 * 1024;
    private const string Protocol = "VMFX_REMOTE";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { MaxDepth = 20 };

    internal static byte[] Encode(string type, string? requestId, object payload) =>
        JsonSerializer.SerializeToUtf8Bytes(new { protocol = Protocol, version = 1, type, requestId, payload }, Json);

    internal static async Task Write(Stream stream, byte[] body, CancellationToken ct)
    {
        if (body.Length is < 1 or > MaxBytes) throw new InvalidDataException();
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(prefix, body.Length);
        await stream.WriteAsync(prefix, ct);
        await stream.WriteAsync(body, ct);
    }

    internal static async Task<RemoteRequest> Read(Stream stream, CancellationToken ct)
    {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, ct);
        var length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
        if (length is < 1 or > MaxBytes) throw new InvalidDataException();
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, ct);
        return Parse(body);
    }

    internal static RemoteRequest Parse(ReadOnlySpan<byte> bytes)
    {
        var root = JsonSerializer.Deserialize<JsonElement>(bytes, Json);
        if (root.ValueKind != JsonValueKind.Object || root.GetProperty("protocol").GetString() != Protocol ||
            root.GetProperty("version").GetInt32() != 1 ||
            root.GetProperty("requestId").GetString() is not { Length: > 0 and <= 80 } id ||
            root.GetProperty("type").GetString() is not { Length: > 0 and <= 48 } type ||
            id.Any(char.IsControl) || type.Any(char.IsControl)) throw new InvalidDataException();
        if (root.TryGetProperty("payload", out var payload) && payload.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException();
        return new(type, id, payload);
    }

    public string? Text(string key) => Payload.ValueKind == JsonValueKind.Object && Payload.TryGetProperty(key, out var val)
        && val.ValueKind == JsonValueKind.String ? val.GetString() : null;
    public string Required(string key) => Text(key) is { Length: > 0 and <= 128 } text ? text : throw Invalid(key);
    public int Int(string key, int min, int max) => Payload.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.Number &&
        val.TryGetInt32(out var v) && v >= min && v <= max ? v : throw Invalid(key);
    public double Normalized(string key) => Payload.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.Number &&
        val.TryGetDouble(out var v) && v is >= 0 and <= 1 ? v : throw Invalid(key);
    public bool Flag(string key) => Payload.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False
        ? v.GetBoolean() : throw Invalid(key);
    internal static RemoteFault Invalid(string field) => new("INVALID_REQUEST", "Invalid or missing " + field + ".");
}

internal sealed class RemotePeer
{
    private const int CommandCapacity = 16;
    private readonly Channel<byte[]> _out = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(32) { SingleReader = true });
    internal readonly Channel<RemoteRequest> Commands = Channel.CreateBounded<RemoteRequest>(
        new BoundedChannelOptions(CommandCapacity) { SingleReader = true, SingleWriter = true });
    // Only the serial command consumer (or its awaited dispatcher callback)
    // touches the batch. A press, release or different target is a barrier.
    private readonly List<RemoteRequest> _merged = [];
    internal volatile bool Finished;
    internal readonly CancellationTokenSource Stop = new();
    internal volatile string? Device;
    internal volatile bool Subscribed;
    internal readonly Guid Connection = Guid.NewGuid();
    internal System.Net.IPAddress? Address;
    internal void Send(string type, string? id, object payload)
    {
        var bytes = RemoteRequest.Encode(type, id, payload);
        if (bytes.Length > RemoteRequest.MaxBytes)
            bytes = RemoteRequest.Encode("ERROR", id, new { code = "TOO_LARGE", message = "Request a smaller page." });
        if (!_out.Writer.TryWrite(bytes)) Stop.Cancel();
    }
    internal RemoteRequest LatestDrag(RemoteRequest first, long lastSequence = 0)
    {
        var pointer = first.Type == "FX_EDITOR_INPUT";
        var key = pointer ? "editorSessionId" : "instanceId";
        var current = first;
        for (int i = 1; i < CommandCapacity && Commands.Reader.TryPeek(out var next); ++i)
        {
            if (next.Type != first.Type || next.Text(key) != first.Text(key)) break;
            try
            {
                if (pointer)
                {
                    if (first.Text("action") != "pointerMove" || next.Text("action") != "pointerMove" ||
                        current.Int("sequence", 1, int.MaxValue) <= lastSequence ||
                        next.Int("sequence", 1, int.MaxValue) <= current.Int("sequence", 1, int.MaxValue)) break;
                    first.Normalized("x");
                    first.Normalized("y");
                    next.Normalized("x");
                    next.Normalized("y");
                }
                else
                {
                    if (first.Type != "FX_SET_PARAMETER" ||
                        first.Int("parameterId", 0, 1000000) != next.Int("parameterId", 0, 1000000)) break;
                    first.Normalized("normalized");
                    next.Normalized("normalized");
                }
            }
            catch (RemoteFault) { break; } // Let the normal handler reject invalid input, never skip it.
            if (!Commands.Reader.TryRead(out var item)) break;
            current = item;
            _merged.Add(current);
        }
        return current;
    }

    internal void ReplyToBatch(RemoteRequest first, string type, Func<RemoteRequest, object> payload)
    {
        Send(type, first.Id, payload(first));
        foreach (var request in _merged) Send(type, request.Id, payload(request));
        _merged.Clear();
    }

    internal void Finish()
    {
        Finished = true;
        Commands.Writer.TryComplete();
        _out.Writer.TryComplete();
    }
    internal async Task Drain(Stream stream)
    {
        try
        {
            await foreach (var data in _out.Reader.ReadAllAsync(Stop.Token))
                await RemoteRequest.Write(stream, data, Stop.Token);
        }
        finally { Stop.Cancel(); }
    }
}

internal interface IRemoteHost
{
    object Capabilities { get; }
    string MixerType { get; }
    bool MixerReady { get; }
    long Revision { get; }
    Task Command(RemotePeer peer, RemoteRequest request);
    void Disconnected(RemotePeer peer);
}
