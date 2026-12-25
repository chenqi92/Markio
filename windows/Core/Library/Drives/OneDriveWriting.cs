namespace Markio;

/// <summary>写回去：样样带着版本，对面已经不是那一版就不收。</summary>
internal sealed partial class OneDrive
{
    /// <summary>一次传这么多。要是 320 KiB 的整数倍，还要小于 60 MiB。</summary>
    internal const int Slice = 32 * 320 * 1024;

    /// <summary>现在用的一片多大。只有测试会改小。</summary>
    internal int Piece { get; set; } = Slice;

    /// <summary>一片断了接着传，最多断这么多次。</summary>
    private const int Patience = 5;

    private const string Keep = "?@microsoft.graph.conflictBehavior=fail";

    /// <summary>开会话时说清楚撞了怎么办：没说的话，文档写着是不收，最后那一片会被退回来。</summary>
    private const string Fresh = "{\"item\":{\"@microsoft.graph.conflictBehavior\":\"fail\"}}", Over = "{\"item\":{\"@microsoft.graph.conflictBehavior\":\"replace\"}}";

    /// <summary>几个文件要同一个新文件夹的，只建一次。</summary>
    private readonly SemaphoreSlim making = new(1);

    /// <summary>已经在对面的，名字就是它收过的。</summary>
    public Trouble? Objection(string path, long size) => atlas.Find(path) is not null ? null
        : OneDriveNames.Problem(path, origin.Path, atlas.FolderAt(path.Split('/')[0]) is not null) is { } problem ? new Trouble(TroubleCode.InvalidName, problem)
        // 有的名字它会建到别处去，还说建好了。再传一次，别处就再多一个。
        : strayed.ContainsKey(path) ? new Trouble(TroubleCode.BadServer, $"{Name} 把“{Paths.Name(path)}”存到了别处，换个名字再传") : null;

    /// <summary>建到别处去过的。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> strayed = new(Paths.It);

    public async Task<RemoteVersion> Write(byte[] data, string path, RemoteVersion? old, RemoteTraits traits, CancellationToken cancel)
    {
        if (old is null) return await Create(data, path, traits.Guards(null), cancel);
        var thing = Same(path, old);
        if (data.Length == 0)
        {
            // 上传会话传不了空的，直接写又说不准认不认版本：先带着版本删，再新建。
            await Remove(path, old, traits, cancel);
            try
            {
                return await Create(data, path, traits.Guards(null), cancel);
            }
            catch (Refused no)
            {
                // 原来那份已经是我删掉的，不能说成“对面什么都没动”：那样人撤回来的字会被当成别人删的。
                throw new Trouble(no.Trouble.Code, no.Trouble.Message);
            }
        }
        var doing = $"存“{path}”";
        var reply = await Resumed(path, data, traits.GuardsWrites ? old.Tag : null, doing, cancel);
        if (reply is null)
        {
            var opened = await Guarded(thing, traits.GuardsWrites, tag => Ask("POST", $"{Item(thing.Id)}/createUploadSession", Over, tag, cancel), doing, cancel);
            if (opened.Status == 404) throw Refused.Changed();
            if (!opened.IsDone) throw Refusal(opened, doing);
            reply = await Upload(Lift(opened), data, path, old.Tag, 0, doing, cancel);
        }
        return Taken(reply, data, thing.Up, thing.Name, path, doing, thing.Id);
    }

    /// <summary>还得是说好的那一版。</summary>
    private Thing Same(string path, RemoteVersion version) => atlas.Find(path) is { IsFile: true } thing && thing.Tag is not null && thing.Tag == version.Tag ? thing : throw Refused.Changed();

