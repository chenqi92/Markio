using Markio.Text;

namespace Markio;

/// <summary>改名或挪地方，别处指过来的链接一起改。</summary>
internal sealed class Moving(Sites sites, Keeper keeper, Lookup lookup, DocId id)
{
    private Records Records => sites.Records;

    /// <summary>返回改了几篇。</summary>
    public async Task<int> Run(string path)
    {
        var place = Records.Shelf.Find(id)?.Place ?? throw Sites.Gone();
        var files = sites.Writable(place);
        // 名单不全，会把有歧义的链接当成没有歧义。
        await keeper.Surveyed(place);
        var row = Records.Shelf.Find(id) ?? throw Sites.Gone();
        var goal = Goal(path, row.Path);
        if (goal == row.Path) return 0;

        var names = Records.Shelf.Links(place);
        // 新名字也要查：原来指着别的同名文档的，可能会被它抢过来。
        var tails = Paths.Set([row.Path, goal, .. row.Aliases]).Select(SearchIndex.Tail).ToList();
        var mentions = await lookup.Ask(index => index.Mentions(tails, place), isWaiting: true);
        var others = mentions.Select(mention => mention.Doc).Where(doc => doc != id).Distinct().ToList();
        // 应用里改的名，旧名字不见了不用再问。
        sites.Allow(row.Path, place);
        var (count, failed) = await files.Run(folder => Go(new Relink(row.Path, goal, names, place, folder, sites), others));
        sites.Hub.Tell(new LibraryEvent.Incoming(id));
        sites.Hub.DocsChanged(place);
        keeper.SyncSoon(place);
        if (failed is [var first, ..])
        {
            var more = failed.Count > 1 ? $"等 {failed.Count} 篇" : "";
            throw new Trouble(TroubleCode.Other, $"名字改好了，但“{first}”{more}里的链接没改成，还指着旧名字");
        }
        return count;
    }

    private (int, List<string>) Go(Relink work, List<DocId> others)
    {
        var (folder, records) = (work.Folder, Records);
        try
        {
            folder.Move(work.Old, work.Now);
        }
        catch (Folder.Changed)
        {
            throw new Trouble(TroubleCode.Exists, $"已经有一篇叫“{Paths.Stem(work.Now)}”的了");
        }
        if (folder.Find(work.Now) is { } item) records.Shelf.Rename(id, item);
        // 自己写的相对路径也要跟着变。它的名字变了，索引总要重新记。
        Quietly(() => work.Run(id, work.Old, work.Now));
        Quietly(() => records.Note(work.Now, folder.Read(work.Now), work.Place, id, folder));
        var (count, failed) = (0, new List<string>());
        foreach (var other in others.Select(records.Shelf.Find).OfType<Shelf.Row>().OrderBy(row => row.Path, Paths.Sorting))
        {
            try
            {
                if (work.Run(other.Id, other.Path, other.Path)) count++;
            }
            catch (Trouble)
            {
                failed.Add(Paths.Stem(other.Path));
            }
        }
        return (count, failed);
    }

    private static void Quietly(Action work)
    {
        try
        {
            work();
        }
        catch (Trouble)
        {
            // 名字已经改好了，这里没成的下一遍看磁盘会补上。
        }
    }

    /// <summary>新名字按哪里都放得下的写，扩展名没写就用原来的。</summary>
    private static string Goal(string path, string old)
    {
        var name = Paths.Name(path);
        if (name == Paths.Name(old)) return Paths.Check(path);
        var whole = Paths.IsDoc(name) ? name : $"{name}.{Paths.Extension(old)}";
        var stem = Paths.Clean(Paths.Stem(whole));
        if (stem.Length == 0) throw new Trouble(TroubleCode.InvalidName, "要有个名字");
        return Paths.Check(Paths.Join(Paths.Folder(path), $"{stem}.{Paths.Extension(whole)}"));
    }

    /// <param name="Old">挪走的那一篇原来在哪里，<paramref name="Now"/> 是现在在哪里。</param>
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
                    Folder.Write(next, now, Digest.Version(data));
                }
                catch (Folder.Changed)
                {
                    continue;
                }
                Sites.Records.Note(now, next, Place, id, Folder);
                // 也许正在哪个窗口里开着。
                if (at == now) Sites.Hub.Tell(new LibraryEvent.Incoming(id));
                return true;
            }
            throw new Trouble(TroubleCode.Other, $"“{Paths.Stem(now)}”一直有人在改");
        }
    }
}
