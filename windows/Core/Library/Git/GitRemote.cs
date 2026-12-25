using System.Text;
using System.Text.Json;

namespace Markio;

/// <summary>
/// Git 仓库里的一条分支。自己说第 2 版协议，不靠本机装的 git。
/// </summary>
/// <remarks>
/// 文件的版本就是它的编号，编号又是内容的散列：内容一样不用取就知道，改过没有也不用猜。写、删、改名先放进篮子（<see cref="Write"/>），
/// 一趟做完再合成一个提交推过去（<see cref="Submit"/>）。
/// </remarks>
internal sealed partial class GitRemote : IBatching, IBrowsing
{
    /// <summary>打过招呼以后知道的：真正用的地址，和对面会什么。</summary>
    /// <param name="AsksKey">不加密的地址，要过密码。记下来，下次不用先碰一次壁。</param>
    internal sealed record Home(string Address, string Format, bool CanFilter, bool TellsUnborn, bool AsksKey = false)
    {
        public GitTalents Talents => new(GitFormat.Named(Format)!, CanFilter, TellsUnborn);
    }

    private const string Pull = "git-upload-pack", Send = "git-receive-pack";

    // 账本里的名字。

    private const string HomeFact = "git-home", CommitFact = "git-commit", RootFact = "git-root", PointersFact = "git-pointers", RulesFact = "git-ignore", MarksFact = "git-attributes";

    private readonly Key key;
    private readonly ITransport transport;
    private readonly Func<DateTimeOffset> now;
    private readonly string host;
    private readonly Lock gate = new();
    private Origin.Git origin;
    private Ledger? ledger;
    private Home? home;
    private GitSight sight = new(GitFormat.Sha1, null, null, new Dictionary<string, byte[]>());

    /// <summary>上面那个样子是真看过的，不是还没看。</summary>
    private bool isSeen;

    /// <summary>去过加密的那一边了，以后只走那边。</summary>
    private bool isSafe;

    /// <summary>不加密的那一边要过密码。没要过的不给。</summary>
    private bool asksKey;

    /// <summary>认出来是大文件的条子，内容不在仓库里。</summary>
    private HashSet<string> pointers = [];

    /// <summary>有新认出来的，还没记下。</summary>
    private bool hasPointers;
    private Ignoring rules = Ignoring.Nothing;
    private GitMarks marks = new("");

    public GitRemote(Origin.Git origin, Key key, ITransport transport, Func<DateTimeOffset>? now = null)
    {
        var read = GitAddress.Read(origin.Address) ?? throw new Trouble(TroubleCode.BadServer, "仓库的地址看不懂，要写全，像 https://github.com/名字/仓库");
        this.origin = origin with
        {
            Address = read.Address, Branch = origin.Branch.Length > 0 ? origin.Branch : read.Branch, User = origin.User.Length > 0 ? origin.User : read.User,
            Path = (origin.Path.Length > 0 || origin.Branch.Length > 0 ? origin.Path : read.Folder).Trim('/'),
        };
        (this.key, this.transport, this.now) = (key, transport, now ?? (() => DateTimeOffset.Now));
        host = new Uri(read.Address).Host;
        // 这几家都有加密的门，写成不加密的多半是随手抄来的。
        if (Services.For(this.origin) is not null) this.origin = this.origin with { Address = Safe(read.Address) };
    }

    private string Branch => GitWire.Branches + origin.Branch;

    /// <summary>同一个仓库，从加密的门进去。</summary>
    private static string Safe(string address) => new Uri(address) is { Scheme: "http" } url ? $"https://{url.Host}{url.AbsolutePath}" : address;

    /// <summary>不带账号：换个人登录，仓库还是那个仓库。</summary>
    public string Identity
    {
        get
        {
            var url = new Uri(origin.Address);
            return $"git|{url.Scheme}://{url.Authority.ToLowerInvariant()}{url.AbsolutePath}|{origin.Branch}|{origin.Path}";
        }
    }

    public Origin Settled
    {
        get
        {
            var name = origin.Author.Length > 0 ? origin.Author : origin.User.Length > 0 ? origin.User : Percent.Decode(new Uri(origin.Address).AbsolutePath.Split('/')[1]) ?? "Markio";
            return origin with { Author = name, Mail = origin.Mail.Length > 0 ? origin.Mail : $"{name}@{host}" };
        }
    }

