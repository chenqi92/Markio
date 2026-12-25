using System.Globalization;
using System.Text.Json;

namespace Markio;

/// <summary>百度网盘只读来源：没有可靠的条件覆盖接口，一律只收不发。</summary>
internal sealed class BaiduRemote(Origin.Baidu initial, Key key, ITransport transport) : IRemote, IBrowsing
{
    private const string ApiHost = "pan.baidu.com";
    private const string Base = "https://pan.baidu.com";

    private readonly Lock gate = new();
    private Origin.Baidu origin = initial;
    private readonly Breather breather = new("百度网盘");

    public string Identity
    {
        get
        {
            lock (gate) return $"baidu|{origin.Account}|{origin.Path}";
        }
    }

    public Origin? Settled
    {
        get
        {
            lock (gate) return origin;
        }
    }

    public bool IsExact => true;
    public bool HasOwnTags => true;

    private async Task<string> AccessToken(CancellationToken cancel)
    {
        if (key.ServiceId is { } svc && svc != "baidu") throw Tokens.Elsewhere();
        var plain = await key.Ready(cancel).ConfigureAwait(false);
        return plain.Length > 0 ? plain : throw Tokens.Expired();
    }

    public async Task<RemoteTraits> Probe(bool isWriting, CancellationToken cancel)
    {
        var token = await AccessToken(cancel).ConfigureAwait(false);
        var info = await AskJson($"{Base}/rest/2.0/xpan/nas?method=uinfo", [], token, cancel).ConfigureAwait(false);
        if (info.Number("uk") is { } uk)
        {
            lock (gate) origin = origin with { Account = uk.ToString(CultureInfo.InvariantCulture) };
        }
        else if (info.Text("baidu_name") is { Length: > 0 } name)
        {
            lock (gate) if (origin.Account.Length == 0) origin = origin with { Account = name };
        }
        string folder;
        lock (gate) folder = origin.Path;
        if (folder.Length > 0)
        {
            _ = await AskJson($"{Base}/rest/2.0/xpan/file?method=list", [("dir", folder), ("start", "0"), ("limit", "1")], token, cancel).ConfigureAwait(false);
        }
        return new RemoteTraits();
    }

    public async Task<IReadOnlyList<CloudFolder>> Folders(CancellationToken cancel)
    {
        var token = await AccessToken(cancel).ConfigureAwait(false);
        Origin.Baidu cur;
        lock (gate) cur = origin;
        var dir = cur.Path.Length == 0 ? "/" : cur.Path;
        var list = new List<CloudFolder>();
        var start = 0;
        const int limit = 1000;
        while (true)
        {
            var page = await AskJson(
                $"{Base}/rest/2.0/xpan/file?method=list",
                [("dir", dir), ("folder", "1"), ("start", start.ToString(CultureInfo.InvariantCulture)), ("limit", limit.ToString(CultureInfo.InvariantCulture))],
                token,
                cancel).ConfigureAwait(false);
            var items = page.List("list").ToList();
            foreach (var item in items)
            {
                if (item.Number("isdir") != 1) continue;
                var fullPath = item.Text("path") ?? "";
                var name = item.Text("server_filename") ?? (fullPath.Length > 0 ? Paths.Name(fullPath) : "");
                if (name.Length == 0 || Skipped.Hides(name)) continue;
                var nextPath = fullPath.Length > 0 ? fullPath : (dir == "/" ? $"/{name}" : $"{dir}/{name}");
                list.Add(new CloudFolder(name, new Origin.Baidu(Path: nextPath, Account: cur.Account)));
            }
            if (items.Count < limit) break;
            start += items.Count;
        }
        return [.. list.OrderBy(f => f.Name, Paths.Sorting)];
    }

    public Task<CloudFolder> MakeFolder(string name, CancellationToken cancel) =>
        throw new Trouble(TroubleCode.ReadOnly, "百度网盘来源只读，不能新建文件夹");

