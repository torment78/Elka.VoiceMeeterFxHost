using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Elka.VoiceMeeterFxHost.App;

internal sealed class RemoteServer : IDisposable
{
    private static readonly Guid ProcessSession = Guid.NewGuid();
    private readonly RemoteSettings _settings;
    private readonly IRemoteHost _host;
    private readonly RemoteAdapter _adapter;
    private readonly TcpListener _tcp;
    private readonly Socket _udp = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    private readonly ConcurrentDictionary<Guid, RemotePeer> _peers = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly X509Certificate2 _certificate;
    private readonly string _version = typeof(RemoteServer).Assembly.GetName().Version!.ToString();
    private int _stopping;
    internal readonly string Session = ProcessSession.ToString("D");
    internal readonly string Fingerprint;
    internal int Port => ((IPEndPoint)_tcp.LocalEndpoint).Port;
    internal int DiscoveryPort => ((IPEndPoint)_udp.LocalEndPoint!).Port;
    internal IPAddress Address => _adapter.Address;
    internal Task SecureEditor(SslStream stream, CancellationToken ct) => Secure(stream, _certificate, ct);
    internal RemoteDevice PairedDevice(RemotePeer peer) =>
        !peer.Stop.IsCancellationRequested && _settings.Devices.FirstOrDefault(d => d.Id == peer.Device) is { } device
            ? device : throw new RemoteFault("UNAUTHORIZED", "Pair the device again.");
    internal IEnumerable<RemotePeer> Subscribers => _peers.Values.Where(p => p.Subscribed && !p.Stop.IsCancellationRequested);

