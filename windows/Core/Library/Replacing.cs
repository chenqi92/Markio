using System.Runtime.CompilerServices;
using Markio.Text;

namespace Markio;

/// <summary>改了哪些文件，没改哪些、为什么。</summary>
public sealed record ReplaceReport
{
    /// <param name="Count">改了几处。</param>
    public sealed record Changed(PlaceId Place, string Path, DocId Doc, int Count);

    /// <param name="Proposal">是提议的哪一处。空的是整个文件都没改成。</param>
    public sealed record Skip(PlaceId Place, string Path, string Why, Guid? Proposal = null);

    /// <param name="Version">改完是哪一版，现在还是它才改回去。</param>
    /// <param name="IsNew">是新建的，改回去就是放进回收站。</param>
    internal sealed record Back(PlaceId Place, DocId Doc, string Version, List<TextEdit> Edits, bool IsNew = false)
    {
        /// <summary>写进去的是提议的哪几处。</summary>
        public IReadOnlyList<Guid> Proposals { get; init; } = [];
    }

    public IReadOnlyList<Changed> Files { get; init; } = [];
    public IReadOnlyList<Skip> Skipped { get; init; } = [];

    /// <summary>怎么改回去。</summary>
    internal IReadOnlyList<Back> Undo { get; init; } = [];

    /// <summary>撤销的时候，哪几步没撤成。</summary>
    internal IReadOnlyList<Back> Stuck { get; init; } = [];

    /// <summary>一共改了几处。</summary>
    public int Count => Files.Sum(one => one.Count);
    public bool CanUndo => Undo.Count > 0;

    /// <summary>接在 <paramref name="last"/> 后面改的，合成一次：撤销时先撤后改的。同一个文件改过两次的，两步都留着。</summary>
    internal ReplaceReport After(ReplaceReport last) => this with { Files = [.. last.Files, .. Files], Undo = [.. Undo, .. last.Undo] };
}

/// <summary>照字面找，几个文件一起换。</summary>
internal sealed class Replacing(Sites sites, Keeper keeper, Lookup lookup, Docs docs)
{
    private Records Records => sites.Records;

    // 找

    /// <summary>
    /// 照字面一个个文件找，照树里从上到下给出来。取一个找一点，停下不取就停在那里；取消了马上停。
    /// 正则写错了抛 <see cref="Trouble"/>。正在打的字先存好再来找，看的是磁盘上的。
    /// </summary>
    public async IAsyncEnumerable<FileHits> Grep(Query query, Scope scope, Glob only, [EnumeratorCancellation] CancellationToken cancel)
    {
        var finder = FinderOf(query);
        var (targets, away) = await sites.Lane.Run(() => Targets(scope, only)).ConfigureAwait(false);
        // 够不着的来源，先说出来。
        foreach (var one in away) yield return one;
        await foreach (var one in Sweep.Run(finder, targets, cancel).ConfigureAwait(false)) yield return one.Doc is null ? one with { Doc = Records.Shelf.IdAt(one.Path, one.Place) } : one;
    }

    private static Finder FinderOf(Query query)
    {
        try
        {
            return new Finder(query);
        }
        catch (QueryException error)
        {
            throw new Trouble(TroubleCode.Other, error.Message, error);
        }
    }

    private async Task<(IEnumerable<GrepTarget> Targets, List<FileHits> Away)> Targets(Scope scope, Glob only)
    {
        var away = new List<FileHits>();
        switch (scope)
        {
            case Scope.InDocs(var ids): return (ids.Distinct().Select(TargetOf).OfType<GrepTarget>().Where(one => only.Holds(one.Path)).ToList(), away);
            case Scope.InPlace(var place): return (Walk(await TreeOf(place), "", only), away);
            case Scope.InFolder(var place, var folder): return (Walk(await TreeOf(place), folder.Length == 0 ? "" : Paths.Check(folder), only), away);
        }
        var trees = new List<(FileTree, Folder)>();
        foreach (var place in sites.Places)
        {
            try
            {
                trees.Add(await TreeOf(place.Id));
            }
            catch (Trouble trouble)
            {
                // 有一处够不着，别处的照样找。
                away.Add(new FileHits(place.Id, "", null, [], trouble.Message));
            }
        }
        return (trees.SelectMany(one => Walk(one, "", only)), away);
    }