    public async Task<RemoteListing> List(CancellationToken cancel)
    {
        var token = await AccessToken(cancel).ConfigureAwait(false);
        string rootPath;
        lock (gate) rootPath = origin.Path;
        var dir = rootPath.Length == 0 ? "/" : rootPath;
        var prefix = dir == "/" ? "/" : $"{dir.TrimEnd('/')}/";
        var listing = new RemoteListing { IsWhole = true };
        long cursor = 0;
        const int limit = 1000;

        while (true)
        {
            var page = await AskJson(
                $"{Base}/rest/2.0/xpan/multimedia?method=listall",
                [
                    ("path", dir),
                    ("recursion", "1"),
                    ("start", cursor.ToString(CultureInfo.InvariantCulture)),
                    ("limit", limit.ToString(CultureInfo.InvariantCulture)),
                ],
                token,
                cancel).ConfigureAwait(false);
            var items = page.List("list").ToList();
            foreach (var item in items)
            {
                if (item.Number("isdir") == 1) continue;
                if (item.Text("path") is not { } fullPath || !fullPath.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var rel = fullPath[prefix.Length..];
                if (rel.Length == 0 || rel.Split('/').Any(Skipped.Hides)) continue;
                if (!Paths.IsSound(rel))
                {
                    listing.Unseen[rel] = "名字在这台设备上放不下";
                    continue;
                }
                if (item.Number("fs_id") is not { } fsId) continue;
                var size = item.Number("size") ?? -1;
                var mtime = item.Number("server_mtime") ?? 0;
                var md5 = item.Text("md5") ?? "";
                var version = new RemoteVersion(
                    Tag: $"{fsId}:{md5}:{mtime}",
                    Size: size,
                    Modified: mtime > 0 ? DateTimeOffset.FromUnixTimeSeconds(mtime) : null,
                    IsSettled: true);
                listing.Files.Add(new RemoteFile(rel, version));
            }
            var hasMore = (page.Number("has_more") ?? 0) != 0;
            if (!hasMore || items.Count == 0) break;
            cursor = page.Number("cursor") ?? (cursor + items.Count);
        }
        listing.Files.Sort((a, b) => Paths.Sorting.Compare(a.Path, b.Path));
        return listing;
    }

    public async Task<RemoteVersion?> Look(string path, CancellationToken cancel)
    {
        var token = await AccessToken(cancel).ConfigureAwait(false);
        return (await FindEntry(path, token, cancel).ConfigureAwait(false))?.Version;
    }

    public async Task<(byte[] Data, RemoteVersion Version)> Read(string path, RemoteVersion? listed, CancellationToken cancel)
    {
        var token = await AccessToken(cancel).ConfigureAwait(false);
        long fsId;
        RemoteVersion baseVersion;
        if (listed?.Tag is { } tag && ParseFsId(tag) is { } parsed)
        {
            fsId = parsed;
            baseVersion = listed;
        }
        else
        {
            var found = await FindEntry(path, token, cancel).ConfigureAwait(false)
                ?? throw new Trouble(TroubleCode.NotFound, $"找不到“{path}”");
            (fsId, baseVersion) = found;
        }

        var meta = await AskJson(
            $"{Base}/rest/2.0/xpan/multimedia?method=filemetas",
            [("fsids", $"[{fsId.ToString(CultureInfo.InvariantCulture)}]"), ("dlink", "1")],
            token,
            cancel).ConfigureAwait(false);
        var entries = meta.List("list").ToList();
        if (entries.Count == 0) throw new Trouble(TroubleCode.NotFound, $"找不到“{path}”");
        var first = entries[0];
        var dlink = first.Text("dlink") ?? throw Json.Broken();
        var size = first.Number("size") ?? baseVersion.Size;
        var mtime = first.Number("server_mtime") ?? 0;
        var md5 = first.Text("md5") ?? "";
        var version = new RemoteVersion(
            Tag: $"{fsId}:{md5}:{mtime}",
            Size: size,
            Modified: mtime > 0 ? DateTimeOffset.FromUnixTimeSeconds(mtime) : baseVersion.Modified,
            IsSettled: true);
        var data = await Download(dlink, token, cancel).ConfigureAwait(false);
        return (data, version);
    }

    public Task<RemoteVersion> Write(byte[] data, string path, RemoteVersion? old, RemoteTraits traits, CancellationToken cancel) =>
        throw Refused.No(TroubleCode.ReadOnly, "百度网盘来源只读，不往网盘写回");

    public Task Remove(string path, RemoteVersion version, RemoteTraits traits, CancellationToken cancel) =>
        throw Refused.No(TroubleCode.ReadOnly, "百度网盘来源只读，不删除网盘文件");

    public Task<RemoteVersion> Move(string from, string to, RemoteVersion version, RemoteTraits traits, CancellationToken cancel) =>
        throw Refused.No(TroubleCode.ReadOnly, "百度网盘来源只读，不改名网盘文件");

    private static long? ParseFsId(string tag)
    {
        var colon = tag.IndexOf(':');
        if (colon <= 0) return null;
        return long.TryParse(tag.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
    }

    private async Task<(long FsId, RemoteVersion Version)?> FindEntry(string path, string token, CancellationToken cancel)
    {
        string rootPath;
        lock (gate) rootPath = origin.Path;
        var root = rootPath.TrimEnd('/');
        var parentRel = Paths.Folder(path);
        var dir = (root.Length == 0, parentRel.Length == 0) switch
        {
            (true, true) => "/",
            (true, false) => $"/{parentRel}",
            (false, true) => root,
            (false, false) => $"{root}/{parentRel}",
        };
        var targetName = Paths.Name(path);
        var start = 0;
        while (true)
        {
            var page = await AskJson(
                $"{Base}/rest/2.0/xpan/file?method=list",
                [("dir", dir), ("start", start.ToString(CultureInfo.InvariantCulture)), ("limit", "1000")],
                token,
                cancel).ConfigureAwait(false);
            var items = page.List("list").ToList();
            foreach (var item in items)
            {
                if (item.Number("isdir") == 1) continue;
                var name = item.Text("server_filename") ?? (item.Text("path") is { } p ? Paths.Name(p) : "");
                if (name == targetName && item.Number("fs_id") is { } fsId)
                {
                    var size = item.Number("size") ?? -1;
                    var mtime = item.Number("server_mtime") ?? 0;
                    var md5 = item.Text("md5") ?? "";
                    return (fsId, new RemoteVersion(
                        Tag: $"{fsId}:{md5}:{mtime}",
                        Size: size,
                        Modified: mtime > 0 ? DateTimeOffset.FromUnixTimeSeconds(mtime) : null,
                        IsSettled: true));
                }
            }
            if (items.Count < 1000) return null;
            start += items.Count;
        }
    }

    private async Task<JsonElement> AskJson(string endpoint, IReadOnlyList<(string, string)> query, string token, CancellationToken cancel)
    {
        breather.Check();
        var sep = endpoint.Contains('?') ? "&" : "?";
        (string, string)[] allFields = [.. query, ("access_token", token)];
        var urlText = $"{endpoint}{sep}{Tokens.Form(allFields)}";
        if (Percent.Exact(urlText) is not { Scheme: "https" } url || !url.Host.Equals(ApiHost, StringComparison.OrdinalIgnoreCase))
        {
            throw Json.Broken();
        }
        var reply = await transport.Send(
            new HttpAsk("GET", url, HttpAsk.Table(("Accept", "application/json"), ("Accept-Encoding", "identity"))),
            cancel).ConfigureAwait(false);
        if (reply.Status is 429 or 503) throw breather.Take(RetryAfter(reply));
        if (reply.Status == 401) throw Tokens.Expired();
        if (!reply.IsDone) throw new Trouble(TroubleCode.BadServer, $"百度网盘出错了（{reply.Status}）");
        var page = Json.Read(reply.Body);
        var errno = page.Number("errno") ?? 0;
        if (errno != 0) throw MapErrno(errno);
        return page;
    }

    private async Task<byte[]> Download(string dlink, string token, CancellationToken cancel)
    {
        breather.Check();
        var sep = dlink.Contains('?') ? "&" : "?";
        var startUrl = Percent.Exact($"{dlink}{sep}access_token={Percent.EncodeAll(token)}");
        var firstHost = startUrl?.Host.ToLowerInvariant() ?? "";
        if (startUrl is not { Scheme: "https" } ||
            !(firstHost == "d.pcs.baidu.com" || firstHost.EndsWith(".pcs.baidu.com", StringComparison.Ordinal) || firstHost.EndsWith(".baidupcs.com", StringComparison.Ordinal) || firstHost == ApiHost))
        {
            throw new Trouble(TroubleCode.BadServer, "百度网盘给的下载地址不安全，没有跟过去");
        }
        var current = startUrl;
        for (var step = 0; step < 6; step++)
        {
            var headers = step == 0
                ? HttpAsk.Table(("Accept-Encoding", "identity"), ("User-Agent", "pan.baidu.com"))
                : HttpAsk.Table(("Accept-Encoding", "identity"));
            var reply = await transport.Send(new HttpAsk("GET", current, headers), cancel).ConfigureAwait(false);
            if (reply.Status is 429 or 503) throw breather.Take(RetryAfter(reply));
            if (reply.Status == 401 && step == 0) throw Tokens.Expired();
            if (reply.Status is 301 or 302 or 303 or 307 or 308 && reply.Header("Location") is { } loc)
            {
                if (Percent.Exact(loc) is not { Scheme: "https" } next)
                {
                    throw new Trouble(TroubleCode.BadServer, "百度网盘跳转的地址不加密，没有跟过去");
                }
                current = next;
                continue;
            }
            if (!reply.IsDone)
            {
                var errno = Json.Maybe(reply.Body)?.Number("errno") ?? 0;
                if (errno != 0) throw MapErrno(errno);
                throw new Trouble(TroubleCode.BadServer, $"百度网盘下载失败（{reply.Status}）");
            }
            return reply.Body;
        }
        throw new Trouble(TroubleCode.BadServer, "百度网盘下载来回跳转太多次");
    }

    private Trouble MapErrno(long errno) => errno switch
    {
        -6 or 100 or 110 or 111 => Tokens.Expired(),
        -7 => new Trouble(TroubleCode.NoPermission, "百度网盘拒绝访问这个文件夹"),
        -9 or 31066 => new Trouble(TroubleCode.NotFound, "百度网盘上的文件夹或文件已经不在了"),
        31034 or 31326 => breather.Take(TimeSpan.FromSeconds(15)),
        _ => new Trouble(TroubleCode.BadServer, $"百度网盘出错了（errno {errno}）"),
    };

    private static TimeSpan? RetryAfter(HttpReply reply)
    {
        var text = reply.Header("Retry-After");
        if (double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var secs) && secs > 0)
        {
            return TimeSpan.FromSeconds(Math.Min(secs, 3600));
        }
        return null;
    }
}
