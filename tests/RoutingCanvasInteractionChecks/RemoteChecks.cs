#if FXHOST_REWORKED
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow
{
    private sealed partial class RemoteController
    {
        internal void SampleForTest() => PollParameters(null, EventArgs.Empty);
        internal void UseTestBridge()
        {
            _timer.Stop();
            _control = true;
            double current = 0.5;
            Control = (_, command) => command switch
            {
                "info 0" => throw new RemoteFault("BUSY", "Metadata temporarily unavailable"),
                "list 0" => JsonSerializer.SerializeToElement(new { count = 1, parameters = new[] { new { normalized = current } } }),
                "values 0" => JsonSerializer.SerializeToElement(new { parameters = new[] { current } }),
                "set 0 0.75" => JsonSerializer.SerializeToElement(new { normalized = current = 0.75 }),
                _ => throw new InvalidOperationException("Unexpected native operation")
            };
        }
    }

    private async Task CheckRemoteSubscribers(ReworkedGraph graph, PluginNodeSnapshot node)
    {
        var settings = new RemoteSettings(Path.Combine(AppDataPaths.LocalRoot, "subscriptions"));
        using var host = new RemoteController(this, settings, new RemoteOptions(true, "127.0.0.1", 0, 0));
        host.UseTestBridge();
        var sessionId = host.Server.Session;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = deadline.Token;
        async Task<JsonElement> Next(SslStream socket, string expected, int? expectedRequest = null)
        {
            while (true)
            {
                var header = new byte[4];
                await socket.ReadExactlyAsync(header, ct);
                int size = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header);
                if (size is < 1 or > RemoteRequest.MaxBytes) throw new InvalidDataException();
                var bytes = new byte[size];
                await socket.ReadExactlyAsync(bytes, ct);
                var envelope = JsonSerializer.Deserialize<JsonElement>(bytes);
                var type = envelope.GetProperty("type").GetString();
                if (type == "HOST_HEARTBEAT") continue;
                Assert(type == expected, $"Expected {expected}, received {type}");
                if (expectedRequest != null)
                    Assert(envelope.GetProperty("requestId").GetString() == expectedRequest.ToString(), "Reply matches request");
                return envelope.GetProperty("payload");
            }
        }
        int request = 0;
        Task Send(SslStream socket, string command, object payload) =>
            RemoteRequest.Write(socket, RemoteRequest.Encode(command, (++request).ToString(), payload), ct);
        async Task<SslStream> Connect(string name)
        {
            var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, host.Server.Port, ct);
            var tls = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
                cert?.GetCertHashString(HashAlgorithmName.SHA256) == host.Server.Fingerprint);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, ct);
            await Send(tls, "HOST_AUTH", new { sessionId, pairingCode = settings.StartPairing(), deviceName = name });
            await Next(tls, "ACK");
            await Send(tls, "HOST_SUBSCRIBE", new { sessionId });
            await Next(tls, "ACK");
            return tls;
        }
        using var first = await Connect("One");
        using var second = await Connect("Two");
        await Send(first, "FX_LIST", new { sessionId, channelId = "strip.hardware.1" });
        var instanceId = (await Next(first, "FX_LIST_RESULT")).GetProperty("plugins")[0].GetProperty("instanceId").GetGuid();
        foreach (var tls in new[] { first, second })
        {
            await Send(tls, "FX_GET_PARAMETERS", new { sessionId, instanceId, watch = true });
            await Next(tls, "FX_PARAMETERS_RESULT");
        }
        await Send(first, "FX_SET_PARAMETER", new { sessionId, instanceId, parameterId = 0, normalized = 0.75 });
        await Next(first, "ACK");
        var update = await Next(second, "FX_PARAMETER_CHANGED");
        Assert(update.GetProperty("instanceId").GetGuid() == instanceId && update.GetProperty("normalized").GetDouble() == 0.75,
            "Second TLS client receives the first client's edit");
        host.SampleForTest();
        var name = node.CustomName;
        try
        {
            node.CustomName = "Remote rename";
            host.Refresh(graph);
            foreach (var tls in new[] { first, second })
            {
                await Next(tls, "FX_CHAIN_CHANGED");
                var changed = await Next(tls, "FX_PLUGIN_STATE_CHANGED");
                Assert(changed.GetProperty("plugin").GetProperty("name").GetString() == node.CustomName,
                    "Both subscribers receive new name without a parameter echo");
            }
        }
        finally { node.CustomName = name; }

        // Block the WPF plugin call, not the socket. A heartbeat reply proves the
        // server has already read every gesture sample before WPF is released.
        using var resume = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var applied = new List<string>();
        double value = 0.75;
        host.Control = (_, command) =>
        {
            if (command == "values 0") return JsonSerializer.SerializeToElement(new { parameters = new[] { value } });
            applied.Add(command);
            if (command == "begin 0")
            {
                entered.TrySetResult();
                if (!resume.Wait(3000)) throw new TimeoutException("Socket stalled behind WPF");
            }
            if (command == "drag 0 0.875") throw new RemoteFault("BUSY", "Synthetic busy VST");
            if (command.StartsWith("drag ") || command.StartsWith("set "))
                value = double.Parse(command.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture);
            return JsonSerializer.SerializeToElement(new { normalized = value });
        };
        var start = request + 1;
        await Task.Run(async () =>
        {
            try
            {
                await Send(first, "FX_BEGIN_EDIT", new { sessionId, instanceId, parameterId = 0 });
                await entered.Task.WaitAsync(ct);
                for (int i = 1; i <= 10; ++i)
                    await Send(first, "FX_SET_PARAMETER", new { sessionId, instanceId, parameterId = 0, normalized = i / 10.0 });
                await Send(first, "FX_END_EDIT", new { sessionId, instanceId, parameterId = 0 });
                foreach (var normalized in new[] { 0.25, 0.5 })
                    await Send(first, "FX_SET_PARAMETER", new { sessionId, instanceId, parameterId = 0, normalized });
                await Send(first, "HOST_HEARTBEAT", new { sessionId });
                await Next(first, "ACK", request);
            }
            finally { resume.Set(); }
        }, ct);
        for (int i = 0; i < 14; i++)
        {
            var reply = await Next(first, "ACK", start + i);
            if (i is >= 1 and <= 10)
                Assert(reply.GetProperty("normalized").GetDouble() == 1, "Each drag request receives the applied final value");
        }
        Assert(applied.SequenceEqual(["begin 0", "drag 0 1", "end 0", "set 0 0.25", "set 0 0.5"]),
            "Only the latest pending value is applied, followed by release and both independent steps");
        foreach (var expected in new[] { 1.0, 0.25, 0.5 })
            Assert((await Next(second, "FX_PARAMETER_CHANGED")).GetProperty("normalized").GetDouble() == expected,
                "Observers receive applied values without stale drag samples");
        resume.Reset();
        entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        applied.Clear();
        start = request + 1;
        await Task.Run(async () =>
        {
            try
            {
                await Send(first, "FX_BEGIN_EDIT", new { sessionId, instanceId, parameterId = 0 });
                await entered.Task.WaitAsync(ct);
                foreach (var normalized in new[] { 0.125, 0.875 })
                    await Send(first, "FX_SET_PARAMETER", new { sessionId, instanceId, parameterId = 0, normalized });
                await Send(first, "HOST_HEARTBEAT", new { sessionId });
                await Next(first, "ACK", request);
            }
            finally { resume.Set(); }
        }, ct);
        await Next(first, "ACK", start);
        for (int i = 1; i <= 2; ++i)
            Assert((await Next(first, "ERROR", start + i)).GetProperty("code").GetString() == "BUSY",
                "Rejected merged write reports the plugin error to every request");
        value = 0.125;
        host.SampleForTest();
        Assert((await Next(second, "FX_PARAMETER_CHANGED")).GetProperty("normalized").GetDouble() == value,
            "Polling still reaches another subscriber during an active gesture");
        await Send(first, "FX_END_EDIT", new { sessionId, instanceId, parameterId = 0 });
        await Next(first, "ACK", request);
        Assert(applied.SequenceEqual(["begin 0", "drag 0 0.875", "end 0"]),
            "No replay or echo to the editing device after a rejected drag; end still delivered");
    }

    private void CheckRemoteChains(ReworkedGraph graph, PluginNodeSnapshot gate, PluginNodeSnapshot eq)
    {
        var loop = new System.Windows.Threading.DispatcherFrame();
        var clients = CheckRemoteSubscribers(graph, gate);
        clients.ContinueWith(_ => Dispatcher.BeginInvoke(() => loop.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(loop);
        clients.GetAwaiter().GetResult();
        var settings = new RemoteSettings(Path.Combine(AppDataPaths.LocalRoot, "chains"));
        using var host = new RemoteController(this, settings, new RemoteOptions(true, "127.0.0.1", 0, 0));
        RemoteRequest Read(RemotePeer peer)
        {
            peer.Finish();
            using var stream = new MemoryStream();
            peer.Drain(stream).GetAwaiter().GetResult();
            stream.Position = 0;
            return RemoteRequest.Read(stream, default).GetAwaiter().GetResult();
        }
        JsonElement List(object args)
        {
            var peer = new RemotePeer();
            host.Handle(peer, new RemoteRequest("FX_LIST", "list", JsonSerializer.SerializeToElement(args)));
            return Read(peer).Payload;
        }
        var channels = List(new { }).GetProperty("channels").EnumerateArray()
            .Select(c => c.GetProperty("channelId").GetString()).ToArray();
        Assert(channels.Length == 16 && channels.Contains("strip.virtual.aux") && channels.Contains("bus.hardware.a1")
            && channels.Contains("bus.virtual.b3"), "Potato stable remote channels");
        var saved = eq.CustomName;
        eq.CustomName = gate.DisplayName;
        host.Refresh(graph);
        var mic = new { channelId = "strip.hardware.1" };
        var plugins = List(mic).GetProperty("plugins");
        var instanceId = plugins[0].GetProperty("instanceId").GetGuid();
        var owner = new RemotePeer();
        var commands = new List<string>();
        host.Control = (node, command) =>
        {
            Assert(node == gate, "Control resolves only the specified instance");
            commands.Add(command);
            return JsonSerializer.SerializeToElement(new { normalized = 0.25 });
        };
        RemoteRequest Request(string type, double normalized = 0.25) => new(type, "test",
            JsonSerializer.SerializeToElement(new { instanceId, parameterId = 3, normalized }));
        host.Handle(owner, Request("FX_BEGIN_EDIT"));
        try { host.Handle(new RemotePeer(), Request("FX_SET_PARAMETER")); Assert(false, "Concurrent edit blocked"); }
        catch (RemoteFault e) { Assert(e.Code == "BUSY", "Concurrent edit blocked"); }
        try { host.Handle(owner, Request("FX_SET_PARAMETER", 2)); Assert(false, "Invalid value rejected"); }
        catch (RemoteFault e) { Assert(e.Code == "INVALID_REQUEST", "Invalid value rejected"); }
        host.Handle(owner, Request("FX_SET_PARAMETER"));
        host.Disconnected(owner);
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Assert(commands.SequenceEqual(["begin 3", "drag 3 0.25", "end 3"]), "Disconnect closes remote gesture");
        Assert(plugins[0].GetProperty("name").GetString() == plugins[1].GetProperty("name").GetString()
            && plugins[0].GetProperty("instanceId").GetGuid() != plugins[1].GetProperty("instanceId").GetGuid(),
            "Remote VST IDs isolate identically named plugins");
        Assert(plugins[0].GetProperty("sidechainOut").GetBoolean() && !plugins.GetRawText().Contains("private-state"),
            "Sidechain status without state disclosure");
        long revision = host.Revision;
        host.Refresh(graph);
        Assert(revision == host.Revision, "Redraw is not a remote graph change");
        eq.CustomName = saved;
        host.Refresh(graph);
        Assert(host.Revision == revision + 1, "Remote revision tracks plugin changes");
        var subscriber = new RemotePeer { Subscribed = true };
        var values = new double[64];
        host.Control = (_, command) => command switch
        {
            "list 0" => JsonSerializer.SerializeToElement(new { count = values.Length,
                parameters = values.Select(normalized => new { normalized }) }),
            "values 0" => JsonSerializer.SerializeToElement(new { parameters = values }),
            _ => throw new Exception("Unexpected page command")
        };
        host.Handle(subscriber, Request("FX_GET_PARAMETERS"));
        Array.Fill(values, 0.75);
        host.SampleForTest();
        host.SampleForTest();
        Assert(!subscriber.Stop.IsCancellationRequested, "A 64-parameter preset does not overflow the connection");
        subscriber.Finish();
        using var buffer = new MemoryStream();
        subscriber.Drain(buffer).GetAwaiter().GetResult();
        buffer.Position = 0;
        var page = RemoteRequest.Read(buffer, default).GetAwaiter().GetResult();
        var update = JsonSerializer.Deserialize<JsonElement>(buffer.ToArray().AsSpan((int)buffer.Position + 4));
        Assert(page.Type == "FX_PARAMETERS_RESULT" && update.GetProperty("type").GetString() == "FX_PARAMETER_CHANGED" &&
            update.GetProperty("payload").GetProperty("changes").GetArrayLength() == 64, "One delta batch; no repeat for unchanged page");
        commands.Clear();
        host.Control = (node, command) =>
        {
            Assert(node == gate, "Only the original node receives the edit");
            commands.Add(command);
            return JsonSerializer.SerializeToElement(new { });
        };
        host.Handle(new RemotePeer(), Request("FX_BEGIN_EDIT"));
        host.Refresh(new ReworkedGraph(_kind, new FxHostSettings()));
        Assert(commands.SequenceEqual(["begin 3", "end 3"]), "Removing chain membership ends an active edit");
        host.Refresh(graph);
        Assert(List(mic).GetProperty("plugins")[0].GetProperty("instanceId").GetGuid() != instanceId,
            "Restoring the same slot gets a fresh remote instance ID");
        try { host.Handle(owner, Request("FX_SET_PARAMETER")); Assert(false, "Stale ID after reconnect"); }
        catch (RemoteFault e) { Assert(e.Code == "STALE_INSTANCE", "Stale ID after reconnect"); }
        foreach (var (kind, count) in new[] { (VoicemeeterKind.Standard, 6), (VoicemeeterKind.Banana, 10) })
        {
            host.Refresh(new ReworkedGraph(kind, new FxHostSettings()));
            Assert(List(new { }).GetProperty("channels").GetArrayLength() == count, "Correct channels: " + kind);
        }
        try { host.Handle(owner, Request("FX_SET_PARAMETER")); Assert(false, "Stale instance blocked"); }
        catch (RemoteFault e) { Assert(e.Code == "STALE_INSTANCE", "Stale instance blocked"); }
    }
}

internal sealed class RemoteChecks : IRemoteHost
{
    public object Capabilities => new { fxChainList = false };
    public long Revision => 0;
    public bool MixerReady => false;
    public string MixerType => "Potato";
    public void Disconnected(RemotePeer peer) { }
    public Task Command(RemotePeer peer, RemoteRequest req) => throw new RemoteFault("UNKNOWN_COMMAND", "Unsupported command.");

    public static async Task Run()
    {
        var path = Path.Combine(AppDataPaths.LocalRoot, "remote", Guid.NewGuid().ToString("N"));
        var settings = new RemoteSettings(path);
        var options = new RemoteOptions(true, "127.0.0.1", 0, 0);
        using var server = new RemoteServer(settings, options, new RemoteChecks());
        var id = settings.HostId;
        var sessionId = server.Session;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        static void Check(bool ok, string text)
        {
            if (!ok) throw new InvalidOperationException(text);
            Console.WriteLine("PASS: " + text);
        }
        static EditorFormats Offers(params string[] supportedTransports) =>
            EditorFormats.Read(JsonSerializer.SerializeToElement(new { supportedTransports }));
        Check(Offers("JPEG_TLS") == new EditorFormats(false, true), "Old tablets remain JPEG-only");
        Check(Offers("H264_TLS", "JPEG_TLS") == new EditorFormats(true, true) &&
              Offers("H264_TLS") == new EditorFormats(true, false), "H.264 negotiation respects JPEG fallback permission");
        try { Offers("other"); throw new Exception("Unknown transport accepted"); }
        catch (RemoteFault e) when (e.Code == "UNSUPPORTED_TRANSPORT") { Check(true, "Unsupported codecs rejected"); }
        Check(RemoteEditorStream.DecoderStart([0, 0, 0, 1, 0x67, 0, 0, 1, 0x68, 0, 0, 1, 0x65]) &&
              !RemoteEditorStream.DecoderStart([0, 0, 0, 1, 0x65]) &&
              !RemoteEditorStream.DecoderStart([0, 0, 1, 0x67, 0, 0, 1, 0x68, 0, 0, 1, 0x41]),
              "H.264 startup requires inline SPS, PPS and IDR");
        var inbox = new RemotePeer();
        RemoteRequest Move(int number, string action = "pointerMove", string editor = "A", double x = 0.5) =>
            new("FX_EDITOR_INPUT", number.ToString(), JsonSerializer.SerializeToElement(
                new { sequence = number, action, editorSessionId = editor, x, y = 0.25 }));
        foreach (var move in new[] { Move(2), Move(3), Move(4, "pointerUp"), Move(5, "pointerDown") })
            inbox.Commands.Writer.TryWrite(move);
        var initial = Move(1);
        Check(inbox.LatestDrag(initial).Id == "3" && inbox.Commands.Reader.TryRead(out var up) &&
            up.Text("action") == "pointerUp" && inbox.Commands.Reader.TryRead(out var down) &&
            down.Text("action") == "pointerDown", "Moves coalesce without consuming press or release");
        inbox.ReplyToBatch(initial, "ACK", r => new { sequence = r.Int("sequence", 1, 99) });
        inbox.Finish();
        using var replies = new MemoryStream();
        await inbox.Drain(replies);
        replies.Position = 0;
        for (int seq = 1; seq <= 3; ++seq)
        {
            var response = await RemoteRequest.Read(replies, ct);
            Check(response.Id == seq.ToString() && response.Int("sequence", 1, 99) == seq, "Per-move ACK " + seq);
        }
        foreach (var barrier in new[] { Move(1), Move(2, "wheel"), Move(2, "keyDown"), Move(2, editor: "B"), Move(2, x: -1) })
        {
            var queue = new RemotePeer();
            queue.Commands.Writer.TryWrite(barrier);
            Check(queue.LatestDrag(initial) == initial && queue.Commands.Reader.TryRead(out var next) && next == barrier,
                "Input boundary retained: " + barrier.Payload);
        }
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        udp.Connect(IPAddress.Loopback, server.DiscoveryPort);
        await udp.SendAsync("bad"u8.ToArray(), ct);
        await udp.SendAsync(RemoteRequest.Encode("HOST_DISCOVER", "discover", new { }), ct);
        var info = RemoteRequest.Parse((await udp.ReceiveAsync(ct)).Buffer);
        Check(info.Type == "HOST_INFO" && info.Id == "discover" && info.Text("hostId") == id.ToString() &&
            info.Text("sessionId") == sessionId && info.Int("controlPort", 1, 65535) == server.Port &&
            !info.Payload.TryGetProperty("plugins", out _), "Unicast discovery, no private data");
        try
        {
            using var duplicate = new RemoteServer(settings, options with { DiscoveryPort = server.DiscoveryPort }, new RemoteChecks());
            throw new Exception("Duplicate listener allowed");
        }
        catch (SocketException) { Check(true, "Port conflicts rejected"); }
        async Task<SslStream> Connect()
        {
            var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, server.Port, ct);
            var tls = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
                cert?.GetCertHashString(HashAlgorithmName.SHA256) == server.Fingerprint);
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, ct);
            return tls;
        }
        async Task<RemoteRequest> Send(string type, object payload)
        {
            using var tls = await Connect();
            await RemoteRequest.Write(tls, RemoteRequest.Encode(type, "test", payload), ct);
            return await RemoteRequest.Read(tls, ct);
        }
        Check((await Send("FX_LIST", new { sessionId })).Text("code") == "UNAUTHORIZED", "Unauthenticated FX list rejected");
        Check((await Send("HOST_AUTH", new { sessionId = "old" })).Text("code") == "STALE_SESSION", "Old session rejected");
        var code = settings.StartPairing();
        var auth = new { sessionId, deviceName = "Test device", pairingCode = code };
        var pair = await Send("HOST_AUTH", auth);
        var deviceId = pair.Required("deviceId");
        var token = pair.Required("token");
        var tablet = new RemotePeer { Device = deviceId };
        Check(!server.PairedDevice(tablet).AskBeforeEditor && settings.Options.OffscreenEditors,
            "Paired devices default to hidden editors with no approval prompt");
        var old = Path.Combine(path, "previous");
        Directory.CreateDirectory(old);
        var previous = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(Path.Combine(path, "remote-v1.json")))!;
        previous["Options"]!.AsObject().Remove("OffscreenEditors");
        previous["Devices"]![0]!.AsObject().Remove("AskBeforeEditor");
        File.WriteAllBytes(Path.Combine(old, "remote-v1.json"), JsonSerializer.SerializeToUtf8Bytes(previous));
        var upgraded = new RemoteSettings(old);
        Check(upgraded.HostId == settings.HostId && upgraded.Devices.Single() == server.PairedDevice(tablet) &&
            upgraded.Options.OffscreenEditors, "Existing pairing and hidden defaults survive upgrade");
        settings.SetEditorApproval(deviceId, true);
        Check(new RemoteSettings(path).Devices.Single().AskBeforeEditor, "Per-device prompt preference survives restart");
        Check((await Send("HOST_AUTH", auth)).Text("code") == "UNAUTHORIZED", "Pairing is single use");
        var reloaded = new RemoteSettings(path);
        using var cert = reloaded.Certificate();
        Check(reloaded.HostId == id && cert.GetCertHashString(HashAlgorithmName.SHA256) == server.Fingerprint &&
            !File.ReadAllText(Path.Combine(path, "remote-v1.json")).Contains(token), "Host ID and certificate persisted, raw token not stored");
        using var client = await Connect();
        var login = new { sessionId, deviceId, token };
        await RemoteRequest.Write(client, RemoteRequest.Encode("HOST_AUTH", "auth", login), ct);
        Check((await RemoteRequest.Read(client, ct)).Type == "ACK", "TLS reconnect");
        async Task<JsonElement> Event()
        {
            var header = new byte[4];
            await client.ReadExactlyAsync(header, ct);
            var data = new byte[System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header)];
            await client.ReadExactlyAsync(data, ct);
            return JsonSerializer.Deserialize<JsonElement>(data);
        }
        Check((await Event()).GetProperty("type").GetString() == "HOST_HEARTBEAT", "Periodic heartbeat");
        using var oversized = new MemoryStream(new byte[] { 0, 16, 0, 1 });
        try { await RemoteRequest.Read(oversized, ct); throw new Exception("Bad length accepted"); }
        catch (InvalidDataException) { Check(true, "Oversize frame rejected before allocation"); }
        var extra = await Send("HOST_AUTH", new { sessionId, pairingCode = settings.StartPairing(), deviceName = "Temporary" });
        var other = new RemotePeer { Device = extra.Required("deviceId") };
        Check(!server.PairedDevice(other).AskBeforeEditor && server.PairedDevice(tablet).AskBeforeEditor,
            "Changing approval for one device does not affect other devices");
        settings.SetEditorApproval(deviceId, false);
        settings.Revoke(extra.Required("deviceId"));
        try { server.PairedDevice(other); throw new Exception("Revoked device retained editor access"); }
        catch (RemoteFault ex) when (ex.Code == "UNAUTHORIZED") { Check(true, "Revoked device blocked before editor open"); }
        Check((await Send("HOST_AUTH", new { sessionId, deviceId = extra.Required("deviceId"), token = extra.Required("token") }))
            .Text("code") == "UNAUTHORIZED", "Revoked device denied");
        server.Dispose();
        while (true)
        {
            var e = await Event();
            if (e.GetProperty("type").GetString() == "HOST_SHUTDOWN") break;
        }
        Check(true, "Orderly shutdown notice");
    }
}
#endif
