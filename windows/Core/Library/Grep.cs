using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using Markio.Text;

namespace Markio;

/// <summary>在哪些文件里找。</summary>
public abstract record Scope
{
    private Scope() { }

    public sealed record All : Scope { public static readonly All It = new(); }

    public sealed record InPlace(PlaceId Place) : Scope;

    /// <summary>一个文件夹，连里面几层。</summary>
    public sealed record InFolder(PlaceId Place, string Path) : Scope;

    /// <summary>几个开着的标签。</summary>
    public sealed record InDocs(IReadOnlyList<DocId> Docs) : Scope;
}

/// <summary>一个文件里找到的。</summary>
/// <param name="Doc">是哪一篇文档，或者以前打开过的文字文件。没打开过的没有编号，用 <see cref="ILibrary.Open(string, PlaceId, TextEncoding?)"/>。</param>
/// <param name="Skipped">没能找成的，说为什么：没下载到这台电脑上、太大。</param>
public sealed record FileHits(PlaceId Place, string Path, DocId? Doc, Values<LineHit> Hits, string? Skipped = null);

/// <summary>命中的一处。</summary>
/// <param name="Range">在整篇里的位置。</param>
/// <param name="Line">在第几行，从 1 数起。</param>
/// <param name="Column">这一行的第几个字，从 1 数起。</param>
/// <param name="Text">命中的那一行。太长的只有前后一段，断掉的那头是 <c>…</c>。</param>
/// <param name="Mark">命中的字在 <paramref name="Text"/> 里的哪里。</param>
public sealed record LineHit(Span Range, int Line, int Column, string Text, Span Mark)
{
    /// <summary>正则里的 <c>$0</c>、<c>$1</c>……各是什么。没有组的是空的。</summary>
    internal Values<string?> Parts { get; init; }

    /// <summary>换完是什么样，给“全部替换”之前看的。</summary>
    public string Replaced(Query query, string words)
    {
        if (!query.IsRegex) return words;
        var (text, groups) = (new StringBuilder(), new List<Span?>());
        foreach (var part in Parts.Count > 0 ? Parts : [Text[Mark.Start..Mark.End]])
        {
            groups.Add(part is null ? null : new Span(text.Length, text.Length + part.Length));
            text.Append(part);
        }
        return new Filler(words, isRegex: true, "\n").Fill(new Hit(groups[0] ?? default, [.. groups.Skip(1)]), text.ToString());
    }
}

/// <summary>要找的一个文件。</summary>
/// <param name="Folder">在哪个来源的文件夹里。直接打开的没有，看 <paramref name="Loose"/>。</param>
internal sealed record GrepTarget(PlaceId Place, string Path, DocId? Doc, long Size = 0, bool IsAway = false, Folder? Folder = null, Loose? Loose = null)
{
    /// <summary>只在开头看一眼就知道不是文字的，不用整个读进来。</summary>
    private const int Peek = 8000;

    /// <summary>找一个文件，要等磁盘。一处也没有的、不是文字的是空的。</summary>
    public FileHits? Find(Finder finder, CancellationToken cancel)
    {
        var none = new FileHits(Place, Path, Doc, []);
        if (IsAway) return none with { Skipped = "还没下载到这台电脑上" };
        var isText = FileNode.KindOf(Path) is FileKind.Doc or FileKind.Text;
        byte[] data;
        try
        {
            if (Folder is not null)
            {
                if ((!isText || Size > 1 << 20) && TextCodec.IsBinary(Folder.Glance(Path, Peek))) return null;
                if (Size > History.Most) return none with { Skipped = "太大了" };
            }
            data = Loose?.Read() ?? Folder!.Glance(Path);
        }
        catch (Trouble trouble)
        {
            return trouble.Code == TroubleCode.NotFound ? null : none with { Skipped = trouble.Message };
        }
        cancel.ThrowIfCancellationRequested();
        string text;
        if (Plain(data) is { } plain) text = plain;
        else if (Decoded(data) is { } read) text = read;
        else return isText && !TextCodec.IsBinary(data) ? none with { Skipped = "认不出是什么编码" } : null;
        var hits = Open(finder.All(text, cancel: cancel), text, Path);
        return hits.Count == 0 || TextCodec.IsBinary(data) ? null : none with { Hits = Shown(hits, text) };
    }

    /// <summary>多数是没有标记的 UTF-8，直接读，不去问换行、像不像别的文件：几万个里只有几个找得到，那几个再问。</summary>
    private static string? Plain(byte[] data) =>
        data is [>= 0xEF, ..] || data.AsSpan(0, Math.Min(data.Length, Peek)).Contains((byte)0) || !Utf8.IsValid(data) ? null : Encoding.UTF8.GetString(data);