    /// <param name="isSure">同名的它不会盖。靠不住的，紧挨着写看一眼。</param>
    private async Task<RemoteVersion> Create(byte[] data, string path, bool isSure, CancellationToken cancel)
    {
        var (doing, name) = ($"存“{path}”", Paths.Name(path));
        if (atlas.Near(path) is { } near)
        {
            throw Paths.Same(near.Path, path) && near.Thing.IsFile ? Refused.Changed()
                : Refused.No(TroubleCode.Exists, near.Thing.IsFile ? $"和对面的“{near.Thing.Name}”只差大小写，{Name} 放不下两个" : $"对面的“{near.Thing.Name}”已经是别的东西了，放不进去");
        }
        var folder = await Enter(Paths.Folder(path), cancel);
        if (!isSure && await Get(Item(folder, name), doing, cancel) is not null) throw Refused.Changed();
        HttpReply? reply;
        if (data.Length <= Piece)
        {
            // 不写明的话，已经有的会被直接盖掉。
            reply = await caller.Ask(new HttpAsk("PUT", Url($"{Item(folder, name)}:/content{Keep}"), HttpAsk.Table(("Content-Type", "application/octet-stream")), data), cancel);
        }
        else
        {
            reply = await Resumed(path, data, isSure ? folder : null, doing, cancel);
            if (reply is null)
            {
                var opened = await Ask("POST", $"{Item(folder, name)}:/createUploadSession", Fresh, null, cancel);
                if (opened.Status == 404) throw Refused.Changed();
                reply = opened.IsDone ? await Upload(Lift(opened), data, path, folder, 0, doing, cancel) : opened;
            }
        }
        // 上面的文件夹刚被删掉，重新看一遍再说。
        if (reply.Status == 404) throw Refused.Changed();
        return Taken(reply, data, folder, name, path, doing);
    }

    /// <summary>收好了。名字、位置要和说的一样，内容也要是传过去的那一份。</summary>
    /// <param name="id">换掉的是哪一个，新建的没有。</param>
    private RemoteVersion Taken(HttpReply reply, byte[] data, string? up, string name, string path, string doing, string? id = null)
    {
        if (reply.Status is not (200 or 201)) throw Refusal(reply, doing);
        var thing = Read(Json.Read(reply.Body));
        var isPlaced = IsIn(thing, up) && Paths.Same(thing.Name, name);
        if (!thing.IsFile || !(id is null ? isPlaced : thing.Id == id))
        {
            if (id is null) strayed[path] = true;
            throw new Trouble(TroubleCode.BadServer, $"{doing}：{Name} 存到别处去了");
        }
        atlas.Put(thing with { Up = thing.Up ?? up });
        // 还是那一个，只是传着的时候别人给它换了名字：照编号记下，下一趟跟着改名。挪出去的不算传成了，字还要在里面。
        if (!isPlaced && !atlas.Holds(thing.Id)) throw new Trouble(TroubleCode.Other, $"{doing}：它刚被挪到别处去了，下次再传");
        // 对面收下以后又改过它的（公司的盘会往 Office 文件里添东西），当成说不清是哪一版，下次取回来看。
        var isOther = thing.Hash is null ? thing.Size >= 0 && thing.Size != data.Length : QuickXor.IsOne(thing.Hash) && QuickXor.Of(data) != thing.Hash;
        return isOther ? RemoteVersion.Unknown : Version(thing);
    }

    /// <summary>传到一半的：往哪里传，是哪一份内容，盖的是哪一版、放进哪个文件夹。地址自己就是凭据，只留在手上。</summary>
    private sealed record Half(Uri Url, string Hash, string? Over);

    /// <summary>断了、让歇一会儿的，下一趟接着传，不从头来。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Half> halves = new(Paths.It);

    private static Uri Lift(HttpReply opened) => Percent.Exact(Json.Read(opened.Body).Text("uploadUrl") ?? "") ?? throw Json.Broken();

