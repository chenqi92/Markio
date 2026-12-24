using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>一篇文字和它的语法树。改了哪里就只重算碰到的那几块，其余的原样接着用。</summary>
internal sealed class Document
{
    /// <summary>原文放在一个会长的数组里，打一个字只挪动后面的，不用整篇抄一份。</summary>
    private char[] buffer;
    private int count;

    /// <summary>没有考虑混在别处的账号块时的样子。这种文档极少，多数时候和 <see cref="Chunks"/> 是同一份。</summary>
    private Chunk[] plain = [];
    private Span[] hidden = [];
    private Names names = new();

    /// <param name="isPlain">不是 Markdown，或者太大了，只当一串字：没有语法树，下面几样都是空的。</param>
    public Document(string text, bool isPlain = false)
    {
        IsPlain = isPlain;
        // 大文件多留一点地方，头一次打字不用把整篇搬走。
        (buffer, count) = (new char[text.Length + (isPlain ? 1 << 16 : 0)], text.Length);
        text.CopyTo(buffer);
        if (!isPlain) ParseAll();
    }

    public bool IsPlain { get; }

    /// <summary>现在的原文。改过以后就不能再用。</summary>
    public Units Text => new(buffer, 0, count);

    /// <summary>每一块从哪里开始，和 <see cref="Chunks"/> 一一对应。改了就换一份，拿着旧的还能看。</summary>
    public int[] Starts { get; private set; } = [];

    public Chunk[] Chunks { get; private set; } = [];

    public Front? Front => Chunks.Length > 0 ? Chunks[0].Front : null;

    /// <summary>第 <paramref name="chunk"/> 块自己的原文。</summary>
    public Units Local(int chunk) => Text.Part(Starts[chunk], Chunks[chunk].Length);

    private void ParseAll()
    {
        var (sketches, at) = (new List<Sketch>(), 0);
        if (Front.Read(Text) is { } front)
        {
            sketches.Add(SketchOf(front));
            at = front.Body;
        }
        var parser = new BlockParser(Text);
        while (at < count)
        {
            sketches.Add(parser.Parse(at));
            at += sketches[^1].Chunk.Length;
        }
        Settle([new Piece(default, sketches)]);
    }

    private static Sketch SketchOf(Front front) => new(0) { Chunk = { Front = front, Length = front.Body } };

    /// <summary>照旧的几块，或者重算出来的几块。</summary>
    private readonly record struct Piece(Span Kept, List<Sketch>? Fresh);

