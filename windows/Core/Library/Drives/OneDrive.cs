using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Markio;

/// <summary>OneDrive 里的一个文件夹，走 Microsoft Graph。个人的、公司的一样用。</summary>
/// <remarks>
/// 东西都按编号认，位置自己拼。版本看 <c>cTag</c>：<c>eTag</c> 没人动也会自己变。公司的盘列目录时不给 <c>cTag</c>，那时先用 <c>eTag</c>，
/// 它变了而内容看着没变的再单独问一次。
/// </remarks>
internal sealed partial class OneDrive : IRemote, IBrowsing
{
    private const string Name = "OneDrive";

    /// <summary>两边能登录的不是同一家：世纪互联的令牌、地址都是另外的。</summary>
    private readonly string home;
    private readonly Caller caller;
    private Atlas atlas;
    private Ledger? ledger;

    /// <summary>这一趟里问过、对面没有的文件夹。</summary>
    private readonly ConcurrentDictionary<string, bool> missing = new(Paths.It);
    private Origin.OneDrive origin;

    public OneDrive(Origin.OneDrive origin, Key key, ITransport transport)
    {
        this.origin = origin;
        var host = origin.IsChina ? "microsoftgraph.chinacloudapi.cn" : "graph.microsoft.com";
        home = $"https://{host}/v1.0/me/drive";
        caller = new Caller(Name, origin.IsChina ? Services.China.Id : "onedrive", key, transport, host) { Home = Home, Family = origin.IsChina ? ".sharepoint.cn" : ".sharepoint.com" };
        atlas = new Atlas(Own(origin.Id));
    }

    /// <summary>每个编号头一次看到时怎么写的。</summary>
    private readonly ConcurrentDictionary<string, string> spelled = [];

    /// <summary>个人的盘，同一个编号在不同的回应里大小写可能不一样、开头可能少一个零。按头一次看到的写，不然里面的东西会像是不在这个文件夹里了。</summary>
    private string Own(string id) => spelled.GetOrAdd(id.TrimStart('0').ToUpperInvariant(), id);

    /// <summary>编号哪个账号都不重，改了名也不变，所以不写是谁的。</summary>
    public string Identity => $"onedrive|{(origin.IsChina ? "cn" : "")}|{origin.Id}";

    public Origin Settled => origin;

    public bool IsExact => true;

    public bool HasOwnTags => true;

    public bool IsCaseBlind => true;

    public string Spell(string path) => atlas.Spell(path);

    public void Use(Ledger ledger, bool isWriting)
    {
        if (this.ledger == ledger) return;
        atlas.Use(this.ledger = ledger);
        foreach (var id in atlas.Things.Keys) Own(id);
    }

    public string HashOf(byte[] data) => QuickXor.Of(data);

    // 问

    private Uri Url(string rest) => Percent.Exact(home + rest)!;

    /// <summary>编号里可能有叹号，那是能原样写的。</summary>
    private static string Item(string id) => $"/items/{Percent.EncodeAll(id).Replace("%21", "!")}";

    /// <summary>一个文件夹里叫这个名字的。</summary>
    private static string Item(string folder, string name) => $"{Item(folder)}:/{Percent.EncodeAll(name)}";

    private Task<HttpReply> Ask(string method, string rest, string? body, string? tag, CancellationToken cancel)
    {
        var headers = HttpAsk.Table();
        if (body is not null) headers["Content-Type"] = "application/json";
        if (tag is not null) headers["If-Match"] = tag;
        return caller.Ask(new HttpAsk(method, Url(rest), headers, body is null ? null : Encoding.UTF8.GetBytes(body)), cancel);
    }

    /// <summary>这个账号的盘在哪一台主机上。</summary>
    private async Task<string?> Home(CancellationToken cancel)
    {
        var reply = await Ask("GET", "?$select=webUrl", null, null, cancel);
        return reply.Status == 200 && Json.Maybe(reply.Body)?.Text("webUrl") is { } url && Percent.Exact(url) is { Scheme: "https" } at ? at.Host : null;
    }

    /// <summary>没做成的原因。</summary>
    private static Exception Refusal(HttpReply reply, string doing)
    {
        var code = Json.Maybe(reply.Body)?.Get("error")?.Text("code");
        return code switch
        {
            _ when reply.Status is 409 or 412 => Refused.Changed(),
            "quotaLimitReached" or "insufficientStorage" => Refused.No(TroubleCode.Full, $"{Name} 没有空间了"),
            "resourceLocked" or "notAllowed" when reply.Status is 403 or 423 => Refused.No(TroubleCode.Other, $"{doing}：正被别的程序占着，过一会儿再试"),
            _ when reply.Status == 400 => Refused.No(TroubleCode.InvalidName, $"{doing}：{Name} 不收（{code ?? "400"}）"),
            _ => reply.Refusal(doing),
        };
    }

