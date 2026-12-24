using System.Text;

namespace Markio.Text;

/// <summary>按下回车、退格、Tab，点了加粗、标题这些按钮，文字该怎么改。</summary>
/// <remarks>
/// 没有特别的就返回空的，照系统平常的来。回车是另起一段，不是换行：Markdown 里只换一行，前后还是同一段。
/// </remarks>
internal sealed partial class Page
{
    private readonly Units text;
    private readonly Screen screen;

    /// <summary>每一块的第一行是全篇第几行，最后多一个总数。</summary>
    private readonly int[] firsts;

    /// <summary>新写的换行用哪种。</summary>
    private string Newline { get; }

    /// <param name="newline">不说就照这一篇原来的写法。</param>
    public Page(Document document, string? newline = null)
    {
        text = document.Text;
        Newline = newline ?? text.Newline;
        screen = new Screen(document, 0, null);
        firsts = new int[screen.Count + 1];
        for (var chunk = 0; chunk < screen.Count; chunk++) firsts[chunk + 1] = firsts[chunk] + screen.Rows(chunk, text).Length;
    }

    /// <summary>一次按键要改的地方。</summary>
    /// <param name="Edits">从前往后，互不重叠，位置都按改之前的算。</param>
    public sealed record Typed(List<TextEdit> Edits, Span Select)
    {
        /// <summary>光标跟着文字走。</summary>
        public static Typed Keeping(IEnumerable<TextEdit> edits, Span select)
        {
            var sorted = Sorted(edits);
            var start = Follow(sorted, select.Start);
            return new Typed(sorted, new Span(start, Math.Max(start, Follow(sorted, select.End))));
        }

        public static List<TextEdit> Sorted(IEnumerable<TextEdit> edits) => [.. edits.OrderBy(it => it.Range.Start).ThenBy(it => it.Range.End)];

        /// <summary>只挪光标。</summary>
        public static Typed Go(Span select) => new([], select);

        /// <summary>换掉一处，光标停在新字后面。</summary>
        public static Typed Put(string text, Span range) => new([new TextEdit(range, text)], Span.At(range.Start + text.Length));

        /// <summary>改完以后，原来在 <paramref name="at"/> 的光标到了哪里。正好插在光标上的，光标在新字后面。</summary>
        private static int Follow(List<TextEdit> edits, int at)
        {
            var shift = 0;
            foreach (var (range, text) in edits)
            {
                if (range.End <= at) shift += text.Length - range.Length;
                else if (range.Start < at) return range.Start + shift + text.Length;
            }
            return at + shift;
        }
    }

    private int Count => firsts[^1];

    public LineView this[int at]
    {
        get
        {
            var chunk = Math.Min(firsts.LastAt(at), firsts.Length - 2);
            return screen.Line(chunk, at - firsts[chunk], text);
        }
    }

    public int LineAt(int place)
    {
        var chunk = screen.ChunkAt(place);
        return firsts[chunk] + screen.RowAt(place, chunk, text);
    }

    /// <summary>选区要在文字里面，不能切开一个字。</summary>
    public bool Holds(Span select)
    {
        return select.Start >= 0 && select.Start <= select.End && select.End <= text.Count && IsWhole(select.Start) && IsWhole(select.End);

        bool IsWhole(int at) => at == text.Count || !char.IsLowSurrogate(text[at]);
    }

    /// <summary>引用、列表记号和缩进过去以后，什么都没写。</summary>
    private bool IsEmpty(in LineView line) => text.SkipSpaces(line.Inner, line.Tail) >= line.Tail;

    /// <summary>从行首到 <paramref name="to"/>，引用的记号照抄，别的都换成空格：下一行用它开头，还在同一层里。</summary>
    private string Margin(in LineView line, int to)
    {
        var margin = new StringBuilder();
        foreach (var letter in Graphemes.Split(text.Text(line.Start, to))) margin.Append(letter is ">" or "\t" ? letter : " ");
        return margin.ToString();
    }

    /// <summary>列表里的一项，连同它下面的，到哪一行为止（不含）。</summary>
    private int ItemEnd(int at)
    {
        var (line, end) = (this[at], at + 1);
        while (end < Count)
        {
            var next = this[end];
            if (next.Quote < line.Quote || next.Level < line.Level || next.Level == line.Level && next.Row.Bullet is not null) break;
            end++;
        }
        return end;
    }

    /// <summary>同一个列表里的上一项，没有就是 -1。</summary>
    private int ItemBefore(int at)
    {
        var line = this[at];
        for (var before = at - 1; before >= 0; before--)
        {
            var other = this[before];
            if (other.Level < line.Level || other.Quote < line.Quote) return -1;
            if (other.Level == line.Level && other.Row.Bullet is not null) return before;
        }
        return -1;
    }

    /// <summary>这一行所在的那一项，从哪一行开始，不在列表里就是 -1。</summary>
    private int ItemOf(int at)
    {
        var level = this[at].Level;
        if (level == 0) return -1;
        while (at >= 0 && !(this[at].Level == level && this[at].Row.Bullet is not null)) at--;
        return at;
    }

    public Typed? Press(TextKey key, Span select)
    {
        if (!Holds(select)) return null;
        return key switch
        {
            TextKey.HeadingKey heading => SetBlock(BlockStyle.Heading, select, heading.Level),
            TextKey.InsertKey insert => Insert(insert.Block, select, insert.Caret),
            TextKey.Plain plain => plain.Key switch
            {
                TextKey.PlainKey.Enter => Enter(select),
                TextKey.PlainKey.Backspace => Backspace(select),
                TextKey.PlainKey.Tab => Tab(select, isDeeper: true),
                TextKey.PlainKey.BackTab => Tab(select, isDeeper: false),
                TextKey.PlainKey.Strong => Toggle(Style.Strong, select),
                TextKey.PlainKey.Emphasis => Toggle(Style.Emphasis, select),
                TextKey.PlainKey.Strike => Toggle(Style.Strike, select),
                TextKey.PlainKey.Highlight => Toggle(Style.Highlight, select),
                TextKey.PlainKey.Code => Toggle(Style.Code, select),
                TextKey.PlainKey.Link => PutLink(select),
                TextKey.PlainKey.Body => SetBlock(BlockStyle.Body, select),
                TextKey.PlainKey.Dots => SetBlock(BlockStyle.Dots, select),
                TextKey.PlainKey.Numbers => SetBlock(BlockStyle.Numbers, select),
                TextKey.PlainKey.Tasks => SetBlock(BlockStyle.Tasks, select),
                TextKey.PlainKey.Quote => SetBlock(BlockStyle.Quote, select),
                TextKey.PlainKey.Check => Check(select.Start),
                _ => null,
            },
            _ => null,
        };
    }
}
