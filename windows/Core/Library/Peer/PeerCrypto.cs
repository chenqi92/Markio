using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Markio;

/// <summary>双向 TLS 六位数字短认证码（先承诺、后亮牌）与指纹计算。</summary>
public static class PeerSAS
{
    /// <summary>客户端先承诺：<c>SHA256("pair-v1" || spkiB || spkiA || Nb)</c>（小写十六进制）。</summary>
    public static string Commit(ReadOnlySpan<byte> clientSpki, ReadOnlySpan<byte> serverSpki, ReadOnlySpan<byte> clientNonce)
    {
        var buf = new byte[7 + clientSpki.Length + serverSpki.Length + clientNonce.Length];
        "pair-v1"u8.CopyTo(buf);
        var pos = 7;
        clientSpki.CopyTo(buf.AsSpan(pos));
        pos += clientSpki.Length;
        serverSpki.CopyTo(buf.AsSpan(pos));
        pos += serverSpki.Length;
        clientNonce.CopyTo(buf.AsSpan(pos));
        return Convert.ToHexStringLower(SHA256.HashData(buf));
    }

    /// <summary>两边算同一个六位数字：<c>uint64_be(SHA256("pair-v1-code" || spkiA || spkiB || Na || Nb)[0..8]) mod 1_000_000</c>。</summary>
    public static string Code(ReadOnlySpan<byte> serverSpki, ReadOnlySpan<byte> clientSpki, ReadOnlySpan<byte> serverNonce, ReadOnlySpan<byte> clientNonce)
    {
        var buf = new byte[12 + serverSpki.Length + clientSpki.Length + serverNonce.Length + clientNonce.Length];
        "pair-v1-code"u8.CopyTo(buf);
        var pos = 12;
        serverSpki.CopyTo(buf.AsSpan(pos));
        pos += serverSpki.Length;
        clientSpki.CopyTo(buf.AsSpan(pos));
        pos += clientSpki.Length;
        serverNonce.CopyTo(buf.AsSpan(pos));
        pos += serverNonce.Length;
        clientNonce.CopyTo(buf.AsSpan(pos));
        var hash = SHA256.HashData(buf);
        var value = BinaryPrimitives.ReadUInt64BigEndian(hash.AsSpan(0, 8)) % 1_000_000UL;
        return value.ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>公钥 SPKI 的 SHA-256（64 位小写十六进制）。</summary>
    public static string SpkiFingerprint(ReadOnlySpan<byte> spki) => Convert.ToHexStringLower(SHA256.HashData(spki));

    /// <summary>给人看的分组六位码，如 <c>042 819</c>。</summary>
    public static string Grouped(string code) => code.Length == 6 ? $"{code[..3]} {code[3..]}" : code;

    /// <summary>常量时间比对两串十六进制承诺或指纹，避免按字节早退。</summary>
    public static bool ConstantTimeEquals(string a, string b)
    {
        var ab = Encoding.UTF8.GetBytes(a.ToLowerInvariant());
        var bb = Encoding.UTF8.GetBytes(b.ToLowerInvariant());
        return ab.Length > 0 && ab.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ab, bb);
    }

    public static byte[] RandomNonce() => RandomNumberGenerator.GetBytes(32);

    public static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(bytes);

