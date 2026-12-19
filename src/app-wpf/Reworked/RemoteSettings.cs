using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Elka.VoiceMeeterFxHost.App;

internal sealed record RemoteAdapter(string Name, IPAddress Address, IPAddress Mask, int Index)
{
    public override string ToString() => $"{Name} / {Address}";

    private static bool Local(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b.Length == 4 && (b[0] is 10 or 127 || b[0] == 172 && b[1] is >= 16 and <= 31 ||
            b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254);
    }

    internal bool Allows(IPAddress other)
    {
        if (!Local(other)) return false;
        var a = BitConverter.ToUInt32(Address.GetAddressBytes());
        var b = BitConverter.ToUInt32(other.GetAddressBytes());
        return ((a ^ b) & BitConverter.ToUInt32(Mask.GetAddressBytes())) == 0;
    }

    internal static IEnumerable<RemoteAdapter> Available()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || !nic.Supports(NetworkInterfaceComponent.IPv4)) continue;
            var properties = nic.GetIPProperties();
            foreach (var ip in properties.UnicastAddresses)
                if (ip.Address.AddressFamily == AddressFamily.InterNetwork && Local(ip.Address))
                    yield return new(nic.Name, ip.Address, ip.IPv4Mask, properties.GetIPv4Properties().Index);
        }
    }
}

internal sealed record RemoteOptions(bool Enabled = false, string Address = "127.0.0.1",
    int DiscoveryPort = 6990, int ControlPort = 6991, bool Editors = false, int MaxEditors = 1,
    bool OffscreenEditors = true);

internal sealed record RemoteDevice(string Id, string Name, string Digest, bool AskBeforeEditor = false)
{
    public override string ToString() => $"{Name} ({Id[..8]})";
}

internal sealed class RemoteSettings
{
    private sealed record Data(Guid HostId, RemoteOptions Options, RemoteDevice[] Devices, byte[]? ProtectedCertificate);
    private readonly object _gate = new();
    private readonly string _file;
    private volatile Data _data;
    private byte[]? _pairHash;
    private long _expires;
    internal Guid HostId => _data.HostId;
    internal RemoteOptions Options => _data.Options;
    internal RemoteDevice[] Devices => _data.Devices;
    internal event Action? Changed;

    internal RemoteSettings(string directory)
    {
        _file = Path.Combine(directory, "remote-v1.json");
        _data = File.Exists(_file)
            ? JsonSerializer.Deserialize<Data>(File.ReadAllBytes(_file)) ?? throw new InvalidDataException()
            : new(Guid.NewGuid(), new(), [], null);
        if (_data.HostId == Guid.Empty || _data.Options is not { ControlPort: >= 1024 and <= 65535,
                DiscoveryPort: >= 1024 and <= 65535, MaxEditors: >= 1 and <= 8 } || _data.Devices == null ||
            _data.Devices.Any(d => d == null || !Guid.TryParse(d.Id, out _) || d.Digest?.Length != 64))
            throw new InvalidDataException("Invalid remote settings.");
    }

    private void Save(Data next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllBytes(_file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(next));
        File.Move(_file + ".tmp", _file, true);
        _data = next;
    }

    internal void Configure(RemoteOptions options)
    {
        lock (_gate) Save(_data with { Options = options });
    }

    internal X509Certificate2 Certificate()
    {
        lock (_gate)
        {
            if (_data.ProtectedCertificate == null)
            {
                using var rsa = RSA.Create(2048);
                var request = new CertificateRequest($"CN=VMFX-{HostId:N}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
                using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
                var pfx = cert.Export(X509ContentType.Pfx);
                try
                {
                    Save(_data with { ProtectedCertificate = ProtectedData.Protect(pfx, null, DataProtectionScope.CurrentUser) });
                }
                finally { CryptographicOperations.ZeroMemory(pfx); }
            }
            var bytes = ProtectedData.Unprotect(_data.ProtectedCertificate!, null, DataProtectionScope.CurrentUser);
            try { return new X509Certificate2(bytes, (string?)null, X509KeyStorageFlags.UserKeySet); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
    }

    private static byte[] Digest(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));

    internal string StartPairing()
    {
        lock (_gate)
        {
            var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            _pairHash = Digest(code);
            _expires = Environment.TickCount64 + 120000;
            return code;
        }
    }

    internal void StopPairing() { lock (_gate) _pairHash = null; }

    internal (string Device, string? Token)? Authenticate(string? pairingCode, string? name, string? id, string? token)
    {
        lock (_gate)
        {
            if (id != null && token?.Length == 64 && pairingCode == null)
            {
                var device = _data.Devices.FirstOrDefault(d => d.Id == id);
                if (device != null && CryptographicOperations.FixedTimeEquals(Digest(token), Convert.FromHexString(device.Digest)))
                    return (id, null);
            }
            if (_pairHash == null || Environment.TickCount64 >= _expires || _data.Devices.Length >= 32 ||
                pairingCode?.Length != 32 || name is not { Length: > 0 and <= 64 } || name.Any(char.IsControl) ||
                !CryptographicOperations.FixedTimeEquals(Digest(pairingCode), _pairHash)) return null;
            _pairHash = null;
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            id = Guid.NewGuid().ToString("D");
            Save(_data with { Devices = [.. _data.Devices, new(id, name, Convert.ToHexString(Digest(token)))] });
            Changed?.Invoke();
            return (id, token);
        }
    }

    internal void Revoke(string id)
    {
        lock (_gate) Save(_data with { Devices = _data.Devices.Where(d => d.Id != id).ToArray() });
        Changed?.Invoke();
    }

    internal void SetEditorApproval(string id, bool ask)
    {
        lock (_gate)
        {
            if (!_data.Devices.Any(d => d.Id == id && d.AskBeforeEditor != ask)) return;
            Save(_data with { Devices = _data.Devices.Select(d => d.Id == id ? d with { AskBeforeEditor = ask } : d).ToArray() });
        }
        Changed?.Invoke();
    }
}