    /// <summary>上次传到一半的接着传。没有、变了、对面忘了的，返回空的，从头来。</summary>
    /// <param name="over">还是盖那一版、放进那个文件夹才接着用。空的是对面挡不住别人插进来，不能隔一阵再交。</param>
    private async Task<HttpReply?> Resumed(string path, byte[] data, string? over, string doing, CancellationToken cancel)
    {
        if (!halves.TryRemove(path, out var half) || over is null || half.Over != over || half.Hash != Digest.Version(data)) return null;
        try
        {
            return await Next(half.Url, data.Length, cancel) is { } at ? await Upload(half.Url, data, path, over, at, doing, cancel) : null;
        }
        catch (Trouble trouble) when (trouble.IsAway || trouble.Code == TroubleCode.Busy)
        {
            halves.TryAdd(path, half);
            throw;
        }
    }

    /// <summary>那一次会话接下来要从哪里传起。已经没了的是空的。</summary>
    private async Task<int?> Next(Uri url, int size, CancellationToken cancel)
    {
        var reply = await caller.Bare(new HttpAsk("GET", url, HttpAsk.Table()), cancel);
        if (!reply.IsDone || Json.Read(reply.Body).Get("nextExpectedRanges") is not { ValueKind: System.Text.Json.JsonValueKind.Array } all || all.GetArrayLength() == 0) return null;
        return int.TryParse(all[0].GetString()?.Split('-')[0], out var from) && from >= 0 && from < size ? from : null;
    }

    private Task<HttpReply> Send(Uri url, byte[] part, int at, int all, CancellationToken cancel) =>
        caller.Bare(new HttpAsk("PUT", url, HttpAsk.Table(("Content-Range", $"bytes {at}-{at + part.Length - 1}/{all}"), ("Content-Type", "application/octet-stream")), part), cancel);

    /// <summary>一片一片按顺序传，不带接口的令牌。最后那一片的回音丢了，成没成都有可能。</summary>
    /// <param name="at">从哪里传起。</param>
    private async Task<HttpReply> Upload(Uri url, byte[] data, string path, string? over, int at, string doing, CancellationToken cancel)
    {
        var (tries, isGone) = (0, false);
        try
        {
            while (true)
            {
                var size = Math.Min(Piece, data.Length - at);
                var isLast = at + size == data.Length;
                HttpReply? reply = null;
                Trouble? why = null;
                try
                {
                    reply = await Send(url, size == data.Length ? data : data[at..(at + size)], at, data.Length, cancel);
                    // 放不下的（507）再传也一样。
                    if (reply.Status >= 500 && reply.Status != 507) why = Trouble.Of(Refusal(reply, doing), doing);
                }
                catch (Trouble trouble) when (trouble.IsAway)
                {
                    why = trouble;
                }
                if (why is not null)
                {
                    if (isLast || tries >= Patience) throw why;
                    await Caller.Pause(tries++, cancel);
                    at = await Next(url, data.Length, cancel) ?? throw Unfinished();
                    continue;
                }
                if (reply!.Status == 202 && !isLast)
                {
                    at += size;
                    continue;
                }
                // 那一片它已经有了：问问要从哪里接着传。
                if (reply.Status == 416 && tries++ < Patience && await Next(url, data.Length, cancel) is { } next && next != at)
                {
                    at = next;
                    continue;
                }
                // 会话没了、这个地址不认了，下次整个重来。和登录没有关系，别的照传。
                if (reply.Status is 401 or 404) throw Unfinished();
                return reply.IsDone && reply.Status == 202 ? throw Json.Broken() : reply;
            }
        }
        catch (Trouble) when (data.Length > Piece && !isGone)
        {
            halves[path] = new Half(url, Digest.Version(data), over);
            throw;
        }

        Trouble Unfinished()
        {
            isGone = true;
            return new Trouble(TroubleCode.BadServer, $"{doing}：没有传完，下次再传");
        }
    }

