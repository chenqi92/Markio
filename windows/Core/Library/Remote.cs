using System.Text.Json.Serialization;

namespace Markio;

/// <summary>对面某个文件的一版。</summary>
/// <param name="Tag">去掉引号外面 <c>W/</c> 的 ETag。</param>
/// <param name="IsSettled">内容再变，标记一定跟着变。只有时间和大小、又是十秒内写的，不敢这么说。</param>
/// <param name="Hash">对面算好的内容散列，信得过的才给：和 <see cref="IRemote.HashOf"/> 算的一样就不用取。只在这一趟里用，不进账本。</param>
internal sealed record RemoteVersion(string? Tag = null, bool IsWeak = false, long Size = -1, DateTimeOffset? Modified = null, bool IsSettled = false, string? Hash = null)
{
    /// <summary>说不清是哪一版，下次一定要读出来比。</summary>
    public static readonly RemoteVersion Unknown = new();

    /// <summary>能放进 If-Match 的。</summary>
    public string? Condition => IsWeak ? null : Tag;

    public bool IsSame(RemoteVersion other)
    {
        if (Tag is not null && other.Tag is not null) return Tag == other.Tag && (Size < 0 || other.Size < 0 || Size == other.Size);
        return Tag == other.Tag && Size >= 0 && Size == other.Size && Modified is not null && Modified == other.Modified;
    }
}

internal sealed record RemoteFile(string Path, RemoteVersion Version);

internal sealed class RemoteListing
{
    public List<RemoteFile> Files { get; } = [];

    /// <summary>没列成的文件夹、说不清的文件，和原因。那里面的不能当成没有了。</summary>
    public Dictionary<string, string> Unseen { get; } = Paths.Table<string>();

    /// <summary>这次没打开的文件夹。里面有什么说不上来。</summary>
    public HashSet<string> Closed { get; } = Paths.Set();

    /// <summary>该看的都看到了，<see cref="Unseen"/> 里只有说好不碰的：链接、快捷方式、名字放不下的。</summary>
    public bool IsWhole { get; init; }

    /// <summary>名字只差大小写的是同一个。</summary>
    public bool IsCaseBlind { get; init; }

    public string? Why(string path)
    {
        foreach (var (hidden, why) in Unseen)
        {
            if (hidden.Length == 0 || (IsCaseBlind ? Paths.IsInside(path.ToUpperInvariant(), hidden.ToUpperInvariant()) : Paths.IsInside(path, hidden))) return why;
        }
        return null;
    }
}

/// <summary>对面会什么，连接时实测出来的。</summary>
internal sealed record RemoteTraits
{
    /// <summary>写的时候认版本条件，两台设备同时写也只有一台写得进去。</summary>
    public bool GuardsWrites { get; init; }
    public bool GuardsRemoval { get; init; }
    public bool CanMove { get; init; }

    /// <summary>换名字时，新名字上已经有东西就不动。</summary>
    public bool GuardsNewMove { get; init; }

    /// <summary>换名字时，认得“新名字上还是这一版才换”。</summary>
    public bool GuardsMove { get; init; }

    /// <summary>写完给的标记和列目录时的一样，不用再问一遍。</summary>
    public bool TellsTag { get; init; }

    /// <summary>有时要直接往原来的位置写，断了可能只剩前半截。</summary>
    public bool MayTear { get; init; }

    /// <summary>S3 的桶名要放在主机名里。</summary>
    public bool IsHostStyle { get; init; }

    /// <summary>写、删、改名先攒着，一趟做完再一起推过去。</summary>
    public bool IsBatched { get; init; }

    /// <summary>能先写到旁边，再在对面核对过版本以后换上去。</summary>
    public bool CanSwap(RemoteVersion? old) => CanMove && (old is null ? GuardsNewMove : GuardsMove && old.Condition is not null);

    /// <summary>盖掉 <paramref name="old"/> 这一版的时候，别人插不进来。</summary>
    public bool Guards(RemoteVersion? old) => CanSwap(old) || GuardsWrites && (old is null || old.Condition is not null);

