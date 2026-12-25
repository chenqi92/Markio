namespace Markio;

/// <summary>回收站、以前的版本、附件。</summary>
internal sealed partial class Docs
{
    // 回收站和历史

    /// <summary>进这个来源的回收站，能还原。</summary>
    public Task Trash(DocId id) => Records.Shelf.KnownOf(id) is { IsGone: false } known ? Trash(known.Path, known.Place) : throw Sites.Gone();

    /// <summary>任何一个文件都行，不只文档。</summary>
    public async Task Trash(string path, PlaceId place)
    {
        var (records, files, id) = (Records, sites.Writable(place), Records.Shelf.IdAt(Paths.Check(path), place));
        // 没取下来的先取：回收站里要真的有它，才找得回来。取不来的就不删。
        await keeper.Fetch([path], place, null, CancellationToken.None);
        sites.Allow([path], place);
        if (id is { } known) binned.Add(known);
        try
        {
            await files.Run(folder =>
            {
                if (id is null && folder.Find(path) is null) throw new Trouble(TroubleCode.NotFound, $"“{Paths.Name(path)}”不在了");
                folder.Trash(path);
                records.Forget(path, place);
            });
        }
        catch
        {
            if (id is { } still) binned.Remove(still);
            throw;
        }
        Wrote(place);
    }

    /// <summary>不管在第几层，连里面的附件一起进回收站，都能还原。</summary>
    public async Task TrashFolder(string path, PlaceId place)
    {
        var (records, files) = (Records, sites.Writable(place));
        Paths.Check(path);
        if (sites.LedgerOf(place)?.LatersIn(path) is { Count: > 0 } laters) await keeper.Fetch([.. laters.Select(one => one.Path)], place, null, CancellationToken.None);
        await keeper.Surveyed(place);
        var inside = records.Shelf.FilesUnder(path, place);
        var known = inside.Select(one => records.Shelf.IdAt(one, place)).OfType<DocId>().ToList();
        sites.Allow(inside, place);
        binned.UnionWith(known);
        List<string> rest;
        try
        {
            rest = await files.Run(folder =>
            {
                var date = DateTimeOffset.UtcNow;
                foreach (var item in folder.List(path).Items) folder.Trash(item.Path, date: date);
                folder.Sweep(path);
                records.Forget([.. known.Where(id => records.Shelf.Find(id) is not null)]);
                records.Shelf.Drop(path, place);
                var rest = folder.IsFolder(path) ? folder.Names(path) : [];
                if (rest.Count > 0) records.Shelf.PutFolder(path, place);
                return rest;
            });
        }
        catch
        {
            binned.ExceptWith(known);
            await Crowd.Ended(keeper.Survey(place));
            throw;
        }
        Wrote(place);
        // 看不见的不替人删，也不能装作删干净了。
        if (rest is [var first, ..]) throw new Trouble(TroubleCode.Other, $"看得见的都进了回收站，“{Paths.Name(path)}”里还有藏着的文件（{first}），文件夹留着了");
    }

    public Task<List<Folder.Thrown>> Trashed(PlaceId place) => sites.FolderOf(place).Run(folder => folder.Trashed());

    public async Task<IReadOnlyList<Binned>> Binned()
    {
        var all = new List<Binned>();
        foreach (var place in sites.Places.Where(place => !place.IsReadOnly))
        {
            try
            {
                all.AddRange(await sites.FolderOf(place.Id).Run(folder => folder.Trashed().ConvertAll(one => new Binned(place.Id, one.Path, one.Date, folder.TitleOf(one)))));
            }
            catch (Exception error) when (error is Trouble or IOException or UnauthorizedAccessException)
            {
                // 这一处暂时打不开，别处的照样看得见。
            }
        }
        return [.. all.OrderByDescending(one => one.Date)];
    }

    public async Task EmptyBin()
    {
        foreach (var place in sites.Places.Where(place => !place.IsReadOnly).ToList()) await sites.FolderOf(place.Id).Run(folder => folder.EmptyTrash());
    }

    public async Task Restore(string path, PlaceId place, DateTimeOffset? date)
    {
        var (ledger, records) = (sites.LedgerOf(place), Records);
        var id = await sites.Writable(place).Run(folder =>
        {
            var goal = folder.Restore(path, date);
            Passing.Try(() => ledger?.Disallow(goal));
            return records.Note(goal, Paths.IsDoc(goal) ? folder.Read(goal) : [], place, null, folder).Id ?? records.Shelf.IdAt(goal, place);
        });
        if (id is { } back) binned.Remove(back);
        Wrote(place);
    }

