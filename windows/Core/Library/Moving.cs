using Markio.Text;

namespace Markio;

/// <summary>改名、挪地方。引用它的链接一起改，编号和以前的版本都不变。</summary>
internal sealed class Moving(Sites sites, Keeper keeper, Lookup lookup, Docs docs)
{
    private Records Records => sites.Records;

    /// <summary>改名或挪地方，别处指过来的链接一起改。返回改了几篇。</summary>
    public async Task<int> Move(DocId id, string path)
    {
        var place = Records.Shelf.KnownOf(id)?.Place ?? throw Sites.Gone();
        sites.Writable(place);
        // 名单不全，会把有歧义的链接当成没有歧义。
        await keeper.Surveyed(place);
        if (Records.Shelf.KnownOf(id) is not { IsGone: false } known) throw Sites.Gone();
        return await Shift(known.Path, Goal(path, known.Path), isFolder: false, place);
    }

    /// <summary>任何一个文件都行，不只文档。</summary>
    public async Task<Moved> Move(string path, string goal, PlaceId place)
    {
        var real = Goal(goal, Paths.Check(path));
        return new Moved(real, await Shift(path, real, isFolder: false, place));
    }

    /// <summary>
    /// 整个文件夹改名或挪地方，不管在第几层。里面互相指的不用动，外面指进来的、里面指出去的跟着改。返回真正用的位置。
    /// </summary>
    public async Task<string> MoveFolder(string old, string now, PlaceId place)
    {
        var (goal, files) = (FolderPath(now), sites.Writable(place));
        Paths.Check(old);
        if (Paths.IsInside(goal, old) && goal != old || files.IsCaseBlind && !Paths.Same(goal, old) && goal.StartsWith(old + "/", StringComparison.OrdinalIgnoreCase))
        {
            throw new Trouble(TroubleCode.InvalidName, $"不能把“{Paths.Name(old)}”放进它自己里面");
        }
        await Shift(old, goal, isFolder: true, place);
        return goal;
    }

    /// <summary>哪一层都行，上面几层没有的一起建。返回真正用的位置。</summary>
    public async Task<string> MakeFolder(string path, PlaceId place)
    {
        var (goal, records) = (FolderPath(path), Records);
        await sites.Writable(place).Run(folder =>
        {
            try
            {
                folder.MakeFolder(goal);
            }
            catch (Folder.Changed)
            {
                throw new Trouble(TroubleCode.Exists, $"已经有一个叫“{Paths.Name(goal)}”的了");
            }
            records.Shelf.PutFolder(goal, place);
        });
        sites.Hub.DocsChanged(place);
        return goal;
    }

    /// <summary>再来一份，放在旁边，名字往后编号。返回放在了哪里。</summary>
    public async Task<string> Duplicate(string path, PlaceId place)
    {
        var records = Records;
        Paths.Check(path);
        sites.Writable(place);
        await keeper.Fetch([path], place, null, CancellationToken.None);
        var copy = await sites.Writable(place).Run(folder =>
        {
            var data = folder.Read(path);
            var copy = folder.Add(data, path);
            records.Note(copy, data, place, null, folder);
            return copy;
        });
        docs.Wrote(place);
        return copy;
    }

    // 里面

