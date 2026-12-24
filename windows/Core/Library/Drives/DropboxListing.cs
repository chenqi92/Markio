namespace Markio;

/// <summary>列目录：第一次整夹列完，以后拿着标记只问变了什么。</summary>
internal sealed partial class Dropbox
{
    private const int Most = 200_000;

    public async Task<RemoteListing> List(CancellationToken cancel)
    {
        var before = Halfway.Select(one => one.Thing.Id).ToHashSet();
        if (walk?.Marker != atlas.Marker) walk = null;
        try
        {
            if (!await See(walk ?? new Walk(atlas.Marker, IsFresh: atlas.Marker is null, atlas.Marker is null ? [] : atlas.Things), cancel)) await See(new Walk(atlas.Marker, IsFresh: true, []), cancel);
            walk = null;
        }
        catch (Trouble trouble) when (trouble.IsAway || trouble.Code == TroubleCode.Busy)
        {
            // 断了、让歇一会儿的，翻到哪里还在手上。
            throw;
        }
        catch
        {
            walk = null;
            throw;
        }
        if (canWrite) await Mend(before, cancel);
        return Listed();
    }

    private RemoteListing Listed()
    {
        var listing = new RemoteListing { IsWhole = true, IsCaseBlind = true };
        foreach (var (path, thing) in atlas.All)
        {
            // 名字换到一半的：旧名字、新名字都先当成说不清，不能以为它没了。
            if (Aim(thing) is { } name) listing.Unseen[Paths.Join(Paths.Folder(path), name)] = "对面正在给它换名字";
            if (thing.IsFolder || Skipped.HidesPath(path)) continue;
            if (thing.IsFile && Paths.IsSound(path)) listing.Files.Add(new RemoteFile(path, Version(thing)));
            else listing.Unseen[path] = thing.Why ?? $"“{thing.Name}”这个名字放不进文件夹";
        }
        return listing;
    }

    /// <summary>
    /// 翻到一半的目录。对面让歇一会儿、断了的，下一趟从那一页接着翻：大的目录要翻好几百页，每次从头来，可能永远翻不完。没翻完以前，账本和手上的样子都不动。
    /// </summary>
    /// <param name="Marker">那时候手上的标记。</param>
    /// <param name="IsFresh">从头列的。</param>
    /// <param name="All">翻到现在是什么样子。</param>
    private sealed record Walk(string? Marker, bool IsFresh, Dictionary<string, Thing> All)
    {
        /// <summary>接下来问哪一页，空的是第一页。</summary>
        public string? Next { get; set; } = IsFresh ? null : Marker;
        public bool IsGone { get; set; }
        public HashSet<string> Asked { get; } = [];
    }

    private Walk? walk;

