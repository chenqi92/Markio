using Markio.Text;

namespace Markio;

/// <summary>快速打开里能挑的一样。</summary>
public abstract record QuickItem
{
    private QuickItem() { }

    /// <param name="Doc">打开过的、书架里的有编号，别的照位置打开。</param>
    /// <param name="Where">直接打开的文件没有。</param>
    /// <param name="Note">在哪个来源、哪个文件夹。</param>
    public sealed record File(DocId? Doc, Where? Where, string Name, Values<Span> Marks, string Note) : QuickItem;

    /// <summary>没有这一篇，照打的字新建。</summary>
    public sealed record Create(string Name, PlaceId Place) : QuickItem;

    /// <summary>菜单里的一个动作，<paramref name="At"/> 是给进来的第几个。</summary>
    public sealed record Act(int At, string Name, Values<Span> Marks) : QuickItem;

    /// <summary>跳到第几行第几个字，都从 1 数起。</summary>
    public sealed record Line(int Row, int Column) : QuickItem;

    public sealed record Section(Heading Heading, Values<Span> Marks) : QuickItem;

    public sealed record Tag(string Name, int Count, Values<Span> Marks) : QuickItem;
}

/// <summary>
/// 快速打开：打几个字找文件；<c>&gt;</c> 做一件事，<c>:</c> 跳到第几行，<c>#</c> 跳到哪一节，<c>@</c> 找标签。
/// </summary>
/// <param name="acts">菜单里现在做得了的动作叫什么，照菜单里的先后。</param>
public sealed class QuickOpen(AppModel model, IReadOnlyList<string> acts)
{
    private const int Most = 60;

    /// <param name="Recent">最近打开过的排第几。</param>
    private sealed record Candidate(DocId? Doc, Where? Where, string Name, string Path, int? Recent);

    private List<Candidate>? files;
    private CancellationTokenSource? looking;

    /// <summary>照打的字列出来，上一次还没找完的作废，那时返回空的。</summary>
    public async Task<IReadOnlyList<QuickItem>?> Look(string words)
    {
        looking?.Cancel();
        var mine = looking = new CancellationTokenSource();
        var rest = words.Length > 0 ? words[1..].Trim() : "";
        IReadOnlyList<QuickItem> found = words.FirstOrDefault() switch
        {
            '>' => Acts(rest),
            ':' or '：' => Lines(rest),
            '#' => Sections(rest),
            '@' => Tags(rest),
            _ => await Files(words.Trim(), mine.Token),
        };
        return mine.IsCancellationRequested ? null : found;
    }

    /// <summary>几万个文件的名单，头一次用时备好。</summary>
    private async Task<List<Candidate>> Gather()
    {
        if (files is not null) return files;
        await model.ShowTrees();
        var (trees, recents) = (model.Trees, model.Recents);
        return files = await Task.Run(() =>
        {
            var all = recents.Index().Where(one => one.Item.Place is null).Select(one => new Candidate(one.Item.Id, null, one.Item.Name, one.Item.Path, one.Index)).ToList();
            var rank = new Dictionary<Where, int>();
            foreach (var (at, one) in recents.Index()) if (one.Place is { } place) rank.TryAdd(new Where(place, one.Path), at);
            foreach (var (place, tree) in trees)
            {
                foreach (var node in tree.Files())
                {
                    if (node.Kind == FileKind.Other) continue;
                    var own = new Where(place, node.Path);
                    all.Add(new Candidate(node.Doc, own, node.Name, node.Path, rank.TryGetValue(own, out var at) ? at : null));
                }
            }
            return all;
        });
    }

