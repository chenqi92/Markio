using Markio.Text;

namespace Markio;

/// <summary>一个标题要换说法，动到哪些地方。先给人看，去掉不要的再换。</summary>
/// <param name="Files">标题在的那一篇排最前面。</param>
/// <param name="Skipped">该跟着改、却改不了的，说为什么。</param>
public sealed record Retitling(IReadOnlyList<Retitling.File> Files, IReadOnlyList<ReplaceReport.Skip> Skipped)
{
    /// <summary>要改的一处。</summary>
    /// <param name="Hit">在哪一行，这一行现在什么样，要换掉的是哪几个字。</param>
    /// <param name="New">换成什么。</param>
    /// <param name="IsHeading">标题自己。去掉它就什么都不改。</param>
    public sealed record Line(string Id, LineHit Hit, string New, bool IsHeading);

    /// <param name="Version">看的时候是哪一版，改的时候得还是它。</param>
    public sealed record File(PlaceId Place, string Path, DocId Doc, IReadOnlyList<Line> Lines, string Version);

    /// <summary>要跟着改的链接有几处，标题自己不算。</summary>
    public int Links => Files.Sum(file => file.Lines.Count(line => !line.IsHeading));
}

/// <summary>标题换了说法，指着它的链接一起换。</summary>
internal sealed class Retitle(Sites sites, Keeper keeper, Lookup lookup, Replacing replacing)
{
    /// <summary>怎么改这一篇：改之前的标题、改完的全文、标题自己那一处。</summary>
    private delegate (IReadOnlyList<Heading> Before, string After, TextEdit? Own) Plan(string text);

    /// <summary>第几个标题改叫 <paramref name="name"/>，要动哪里。什么都不写。</summary>
    public Task<Retitling> Look(DocId id, int heading, string name) => Look(id, text =>
    {
        try
        {
            var edits = Edits.SetHeading(heading, name, text);
            return (Analysis.Analyze(text).Headings, Edits.Apply(edits, text), edits.Count > 0 ? edits[0] : null);
        }
        catch (EditException error)
        {
            throw error.Failure switch
            {
                EditFailure.Stale => new Trouble(TroubleCode.Other, "这个标题已经不在了", error),
                EditFailure.Unsupported => new Trouble(TroubleCode.Other, "写了好几行的标题，请在正文里改", error),
                _ => new Trouble(TroubleCode.InvalidName, "标题不能这样写", error),
            };
        }
    });

    /// <summary>标题已经在文件里改好了，<paramref name="was"/> 是改之前的那些标题。</summary>
    public Task<Retitling> Look(DocId id, IReadOnlyList<Heading> was) => Look(id, text => (was, text, null));

