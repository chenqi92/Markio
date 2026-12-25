using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Markio.Text;

namespace Markio;

/// <summary>服务器的一张证书，拿来给人看。</summary>
/// <param name="Fingerprint">整张证书的 SHA-256，写成 <c>AB:CD:…</c>，NAS 的后台上显示的就是它。</param>
/// <param name="Hosts">写给哪几个主机名的。</param>
public sealed record ServerCertificate(string Fingerprint, DateTimeOffset From, DateTimeOffset Until, string Name, Values<string> Hosts)
{
    /// <summary>公钥的散列。续期多半换证书不换公钥。</summary>
    internal string Key { get; init; } = "";

    internal static ServerCertificate Of(X509Certificate2 one)
    {
        List<string> hosts;
        try
        {
            hosts = [.. one.Extensions.OfType<X509SubjectAlternativeNameExtension>().SelectMany(names => names.EnumerateDnsNames().Concat(names.EnumerateIPAddresses().Select(address => address.ToString()))).Distinct()];
        }
        catch (CryptographicException)
        {
            // 写坏了的，看不出是给谁的。
            hosts = [];
        }
        return new ServerCertificate(Marked(one.GetCertHash(HashAlgorithmName.SHA256)), one.NotBefore.ToUniversalTime(), one.NotAfter.ToUniversalTime(), one.GetNameInfo(X509NameType.SimpleName, forIssuer: false), [.. hosts])
        {
            Key = Convert.ToHexString(SHA256.HashData(one.PublicKey.ExportSubjectPublicKeyInfo())),
        };
    }

    private static string Marked(byte[] hash) => BitConverter.ToString(hash).Replace('-', ':');
}

/// <summary>系统不信对面的证书，连接已经断开，账号密码都没有发出去。认不认由人定，认了用 <see cref="ILibrary.Trust"/>。</summary>
/// <param name="Known">以前认的那一张。有它就是换了证书，新旧要并排给人看。</param>
/// <param name="Reasons">系统为什么不信。</param>
public sealed record CertificateQuestion(string Host, int Port, ServerCertificate Now, ServerCertificate? Known, Values<string> Reasons)
{
    public bool IsChanged => Known is not null;

    /// <summary>主机加端口，默认的端口不写。</summary>
    public string Address => Port == 443 ? Host : $"{Host}:{Port}";
}

/// <summary>人点过头的证书，照主机加端口记着，存成 <c>home</c> 里的一个小文件。只在系统不信的时候才用得上。</summary>
internal sealed class Vouched(string home)
{
    /// <param name="IsAsked">人点过头的。不是的话，是系统信过的那一张：以后忽然不信了，才知道是换过的。</param>
    internal sealed record Voucher(string Fingerprint, string Key, DateTimeOffset From, DateTimeOffset Until, string Name, IReadOnlyList<string> Hosts, bool IsAsked)
    {
        public ServerCertificate Shown => new(Fingerprint, From, Until, Name, [.. Hosts]) { Key = Key };
    }

    private const string Book = "certificates.json";
    private readonly Lock gate = new();
    private Dictionary<string, Voucher>? all;

    private Dictionary<string, Voucher> All
    {
        get
        {
            if (all is not null) return all;
            try
            {
                var file = Path.Combine(home, Book);
                all = File.Exists(file) ? JsonSerializer.Deserialize(Disk.Read(file, "认过的证书"), Shapes.Default.DictionaryStringVoucher) : null;
            }
            catch (Exception error) when (error is JsonException or Trouble)
            {
                // 读不出来的就当没认过，会再问一次。
            }
            return all ??= [];
        }
    }

    private static string At(string host, int port) => $"{host.ToLowerInvariant()}:{port}";

    private void Put(string at, ServerCertificate one, bool isAsked)
    {
        All[at] = new Voucher(one.Fingerprint, one.Key, one.From, one.Until, one.Name, [.. (IEnumerable<string>)one.Hosts], isAsked);
        Save();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(home);
            new Folder(home, hasWindowsRules: false).Overwrite(JsonSerializer.SerializeToUtf8Bytes(All, Shapes.Default.DictionaryStringVoucher), Book);
        }
        catch (Trouble)
        {
            // 写不进去的，这次打开期间还记得。
        }
    }

    /// <summary>这一张放不放行。放行的返回空的，不放行的返回要问人的。</summary>
    public CertificateQuestion? Judge(string host, int port, X509Certificate2 certificate, SslPolicyErrors errors, X509Chain? chain)
    {
        var (now, at) = (ServerCertificate.Of(certificate), At(host, port));
        lock (gate)
        {
            var known = All.GetValueOrDefault(at);
            if (errors == SslPolicyErrors.None)
            {
                // 系统信的不用问，只记下是哪一张。
                if (known is not { IsAsked: false } || known.Fingerprint != now.Fingerprint) Put(at, now, isAsked: false);
                return null;
            }
            if (known is { IsAsked: true })
            {
                if (known.Fingerprint == now.Fingerprint) return null;
                if (known.Key == now.Key)
                {
                    Put(at, now, isAsked: true);
                    return null;
                }
            }
            // 系统信过的同一张，现在过期了，不算换。
            var old = known?.Fingerprint == now.Fingerprint ? null : known?.Shown;
            return new CertificateQuestion(host, port, now, old, [.. Why(certificate, errors, chain)]);
        }
    }

    private static IEnumerable<string> Why(X509Certificate2 one, SslPolicyErrors errors, X509Chain? chain)
    {
        if (DateTime.UtcNow > one.NotAfter.ToUniversalTime()) yield return "已经过期";
        else if (DateTime.UtcNow < one.NotBefore.ToUniversalTime()) yield return "还没到开始用的时候";
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)) yield return "不是写给这个主机名的";
        if (!errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors)) yield break;
        if (one.SubjectName.RawData.AsSpan().SequenceEqual(one.IssuerName.RawData)) yield return "是它自己签的";
        else if (chain?.ChainStatus.Any(status => status.Status is X509ChainStatusFlags.PartialChain or X509ChainStatusFlags.UntrustedRoot) == true) yield return "签发它的机构系统不认";
    }

    /// <summary>就认这一张。</summary>
    public void Accept(CertificateQuestion question)
    {
        lock (gate) Put(At(question.Host, question.Port), question.Now, isAsked: true);
    }

    /// <summary>没有哪一处还连着它了。</summary>
    public void Forget(string host, int port)
    {
        lock (gate) if (All.Remove(At(host, port))) Save();
    }

    /// <summary>自己填地址的几种才让人认。几家固定的，证书不对就是真的有问题。</summary>
    public static bool MayAsk(Origin origin) => origin switch
    {
        Origin.WebDav or Origin.S3 => true,
        Origin.Git git => GitAddress.Read(git.Address) is { } read && !GitHost.IsPublic(new Uri(read.Address).Host),
        _ => false,
    };

    /// <summary>这一处来源连的是哪台主机的哪个端口。</summary>
    public static (string Host, int Port)? DoorOf(Origin origin)
    {
        var text = origin switch { Origin.WebDav dav => dav.Address, Origin.S3 s3 => s3.Endpoint, Origin.Git git => GitAddress.Read(git.Address)?.Address, _ => null };
        return Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var url) && url.Scheme == "https" ? (url.Host, url.Port) : null;
    }
}
