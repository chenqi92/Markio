namespace Markio;

/// <summary>列目录：第一次把整个盘问完，以后只问变了什么。</summary>
internal sealed partial class OneDrive
{
    /// <summary>上次问到的地方太旧了，要从头问。</summary>
    /// <param name="next">对面说从哪里起。</param>
    private sealed class Outdated(Uri? next) : Exception
    {
        public Uri? Next => next;
    }

    private const string Lines = "/root/delta";

    /// <summary>最多这么多，再多就是别的用处的盘，不是笔记。</summary>
    private const int Most = 200_000;

    /// <summary>公司的盘不给 <c>cTag</c>，一趟里最多为它单独问这么多夹、这么多个。只有测试会改小。</summary>
    internal int MostAsked { get; set; } = 200;

    public async Task<RemoteListing> List(CancellationToken cancel)
    {
        missing.Clear();
        var since = atlas.Marker is { } marker ? Percent.Exact(marker) : null;
        if (walk?.Marker != atlas.Marker) walk = null;
        walk ??= new Walk(atlas.Marker, IsFresh: since is null) { Next = since ?? Url(Lines) };
        for (var turn = 0; turn < 3; turn++)
        {
            try
            {
                await See(walk, cancel);
                walk = null;
                return Listed();
            }
            catch (Outdated outdated)
            {
                // 从头列。没列完以前，手上的样子和标记都不动：这次没出现的，不能当成删了。
                walk = new Walk(atlas.Marker, IsFresh: true) { Next = turn == 0 && outdated.Next is { } next && caller.IsOurs(next) ? next : Url(Lines) };
            }
            // 断了、让歇一会儿的，翻到哪里还在手上，下一趟接着翻。
            catch (Exception error) when (error is not Trouble { Code: TroubleCode.Busy or TroubleCode.Offline or TroubleCode.Slow })
            {
                walk = null;
                throw;
            }
        }
        walk = null;
        throw new Trouble(TroubleCode.BadServer, $"{Name} 的文件列表列到一半就作废了，下次再列");
    }

    /// <summary>
    /// 翻到一半的目录。头一次要翻过整个盘，几百几千页：对面让歇一会儿、断了的，下一趟从那一页接着翻，每次从头来可能永远翻不完。没翻完以前，账本和手上的样子都不动。
    /// </summary>
    /// <param name="Marker">那时候手上的标记。</param>
    /// <param name="IsFresh">从头列的。</param>
    private sealed record Walk(string? Marker, bool IsFresh)
    {
        /// <summary>接下来问哪一页，都翻完了是空的。</summary>
        public Uri? Next { get; set; }

        /// <summary>最后给的标记。</summary>
        public string? Last { get; set; }

        /// <summary>说到过的，以最后一次为准，空的是没了。</summary>
        public Dictionary<string, Thing?> Seen { get; } = [];

        /// <summary>看过就扔的那些在哪几个文件夹里。</summary>
        public HashSet<string> Away { get; } = [];
        public HashSet<string> Asked { get; } = [];
    }

    private Walk? walk;

    private RemoteListing Listed()
    {
        var listing = new RemoteListing { IsWhole = true, IsCaseBlind = true };
        foreach (var (path, thing) in atlas.All)
        {
            if (thing.IsFolder || Skipped.HidesPath(path)) continue;
            if (thing.IsFile && Paths.IsSound(path)) listing.Files.Add(new RemoteFile(path, Version(thing)));
            else listing.Unseen[path] = thing.Why ?? $"“{thing.Name}”这个名字放不进文件夹";
        }
        return listing;
    }

