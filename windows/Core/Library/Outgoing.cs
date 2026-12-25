using Markio.Text;

namespace Markio;

/// <summary>要带走的几篇和它们用到的文件。先给人看，再抄出去。</summary>
public sealed record Outgoing
{
    /// <param name="Path">在来源里的位置。</param>
    /// <param name="Goal">抄出去放在哪里。</param>
    public sealed record File(string Path, string Goal, bool IsDoc, long Size);

    internal Outgoing(PlaceId place, Handoff job, IReadOnlyDictionary<string, TextEncoding> codings) => (Place, Job, Codings) = (place, job, codings);

    public PlaceId Place { get; }
    public IReadOnlyList<File> Files { get; init; } = [];

    /// <summary>没带上的，写在哪一篇里、原文、为什么。</summary>
    public IReadOnlyList<Handoff.Left> Missed => Job.Missed;

    /// <summary>还没下载、还没取到这台电脑上的附件，带不了。先取下来再来一遍就带得走。</summary>
    public IReadOnlyList<string> Away { get; init; } = [];

    /// <summary>去掉了几块账号。</summary>
    public int Secrets => Job.Secrets;

    internal Handoff Job { get; }
    internal IReadOnlyDictionary<string, TextEncoding> Codings { get; }
}

/// <summary>带走几篇：抄成一个普通的文件夹，离开这个资料库也看得到图、点得开链接。原来的一个字节都不动。</summary>
internal sealed class HandOff(Sites sites, Keeper keeper)
{
    /// <summary>都有哪些要抄，什么都不写。</summary>
    public async Task<Outgoing> Look(IReadOnlyList<DocId> docs, bool withLinked, CancellationToken cancel)
    {
        var shelf = sites.Records.Shelf;
        var known = docs.Select(shelf.KnownOf).OfType<Shelf.Known>().Where(one => !one.IsGone).ToList();
        if (known.Count == 0) throw Sites.Gone();
        var place = known[0].Place;
        if (known.Exists(one => one.Place != place)) throw new Trouble(TroubleCode.Other, "一次只能带同一个来源里的");
        await keeper.Surveyed(place);
        var (names, chosen, hints) = (shelf.Links(place), known.Select(one => one.Path).ToList(), new Dictionary<DocId, TextEncoding>(sites.Codings));
        return await sites.FolderOf(place).Run(folder =>
        {
            var codings = new Dictionary<string, TextEncoding>(StringComparer.Ordinal);
            var job = new Handoff(chosen, withLinked, names, Read);
            var (files, away) = (new List<Outgoing.File>(), new List<string>());
            foreach (var copy in job.Copies)
            {
                var item = Seen(copy.From);
                if (!copy.IsDoc && item is null or { IsAway: true }) away.Add(copy.From);
                else files.Add(new Outgoing.File(copy.From, copy.To, copy.IsDoc, item?.Size ?? 0));
            }
            return new Outgoing(place, job, codings) { Files = files, Away = away };

            Folder.Item? Seen(string path)
            {
                try
                {
                    return folder.Find(path);
                }
                catch (Trouble)
                {
                    return null;
                }
            }

            string? Read(string path)
            {
                cancel.ThrowIfCancellationRequested();
                var isChosen = chosen.Contains(path);
                // 选中的读不出来要说，顺带的读不出来就当没带上。
                if (!isChosen && Seen(path) is null or { IsAway: true }) return null;
                try
                {
                    Docs.CheckSize(folder.Find(path)?.Size ?? 0);
                    var (text, coding) = Coding.ReadHinted(folder.Read(path), path, shelf.IdAt(path, place) is { } id && hints.TryGetValue(id, out var hint) ? hint : null);
                    codings[path] = coding.Encoding;
                    return text;
                }
                catch (Trouble) when (!isChosen)
                {
                    return null;
                }
            }
        });
    }

