#if FXHOST_REWORKED
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Elka.VoiceMeeterFxHost.App;

internal sealed class StreamChecks : IRemoteHost
{
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint window, string key);
    private static bool Cloaked(nint hwnd) => DwmGetWindowAttribute(hwnd, 14, out var flags, 4) == 0 && (flags & 1) != 0;
    public object Capabilities => new { };
    public long Revision => 0;
    public bool MixerReady => false;
    public string MixerType => "Test";
    public void Disconnected(RemotePeer peer) { }
    public Task Command(RemotePeer peer, RemoteRequest request) => Task.CompletedTask;

    private static async Task BusyDrag(RemoteEditorStream stream, RemotePeer peer, RemoteEditorTarget target, Func<nint> guard)
    {
        RemoteRequest Input(int sequence, string action, double x = 0.2) => new("FX_EDITOR_INPUT", sequence.ToString(),
            JsonSerializer.SerializeToElement(new { editorSessionId = stream.Id, sequence, action, x, y = 0.25, button = "left" }));
        stream.Input(Input(1, "pointerDown"));
        nint guarded = guard();
        try { stream.Input(Input(1, "pointerUp")); throw new Exception("Replay accepted"); }
        catch (RemoteFault e) when (e.Code == "STALE_INPUT") { }
        await stream.Move(Input(2, "pointerMove"));
        var pending = stream.Move(Input(3, "pointerMove"));
        if (pending.IsCompleted) throw new Exception("No backpressure from busy plugin window");
        for (int i = 4; i <= 12; ++i) peer.Commands.Writer.TryWrite(Input(i, "pointerMove", i / 16.0));
        peer.Commands.Writer.TryWrite(Input(13, "pointerUp", 0.75));
        await pending;
        if (target.LastSequence != 12 || !peer.Commands.Reader.TryRead(out var release) ||
            release.Text("action") != "pointerUp") throw new Exception("Queued moves replayed or release lost");
        stream.Input(release);
        if (guarded == 0 || !SpinWait.SpinUntil(() => GetProp(guarded, "Elka.Test.End") != 0 &&
            GetProp(guarded, "Elka.Test.Drag") != 0 && GetProp(guarded, "Elka.Test.Down") == 0, 1000))
            throw new Exception("Remote drag or release did not reach the editor");
        if (GetProp(guarded, "Elka.Test.Jump") != 0) throw new Exception("Stray input during tablet gesture");
        if (GetProp(guarded, "Elka.Test.Drag") != 2 || GetProp(guarded, "Elka.Test.X") != (int)Math.Round(0.75 * (target.Size().Width - 1)) ||
            GetProp(guarded, "ElkaFxHost.DragReceipt") != 0)
            throw new Exception("Plugin did not receive exactly the first and final positions with clean release");
        Console.WriteLine("Busy editor: 11 moves reduced to first and last; release delivered and drag guard cleared.");
    }

    internal static async Task Run(string worker, JsonElement native, WorkerClient plugin, bool synthetic, int fps)
    {
        NativeLibrary.Load(Path.Combine(Path.GetDirectoryName(worker)!, "ElkaVoiceMeeterFxHost.Native.dll"));
        if (!RemoteEditorStream.Supported()) throw new Exception("Windows Graphics Capture unsupported.");
        bool parked = native.GetProperty("parked").GetBoolean();
        nint guarded = 0;
        var target = new RemoteEditorTarget((nint)native.GetProperty("handle").GetInt64(), plugin.Process.Id, child =>
        {
            var guard = JsonSerializer.Deserialize<JsonElement>(plugin.Command(12, $"guard 0 {child}"));
            if (!guard.GetProperty("guarded").GetBoolean()) throw new Exception("Missing drag guard");
            guarded = child;
        }, parked);
        if (parked && (!Cloaked(target.Window) || GetForegroundWindow() == target.Window))
            throw new Exception($"Remote editor cloaked={Cloaked(target.Window)}, foreground={GetForegroundWindow() == target.Window}");
        var settings = new RemoteSettings(Path.Combine(AppContext.BaseDirectory, "scratch", Guid.NewGuid().ToString("N")));
        using var server = new RemoteServer(settings, new RemoteOptions(true, "127.0.0.1", 0, 0), new StreamChecks());
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token = deadline.Token;
        using var sender = new AnonymousPipeServerStream(PipeDirection.Out);
        using var receiver = new AnonymousPipeClientStream(PipeDirection.In, sender.GetClientHandleAsString());
        var peer = new RemotePeer { Address = IPAddress.Loopback };
        var drain = peer.Drain(sender);
        bool video = Environment.GetCommandLineArgs().Contains("--h264");
        using var stream = new RemoteEditorStream(server, peer, Guid.NewGuid(), target, false, fps, new(video, true));
        var error = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        stream.Start("request", (_, failure) => error.TrySetResult(failure));
        var ready = await RemoteRequest.Read(receiver, token);
        if (ready.Type != "FX_EDITOR_READY" || ready.Required("transport") != (video ? "H264_TLS" : "JPEG_TLS"))
            throw new Exception($"Unexpected codec or negotiation failure 0x{stream.EncoderError:X8} {stream.EncoderName}");
        if (video) Console.WriteLine($"Hardware: {stream.EncoderName}");
        if (ready.Int("fps", 1, 60) != fps) throw new Exception("Frame rate negotiation failed");
        var process = Process.GetCurrentProcess();
        double Probe()
        {
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 120; i++) if (!plugin.Audio(null)) throw new Exception("Audio failed");
            return sw.Elapsed.TotalMilliseconds / 120;
        }
        double before = Probe();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, ready.Int("streamPort", 1, 65535), token);
        using var tls = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
            cert?.GetCertHashString(HashAlgorithmName.SHA256) == server.Fingerprint);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = "localhost" }, token);
        await RemoteRequest.Write(tls, RemoteRequest.Encode("HOST_AUTH", "auth", new
        {
            sessionId = server.Session, editorSessionId = stream.Id, streamToken = ready.Required("streamToken")
        }), token);
        try
        {
            if ((await RemoteRequest.Read(tls, token)).Type != "ACK") throw new Exception("Stream rejected");
            var header = new byte[16];
            int frames = 0, bytes = 0;
            var measure = Stopwatch.StartNew();
            var cpu = process.TotalProcessorTime;
            double during = 0;
            int seconds = fps == 60 || video || Environment.GetCommandLineArgs().Contains("--sample") ? 6 : 2;
            using var output = video && Environment.GetCommandLineArgs().Contains("--preview") ?
                File.Create(Path.Combine(AppContext.BaseDirectory, $"test-editor-{fps}.h264")) : null;
            using var fixture = synthetic && output != null ?
                File.Create(Path.Combine(AppContext.BaseDirectory, "probe-h264.frames")) : null;
            using var sample = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + 2));
            while (measure.Elapsed.TotalSeconds < seconds)
            {
                try { await tls.ReadExactlyAsync(header, sample.Token); }
                catch (OperationCanceledException) when (frames > 0) { break; }
                int size = BinaryPrimitives.ReadInt32BigEndian(header);
                if (size is < 1 or > 16777216 || BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4)) != ++frames)
                    throw new Exception("Invalid stream frame");
                var payload = new byte[size];
                await tls.ReadExactlyAsync(payload, token);
                bytes += size;
                if (video)
                {
                    if (size < 5 || payload[0] != 0 || payload[1] != 0 || (payload[2] != 1 && (payload[2] != 0 || payload[3] != 1)))
                        throw new Exception("Expected Annex B access unit");
                    output?.Write(payload);
                    fixture?.Write(header);
                    fixture?.Write(payload);
                    if (frames == 1)
                    {
                        Console.WriteLine($"First access unit {size} bytes after {measure.ElapsedMilliseconds} ms");
                        during = Probe();
                        if (synthetic) await BusyDrag(stream, peer, target, () => guarded);
                    }
                    continue;
                }
                if (Environment.GetCommandLineArgs().Contains("--preview") && frames is 1 or 15)
                    File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, $"test-editor-{frames}.jpg"), payload);
                if (frames != 1) continue;
                var image = new JpegBitmapDecoder(new MemoryStream(payload), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.Single();
                if (image.PixelWidth != BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(8)) ||
                    image.PixelHeight != BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(12))) throw new Exception("Size mismatch");
                var source = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
                var pixels = new byte[source.PixelWidth * source.PixelHeight];
                source.CopyPixels(pixels, source.PixelWidth, 0);
                var interior = pixels.AsSpan(source.PixelWidth * 8, source.PixelWidth * (source.PixelHeight - 16)).ToArray();
                if (interior.Max() - interior.Min() < 10) throw new Exception("Blank frame");
                Console.WriteLine($"Decoded editor {image.PixelWidth}x{image.PixelHeight}, first frame {measure.ElapsedMilliseconds} ms");
                during = Probe();
                if (synthetic) await BusyDrag(stream, peer, target, () => guarded);
            }
            process.Refresh();
            if (parked && (!Cloaked(target.Window) || GetForegroundWindow() == target.Window))
                throw new Exception("Editor returned to the desktop during capture");
            Console.WriteLine($"Stream {frames} frames, {bytes} bytes in {measure.Elapsed.TotalSeconds:F2}s; test process CPU {(process.TotalProcessorTime-cpu).TotalMilliseconds:F0}ms, working set {process.WorkingSet64/1048576.0:F1} MiB; offline IPC ms {before:F3}/{during:F3}");
        }
        catch
        {
            if (error.Task.IsCompleted) Console.WriteLine($"Stream terminated: {await error.Task} 0x{stream.EncoderError:X8}");
            throw;
        }
        finally
        {
            stream.Dispose();
            peer.Finish();
            await drain;
            await error.Task.WaitAsync(token);
        }
    }
}
#endif