    public string? Head => sight.Commit;

    // 说话

    /// <summary>是不是说好的那一处。端口不同的可能是别人的；从不加密的升到加密的，还算是它。</summary>
    private bool IsOwn(Uri url) => GitAddress.Hop(new Uri(origin.Address), url).KeepsKey;

    /// <summary>带上凭据送出去。不认就换一次令牌再问一次。跳转不跟，由叫的人看。</summary>
    private async Task<HttpReply> Speak(HttpAsk ask, CancellationToken cancel)
    {
        if (!IsOwn(ask.Url))
        {
            // 搬到别处去了：公开的照样看得到，密码一次都不带。
            var there = await transport.Send(Signed(""), cancel);
            return there.Status is 401 or 403 or 404 ? throw new Trouble(TroubleCode.BadCredentials, $"这个仓库搬到了 {ask.Url.Scheme}://{ask.Url.Authority}，密码没有带过去。请直接填那个地址") : there;
        }
        var isSecret = ask.Url.Scheme == "https";
        // 登录换来的只给它自己那一家，也只走加密的门。
        if (key.ServiceId is { } service && (!isSecret || Services.For(origin)?.Id != service)) throw Tokens.Elsewhere();
        var secret = await key.Ready(cancel);
        var reply = await transport.Send(Signed(secret), cancel);
        if (reply.Status != 401) return reply;
        if (!isSecret && !asksKey && secret.Length > 0 && reply.Header("WWW-Authenticate")?.Contains("basic", StringComparison.OrdinalIgnoreCase) == true)
        {
            asksKey = true;
            if (home is not null) Settle(home with { AsksKey = true });
            reply = await transport.Send(Signed(secret), cancel);
        }
        if (reply.Status == 401 && await key.Again(secret, cancel) is { } fresh) reply = await transport.Send(Signed(fresh), cancel);
        return reply.Status == 401 ? throw key.Rejected() : reply;

        HttpAsk Signed(string secret)
        {
            var headers = new Dictionary<string, string>(ask.Headers, StringComparer.OrdinalIgnoreCase) { ["Accept-Encoding"] = "identity" };
            if (secret.Length > 0 && (ask.Url.Scheme == "https" || asksKey))
            {
                headers["Authorization"] = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{GitAddress.UserFor(host, origin.User, key.IsGrant)}:{secret}"));
            }
            return ask with { Headers = headers };
        }
    }

    private static Trouble Failed(HttpReply reply, string doing) => reply.Status switch
    {
        403 when Said(reply) is { Length: > 0 } words => new Trouble(TroubleCode.NoPermission, $"服务器不许：{words}"),
        403 => new Trouble(TroubleCode.NoPermission, "服务器不许，看看令牌有没有这个仓库的权限"),
        404 or 410 => new Trouble(TroubleCode.NotFound, "找不到这个仓库，也可能是没有权限看"),
        _ => reply.Refusal(doing) switch { Refused refused => refused.Trouble, var other => (Trouble)other },
    };

    /// <summary>回的是一两句话的，拿来给人看。网页不要。</summary>
    private static string Said(HttpReply reply) =>
        reply.Header("Content-Type")?.StartsWith("text/plain", StringComparison.OrdinalIgnoreCase) == true && reply.Body.Length < 2_000 ? GitWire.Plain(Encoding.UTF8.GetString(reply.Body)) : "";

    /// <summary>打招呼。只在这一步跟着跳转，离开了说好的那一处就不带密码。</summary>
    private async Task<(string Address, byte[] Body)> Greet(string service, string address, CancellationToken cancel)
    {
        var url = new Uri($"{address}{GitAddress.Tail}?service={service}");
        for (var turn = 0; turn < 5; turn++)
        {
            var reply = await Speak(new HttpAsk("GET", url, HttpAsk.Table(("Git-Protocol", "version=2"))), cancel);
            if (reply.IsDone) return (url.OriginalString[..url.OriginalString.IndexOf(GitAddress.Tail, StringComparison.Ordinal)], reply.Body);
            if (reply.Status is not (301 or 302 or 303 or 307 or 308) || reply.Header("Location") is not { } to || !Uri.TryCreate(url, to, out var next)) throw Failed(reply, "连接仓库");
            if (!GitAddress.Hop(url, next).Follows)
            {
                // 没登录就被带去登录页的。
                throw next.AbsolutePath.EndsWith(GitAddress.Tail, StringComparison.Ordinal)
                    ? new Trouble(TroubleCode.BadServer, $"这个仓库搬到了 {next.Scheme}://{next.Authority}，没有跟过去。请直接填那个地址") : new Trouble(TroubleCode.NotFound, "找不到这个仓库，也可能是没有权限看");
            }
            url = next;
        }
        throw new Trouble(TroubleCode.BadServer, "服务器让来回转个不停");
    }

