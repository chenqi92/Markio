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

    public Document(string text)
    {
        (buffer, count) = (text.ToCharArray(), text.Length);
        ParseAll();
    }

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
        Settle([], sketches, []);
    }

    private static Sketch SketchOf(Front front) => new(0) { Chunk = { Front = front, Length = front.Body } };

    /// <summary>几处从前往后排，位置都按改之前的算。</summary>
    public void Edit(List<Step.Patch> patches)
    {
        // 改的地方多了，不如从头来。
        var isMany = patches.Count > 8;
        for (var at = patches.Count - 1; at >= 0; at--)
        {
            if (isMany) Splice(patches[at].Range, patches[at].New);
            else Edit(patches[at].Range, patches[at].New);
        }
        if (isMany) ParseAll();
    }

    private void Splice(Span range, string with)
    {
        var length = count - range.Length + with.Length;
        var old = buffer;
        if (length > buffer.Length)
        {
            buffer = new char[length + length / 8 + 64];
            old.AsSpan(0, range.Start).CopyTo(buffer);
        }
        old.AsSpan(range.End, count - range.End).CopyTo(buffer.AsSpan(range.Start + with.Length));
        with.CopyTo(buffer.AsSpan(range.Start));
        count = length;
    }

    private void Edit(Span range, string with)
    {
        var head = HeadOf(range.Start);
        Splice(range, with);
        var delta = with.Length - range.Length;
        var changed = new Span(range.Start, range.Start + with.Length);
        // 属性整块有没有、到哪里为止变了，正文的起点就变了，不如从头来。
        // 开头是 `---` 的，后面哪里补上了结尾，前面一整段就成了属性。
        var (old, text) = (Front, Text);
        if (old is null ? range.Start < 5 || text.Has("---", 0) || text[0] == '\uFEFF' : range.Start <= old.Body)
        {
            var front = Front.Read(text);
            if (front is null != old is null)
            {
                ParseAll();
                return;
            }
            if (front is not null && old is not null)
            {
                if (range.End < old.Body && front.Body == old.Body + delta) Settle([], [SketchOf(front)], plain.AsSpan(1));
                else ParseAll();
                return;
            }
        }
        var first = Math.Max(FirstChunk(head, changed), old is null ? 0 : 1);
        var (parser, sketches) = (new BlockParser(text), new List<Sketch>());
        var (next, isFound) = (first, false);
        for (var at = first < Starts.Length ? Starts[first] : 0; at < count && !isFound;)
        {
            sketches.Add(parser.Parse(at));
            at += sketches[^1].Chunk.Length;
            if (at < changed.End) continue;
            // 后面的开头和原来对上了，剩下的照旧。
            while (next < Starts.Length && Starts[next] + delta < at) next++;
            isFound = next < Starts.Length && Starts[next] >= range.End && Starts[next] + delta == at;
        }
        Settle(plain.AsSpan(0, first), sketches, isFound ? plain.AsSpan(next) : []);
    }

    /// <summary>位置 <paramref name="place"/> 在第几块里，要不要连前一块一起重算。改之前看。</summary>
    private int HeadOf(int place)
    {
        if (Starts.Length == 0) return 0;
        var first = Starts.LastAt(place);
        // 一块的第一行变了，可能就并到前一块里去了；公式少了结尾，也会变回普通文字并过去。
        var line = Text.AfterNewline(Text.LineEnd(Starts[first]));
        var isLoose = place < line || line == count || plain[first].Nodes is { IsEmpty: false } nodes && nodes[0].Kind == NodeKind.Math;
        return isLoose ? Math.Max(0, first - 1) : first;
    }

    /// <summary>从哪一块开始重算。前面有没写完的 <c>$$</c>，这里补上了结尾，就要从那里开始。</summary>
    private int FirstChunk(int first, Span changed)
    {
        var open = Array.FindIndex(plain, 0, first, chunk => chunk.HasOpenMath);
        if (open < 0) return first;
        var line = new LineCursor(Text) { Next = changed.Start };
        while (line.Next > 0 && !IsNewline(buffer[line.Next - 1])) line.Next--;
        while (line.Next < count && line.Next <= changed.End)
        {
            line.Read();
            if (line.IsMathFence) return open;
        }
        return first;
    }

    /// <summary>前后的照旧，中间换成新的。引用的名字变了的，用到它的也要重算。</summary>
    private void Settle(ReadOnlySpan<Chunk> before, List<Sketch> fresh, ReadOnlySpan<Chunk> after)
    {
        if (after is [.., { Length: 0 }]) after = after[..^1];
        // 以换行结尾的，后面还有一行可以写字。原来就有的接着用，屏幕上才知道后面没变。
        var isOpen = count == 0 || IsNewline(buffer[count - 1]);
        var length = before.Length + fresh.Count + after.Length;
        var all = new Chunk[length + (isOpen ? 1 : 0)];
        before.CopyTo(all);
        for (var index = 0; index < fresh.Count; index++) all[before.Length + index] = fresh[index].Chunk;
        after.CopyTo(all.AsSpan(before.Length + fresh.Count));
        if (isOpen) all[length] = plain is [.., { Length: 0 } last] ? last : new Chunk();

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
                var isFresh = index >= before.Length && index < before.Length + fresh.Count;
                if (!isFresh && all[index].HasAsked(changed)) all[index] = Rebuild(starts[index], []);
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