    private GrepTarget? TargetOf(DocId id)
    {
        if (sites.LooseOf(id) is { } file) return new GrepTarget(id, file.Name, id, Loose: file);
        if (Records.Shelf.KnownOf(id) is not { IsGone: false } known || sites.Find(known.Place) is null) return null;
        var node = Records.Shelf.Node(known.Path, known.Place);
        return new GrepTarget(known.Place, known.Path, id, node?.Size ?? 0, node?.IsAway ?? false, sites.FolderOf(known.Place));
    }

    /// <summary>刚打开应用时名单不全，自己列一遍，不等每一篇都读完。</summary>
    private async Task<(FileTree, Folder)> TreeOf(PlaceId place)
    {
        var (files, shelf) = (sites.FolderOf(place), Records.Shelf);
        var tree = await Task.Run(() => shelf.Tree(place));
        return (tree.IsPartial ? await files.Run(folder => shelf.Tree(folder.List(), place)) : tree, files);
    }

    /// <summary>代码工程里的依赖和产物平时不找，指明了就在那里面找才找。</summary>
    private static IEnumerable<GrepTarget> Walk((FileTree Tree, Folder Folder) from, string start, Glob only)
    {
        var seesAside = from.Tree.IsAside(start);
        foreach (var node in from.Tree.Walk(start))
        {
            if (node.Kind == FileKind.Picture || node.IsAside && !seesAside || !only.Holds(node.Path)) continue;
            yield return new GrepTarget(from.Tree.Place, node.Path, node.Doc, node.Size, node.IsAway, from.Folder);
        }
    }

    // 换

    /// <summary>
    /// 找到的都换掉。去掉了几处、几个文件的，就把剩下的给过来。每个文件重新读、重新找，已经对不上的整个跳过。
    /// 旧的一版都留着，开着的那几篇会收到 <see cref="LibraryEvent.Incoming"/>。
    /// </summary>
    public Task<ReplaceReport> Replace(IReadOnlyList<FileHits> files, Query query, string words, CancellationToken cancel)
    {
        var finder = FinderOf(query);
        return Rewrite(files.Where(file => file.Hits.Count > 0).Select(file => new Job(file.Place, file.Path, file.Doc, text =>
        {
            var wanted = file.Hits.Select(hit => hit.Range).ToHashSet();
            var found = GrepTarget.Open(finder.All(text, cancel: cancel), text, file.Path).FindAll(hit => wanted.Contains(hit.Range));
            return found.Count < wanted.Count ? throw Altered() : [.. finder.Change(found, text, words).Edits.Reverse()];
        })), cancel);
    }

    /// <summary>刚才那一次全部改回去。后来又改过的跳过，说出来。给出来的也能再撤销，就是重做。</summary>
    public async Task<ReplaceReport> Undo(ReplaceReport report, CancellationToken cancel)
    {
        string PathOf(ReplaceReport.Back step) => Records.Shelf.KnownOf(step.Doc)?.Path ?? report.Files.FirstOrDefault(one => one.Doc == step.Doc)?.Path ?? "";
        var done = await Rewrite(report.Undo.Where(step => !step.IsNew).Select(step => new Job(step.Place, PathOf(step), step.Doc, _ => step.Edits, step.Version) { Step = step }), cancel);
        foreach (var step in report.Undo.Where(step => step.IsNew))
        {
            var path = PathOf(step);
            try
            {
                // 建好以后又写过字的，不能扔。
                if (Digest.Version(await docs.Read(path, step.Place)) != step.Version) throw Altered();
                await docs.Trash(step.Doc);
                done = done with { Files = [.. done.Files, new ReplaceReport.Changed(step.Place, path, step.Doc, 1)] };
            }
            catch (Exception error) when (error is Trouble or IOException or UnauthorizedAccessException or DatabaseFailure or Folder.Changed)
            {
                done = done with { Skipped = [.. done.Skipped, new ReplaceReport.Skip(step.Place, path, Trouble.Of(error, $"“{Paths.Name(path)}”").Message)], Stuck = [.. done.Stuck, step] };
            }
        }
        return done;
    }

