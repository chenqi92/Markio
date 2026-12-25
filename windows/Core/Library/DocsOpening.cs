using System.Text;
using Markio.Text;

namespace Markio;

/// <summary>打开和存。文档、来源里的文字文件、直接打开的文件都走这里。</summary>
internal sealed partial class Docs
{
    public static void CheckSize(long size)
    {
        if (size > Markio.History.Most) throw new Trouble(TroubleCode.TooLarge, "这个文件太大，用别的软件打开");
    }

    /// <summary>一个文件的编号。同一个文件每次都一样，改了名也还是它。</summary>
    public async Task<DocId> IdOf(string path, PlaceId place)
    {
        var records = Records;
        if (records.Shelf.IdAt(Paths.Check(path), place) is { } known) return known;
        if (sites.LooseOf(place) is null && sites.LedgerOf(place)?.LaterAt(path) is not null) return records.Shelf.PaperAt(path, place).Id;
        return await sites.FolderOf(place).Run(folder =>
        {
            var item = folder.Find(path) ?? throw new Trouble(TroubleCode.NotFound, $"“{Paths.Name(path)}”不在了");
            // 刚冒出来、还没读到的文档。代码工程里的依赖不进书架，当文字文件看。
            if (!Paths.IsDoc(path) || records.Shelf.Node(path, place)?.IsAside == true) return records.Shelf.PaperAt(path, place).Id;
            return records.Enshelve(item, folder.Read(path), place, null).Id;
        });
    }

    /// <summary>
    /// 打开来源里的任何一个文字文件，文档也行。以后读、存、改名、以前的版本都用它的编号，和文档一样。
    /// </summary>
    public async Task<OpenedDoc> Open(string path, PlaceId place, TextEncoding? encoding)
    {
        var id = await IdOf(path, place);
        if (encoding is not { } own) return await Open(id, isQuiet: false);
        var opened = await Reopen(id, own);
        Visit(opened.Card);
        return opened;
    }

    /// <summary>附件还没取下来的，说清楚：不是没了，点一下就能取。</summary>
    private void CheckHere(string path, PlaceId place)
    {
        if (sites.LedgerOf(place)?.LaterAt(path) is not null) throw new Trouble(TroubleCode.Away, $"“{Paths.Name(path)}”还没取到这台设备上");
    }

    /// <param name="isQuiet">不算“最近打开过”，换掉正开着的那一份时用。</param>
    public async Task<OpenedDoc> Open(DocId id, bool isQuiet)
    {
        var hint = sites.Codings.TryGetValue(id, out var known) ? known : (TextEncoding?)null;
        var opened = await Fetch(id, (data, path) => Coding.ReadHinted(data, path, hint));
        if (!isQuiet) Visit(opened.Card);
        return opened;
    }

    /// <summary>用别的编码重新读。这次打开应用期间都照它读。</summary>
    public async Task<OpenedDoc> Reopen(DocId id, TextEncoding encoding)
    {
        var opened = await Fetch(id, (data, path) => Coding.Read(data, path, encoding));
        sites.Codings[id] = encoding;
        return opened;
    }

    private void Visit(DocCard card)
    {
        if (sites.LooseOf(card.Id) is { } file) sites.Marks.Visit(card.Id, null, file.File);
        else
        {
            Records.Shelf.Open(card.Id);
            sites.Marks.Visit(card.Id, card.Place, card.Path);
        }
    }

    private async Task<OpenedDoc> Fetch(DocId id, Func<byte[], string, (string Text, Coding Coding)> decode)
    {
        if (sites.LooseOf(id) is { } file) return (await Open(file, decode)) with { Rescue = sites.Rescues.Find(id) };
        var known = Records.Shelf.KnownOf(id) ?? throw Sites.Gone();
        var root = sites.FolderOf(known.Place).Root;
        try
        {
            return await Open(known, decode);
        }
        catch (Trouble trouble) when (trouble.Code == TroubleCode.NotFound)
        {
            // 也许刚在别处改了名，也许整个文件夹改了名。
            await keeper.Survey(known.Place);
            if (Records.Shelf.KnownOf(id) is not { IsGone: false } now || now.Path == known.Path && sites.FolderOf(known.Place).Root == root) throw Sites.Gone();
            return await Open(now, decode);
        }
    }