    private async Task<Home> Discover(CancellationToken cancel)
    {
        (string Address, byte[] Body) found;
        // 去过加密的那边，就不再从不加密的门进：密码会明着送出去。
        var start = isSafe ? Safe(origin.Address) : origin.Address;
        try
        {
            found = await Greet(Pull, start, cancel);
        }
        catch (Trouble trouble) when (trouble.Code == TroubleCode.NotFound && start.EndsWith(".git", StringComparison.Ordinal))
        {
            try
            {
                // 有的地方不认这个尾巴。只记在“真正用的地址”里：来源的地址一变，就成了另一个仓库，以前的记录都不能用了。
                found = await Greet(Pull, start[..^4], cancel);
            }
            catch (Trouble)
            {
                throw trouble;
            }
        }
        isSafe |= IsSafe(found.Address);
        // 还没连上的，名单里直接记加密的那个。
        if (isSafe && ledger is null) origin = origin with { Address = Safe(origin.Address) };
        var talents = GitWire.Greeting(found.Body);
        return Settle(new Home(found.Address, talents.Format.Name, talents.CanFilter, talents.TellsUnborn, asksKey && !isSafe));
    }

    /// <summary>说好的那一处有加密的门。搬到别处去了的不算。</summary>
    private bool IsSafe(string address) => new Uri(address) is { Scheme: "https" } url && IsOwn(url);

    private Home Settle(Home found)
    {
        ledger?.SetFact(HomeFact, JsonSerializer.Serialize(found, Shapes.Default.Home));
        return home = found;
    }

    private async Task<byte[]> Post(string service, byte[] body, CancellationToken cancel)
    {
        var headers = HttpAsk.Table(("Content-Type", $"application/x-{service}-request"), ("Accept", $"application/x-{service}-result"));
        // 推送没有第 2 版，说了反而可能不认。
        if (service == Pull) headers["Git-Protocol"] = "version=2";
        var reply = await Speak(new HttpAsk("POST", new Uri($"{home!.Address}/{service}"), headers, body), cancel);
        return reply.IsDone ? reply.Body : throw Failed(reply, "取仓库里的东西");
    }

    /// <summary>有哪些分支。记着的地址不好使了，重新打一次招呼。</summary>
    /// <param name="branch">空的是全部。</param>
    private async Task<GitRefs> Refs(string? branch, CancellationToken cancel)
    {
        if (home is not null)
        {
            try
            {
                return await Ask(home);
            }
            catch (Trouble trouble) when (trouble.Code is TroubleCode.BadServer or TroubleCode.NotFound)
            {
            }
        }
        return await Ask(await Discover(cancel));

        async Task<GitRefs> Ask(Home at) => GitWire.ReadRefs(await Post(Pull, GitWire.AskRefs(at.Talents, branch), cancel), at.Talents.Format);
    }

    // 连上

    public async Task<RemoteTraits> Probe(bool isWriting, CancellationToken cancel)
    {
        home = null;
        var refs = await Refs(null, cancel);
        Settle(refs);
        refs.Tip(origin.Branch);
        // 看一眼让不让写。真写要多出一个提交，不试。
        if (isWriting) await Greet(Send, home!.Address, cancel);
        return new RemoteTraits { GuardsWrites = true, GuardsRemoval = true, CanMove = true, GuardsNewMove = true, GuardsMove = true, TellsTag = true, IsBatched = true };
    }

