using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;
using System.Windows.Threading;

namespace Elka.VoiceMeeterFxHost.App;

// One newline-delimited request per connection. "watch" keeps its reply stream open.
// A slow mixer only needs the latest complete snapshot; never wait for it on the UI.
internal sealed class ReworkedPipe : IDisposable
{
    internal const string Name = "ElkaSoft.FxHost.Reworked.v1";
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dispatcher _dispatcher;
    private readonly Func<string, bool> _open;
    private readonly Func<string, string, bool> _openEditor;
    private readonly string _name;
    private readonly HashSet<Channel<byte[]>> _watchers = [];
    private byte[] _current = [];

    internal ReworkedPipe(Dispatcher dispatcher, Func<string, bool> open, Func<string, string, bool> openEditor,
        object initial, string name = Name)
    {
        _dispatcher = dispatcher;
        _open = open;
        _openEditor = openEditor;
        _name = name;
        Publish(initial);
        var token = _lifetime.Token;
        for (int i = 0; i < 4; i++) _ = Task.Run(() => ListenAsync(token), token);
    }

    internal void Publish(object snapshot)
    {
        byte[] next = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        lock (_watchers)
        {
            if (next.AsSpan().SequenceEqual(_current)) return;
            _current = next;
            foreach (var watcher in _watchers) watcher.Writer.TryWrite(next);
        }
    }

    private async Task ListenAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, 4,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                await ServeAsync(pipe, token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!token.IsCancellationRequested) await Task.Delay(500);
            }
        }
    }

    private async Task ServeAsync(Stream pipe, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        byte[] request = new byte[1024];
        int length = 0;
        while (length < request.Length)
        {
            int n = await pipe.ReadAsync(request.AsMemory(length), timeout.Token);
            if (n == 0) return;
            int end = Array.IndexOf(request, (byte)'\n', length, n);
            if (end >= 0) { length = end; break; }
            length += n;
        }

        string? op = null, id = null, pluginId = null;
        try
        {
            if (length < request.Length)
            {
                using var doc = JsonDocument.Parse(request.AsMemory(0, length));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("v", out var version) && version.ValueKind == JsonValueKind.Number &&
                    version.TryGetInt32(out var v) && v == 1)
                {
                    if (root.TryGetProperty("op", out var action) && action.ValueKind == JsonValueKind.String)
                        op = action.GetString();
                    if (root.TryGetProperty("id", out var key) && key.ValueKind == JsonValueKind.String)
                        id = key.GetString();
                    if (root.TryGetProperty("pluginId", out var plugin) && plugin.ValueKind == JsonValueKind.String)
                        pluginId = plugin.GetString();
                }
            }
        }
        catch (JsonException) { }

        if (op is "get" or "watch")
        {
            var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true
            });
            lock (_watchers)
            {
                channel.Writer.TryWrite(_current);
                if (op == "watch") _watchers.Add(channel);
            }
            try
            {
                await SendAsync(pipe, await channel.Reader.ReadAsync(token), token);
                if (op != "watch") return;
                var closed = pipe.ReadAsync(new byte[1].AsMemory(), token).AsTask();
                while (true)
                {
                    var pending = channel.Reader.WaitToReadAsync(token).AsTask();
                    if (await Task.WhenAny(pending, closed) == closed) { await closed; return; }
                    if (!await pending) return;
                    if (channel.Reader.TryRead(out var value)) await SendAsync(pipe, value, token);
                }
            }
            finally
            {
                lock (_watchers) _watchers.Remove(channel);
                channel.Writer.TryComplete();
            }
        }
        bool ok = false;
        if (!string.IsNullOrEmpty(id))
        {
            if (op == "open")
                ok = await _dispatcher.InvokeAsync(() => _open(id), DispatcherPriority.Normal, timeout.Token).Task;
            else if (op == "openEditor" && !string.IsNullOrEmpty(pluginId))
                ok = await _dispatcher.InvokeAsync(() => _openEditor(id, pluginId), DispatcherPriority.Normal, timeout.Token).Task;
        }
        await SendAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(new { v = 1, type = "result", ok }), token);
    }

    private static async Task SendAsync(Stream pipe, byte[] bytes, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await pipe.WriteAsync(bytes, timeout.Token);
        await pipe.WriteAsync("\n"u8.ToArray(), timeout.Token);
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