    /// <summary>人点过头的几处。同一个文件的几处照先后一起改，算一次。</summary>
    public async Task<ReplaceReport> Apply(IReadOnlyList<Proposal> all, CancellationToken cancel)
    {
        var missed = new Dictionary<Guid, ReplaceReport.Skip>();
        var done = await Rewrite(all.Where(one => one.Kind != ProposalKind.Create).GroupBy(one => $"{one.Place}/{one.Path}", Paths.It)
            .Select(same => new Job(same.First().Place, same.First().Path, null, text => Edits([.. same], text)) { Proposals = () => [.. same.Select(one => one.Id).Where(id => !missed.ContainsKey(id))] }), cancel);
        foreach (var one in all.Where(one => one.Kind == ProposalKind.Create))
        {
            try
            {
                if (cancel.IsCancellationRequested) throw new Trouble(TroubleCode.Other, "停下了，还没改到");
                var card = await docs.Create(one.Place, Paths.Folder(one.Path), Paths.Stem(one.Path), one.New);
                var version = Digest.Version(await docs.Read(card.Path, card.Place));
                done = done with { Files = [.. done.Files, new ReplaceReport.Changed(card.Place, card.Path, card.Id, 1)], Undo = [.. done.Undo, new ReplaceReport.Back(card.Place, card.Id, version, [], IsNew: true) { Proposals = [one.Id] }] };
            }
            catch (Exception error) when (error is Trouble or IOException or UnauthorizedAccessException or DatabaseFailure or Folder.Changed)
            {
                missed[one.Id] = new ReplaceReport.Skip(one.Place, one.Path, Trouble.Of(error, $"“{Paths.Name(one.Path)}”").Message, one.Id);
            }
        }
        return done with { Skipped = [.. done.Skipped, .. missed.Values] };

        IReadOnlyList<TextEdit> Edits(List<Proposal> steps, string text)
        {
            var (now, edits, isApart) = (text, new List<TextEdit>(), true);
            foreach (var step in steps)
            {
                missed.Remove(step.Id);
                if (step.Applied(now) is not { } next)
                {
                    missed[step.Id] = new ReplaceReport.Skip(step.Place, step.Path, now.Contains(step.Old, StringComparison.Ordinal) ? "这句话有好几处，分不清是哪一处" : "这一处后来又改过，没有动", step.Id);
                    continue;
                }
                now = next;
                // 几处互不相干的，一处算一处，数得清改了几处。
                var at = step.Kind == ProposalKind.Edit ? text.IndexOf(step.Old, StringComparison.Ordinal) : -1;
                isApart &= at >= 0 && step.Applied(text) is not null && !edits.Exists(one => at < one.Range.End && one.Range.Start < at + step.Old.Length);
                if (isApart) edits.Add(new TextEdit(new Span(at, at + step.Old.Length), step.New));
            }
            edits = [.. edits.OrderBy(one => one.Range.Start)];
            if (isApart && Text.Edits.Apply(edits, text) == now) return edits;
            return [.. Step.Between(text, now).Patches.Select(one => new TextEdit(one.Range, one.New))];
        }
    }

    /// <summary>全库改一个标签，<c>#项目</c> 改了，<c>#项目/甲</c> 跟着改。代码、公式、网址里的不是标签，不动。</summary>
    public async Task<ReplaceReport> RenameTag(string old, string now, CancellationToken cancel)
    {
        var retag = new Retag(old, now);
        foreach (var place in sites.Places) await Crowd.Ended(keeper.Surveyed(place.Id));
        var ids = await lookup.Ask(index => index.Tagged(old), isWaiting: true);
        return await Rewrite(Records.Shelf.Cards().Where(card => ids.Contains(card.Id)).Select(card => new Job(card.Place, card.Path, card.Id, retag.Edits)), cancel);
    }

    private static Trouble Altered() => new(TroubleCode.Other, "后来又改过");

    /// <summary>要改的一个文件。</summary>
    /// <param name="Edit">改哪几处，从前往后排。不能改就抛出为什么。</param>
    /// <param name="Version">必须还是这一版。</param>
    public sealed record Job(PlaceId Place, string Path, DocId? Doc, Func<string, IReadOnlyList<TextEdit>> Edit, string? Version = null)
    {
        /// <summary>撤的是哪一步。</summary>
        public ReplaceReport.Back? Step { get; init; }

        /// <summary>写进去以后问，写的是提议的哪几处。</summary>
        public Func<IReadOnlyList<Guid>> Proposals { get; init; } = () => [];
    }

