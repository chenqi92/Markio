using System.Text;

namespace Markio;

/// <summary>S3 和照着它做的那些：MinIO、R2、阿里云、腾讯云。</summary>
internal sealed class S3 : IRemote, IBrowsing
{
    private readonly S3Signer signer;
    private readonly string bucket, prefix;
    private readonly ITransport transport;
    private readonly Origin.S3 origin;

    /// <summary>桶名放在主机名里，还是放在路径里。有的只认前一种。</summary>
    private volatile bool isHostStyle;

    /// <summary>这台设备的钟和对面差多少个刻度。差太多对面不认签名。</summary>
    private long skew;

    public string Identity { get; }

    public S3(Uri endpoint, string region, string bucket, string prefix, string keyId, string secret, ITransport transport)
    {
        signer = new S3Signer(endpoint, region.Length == 0 ? "us-east-1" : region, bucket, keyId, secret);
        var folder = string.Join('/', prefix.Split('/', StringSplitOptions.RemoveEmptyEntries));
        (this.bucket, this.prefix, this.transport) = (bucket, folder.Length == 0 ? "" : folder + "/", transport);
        isHostStyle = signer.IsHosted;
        origin = new Origin.S3(endpoint.OriginalString, region, bucket, folder, keyId);
        Identity = $"s3|{endpoint.GetLeftPart(UriPartial.Authority)}|{bucket}|{this.prefix}|{keyId}";
    }

    // 请求

    private Task<HttpReply> Send(string method, string key, CancellationToken cancel) => Send(method, key, HttpAsk.Table(), HttpAsk.Table(), null, cancel);

