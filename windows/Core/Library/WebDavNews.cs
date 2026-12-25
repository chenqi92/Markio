using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Markio;

/// <summary>自己的服务端：一有变化马上知道，只去看变了的那几夹。写法在 <c>docs/v2/服务端接口.md</c> 第 7 节。</summary>
internal sealed partial class WebDav : IListening
{
    private const string Door = "dav";

    /// <summary>一次最多挂这么久，短于常见代理的一分钟。</summary>
    private const int LongestWait = 50;

    /// <summary>对面会说哪里变了的，隔这么久还是全看一遍：直接在那台机器上改的它不说。</summary>
    private static readonly TimeSpan Whole = TimeSpan.FromMinutes(5);

    /// <summary>给自己起的名字，随机的：自己做的，它就不会再告诉自己。</summary>
    private readonly string me = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));

    /// <summary>网站的地址，和来源是文档库里的哪一夹。地址长得不像的，不会是自己的服务端。</summary>
    private readonly (string Site, string Below)? post;

    private readonly Lock news = new();

    /// <summary>上次听到了哪里。</summary>
    private string mark = "";

    /// <summary>问过了，它不会说。</summary>
    private volatile bool isDeaf;

    /// <summary>上一次挂着好好地回来了，中间没断过。</summary>
    private bool isHearing;

    /// <summary>上次看到的样子，一夹一份。</summary>
    private Dictionary<string, Level>? levels;
    private long seenAt;

    /// <summary>手上的样子作废过几次。看着的时候作废的，看完也不能留。</summary>
    private int epoch;

    /// <summary>说变了、自己动过的，还没去看。数字是第几次说的：看着的时候又说了，还要再看。</summary>
    private readonly Dictionary<string, int> stale = Paths.Table<int>();
    private int told;

    private static (string, string)? PostOf(string home)
    {
        var url = new Uri(home);
        var parts = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // 网站不会在子路径下面。
        if (parts is not [Door, ..]) return null;
        return (url.GetLeftPart(UriPartial.Authority), string.Join('/', parts.Skip(1).Select(part => Percent.Decode(part) ?? part)));
    }

    /// <summary>照地址看，会不会是自己的服务端。是不是要问了才知道。</summary>
    public static bool MayListen(string address) => Uri.TryCreate(address.Trim(), UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && PostOf(url.GetLeftPart(UriPartial.Path)) is not null;

    public bool IsDeaf => post is null || isDeaf;

    public bool IsReady => !IsDeaf;

    public async Task<(bool HasChanged, TimeSpan Pause)> Listen(CancellationToken cancel)
    {
        if (post is not var (site, below) || isDeaf) return (false, TimeSpan.Zero);
        var since = mark;
        HttpReply reply;
        try
        {
            // 头一次不用等：先要一个位置，再去全看一遍，中间变的就不会漏。
            var url = Percent.Exact($"{site}/api/v1/changes?since={Percent.EncodeAll(since)}&wait={(since.Length == 0 ? 0 : LongestWait)}")!;
            var ask = new HttpAsk("GET", url, Named(HttpAsk.Table(("Accept", "application/json")))) { Patience = TimeSpan.FromSeconds(LongestWait + 20) };
            reply = await server.Send(ask, cancel);
            if (login.Learn(reply)) reply = await server.Send(ask, cancel);
        }
        catch
        {
            lock (news) isHearing = false;
            throw;
        }
        var said = reply.Status == 200 ? News.Of(reply.Body) : null;
        // 老的服务端，或者根本不是 Markio 的：只当 WebDAV 用，照平常的节奏来。
        if (reply.Status is 404 or 405 or 501 || reply.Status is >= 200 and < 400 && said is null)
        {
            isDeaf = true;
            lock (news) isHearing = false;
            return (false, TimeSpan.Zero);
        }
        if (said is null)
        {
            lock (news) isHearing = false;
            throw Trouble.Of(reply.Refusal("等着对面说变了"), "等着对面说变了");
        }
        lock (news)
        {
            var isOurs = said.All;
            if (said.All) Void();
            foreach (var path in said.Paths)
            {
                // 来源只是库里的一夹：别处变了不用管，上面几层变了就全看。
                if (below.Length > 0 && Paths.IsInside(below, path))
                {
                    Void();
                    isOurs = true;
                }
                else if (below.Length == 0 || Paths.IsInside(path, below))
                {
                    stale[below.Length == 0 ? path : path[(below.Length + 1)..]] = ++told;
                    isOurs = true;
                }
            }
            (mark, isHearing) = (said.Mark, true);
            return (isOurs, TimeSpan.Zero);
        }
    }

    private Dictionary<string, string> Named(IReadOnlyDictionary<string, string> headers)
    {
        var all = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
        if (!IsDeaf) all["Markio-Client"] = me;
        return all;
    }

    /// <summary>下一趟全看一遍：人点了“现在同步”。</summary>
    public void LookWhole()
    {
        lock (news) Void();
    }

    private void Void() => (levels, epoch) = (null, epoch + 1);

    /// <summary>自己写过、碰了壁的那一处，手上的样子不算数了。</summary>
    private void Stir(string path)
    {
        lock (news) stale[path] = ++told;
    }

    /// <summary>做一件会动对面的事。做成做不成，那一夹下一趟都要重新看。</summary>
    private async Task<T> Stirring<T>(string path, Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        finally
        {
            Stir(path);
        }
    }

    /// <summary>挂得好好的，就只看说变了的那几夹；不然从头看。</summary>
    public async Task<RemoteListing> List(CancellationToken cancel)
    {
        Dictionary<string, Level> known;
        KeyValuePair<string, int>[] asked;
        var start = new HashSet<string>(Paths.It) { "" };
        int turn;
        lock (news)
        {
            (asked, turn) = ([.. stale], epoch);
            var isWhole = !isHearing || levels is null || Stopwatch.GetElapsedTime(seenAt) > Whole;
            known = isWhole ? Paths.Table<Level>() : new Dictionary<string, Level>(levels!, Paths.It);
            if (!isWhole)
            {
                start.Clear();
                foreach (var (path, _) in asked)
                {
                    // 整个是一夹的，里面的都重新看。
                    foreach (var inside in known.Keys.Where(folder => Paths.IsInside(folder, path)).ToList()) known.Remove(inside);
                    var above = Paths.Folder(path);
                    while (above.Length > 0 && !known.ContainsKey(above)) above = Paths.Folder(above);
                    start.Add(above);
                }
            }
        }
        var began = Stopwatch.GetTimestamp();
        var isKept = known.Count > 0;
        var (listing, fresh) = (await Crawl(start, known, cancel), known);
        lock (news)
        {
            foreach (var (path, count) in asked) if (stale.GetValueOrDefault(path) == count) stale.Remove(path);
            // 没看成的那几夹，下一趟还要看。
            foreach (var folder in listing.Closed) stale[folder] = ++told;
            levels = isHearing && turn == epoch ? fresh : null;
            if (!isKept) seenAt = began;
        }
        return listing;
    }

    /// <summary>对面说的。</summary>
    private sealed record News(string Mark, bool All, IReadOnlyList<string> Paths)
    {
        /// <summary>看不懂的是空的，多半是登录页。</summary>
        public static News? Of(byte[] body)
        {
            try
            {
                using var page = JsonDocument.Parse(body);
                var root = page.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("mark", out var mark) || mark.ValueKind != JsonValueKind.String) return null;
                var paths = root.TryGetProperty("paths", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Where(one => one.ValueKind == JsonValueKind.String).Select(one => one.GetString()!.Trim('/')).Where(path => path.Length > 0).ToList() : [];
                return new News(mark.GetString()!, root.TryGetProperty("all", out var all) && all.ValueKind == JsonValueKind.True, paths);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    // 连上之前挑文件夹

    public async Task<IReadOnlyList<CloudFolder>> Folders(CancellationToken cancel)
    {
        var level = await Enter("", cancel);
        return [.. level.Folders.Order(Paths.Sorting).Select(name => new CloudFolder(name, Inside(name)))];
    }

    public async Task<CloudFolder> MakeFolder(string name, CancellationToken cancel)
    {
        if (name.Contains('/') || !Paths.IsSound(name)) throw new Trouble(TroubleCode.InvalidName, name.Length == 0 ? "要有个名字" : $"“{name}”不能当文件夹的名字");
        if ((await Enter("", cancel)).Folders.Exists(one => Paths.Same(one, name))) throw new Trouble(TroubleCode.Exists, $"已经有“{name}”了");
        var reply = await Send("MKCOL", Url(name, isFolder: true), HttpAsk.Table(), null, cancel);
        if (reply.Status == 405) throw new Trouble(TroubleCode.Exists, $"已经有“{name}”了");
        return reply.IsDone ? new CloudFolder(name, Inside(name)) : throw reply.Refusal($"新建文件夹“{name}”");
    }

    private Origin Inside(string name) => peerTemplate is { } peer
        ? peer with { Address = $"{home}{Percent.Encode(name)}/" }
        : new Origin.WebDav($"{home}{Percent.Encode(name)}/", user);
}