    /// <summary>接着问到底，拿到最后的标记才算数。</summary>
    private async Task See(Walk now, CancellationToken cancel)
    {
        // 存着的那个地址，隔了一阵可能就不认了。
        for (var isSaved = !now.IsFresh || now.Asked.Count > 0; now.Next is { } next; isSaved = false)
        {
            var reply = await caller.Ask(new HttpAsk("GET", next, HttpAsk.Table()), cancel);
            if (reply.Status == 410 || isSaved && reply.Status is 400 or 404) throw new Outdated(Percent.Exact(reply.Header("Location") ?? ""));
            if (reply.Status != 200) throw Trouble.Of(Refusal(reply, "列目录"), "列目录");
            var page = Json.Read(reply.Body);
            var fresh = new List<Thing>();
            foreach (var item in page.List("value"))
            {
                var id = Own(item.Text("id") ?? throw Json.Broken());
                now.Seen[id] = item.Get("deleted") is null ? Read(item) : null;
                if (now.Seen[id] is { } thing) fresh.Add(thing);
            }
            if (now.IsFresh) Forget(fresh, now.Seen, now.Away);
            now.Asked.Add(next.OriginalString);
            if (page.Text("@odata.nextLink") is { } more)
            {
                now.Next = Percent.Exact(more) ?? throw Json.Broken();
                // 翻来翻去还是那一页的，永远列不完。
                if (now.Asked.Contains(now.Next.OriginalString)) throw new Trouble(TroubleCode.BadServer, "服务器给的文件列表翻不完");
            }
            // 两样都没有的，是没说完。
            else (now.Last, now.Next) = (page.Text("@odata.deltaLink") ?? throw Json.Broken(), null);
        }
        if (Percent.Exact(now.Last!) is not { } last || !caller.IsOurs(last)) throw Json.Broken();
        atlas.Settle(await Drawn(now.Seen, now.Away, now.IsFresh, cancel), now.Last!);
        // 编号的写法只记里面的。整个盘的都留着的话，几十万个文件要占上百 MB。
        var kept = atlas.Things;
        foreach (var (key, id) in spelled) if (!kept.ContainsKey(id)) spelled.TryRemove(key, out _);
    }

    /// <summary>头一次要翻过整个盘，别处的文件看过就扔，只记下是哪几个文件夹里的：万一翻着的时候那一夹挪了进来，还要回去补。</summary>
    private void Forget(List<Thing> fresh, Dictionary<string, Thing?> seen, HashSet<string> away)
    {
        foreach (var thing in fresh)
        {
            if (thing.IsFolder || thing.Up is not { } up || !IsElsewhere(up)) continue;
            seen.Remove(thing.Id);
            away.Add(up);
        }

        // 一直找到最外面都没有碰到要的那个文件夹。还有没说到的，先留着。
        bool IsElsewhere(string id)
        {
            for (var count = 0; count < 1_000; count++)
            {
                if (id == atlas.Root || seen.GetValueOrDefault(id) is not { } folder) return false;
                if (folder.Up is null) return true;
                id = folder.Up;
            }
            return false;
        }
    }

    /// <summary>把说到的并进手上的样子，只留要的那个文件夹里的。</summary>
    private async Task<IEnumerable<Thing>> Drawn(Dictionary<string, Thing?> seen, HashSet<string> away, bool isFresh, CancellationToken cancel)
    {
        var old = atlas.Things;
        var world = isFresh ? [] : new Dictionary<string, Thing>(old);
        foreach (var (id, thing) in seen)
        {
            if (thing is null) world.Remove(id);
            // 没说在哪里的，还在原来的地方。
            else world[id] = thing.Up is null && old.GetValueOrDefault(id)?.Up is { } up ? thing with { Up = up } : thing;
        }
        // 文件夹自己没了，不等于里面空了。
        if (world.GetValueOrDefault(atlas.Root) is not { IsFolder: true } root) throw Lost();
        world[root.Id] = root with { Up = null };
        var inside = new Dictionary<string, bool> { [root.Id] = true };
        var all = world.Values.Where(thing => IsInside(thing.Id)).ToDictionary(thing => thing.Id);

        // 从别处整夹挪进来的，里面的不会说，要自己去看。刚建的也看一眼，分不出来。
        var fresh = new Queue<string>(all.Values.Where(thing => thing.IsFolder && (isFresh ? away.Contains(thing.Id) : !old.ContainsKey(thing.Id))).Select(thing => thing.Id));
        while (fresh.TryDequeue(out var id))
        {
            foreach (var thing in await Children(id, "列目录", cancel) ?? [])
            {
                // 列目录时说到过的，以那一次为准。
                if (seen.ContainsKey(thing.Id) || !all.TryAdd(thing.Id, thing)) continue;
                if (thing.IsFolder) fresh.Enqueue(thing.Id);
            }
        }
        if (all.Count > Most) throw new Trouble(TroubleCode.TooLarge, "这个文件夹里的文件太多");
        // 公司的盘列目录时不给 cTag。标记没变过的，还是上次知道的那个。
        foreach (var id in seen.Keys)
        {
            if (all.GetValueOrDefault(id) is { IsFile: true, CTag: null } thing && old.GetValueOrDefault(id) is { CTag: { } tag } before && before.ETag == thing.ETag) all[id] = thing with { CTag = tag };
        }
        await Tell(all, old, seen.Keys, cancel);
        return all.Values;

        bool IsInside(string id)
        {
            if (inside.TryGetValue(id, out var known)) return known;
            // 先记成不在，绕了圈的到这里就停。
            inside[id] = false;
            // 上面每一级都得是文件夹：笔记本是一整个，里面的文件不能单个动。
            return inside[id] = world.TryGetValue(id, out var thing) && thing.Up is { } up && world.TryGetValue(up, out var above) && above.IsFolder && IsInside(up);
        }
    }

