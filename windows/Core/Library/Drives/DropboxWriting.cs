using System.Text.Json;

namespace Markio;

/// <summary>写回去：写、删都带着版本，它自己核对。</summary>
internal sealed partial class Dropbox
{
    /// <summary>一次最多收 150 MB。再小一点就分片传，断了不用从头来。</summary>
    internal const int Slice = 8 << 20, Large = 32 << 20;

    /// <summary>现在用的一片多大、多大才分片。只有测试会改小。</summary>
    internal (int Piece, int Whole) Pieces { get; set; } = (Slice, Large);

    private const int Patience = 5;

    public Trouble? Objection(string path, long size) => atlas.Find(path) is null && Problem(path) is { } problem ? new Trouble(TroubleCode.InvalidName, problem) : null;

    private async Task<T> Alone<T>(Func<Task<T>> work, CancellationToken cancel)
    {
        await writing.WaitAsync(cancel);
        try
        {
            return await work();
        }
        finally
        {
            writing.Release();
        }
    }

    /// <summary>还得是说好的那一版。</summary>
    private Thing Same(string path, RemoteVersion version) => atlas.Find(path) is { IsFile: true, CTag: not null } thing && thing.CTag == version.Tag ? thing : throw Refused.Changed();

    public async Task<RemoteVersion> Write(byte[] data, string path, RemoteVersion? old, RemoteTraits traits, CancellationToken cancel)
    {
        var doing = $"存“{path}”";
        if (old is not null) Same(path, old);
        else if (atlas.Near(path) is { } near)
        {
            throw Paths.Same(near.Path, path) && near.Thing.IsFile ? Refused.Changed()
                : Refused.No(TroubleCode.Exists, near.Thing.IsFile ? $"和对面的“{near.Thing.Name}”只差大小写，{Name} 放不下两个" : $"对面的“{near.Thing.Name}”已经是别的东西了，放不进去");
        }
        return await Alone(async () =>
        {
            // 试本领时有一样没过的，写之前自己再看一眼。版本照样带着。
            if ((old is null ? !traits.Guards(null) : !traits.GuardsWrites) && await Get(path, cancel) is var now && (now?.CTag != old?.Tag || now is { IsFile: false })) throw Refused.Changed();
            var mode = old is null ? "\"add\"" : $"{{\".tag\":\"update\",\"update\":{Json.Quote(old.Tag!)}}}";
            // 内容一样也要报，不然看不出是撞上了；已经删了的也要报，不能悄悄放回去。
            var commit = $"{{\"path\":{Json.Quote(Full(path), isPlain: true)},\"mode\":{mode},\"autorename\":false,\"strict_conflict\":true,\"mute\":true}}";
            var reply = data.Length <= Pieces.Whole ? await Carry("upload", commit, data, cancel) : await Upload(data, commit, path, doing, cancel);
            if (reply.Status != 200) throw Refusal(reply, doing);
            var thing = Read(Json.Read(reply.Body));
            if (!Paths.Same(thing.Name.ToLowerInvariant(), Paths.Name(path).ToLowerInvariant())) throw new Trouble(TroubleCode.BadServer, $"{doing}：{Name} 存成了别的名字");
            Put(thing, path);
            return ContentHash.IsOne(thing.Hash) && ContentHash.Of(data) != thing.Hash ? RemoteVersion.Unknown : Version(thing);
        }, cancel);
    }

    /// <summary>记下刚写好的，上面几级文件夹它会自己建，也跟着记。</summary>
    private void Put(Thing thing, string path)
    {
        for (var (up, folder) = (thing.Up, Paths.Folder(path)); up is not null && up != atlas.Root && atlas.FolderAt(folder) is null; (up, folder) = (Above(up), Paths.Folder(folder)))
        {
            atlas.Put(new Thing(up, Above(up), Paths.Name(folder), Thing.Sort.Folder));
        }
        atlas.Put(thing);
    }

    /// <summary>传到一半的：哪一次会话，到了哪里，是哪一份内容。</summary>
    private sealed record Half(string Session, int At, string Hash);

    /// <summary>断了、让歇一会儿的，下一趟接着传，不从头来。</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Half> halves = new(Paths.It);