    public static byte[]? FromHex(string text)
    {
        var clean = text.Trim();
        if (clean.Length % 2 != 0) return null;
        try
        {
            return Convert.FromHexString(clean);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>扫码或粘贴连接码：<c>com.welape.markio://connect?kind=…</c>。</summary>
public abstract record ConnectLink
{
    public const string Scheme = "com.welape.markio";

    public abstract string UrlString { get; }

    public sealed record Peer(string Host, string Spki, string Ticket = "") : ConnectLink
    {
        public override string UrlString
        {
            get
            {
                var fields = new List<(string, string)>(4)
                {
                    ("kind", "peer"),
                    ("host", Host),
                    ("spki", Spki.ToLowerInvariant()),
                };
                if (Ticket.Length > 0) fields.Add(("ticket", Ticket));
                return $"{Scheme}://connect?{Tokens.Form([.. fields])}";
            }
        }
    }

    public sealed record WebDav(string Address, string User = "") : ConnectLink
    {
        public override string UrlString
        {
            get
            {
                var fields = new List<(string, string)>(3)
                {
                    ("kind", "webdav"),
                    ("url", Address),
                };
                if (User.Length > 0) fields.Add(("user", User));
                return $"{Scheme}://connect?{Tokens.Form([.. fields])}";
            }
        }
    }

    public static ConnectLink? Parse(string raw)
    {
        var trimmed = raw.Trim();
        var q = trimmed.IndexOf('?');
        if (q < 0 || trimmed.Contains('#')) return null;
        var head = trimmed[..q];
        if (!head.Equals($"{Scheme}://connect", StringComparison.OrdinalIgnoreCase) &&
            !head.Equals($"{Scheme}://connect/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var rawQuery = trimmed[(q + 1)..];
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = Percent.Decode(part[..eq]);
            var val = Percent.Decode(part[(eq + 1)..]);
            if (key is null || val is null) return null;
            map[key] = val;
        }
        return map.GetValueOrDefault("kind") switch
        {
            "peer" => ParsePeer(map),
            "webdav" => ParseWebDav(map),
            _ => null,
        };

        static Peer? ParsePeer(Dictionary<string, string> map)
        {
            if (map.GetValueOrDefault("host")?.Trim() is not { Length: > 0 } host || !IsValidHostPort(host)) return null;
            if (map.GetValueOrDefault("spki")?.Trim().ToLowerInvariant() is not { Length: 64 } spki || PeerSAS.FromHex(spki) is not { Length: 32 }) return null;
            return new Peer(host, spki, map.GetValueOrDefault("ticket") ?? "");
        }

        static WebDav? ParseWebDav(Dictionary<string, string> map)
        {
            if (map.GetValueOrDefault("url")?.Trim() is not { Length: > 0 } addr) return null;
            if (!Uri.TryCreate(addr, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.UserInfo.Length > 0) return null;
            return new WebDav(addr, map.GetValueOrDefault("user")?.Trim() ?? "");
        }
    }

    public static bool IsValidHostPort(string hostPort)
    {
        if (string.IsNullOrEmpty(hostPort) || hostPort.Any(char.IsWhiteSpace) || hostPort.Contains('/') || hostPort.Contains('@') || hostPort.Contains('?'))
        {
            return false;
        }
        if (hostPort.StartsWith('['))
        {
            var close = hostPort.IndexOf(']');
            if (close <= 1 || close + 2 > hostPort.Length || hostPort[close + 1] != ':') return false;
            return int.TryParse(hostPort.AsSpan(close + 2), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535;
        }
        var colon = hostPort.LastIndexOf(':');
        if (colon <= 0 || hostPort.IndexOf(':') != colon) return false;
        return int.TryParse(hostPort.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is >= 1 and <= 65535;
    }
}

/// <summary>已配对的一台设备。</summary>
public sealed record PairedPeer(string Spki, string Name, DateTimeOffset Added);

/// <summary>正本端直连服务当前状态快照，供界面展示二维码、六位码、冷却剩余秒数与已配对列表。</summary>
public sealed record PeerHostSnapshot(
    bool IsRunning = false,
    int Port = 0,
    string Spki = "",
    IReadOnlyList<string>? Addresses = null,
    string? QrLink = null,
    bool IsAcceptingPairing = false,
    string? PendingSession = null,
    string? PendingCode = null,
    string? PendingPeerName = null,
    int CooldownSeconds = 0,
    IReadOnlyList<PairedPeer>? Peers = null)
{
    public IReadOnlyList<string> HostAddresses => Addresses ?? [];
    public IReadOnlyList<PairedPeer> PairedPeers => Peers ?? [];
}

/// <summary>连接端发起配对后拿到的待核对六位码会话。</summary>
public sealed record PeerPairingSession(
    string Session,
    string Host,
    string ServerSpki,
    string ServerName,
    string PlaceName,
    string Code);

/// <summary>每台设备一份长期 ECDSA P-256 双向 TLS 身份证书，落在 <c>home/peer/device.pfx</c>。</summary>
internal sealed class DeviceIdentity : IDisposable
{
    private const string FolderName = "peer";
    private const string PfxFile = "device.pfx";

    public X509Certificate2 Certificate { get; }
    public byte[] SpkiBytes { get; }
    public string SpkiHex { get; }

    private DeviceIdentity(X509Certificate2 certificate, byte[] spkiBytes)
    {
        Certificate = certificate;
        SpkiBytes = spkiBytes;
        SpkiHex = PeerSAS.SpkiFingerprint(spkiBytes);
    }

    public void Dispose() => Certificate.Dispose();

    public static DeviceIdentity LoadOrCreate(string home)
    {
        var dir = Path.Combine(home, FolderName);
        Directory.CreateDirectory(dir);
        var pfxPath = Path.Combine(dir, PfxFile);

        if (File.Exists(pfxPath))
        {
            try
            {
                var pfxBytes = File.ReadAllBytes(pfxPath);
                var loaded = X509CertificateLoader.LoadPkcs12(pfxBytes, "", X509KeyStorageFlags.Exportable);
                var spki = loaded.PublicKey.ExportSubjectPublicKeyInfo();
                if (loaded.HasPrivateKey && spki.Length == 91)
                {
                    return new DeviceIdentity(loaded, spki);
                }
                loaded.Dispose();
            }
            catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
            {
                // 坏掉或打不开的重新生成一份。
            }
        }

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Markio Device", ecdsa, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")],
            critical: false));
        var now = DateTimeOffset.UtcNow;
        using var ephemeral = request.CreateSelfSigned(now.AddHours(-1), now.AddYears(20));
        // 导出成 PKCS#12 再通过 X509CertificateLoader 重新载入，保证 Windows SChannel 能拿到私钥句柄。
        var exported = ephemeral.Export(X509ContentType.Pfx, "");
        try
        {
            new Folder(dir, hasWindowsRules: false).Overwrite(exported, PfxFile);
        }
        catch (Trouble)
        {
        }
        var cert = X509CertificateLoader.LoadPkcs12(exported, "", X509KeyStorageFlags.Exportable);
        return new DeviceIdentity(cert, cert.PublicKey.ExportSubjectPublicKeyInfo());
    }
}