    private async Task<OpenedDoc> Open(Shelf.Known known, Func<byte[], string, (string Text, Coding Coding)> decode)
    {
        var (records, hub) = (Records, sites.Hub);
        CheckHere(known.Path, known.Place);
        var ((text, coding), version) = await sites.FolderOf(known.Place).Run(folder =>
        {
            CheckSize(folder.Find(known.Path)?.Size ?? 0);
            var data = folder.Read(known.Path);
            var (read, version) = (decode(data, known.Path), Digest.Version(data));
            if (version != known.Hash)
            {
                records.Note(known.Path, data, known.Place, known.Id, folder);
                if (Paths.IsDoc(known.Path)) hub.DocsChanged(known.Place);
                // 别的窗口也许正开着它。
                if (known.Hash.Length > 0) hub.Tell(new LibraryEvent.Incoming(known.Id));
            }
            return (read, version);
        });
        return new OpenedDoc(Card(known.Id), text, version) { Coding = coding, Rescue = sites.Rescues.Find(known.Id) };
    }

    private static Task<OpenedDoc> Open(Loose file, Func<byte[], string, (string Text, Coding Coding)>? decode) => Task.Run(() =>
    {
        var data = file.Read();
        var (text, coding) = (decode ?? ((data, path) => Coding.Read(data, path)))(data, file.Name);
        file.Version = Digest.Version(data);
        return new OpenedDoc(file.Card(text), text, file.Version) { Coding = coding };
    });

    // 直接打开的

    /// <summary>打开来源以外的一个文件。以后照平常的文档读和存。已经在哪个来源里的，就是那里面的那一篇。</summary>
    /// <param name="encoding">认不出编码、报了 <see cref="TroubleCode.Unreadable"/> 的，照人说的再试。</param>
    public async Task<DocCard> OpenFile(string path, TextEncoding? encoding)
    {
        var file = Path.GetFullPath(path);
        if (sites.SpotOf(file) is var (place, inside)) return (await Open(inside, place, encoding)).Card;
        var old = sites.Marks.Entries.Find(one => one.Place is null && one.Path.Equals(file, Joining.Comparison));
        var fresh = new Loose(old?.Id ?? sites.LooseAt(file)?.Id ?? Guid.NewGuid(), file);
        var opened = await Open(fresh, encoding is null ? null : (data, name) => Coding.Read(data, name, encoding));
        sites.Loose[fresh.Id] = fresh;
        if (encoding is { } own) sites.Codings[fresh.Id] = own;
        Visit(opened.Card);
        return opened.Card;
    }

    /// <summary>这个文件是哪个来源里的哪一篇，都不是就是空的。</summary>
    public async Task<DocId?> Find(string path) =>
        sites.SpotOf(Path.GetFullPath(path)) is var (place, inside) && await sites.FolderOf(place).Run(folder => folder.Find(inside)) is not null ? await IdOf(inside, place) : null;

    /// <summary>把别处的一篇抄进来，撞名就编号。原来那份不动。</summary>
    public async Task<DocCard> Bring(string path, PlaceId place, string folder)
    {
        var file = new Loose(Guid.NewGuid(), Path.GetFullPath(path));
        var data = await Task.Run(file.Read);
        if (Paths.IsDoc(file.Name)) return await Create(place, folder, Paths.Stem(file.Name), Coding.Read(data, file.Name).Text);
        return Card(await IdOf(await Attach(data, file.Name, folder, place), place));
    }

    /// <summary>写成另一个文件，打开它。那里已经有东西，<paramref name="isReplacing"/> 是真才换掉。</summary>
    public async Task<DocCard> SaveAs(string text, Coding coding, string path, bool isReplacing)
    {
        var (file, data) = (Path.GetFullPath(path), coding.Data(text));
        if (!isReplacing && Path.Exists(file)) throw new Trouble(TroubleCode.Exists, $"已经有一个叫“{Path.GetFileName(file)}”的了");
        if (sites.SpotOf(file) is var (place, inside)) await Write(data, inside, place);
        else await Task.Run(() => new Folder(Path.GetDirectoryName(file)!).Overwrite(data, Path.GetFileName(file)));
        return await OpenFile(file, null);
    }

    /// <summary>别的软件可能改过，回到这里时看一眼。</summary>
    public async Task LookAgain()
    {
        foreach (var file in sites.Loose.Values.Where(one => one.Version.Length > 0).ToList())
        {
            var before = file.Version;
            var now = await Task.Run(() =>
            {
                try
                {
                    return Digest.Version(file.Read());
                }
                catch (Trouble)
                {
                    return before;
                }
            });
            if (now == before || file.Version != before) continue;
            file.Version = now;
            sites.Hub.Tell(new LibraryEvent.Incoming(file.Id));
        }
    }

    // 存

    /// <summary>要存的一份。</summary>
    /// <param name="Version">从哪一版改来的。</param>
    /// <param name="Reading">人指定过照什么编码读。</param>
    private sealed record Saving(string Text, string Version, Coding? Coding, TextEncoding? Reading)
    {
        /// <summary>原来那份已经没有了的时候写成什么。</summary>
        public byte[] Fresh() => Coding?.Data(Text) ?? Encoding.UTF8.GetBytes(Text);