    /// <summary>单独问一样，没有就是空的。</summary>
    private async Task<Thing?> Get(string rest, string doing, CancellationToken cancel)
    {
        var reply = await Ask("GET", rest, null, null, cancel);
        if (reply.Status == 404) return null;
        return reply.Status == 200 ? Read(Json.Read(reply.Body)) : throw Refusal(reply, doing);
    }

    /// <summary>目录里的一项。</summary>
    private Thing Read(JsonElement item)
    {
        var id = Own(item.Text("id") ?? throw Json.Broken());
        var up = item.Get("root") is null && item.Get("parentReference")?.Text("id") is { } above ? Own(above) : null;
        var name = item.Text("name") ?? (item.Get("root") is null ? throw Json.Broken() : "");
        var why = item.Get("remoteItem") is not null ? "别人共享进来的快捷方式，没有动它"
            : item.Get("package") is not null ? "OneNote 笔记本这类，没有动它"
            : item.Get("malware") is not null ? $"{Name} 说它有病毒，没有动它"
            : item.Get("folder") is null && item.Get("file") is null ? $"{Name} 没说清楚这是什么，没有动它" : null;
        var kind = why is not null ? Thing.Sort.Odd : item.Get("folder") is not null ? Thing.Sort.Folder : Thing.Sort.File;
        return new Thing(id, up, name, kind)
        {
            Why = why, ETag = item.Text("eTag"), CTag = kind == Thing.Sort.File ? item.Text("cTag") : null, Size = kind == Thing.Sort.File ? item.Number("size") ?? -1 : -1,
            Hash = item.Get("file")?.Get("hashes")?.Text("quickXorHash"), Modified = item.Date("lastModifiedDateTime"),
        };
    }

    /// <remarks>大小照它说的记，哪怕和真的对不上：下次要拿来和它说的比。</remarks>
    private static RemoteVersion Version(Thing thing) => thing.Tag is { } tag
        // 散列挡不住隔着几行对调，文字还是要取来看过才算一样。
        ? new RemoteVersion(tag, Size: thing.Size, Modified: thing.Modified, IsSettled: true, Hash: !Paths.IsDoc(thing.Name) && QuickXor.IsOne(thing.Hash) ? thing.Hash : null)
        : new RemoteVersion(Size: thing.Size, Modified: thing.Modified);

    /// <summary>在不在 <paramref name="up"/> 里。写完、挪完的回应可以不说在哪里，没说的当成就在那里。</summary>
    private static bool IsIn(Thing thing, string? up) => thing.Up is null || thing.Up == up;

    // 看

    public async Task<RemoteVersion?> Look(string path, CancellationToken cancel) => await Locate(path, cancel) is { IsFile: true } thing ? Version(thing) : null;

    /// <summary>现在问一次那个位置上是什么。</summary>
    private async Task<Thing?> Locate(string path, CancellationToken cancel)
    {
        var folder = Paths.Folder(path);
        // 一整夹都没了的，不用一篇一篇地问。
        if (missing.ContainsKey(folder)) return null;
        var up = atlas.FolderAt(folder) ?? (await Locate(folder, cancel) is { IsFolder: true } found ? found.Id : null);
        if (up is null)
        {
            missing[folder] = true;
            return null;
        }
        return await Get(Item(up, Paths.Name(path)), $"看“{path}”", cancel);
    }

    public async Task<(byte[] Data, RemoteVersion Version)> Read(string path, RemoteVersion? listed, CancellationToken cancel)
    {
        var doing = $"取“{path}”";
        var thing = atlas.Find(path) is { IsFile: true } known ? known : throw Refused.Changed();
        var (data, isPage) = await Fetch();
        if (Fits(thing)) return (data, Version(thing));
        // 和目录里说的对不上：先看是不是刚被人改过。
        var now = await Get(Item(thing.Id), doing, cancel);
        if (now is null || !IsIn(now, thing.Up) || now.Name != thing.Name) throw Refused.Changed();
        atlas.Put(now with { Up = thing.Up });
        if (now.Tag != thing.Tag) return Fits(now) ? (data, Version(now)) : throw Refused.Changed();
        // 没有人改过。再取一次还是一个字不差，那就是它自己说的不准：公司的盘会往 Office 文件、照片里添东西。文字不会，大小总要对。
        if (isPage || Paths.IsDoc(path) && thing.Size >= 0 && data.Length != thing.Size) throw Short();
        var (again, _) = await Fetch();
        return again.AsSpan().SequenceEqual(data) ? (data, Version(thing)) : throw Short();

        bool Fits(Thing it) => (it.Size < 0 || it.Size == data.Length) && (!QuickXor.IsOne(it.Hash) || QuickXor.Of(data) == it.Hash);

        async Task<(byte[] Data, bool IsPage)> Fetch()
        {
            var reply = await caller.Fetch(new HttpAsk("GET", Url($"{Item(thing.Id)}/content"), HttpAsk.Table()), cancel);
            if (reply.Status == 404) throw Refused.Changed();
            if (reply.Status != 200) throw reply.IsDone ? Short() : Refusal(reply, doing);
            var isWeb = reply.Header("Content-Type")?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true && Paths.Extension(path).ToLowerInvariant() is not ("html" or "htm");
            return reply.Promised is { } promised && promised != reply.Body.Length ? throw Short() : (reply.Body, isWeb);
        }

        Trouble Short() => new(TroubleCode.BadServer, $"{doing}：没有收全，下次再取");
    }