    /// <summary>定下是哪条分支、哪个文件夹。</summary>
    private void Settle(GitRefs refs)
    {
        if (origin.Branch.Length == 0)
        {
            origin = origin with { Branch = refs.Default };
            return;
        }
        bool Has(string name) => refs.Branches.ContainsKey(GitWire.Branches + name);
        if (Has(origin.Branch) || refs.Branches.Count == 0) return;
        // 从网址里抄来的，分支名字里可能也有斜杠。
        var (name, rest) = (origin.Branch, origin.Path.Split('/', StringSplitOptions.RemoveEmptyEntries));
        for (var count = 0; count < rest.Length; count++)
        {
            name = $"{name}/{rest[count]}";
            if (!Has(name)) continue;
            origin = origin with { Branch = name, Path = string.Join('/', rest.Skip(count + 1)) };
            return;
        }
        throw GitRefs.Missing(origin.Branch);
    }

    /// <summary>有哪些分支、哪些文件夹可以挑。</summary>
    public async Task<GitRepo> Survey(CancellationToken cancel)
    {
        home = null;
        var refs = await Refs(null, cancel);
        Settle(refs);
        var folders = await Folders(refs.Branches.GetValueOrDefault(Branch), cancel);
        return new GitRepo((Origin.Git)Settled, [.. refs.Branches.Keys.Select(name => name[GitWire.Branches.Length..]).Order(Paths.Sorting)], folders);
    }

    // 一层一层点着挑。分支没写的，用默认的那一条。

    public async Task<IReadOnlyList<CloudFolder>> Folders(CancellationToken cancel)
    {
        home = null;
        var refs = await Refs(null, cancel);
        Settle(refs);
        var tip = refs.Branches.GetValueOrDefault(Branch);
        if (tip is null) return [];
        if (!home!.CanFilter) throw new Trouble(TroubleCode.Other, "这台服务器不会只给目录，仓库里的文件夹要自己写");
        sight = await See(tip, cancel);
        var start = origin.Path.Length == 0 ? sight.Root : sight.Find(origin.Path) is { IsFolder: true } own ? own.Id : throw new Trouble(TroubleCode.NotFound, $"仓库里没有“{origin.Path}”这个文件夹");
        if (start is null) return [];
        return [.. sight.Entries(start)!.Where(entry => entry.IsFolder && entry.Text is { } name && Paths.IsSound(name)).Select(entry => entry.Text!).Order(Paths.Sorting).Select(Folder)];
    }

    /// <summary>仓库里没有空文件夹，推上第一个文件时才真的有。</summary>
    public async Task<CloudFolder> MakeFolder(string name, CancellationToken cancel)
    {
        if (name.Contains('/') || !Paths.IsSound(name)) throw new Trouble(TroubleCode.InvalidName, name.Length == 0 ? "要有个名字" : $"“{name}”不能当文件夹的名字");
        return (await Folders(cancel)).Any(one => Paths.Same(one.Name, name)) ? throw new Trouble(TroubleCode.Exists, $"已经有“{name}”了") : Folder(name);
    }

    private CloudFolder Folder(string name) => new(name, origin with { Path = Paths.Join(origin.Path, name) });

    /// <summary>有哪些文件夹。说不上来的是空值：不会只给目录的，看一眼就要把整个仓库取下来；太大的列不完。都不耽误连上。</summary>
    private async Task<IReadOnlyList<string>?> Folders(string? tip, CancellationToken cancel)
    {
        if (!home!.CanFilter && tip is not null) return null;
        try
        {
            sight = await See(tip, cancel);
            var folders = new List<string>();
            Walk(sight.Root, (path, entry, why) =>
            {
                if (entry.IsFolder && why is null) folders.Add(path);
            }, cancel);
            return [.. folders.Order(Paths.Sorting)];
        }
        catch (Trouble trouble) when (trouble.Code == TroubleCode.TooLarge)
        {
            return null;
        }
    }

    // 目录

    public void Use(Ledger ledger, bool isWriting)
    {
        if (this.ledger == ledger) return;
        this.ledger = ledger;
        try
        {
            home = ledger.Fact(HomeFact) is { } text ? JsonSerializer.Deserialize(text, Shapes.Default.Home) : null;
        }
        catch (JsonException)
        {
            home = null;
        }
        isSafe |= home is not null && IsSafe(home.Address);
        asksKey |= home is { AsksKey: true } && !isSafe;
        pointers = [.. ledger.Fact(PointersFact)?.Split('\n') ?? []];
        if (home is null || GitFormat.Named(home.Format) is not { } format) return;
        (rules, marks) = (new Ignoring(Rest(RulesFact)), new GitMarks(Rest(MarksFact)));
        var (commit, root) = (ledger.Fact(CommitFact), ledger.Fact(RootFact));
        (sight, isSeen) = (new GitSight(format, commit, root, ledger.Trees()), commit is not null);
    }