    /// <summary>写好的这一版，没看过它的人盖不掉、也删不掉。不然过一会儿还得回头看。</summary>
    public bool Protects(RemoteVersion version) => version.Condition is not null && Guards(version) && GuardsRemoval;
}

/// <summary>同步的另一头。</summary>
internal interface IRemote
{
    /// <summary>服务器、位置、账号拼在一起。变了就不能拿以前的记录来对。</summary>
    string Identity { get; }

    /// <summary>连上试一遍。<paramref name="isWriting"/> 是要不要连写也试。</summary>
    Task<RemoteTraits> Probe(bool isWriting, CancellationToken cancel);

    /// <summary>以前试出来的，这次直接用。</summary>
    void Recall(RemoteTraits traits) { }

    /// <summary>目录、问到了哪里这些记在账本里，下次不用从头问。</summary>
    /// <param name="isWriting">这一处往不往里写。</param>
    void Use(Ledger ledger, bool isWriting) { }

    /// <summary>文件要么整个在，要么不在，取来的也核对过：不会有只传了一半的。</summary>
    bool IsExact => false;

    /// <summary>两个位置上的标记一样，就是同一份内容：挪过地方的不用取也认得出。</summary>
    bool HasOwnTags => false;

    /// <summary>名字只差大小写的，放不下两个。</summary>
    bool IsCaseBlind => false;

    /// <summary>文件夹那一段照对面已经有的大小写写。</summary>
    string Spell(string path) => path;

    /// <summary>这个文件不能传的原因，不用读内容就知道。</summary>
    Trouble? Objection(string path, long size) => null;

    /// <summary>照对面的办法算出来的散列。不会算的是空的。</summary>
    string? HashOf(byte[] data) => null;

    /// <summary>连上以后才知道的补全了的来源，名单里记这一份。</summary>
    Origin? Settled => null;

    /// <summary>拿不到、看不懂都要报错，绝不能给一份空的。</summary>
    Task<RemoteListing> List(CancellationToken cancel);

    /// <summary><paramref name="listed"/> 是列目录时看到的那一版，对得上就不用再问。</summary>
    Task<(byte[] Data, RemoteVersion Version)> Read(string path, RemoteVersion? listed, CancellationToken cancel);

    /// <summary>单独问一个。没有就是空的。</summary>
    Task<RemoteVersion?> Look(string path, CancellationToken cancel);

    /// <summary>
    /// <paramref name="old"/> 是要盖掉的那一版，空的是新建。报 <see cref="Refused"/> 以外的错时，写成没写成都有可能。
    /// </summary>
    Task<RemoteVersion> Write(byte[] data, string path, RemoteVersion? old, RemoteTraits traits, CancellationToken cancel);

    Task Remove(string path, RemoteVersion version, RemoteTraits traits, CancellationToken cancel);

    /// <summary>返回换了名字以后是哪一版，问不准的是 <see cref="RemoteVersion.Unknown"/>。</summary>
    Task<RemoteVersion> Move(string from, string to, RemoteVersion version, RemoteTraits traits, CancellationToken cancel);
}

/// <summary>
/// 攒着的那一种。<see cref="IRemote.Write"/>、<see cref="IRemote.Remove"/>、<see cref="IRemote.Move"/> 只放进篮子，版本当场就知道；
/// <see cref="Submit"/> 才真的写过去，要么全成，要么一样都没动。
/// </summary>
/// <remarks>版本的标记是照内容算的：内容一样，标记就一样。</remarks>
internal interface IBatching : IRemote
{
    /// <summary>这一趟看到的是哪一次写完以后的样子。</summary>
    string? Head { get; }

    /// <summary>对面写明了不要的。已经在对面的照常同步。</summary>
    bool Ignores(string path);

    /// <summary>接下来要取哪些、照什么先后，好合在一起要。</summary>
    void Expect(IEnumerable<RemoteFile> files);

    /// <summary>篮子里攒了多少字节。</summary>
    long Load { get; }