    public IReadOnlyList<OldVersion> History(DocId id)
    {
        try
        {
            return Records.History.Versions(id);
        }
        catch (DatabaseFailure failure)
        {
            throw new Trouble(TroubleCode.Unreadable, $"以前的版本读不出来：{failure.Message}", failure);
        }
    }

    /// <summary>两份合不上的，留下一份的文字作原件，另一份进回收站。</summary>
    public async Task Settle(DocId copy, bool keepCopy)
    {
        var (records, row) = (Records, Records.Shelf.Find(copy) ?? throw Sites.Gone());
        if (records.Shelf.Card(copy)?.Original is not { } first || records.Shelf.Find(first) is not { } original)
        {
            throw new Trouble(TroubleCode.NotFound, $"“{Paths.Stem(row.Path)}”原来的那一篇不在了");
        }
        if (!keepCopy)
        {
            await Trash(copy);
            return;
        }
        var files = sites.Writable(row.Place);
        sites.Allow([row.Path], row.Place);
        await files.Run(folder =>
        {
            var (old, now) = (folder.Read(original.Path), folder.Read(row.Path));
            try
            {
                if (!old.AsSpan().SequenceEqual(now))
                {
                    records.Keep(old, original.Id);
                    // 先存好要换下来的，再换上去。副本最后才删，断在哪一步两份都还在。
                    folder.Trash(old, original.Path);
                    folder.Write(now, original.Path, Digest.Version(old));
                }
                folder.Remove(row.Path, Digest.Version(now));
            }
            catch (Folder.Changed)
            {
                throw new Trouble(TroubleCode.Other, "刚刚又被改过，请再看一眼");
            }
            records.Forget(copy);
            records.Note(original.Path, now, row.Place, original.Id, folder);
        });
        sites.Hub.Tell(new LibraryEvent.Incoming(original.Id));
        Wrote(row.Place);
    }

    // 附件

    /// <summary>放进去，返回在来源里的位置。名字撞了自动加编号。</summary>
    public async Task<string> Attach(byte[] data, string name, string folder, PlaceId place)
    {
        if (sites.LooseOf(place) is { } own) return AttachBeside(own, data, name, folder);
        var (files, records) = (sites.Writable(place), Records);
        var goal = Paths.Check(Paths.Join(folder, Paths.CleanWhole(name) is { Length: > 0 } clean ? clean : "附件"));
        var path = await files.Run(files =>
        {
            var path = files.Add(data, goal);
            records.Note(path, data, place, null, files);
            return path;
        });
        Wrote(place);
        return path;
    }

    private static string AttachBeside(Loose file, byte[] data, string name, string folder)
    {
        foreach (var path in Paths.Numbered(Paths.Join(folder, Paths.CleanWhole(name))).Take(999))
        {
            var goal = file.Near(path);
            if (Path.Exists(goal)) continue;
            try
            {
                Disk.MakeFolder(goal);
                Disk.Create(goal, data);
                return path;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new Trouble(TroubleCode.NoPermission, $"图片没有地方放：先把“{Path.GetFileName(Path.GetDirectoryName(file.File))}”这个文件夹添加进来", error);
            }
        }
        throw new Trouble(TroubleCode.Exists, $"“{name}”放不进去");
    }

    public async Task Write(byte[] data, string path, PlaceId place)
    {
        var records = Records;
        Paths.Check(path);
        CheckHere(path, place);
        var isNew = await sites.Writable(place).Run(folder =>
        {
            var old = folder.Overwrite(data, path);
            if (old is not null) records.Keep(old, path, place);
            records.Note(path, data, place, records.Shelf.IdAt(path, place), folder);
            return old is null;
        });
        // 一笔一笔地重画同一张图，列表没有变。
        if (isNew || Paths.IsDoc(path)) Wrote(place);
        else keeper.SyncSoon(place);
    }

    public Task<byte[]> Read(string path, PlaceId place)
    {
        Paths.Check(path);
        if (sites.LooseOf(place) is { } file) return Task.Run(() => Disk.Read(file.Near(path), $"“{Paths.Name(path)}”"));
        CheckHere(path, place);
        return sites.FolderOf(place).Run(folder => folder.Read(path));
    }
}
