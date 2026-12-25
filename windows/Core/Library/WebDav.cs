using System.Collections.Concurrent;

namespace Markio;

/// <summary>WebDAV：NAS、Nextcloud、坚果云，和各种把网盘转成 WebDAV 的工具。</summary>
/// <remarks>这类服务器说的和做的常常不一样，所以只信实测（见 <see cref="Probe"/>）和写完以后的核对。</remarks>
internal sealed partial class WebDav : IRemote, IBrowsing
{
    public const string Draft = ".markio-tmp-";

    private readonly string home;
    private readonly Server server;
    private readonly Login login;
    private readonly string user;
    private readonly Origin.Peer? peerTemplate;

    /// <summary>确定有的文件夹，写新文件时不用再建。</summary>
    private readonly ConcurrentDictionary<string, bool> folders = new(Paths.It);

    /// <summary>列目录时同时问几个文件夹。</summary>
    private readonly int width;

    public string Identity { get; }

    public WebDav(Uri address, string user, string password, ITransport transport, int width = 4, string? customIdentity = null, Origin.Peer? peerTemplate = null)
    {
        (this.width, this.user, this.peerTemplate) = (width, user, peerTemplate);
        home = address.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        if (!home.EndsWith('/')) home += "/";
        Identity = customIdentity ?? $"webdav|{home}|{user}";
        login = new Login(user, password, address.Scheme == "https");
        server = new Server(new Uri(home), transport, login.Sign);
        post = PostOf(home);
    }

    // 请求

    private Uri Url(string path, bool isFolder = false) =>
        Percent.Exact(home + Percent.Encode(path) + (isFolder && path.Length > 0 ? "/" : "")) ?? throw new Trouble(TroubleCode.BadServer, "WebDAV 的地址不对");

    private async Task<HttpReply> Send(string method, Uri url, IReadOnlyDictionary<string, string> headers, byte[]? body, CancellationToken cancel)
    {
        var ask = new HttpAsk(method, url, IsDeaf ? headers : Named(headers), body);
        var reply = await server.Send(ask, cancel);
        return login.Learn(reply) ? await server.Send(ask, cancel) : reply;
    }

    private Task<HttpReply> Ask(Uri url, int depth, CancellationToken cancel) =>
        Send("PROPFIND", url, HttpAsk.Table(("Depth", $"{depth}"), ("Content-Type", "application/xml; charset=utf-8")), DavXml.Ask, cancel);

    private Task<HttpReply> Put(byte[] data, Uri url, (string, string)? condition, CancellationToken cancel)
    {
        var headers = HttpAsk.Table(("Content-Type", "application/octet-stream"));
        if (condition is var (name, value)) headers[name] = value;
        return Send("PUT", url, headers, data, cancel);
    }

    private static RemoteVersion Version(DavXml.Entry entry, DateTimeOffset seen) => Version(entry.Tag, entry.Size ?? -1, entry.Modified, seen);

    private static RemoteVersion Version(string? tag, long size, string? modified, DateTimeOffset seen)
    {
        var isWeak = tag?.StartsWith("W/", StringComparison.Ordinal) == true;
        var version = new RemoteVersion(isWeak ? tag![2..] : tag, isWeak, size, HttpDate.Read(modified));
        return version with { IsSettled = version.Condition is not null || size >= 0 && seen - version.Modified > TimeSpan.FromSeconds(10) };
    }

    // 看

    public async Task<RemoteVersion?> Look(string path, CancellationToken cancel)
    {
        var reply = await Ask(Url(path), 0, cancel);
        if (reply.Status is 404 or 410) return null;
        if (reply.Status != 207) throw reply.IsDone ? Incomplete() : reply.Refusal($"看“{path}”");
        if (DavXml.Read(reply.Body) is not [var entry, ..] || !entry.IsFine && entry.Status != 404) throw Incomplete();
        if (entry.Status == 404) return null;
        // 那里换成了文件夹，绝不能当成文件去删。
        return entry.IsFolder ? throw Refused.Changed() : Version(entry, reply.Date);

        static Trouble Incomplete() => new(TroubleCode.BadServer, "服务器的回应不完整");
    }