    private static string? Decoded(byte[] data) => Reading.TryDecode(data)?.Text;

    /// <summary>账号块不进搜索，这里也一样，去掉落在里面的。没有围栏的不用分析。</summary>
    public static List<Hit> Open(List<Hit> hits, string text, string path)
    {
        if (hits.Count == 0 || !Paths.IsDoc(path) || text.Length > Reading.MostBytes) return hits;
        if (!text.Contains("```", StringComparison.Ordinal) && !text.Contains("~~~", StringComparison.Ordinal)) return hits;
        var secrets = Analysis.Analyze(text).Blocks.Where(block => block.Kind == BlockKind.Credential).Select(block => block.Range).ToList();
        return secrets.Count == 0 ? hits : hits.FindAll(hit => !secrets.Exists(range => hit.Range.Start < range.End && range.Start < hit.Range.End));
    }

    /// <summary>前后各留这么多字。</summary>
    private const int Side = 120;

    /// <summary>命中的地方各在哪一行。</summary>
    public static Values<LineHit> Shown(List<Hit> hits, string text)
    {
        var units = text.AsSpan();
        var (shown, line, start, at) = (new LineHit[hits.Count], 1, 0, 0);
        for (var index = 0; index < shown.Length; index++)
        {
            var range = hits[index].Range;
            // 从前往后只数一遍。
            while (at < range.Start && units[at..range.Start].IndexOfAny('\n', '\r') is >= 0 and var next)
            {
                at += next + 1;
                if (units[at - 1] == '\r' && at < text.Length && units[at] == '\n') continue;
                (line, start) = (line + 1, at);
            }
            at = range.Start;
            var most = Math.Min(text.Length, range.End + Side);
            var end = units[range.Start..most].IndexOfAny('\n', '\r') is >= 0 and var length ? range.Start + length : most;
            var isCutBehind = end == most && end < text.Length && units[end] is not ('\n' or '\r');
            var from = Math.Max(start, range.Start - Side);
            // 别把一个字从中间切开。
            if (from > start && char.IsLowSurrogate(units[from])) from++;
            if (isCutBehind && char.IsLowSurrogate(units[end])) end--;
            var lead = from > start ? "…" : "";
            shown[index] = new LineHit(range, line, range.Start - start + 1, $"{lead}{units[from..end]}{(isCutBehind ? "…" : "")}",
                new Span(range.Start - from + lead.Length, Math.Min(range.End, end) - from + lead.Length))
            {
                Parts = hits[index].Groups.Count == 0 ? [] : [text[range.Start..range.End], .. hits[index].Groups.Select(group => group is { } own ? text[own.Start..own.End] : null)],
            };
        }
        return new Values<LineHit>(shown);
    }
}

/// <summary>一个接一个地给。几批一起读，但不会跑到取的人前面太远：没人要了就停在那里。</summary>
internal static class Sweep
{
    private static readonly int Width = Math.Clamp(Environment.ProcessorCount, 2, 6);
    private const int Most = 32;
    private const long Heavy = 4 << 20;

    public static async IAsyncEnumerable<FileHits> Run(Finder finder, IEnumerable<GrepTarget> targets, [EnumeratorCancellation] CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        using var rest = targets.GetEnumerator();
        var (running, isDone) = (new Queue<Task<List<FileHits>>>(), false);
        try
        {
            while (true)
            {
                while (!isDone && running.Count < Width)
                {
                    var (batch, size) = (new List<GrepTarget>(), 0L);
                    while (batch.Count < Most && size < Heavy)
                    {
                        if (!rest.MoveNext())
                        {
                            isDone = true;
                            break;
                        }
                        batch.Add(rest.Current);
                        size += rest.Current.Size;
                    }
                    if (batch.Count > 0) running.Enqueue(Task.Run(() => Look(batch, finder, stop.Token), stop.Token));
                }
                if (!running.TryDequeue(out var first)) yield break;
                foreach (var one in await first.WaitAsync(cancel).ConfigureAwait(false)) yield return one;
            }
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
        }
    }

    private static List<FileHits> Look(List<GrepTarget> batch, Finder finder, CancellationToken cancel)
    {
        var output = new List<FileHits>();
        foreach (var target in batch)
        {
            cancel.ThrowIfCancellationRequested();
            if (target.Find(finder, cancel) is { } found) output.Add(found);
        }
        return output;
    }
}