    /// <summary>接着问到底。标记作废了是假的。</summary>
    private async Task<bool> See(Walk now, CancellationToken cancel)
    {
        const string doing = "列目录";
        var (all, isResumed) = (now.All, now == walk && now.Asked.Count > 0);
        walk = now;
        for (var isFirst = true; ; isFirst = false)
        {
            var reply = now.Next is null ? await Ask("list_folder", $"{{\"path\":{Json.Quote(origin.Path)},\"recursive\":true,\"include_deleted\":false,\"limit\":2000}}", cancel)
                : await Ask("list_folder/continue", $"{{\"cursor\":{Json.Quote(now.Next)}}}", cancel);
            var tags = Tags(reply);
            if (tags.Contains("reset")) return now.IsFresh && !isResumed ? throw new Trouble(TroubleCode.BadServer, $"{Name} 的标记刚给就作废了") : false;
            // 文件夹不见了，不等于里面空了。
            if (tags.Contains("not_found")) throw Lost();
            // 存着的标记它看不懂了，从头列。
            if (now.Next is not null && isFirst && reply.Status == 400) return false;
            if (reply.Status != 200) throw Trouble.Of(Refusal(reply, doing), doing);
            var page = Json.Read(reply.Body);
            foreach (var entry in page.List("entries")) Apply(entry);
            now.Next = page.Text("cursor") ?? throw Json.Broken();
            // 没说有没有了，就是没说完。
            if (page.Flag("has_more") is not { } hasMore) throw Json.Broken();
            if (all.Count > Most) throw new Trouble(TroubleCode.TooLarge, "这个文件夹里的文件太多");
            if (!hasMore)
            {
                if (now.IsGone) throw Lost();
                atlas.Settle(all.Values, now.Next);
                return true;
            }
            if (!now.Asked.Add(now.Next)) throw new Trouble(TroubleCode.BadServer, "服务器给的文件列表翻不完");
        }

        // 照给的先后一条一条来。
        void Apply(System.Text.Json.JsonElement entry)
        {
            var id = Rest(entry.Text("path_lower") ?? throw Json.Broken());
            if (id.Length == 0)
            {
                now.IsGone = entry.Text(".tag") == "deleted";
                if (now.IsGone) all.Clear();
                return;
            }
            switch (entry.Text(".tag"))
            {
                case "deleted":
                    if (all.Remove(id, out var gone)) Clear(gone);
                    return;
                // 同名的文件换成了文件夹，里面的留着；反过来，里面的都没了。
                case "folder": break;
                case "file":
                    if (all.GetValueOrDefault(id) is { } old) Clear(old);
                    break;
                default: throw Json.Broken();
            }
            now.IsGone = false;
            all[id] = Read(entry);
            // 上面的文件夹没单独说过的，照这一条里写的先补上。
            var shown = (entry.Text("path_display") ?? "").Split('/');
            for (var (up, at) = (Above(id), shown.Length - 2); up != atlas.Root && !all.ContainsKey(up); (up, at) = (Above(up), at - 1))
            {
                all[up] = new Thing(up, Above(up), at > 0 && at < shown.Length ? shown[at] : Paths.Name(up), Thing.Sort.Folder);
            }
        }

        // 要从头找一遍，只有文件夹才用得着：里面有东西的，它自己一定也在。
        void Clear(Thing thing)
        {
            if (!thing.IsFolder) return;
            var inside = thing.Id + "/";
            foreach (var inner in all.Keys.Where(one => one.StartsWith(inside, StringComparison.Ordinal)).ToList()) all.Remove(inner);
        }
    }

    // 只改大小写：先挪到旁边，再挪回来

    /// <summary>挪到旁边的那一份叫这个开头，后面是它要换成的名字。</summary>
    internal const string Aside = ".markio-tmp-";

    /// <summary>要换成的名字。写到一半的草稿也是这个开头，后面是一串编号：那不是名字，换成看得见的，谁都会多出半篇来。</summary>
    private static string? Aim(Thing thing) =>
        thing.IsFile && thing.Name.StartsWith(Aside, StringComparison.Ordinal) && thing.Name[Aside.Length..] is { Length: > 0 } name && !Guid.TryParse(name, out _) ? name : null;

    /// <summary>正挪到一半的。</summary>
    private List<(string Path, Thing Thing)> Halfway => atlas.All.FindAll(one => Aim(one.Thing) is not null);

    /// <summary>上次看的时候就挪到一半、现在还是的，是断了，接着挪完。不管是谁断的：两台一起接，也只有一台挪得动。</summary>
    private async Task Mend(HashSet<string> before, CancellationToken cancel)
    {
        foreach (var (path, thing) in Halfway.Where(one => before.Contains(one.Thing.Id)))
        {
            try
            {
                await Finish(path, thing, cancel);
            }
            catch (Exception error) when (error is Refused || error is Trouble { IsAway: false, Code: not (TroubleCode.Busy or TroubleCode.BadCredentials) })
            {
                // 别人先接着做了、这会儿做不成的，下一趟再看。
            }
        }
    }

    /// <summary>挪到旁边的那一份，换成它该叫的名字。那里已经有一份一样的就不要它了，有别的就编个号，哪一份都不丢。</summary>
    private async Task Finish(string path, Thing thing, CancellationToken cancel)
    {
        var goal = Paths.Join(Paths.Folder(path), Aim(thing)!);
        if (atlas.Near(goal) is { } there && there.Thing.IsFile && ContentHash.IsOne(thing.Hash) && there.Thing.Hash == thing.Hash)
        {
            await Delete(path, thing, isGuarded: true, cancel);
            return;
        }
        // 这里不知道它挡不挡得住同名的，总是先看一眼。
        await Shift(path, Paths.Numbered(goal).First(name => atlas.Near(name) is null), thing, isSure: false, cancel);
    }
}
