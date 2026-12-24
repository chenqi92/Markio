using System.Text;
using System.Text.Json;

namespace Markio;

/// <summary>Dropbox 里的一个文件夹。</summary>
/// <remarks>它按位置认东西，不分大小写，拿全小写的位置当编号。版本看 <c>rev</c>，写和删都能带着；挪地方不能，只防得住新名字被占。</remarks>
internal sealed partial class Dropbox : IRemote, IBrowsing, IListening
{
    private const string Name = "Dropbox";
    private const string Api = "https://api.dropboxapi.com/2/files/", Content = "https://content.dropboxapi.com/2/files/", Notify = "https://notify.dropboxapi.com/2/files/";

    private readonly Caller caller;
    private readonly Atlas atlas;
    private readonly Origin.Dropbox origin;
    /// <summary>不往里写的来源，什么都不动它。</summary>
    private bool canWrite;

    /// <summary>来源自己套在第几层。</summary>
    private readonly int depth;

    /// <summary>同一个空间里几个一起写会被它拦下来，排着队来。</summary>
    private readonly SemaphoreSlim writing = new(1);

    public Dropbox(Origin.Dropbox origin, Key key, ITransport transport)
    {
        var path = origin.Path.Trim('/');
        // 登录换来的写明了是谁的：两个账号里可以有一样的位置，认错了会当成东西全没了。
        this.origin = new Origin.Dropbox(path.Length == 0 ? "" : $"/{path}", key.Account ?? origin.Account);
        caller = new Caller(Name, "dropbox", key, transport, "api.dropboxapi.com", "content.dropboxapi.com");
        depth = path.Length == 0 ? 0 : path.Split('/').Length;
        atlas = new Atlas("");
    }

    public string Identity => $"dropbox|{origin.Account}|{Paths.Composed(origin.Path.ToLowerInvariant())}";

    public Origin Settled => origin;

    public bool IsExact => true;

    public bool HasOwnTags => true;

    public bool IsCaseBlind => true;

    public string Spell(string path) => atlas.Spell(path);

    public void Use(Ledger ledger, bool isWriting)
    {
        canWrite = isWriting;
        atlas.Use(ledger);
    }

    public string HashOf(byte[] data) => ContentHash.Of(data);

    // 问

    private string Full(string path) => $"{origin.Path}/{path}";

    private async Task<HttpReply> Ask(string what, string body, CancellationToken cancel) =>
        Heard(await caller.Ask(new HttpAsk("POST", new Uri(Api + what), HttpAsk.Table(("Content-Type", "application/json")), Encoding.UTF8.GetBytes(body)), cancel));

    /// <summary>几个一起写撞上了的，有时不说 429，说 409：一样是让歇一会儿。</summary>
    private HttpReply Heard(HttpReply reply) => Tags(reply).Contains("too_many_write_operations") ? throw caller.Rest() : reply;

    /// <summary>传内容的两样，参数写在头里，只能用 ASCII。</summary>
    private async Task<HttpReply> Carry(string what, string argument, byte[]? data, CancellationToken cancel)
    {
        var headers = HttpAsk.Table(("Dropbox-API-Arg", argument));
        if (data is not null) headers["Content-Type"] = "application/octet-stream";
        return Heard(await caller.Ask(new HttpAsk("POST", new Uri(Content + what), headers, data), cancel));
    }

    /// <summary>出错的原因里写着的每一层，从外往里，像 <c>path</c>、<c>conflict</c>、<c>file</c>。</summary>
    private static List<string> Tags(HttpReply reply)
    {
        var all = new List<string>();
        if (reply.Status == 409 && Json.Maybe(reply.Body)?.Get("error") is { } error) Walk(error);
        return all;

        void Walk(JsonElement at)
        {
            if (at.ValueKind != JsonValueKind.Object) return;
            foreach (var one in at.EnumerateObject())
            {
                if (one.Name == ".tag" && one.Value.ValueKind == JsonValueKind.String) all.Add(one.Value.GetString()!);
                else Walk(one.Value);
            }
        }
    }