    /// <summary>大的一片一片传，最后一片才连着名字和版本一起交。对面那时候才核对版本，所以隔了一阵再接着传也不要紧。</summary>
    private async Task<HttpReply> Upload(byte[] data, string commit, string path, string doing, CancellationToken cancel)
    {
        var hash = ContentHash.Of(data);
        var half = halves.TryRemove(path, out var kept) && kept.Hash == hash ? kept : null;
        var (session, at, tries) = (half?.Session, half?.At ?? 0, 0);
        try
        {
            while (true)
            {
                var size = Math.Min(Pieces.Piece, data.Length - at);
                var isLast = session is not null && at + size == data.Length;
                HttpReply reply;
                try
                {
                    reply = await Send(data[at..(at + size)], isLast);
                }
                // 中间哪一片断了都能再来一次，到没到它自己知道。最后那一片不行：也许已经写成了。
                catch (Trouble trouble) when (trouble.IsAway && !isLast && tries < Patience)
                {
                    await Caller.Pause(tries++, cancel);
                    continue;
                }
                if (reply.Status >= 500)
                {
                    if (isLast || tries >= Patience) throw Trouble.Of(Refusal(reply, doing), doing);
                    await Caller.Pause(tries++, cancel);
                    continue;
                }
                // 那一片其实到了，照它说的接着传。最后一片也会：上一趟收下了，没来得及交，剩下的是空的，还要再交一次。
                if (session is not null && Correct(reply) is { } right && right > at && right <= data.Length && tries++ < Patience)
                {
                    at = right;
                    continue;
                }
                if (isLast && !Tags(reply).Contains("lookup_failed")) return reply;
                if (session is null)
                {
                    if (reply.Status != 200) return reply;
                    session = Json.Read(reply.Body).Text("session_id") ?? throw Json.Broken();
                    at = size;
                    continue;
                }
                if (reply.Status == 200)
                {
                    at += size;
                    continue;
                }
                // 会话没了、说不通的，整个重来。
                session = null;
                return reply.Status == 409 ? throw new Trouble(TroubleCode.BadServer, $"{doing}：没有传完，下次再传") : reply;
            }
        }
        catch (Trouble) when (session is not null)
        {
            halves[path] = new Half(session, at, hash);
            throw;
        }

        Task<HttpReply> Send(byte[] part, bool isLast)
        {
            if (session is null) return Carry("upload_session/start", "{\"close\":false}", part, cancel);
            var cursor = $"\"cursor\":{{\"session_id\":{Json.Quote(session, isPlain: true)},\"offset\":{at}}}";
            return isLast ? Carry("upload_session/finish", $"{{{cursor},\"commit\":{commit}}}", part, cancel) : Carry("upload_session/append_v2", $"{{{cursor},\"close\":false}}", part, cancel);
        }

        static int? Correct(HttpReply reply) =>
            reply.Status == 409 && Json.Maybe(reply.Body)?.Get("error") is { } error && (error.Number("correct_offset") ?? error.Get("lookup_failed")?.Number("correct_offset")) is { } offset ? (int)Math.Clamp(offset, 0, int.MaxValue) : null;
    }

    public async Task Remove(string path, RemoteVersion version, RemoteTraits traits, CancellationToken cancel)
    {
        var thing = Same(path, version);
        await Delete(path, thing, traits.GuardsRemoval, cancel);
    }

    /// <summary>只逐个删文件。文件夹带不了版本，里面刚放进来的会跟着没了，所以从不整夹删。</summary>
    private Task Delete(string path, Thing thing, bool isGuarded, CancellationToken cancel) => Alone(async () =>
    {
        if (!isGuarded)
        {
            var now = await Get(path, cancel);
            if (now is not null && now.CTag != thing.CTag) throw Refused.Changed();
        }
        var reply = await Ask("delete_v2", $"{{\"path\":{Json.Quote(Full(path))},\"parent_rev\":{Json.Quote(thing.CTag!)}}}", cancel);
        // 已经没了，也算删了。
        if (!reply.IsDone && !Tags(reply).Contains("not_found")) throw Refusal(reply, $"删“{path}”");
        // 没说删了哪一个的多半是登录页，当成删了的话，以后再也不会提起它。
        if (reply.IsDone && Json.Read(reply.Body).Get("metadata") is null) throw Json.Broken();
        atlas.Drop(thing.Id);
        return true;
    }, cancel);

    public async Task<RemoteVersion> Move(string from, string to, RemoteVersion version, RemoteTraits traits, CancellationToken cancel)
    {
        var thing = Same(from, version);
        if (atlas.Near(to) is { } near && near.Thing.Id != thing.Id) throw Refused.Changed();
        if (!string.Equals(Paths.Composed(from), Paths.Composed(to), StringComparison.OrdinalIgnoreCase)) return await Shift(from, to, thing, traits.GuardsNewMove, cancel);
        // 只改大小写的它不会改：先挪到旁边，再挪回来。断在中间的，下次列目录时接着挪。
        var aside = Paths.Join(Paths.Folder(from), Aside + Paths.Name(to));
        await Shift(from, aside, thing, traits.GuardsNewMove, cancel);
        if (atlas.Find(aside) is not { } parked) throw Json.Broken();
        RemoteVersion now;
        try
        {
            now = await Shift(aside, to, parked, traits.GuardsNewMove, cancel);
        }
        catch (Refused no)
        {
            // 旧名字已经是我挪走的，不能说成“对面什么都没动”。
            throw new Trouble(no.Trouble.Code, no.Trouble.Message);
        }
        return now.Tag is not null && atlas.Find(to)?.Hash == thing.Hash ? now : RemoteVersion.Unknown;
    }