    /// <summary>一个个改。停下来了，没改到的也说出来。</summary>
    public async Task<ReplaceReport> Rewrite(IEnumerable<Job> jobs, CancellationToken cancel)
    {
        var (changed, skipped, undo, stuck) = (new List<ReplaceReport.Changed>(), new List<ReplaceReport.Skip>(), new List<ReplaceReport.Back>(), new List<ReplaceReport.Back>());
        foreach (var job in jobs.ToList())
        {
            try
            {
                if (cancel.IsCancellationRequested) throw new Trouble(TroubleCode.Other, "停下了，还没改到");
                if (await Rewrite(job) is not var (one, back)) continue;
                changed.Add(one);
                undo.Add(back with { Proposals = job.Proposals() });
            }
            catch (OperationCanceledException)
            {
                Miss(job, "停下了，还没改到");
            }
            catch (Exception error) when (error is Trouble or IOException or UnauthorizedAccessException or DatabaseFailure or Folder.Changed)
            {
                Miss(job, Trouble.Of(error, $"“{Paths.Name(job.Path)}”").Message);
            }
        }
        foreach (var place in changed.Select(one => one.Place).Distinct()) if (sites.Find(place) is not null) docs.Wrote(place);
        return new ReplaceReport { Files = changed, Skipped = skipped, Undo = undo, Stuck = stuck };

        void Miss(Job job, string why)
        {
            skipped.Add(new ReplaceReport.Skip(job.Place, job.Path, why));
            if (job.Step is { } step) stuck.Add(step);
        }
    }

    private async Task<(ReplaceReport.Changed, ReplaceReport.Back)?> Rewrite(Job job)
    {
        if (job.Doc is { } own && sites.LooseOf(own) is { } file)
        {
            NoRescue(own);
            var hint = Hint(own);
            return Told(await Task.Run(() => Rewrite(job, file, hint)), own, own, file.Name);
        }
        var files = sites.Writable(job.Place);
        var id = job.Doc ?? await docs.IdOf(job.Path, job.Place);
        if (Records.Shelf.KnownOf(id) is not { IsGone: false } known) throw new Trouble(TroubleCode.NotFound, "不在了");
        NoRescue(id);
        var (shelf, reading) = (Records, Hint(id));
        var result = await files.Run(folder =>
        {
            for (var turn = 0; turn < 4; turn++)
            {
                var item = folder.Find(known.Path) ?? throw new Trouble(TroubleCode.NotFound, "不在了");
                if (item.IsAway) throw new Trouble(TroubleCode.Other, "还没下载到这台电脑上");
                Docs.CheckSize(item.Size);
                var old = folder.Read(known.Path);
                if (Applied(job, old, reading, known.Path) is not var (data, back)) return null;
                shelf.Keep(old, id, always: true);
                try
                {
                    folder.Swap(data, known.Path, old);
                }
                catch (Folder.Changed)
                {
                    continue;
                }
                return new Done(shelf.Note(known.Path, data, known.Place, id, folder).Version, back);
            }
            throw new Trouble(TroubleCode.Other, "一直有人在改");
        });
        return Told(result, id, known.Place, known.Path);
    }

    private sealed record Done(string Version, List<TextEdit> Back);

    private (ReplaceReport.Changed, ReplaceReport.Back)? Told(Done? done, DocId id, PlaceId place, string path)
    {
        if (done is null) return null;
        // 也许正在哪个窗口里开着。
        sites.Hub.Tell(new LibraryEvent.Incoming(id));
        return (new ReplaceReport.Changed(place, path, id, done.Back.Count), new ReplaceReport.Back(place, id, done.Version, done.Back));
    }

    private void NoRescue(DocId id)
    {
        if (sites.Rescues.Find(id) is not null) throw new Trouble(TroubleCode.Other, "还有没存进去的字");
    }

    private TextEncoding? Hint(DocId id) => sites.Codings.TryGetValue(id, out var known) ? known : null;

    private Done? Rewrite(Job job, Loose file, TextEncoding? reading)
    {
        var old = file.Read();
        if (Applied(job, old, reading, file.Name) is not var (data, back)) return null;
        Records.Keep(old, file.Id, always: true);
        file.Write(data, old);
        file.Version = Digest.Version(data);
        return new Done(file.Version, back);
    }

    /// <summary>改完的样子，和怎么改回去。原来是什么编码还是什么编码，存不下的不硬来。</summary>
    private static (byte[] Data, List<TextEdit> Back)? Applied(Job job, byte[] old, TextEncoding? reading, string path)
    {
        if (job.Version is { } version && Digest.Version(old) != version) throw Altered();
        var (text, coding) = Coding.ReadHinted(old, path, reading);
        var edits = job.Edit(text);
        if (edits.Count == 0) return null;
        string now;
        try
        {
            now = Edits.Apply(edits, text);
        }
        catch (EditException)
        {
            throw Altered();
        }
        if (now == text) return null;
        var (back, shift) = (new List<TextEdit>(edits.Count), 0);
        foreach (var (range, with) in edits)
        {
            back.Add(new TextEdit(new Span(range.Start + shift, range.Start + shift + with.Length), text[range.Start..range.End]));
            shift += with.Length - range.Length;
        }
        return ((coding with { Newline = Newline.Mixed }).Data(now), back);
    }
}
