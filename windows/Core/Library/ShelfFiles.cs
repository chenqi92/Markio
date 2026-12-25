using System.Globalization;

namespace Markio;

/// <summary>文件树，和文档以外的文字文件。</summary>
internal sealed partial class Shelf
{
    // 文件树

    public FileTree Tree(PlaceId place)
    {
        lock (gate) return FilesOf(place).Tree(place);
    }

    /// <summary>要去看磁盘了。从这时起应用自己动过的，都以应用的为准：看到的可能是动之前的样子。</summary>
    public void Look(PlaceId place)
    {
        lock (gate) At(place).Steps = [];
    }

    /// <summary>看过一遍磁盘。返回里面的依赖和产物，和有没有哪里和上次不一样。</summary>
    public (HashSet<string> Aside, bool IsNew) Settle(Folder.Listing listing, PlaceId place)
    {
        lock (gate)
        {
            var spot = At(place);
            if (spot is { Last: var (last, known), Files.IsWhole: true, Steps: null or { Count: 0 } } && last.IsSame(listing))
            {
                spot.Steps = null;
                return (known, false);
            }
        }
        var aside = Skipped.Aside(listing.Items.Select(item => item.Path));
        lock (gate)
        {
            var (spot, fresh) = (At(place), Laid(listing, aside, place));
            foreach (var (put, drop) in spot.Steps ?? [])
            {
                if (put is not null) fresh.Put(put);
                else fresh.Drop(drop);
            }
            (spot.Steps, spot.Links, spot.Last) = (null, null, (listing, aside));
            var isNew = (spot.Files ??= new Files()).Replace(fresh);
            Follow(listing, place);
            return (aside, isNew);
        }
    }

    /// <summary>刚打开应用、还没看完磁盘时，拿刚列出来的摆一份，不记下来。</summary>
    public FileTree Tree(Folder.Listing listing, PlaceId place)
    {
        var aside = Skipped.Aside(listing.Items.Select(item => item.Path));
        lock (gate) return Laid(listing, aside, place).Tree(place);
    }

    private Files Laid(Folder.Listing listing, HashSet<string> aside, PlaceId place)
    {
        var fresh = new Files { IsWhole = true };
        foreach (var path in listing.Folders) fresh.Put(new FileNode(path, FileKind.Folder));
        foreach (var path in listing.Unseen) foreach (var node in FilesOf(place).All(path)) fresh.Put(node);
        var known = At(place).Paths;
        // 两个名字只差重音字母拼法的，只认前一个。
        fresh.Fill(listing.Items.Select(item =>
        {
            var node = FileNode.Of(item) with { IsAside = aside.Count > 0 && aside.Contains(item.Path) };
            return node is { Kind: FileKind.Doc, IsAside: false } && known.TryGetValue(item.Path, out var id) ? node with { Doc = id } : node;
        }));
        return fresh;
    }

    /// <summary>一个文件夹下面的全部文件，依赖和产物也算。</summary>
    public List<string> FilesUnder(string folder, PlaceId place)
    {
        lock (gate) return [.. FilesOf(place).All(folder).Where(node => node.Kind != FileKind.Folder).Select(node => node.Path)];
    }

    /// <summary>看过磁盘，确实没有。</summary>
    public bool IsMissing(string path, PlaceId place)
    {
        lock (gate) return At(place).Files is { IsWhole: true } files && files.Node(path) is null;
    }

    public FileNode? Node(string path, PlaceId place)
    {
        lock (gate) return FilesOf(place).Node(path);
    }

    /// <summary>刚放进来、刚改过的一个，文档以外的。</summary>
    public void Put(Folder.Item item, PlaceId place)
    {
        lock (gate) Put(FileNode.Of(item) with { IsAside = FilesOf(place).Node(item.Path)?.IsAside ?? false }, place);
    }

    public void PutFolder(string path, PlaceId place)
    {
        lock (gate) Put(new FileNode(path, FileKind.Folder), place);
    }

    /// <summary>拿走一个文件，或者整个文件夹。文档另外用 <see cref="Lose"/>。</summary>
    public void Drop(string path, PlaceId place)
    {
        lock (gate)
        {
            if (FilesOf(place).Node(path) is null) return;
            var spot = At(place);
            spot.Files!.Drop(path);
            spot.Steps?.Add((null, path));
            spot.Links = null;
        }
    }

    private void Put(FileNode node, PlaceId place)
    {
        var (spot, files) = (At(place), FilesOf(place));
        var isNew = files.Node(node.Path) is null;
        files.Put(node);
        spot.Steps?.Add((node, ""));
        if (isNew && node.Kind is not (FileKind.Folder or FileKind.Doc)) spot.Links = null;
    }

    /// <summary>还没看过磁盘的，先照记得的文档摆一份。</summary>
    private Files FilesOf(PlaceId place)
    {
        var spot = At(place);
        if (spot.Files is { } ready) return ready;
        var fresh = new Files();
        fresh.Fill(spot.Paths.Values.Select(id => NodeOf(rows[id])));
        return spot.Files = fresh;
    }

    private static FileNode NodeOf(Row row)
    {
        var size = row.Stamp.IndexOf('-') is > 0 and var dash && long.TryParse(row.Stamp.AsSpan(0, dash), CultureInfo.InvariantCulture, out var known) ? known : 0;
        return new FileNode(row.Path, FileKind.Doc) { Size = size, Modified = row.Modified, Doc = row.Id, IsAway = row.Stamp.Length == 0 };
    }

    // 挪

    /// <summary>一个文件挪过去了，有没有编号都行。</summary>
    public void Rename(string old, Folder.Item item, PlaceId place)
    {
        lock (gate)
        {
            if (IdAt(old, place) is { } id)
            {
                Rename(id, item);
                return;
            }
            Drop(old, place);
            Put(item, place);
        }
    }