    /// <summary>其中这个位置上的有多少。内容对面已经有的是零。</summary>
    long Weight(string path);

    void Drop();

    /// <summary>推过去。对面明说整个不收的（没有权限、太大）抛 <see cref="Refused"/>。</summary>
    Task<GitVerdict> Submit(CancellationToken cancel);

    /// <summary>推成了，从现在起照新的样子算。和记账放在一个事务里。</summary>
    void Accept();
}

internal static class Remotes
{
    /// <summary>本机的没有另一头。地址看不懂的说清楚。</summary>
    /// <param name="key">令牌要换的，一处来源得一直用同一个。</param>
    public static IRemote? Remote(this Origin origin, string secret, ITransport transport, Key? key = null) => origin switch
    {
        Origin.Git git => new GitRemote(git, key ?? new Key(secret, new SignIn(transport)), transport),
        Origin.OneDrive one => new OneDrive(one, key ?? new Key(secret, new SignIn(transport)), transport),
        Origin.Dropbox box => new Dropbox(box, key ?? new Key(secret, new SignIn(transport)), transport),
        Origin.Baidu baidu => new BaiduRemote(baidu, key ?? new Key(secret, new SignIn(transport)), transport),
        Origin.Alipan ali => new AlipanRemote(ali, key ?? new Key(secret, new SignIn(transport)), transport),
        Origin.Peer peer => new WebDav(PeerDavAddress(peer.Address), "", "", transport, customIdentity: $"peer://{peer.Spki.ToLowerInvariant()}", peerTemplate: peer),
        // 登录来的那一整份里有能一直换新的令牌，绝不能当成密码送给别的服务器。
        Origin.WebDav or Origin.S3 when Grant.Of(secret) is not null => throw Tokens.Elsewhere(),
        Origin.WebDav dav => new WebDav(Address(dav.Address), dav.User, secret, transport),
        Origin.S3 s3 => new S3(Address(s3.Endpoint), s3.Region, s3.Bucket, s3.Prefix, s3.KeyId, secret, transport),
        _ => null,
    };

    private static Uri Address(string text)
    {
        // 中文路径没编码也认，编码好的原样留着。
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") || url.Host.Length == 0)
        {
            throw new Trouble(TroubleCode.BadServer, "服务器的地址不对，要写全，像 https://nas.example.com/dav/");
        }
        // 地址会原样存在名单里，密码不能跟着进去。
        return url.UserInfo.Length == 0 ? url : throw new Trouble(TroubleCode.BadServer, "地址里不要带账号和密码，单独填");
    }

    public static Uri PeerDavAddress(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) throw new Trouble(TroubleCode.BadServer, "要填对面设备的地址和端口");
        var withScheme = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : $"https://{trimmed}";
        if (!Uri.TryCreate(withScheme, UriKind.Absolute, out var url) || url.Scheme != "https" || url.Host.Length == 0 || url.UserInfo.Length > 0)
        {
            throw new Trouble(TroubleCode.BadServer, "设备地址不对，像 192.168.1.18:48721");
        }
        var basePart = url.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        if (url.AbsolutePath is "" or "/") return new Uri($"{basePart.TrimEnd('/')}/dav/");
        return new Uri(basePart.EndsWith('/') ? basePart : $"{basePart}/");
    }
}

/// <summary>存成文字的几样东西。写明了有哪些，裁剪过的应用里也认得。</summary>
[JsonSourceGenerationOptions(WriteIndented = true, IgnoreReadOnlyProperties = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(RemoteTraits))]
[JsonSerializable(typeof(GitRemote.Home))]
[JsonSerializable(typeof(Roster.Page))]
[JsonSerializable(typeof(Rescue))]
[JsonSerializable(typeof(List<Star>))]
[JsonSerializable(typeof(List<Marks.Visited>))]
[JsonSerializable(typeof(Session))]
[JsonSerializable(typeof(Dictionary<string, Vouched.Voucher>))]
[JsonSerializable(typeof(List<PairedPeer>))]
internal sealed partial class Shapes : JsonSerializerContext;
