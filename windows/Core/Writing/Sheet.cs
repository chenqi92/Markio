using Markio.Text;

namespace Markio.Writing;

/// <summary>一篇的每一行长什么样。文字改了跟着改，行首的位置总是对的。</summary>
public sealed class Sheet
{
    /// <param name="length">含换行符。</param>
    public sealed class Row(int start, int length)
    {
        public int Start { get; internal set; } = start;
        public int Length { get; internal set; } = length;
        public LineLook Look { get; internal set; } = Blank;

        /// <summary>表格对齐以前的样子。栏宽变了，从这里重新对。</summary>
        internal LineLook Plain { get; set; } = Blank;
        public int End => Start + Length;
    }

    private static readonly LineLook Blank = new();
    private readonly List<Row> rows = [];

    public IReadOnlyList<Row> Rows => rows;

    /// <summary>整篇换掉。</summary>
    public void Renew(string text)
    {
        rows.Clear();
        rows.AddRange(Split(text, 0, isEnd: true));
    }

    /// <summary><paramref name="range"/> 换成了 <paramref name="length"/> 个字，<paramref name="text"/> 是改过以后的整篇。</summary>
    public void Edit(Span range, int length, string text)
    {
        var (first, last) = (At(range.Start), At(range.End));
        var shift = length - range.Length;
        var start = rows[first].Start;
        var fresh = Split(text[start..(rows[last].End + shift)], start, isEnd: last == rows.Count - 1);
        // 重涂之前先照原来的样子，不会闪一下。
        if (fresh.Count > 0) (fresh[0].Look, fresh[0].Plain) = (rows[first].Look, rows[first].Plain);
        rows.RemoveRange(first, last - first + 1);
        rows.InsertRange(first, fresh);
        if (shift == 0) return;
        for (var at = first + fresh.Count; at < rows.Count; at++) rows[at].Start += shift;
    }

    /// <summary><paramref name="place"/> 在第几行。篇末算最后一行。</summary>
    public int At(int place)
    {
        var (low, high) = (0, rows.Count - 1);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (rows[middle].Start <= place) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    /// <summary>篇末那一行没有换行符，可能是空的，也算一行：光标能停在那里。</summary>
    private static List<Row> Split(string text, int from, bool isEnd)
    {
        var rows = new List<Row>();
        var start = 0;
        while (text.IndexOf('\n', start) is >= 0 and var at)
        {
            rows.Add(new Row(from + start, at + 1 - start));
            start = at + 1;
        }
        if (isEnd || start < text.Length) rows.Add(new Row(from + start, text.Length - start));
        return rows;
    }
}