    /// <summary>挪一次。对面没法核对挪的是哪一版，挪完看内容是不是原来那一份。</summary>
    /// <param name="isSure">新名字上已经有东西的，它不会盖。靠不住的，紧挨着动手看一眼。</param>
    private Task<RemoteVersion> Shift(string from, string to, Thing thing, bool isSure, CancellationToken cancel) => Alone(async () =>
    {
        var doing = $"给“{from}”换名字";
        if (!isSure && await Get(to, cancel) is not null) throw Refused.Changed();
        var reply = await Ask("move_v2", $"{{\"from_path\":{Json.Quote(Full(from))},\"to_path\":{Json.Quote(Full(to))},\"autorename\":false,\"allow_ownership_transfer\":false}}", cancel);
        if (Tags(reply).Contains("not_found")) throw Refused.Changed();
        if (reply.Status != 200) throw Refusal(reply, doing);
        var now = Read(Json.Read(reply.Body).Get("metadata") ?? throw Json.Broken());
        atlas.Drop(thing.Id);
        Put(now, to);
        return thing.Hash is not null && now.Hash == thing.Hash ? Version(now) : RemoteVersion.Unknown;
    }, cancel);

    // 试

    /// <summary>实测它认不认版本。样样都在自己建的一个文件夹里试，试完整个删掉。</summary>
    public async Task<RemoteTraits> Probe(bool isWriting, CancellationToken cancel)
    {
        const string doing = "试着写一个文件";
        var seen = await Ask("list_folder", $"{{\"path\":{Json.Quote(origin.Path)},\"recursive\":false,\"include_deleted\":false,\"limit\":1}}", cancel);
        if (Tags(seen).Contains("not_found")) throw Lost();
        if (seen.Status != 200) throw Trouble.Of(Refusal(seen, "打开这个文件夹"), "打开这个文件夹");
        if (!isWriting) return new RemoteTraits();
        return await Answers.Agreed(traits => traits is { GuardsWrites: true, GuardsRemoval: true, GuardsNewMove: true }, async () =>
        {
            var folder = OneDrive.Trial + Guid.NewGuid().ToString("N");
            try
            {
                return await Try(folder, doing, cancel);
            }
            finally
            {
                try
                {
                    // 这一夹是刚才自己建的，别人不会往里放。
                    await Ask("delete_v2", $"{{\"path\":{Json.Quote(Full(folder))}}}", CancellationToken.None);
                }
                catch (Trouble)
                {
                    // 断了网的删不掉。名字是点开头的，两边都看不见它。
                }
            }
        });
    }

    private async Task<RemoteTraits> Try(string folder, string doing, CancellationToken cancel)
    {
        var (one, two) = ("1"u8.ToArray(), "22"u8.ToArray());
        var made = await Put("a.md", one, "\"add\"");
        if (!made.IsDone) throw Trouble.Of(Refusal(made, doing), doing);
        var first = Read(Json.Read(made.Body));
        if (first.CTag is not { } old) throw Answers.Unreadable();
        // 同名的不盖，内容一样也要说出来。
        var isKept = IsRefused(await Put("a.md", one, "\"add\""));
        var written = await Put("a.md", two, Over(old));
        if (!written.IsDone) return new RemoteTraits { TellsTag = true };
        var isHeld = IsRefused(await Put("a.md", one, Over(old))) && IsRefused(await Put("a.md", two, Over(old)));
        var stays = IsRefused(await Ask("delete_v2", $"{{\"path\":{Json.Quote(Full($"{folder}/a.md"))},\"parent_rev\":{Json.Quote(old)}}}", cancel));
        var content = await Carry("download", $"{{\"path\":{Json.Quote(Full($"{folder}/a.md"), isPlain: true)}}}", null, cancel);
        var isWhole = content.IsDone && content.Body.AsSpan().SequenceEqual(two);
        var other = await Put("b.md", one, "\"add\"");
        if (!other.IsDone) throw Trouble.Of(Refusal(other, doing), doing);
        var isTaken = IsRefused(await Shift("a.md"));
        var canMove = (await Shift("c.md")).IsDone;
        var isSure = isKept && isHeld && stays && isWhole && isTaken;
        // 有一样不对，就一样都不靠它，写之前自己先看。
        return new RemoteTraits { TellsTag = true, CanMove = canMove, GuardsWrites = isSure, GuardsRemoval = isSure, GuardsNewMove = isSure };

        static bool IsRefused(HttpReply reply) => Tags(reply).Contains("conflict");

        static string Over(string rev) => $"{{\".tag\":\"update\",\"update\":{Json.Quote(rev)}}}";

        Task<HttpReply> Put(string name, byte[] data, string mode) =>
            Carry("upload", $"{{\"path\":{Json.Quote(Full($"{folder}/{name}"), isPlain: true)},\"mode\":{mode},\"autorename\":false,\"strict_conflict\":true,\"mute\":true}}", data, cancel);

        Task<HttpReply> Shift(string name) =>
            Ask("move_v2", $"{{\"from_path\":{Json.Quote(Full($"{folder}/b.md"))},\"to_path\":{Json.Quote(Full($"{folder}/{name}"))},\"autorename\":false,\"allow_ownership_transfer\":false}}", cancel);
    }
}