    /// <summary>记着的规矩，第一行是它的编号，后面是原文。</summary>
    private string Rest(string fact) => ledger?.Fact(fact) is { } text && text.IndexOf('\n') is >= 0 and var end ? text[(end + 1)..] : "";

    /// <summary>不用连网也知道哪些是不推的。不是 Git 的都不算。</summary>
    public static Func<string, bool> IgnoringOf(Ledger ledger)
    {
        if (ledger.Fact(RulesFact) is not { } text || text.IndexOf('\n') is not (>= 0 and var end) || ledger.Fact("identity")?.Split('|', 4) is not [.., var folder]) return _ => false;
        var rules = new Ignoring(text[(end + 1)..]);
        return path => rules.Holds(Paths.Join(folder, path));
    }

    public async Task<RemoteListing> List(CancellationToken cancel)
    {
        Drop();
        lock (gate) (wanted, places, batches, uses) = ([], [], [], []);
        spare.Clear();
        failed.Clear();
        // 几百个条子一起记，不认出一个就落一次盘。
        if (hasPointers) ledger?.SetFact(PointersFact, string.Join('\n', pointers));
        hasPointers = false;
        var commit = await Tip(cancel);
        if (!isSeen || commit != sight.Commit || sight.Format != home!.Talents.Format)
        {
            sight = await See(commit, cancel);
            isSeen = true;
            Remember();
        }
        await Learn(cancel);
        return Listed(cancel);
    }

    /// <summary>这条分支现在在哪个提交上。一个提交都没有的是空的。</summary>
    private async Task<string?> Tip(CancellationToken cancel)
    {
        var refs = await Refs(origin.Branch, cancel);
        if (refs.Branches.TryGetValue(Branch, out var tip)) return tip;
        // 只问这一条的没有，再问全部：是整个仓库都空着，还是只有这条分支没了？
        return (await Refs(null, cancel)).Tip(origin.Branch);
    }

    private async Task<GitSight> See(string? commit, CancellationToken cancel)
    {
        var format = home!.Talents.Format;
        if (commit is null) return new GitSight(format, null, null, new Dictionary<string, byte[]>());
        if (sight.Commit is { } have && sight.Format == format)
        {
            try
            {
                if (await Fetch(commit, have, cancel) is { } next) return next;
            }
            catch (Trouble trouble) when (trouble.Code == TroubleCode.BadServer)
            {
                // 对面可能已经没有上次那个提交了，从头要一遍。
            }
        }
        return await Fetch(commit, null, cancel) ?? throw new Trouble(TroubleCode.BadServer, "服务器给的目录不全");
    }

    /// <summary>取这个提交的目录。拼不齐的是空的。</summary>
    private async Task<GitSight?> Fetch(string commit, string? have, CancellationToken cancel)
    {
        var talents = home!.Talents;
        var body = await Post(Pull, GitWire.AskFetch(talents, [commit], have, onlyFolders: talents.CanFilter), cancel);
        var known = have is null ? new Dictionary<string, byte[]>() : sight.Objects;
        var found = GitPack.Read(GitWire.ReadFetch(body), talents.Format, id => known.TryGetValue(id, out var tree) ? new GitItem("tree", tree) : null);
        if (found.GetValueOrDefault(commit) is not { Kind: "commit" } about) return null;
        var trees = new Dictionary<string, byte[]>(known);
        foreach (var (id, item) in found)
        {
            if (item.Kind == "tree") trees[id] = item.Data;
            // 对面不会只给目录，跟着来的文件这一趟留着用。
            if (item.Kind == "blob") spare[id] = item.Data;
        }
        return Trimmed(new GitSight(talents.Format, commit, GitCommit.TreeOf(about.Data), trees));
    }

    /// <summary>用不着的树不留。有缺的是空的。</summary>
    private static GitSight? Trimmed(GitSight sight)
    {
        var reached = new HashSet<string>();
        return sight.IsWhole(reached) ? new GitSight(sight.Format, sight.Commit, sight.Root, sight.Objects.Where(one => reached.Contains(one.Key)).ToDictionary()) : null;
    }

    private void Remember() => ledger?.Together(() =>
    {
        ledger.SetTrees(sight.Objects);
        ledger.SetFact(CommitFact, sight.Commit);
        ledger.SetFact(RootFact, sight.Root);
    });