    /// <summary>
    /// 带着版本去做。对面说不是那一版了就看一眼：还在原处、内容也没变的，只是标记自己长了，换上新的再试一次。只试一次。
    /// </summary>
    /// <param name="isSure">对面靠不靠得住。靠不住的先看一眼再做，版本照样带着，能挡一点是一点。</param>
    /// <param name="isWhole">名字、位置也要没变：删的、换名字的照编号做，只跟内容的那个标记看不出别人刚给它换了名字、挪到了别处。</param>
    private async Task<HttpReply> Guarded(Thing thing, bool isSure, Func<string?, Task<HttpReply>> work, string doing, CancellationToken cancel, bool isWhole = false)
    {
        string? Pick(Thing one) => isWhole ? one.ETag ?? one.CTag : one.Tag;
        var tag = isSure ? Pick(thing) : await Now();
        var reply = await work(tag);
        if (reply.Status != 412) return reply;
        tag = await Now();
        reply = await work(tag);
        if (reply.Status != 412) return reply;
        // 带名字、位置的那个标记没人动也一直在长：紧挨着再看一眼，还在原处的，用只跟内容的那个。
        if (isWhole && isSure && thing.CTag is { } steady && steady != tag)
        {
            await Now();
            reply = await work(steady);
            if (reply.Status != 412) return reply;
        }
        // 试本领时就是带着版本也不收的，只能靠刚看的那一眼。
        return isSure || await Now() != tag ? throw Refused.Changed() : await work(null);

        async Task<string?> Now()
        {
            var now = await Get(Item(thing.Id), doing, cancel);
            if (IsStill(thing, now)) return Pick(now!);
            // 看到的先记上：列目录可能慢半拍，还说是旧的那一版。
            if (now is not null) atlas.Put(now with { Up = now.Up ?? thing.Up });
            throw Refused.Changed();
        }
    }

    private static bool IsStill(Thing thing, Thing? now)
    {
        if (now is null || !now.IsFile || !IsIn(now, thing.Up) || now.Name != thing.Name) return false;
        if (thing.CTag is not null && now.CTag is not null) return thing.CTag == now.CTag;
        // 没有可比的 cTag 时看散列。文字对调几行散列可能不变，不冒这个险，重新取来看过再说。
        return thing.ETag is not null && thing.ETag == now.ETag || !Paths.IsDoc(thing.Name) && QuickXor.IsOne(thing.Hash) && thing.Hash == now.Hash && thing.Size == now.Size;
    }

    public async Task Remove(string path, RemoteVersion version, RemoteTraits traits, CancellationToken cancel)
    {
        var thing = Same(path, version);
        var doing = $"删“{path}”";
        // 不认版本的，先看的那一眼里就没了，也算删了。
        if (!traits.GuardsRemoval && await Get(Item(thing.Id), doing, cancel) is null)
        {
            atlas.Drop(thing.Id);
            return;
        }
        var reply = await Guarded(thing, traits.GuardsRemoval, tag => Ask("DELETE", Item(thing.Id), null, tag, cancel), doing, cancel, isWhole: true);
        if (!reply.IsDone && reply.Status != 404) throw Refusal(reply, doing);
        // 删成了什么都不会说。说了一堆的多半是登录页，当成删了的话，以后再也不会提起它。
        if (reply.IsDone && reply.Body.Length > 0) throw Json.Broken();
        atlas.Drop(thing.Id);
    }

    public async Task<RemoteVersion> Move(string from, string to, RemoteVersion version, RemoteTraits traits, CancellationToken cancel)
    {
        var (thing, doing) = (Same(from, version), $"给“{from}”换名字");
        if (atlas.Near(to) is { } near && near.Thing.Id != thing.Id) throw Refused.Changed();
        var (folder, name) = (await Enter(Paths.Folder(to), cancel), Paths.Name(to));
        var body = $"{{\"parentReference\":{{\"id\":{Json.Quote(folder)}}},\"name\":{Json.Quote(name)}}}";
        // 新名字上有没有东西，对面靠不住的自己看一眼。只改大小写的，看到的就是它自己。
        if (!traits.GuardsNewMove && await Get(Item(folder, name), doing, cancel) is { } there && there.Id != thing.Id) throw Refused.Changed();
        var reply = await Guarded(thing, traits.GuardsWrites, tag => Ask("PATCH", Item(thing.Id) + Keep, body, tag, cancel), doing, cancel, isWhole: true);
        if (reply.Status == 404) throw Refused.Changed();
        if (!reply.IsDone) throw Refusal(reply, doing);
        var now = Read(Json.Read(reply.Body));
        if (now.Id != thing.Id || !IsIn(now, folder) || !Paths.Same(now.Name, name)) throw new Trouble(TroubleCode.BadServer, $"{doing}：{Name} 换成了别的名字");
        // 换名字不动内容，cTag 该还是原来那个。回的里面没有的，照原来的记。
        now = now with { Up = folder, CTag = now.CTag ?? thing.CTag };
        atlas.Put(now);
        return thing.CTag is not null && now.CTag == thing.CTag ? Version(now) : RemoteVersion.Unknown;
    }

