using System.Text;
using System.Text.Json;

namespace Markio;

/// <summary>阿里云盘只读来源：开放接口有严格频率上限且无条件覆盖保障，一律只收不发。</summary>
internal sealed class AlipanRemote : IRemote, IBrowsing
{
    private const string Host = "openapi.alipan.com";
    private const string Base = "https://openapi.alipan.com";

    private readonly Lock gate = new();
    private Origin.Alipan origin;
    private readonly Caller caller;

    public AlipanRemote(Origin.Alipan initial, Key key, ITransport transport)
    {
        origin = initial;
        caller = new Caller("阿里云盘", "alipan", key, transport, Host);
    }

    public string Identity
    {
        get
        {
            lock (gate) return $"alipan|{origin.Drive}|{(origin.Id.Length == 0 ? "root" : origin.Id)}";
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

    private async Task<string> EnsureDrive(CancellationToken cancel)
    {
        lock (gate)
        {
            if (origin.Drive.Length > 0) return origin.Drive;
        }
        var reply = await PostJson("/adrive/v1.0/user/getDriveInfo", "{}", cancel).ConfigureAwait(false);
        var driveId = reply.Text("default_drive_id") ?? reply.Text("backup_drive_id") ?? reply.Text("resource_drive_id") ?? "";
        if (driveId.Length == 0) throw Json.Broken();
        lock (gate) origin = origin with { Drive = driveId };
        return driveId;
    }

    private string CurrentFolderId
    {
        get
        {
            lock (gate) return origin.Id.Length == 0 ? "root" : origin.Id;
        }
    }

    public async Task<RemoteTraits> Probe(bool isWriting, CancellationToken cancel)
    {
        var drive = await EnsureDrive(cancel).ConfigureAwait(false);
        var folderId = CurrentFolderId;
        if (folderId != "root")
        {
            _ = await PostJson(
                "/adrive/v1.0/openFile/get",
                $"{{\"drive_id\":{Json.Quote(drive)},\"file_id\":{Json.Quote(folderId)}}}",
                cancel).ConfigureAwait(false);
        }
        else
        {
            _ = await PostJson(
                "/adrive/v1.0/openFile/list",
                $"{{\"drive_id\":{Json.Quote(drive)},\"parent_file_id\":\"root\",\"limit\":1}}",
                cancel).ConfigureAwait(false);
        }
        return new RemoteTraits();
    }

    public async Task<IReadOnlyList<CloudFolder>> Folders(CancellationToken cancel)
    {
        var drive = await EnsureDrive(cancel).ConfigureAwait(false);
        Origin.Alipan cur;
        lock (gate) cur = origin;
        var parentId = cur.Id.Length == 0 ? "root" : cur.Id;
        var list = new List<CloudFolder>();
        var marker = "";
        while (true)
        {
            var markerField = marker.Length == 0 ? "" : $",\"marker\":{Json.Quote(marker)}";
            var page = await PostJson(
                "/adrive/v1.0/openFile/list",
                $"{{\"drive_id\":{Json.Quote(drive)},\"parent_file_id\":{Json.Quote(parentId)},\"type\":\"folder\",\"limit\":100{markerField}}}",
                cancel).ConfigureAwait(false);
            foreach (var item in page.List("items"))
            {
                if (item.Text("type") != "folder") continue;
                var id = item.Text("file_id") ?? "";
                var name = item.Text("name") ?? "";
                if (id.Length == 0 || name.Length == 0 || Skipped.Hides(name)) continue;
                var nextPath = cur.Path.Length == 0 ? $"/{name}" : $"{cur.Path.TrimEnd('/')}/{name}";
                list.Add(new CloudFolder(name, new Origin.Alipan(Id: id, Path: nextPath, Drive: drive)));
            }
            var next = page.Text("next_marker") ?? "";
            if (next.Length == 0) break;
            marker = next;
        }
        return [.. list.OrderBy(f => f.Name, Paths.Sorting)];
    }

    public Task<CloudFolder> MakeFolder(string name, CancellationToken cancel) =>
        throw new Trouble(TroubleCode.ReadOnly, "阿里云盘来源只读，不能新建文件夹");

    public async Task<RemoteListing> List(CancellationToken cancel)
    {
        var drive = await EnsureDrive(cancel).ConfigureAwait(false);
        var rootId = CurrentFolderId;
        var listing = new RemoteListing { IsWhole = true };
        var queue = new Queue<(string FolderId, string Prefix)>();
        queue.Enqueue((rootId, ""));

        while (queue.TryDequeue(out var current))
        {
            var marker = "";
            while (true)
            {
                var markerField = marker.Length == 0 ? "" : $",\"marker\":{Json.Quote(marker)}";
                var page = await PostJson(
                    "/adrive/v1.0/openFile/list",
                    $"{{\"drive_id\":{Json.Quote(drive)},\"parent_file_id\":{Json.Quote(current.FolderId)},\"limit\":100{markerField}}}",
                    cancel).ConfigureAwait(false);
                foreach (var item in page.List("items"))
                {
                    var name = item.Text("name") ?? "";
                    var id = item.Text("file_id") ?? "";
                    if (name.Length == 0 || id.Length == 0 || Skipped.Hides(name)) continue;
                    var rel = current.Prefix.Length == 0 ? name : $"{current.Prefix}/{name}";
                    if (!Paths.IsSound(rel))
                    {
                        listing.Unseen[rel] = "名字在这台设备上放不下";
                        continue;
                    }
                    if (item.Text("type") == "folder")
                    {
                        queue.Enqueue((id, rel));
                    }
                    else if (item.Text("type") == "file")
                    {
                        listing.Files.Add(new RemoteFile(rel, VersionOf(item)));
                    }
                }
                var next = page.Text("next_marker") ?? "";
                if (next.Length == 0) break;
                marker = next;
            }
        }
        listing.Files.Sort((a, b) => Paths.Sorting.Compare(a.Path, b.Path));
        return listing;
    }

    public async Task<RemoteVersion?> Look(string path, CancellationToken cancel)
    {
        var drive = await EnsureDrive(cancel).ConfigureAwait(false);
        return (await ResolvePath(path, drive, cancel).ConfigureAwait(false))?.Version;
    }

    public async Task<(byte[] Data, RemoteVersion Version)> Read(string path, RemoteVersion? listed, CancellationToken cancel)
    {
        var drive = await EnsureDrive(cancel).ConfigureAwait(false);
        string fileId;
        RemoteVersion version;
        if (listed?.Tag is { } tag && ParseFileId(tag) is { } parsed)
        {
            fileId = parsed;
            version = listed;
        }
        else
        {
            var found = await ResolvePath(path, drive, cancel).ConfigureAwait(false)
                ?? throw new Trouble(TroubleCode.NotFound, $"找不到“{path}”");
            (fileId, version) = found;
        }

        var dl = await PostJson(
            "/adrive/v1.0/openFile/getDownloadUrl",
            $"{{\"drive_id\":{Json.Quote(drive)},\"file_id\":{Json.Quote(fileId)},\"expire_sec\":900}}",
            cancel).ConfigureAwait(false);
        var urlText = dl.Text("url") ?? throw Json.Broken();
        if (Percent.Exact(urlText) is not { Scheme: "https" } dlUrl)
        {
            throw new Trouble(TroubleCode.BadServer, "阿里云盘给的下载地址不加密，没有跟过去");
        }
        var reply = await caller.Bare(
            new HttpAsk("GET", dlUrl, HttpAsk.Table(("Accept-Encoding", "identity"))),
            cancel).ConfigureAwait(false);
        if (!reply.IsDone) throw new Trouble(TroubleCode.BadServer, $"阿里云盘下载失败（{reply.Status}）");
        var size = dl.Number("size") ?? version.Size;
        return (reply.Body, version with { Size = size >= 0 ? size : reply.Body.Length });
    }

    public Task<RemoteVersion> Write(byte[] data, string path, RemoteVersion? old, RemoteTraits traits, CancellationToken cancel) =>
        throw Refused.No(TroubleCode.ReadOnly, "阿里云盘来源只读，不往网盘写回");

    public Task Remove(string path, RemoteVersion version, RemoteTraits traits, CancellationToken cancel) =>
        throw Refused.No(TroubleCode.ReadOnly, "阿里云盘来源只读，不删除网盘文件");

    public Task<RemoteVersion> Move(string from, string to, RemoteVersion version, RemoteTraits traits, CancellationToken cancel) =>
        throw Refused.No(TroubleCode.ReadOnly, "阿里云盘来源只读，不改名网盘文件");

    private static string? ParseFileId(string tag)
    {
        var colon = tag.IndexOf(':');
        return colon > 0 ? tag[..colon] : null;
    }

    private static RemoteVersion VersionOf(JsonElement item)
    {
        var id = item.Text("file_id") ?? "";
        var size = item.Number("size") ?? -1;
        var updated = item.Date("updated_at");
        var hash = (item.Text("content_hash") ?? "").ToUpperInvariant();
        var stamp = hash.Length > 0 ? hash : (item.Text("updated_at") ?? $"{size}");
        return new RemoteVersion(
            Tag: $"{id}:{stamp}",
            Size: size,
            Modified: updated,
            IsSettled: true);
    }

    private async Task<(string FileId, RemoteVersion Version)?> ResolvePath(string path, string drive, CancellationToken cancel)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        var parentId = CurrentFolderId;
        for (var idx = 0; idx < parts.Length; idx++)
        {
            var seg = parts[idx];
            var isLast = idx == parts.Length - 1;
            var marker = "";
            JsonElement? matched = null;
            while (matched is null)
            {
                var markerField = marker.Length == 0 ? "" : $",\"marker\":{Json.Quote(marker)}";
                var page = await PostJson(
                    "/adrive/v1.0/openFile/list",
                    $"{{\"drive_id\":{Json.Quote(drive)},\"parent_file_id\":{Json.Quote(parentId)},\"limit\":100{markerField}}}",
                    cancel).ConfigureAwait(false);
                foreach (var item in page.List("items"))
                {
                    if (item.Text("name") == seg)
                    {
                        matched = item;
                        break;
                    }
                }
                var next = page.Text("next_marker") ?? "";
                if (next.Length == 0) break;
                marker = next;
            }
            if (matched is not { } found) return null;
            if (isLast)
            {
                if (found.Text("type") != "file") return null;
                var id = found.Text("file_id") ?? "";
                return id.Length > 0 ? (id, VersionOf(found)) : null;
            }
            if (found.Text("type") != "folder") return null;
            parentId = found.Text("file_id") ?? "";
            if (parentId.Length == 0) return null;
        }
        return null;
    }

    private async Task<JsonElement> PostJson(string path, string body, CancellationToken cancel)
    {
        var url = new Uri($"{Base}{path}");
        var ask = new HttpAsk(
            "POST",
            url,
            HttpAsk.Table(("Content-Type", "application/json"), ("Accept", "application/json")),
            Encoding.UTF8.GetBytes(body));
        var reply = await caller.Ask(ask, cancel).ConfigureAwait(false);
        if (!reply.IsDone)
        {
            var errObj = Json.Maybe(reply.Body);
            var code = errObj?.Text("code") ?? "";
            throw code switch
            {
                "AccessTokenInvalid" or "AccessTokenExpired" or "TokenExpired" => Tokens.Expired(),
                "NotFound.File" or "NotFound.FileId" => new Trouble(TroubleCode.NotFound, "阿里云盘上的文件夹或文件已经不在了"),
                "ForbiddenFileInTheRecycleBin" or "ForbiddenNoPermissionFile" => new Trouble(TroubleCode.NoPermission, "阿里云盘拒绝访问这个文件夹"),
                "TooManyRequests" => caller.Rest(),
                _ => new Trouble(TroubleCode.BadServer, $"阿里云盘出错了（{reply.Status}）"),
            };
        }
        return Json.Read(reply.Body);
    }
}