    private async Task<IReadOnlyList<QuickItem>> Files(string words, CancellationToken cancel)
    {
        var all = await Gather();
        if (cancel.IsCancellationRequested) return [];
        var best = await Task.Run(() =>
        {
            var found = new List<(Candidate File, int Score, Values<Span> Marks)>();
            foreach (var file in all)
            {
                if (cancel.IsCancellationRequested) return [];
                // 没打字时只列最近打开的。
                if (words.Length == 0 && file.Recent is null || Guess.Of(words, file.Name, file.Path) is not { } guess) continue;
                var bonus = file.Recent is not { } recent ? 0 : words.Length == 0 ? 1_000_000 - recent * 1000 : Math.Max(0, 40 - recent) * 400;
                found.Add((file, guess.Score + bonus, guess.Marks));
            }
            return found.OrderByDescending(one => one.Score).ThenBy(one => one.File.Path, StringComparer.Ordinal).Take(Most).ToList();
        }, CancellationToken.None);
        var showsPlaces = model.Places.Count > 1;
        var items = best.ConvertAll(QuickItem (one) => new QuickItem.File(one.File.Doc, one.File.Where, one.File.Name, one.Marks, Note(one.File)));
        if (words.Length > 0 && !best.Exists(one => one.File.Name == words) && model.Writable.FirstOrDefault() is { } room) items.Add(new QuickItem.Create(words, room.Id));
        return items;

        string Note(Candidate file) => file.Where is not { } own ? file.Path
            : string.Join(" / ", ((string?[])[showsPlaces ? model.PlaceOf(own.Place)?.Name : null, own.Folder]).Where(part => !string.IsNullOrEmpty(part)));
    }

    private List<QuickItem> Acts(string words) =>
    [
        .. acts.Index().Select(one => (one.Index, one.Item, Guess: Guess.Of(words, one.Item))).Where(one => one.Guess is not null)
            .OrderByDescending(one => words.Length == 0 ? 0 : one.Guess!.Score).Select(one => new QuickItem.Act(one.Index, one.Item, one.Guess!.Marks)),
    ];

    private List<QuickItem> Lines(string words)
    {
        if (model.EditorOf(model.Doc) is null) return [];
        var parts = words.Split([':', '：', ' ', ',', '，'], StringSplitOptions.RemoveEmptyEntries).Select(part => int.TryParse(part, out var number) ? number : 0).ToList();
        return parts is [> 0 and var line, ..] ? [new QuickItem.Line(line, parts.Count > 1 ? Math.Max(1, parts[1]) : 1)] : [];
    }

    private List<QuickItem> Sections(string words) => model.EditorOf(model.Doc) is not { } editor ? [] :
        [.. editor.Headings.Select(heading => (heading, Guess.Of(words, heading.Text))).Where(one => one.Item2 is not null).Select(one => new QuickItem.Section(one.heading, one.Item2!.Marks))];

    private List<QuickItem> Tags(string words) =>
    [
        .. model.Tags.Select(tag => (tag, Guess.Of(words, tag.Name))).Where(one => one.Item2 is not null).OrderByDescending(one => one.Item2!.Score).ThenByDescending(one => one.tag.Count)
            .Take(Most).Select(one => new QuickItem.Tag(one.tag.Name, one.tag.Count, one.Item2!.Marks)),
    ];

    /// <summary>挑了这一样。动作要界面自己做，返回假。</summary>
    public async Task<bool> Pick(QuickItem item)
    {
        switch (item)
        {
            case QuickItem.File { Where: { } own }: return await model.Open(own);
            case QuickItem.File { Doc: { } id }: model.Show(id); return true;
            case QuickItem.Create it: return await model.Make(it.Name, new Where(it.Place, ""), isFolder: false);
            case QuickItem.Line it: model.EditorOf(model.Doc)?.Go(it.Row, it.Column); return true;
            case QuickItem.Section it: model.EditorOf(model.Doc)?.Jump(Span.At(it.Heading.Range.Start), isSection: true); return true;
            case QuickItem.Tag it:
                model.Side.Tag = it.Name;
                model.Side.Look(SideView.Tags);
                return true;
            default: return false;
        }
    }
}