    /// <summary>这个文件夹的编号，没有就一级一级建出来。</summary>
    private async Task<string> Enter(string path, CancellationToken cancel)
    {
        if (atlas.FolderAt(path) is { } ready) return ready;
        await making.WaitAsync(cancel);
        try
        {
            return await Make(path);
        }
        finally
        {
            making.Release();
        }

        async Task<string> Make(string folder)
        {
            if (atlas.FolderAt(folder) is { } known) return known;
            if (atlas.Near(folder) is not null) throw Taken(folder);
            var (up, name, doing) = (await Make(Paths.Folder(folder)), Paths.Name(folder), $"新建文件夹“{folder}”");
            var reply = await Ask("POST", $"{Item(up)}/children", Folder(name), null, cancel);
            if (reply.Status == 404) throw Refused.Changed();
            if (reply.Status == 409)
            {
                // 别人刚建好的。不当成知道的记下：里面还有什么，下次列目录时再看。
                return await Get(Item(up, name), doing, cancel) is { } there ? there.IsFolder ? there.Id : throw Taken(folder) : throw Refused.Changed();
            }
            if (!reply.IsDone) throw Refusal(reply, doing);
            var made = Read(Json.Read(reply.Body));
            if (!made.IsFolder || !IsIn(made, up) || !Paths.Same(made.Name, name)) throw new Trouble(TroubleCode.BadServer, $"{doing}：{Name} 建到别处去了");
            atlas.Put(made with { Up = up });
            return made.Id;
        }

        static Refused Taken(string path) => Refused.No(TroubleCode.Exists, $"对面的“{Paths.Name(path)}”已经是别的东西了，放不进去");
    }

    // 试

    /// <summary>实测它认不认版本。样样都在自己建的一个文件夹里试，试完整个删掉。</summary>
    public async Task<RemoteTraits> Probe(bool isWriting, CancellationToken cancel)
    {
        var place = await Get(origin.Id.Length == 0 ? "/root" : Item(origin.Id), "打开这个文件夹", cancel);
        if (place is not { IsFolder: true }) throw Lost();
        if (origin.Id.Length == 0)
        {
            (origin, atlas) = (origin with { Id = place.Id }, new Atlas(place.Id));
            if (ledger is not null) atlas.Use(ledger);
        }
        if (!isWriting) return new RemoteTraits();
        return await Answers.Agreed(traits => traits is { GuardsWrites: true, GuardsRemoval: true, GuardsNewMove: true }, async () =>
        {
            const string doing = "试着写一个文件";
            var reply = await Ask("POST", $"{Item(origin.Id)}/children", Folder(Trial + Guid.NewGuid().ToString("N")), null, cancel);
            if (!reply.IsDone) throw Trouble.Of(Refusal(reply, doing), doing);
            var folder = Read(Json.Read(reply.Body)).Id;
            try
            {
                return await Try(folder, doing, cancel);
            }
            finally
            {
                try
                {
                    await Ask("DELETE", Item(folder), null, null, CancellationToken.None);
                }
                catch (Trouble)
                {
                    // 断了网的删不掉。名字是点开头的，两边都看不见它。
                }
            }
        });
    }

    internal const string Trial = ".markio-probe-";

