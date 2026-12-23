using System.Text;
using Markio.Text;

namespace Markio;

/// <summary>文档和附件。每一步都先动文件，再记账。</summary>
internal sealed class Docs(Sites sites, Keeper keeper)
{
    /// <summary>这次打开以后扔进回收站的。编辑器收尾时可能还有几个字要存。</summary>
    private readonly HashSet<DocId> binned = [];

    private Records Records => sites.Records;

    private DocCard Card(DocId id) => Records.Shelf.Card(id) ?? throw Sites.Gone();

    /// <summary>列表变了，也该同步出去了。</summary>
    private void Wrote(PlaceId place)
    {
        sites.Hub.DocsChanged(place);
        keeper.SyncSoon(place);
    }

    // 文档

    /// <summary>名字撞了自动加编号。<paramref name="folder"/> 不在就建。</summary>
    public Task<DocCard> Create(PlaceId place, string folder, string name, string text) =>
        Add(place, Paths.Join(folder, (Paths.Clean(name) is { Length: > 0 } clean ? clean : Paths.Unnamed) + ".md"), text);

    /// <summary>和正写着的合不到一起，别处的那份放在旁边。</summary>
    public Task<DocCard> SetAside(DocId id, string text)
    {
        var row = Records.Shelf.Last(id) ?? throw Sites.Gone();
        return Add(row.Place, Paths.Join(Paths.Folder(row.Path), Clash.Name(row.Path, sites.Device, DateTimeOffset.UtcNow) + ".md"), text);
    }

    private async Task<DocCard> Add(PlaceId place, string path, string text)
    {
        var (files, records, goal) = (sites.Writable(place), Records, Paths.Check(path));
        var id = await files.Run(folder =>
        {
            var data = Encoding.UTF8.GetBytes(text);
            return records.Note(folder.Add(data, goal), data, place, null, folder).Id;
        });
        binned.Remove(id);
        Wrote(place);
        return Card(id);
    }

    public async Task<OpenedDoc> Open(DocId id)
    {
        var row = Records.Shelf.Last(id) ?? throw Sites.Gone();
        var root = sites.FolderOf(row.Place).Root;
        try
        {
            return await Open(row);
        }
        catch (Trouble trouble) when (trouble.Code == TroubleCode.NotFound)
        {
            // 也许刚在别处改了名，也许整个文件夹改了名。
            await keeper.Survey(row.Place);
            if (Records.Shelf.Find(id) is not { } now || now.Path == row.Path && sites.FolderOf(row.Place).Root == root) throw Sites.Gone();
            return await Open(now);
        }
    }

    private async Task<OpenedDoc> Open(Shelf.Row row)
    {
        var (records, hub) = (Records, sites.Hub);
        var (text, version) = await sites.FolderOf(row.Place).Run(folder =>
        {
            var data = folder.Read(row.Path);
            var (version, text) = (Digest.Version(data), TextOf(data, row.Path));
            if (version != row.Hash)
            {
                records.Note(row.Path, data, row.Place, row.Id, folder);
                hub.DocsChanged(row.Place);
                // 别的窗口也许正开着它。
                if (row.Hash.Length > 0) hub.Tell(new LibraryEvent.Incoming(row.Id));
            }
            return (text, version);
        });
        records.Shelf.Open(row.Id);
        return new OpenedDoc(Card(row.Id), text, version) { Rescue = sites.Rescues.Find(row.Id) };
    }

    private static string TextOf(byte[] data, string path)
    {
        try
        {
            return TextCodec.Decode(data).Text;
        }
        catch (CodecException error)
        {
            var why = error.Failure == CodecFailure.Binary ? "不是文字文件" : "认不出是什么编码，硬打开会写坏";
            throw new Trouble(TroubleCode.Unreadable, $"“{Paths.Name(path)}”{why}", error);
        }
    }

    /// <summary><paramref name="version"/> 是打开或上次存完时的那一版，磁盘上已经不是它就不写。</summary>
    public async Task<SaveResult> Save(DocId id, string text, string version)
    {
        var (records, row) = (Records, Records.Shelf.Last(id) ?? throw Sites.Gone());
        var files = sites.Writable(row.Place);
        var plain = Encoding.UTF8.GetBytes(text);
        if (binned.Contains(id))
        {
            // 刚被扔掉，手上还有几个字没存：跟着放进回收站。
            await files.Run(folder => folder.Trash(plain, row.Path));
            return new SaveResult.Written(Digest.Version(plain));
        }
        var result = await files.Run(folder => Write(text, version, row, folder, records));
        if (result is null)
        {
            // 文件不见了。看看是不是改了名，真没了就照原来的位置重新写一份，字不能丢。
            await keeper.Survey(row.Place);
            row = records.Shelf.Last(id) ?? row;
            files = sites.Writable(row.Place);
            if (row.Gone is null) result = await files.Run(folder => Write(text, version, row, folder, records));
        }
        result ??= await files.Run(folder =>
        {
            records.Note(folder.Add(plain, row.Path), plain, row.Place, id, folder);
            return new SaveResult.Written(Digest.Version(plain));
        });
        if (result is SaveResult.Written) Wrote(row.Place);
        return result;
    }