    /// <summary>最外面那两份规矩变了就重新取。</summary>
    private async Task Learn(CancellationToken cancel)
    {
        foreach (var (name, fact) in ((string, string)[])[(".gitignore", RulesFact), (".gitattributes", MarksFact)])
        {
            var id = sight.Find(name) is { IsFile: true } entry ? entry.Id : null;
            if (id == ledger?.Fact(fact)?.Split('\n')[0]) continue;
            var text = id is null ? "" : Encoding.UTF8.GetString(await Blob(id, cancel));
            if (fact == RulesFact) rules = new Ignoring(text);
            else marks = new GitMarks(text);
            ledger?.SetFact(fact, id is null ? null : $"{id}\n{text}");
        }
    }

    /// <summary>最多列这么多项、这么多层。同一棵小树套着放，几 KB 就说得出上亿个文件。</summary>
    private const int MostEntries = 200_000, MostLevels = 100;

    /// <summary>从 <paramref name="start"/> 一级一级往下看，看到一项叫一次。不碰的说明原因，也不往里走。</summary>
    private void Walk(string? start, Action<string, GitEntry, string?> found, CancellationToken cancel)
    {
        var count = 0;
        if (start is not null) Go(start, "", 1);

        void Go(string id, string folder, int level)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var entry in sight.Entries(id)!)
            {
                if (++count > MostEntries) throw new Trouble(TroubleCode.TooLarge, "这个仓库里的文件太多");
                var name = entry.Text ?? GitWire.Plain(Encoding.UTF8.GetString(entry.Name));
                if (Skipped.Hides(name)) continue;
                var why = entry.Text is null ? "名字不是 UTF-8，没有动它" : !Paths.IsSound(name) ? $"“{name}”这个名字放不进文件夹" : entry.IsFolder && level == MostLevels ? "套得太深，没有动它" : null;
                var path = Paths.Join(folder, name);
                found(path, entry, why);
                if (entry.IsFolder && why is null) Go(entry.Id, path, level + 1);
            }
        }
    }

    private RemoteListing Listed(CancellationToken cancel)
    {
        var listing = new RemoteListing { IsWhole = true };
        var start = origin.Path.Length == 0 ? sight.Root : sight.Find(origin.Path) switch
        {
            null => null,
            { IsFolder: true } entry => entry.Id,
            _ => throw new Trouble(TroubleCode.NotFound, $"仓库里的“{origin.Path}”不是文件夹"),
        };
        Walk(start, (path, entry, why) =>
        {
            why ??= entry.IsFolder ? null : entry.Mode == GitEntry.Link ? "对面是一个链接，没有动它" : !entry.IsFile ? "对面是另一个仓库，没有动它"
                : pointers.Contains(entry.Id) ? "对面放在 Git LFS 里，没有动它" : null;
            if (why is not null) Aside(path, why);
            else if (entry.IsFile) listing.Files.Add(new RemoteFile(path, new RemoteVersion(entry.Id, IsSettled: true, Hash: entry.Id)));
        }, cancel);
        return listing;

        // 看不懂的名字，几个可能写出来一样。
        void Aside(string path, string why)
        {
            for (var (name, at) = (path, 2); !listing.Unseen.TryAdd(name, why); at++) name = $"{path} {at}";
        }
    }

    public string HashOf(byte[] data) => sight.Format.Id("blob", data);

    public bool IsExact => true;

    public bool HasOwnTags => true;

    // 要写进仓库里的位置。

    private string Full(string path) => Paths.Join(origin.Path, path);

    public bool Ignores(string path) => rules.Holds(Full(path));

    public Task<RemoteVersion?> Look(string path, CancellationToken cancel) =>
        Task.FromResult(sight.Find(Full(path)) is { IsFile: true } entry ? new RemoteVersion(entry.Id, IsSettled: true) : null);
}

/// <summary>连接之前看一眼的仓库。</summary>
/// <param name="Origin">补全了的：没写分支的，写上了默认的那一条。</param>
/// <param name="Folders">这条分支上有哪些文件夹。空值是这会儿列不出来，由人自己写。</param>
public sealed record GitRepo(Origin.Git Origin, IReadOnlyList<string> Branches, IReadOnlyList<string>? Folders);