    /// <summary>列一夹、单独问一个的时候，对面给不给 <c>cTag</c>。问过不给的就不再问。</summary>
    private bool tellsInside = true, tellsAlone = true;

    /// <summary>
    /// 这次说到的里面没给 <c>cTag</c> 的，一夹一夹地问来：只有它分得清是内容改过，还是标记自己长了。不知道的话，标记一长就要把那一篇重新取一遍。
    /// </summary>
    private async Task Tell(Dictionary<string, Thing> all, Dictionary<string, Thing> old, IEnumerable<string> seen, CancellationToken cancel)
    {
        var left = MostAsked;
        foreach (var folder in seen.Select(id => all.GetValueOrDefault(id)).OfType<Thing>().Where(thing => thing is { IsFile: true, CTag: null, Up: not null }).GroupBy(thing => thing.Up!).ToList())
        {
            // 只有一两篇的，单独问更省：那一夹里可能有几千篇。
            var isFew = folder.Count() <= 2;
            try
            {
                if (!isFew && tellsInside && left-- > 0)
                {
                    var inside = (await Children(folder.Key, "列目录", cancel) ?? []).FindAll(thing => thing.IsFile);
                    tellsInside = inside.Count == 0 || inside.Exists(thing => thing.CTag is not null);
                    inside.ForEach(Note);
                }
                // 列一夹时也不给的，再单独问看着没改、标记却长了的那几个：省得取一遍。
                if ((isFew || !tellsInside) && tellsAlone)
                {
                    foreach (var thing in folder.Where(thing => isFew || old.GetValueOrDefault(thing.Id) is { Hash: not null } before && before.Hash == thing.Hash && before.Size == thing.Size))
                    {
                        if (!tellsAlone || left-- <= 0) break;
                        if (await Get(Item(thing.Id), "列目录", cancel) is not { IsFile: true } told) continue;
                        tellsAlone = told.CTag is not null;
                        Note(told);
                    }
                }
            }
            catch (Exception error) when (error is Refused or Trouble { IsAway: false, Code: not (TroubleCode.Busy or TroubleCode.BadCredentials) })
            {
                // 只是想少取几遍才多问的，这一夹不让看，不能连目录都算没列成。
            }
            if (left <= 0) return;
        }

        // 问的这会儿又变了的不算，下一趟再说。
        void Note(Thing told)
        {
            if (told.CTag is not null && all.GetValueOrDefault(told.Id) is { CTag: null } thing && thing.ETag == told.ETag) all[told.Id] = thing with { CTag = told.CTag };
        }
    }

    /// <summary>一个文件夹里直接有的。文件夹不在了是空的。</summary>
    private async Task<List<Thing>?> Children(string id, string doing, CancellationToken cancel)
    {
        var (all, asked) = (new List<Thing>(), new HashSet<string>());
        for (var next = Url($"{Item(id)}/children?$top=200"); ;)
        {
            if (!asked.Add(next.OriginalString)) throw new Trouble(TroubleCode.BadServer, "服务器给的文件列表翻不完");
            var reply = await caller.Ask(new HttpAsk("GET", next, HttpAsk.Table()), cancel);
            if (reply.Status == 404) return null;
            if (reply.Status != 200) throw Trouble.Of(Refusal(reply, doing), doing);
            var page = Json.Read(reply.Body);
            all.AddRange(page.List("value").Select(Read));
            if (page.Text("@odata.nextLink") is not { } more) return all;
            next = Percent.Exact(more) ?? throw Json.Broken();
        }
    }
}