    private async Task<Retitling> Look(DocId id, Plan plan)
    {
        var shelf = sites.Records.Shelf;
        var place = shelf.KnownOf(id)?.Place ?? throw Sites.Gone();
        var files = sites.Writable(place);
        // 名单不全，会把有歧义的链接当成没有歧义。
        await keeper.Surveyed(place);
        if (shelf.KnownOf(id) is not { IsGone: false } known) throw Sites.Gone();
        var (names, tails) = (shelf.Links(place), Paths.Set([known.Path, .. shelf.Find(id)?.Aliases ?? []]).Select(SearchIndex.Tail).ToList());
        var mentions = await lookup.Ask(index => index.Mentions(tails, place), isWaiting: true);
        var others = mentions.Select(mention => mention.Doc).Distinct().Where(doc => doc != id).Select(shelf.Find).OfType<Shelf.Row>()
            .OrderBy(row => row.Path, Comparer<string>.Create(Natural.Compare)).ToList();
        var (busy, codings) = (sites.Rescues.All.Select(one => one.Id).ToHashSet(), new Dictionary<DocId, TextEncoding>(sites.Codings));
        return await files.Run(folder =>
        {
            var (found, skipped) = (new List<Retitling.File>(), new List<ReplaceReport.Skip>());
            var (text, version) = Read(folder, known.Path, id);
            var (before, after, own) = plan(text);
            if (Reheading.Of(known.Path, before, Analysis.Analyze(after).Headings, names) is not { } job) return new Retitling([], []);
            Put(known.Path, id, Settled(job.In(after, known.Path).Edits, own), text, version, own?.Range);
            foreach (var row in others)
            {
                try
                {
                    if (folder.Find(row.Path) is not { } item) continue;
                    if (item.IsAway) throw new Trouble(TroubleCode.Other, "还没下载到这台电脑上");
                    (text, version) = Read(folder, row.Path, row.Id);
                    var change = job.In(text, row.Path);
                    if (change.Edits.Count == 0 && change.Left.Count == 0) continue;
                    if (busy.Contains(row.Id)) throw new Trouble(TroubleCode.Other, "还有没存进去的字");
                    if (change.Left.Count > 0) skipped.Add(new ReplaceReport.Skip(place, row.Path, $"有 {change.Left.Count} 处写不进去"));
                    Put(row.Path, row.Id, change.Edits, text, version, null);
                }
                catch (Trouble trouble)
                {
                    skipped.Add(new ReplaceReport.Skip(place, row.Path, trouble.Message));
                }
            }
            return new Retitling(found, skipped);

            void Put(string path, DocId doc, IReadOnlyList<TextEdit> edits, string text, string version, Span? heading)
            {
                if (edits.Count == 0) return;
                var sorted = edits.OrderBy(edit => edit.Range.Start).ToList();
                var hits = GrepTarget.Shown(sorted.ConvertAll(edit => new Hit(edit.Range, [])), text);
                var lines = sorted.Select((edit, at) => new Retitling.Line($"{doc}:{edit.Range.Start}", hits[at], edit.Text, edit.Range == heading));
                found.Add(new Retitling.File(place, path, doc, [.. lines], version));
            }
        });

        (string Text, string Version) Read(Folder folder, string path, DocId doc)
        {
            Docs.CheckSize(folder.Find(path)?.Size ?? 0);
            var data = folder.Read(path);
            return (Coding.ReadHinted(data, path, codings.TryGetValue(doc, out var hint) ? hint : null).Text, Digest.Version(data));
        }
    }

    /// <summary>按改完标题的样子算的，挪回现在的位置。写在标题自己里面的不动。</summary>
    private static IReadOnlyList<TextEdit> Settled(IReadOnlyList<TextEdit> edits, TextEdit? own)
    {
        if (own is not { } heading) return edits;
        var (end, by) = (heading.Range.Start + heading.Text.Length, heading.Range.Length - heading.Text.Length);
        return
        [
            .. edits.Where(edit => edit.Range.End <= heading.Range.Start || edit.Range.Start >= end)
                .Select(edit => edit.Range.Start >= end ? new TextEdit(edit.Range.Shifted(by), edit.Text) : edit), heading,
        ];
    }

    /// <summary>
    /// 照看过的改，<paramref name="leaving"/> 是去掉的几处。看过以后又变了的跳过，说出来。先改标题在的那一篇，它没改成就一处都不动。
    /// </summary>
    public async Task<ReplaceReport> Apply(Retitling plan, IReadOnlySet<string> leaving, CancellationToken cancel)
    {
        var heading = plan.Files.SelectMany(file => file.Lines).FirstOrDefault(line => line.IsHeading);
        if (heading is not null && leaving.Contains(heading.Id)) return new ReplaceReport();
        var jobs = plan.Files.Select(file => (file, Edits: file.Lines.Where(line => !leaving.Contains(line.Id)).Select(line => new TextEdit(line.Hit.Range, line.New)).ToList()))
            .Where(it => it.Edits.Count > 0).Select(it => new Replacing.Job(it.file.Place, it.file.Path, it.file.Doc, _ => it.Edits, it.file.Version)).ToList();
        if (heading is null) return await replacing.Rewrite(jobs, cancel);
        var first = await replacing.Rewrite(jobs.Take(1), cancel);
        if (first.Skipped.Count > 0) return first;
        var rest = await replacing.Rewrite(jobs.Skip(1), cancel);
        return new ReplaceReport { Files = [.. first.Files, .. rest.Files], Skipped = rest.Skipped, Undo = [.. first.Undo, .. rest.Undo] };
    }
}