    /// <summary>抄到 <paramref name="folder"/> 里面一个新的文件夹，返回它在哪里。</summary>
    /// <remarks>
    /// 名字有人用了就往后编号，绝不并进别人的文件夹。先抄在旁边，全抄好了才换成正式的名字；停下来或者出了错，只收掉自己刚建的那一个。
    /// </remarks>
    public Task<string> Copy(Outgoing plan, IReadOnlySet<string> leaving, string folder, string name, IProgress<(int Done, int All)>? progress, CancellationToken cancel)
    {
        name = Paths.CleanWhole(name) is { Length: > 0 } clean ? clean : "文档";
        folder = Path.GetFullPath(folder);
        CheckOutside(folder);
        var (files, without) = (plan.Files.Where(file => !leaving.Contains(file.Path)).ToList(), leaving.Concat(plan.Away).ToHashSet());
        return sites.FolderOf(plan.Place).Run(source =>
        {
            cancel.ThrowIfCancellationRequested();
            var draft = Path.Combine(folder, $".{name}-{Guid.NewGuid():N}"[..(name.Length + 10)]);
            try
            {
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException();
                Directory.CreateDirectory(draft);
            }
            catch (Exception error)
            {
                throw Trouble.Of(error, $"“{Path.GetFileName(folder)}”");
            }
            try
            {
                foreach (var (at, file) in files.Index())
                {
                    cancel.ThrowIfCancellationRequested();
                    var goal = Path.Combine(draft, file.Goal.Replace('/', Path.DirectorySeparatorChar));
                    Copy(file, goal, source);
                    progress?.Report((at + 1, files.Count));
                }
                cancel.ThrowIfCancellationRequested();
                return Settle(draft, folder, name);
            }
            catch
            {
                Clear(draft);
                throw;
            }
        });

        void Copy(Outgoing.File file, string goal, Folder source)
        {
            try
            {
                Disk.MakeFolder(goal);
                if (file.IsDoc) Disk.Create(goal, TextCodec.Encode(plan.Job.TextOf(file.Path, without), plan.Codings.GetValueOrDefault(file.Path)));
                else source.Copy(file.Path, goal);
            }
            catch (CodecException error)
            {
                throw new Trouble(TroubleCode.Unencodable, $"“{Paths.Stem(file.Path)}”的编码写不下新的链接", error);
            }
            catch (Exception error)
            {
                throw Trouble.Of(error, $"“{Paths.Name(file.Path)}”");
            }
        }
    }

    /// <summary>放在哪个来源里面都不行，那会多出一批新的文档。中间哪一级是链接的，看它指到哪里。</summary>
    private void CheckOutside(string folder)
    {
        foreach (var place in sites.Places)
        {
            string root;
            try
            {
                root = Joining.Real(sites.FolderOf(place.Id).Root);
            }
            catch (Exception error) when (error is Trouble or IOException or UnauthorizedAccessException)
            {
                continue;
            }
            for (var at = folder; at is not null; at = Path.GetDirectoryName(at))
            {
                var real = Joining.Real(at);
                if (real.Equals(root, Joining.Comparison) || Joining.IsInside(real, root)) throw new Trouble(TroubleCode.Other, $"放到“{place.Name}”外面去，不然会当成新的文档");
            }
        }
    }

    /// <summary>换名字的这一步不盖别人的，已经有了就试下一个。</summary>
    private static string Settle(string draft, string folder, string name)
    {
        for (var serial = 1; ; serial++)
        {
            var goal = Path.Combine(folder, serial == 1 ? name : $"{name} {serial}");
            if (Path.Exists(goal)) continue;
            try
            {
                Busy.Wait($"“{name}”", () => Directory.Move(draft, goal));
                return goal;
            }
            catch (IOException) when (Path.Exists(goal))
            {
                // 刚好有人占了这个名字。
            }
            catch (Exception error)
            {
                throw Trouble.Of(error, $"“{name}”");
            }
        }
    }

    private static void Clear(string draft)
    {
        try
        {
            Directory.Delete(draft, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 盘已经拔了，收不掉。
        }
    }
}