    private static Exception Refusal(HttpReply reply, string doing)
    {
        if (reply.Status == 409)
        {
            var tags = Tags(reply);
            if (tags.Contains("file_ancestor")) return Refused.No(TroubleCode.Exists, $"{doing}：上面有一级在对面是文件，不是文件夹");
            if (tags.Contains("conflict")) return tags.Contains("folder") ? Refused.No(TroubleCode.Exists, $"{doing}：对面已经有一个这样叫的文件夹") : Refused.Changed();
            // 自己的、团队的、成员的，各有各的说法。
            if (tags.Exists(tag => tag.EndsWith("insufficient_space", StringComparison.Ordinal) || tag.EndsWith("insufficient_quota", StringComparison.Ordinal))) return Refused.No(TroubleCode.Full, $"{Name} 没有空间了");
            if (tags.Contains("upload_traffic_limit_reached")) return Refused.No(TroubleCode.Full, $"{Name} 这个月的上传流量用完了");
            if (tags.Contains("disallowed_name") || tags.Contains("malformed_path")) return Refused.No(TroubleCode.InvalidName, $"{doing}：{Name} 不收这个名字");
            if (tags.Exists(tag => tag is "no_write_permission" or "restricted_content" or "access_restricted")) return Refused.No(TroubleCode.NoPermission, $"{doing}：{Name} 不许");
            if (tags.Contains("payload_too_large") || tags.Contains("too_large")) return Refused.No(TroubleCode.TooLarge, $"{doing}：文件太大，{Name} 不收");
            if (tags.Contains("not_found")) return Refused.No(TroubleCode.NotFound, $"{doing}：找不到");
            return Refused.No(TroubleCode.BadServer, $"{doing}：{Name} 没收（{tags.LastOrDefault() ?? "409"}）");
        }
        return reply.Refusal(doing);
    }

    private static Trouble Lost() => new(TroubleCode.NotFound, $"{Name} 里找不到这个文件夹了");

    /// <summary>一份元数据。写完、读完、列目录给的都是这样。</summary>
    private Thing Read(JsonElement item)
    {
        var id = Rest(item.Text("path_lower") ?? throw Json.Broken());
        var name = item.Text("name") ?? throw Json.Broken();
        var isFolder = item.Text(".tag") == "folder";
        var why = !isFolder && item.Flag("is_downloadable") == false ? $"{Name} 的在线文档，没有动它" : null;
        return new Thing(id, Above(id), name, isFolder ? Thing.Sort.Folder : why is null ? Thing.Sort.File : Thing.Sort.Odd)
        {
            Why = why, CTag = item.Text("rev"), Hash = item.Text("content_hash"), Size = item.Number("size") ?? -1, Modified = item.Date("server_modified"),
        };
    }

    /// <summary>从来源这一层往里算的位置，拿它当编号，它自己是空的。怎么变小写由对面说了算，所以数有几层，不比前面那一段。</summary>
    private string Rest(string lower)
    {
        var at = 0;
        for (var count = 0; count < depth; count++)
        {
            at = lower.IndexOf('/', at + 1);
            if (at < 0) return "";
        }
        return lower[Math.Min(at + 1, lower.Length)..];
    }

    private static string Above(string id) => id.LastIndexOf('/') is >= 0 and var slash ? id[..slash] : "";

    private static RemoteVersion Version(Thing thing) =>
        new(thing.CTag, Size: thing.Size, Modified: thing.Modified, IsSettled: thing.CTag is not null, Hash: ContentHash.IsOne(thing.Hash) ? thing.Hash : null);

    // 看

    public async Task<RemoteVersion?> Look(string path, CancellationToken cancel) => await Get(path, cancel) is { IsFile: true } thing ? Version(thing) : null;

    /// <summary>单独问一样，没有就是空的。</summary>
    private async Task<Thing?> Get(string path, CancellationToken cancel)
    {
        var reply = await Ask("get_metadata", $"{{\"path\":{Json.Quote(Full(path))}}}", cancel);
        if (Tags(reply).Contains("not_found")) return null;
        return reply.Status == 200 ? Read(Json.Read(reply.Body)) : throw Refusal(reply, $"看“{path}”");
    }

    public async Task<(byte[] Data, RemoteVersion Version)> Read(string path, RemoteVersion? listed, CancellationToken cancel)
    {
        var doing = $"取“{path}”";
        var reply = await Carry("download", $"{{\"path\":{Json.Quote(Full(path), isPlain: true)}}}", null, cancel);
        // 刚没了的，重新看一遍再说。
        if (Tags(reply).Contains("not_found")) throw Refused.Changed();
        if (reply.Status != 200) throw reply.IsDone ? Short() : Refusal(reply, doing);
        // 是哪一版写在头里，和内容一定是同一份。没有这个头的，多半是登录页。
        if (reply.Header("Dropbox-API-Result") is not { } about) throw Short();
        var thing = Read(Json.Read(Encoding.UTF8.GetBytes(about)));
        if (thing.Size >= 0 && thing.Size != reply.Body.Length || ContentHash.IsOne(thing.Hash) && ContentHash.Of(reply.Body) != thing.Hash) throw Short();
        // 目录慢了半拍的，照刚取来的记：接着往回写，带的得是这一版。
        if (atlas.Find(path)?.CTag != thing.CTag) Put(thing, path);
        return (reply.Body, Version(thing));

        Trouble Short() => new(TroubleCode.BadServer, $"{doing}：没有收全，下次再取");
    }