    /// <summary>本地没有文件的那几个（附件还没取），只在树上挪。</summary>
    public void Shift(string old, string now, bool isFolder, PlaceId place)
    {
        lock (gate)
        {
            var all = isFolder ? FilesOf(place).All(old) : FilesOf(place).Node(old) is { } own ? [own] : [];
            if (isFolder) PutFolder(now, place);
            foreach (var node in all) Put(node with { Path = Text.Links.Moved(node.Path, old, now) }, place);
            foreach (var paper in papers.Values.Where(paper => paper.Place == place).ToList())
            {
                if (Text.Links.Moved(paper.Path, old, now) is var goal && goal != paper.Path) Keep(paper with { Path = goal });
            }
            Drop(old, place);
            At(place).Links = null;
        }
    }

    /// <summary>整个文件夹挪过去了。<paramref name="there"/> 是挪完以后里面有什么。</summary>
    public void RenameFolder(string old, string now, Folder.Listing there, PlaceId place)
    {
        lock (gate)
        {
            var (items, all) = (Paths.Table<Folder.Item>(), FilesOf(place).All(old));
            foreach (var item in there.Items) items.TryAdd(item.Path, item);
            PutFolder(now, place);
            foreach (var node in all.Where(node => node.Kind == FileKind.Folder)) PutFolder(Goal(node.Path), place);
            foreach (var node in all.Where(node => node.Kind != FileKind.Folder)) Put(node with { Path = Goal(node.Path) }, place);
            var ids = Rows(place).Values.Select(row => (row.Id, row.Path)).Concat(papers.Values.Where(paper => paper.Place == place).Select(paper => (paper.Id, paper.Path))).ToList();
            foreach (var (id, path) in ids)
            {
                if (Goal(path) is var goal && goal != path && items.TryGetValue(goal, out var item)) Rename(id, item);
            }
            Drop(old, place);
        }

        string Goal(string path) => Text.Links.Moved(path, old, now);
    }

    // 文档以外的文字文件

    /// <summary>文档，或者打开过的文字文件。</summary>
    public Known? KnownOf(DocId id)
    {
        lock (gate)
        {
            if (papers.TryGetValue(id, out var paper)) return new Known(id, paper.Place, paper.Path, paper.Hash, false);
            return rows.GetValueOrDefault(id) is { } row ? new Known(id, row.Place, row.Path, row.Hash, row.Gone is not null) : null;
        }
    }

    public Paper? PaperOf(DocId id)
    {
        lock (gate) return papers.GetValueOrDefault(id);
    }

    public List<Paper> Papers(PlaceId place)
    {
        lock (gate) return [.. papers.Values.Where(paper => paper.Place == place)];
    }

    /// <summary>这个位置上的有没有编号。</summary>
    public DocId? IdAt(string path, PlaceId place)
    {
        lock (gate)
        {
            var spot = At(place);
            return spot.Paths.TryGetValue(path, out var id) || spot.Papers.TryGetValue(path, out id) ? id : null;
        }
    }

    /// <summary>第一次打开的给它一个编号，以后一直是它。</summary>
    public Paper PaperAt(string path, PlaceId place)
    {
        lock (gate)
        {
            if (At(place).Papers.TryGetValue(path, out var id)) return papers[id];
            var fresh = new Paper(Fresh(path, place), place, path);
            Keep(fresh);
            return fresh;
        }
    }

    /// <summary>读过、写过一次。<paramref name="hash"/> 是那时的内容。</summary>
    public void Note(Folder.Item item, string hash, DocId id)
    {
        lock (gate)
        {
            if (!papers.TryGetValue(id, out var paper)) return;
            Keep(paper with { Path = item.Path, Stamp = item.Stamp, Hash = hash });
            Put(item, paper.Place);
        }
    }

    private void Keep(Paper paper)
    {
        Insert(paper);
        Passing.Try(() => db.Run("INSERT OR REPLACE INTO papers VALUES (?1, ?2, ?3, ?4)", paper.Id, paper.Place, paper.Path, paper.Stamp));
    }

    private void Insert(Paper paper)
    {
        if (papers.TryGetValue(paper.Id, out var old) && old.Path != paper.Path) At(old.Place).Papers.Remove(old.Path);
        papers[paper.Id] = paper;
        At(paper.Place).Papers[paper.Path] = paper.Id;
    }

    private void ForgetPaper(DocId id)
    {
        if (!papers.Remove(id, out var paper)) return;
        At(paper.Place).Papers.Remove(paper.Path);
        Passing.Try(() => db.Run("DELETE FROM papers WHERE id = ?1", id));
    }

    /// <summary>原来是文字文件，改名成了文档：编号跟着过来，以前的版本才接得上。</summary>
    private Row? Adopted(Folder.Item item, PlaceId place)
    {
        if (!At(place).Papers.TryGetValue(item.Path, out var id)) return null;
        ForgetPaper(id);
        return new Row(id, place, item.Path, item.Modified);
    }

    /// <summary>在别处改了名的：大小、写的时间和建的时间都没变，那就还是它。</summary>
    private void Follow(Folder.Listing listing, PlaceId place)
    {
        var files = At(place).Files;
        var lost = papers.Values.Where(paper => paper.Place == place && paper.Stamp.Length > 0 && files?.Node(paper.Path) is null).ToList();
        if (lost.Count == 0) return;
        var items = listing.Items.ToLookup(item => item.Stamp);
        foreach (var paper in lost)
        {
            if (items[paper.Stamp].Take(2).ToList() is [var found] && !At(place).Papers.ContainsKey(found.Path)) Rename(paper.Id, found);
        }
    }
}
