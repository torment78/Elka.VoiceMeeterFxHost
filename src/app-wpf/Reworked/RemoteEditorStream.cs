using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Elka.VoiceMeeterFxHost.App;

internal readonly record struct EditorFormats(bool H264, bool Jpeg)
{
    internal static EditorFormats Read(JsonElement request)
    {
        bool video = false, jpeg = false;
        if (request.TryGetProperty("supportedTransports", out var formats) &&
            formats.ValueKind == JsonValueKind.Array && formats.GetArrayLength() <= 16)
        {
            foreach (var item in formats.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                video |= item.ValueEquals("H264_TLS");
                jpeg |= item.ValueEquals("JPEG_TLS");
            }
        }
        if (!video && !jpeg) throw new RemoteFault("UNSUPPORTED_TRANSPORT", "Offer H264_TLS or JPEG_TLS.");
        return new(video, jpeg);
    }
}

internal sealed class RemoteEditorStream : IDisposable
{
    private const string Dll = "ElkaVoiceMeeterFxHost.Native.dll";
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int ElkaFx_CaptureSupported();
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern nint ElkaFx_OpenEditorCapture(nint window, int pid, nint identity);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void ElkaFx_CloseEditorCapture(nint capture);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int ElkaFx_ReadEditorFrame(nint capture,
        [Out] byte[] bytes, int capacity, out int width, out int height);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ElkaFx_OpenEditorH264(int width, int height, int fps, out nint encoder, StringBuilder name, int chars);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern void ElkaFx_CloseEditorH264(nint encoder);
    [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)] private static extern int ElkaFx_ReadEditorH264(nint capture,
        nint encoder, [Out] byte[] bytes, int capacity, out int width, out int height);

    internal static bool Supported()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return false;
        try { return ElkaFx_CaptureSupported() == 1; }
        catch (Exception e) when (e is EntryPointNotFoundException or DllNotFoundException) { return false; }
    }

    internal readonly Guid Id = Guid.NewGuid();
    internal readonly RemotePeer Owner;
    internal readonly Guid Instance;
    internal readonly RemoteEditorTarget Target;
    internal readonly bool OpenedHere;
    internal volatile bool Streaming;
    private readonly RemoteServer _server;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop;
    private readonly string _ticket = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private readonly int _fps;
    private readonly EditorFormats _formats;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly object _inputGate = new();
    internal string? EncoderName { get; private set; }
    internal int EncoderError { get; private set; }
    private long _lastInput;
    private int _closed;

    internal RemoteEditorStream(RemoteServer server, RemotePeer owner, Guid instance, RemoteEditorTarget target, bool openedHere,
        int fps, EditorFormats formats)
    {
        _server = server;
        Owner = owner;
        Instance = instance;
        Target = target;
        OpenedHere = openedHere;
        _fps = fps;
        _formats = formats;
        _listener = new TcpListener(server.Address, 0) { ExclusiveAddressUse = true };
        _listener.Start(2);
        _stop = CancellationTokenSource.CreateLinkedTokenSource(owner.Stop.Token);
    }

    internal void Start(string requestId, Action<RemoteEditorStream, string?> ended)
    {
        var (width, height) = Target.Size();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        var ct = _stop.Token;
        _ = Task.Run(async () =>
        {
            nint encoder = 0;
            string? error = null;
            try
            {
                if (_formats.H264)
                {
                    var name = new StringBuilder(256);
                    EncoderError = ElkaFx_OpenEditorH264(width, height, _fps, out encoder, name, name.Capacity);
                    EncoderName = name.ToString();
                }
                if (ct.IsCancellationRequested) return;
                if (encoder == 0 && !_formats.Jpeg)
                {
                    Owner.Send("FX_EDITOR_ERROR", requestId, new { instanceId = Instance, code = "UNSUPPORTED_TRANSPORT",
                        message = "Hardware H.264 unavailable. Offer JPEG_TLS." });
                    return;
                }
                Owner.Send("FX_EDITOR_READY", requestId, new { editorSessionId = Id, instanceId = Instance, width, height,
                    transport = encoder != 0 ? "H264_TLS" : "JPEG_TLS", fps = _fps, streamPort = port, streamToken = _ticket });
                await Serve(encoder, ct);
            }
            catch (Exception) when (_stop.IsCancellationRequested) { }
            catch (RemoteFault ex) { error = ex.Code; }
            catch (Exception) { error = "STREAM_FAILED"; }
            finally
            {
                if (encoder != 0) ElkaFx_CloseEditorH264(encoder);
                Streaming = false;
                ended(this, error);
            }
        });
    }

    private async Task Serve(nint encoder, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var client = await _listener.AcceptTcpClientAsync(timeout.Token);
        _listener.Stop();
        if (!Equals(((IPEndPoint)client.Client.RemoteEndPoint!).Address, Owner.Address))
            throw new RemoteFault("UNAUTHORIZED", "Unexpected peer.");
        client.NoDelay = true;
        using var tls = new SslStream(client.GetStream());
        await _server.SecureEditor(tls, timeout.Token);
        var req = await RemoteRequest.Read(tls, timeout.Token);
        if (req.Type != "HOST_AUTH" || req.Text("sessionId") != _server.Session ||
            req.Text("editorSessionId") != Id.ToString() || req.Text("streamToken") is not { Length: 64 } ticket ||
            !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(ticket), Encoding.ASCII.GetBytes(_ticket)))
            throw new RemoteFault("UNAUTHORIZED", "Bad stream credential.");
        var capture = ElkaFx_OpenEditorCapture(Target.Window, Target.Pid, Target.Identity);
        if (capture == 0) throw new RemoteFault("CAPTURE_UNAVAILABLE", "No editor capture.");
        try
        {
            await RemoteRequest.Write(tls, RemoteRequest.Encode("ACK", req.Id, new { editorSessionId = Id }), timeout.Token);
            Streaming = true;
            await Frames(capture, encoder, tls, ct);
        }
        finally { ElkaFx_CloseEditorCapture(capture); }
    }

    // Each new size starts a fresh decoder. Never send an undecodable stream
    // if a driver emits length-prefixed AVC or keeps the headers out-of-band.
    internal static bool DecoderStart(ReadOnlySpan<byte> bytes)
    {
        bool sps = false, pps = false;
        for (int i = 2; i + 1 < bytes.Length; ++i)
        {
            if (bytes[i] != 1 || bytes[i - 1] != 0 || bytes[i - 2] != 0) continue;
            switch (bytes[i + 1] & 31)
            {
                case 7: sps = true; break;
                case 8: pps = true; break;
                case 5: return sps && pps;
                case 1: return false;
            }
        }
        return false;
    }

    private async Task Frames(nint capture, nint encoder, Stream stream, CancellationToken ct)
    {
        // One frame in flight; a slow receiver cannot build a video backlog.
        int previousWidth = 0, previousHeight = 0;
        uint sequence = 0;
        var header = new byte[16];
        byte[] pixels = [];
        using var jpeg = new MemoryStream();
        long changed = Environment.TickCount64;
        while (!ct.IsCancellationRequested)
        {
            long begin = Stopwatch.GetTimestamp();
            var (w, h) = Target.Size();
            if (w > 4096 || h > 4096 || w * h > 8847360) throw new RemoteFault("SIZE_LIMIT", "Editor too large.");
            int needed = encoder == 0 ? w * h * 4 : Math.Clamp(w * h * 2, 524288, 16777216);
            if (pixels.Length < needed) pixels = GC.AllocateUninitializedArray<byte>(needed);
            int result = encoder == 0
                ? ElkaFx_ReadEditorFrame(capture, pixels, pixels.Length, out int width, out int height)
                : ElkaFx_ReadEditorH264(capture, encoder, pixels, pixels.Length, out width, out height);
            if (encoder != 0 && result < 0 && result != -3)
            {
                EncoderError = result;
                throw new RemoteFault("ENCODER_FAILED", "Reopen using JPEG_TLS.");
            }
            if (result < 0 && result != -3) throw new RemoteFault("CAPTURE_LOST", "Capture unavailable.");
            if (result > 0)
            {
                if (width != previousWidth || height != previousHeight)
                {
                    if (encoder != 0 && !DecoderStart(pixels.AsSpan(0, result)))
                        throw new RemoteFault("ENCODER_FAILED", "Missing H.264 decoder configuration.");
                    Owner.Send("FX_EDITOR_RESIZED", null, new { editorSessionId = Id, width, height });
                    previousWidth = width;
                    previousHeight = height;
                }
                var payload = pixels.AsMemory(0, result);
                if (encoder == 0)
                {
                    var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
                    var image = new JpegBitmapEncoder { QualityLevel = 82 };
                    image.Frames.Add(BitmapFrame.Create(source));
                    jpeg.SetLength(0);
                    image.Save(jpeg);
                    if (jpeg.Length is < 1 or > 16777216) throw new RemoteFault("SIZE_LIMIT", "JPEG too large.");
                    payload = jpeg.GetBuffer().AsMemory(0, (int)jpeg.Length);
                }
                BinaryPrimitives.WriteUInt32BigEndian(header, (uint)payload.Length);
                BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), ++sequence);
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8), width);
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12), height);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await stream.WriteAsync(header, timeout.Token);
                await stream.WriteAsync(payload, timeout.Token);
                changed = Environment.TickCount64;
            }
            else if (sequence == 0 && Environment.TickCount64 - changed > 3000)
                throw new RemoteFault("NO_FRAMES", "This editor cannot be captured.");
            if (Environment.TickCount64 - Math.Max(changed, Interlocked.Read(ref _lastInput)) > 1500)
                await _wake.WaitAsync(200, ct);
            else
                await Task.Delay(Math.Max(1, (int)(1000d / _fps - Stopwatch.GetElapsedTime(begin).TotalMilliseconds)), ct);
        }
    }

    internal async Task Move(RemoteRequest req)
    {
        // Only the connection consumer waits, never the dispatcher. Usually the
        // previous move is already delivered. Bound the wait even for a hung VST.
        long deadline = Environment.TickCount64 + 250;
        while (Environment.TickCount64 < deadline)
        {
            lock (_inputGate)
                if (_closed != 0 || Owner.Finished || !Target.MoveQueued) break;
            await Task.Delay(2, Owner.Stop.Token).ConfigureAwait(false);
        }
        Input(req);
    }

    internal void Input(RemoteRequest req)
    {
        lock (_inputGate)
        {
            if (_closed != 0 || !Streaming || _stop.IsCancellationRequested || Owner.Finished)
                throw new RemoteFault("NOT_STREAMING", "Start streaming first.");
            Target.Input(req.Text("action") == "pointerMove" ? Owner.LatestDrag(req, Target.LastSequence) : req);
        }
        Interlocked.Exchange(ref _lastInput, Environment.TickCount64);
        if (_wake.CurrentCount == 0) _wake.Release();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _stop.Cancel();
        _listener.Stop();
        lock (_inputGate) Target.Release();
        _stop.Dispose();
    }
}
