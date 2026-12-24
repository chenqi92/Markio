using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>能折叠的一段，都是行号。</summary>
/// <param name="Line">小三角画在这一行，它一直露在外面。</param>
/// <param name="First">收起来的头一行。</param>
/// <param name="Last">收起来的最后一行。末尾的空行不收，折上以后还隔着一点。</param>
public readonly record struct Folding(int Line, int First, int Last)
{
    /// <summary>一篇里全部能折叠的，按行号排。Markdown 按标题，别的按缩进。大文件放在后台算。</summary>
    /// <param name="lines">这一份文字的 <see cref="Draft.Lines"/>。</param>
    /// <param name="language">文件的扩展名或者语言的名字。</param>
    public static List<Folding> All(string text, LineIndex lines, string? language, CancellationToken cancel = default)
    {
        var folds = new Source(language).IsMarkdown ? Headings(new Units(text), lines, cancel) : Indents(text, lines, cancel);
        folds.Sort((a, b) => a.Line - b.Line);
        return folds;
    }

    /// <summary>每一行管着下面缩进比它多的。</summary>
    private static List<Folding> Indents(string text, LineIndex lines, CancellationToken cancel)
    {
        var (folds, opens, last) = (new List<Folding>(), new Stack<(int Line, int Width)>(), 0);
        for (var line = 0; line < lines.Count; line++)
        {
            if (line % 4096 == 0) cancel.ThrowIfCancellationRequested();
            var (at, width) = (lines.Start(line), 0);
            for (; at < text.Length && IsBlank(text[at]); at++) width += text[at] == '\t' ? Units.Tab - width % Units.Tab : 1;
            // 空行不管在哪一层。
            if (at == text.Length || IsNewline(text[at])) continue;
            CloseTo(width);
            opens.Push((line, width));
            last = line;
        }
        CloseTo(0);
        return folds;

        void CloseTo(int width)
        {
            while (opens.TryPeek(out var open) && open.Width >= width)
            {
                opens.Pop();
                if (last > open.Line) folds.Add(new Folding(open.Line, open.Line + 1, last));
            }
        }
    }

    /// <summary>只认块，不看行内的，和排版视图认出来的标题一样。</summary>
    private static List<Folding> Headings(Units text, LineIndex lines, CancellationToken cancel)
    {
        var (folds, opens) = (new List<Folding>(), new Stack<(int Line, int First, int Level)>());
        var (parser, at) = (new BlockParser(text), Front.Read(text)?.Body ?? 0);
        while (at < text.Count)
        {
            cancel.ThrowIfCancellationRequested();
            var sketch = parser.Parse(at);
            if (!sketch.Nodes.IsEmpty && sketch.Nodes[0] is { Kind: NodeKind.Heading } node)
            {
                var line = lines.LineAt(node.Start);
                CloseBefore(line, node.Detail);
                opens.Push((line, lines.LineAt(Math.Max(node.Start, node.End - 1)) + 1, node.Detail));
            }
            at += sketch.Chunk.Length;
        }
        CloseBefore(lines.Count, 0);
        return folds;

        void CloseBefore(int next, int level)
        {
            var last = next - 1;
            while (last > 0 && text.Trim(lines.Range(last).Start, lines.Range(last).End).IsEmpty) last--;
            while (opens.TryPeek(out var open) && open.Level >= level)
            {
                opens.Pop();
                if (last >= open.First) folds.Add(new Folding(open.Line, open.First, last));
            }
        }
    }
}
