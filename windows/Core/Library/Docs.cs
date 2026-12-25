using System.Text;
using Markio.Text;

namespace Markio;

/// <summary>文档和附件。每一步都先动文件，再记账。</summary>
internal sealed partial class Docs(Sites sites, Keeper keeper)
{
    /// <summary>这次打开以后扔进回收站的。编辑器收尾时可能还有几个字要存。</summary>
    private readonly HashSet<DocId> binned = [];

    private Records Records => sites.Records;

    /// <summary>名单上怎么写。直接打开的、文字文件也有。</summary>
    public async Task<DocCard> Find(DocId id)
    {
        if (sites.LooseOf(id) is { } file) return await Task.Run(() => file.IsThere ? file.Card(null) : throw Sites.Gone());
        // 配置、日志这些的编号一直记着，文件也许已经没了，看一眼才知道。
        if (Records.Shelf.PaperOf(id) is { } paper && await sites.FolderOf(paper.Place).Run(folder => folder.Find(paper.Path)) is null) throw Sites.Gone();
        return Card(id);
    }

    private DocCard Card(DocId id)
    {
        if (Records.Shelf.PaperOf(id) is not { } paper) return Records.Shelf.Card(id) ?? throw Sites.Gone();
        var original = Clash.Original(paper.Path) is { } path && !Records.Shelf.IsMissing(path, paper.Place) ? Records.Shelf.PaperAt(path, paper.Place).Id : (DocId?)null;
        return new DocCard(id, paper.Place, paper.Path, FileNode.ShownName(paper.Path), "", Records.Shelf.Node(paper.Path, paper.Place)?.Modified ?? DateTimeOffset.UtcNow, Original: original);
    }

    /// <summary>列表变了，也该同步出去了。</summary>
    public void Wrote(PlaceId place)
    {
        sites.Hub.DocsChanged(place);
        keeper.SyncSoon(place);
    }

    // 文档

    /// <summary>名字撞了自动加编号。<paramref name="folder"/> 不在就建。</summary>
    public Task<DocCard> Create(PlaceId place, string folder, string name, string text) =>
        Add(place, Paths.Join(folder, (Paths.Clean(name) is { Length: > 0 } clean ? clean : Paths.Unnamed) + ".md"), text);

    /// <summary>和正写着的合不到一起，别处的那份放在旁边。</summary>
    public async Task<DocCard> SetAside(DocId id, string text)
    {
        if (sites.LooseOf(id) is { } file)
        {
            // 旁边不留东西，合不上的另一份留在以前的版本里。
            Records.Keep(Encoding.UTF8.GetBytes(text), id, always: true);
            return file.Card(text);
        }
        var known = Records.Shelf.KnownOf(id) ?? throw Sites.Gone();
        var name = Clash.Name(known.Path, sites.Device, DateTimeOffset.UtcNow);
        if (Paths.IsDoc(known.Path)) return await Add(known.Place, Paths.Join(Paths.Folder(known.Path), name + ".md"), text);
        var path = await Attach(Encoding.UTF8.GetBytes(text), $"{name}.{Paths.Extension(known.Path)}".TrimEnd('.'), Paths.Folder(known.Path), known.Place);
        return Card(await IdOf(path, known.Place));
    }

    private async Task<DocCard> Add(PlaceId place, string path, string text)
    {
        var (files, records, goal) = (sites.Writable(place), Records, Paths.Check(path));
        var id = await files.Run(folder =>
        {
            var data = Encoding.UTF8.GetBytes(text);
            return records.Note(folder.Add(data, goal), data, place, null, folder).Id;
        }) ?? throw Sites.Gone();
        binned.Remove(id);
        // 同名的从前有过、删掉了，编号还是那一个：还开着它的要跟上新的，不能接着旧字写。
        sites.Hub.Tell(new LibraryEvent.Incoming(id));
        Wrote(place);
        return Card(id);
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
            sites.Allow([row.Path], row.Place);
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
        DocCard card;
        if (Paths.IsDoc(one.Path)) card = await Create(place, "", Paths.Stem(one.Path), one.Text);
        // 配置、日志这些还是原来那种文件。
        else card = Card(await IdOf(await Attach(Encoding.UTF8.GetBytes(one.Text), Paths.Name(one.Path), "", place), place));
        await Discard(one.Id);
        return card;
    }
}