    /// <summary>读出来的内容和版本一定是同一份：标记对不上时前后各看一眼，中间没变才算。</summary>
    public async Task<(byte[] Data, RemoteVersion Version)> Read(string path, RemoteVersion? listed, CancellationToken cancel)
    {
        try
        {
            return await Get(path, listed, cancel);
        }
        catch (Refused)
        {
            // 手上的样子旧了：那一夹下一趟要重新看。
            Stir(path);
            throw;
        }
    }

    private async Task<(byte[] Data, RemoteVersion Version)> Get(string path, RemoteVersion? listed, CancellationToken cancel)
    {
        var doing = $"取“{path}”";
        var reply = await Send("GET", Url(path), HttpAsk.Table(), null, cancel);
        if (reply.Status is not (200 or 204)) throw reply.IsDone ? new Trouble(TroubleCode.BadServer, $"{doing}：服务器给的不是整个文件") : reply.Refusal(doing);
        var size = reply.Body.Length;
        var told = Version(reply.Header("ETag"), size, reply.Header("Last-Modified"), reply.Date);
        if (reply.Header("Content-Encoding") is null && reply.Promised is { } promised && promised != size) throw Short();
        if (listed is not null && told.Condition is not null && told.Tag == listed.Tag) return listed.Size < 0 || listed.Size == size ? (reply.Body, listed) : throw Short();
        var now = await Look(path, cancel) ?? throw Refused.Changed();
        // 大小和目录里说的不一样：没收全，或者刚好有人在写，也可能给的是登录页。
        if (now.Size >= 0 && now.Size != size) throw Short();
        if (told.Tag is not null && told.Tag == now.Tag) return (reply.Body, now);
        if (told.Tag is null && now.Tag is null && told.Modified is not null && told.Modified == now.Modified) return (reply.Body, now);
        // 两处给的写法不一样，只能再取一次，内容和标记都没动才敢信。
        var again = await Send("GET", Url(path), HttpAsk.Table(), null, cancel);
        var isSteady = again.Status == reply.Status && again.Body.AsSpan().SequenceEqual(reply.Body) && await Look(path, cancel) is { } last && last.IsSame(now);
        return isSteady ? (reply.Body, now) : throw Refused.Changed();

        Trouble Short() => new(TroubleCode.BadServer, $"{doing}：没有收全，下次再取");
    }

    // 写

    public Task<RemoteVersion> Write(byte[] data, string path, RemoteVersion? old, RemoteTraits traits, CancellationToken cancel) => Stirring(path, async () =>
    {
        var doing = $"存“{path}”";
        var canSwap = traits.CanSwap(old);
        var isGuarded = canSwap || traits.Guards(old);
        await MakeRoom(Paths.Folder(path), cancel);
        // 紧挨着写才看，中间隔得越久越可能有人插进来。
        if (!isGuarded) await Check(path, old, cancel);
        if (!canSwap && (isGuarded || !traits.CanMove))
        {
            (string, string)? condition = !isGuarded ? null : old is null ? ("If-None-Match", "*") : ("If-Match", old.Condition ?? "");
            var reply = await Put(data, Url(path), condition, cancel);
            if (!reply.IsDone) throw reply.Refusal(doing);
            if (isGuarded && traits.TellsTag && reply.Header("ETag") is { } tag && Version(tag, data.Length, null, reply.Date) is { IsSettled: true } version) return version;
            return await Confirm(path, data, cancel);
        }
        // 先写到旁边，再换上去：断在半路也不会留下半截。
        var draft = Paths.Join(Paths.Folder(path), Draft + Guid.NewGuid().ToString("N"));
        var sent = await Put(data, Url(draft), null, cancel);
        if (!sent.IsDone) throw sent.Refusal(doing);
        try
        {
            if (!isGuarded) await Check(path, old, cancel);
            var headers = HttpAsk.Table(("Destination", Url(path).AbsoluteUri), ("Overwrite", old is null ? "F" : "T"));
            if (canSwap && old?.Condition is { } tag) headers["If"] = $"<{Url(path).AbsoluteUri}> ([{tag}])";
            var reply = await Send("MOVE", Url(draft), headers, null, cancel);
            if (!reply.IsDone || reply.Status == 207) throw reply.Refusal(doing);
        }
        catch (Refused)
        {
            await Drop(draft, cancel);
            throw;
        }
        return await Confirm(path, data, cancel);
    });