    private async Task<RemoteTraits> Try(string folder, string doing, CancellationToken cancel)
    {
        var (one, two) = ("1"u8.ToArray(), "22"u8.ToArray());
        var made = await New("a.md");
        if (made.Status != 201) throw Trouble.Of(Refusal(made, doing), doing);
        var first = Read(Json.Read(made.Body));
        if (!IsIn(first, folder) || first.Name != "a.md" || first.Tag is null) throw Answers.Unreadable();
        // 同名的不盖。
        var isKept = (await New("a.md")).Status == 409;
        // 开好了还没传，别人先写了一版：再传过去要不收。只在开的时候核对的，中间那一下就会把别人的盖掉。
        var early = await Open(first, first.Tag);
        if (early.Status == 412 && await Get(Item(first.Id), doing, cancel) is { } again) early = await Open(first, again.Tag!);
        if (!early.IsDone) return new RemoteTraits { TellsTag = true };
        var written = await New("a.md", isKept: false);
        if (!written.IsDone) throw Trouble.Of(Refusal(written, doing), doing);
        var between = Read(Json.Read(written.Body));
        // 有的说版本不对，有的干脆说这一次作废了，都算没收。
        var isLate = (await Send(Lift(early), one, 0, one.Length, cancel)).Answer() == Answer.Refused;
        // 拿对的版本换得成，拿旧的换不成、也删不掉。迟到的那一次它要是收下了，对的就是那以后的。
        var tag = isLate ? between.Tag! : (await Get(Item(first.Id), doing, cancel))?.Tag ?? throw Answers.Unreadable();
        var isOpen = await Open(first, tag);
        if (!isOpen.IsDone) return new RemoteTraits { TellsTag = true };
        var put = await Send(Lift(isOpen), two, 0, two.Length, cancel);
        // 换不掉已经有的，改过的就永远传不上去，连的时候就要说。
        if (put.Status is 409 or 412) throw new Trouble(TroubleCode.BadServer, $"{Name} 不让换掉已经有的文件（{put.Status}）");
        if (put.Status is not (200 or 201)) throw Trouble.Of(Refusal(put, doing), doing);
        var second = Read(Json.Read(put.Body));
        var isHeld = isLate && second.Tag != first.Tag && (await Open(first, first.Tag)).Status == 412;
        var stays = (await Ask("DELETE", Item(first.Id), null, first.Tag, cancel)).Status == 412;
        var content = await caller.Fetch(new HttpAsk("GET", Url($"{Item(first.Id)}/content"), HttpAsk.Table()), cancel);
        var isWhole = content.IsDone && content.Body.AsSpan().SequenceEqual(two);
        // 换名字，新名字上有东西的换不成；空着的换得成。
        var other = await New("b.md");
        if (!other.IsDone) throw Trouble.Of(Refusal(other, doing), doing);
        var third = Read(Json.Read(other.Body));
        var isTaken = (await Rename(third, "a.md")).Status == 409;
        var canMove = (await Rename(third, "c.md")).IsDone;
        var isSure = isKept && isHeld && stays && isWhole && isTaken;
        // 有一样不对，就一样都不靠它，写之前自己先看。
        return new RemoteTraits { TellsTag = true, CanMove = canMove, GuardsWrites = isSure, GuardsRemoval = isSure, GuardsNewMove = isSure };

        Task<HttpReply> New(string name, bool isKept = true) =>
            caller.Ask(new HttpAsk("PUT", Url($"{Item(folder, name)}:/content{(isKept ? Keep : "")}"), HttpAsk.Table(("Content-Type", "application/octet-stream")), isKept ? one : [.. one, .. two]), cancel);

        Task<HttpReply> Open(Thing thing, string tag) => Ask("POST", $"{Item(thing.Id)}/createUploadSession", Over, tag, cancel);

        Task<HttpReply> Rename(Thing thing, string name) =>
            Ask("PATCH", Item(thing.Id) + Keep, $"{{\"parentReference\":{{\"id\":{Json.Quote(folder)}}},\"name\":{Json.Quote(name)}}}", null, cancel);
    }
}