    internal RemoteServer(RemoteSettings settings, RemoteOptions options, IRemoteHost host)
    {
        _adapter = RemoteAdapter.Available().FirstOrDefault(x => x.Address.ToString() == options.Address)
            ?? throw new InvalidOperationException("Select an available private IPv4 interface.");
        _host = host;
        _settings = settings;
        _tcp = new(_adapter.Address, options.ControlPort);
        _certificate = settings.Certificate();
        Fingerprint = _certificate.GetCertHashString(HashAlgorithmName.SHA256);
        try
        {
            _tcp.ExclusiveAddressUse = true;
            _tcp.Start(8);
            _udp.ExclusiveAddressUse = true;
            _udp.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
            // Windows delivers broadcasts on a wildcard bind. Restrict that bind in Winsock
            // before receiving, then verify the packet interface and peer subnet as well.
            var local = IPAddress.IsLoopback(_adapter.Address);
            if (!local)
            {
                _udp.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)28, 1); // IP_IFLIST
                _udp.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)29, _adapter.Index); // IP_ADD_IFLIST
            }
            _udp.Bind(new IPEndPoint(local ? _adapter.Address : IPAddress.Any, options.DiscoveryPort));
        }
        catch
        {
            _udp.Dispose();
            _tcp.Stop();
            _certificate.Dispose();
            throw;
        }
        _settings.Changed += DisconnectRevoked;
        _ = Task.Run(Discover);
        _ = Task.Run(Accept);
        _ = Task.Run(Heartbeat);
    }

    private object Info() => new
    {
        hostId = _settings.HostId, sessionId = Session, hostName = Environment.MachineName, hostVersion = _version,
        controlPort = Port, address = _adapter.Address.ToString(), mixerType = _host.MixerType, mixerReady = _host.MixerReady,
        capabilities = _host.Capabilities, tls = true, certificateSha256 = Fingerprint
    };

    private static bool BadMessage(Exception ex) =>
        ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or InvalidDataException;

    private async Task Discover()
    {
        var buffer = new byte[1024];
        var ct = _lifetime.Token;
        var budget = new RateBudget(20);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var msg = await _udp.ReceiveMessageFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), ct);
                if (!_adapter.Allows(((IPEndPoint)msg.RemoteEndPoint).Address) ||
                    msg.PacketInformation.Interface != _adapter.Index || !budget.Allow() ||
                    msg.SocketFlags.HasFlag(SocketFlags.Truncated)) continue;
                var request = RemoteRequest.Parse(buffer.AsSpan(0, msg.ReceivedBytes));
                if (request.Type == "HOST_DISCOVER")
                    await _udp.SendToAsync(RemoteRequest.Encode("HOST_INFO", request.Id, Info()), SocketFlags.None, msg.RemoteEndPoint, ct);
            }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (BadMessage(ex) || ex is SocketException) { }
        }
    }

    private sealed class RateBudget(int maximum)
    {
        private long _start;
        private int _used;
        public bool Allow()
        {
            long now = Environment.TickCount64;
            if (now - _start >= 1000) { _start = now; _used = 0; }
            return ++_used <= maximum;
        }
    }

    private async Task Accept()
    {
        var ct = _lifetime.Token;
        var attempts = new RateBudget(12);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _tcp.AcceptTcpClientAsync(ct);
                if (!_adapter.Allows(((IPEndPoint)client.Client.RemoteEndPoint!).Address) ||
                    !attempts.Allow() || _peers.Count >= 8 || ct.IsCancellationRequested)
                {
                    client.Dispose();
                    continue;
                }
                var peer = new RemotePeer { Address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address };
                _peers[peer.Connection] = peer;
                _ = Serve(client, peer);
            }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            catch (SocketException) { await Task.Delay(200); }
        }
    }

    internal static Task Secure(SslStream stream, X509Certificate2 certificate, CancellationToken token) =>
        stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            AllowRenegotiation = false
        }, token);

    private async Task Serve(TcpClient client, RemotePeer peer)
    {
        using var connection = client;
        using var stream = new SslStream(client.GetStream());
        var ct = peer.Stop.Token;
        Task writer = Task.CompletedTask;
        Task commands = Task.CompletedTask;
        try
        {
            client.NoDelay = true;
            peer.Stop.CancelAfter(TimeSpan.FromSeconds(8));
            await Secure(stream, _certificate, ct);
            writer = peer.Drain(stream);
            commands = DispatchCommands(peer);
            var rate = new RateBudget(160);
            var reads = new RateBudget(24);
            var programs = new RateBudget(2);
            while (!ct.IsCancellationRequested && !_lifetime.IsCancellationRequested)
            {
                var request = await RemoteRequest.Read(stream, ct);
                if (_lifetime.IsCancellationRequested) break;
                if (!rate.Allow()) { Error("RATE_LIMIT", "Too many requests."); break; }
                if (request.Type == "HOST_INFO")
                {
                    peer.Send("HOST_INFO", request.Id, Info());
                    continue;
                }
                if (request.Text("sessionId") != Session) { Error("STALE_SESSION", "Discover this host again."); break; }
                if (peer.Device == null)
                {
                    if (request.Type != "HOST_AUTH" || _settings.Authenticate(request.Text("pairingCode"),
                        request.Text("deviceName"), request.Text("deviceId"), request.Text("token")) is not { } auth)
                    {
                        Error("UNAUTHORIZED", "Authentication required.");
                        break;
                    }
                    peer.Device = auth.Device;
                    if (!Authorized(peer)) break;
                    peer.Send("ACK", request.Id, new { sessionId = Session, deviceId = auth.Device, token = auth.Token, host = Info() });
                }
                else
                {
                    if (!Authorized(peer)) break;
                    if ((request.Type is "FX_LIST" or "FX_GET_PARAMETERS" or "FX_GET_PRESETS" && !reads.Allow()) ||
                        (request.Type == "FX_SET_PRESET" && !programs.Allow()))
                    {
                        Error("RATE_LIMIT", "Retry next second.");
                        continue;
                    }
                    try
                    {
                        switch (request.Type)
                        {
                            case "HOST_SUBSCRIBE":
                                peer.Subscribed = true;
                                peer.Send("ACK", request.Id, new { revision = _host.Revision });
                                break;
                            case "HOST_HEARTBEAT":
                                peer.Send("ACK", request.Id, new { sessionId = Session });
                                break;
                            default:
                                // Keep reading while a plugin or WPF is busy. The bounded
                                // inbox applies backpressure rather than losing button-up.
                                await peer.Commands.Writer.WriteAsync(request, ct);
                                break;
                        }
                    }
                    catch (RemoteFault ex) { Error(ex.Code, ex.Message); }
                    catch (Exception ex) when (BadMessage(ex)) { Error("INVALID_REQUEST", "Invalid request payload."); }
                    catch (Exception) when (!ct.IsCancellationRequested) { Error("UNAVAILABLE", "The host cannot complete this request."); }
                }
                peer.Stop.CancelAfter(TimeSpan.FromSeconds(4));
                void Error(string code, string message) => peer.Send("ERROR", request.Id, new { code, message });
            }
        }
        catch (Exception ex) when (BadMessage(ex) || ex is IOException or SocketException or AuthenticationException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            peer.Finish();
            try { await writer.WaitAsync(TimeSpan.FromMilliseconds(300)); }
            catch (Exception) { /* Socket lost or peer stopped reading. */ }
            peer.Stop.Cancel();
            try { await commands; }
            finally
            {
                if (_peers.TryRemove(peer.Connection, out _)) _host.Disconnected(peer);
            }
        }
    }

    private async Task DispatchCommands(RemotePeer peer)
    {
        try
        {
            await foreach (var request in peer.Commands.Reader.ReadAllAsync(peer.Stop.Token))
            {
                if (peer.Finished || _lifetime.IsCancellationRequested || !Authorized(peer)) break;
                void Error(string code, string message) =>
                    peer.ReplyToBatch(request, "ERROR", _ => new { code, message });
                try { await _host.Command(peer, request); }
                catch (Exception) when (peer.Stop.IsCancellationRequested) { break; }
                catch (RemoteFault ex) { Error(ex.Code, ex.Message); }
                catch (Exception ex) when (BadMessage(ex)) { Error("INVALID_REQUEST", "Invalid request payload."); }
                catch (Exception) { Error("UNAVAILABLE", "The host cannot complete this request."); }
            }
        }
        catch (OperationCanceledException) when (peer.Stop.IsCancellationRequested) { }
    }

    private bool Authorized(RemotePeer peer) => _settings.Devices.Any(d => d.Id == peer.Device) && !peer.Stop.IsCancellationRequested;
    private void DisconnectRevoked()
    {
        foreach (var peer in _peers.Values)
            if (peer.Device != null && !Authorized(peer)) peer.Stop.Cancel();
    }

    private async Task Heartbeat()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token))
                foreach (var peer in _peers.Values)
                    if (peer.Device != null) peer.Send("HOST_HEARTBEAT", null, new { sessionId = Session, revision = _host.Revision,
                        mixerReady = _host.MixerReady });
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0) return;
        _settings.Changed -= DisconnectRevoked;
        _settings.StopPairing();
        _lifetime.Cancel();
        _tcp.Stop();
        _udp.Dispose();
        foreach (var peer in _peers.Values)
        {
            if (peer.Device != null) peer.Send("HOST_SHUTDOWN", null, new { sessionId = Session });
            peer.Finish();
            peer.Stop.CancelAfter(300);
        }
        _certificate.Dispose();
    }
}