    private async Task<int> Shift(string old, string now, bool isFolder, PlaceId place)
    {
        var files = sites.Writable(place);
        if (now == old) return 0;
        await keeper.Surveyed(place);
        var (records, shelf, names) = (Records, Records.Shelf, Records.Shelf.Links(place));
        // 没取的附件本地没有文件，只在账上挪，对面下一趟跟上。整夹都没取的，本地连那一夹都没有。
        var ledger = sites.LedgerOf(place);
        if (ledger?.LaterAt(now) is not null || isFolder && ledger?.LatersIn(now).Count > 0 && !Paths.IsInside(now, old)) throw Taken(now, isFolder);
        var laters = ledger is null ? [] : isFolder ? ledger.LatersIn(old) : ledger.LaterAt(old) is { } own ? [own] : new List<Ledger.Later>();
        var isVirtual = laters.Count > 0 && await files.Run(folder => isFolder ? !folder.IsFolder(old) : folder.Find(old) is null);
        if (isVirtual && await files.Run(folder => folder.Find(now) is not null || !isFolder && folder.IsFolder(now) || isFolder && folder.IsFolder(now) && folder.Names(now).Count > 0)) throw Taken(now, isFolder);
        var inside = isFolder ? shelf.FilesUnder(old, place) : [old];
        var known = inside.Select(path => shelf.IdAt(path, place)).OfType<DocId>().ToList();
        var moved = shelf.Rows(place).Values.Where(row => Links.Moved(row.Path, old, now) != row.Path).ToList();
        // 新名字也要查：原来指着别的同名文档的，可能会被它抢过来。
        var tails = Paths.Set([.. inside, now, .. moved.SelectMany(row => row.Aliases)]).Select(SearchIndex.Tail).ToList();
        var mentions = (await lookup.Ask(index => index.Mentions(tails, place), isWaiting: true)).Select(mention => mention.Doc).ToHashSet();
        // 应用里改的名，旧名字不见了不用再问。
        sites.Move([.. inside.Select(path => (path, Links.Moved(path, old, now)))], place);
        if (isFolder) sites.MoveFolder(old, now, place);
        else if (laters.Count > 0) ledger!.MoveLaters([(old, now)]);
        try
        {
            await files.Run(folder =>
            {
                if (isVirtual)
                {
                    records.Shelf.Shift(old, now, isFolder, place);
                    return;
                }
                try
                {
                    if (isFolder) folder.MoveFolder(old, now);
                    else folder.Move(old, now);
                }
                catch (Folder.Changed)
                {
                    throw Taken(now, isFolder);
                }
                records.Moved(old, now, isFolder, place, folder);
            });
        }
        catch
        {
            // 没挪成，记着的也要回到原处。
            if (isFolder) sites.MoveFolder(now, old, place);
            else if (laters.Count > 0) ledger!.MoveLaters([(now, old)]);
            throw;
        }
        sites.Marks.Follow(old, now, place);

        // 自己写的相对路径也要跟着变。整个文件夹只换了名字的，里面到外面的走法没变。
        var before = moved.ToDictionary(row => row.Id, row => row.Path);
        if (!isFolder || Paths.Folder(old) != Paths.Folder(now)) mentions.UnionWith(before.Keys);
        var work = new Relink(old, now, names, place, files, sites);
        var (count, failed) = await files.Run(_ =>
        {
            var (count, failed) = (0, new List<string>());
            foreach (var row in mentions.Select(shelf.Find).OfType<Shelf.Row>().OrderBy(row => row.Path, Paths.Sorting))
            {
                try
                {
                    if (work.Run(row.Id, before.GetValueOrDefault(row.Id, row.Path), row.Path) && !before.ContainsKey(row.Id)) count++;
                }
                catch (Trouble)
                {
                    failed.Add(Paths.Stem(row.Path));
                }
            }
            return (count, failed);
        });
        foreach (var id in known) sites.Hub.Tell(new LibraryEvent.Incoming(id));
        docs.Wrote(place);
        if (failed is [var first, ..])
        {
            var more = failed.Count > 1 ? $"等 {failed.Count} 篇" : "";
            throw new Trouble(TroubleCode.Other, $"名字改好了，但“{first}”{more}里的链接没改成，还指着旧名字");
        }
        return count;
    }

    private static Trouble Taken(string now, bool isFolder)
    {
        var isDoc = !isFolder && Paths.IsDoc(now);
        return new Trouble(TroubleCode.Exists, $"已经有一{(isDoc ? "篇" : "个")}叫“{(isDoc ? Paths.Stem(now) : Paths.Name(now))}”的了");
    }

    /// <summary>新名字按哪里都放得下的写。文档的扩展名没写就用原来的，别的文件写什么是什么。</summary>
    private static string Goal(string path, string old)
    {
        var name = Paths.Name(path);
        if (name == Paths.Name(old)) return Paths.Check(path);
        var whole = Paths.IsDoc(name) || !Paths.IsDoc(old) ? name : $"{name}.{Paths.Extension(old)}";
        var (stem, extension) = (Paths.Clean(Paths.Stem(whole)), Paths.CleanWhole(Paths.Extension(whole)));
        if (stem.Length == 0) throw new Trouble(TroubleCode.InvalidName, "要有个名字");
        return Paths.Check(Paths.Join(Paths.Folder(path), extension.Length == 0 ? Paths.CleanWhole(stem) : $"{stem}.{extension}"));
    }

    /// <summary>上面几层照写，最后一层按哪里都放得下的写。</summary>
    private static string FolderPath(string path)
    {
        var name = Paths.CleanWhole(Paths.Name(path));
        if (name.Length == 0) throw new Trouble(TroubleCode.InvalidName, "要有个名字");
        return Paths.Check(Paths.Join(Paths.Folder(path), name));
    }

    /// <param name="Old">挪走的那一个原来在哪里，<paramref name="Now"/> 是现在在哪里。</param>
    private sealed record Relink(string Old, string Now, Catalog Names, PlaceId Place, Folder Folder, Sites Sites)
    {
        /// <summary>改一篇里的链接，返回改了没有。写之前又被别人改过，就按新的再算一遍。</summary>
        /// <param name="at">改名以前它在哪里。</param>
        /// <param name="now">现在在哪里。</param>
        public bool Run(DocId id, string at, string now)
        {
            for (var turn = 0; turn < 4; turn++)
            {
                var data = Folder.Read(now);
                if (Reading.TryDecode(data) is not { } before || Links.Retarget(before.Text, at, Old, Now, Names) is not { } text) return false;
                byte[] next;
                try
                {
                    next = TextCodec.Encode(text, before.Encoding);
                }
                catch (CodecException error)
                {
                    throw new Trouble(TroubleCode.Other, $"“{Paths.Stem(now)}”的编码写不下新名字", error);
                }
                Sites.Records.Keep(data, id);
                try
                {
                    Folder.Swap(next, now, data);
                }
                catch (Folder.Changed)
                {
                    continue;
                }
                Sites.Records.Note(now, next, Place, id, Folder);
                // 也许正在哪个窗口里开着。
                Sites.Hub.Tell(new LibraryEvent.Incoming(id));
                return true;
            }
            throw new Trouble(TroubleCode.Other, $"“{Paths.Stem(now)}”一直有人在改");
        }
    }
}