    // 连上之前挑文件夹

    public async Task<IReadOnlyList<CloudFolder>> Folders(CancellationToken cancel)
    {
        var all = await Children(origin.Id.Length == 0 ? "root" : origin.Id, "看有哪些文件夹", cancel) ?? throw Lost();
        return [.. all.Where(thing => thing.IsFolder && !Skipped.Hides(thing.Name)).OrderBy(thing => thing.Name, Paths.Sorting).Select(Folder)];
    }

    public async Task<CloudFolder> MakeFolder(string name, CancellationToken cancel)
    {
        if (name.Contains('/') || OneDriveNames.Problem(name, origin.Path) is not null) throw new Trouble(TroubleCode.InvalidName, OneDriveNames.Problem(name, origin.Path) ?? "名字里不能有 /");
        var reply = await Ask("POST", $"{Item(origin.Id.Length == 0 ? "root" : origin.Id)}/children", Folder(name), null, cancel);
        if (reply.Status == 404) throw Lost();
        if (reply.Status == 409) throw new Trouble(TroubleCode.Exists, $"已经有“{name}”了");
        return reply.IsDone ? Folder(Read(Json.Read(reply.Body))) : throw Refusal(reply, $"新建文件夹“{name}”");
    }

    private CloudFolder Folder(Thing thing) => new(thing.Name, origin with { Id = thing.Id, Path = Paths.Join(origin.Path, thing.Name) });

    private static string Folder(string name) => $"{{\"name\":{Json.Quote(name)},\"folder\":{{}},\"@microsoft.graph.conflictBehavior\":\"fail\"}}";

    private static Trouble Lost() => new(TroubleCode.NotFound, $"{Name} 里找不到这个文件夹了");
}

/// <summary>OneDrive 不收的名字。本地就叫这个的不替人改名，说清楚为什么。</summary>
internal static class OneDriveNames
{
    private const string Unusable = "\"*:<>?/\\|";
    private static readonly HashSet<string> Reserved = new(
        [".lock", "CON", "PRN", "AUX", "NUL", "_vti_", "desktop.ini", .. from port in (string[])["COM", "LPT"] from number in "0123456789" select $"{port}{number}"], StringComparer.OrdinalIgnoreCase);

    /// <summary>整条路最长这么多，解码以后算。</summary>
    private const int Longest = 400;

    /// <summary>不收的原因，收的是空的。</summary>
    /// <param name="above">来源自己在盘里的位置，也算在长度里。空的就是整个盘。</param>
    /// <param name="isThere">最外面的那一夹对面已经有了，就是它收过的。</param>
    public static string? Problem(string path, string above = "", bool isThere = false)
    {
        // 这一个只有盘的最外面不让用。
        if (above.Length == 0 && !isThere && path.Split('/')[0] is var top && top.Equals("forms", StringComparison.OrdinalIgnoreCase)) return $"“{top}”是 OneDrive 留着自己用的名字";
        foreach (var name in path.Split('/'))
        {
            if (name.IndexOfAny(Unusable.ToCharArray()) is >= 0 and var at) return $"OneDrive 的名字里不能有 {name[at]}";
            if (name.Length == 0 || name[0] == ' ' || name[^1] == ' ') return "OneDrive 的名字开头结尾不能是空格";
            if (Reserved.Contains(name) || name.StartsWith("~$", StringComparison.Ordinal) || name.Contains("_vti_", StringComparison.OrdinalIgnoreCase))
            {
                return $"“{name}”是 OneDrive 留着自己用的名字";
            }
            if (name.Length > 255) return "名字太长，OneDrive 放不下";
        }
        return (above.Length == 0 ? 0 : above.Length + 1) + path.Length > Longest ? $"连文件夹一共超过 {Longest} 个字，OneDrive 放不下" : null;
    }
}