    /// <summary>几处从前往后排，位置都按改之前的算。</summary>
    public void Edit(IReadOnlyList<Step.Patch> patches)
    {
        if (patches.Count == 0) return;
        // 每一处从哪一块开始重算，要看改之前那一行到哪里为止。
        var firsts = IsPlain ? [] : FirstChunks(patches);
        Splice.Put(ref buffer, ref count, [.. patches.Select(it => new Splice.Patch<char>(it.Range, it.New.AsMemory()))], IsPlain ? 1 << 16 : 64);
        if (IsPlain) return;
        var (pieces, done, shift, old, text) = (new List<Piece>(), 0, 0, Front, Text);
        // 属性整块有没有、到哪里为止变了，正文的起点就变了，不如从头来。
        // 开头是 `---` 的，后面哪里补上了结尾，前面一整段就成了属性。
        if (old is null ? patches[0].At < 5 || text.Has("---", 0) || text[0] == '\uFEFF' : patches[0].At <= old.Body)
        {
            var front = Front.Read(text);
            if (front is null != old is null)
            {
                ParseAll();
                return;
            }
            if (front is not null && old is not null)
            {
                for (; done < patches.Count && patches[done].At <= old.Body; done++)
                {
                    if (patches[done].Range.End >= old.Body)
                    {
                        ParseAll();
                        return;
                    }
                    shift += patches[done].Grown;
                }
                if (front.Body != old.Body + shift)
                {
                    ParseAll();
                    return;
                }
                pieces.Add(new Piece(default, [SketchOf(front)]));
            }
        }
        // 前面有没写完的 `$$`，后面哪一处补上了结尾，就从那里重算。
        if (Array.FindIndex(plain, chunk => chunk.HasOpenMath) is >= 0 and var open) Reopen(open, patches, firsts);

        // 前几块照旧，碰到的重算，算到开头和原来对上了，又照旧，直到下一处。
        var (next, floor) = (pieces.Count, old is null ? 0 : 1);
        while (done < patches.Count)
        {
            var first = Math.Max(firsts[done], Math.Max(next, floor));
            if (first > next) pieces.Add(new Piece(new Span(next, first), null));
            next = first;
            var (parser, sketches, isMet) = (new BlockParser(text), new List<Sketch>(), false);
            for (var at = first < Starts.Length ? Starts[first] + shift : count; at < count && !isMet;)
            {
                sketches.Add(parser.Parse(at));
                at += sketches[^1].Chunk.Length;
                for (; done < patches.Count && patches[done].At + shift + patches[done].New.Length <= at; done++) shift += patches[done].Grown;
                if (done < patches.Count && patches[done].At + shift < at) continue;
                while (next < Starts.Length && Starts[next] + shift < at) next++;
                isMet = next < Starts.Length && Starts[next] + shift == at && (done == 0 || Starts[next] >= patches[done - 1].Range.End);
            }
            pieces.Add(new Piece(default, sketches));
            if (!isMet) (done, next) = (patches.Count, Starts.Length);
        }
        if (next < plain.Length) pieces.Add(new Piece(new Span(next, plain.Length), null));
        Settle(pieces);
    }

    /// <summary>每一处从哪一块开始重算，要不要连前一块一起。改之前看。</summary>
    private int[] FirstChunks(IReadOnlyList<Step.Patch> patches)
    {
        var (firsts, chunk, line) = (new int[patches.Count], -1, 0);
        for (var at = 0; at < firsts.Length; at++)
        {
            var first = Starts.Length == 0 ? 0 : Starts.LastAt(patches[at].At);
            if (first != chunk && Starts.Length > 0) (chunk, line) = (first, Text.AfterNewline(Text.LineEnd(Starts[first])));
            // 一块的第一行变了，可能就并到前一块里去了；公式少了结尾，也会变回普通文字并过去。
            var isLoose = patches[at].At < line || line == count || plain[first].Nodes is { IsEmpty: false } nodes && nodes[0].Kind == NodeKind.Math;
            firsts[at] = isLoose ? Math.Max(0, first - 1) : first;
        }
        return firsts;
    }

    /// <summary>改过的几行里有 <c>$$</c> 的，从 <paramref name="open"/> 那一块重算。</summary>
    private void Reopen(int open, IReadOnlyList<Step.Patch> patches, int[] firsts)
    {
        var shift = 0;
        for (var index = 0; index < firsts.Length; index++)
        {
            var start = patches[index].At + shift;
            var end = start + patches[index].New.Length;
            shift += patches[index].Grown;
            if (firsts[index] <= open) continue;
            var line = new LineCursor(Text) { Next = start };
            while (line.Next > 0 && !IsNewline(buffer[line.Next - 1])) line.Next--;
            while (line.Next < count && line.Next <= end)
            {
                line.Read();
                if (line.IsMathFence) firsts[index] = open;
            }
        }
        // 前面几处也要跟着从那里算起。
        for (var index = firsts.Length - 2; index >= 0; index--) firsts[index] = Math.Min(firsts[index], firsts[index + 1]);
    }