        /// <summary>原来是什么编码还写成什么编码。没有指定、又有字写不进去的，改用 UTF-8。</summary>
        public byte[] Over(byte[] old, string path)
        {
            if (Coding is not null) return Coding.Data(Text);
            try
            {
                return TextCodec.Encode(Text, Markio.Coding.ReadHinted(old, path, Reading).Coding.Encoding);
            }
            catch (Exception error) when (error is CodecException or Trouble)
            {
                return Encoding.UTF8.GetBytes(Text);
            }
        }

        public SaveResult Changed(byte[] now, string path) => new SaveResult.ChangedOnDisk(Markio.Coding.ReadHinted(now, path, Reading).Text, Digest.Version(now));
    }

    /// <summary><paramref name="version"/> 是打开或上次存完时的那一版，磁盘上已经不是它就不写。</summary>
    /// <param name="coding">不给的话，原来是什么编码还是什么编码。给了就照它写，换行也照它统一，有字存不进去就说出来，不写。</param>
    public async Task<SaveResult> Save(DocId id, string text, string version, Coding? coding)
    {
        var job = new Saving(text, version, coding, sites.Codings.TryGetValue(id, out var known) ? known : null);
        var result = sites.LooseOf(id) is { } file ? await Task.Run(() => Write(job, file, Records)) : await Put(id, job);
        if (result is SaveResult.Written && coding is not null) sites.Codings[id] = coding.Encoding;
        return result;
    }

    private async Task<SaveResult> Put(DocId id, Saving job)
    {
        var (records, known) = (Records, Records.Shelf.KnownOf(id) ?? throw Sites.Gone());
        var files = sites.Writable(known.Place);
        if (binned.Contains(id))
        {
            // 刚被扔掉，手上还有几个字没存：跟着放进回收站。
            var fresh = job.Fresh();
            await files.Run(folder => folder.Trash(fresh, known.Path));
            return new SaveResult.Written(Digest.Version(fresh));
        }
        var result = await files.Run(folder => Write(job, known, folder, records));
        if (result is null)
        {
            // 文件不见了。看看是不是改了名，真没了就照原来的位置重新写一份，字不能丢。
            await keeper.Survey(known.Place);
            known = records.Shelf.KnownOf(id) ?? known;
            files = sites.Writable(known.Place);
            if (!known.IsGone) result = await files.Run(folder => Write(job, known, folder, records));
        }
        result ??= await files.Run(folder =>
        {
            var fresh = job.Fresh();
            records.Note(folder.Add(fresh, known.Path), fresh, known.Place, id, folder);
            return new SaveResult.Written(Digest.Version(fresh));
        });
        if (result is SaveResult.Written) Wrote(known.Place);
        return result;
    }

    /// <summary>文件不见了时返回空的。</summary>
    private static SaveResult? Write(Saving job, Shelf.Known known, Folder folder, Records records)
    {
        if (folder.Find(known.Path) is null) return null;
        var old = folder.Read(known.Path);
        if (Digest.Version(old) != job.Version) return job.Changed(old, known.Path);
        var data = job.Over(old, known.Path);
        if (data.AsSpan().SequenceEqual(old)) return new SaveResult.Written(job.Version);
        records.Keep(old, known.Id);
        try
        {
            folder.Swap(data, known.Path, old);
        }
        catch (Folder.Changed changed)
        {
            return changed.Now is { } now ? job.Changed(now, known.Path) : null;
        }
        return new SaveResult.Written(records.Note(known.Path, data, known.Place, known.Id, folder).Version);
    }

    private static SaveResult Write(Saving job, Loose file, Records records)
    {
        byte[]? old = null;
        try
        {
            old = file.Read();
        }
        catch (Trouble trouble) when (trouble.Code == TroubleCode.NotFound)
        {
            // 文件挪走了，字不能丢，照原来的位置再写一份。
        }
        if (old is not null && Digest.Version(old) != job.Version) return job.Changed(old, file.Name);
        var data = old is null ? job.Fresh() : job.Over(old, file.Name);
        if (old is not null && data.AsSpan().SequenceEqual(old)) return new SaveResult.Written(job.Version);
        if (old is not null) records.Keep(old, file.Id);
        try
        {
            file.Write(data, old);
        }
        catch (Folder.Changed changed)
        {
            if (changed.Now is { } now) return job.Changed(now, file.Name);
            file.Write(data, null);
        }
        file.Version = Digest.Version(data);
        return new SaveResult.Written(file.Version);
    }
}