    /// <summary>文件不见了时返回空的。</summary>
    private static SaveResult? Write(string text, string version, Shelf.Row row, Folder folder, Records records)
    {
        if (folder.Find(row.Path) is null) return null;
        var old = folder.Read(row.Path);
        if (Digest.Version(old) != version) return Changed(old);
        // 原来是什么编码还写成什么编码。有字写不进去的，改用 UTF-8。
        var data = Encoded(text, Reading.TryDecode(old)?.Encoding ?? TextEncoding.Utf8);
        if (data.AsSpan().SequenceEqual(old)) return new SaveResult.Written(version);
        records.Keep(old, row.Id);
        try
        {
            folder.Write(data, row.Path, version);
        }
        catch (Folder.Changed changed)
        {
            return changed.Now is { } now ? Changed(now) : null;
        }
        records.Note(row.Path, data, row.Place, row.Id, folder);
        return new SaveResult.Written(Digest.Version(data));

        SaveResult Changed(byte[] now) => new SaveResult.ChangedOnDisk(TextOf(now, row.Path), Digest.Version(now));
    }

    private static byte[] Encoded(string text, TextEncoding encoding)
    {
        try
        {
            return TextCodec.Encode(text, encoding);
        }
        catch (CodecException)
        {
            return Encoding.UTF8.GetBytes(text);
        }
    }

    /// <summary>写完离开时收拾一下还叫“未命名”的：一个字都没写过就不留，写了的拿开头那句当名字。</summary>
    public async Task Tidy(DocId id, Func<string, Task> move)
    {
        if (Records.Shelf.Find(id) is not { } row) return;
        if (!Paths.IsUnnamed(row.Path)) return;
        var (records, files) = (Records, sites.Writable(row.Place));
        var data = await files.Run(folder => folder.Read(row.Path));
        if (Reading.TryDecode(data) is not { Text: var text }) return;
        if (string.IsNullOrWhiteSpace(text))
        {
            // 写过又清空的留着，以前的字还找得回来。
            if (!History(id).All(old => string.IsNullOrWhiteSpace(old.Text))) return;
            sites.Allow(row.Path, row.Place);
            await files.Run(folder =>
            {
                try
                {
                    folder.Remove(row.Path, Digest.Version(data));
                    records.Forget(id);
                }
                catch (Folder.Changed)
                {
                    // 刚好在别处写了字，那就留着。
                }
            });
            Wrote(row.Place);
            return;
        }
        if (Paths.Clean(Reading.Opener(text) ?? "") is not { Length: > 0 } name) return;
        foreach (var goal in Paths.Numbered(Paths.Join(Paths.Folder(row.Path), $"{name}.{Paths.Extension(row.Path)}")).Take(99))
        {
            try
            {
                await move(goal);
                return;
            }
            catch (Trouble trouble) when (trouble.Code == TroubleCode.Exists)
            {
                // 下一个编号。
            }
        }
    }

    // 底稿

    public async Task Keep(Rescue one)
    {
        if (await sites.Rescues.Keep(one)) sites.Hub.DocsChanged(one.Place);
    }

    public async Task Discard(DocId id)
    {
        if (await sites.Rescues.Drop(id) is { } old) sites.Hub.DocsChanged(old.Place);
    }

    /// <summary>写成了才清掉底稿，字不能丢。</summary>
    public async Task<DocCard> Rebuild(Rescue one, PlaceId place)
    {
        var card = await Create(place, "", Paths.Stem(one.Path), one.Text);
        await Discard(one.Id);
        return card;
    }

    // 回收站和历史

    /// <summary>进这个来源的回收站，能还原。</summary>
    public async Task Trash(DocId id)
    {
        var (records, row) = (Records, Records.Shelf.Find(id) ?? throw Sites.Gone());
        var files = sites.Writable(row.Place);
        sites.Allow(row.Path, row.Place);
        binned.Add(id);
        try
        {
            await files.Run(folder =>
            {
                folder.Trash(row.Path);
                records.Forget(id);
            });
        }
        catch
        {
            binned.Remove(id);
            throw;
        }
        Wrote(row.Place);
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
            if (Paths.IsDoc(goal)) return records.Note(goal, folder.Read(goal), place, null, folder).Id;
            records.Shelf.AddOther(goal, place);
            return (DocId?)null;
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
        sites.Allow(row.Path, row.Place);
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
        var (files, records) = (sites.Writable(place), Records);
        var goal = Paths.Check(Paths.Join(folder, Paths.CleanWhole(name) is { Length: > 0 } clean ? clean : "附件"));
        var path = await files.Run(files =>
        {
            var path = files.Add(data, goal);
            Note(path, data, place, files, records);
            return path;
        });
        Put(path, place);
        return path;
    }

    public async Task Write(byte[] data, string path, PlaceId place)
    {
        var records = Records;
        Paths.Check(path);
        await sites.Writable(place).Run(folder =>
        {
            var old = folder.Overwrite(data, path);
            if (old is not null && Paths.IsDoc(path)) records.Keep(old, path, place);
            Note(path, data, place, folder, records);
        });
        Put(path, place);
    }

    private static void Note(string path, byte[] data, PlaceId place, Folder folder, Records records)
    {
        if (Paths.IsDoc(path)) records.Note(path, data, place, null, folder);
        else records.Shelf.AddOther(path, place);
    }

    private void Put(string path, PlaceId place)
    {
        if (Paths.IsDoc(path)) Wrote(place);
        else keeper.SyncSoon(place);
    }

    public Task<byte[]> Read(string path, PlaceId place)
    {
        Paths.Check(path);
        return sites.FolderOf(place).Run(folder => folder.Read(path));
    }
}