    /// <summary>照旧的和新的接在一起。引用的名字变了的，用到它的也要重算。</summary>
    private void Settle(List<Piece> pieces)
    {
        var (length, last) = (0, plain is [.., { Length: 0 } empty] ? empty : null);
        foreach (var piece in pieces) length += piece.Fresh?.Count ?? piece.Kept.Length;
        if (pieces is [.., { Fresh: null, Kept: var kept }] && last is not null && kept.End == plain.Length)
        {
            pieces[^1] = new Piece(kept with { End = kept.End - 1 }, null);
            length--;
        }
        // 以换行结尾的，后面还有一行可以写字。原来就有的接着用，屏幕上才知道后面没变。
        var isOpen = count == 0 || IsNewline(buffer[count - 1]);
        var all = new Chunk[length + (isOpen ? 1 : 0)];
        var (fresh, isFresh, into) = (new List<Sketch>(), new bool[all.Length], 0);
        foreach (var piece in pieces)
        {
            if (piece.Fresh is not { } sketches)
            {
                plain.AsSpan(piece.Kept.Start, piece.Kept.Length).CopyTo(all.AsSpan(into));
                into += piece.Kept.Length;
                continue;
            }
            fresh.AddRange(sketches);
            foreach (var sketch in sketches) (all[into], isFresh[into++]) = (sketch.Chunk, true);
        }
        if (isOpen) all[length] = last ?? new Chunk();

        var (starts, at) = (new int[all.Length], 0);
        for (var index = 0; index < all.Length; at += all[index++].Length) starts[index] = at;
        Starts = starts;

        hidden = Array.Exists(all, chunk => chunk.Strays.Length > 0) ? HiddenIn(all) : [];
        var old = names;
        names = NamesOf(all);
        var builder = new ChunkBuilder(Text, names);
        foreach (var sketch in fresh)
        {
            if (sketch.Chunk.Front is null) builder.Build(sketch, []);
        }
        var changed = Names.Difference(old, names);
        if (changed.Count > 0)
        {
            for (var index = 0; index < all.Length; index++)
            {
                if (!isFresh[index] && all[index].HasAsked(changed)) all[index] = Rebuild(starts[index], []);
            }
        }
        var (views, bases) = (Chunks, plain);
        plain = all;
        Chunks = hidden.Length == 0 ? all : Masked(all, views, bases);
    }

    private Chunk Rebuild(int start, Span[] hidden) => new ChunkBuilder(Text, names).Build(new BlockParser(Text).Parse(start), hidden);

    private Names NamesOf(Chunk[] chunks)
    {
        var names = new Names();
        for (var index = 0; index < chunks.Length; index++)
        {
            var chunk = chunks[index];
            // 同名的以第一个为准。
            foreach (var it in chunk.Definitions.All)
            {
                var place = Starts[index] + it.Place.Start;
                if (!Array.Exists(hidden, range => range.Contains(place))) names.Links.TryAdd(it.Name, it.Target);
            }
            foreach (var note in chunk.Notes.All) names.Notes.Add(Words.Key(note));
        }
        return names;
    }

    /// <summary>混在别处的账号块各占哪一段。</summary>
    private Span[] HiddenIn(Chunk[] chunks)
    {
        var ranges = new List<Span>();
        for (var index = 0; index < chunks.Length; index++)
        {
            foreach (var it in chunks[index].Strays)
            {
                var stray = it with { At = it.At + Starts[index] };
                if (ranges.Count > 0 && stray.At < ranges[^1].End) continue;
                ranges.Add(new Span(stray.At, Math.Max(stray.At + 1, Credential.End(stray, Text))));
            }
        }
        return [.. ranges];
    }

    private Chunk[] Masked(Chunk[] all, Chunk[] views, Chunk[] bases)
    {
        var masked = (Chunk[])all.Clone();
        for (var index = 0; index < all.Length; index++)
        {
            var (start, end) = (Starts[index], Starts[index] + all[index].Length);
            if (start == end || !Array.Exists(hidden, range => range.Start < end && range.End > start)) continue;
            var view = Rebuild(start, hidden);
            // 藏起来的还是那几块，就接着用上次的，屏幕上不用重画。
            var same = Array.IndexOf(bases, all[index]);
            masked[index] = same >= 0 && views[same].Nodes.All.SequenceEqual(view.Nodes.All) ? views[same] : view;
        }
        return masked;
    }
}