    /// <summary>自己放的草稿，删不掉也不要紧。</summary>
    private async Task Drop(string draft, CancellationToken cancel)
    {
        try
        {
            await Send("DELETE", Url(draft), HttpAsk.Table(), null, cancel);
        }
        catch (Exception error) when (error is Trouble or Refused)
        {
        }
    }

    /// <summary>对面不管版本的，写之前自己看一眼。</summary>
    private async Task Check(string path, RemoteVersion? old, CancellationToken cancel)
    {
        var now = await Look(path, cancel);
        if (now is null ? old is not null : old?.IsSame(now) != true) throw Refused.Changed();
    }

    /// <summary>写完再读一遍，确认在那里的就是我们的，并弄清楚是哪一版。</summary>
    private async Task<RemoteVersion> Confirm(string path, byte[] data, CancellationToken cancel)
    {
        byte[] now;
        RemoteVersion version;
        try
        {
            (now, version) = await Read(path, null, cancel);
        }
        catch (Exception error) when (error is Trouble or Refused)
        {
            return RemoteVersion.Unknown;
        }
        if (now.AsSpan().SequenceEqual(data)) return version;
        // 对面说收好了，其实只存了前半截。
        return data.AsSpan().StartsWith(now) ? throw new Trouble(TroubleCode.BadServer, $"“{path}”没有写全，下次再传") : RemoteVersion.Unknown;
    }

    /// <summary>上面几层没有的一起建。</summary>
    private async Task MakeRoom(string path, CancellationToken cancel)
    {
        if (path.Length == 0 || folders.ContainsKey(path)) return;
        await MakeRoom(Paths.Folder(path), cancel);
        var reply = await Send("MKCOL", Url(path, isFolder: true), HttpAsk.Table(), null, cancel);
        // 405 是已经有了。有的服务器对已经有的文件夹也说别的，问一眼才知道。
        if (!reply.IsDone && reply.Status != 405 && (await Ask(Url(path, isFolder: true), 0, cancel)).Status != 207) throw reply.Refusal($"新建文件夹“{path}”");
        folders[path] = true;
    }

    public Task Remove(string path, RemoteVersion version, RemoteTraits traits, CancellationToken cancel) => Stirring(path, async () =>
    {
        var tag = traits.GuardsRemoval ? version.Condition : null;
        if (tag is null)
        {
            if (await Look(path, cancel) is not { } now) return 0;
            if (!version.IsSame(now)) throw Refused.Changed();
        }
        var reply = await Send("DELETE", Url(path), tag is null ? HttpAsk.Table() : HttpAsk.Table(("If-Match", tag)), null, cancel);
        if (reply.Status is 404 or 410) return 0;
        return !reply.IsDone || reply.Status == 207 ? throw reply.Refusal($"删“{path}”") : 0;
    });

    public Task<RemoteVersion> Move(string from, string to, RemoteVersion version, RemoteTraits traits, CancellationToken cancel) => Stirring(from, () => Stirring(to, async () =>
    {
        await MakeRoom(Paths.Folder(to), cancel);
        await Check(from, version, cancel);
        if (!traits.GuardsNewMove) await Check(to, null, cancel);
        var reply = await Send("MOVE", Url(from), HttpAsk.Table(("Destination", Url(to).AbsoluteUri), ("Overwrite", "F")), null, cancel);
        if (!reply.IsDone || reply.Status == 207) throw reply.Refusal($"给“{from}”换名字");
        // 换名字以后的版本不好问准，下一趟读出来比过再记。
        return RemoteVersion.Unknown;
    }));
}