    // 等着它说变了

    public bool IsReady => atlas.Marker is not null;

    /// <summary>挂着问一次，有变化马上回来。</summary>
    /// <returns>变了没有；下次再问之前要歇多久。</returns>
    public async Task<(bool HasChanged, TimeSpan Pause)> Listen(CancellationToken cancel)
    {
        const int timeout = 60;
        if (atlas.Marker is not { } marker) throw new Trouble(TroubleCode.Other, "还没有列过目录");
        var ask = new HttpAsk("POST", new Uri(Notify + "list_folder/longpoll"), HttpAsk.Table(("Content-Type", "application/json")),
            Encoding.UTF8.GetBytes($"{{\"cursor\":{Json.Quote(marker)},\"timeout\":{timeout}}}"))
        {
            // 它自己还会多拖最多一分半。
            Patience = TimeSpan.FromSeconds(timeout + 90 + 30),
        };
        var reply = await caller.Bare(ask, cancel);
        // 标记作废了，去问一次就会从头列。
        if (reply.Status == 409) return (true, TimeSpan.Zero);
        if (reply.Status != 200) throw Trouble.Of(Refusal(reply, "等着对面说变了"), "等着对面说变了");
        var page = Json.Read(reply.Body);
        return (page.Flag("changes") ?? throw Json.Broken(), TimeSpan.FromSeconds(Math.Clamp(page.Number("backoff") ?? 0, 0, 3_600)));
    }

    // 连上之前挑文件夹

    public async Task<IReadOnlyList<CloudFolder>> Folders(CancellationToken cancel)
    {
        var all = new List<Thing>();
        var reply = await Ask("list_folder", $"{{\"path\":{Json.Quote(origin.Path)},\"recursive\":false,\"include_deleted\":false,\"limit\":2000}}", cancel);
        for (var asked = new HashSet<string>(); ;)
        {
            if (Tags(reply).Contains("not_found")) throw Lost();
            if (reply.Status != 200) throw Refusal(reply, "看有哪些文件夹");
            var page = Json.Read(reply.Body);
            all.AddRange(page.List("entries").Where(entry => entry.Text(".tag") == "folder").Select(Read));
            if (page.Flag("has_more") != true) break;
            if (page.Text("cursor") is not { } cursor || !asked.Add(cursor)) throw new Trouble(TroubleCode.BadServer, "服务器给的文件列表翻不完");
            reply = await Ask("list_folder/continue", $"{{\"cursor\":{Json.Quote(cursor)}}}", cancel);
        }
        return [.. all.Where(thing => thing.Id != atlas.Root && !Skipped.Hides(thing.Name)).OrderBy(thing => thing.Name, Paths.Sorting).Select(thing => Folder(thing.Name))];
    }

    public async Task<CloudFolder> MakeFolder(string name, CancellationToken cancel)
    {
        if (Problem(name) is { } problem || name.Contains('/')) throw new Trouble(TroubleCode.InvalidName, Problem(name) ?? "名字里不能有 /");
        var reply = await Ask("create_folder_v2", $"{{\"path\":{Json.Quote(Full(name))},\"autorename\":false}}", cancel);
        if (Tags(reply).Contains("conflict")) throw new Trouble(TroubleCode.Exists, $"已经有“{name}”了");
        return reply.IsDone ? Folder(name) : throw Refusal(reply, $"新建文件夹“{name}”");
    }

    private CloudFolder Folder(string name) => new(name, origin with { Path = Full(name) });

    /// <summary>它不收的名字。</summary>
    private static string? Problem(string path)
    {
        foreach (var name in path.Split('/'))
        {
            if (name.Length == 0 || char.IsWhiteSpace(name[^1])) return $"{Name} 的名字结尾不能是空格";
            if (name.Contains('\\')) return $"{Name} 的名字里不能有 \\";
            if (name.Length > 255) return $"名字太长，{Name} 放不下";
        }
        return null;
    }
}