    private async Task<HttpReply> Send(
        string method, string key, Dictionary<string, string> query, Dictionary<string, string> headers, byte[]? body, CancellationToken cancel)
    {
        for (var turn = 0; turn < 3; turn++)
        {
            var isHosted = isHostStyle;
            var ask = signer.Sign(method, key, query, headers, body, isHosted, DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref skew)));
            var reply = await transport.Send(ask, cancel);
            if (reply.IsDone || Code(reply) is not { } code) return reply;
            if (code == "RequestTimeTooSkewed" && HttpDate.Read(reply.Header("Date")) is { } there) Interlocked.Exchange(ref skew, (there - DateTimeOffset.UtcNow).Ticks);
            else if (!isHosted && (code.Contains("Domain") || code.Contains("PathStyle"))) isHostStyle = true;
            else return reply;
        }
        throw new Trouble(TroubleCode.BadServer, "服务器一直不认这个地址");
    }

    private static string? Code(HttpReply reply)
    {
        const string head = "<Code>";
        var text = Encoding.UTF8.GetString(reply.Body.AsSpan(0, Math.Min(reply.Body.Length, 4_096)));
        var start = text.IndexOf(head, StringComparison.Ordinal);
        var end = start < 0 ? -1 : text.IndexOf("</Code>", start, StringComparison.Ordinal);
        return end < 0 ? null : text[(start + head.Length)..end];
    }

    private Exception Refusal(HttpReply reply, string doing) => Code(reply) switch
    {
        "InvalidAccessKeyId" or "SignatureDoesNotMatch" or "InvalidSecurity" or "ExpiredToken" => Refused.No(TroubleCode.BadCredentials, "访问密钥不对"),
        "NoSuchBucket" => Refused.No(TroubleCode.NotFound, $"没有叫“{bucket}”的桶"),
        "PermanentRedirect" or "AuthorizationHeaderMalformed" or "TemporaryRedirect" => Refused.No(TroubleCode.BadServer, "桶不在这个区域，看看地址和区域填得对不对"),
        // 两台设备同时带着条件写，对面让后到的重来。
        "ConditionalRequestConflict" or "PreconditionFailed" => Refused.Changed(),
        _ => reply.Status is >= 300 and < 400 ? new Trouble(TroubleCode.BadServer, "服务器让转到别处去，没有跟过去") : reply.Refusal(doing),
    };

    /// <summary>两边的引号写法不一样，统一成带引号的。</summary>
    private static RemoteVersion Version(string? tag, long size, DateTimeOffset? modified) => tag?.Trim('"') is { Length: > 0 } bare
        ? new RemoteVersion($"\"{bare}\"", Size: size, Modified: modified, IsSettled: true)
        : new RemoteVersion(Size: size, Modified: modified);

    private static RemoteVersion Version(HttpReply reply, long? size = null) =>
        Version(reply.Header("ETag"), size ?? reply.Promised ?? -1, HttpDate.Read(reply.Header("Last-Modified")));

    // 看

    public async Task<RemoteListing> List(CancellationToken cancel)
    {
        var (listing, token, seen) = (new RemoteListing(), (string?)null, new HashSet<string>());
        do
        {
            var query = HttpAsk.Table(("list-type", "2"), ("encoding-type", "url"), ("max-keys", "1000"), ("prefix", prefix));
            if (token is not null) query["continuation-token"] = token;
            var reply = await Send("GET", "", query, HttpAsk.Table(), null, cancel);
            if (reply.Status != 200) throw Trouble.Of(Refusal(reply, "打开这个桶"), "这个桶");
            if (S3Page.Read(reply.Body) is not { } page || !page.IsWhole(bucket, prefix)) throw new Trouble(TroubleCode.BadServer, "服务器给的文件列表不完整");
            foreach (var item in page.Items)
            {
                if (!item.Key.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var path = item.Key[prefix.Length..];
                // 斜杠结尾的是假装的文件夹。
                if (path.Length == 0 || path[^1] == '/' || Skipped.HidesPath(path)) continue;
                if (Paths.IsSound(path)) listing.Files.Add(new RemoteFile(path, Version(item.Tag, item.Size, item.Modified)));
                else listing.Unseen[path] = $"“{path}”这个名字放不进文件夹";
            }
            token = page.Next;
            // 同一页翻来翻去，永远列不完。
            if (token is not null && !seen.Add(token)) throw new Trouble(TroubleCode.BadServer, "服务器给的文件列表翻不完");
        }
        while (token is not null);
        return listing;
    }

    public async Task<RemoteVersion?> Look(string path, CancellationToken cancel)
    {
        var reply = await Send("HEAD", prefix + path, cancel);
        if (reply.Status == 404) return null;
        return reply.Status == 200 ? Version(reply) : throw Refusal(reply, $"看“{path}”");
    }

    public async Task<(byte[] Data, RemoteVersion Version)> Read(string path, RemoteVersion? listed, CancellationToken cancel)
    {
        var doing = $"取“{path}”";
        var reply = await Send("GET", prefix + path, cancel);
        if (reply.Status != 200) throw reply.IsDone ? new Trouble(TroubleCode.BadServer, $"{doing}：服务器给的不是整个文件") : Refusal(reply, doing);
        var size = reply.Body.Length;
        var version = Version(reply, size);
        if (reply.Promised is { } promised && promised != size) throw Short();
        // 登录页的状态也是 200，可是没有标记，收下就会并进正文里。
        if (version.Tag is null) throw new Trouble(TroubleCode.BadServer, $"{doing}：服务器给的不像是这个文件");
        if (listed is not null && listed.Tag == version.Tag) return listed.Size < 0 || listed.Size == size ? (reply.Body, listed) : throw Short();
        // 和目录里说的不一样，再问一遍才算。
        if (await Look(path, cancel) is not { } now || now.Tag != version.Tag) throw Refused.Changed();
        return now.Size < 0 || now.Size == size ? (reply.Body, now) : throw Short();

        Trouble Short() => new(TroubleCode.BadServer, $"{doing}：没有收全，下次再取");
    }

    // 写

    public async Task<RemoteVersion> Write(byte[] data, string path, RemoteVersion? old, RemoteTraits traits, CancellationToken cancel)
    {
        var headers = HttpAsk.Table(("content-type", Paths.IsDoc(path) ? "text/markdown; charset=utf-8" : "application/octet-stream"));
        if (traits.Guards(old)) headers[old is null ? "if-none-match" : "if-match"] = old?.Condition ?? "*";
        else
        {
            var there = await Look(path, cancel);
            if (there is null ? old is not null : old?.IsSame(there) != true) throw Refused.Changed();
        }
        var reply = await Send("PUT", prefix + path, HttpAsk.Table(), headers, data, cancel);
        if (!reply.IsDone) throw Refusal(reply, $"存“{path}”");
        // 整个收好才换上去，所以给的标记就是这一份的。
        if (traits.TellsTag && reply.Header("ETag") is not null) return Version(reply, data.Length);
        try
        {
            var (now, version) = await Read(path, null, cancel);
            return now.AsSpan().SequenceEqual(data) ? version : RemoteVersion.Unknown;
        }
        catch (Exception error) when (error is Trouble or Refused)
        {
            return RemoteVersion.Unknown;
        }
    }

    public async Task Remove(string path, RemoteVersion version, RemoteTraits traits, CancellationToken cancel)
    {
        var headers = HttpAsk.Table();
        if (traits.GuardsRemoval && version.Condition is { } tag) headers["if-match"] = tag;
        else
        {
            if (await Look(path, cancel) is not { } now) return;
            if (!version.IsSame(now)) throw Refused.Changed();
        }
        var reply = await Send("DELETE", prefix + path, HttpAsk.Table(), headers, null, cancel);
        if (!reply.IsDone && reply.Status != 404) throw Refusal(reply, $"删“{path}”");
    }

    /// <summary>S3 没有换名字这回事，引擎会先写新的再删旧的。</summary>
    public Task<RemoteVersion> Move(string from, string to, RemoteVersion version, RemoteTraits traits, CancellationToken cancel) =>
        throw Refused.No(TroubleCode.Other, "S3 不能直接换名字");

    // 连上之前挑文件夹

    public async Task<IReadOnlyList<CloudFolder>> Folders(CancellationToken cancel) => await Styled(async () =>
    {
        var (all, seen, token) = (new List<string>(), new HashSet<string>(), (string?)null);
        do
        {
            var query = HttpAsk.Table(("list-type", "2"), ("encoding-type", "url"), ("max-keys", "1000"), ("prefix", prefix), ("delimiter", "/"));
            if (token is not null) query["continuation-token"] = token;
            var reply = await Send("GET", "", query, HttpAsk.Table(), null, cancel);
            if (reply.Status != 200) throw Trouble.Of(Refusal(reply, "看有哪些文件夹"), "这个桶");
            if (S3Page.Read(reply.Body) is not { } page || !page.IsWhole(bucket, prefix)) throw new Trouble(TroubleCode.BadServer, "服务器给的文件列表不完整");
            all.AddRange(page.Folders.Where(one => one.StartsWith(prefix, StringComparison.Ordinal)).Select(one => one[prefix.Length..].Trim('/')));
            token = page.Next;
            if (token is not null && !seen.Add(token)) throw new Trouble(TroubleCode.BadServer, "服务器给的文件列表翻不完");
        }
        while (token is not null);
        return (IReadOnlyList<CloudFolder>)[.. all.Where(name => name.Length > 0 && !Skipped.Hides(name)).Distinct().Order(Paths.Sorting).Select(name => new CloudFolder(name, Inside(name)))];
    });

    /// <summary>桶里没有真的文件夹，照各家网页上的做法放一个斜杠结尾的空东西，别的软件也看得见。</summary>
    public async Task<CloudFolder> MakeFolder(string name, CancellationToken cancel)
    {
        if (name.Contains('/') || !Paths.IsSound(name)) throw new Trouble(TroubleCode.InvalidName, name.Length == 0 ? "要有个名字" : $"“{name}”不能当文件夹的名字");
        if ((await Folders(cancel)).Any(one => Paths.Same(one.Name, name))) throw new Trouble(TroubleCode.Exists, $"已经有“{name}”了");
        var reply = await Send("PUT", $"{prefix}{name}/", HttpAsk.Table(), HttpAsk.Table(), [], cancel);
        return reply.IsDone ? new CloudFolder(name, Inside(name)) : throw Refusal(reply, $"新建文件夹“{name}”");
    }

    private Origin Inside(string name) => origin with { Prefix = Paths.Join(origin.Prefix, name) };

    // 试

    public void Recall(RemoteTraits traits)
    {
        if (traits.IsHostStyle) isHostStyle = true;
    }

    public async Task<RemoteTraits> Probe(bool isWriting, CancellationToken cancel)
    {
        await Styled(() => List(cancel));
        if (!isWriting) return new RemoteTraits { IsHostStyle = isHostStyle };
        return await Answers.Agreed(traits => traits is { GuardsWrites: true, GuardsRemoval: true, TellsTag: true }, async () =>
        {
            var key = prefix + WebDav.Draft + Guid.NewGuid().ToString("N");
            try
            {
                return await Try(key, cancel) with { IsHostStyle = isHostStyle };
            }
            catch (Refused refused)
            {
                throw refused.Trouble;
            }
            finally
            {
                await Drop(key, cancel);
            }
        });
    }

    /// <summary>不认路径写法的，说法五花八门，干脆换另一种写法再试一次。</summary>
    private async Task<T> Styled<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (Trouble first) when (!isHostStyle && !first.IsAway && first.Code is not (TroubleCode.BadCredentials or TroubleCode.Untrusted))
        {
            isHostStyle = true;
            try
            {
                return await work();
            }
            catch (Trouble)
            {
                isHostStyle = false;
                throw first;
            }
        }
    }

    private async Task Drop(string key, CancellationToken cancel)
    {
        try
        {
            await Send("DELETE", key, cancel);
        }
        catch (Trouble)
        {
            // 自己放的，删不掉也不要紧。
        }
    }

    private async Task<RemoteTraits> Try(string key, CancellationToken cancel)
    {
        const string wrong = "\"00000000000000000000000000000000\"";
        var (one, two) = ("1"u8.ToArray(), "22"u8.ToArray());
        Task<HttpReply> Ask(string method, byte[]? body, params ReadOnlySpan<(string, string)> headers)
        {
            var table = HttpAsk.Table(headers);
            return Answers.Settled(() => Send(method, key, HttpAsk.Table(), table, body, cancel), cancel);
        }
        async Task<bool> Holds(byte[] data) => (await Ask("GET", null)).Holds(data, one, two);

        var first = await Ask("PUT", one);
        if (!first.IsDone) throw Refusal(first, "试着写一个文件");
        if (!await Holds(one) || Version(await Ask("HEAD", null)).Tag is not { } tag) throw Answers.Unreadable();
        var traits = new RemoteTraits { TellsTag = Version(first).Tag == tag };
        var isStrict = await Ask("PUT", two, ("if-match", wrong)).Is(Answer.Refused) && await Ask("PUT", two, ("if-none-match", "*")).Is(Answer.Refused) && await Holds(one);
        if (!isStrict) return traits;
        var isAllowed = await Ask("PUT", two, ("if-match", tag)).Is(Answer.Done);
        var writes = await Holds(two) && isAllowed;
        var isKept = await Ask("DELETE", null, ("if-match", wrong)).Is(Answer.Refused);
        return traits with { GuardsWrites = writes, GuardsRemoval = await Holds(two) && isKept };
    }
}
