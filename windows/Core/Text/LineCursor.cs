namespace Markio.Text;

/// <summary>正在看的一行，和看到了哪里。制表符按 4 列一格算。抄一份就能往前试着看，不成再退回来。</summary>
internal struct LineCursor(Units text)
{
    private int headColumn;

    public int Start { get; private set; }

    /// <summary>不含换行符。</summary>
    public int End { get; private set; }

    /// <summary>下一行的开头。</summary>
    public int Next { get; set; }

    public int Offset { get; private set; }

    public int Column { get; private set; }

    /// <summary>从 <see cref="Offset"/> 起第一个不是空白的字。</summary>
    public int Head { get; private set; }

    public bool IsBlank { get; private set; }

    /// <summary>一个制表符只用掉了一半，剩下的列数要补成空格。</summary>
    public int Pad { get; private set; }

    public readonly int Indent => headColumn - Column;

    public readonly char HeadUnit => Head < End ? text[Head] : '\0';

    public void Read()
    {
        Start = Next;
        End = text.LineEnd(Start);
        Next = text.AfterNewline(End);
        // 文件开头的 BOM 不算内容。
        Offset = Start == 0 && text[0] == '\uFEFF' ? 1 : Start;
        (Column, Head, headColumn, Pad) = (0, Start, 0, 0);
        FindHead();
    }

    private void FindHead()
    {
        if (Head <= Offset)
        {
            (Head, headColumn) = (Offset, Column);
            for (; Head < End; Head++)
            {
                var unit = text[Head];
                if (unit == ' ') headColumn++;
                else if (unit == '\t') headColumn += 4 - headColumn % 4;
                else break;
            }
        }
        IsBlank = Head >= End;
    }

    /// <summary>过去几个字。</summary>
    public void SkipTo(int place)
    {
        for (; Offset < place && Offset < End; Offset++) Column += text[Offset] == '\t' ? 4 - Column % 4 : 1;
        Pad = 0;
        FindHead();
    }

    /// <summary>过去几列。</summary>
    public void SkipColumns(int columns)
    {
        while (columns > 0 && Offset < End)
        {
            var width = text[Offset] == '\t' ? 4 - Column % 4 : 1;
            var used = Math.Min(columns, width);
            (Column, columns, Pad) = (Column + used, columns - used, width - used);
            if (Pad == 0) Offset++;
        }
        FindHead();
    }

    /// <summary>紧挨着的一个空格，或者制表符的一列。</summary>
    public void SkipBlank()
    {
        if (Offset < End && Ascii.IsBlank(text[Offset])) SkipColumns(1);
    }

    public bool SkipQuoteMark()
    {
        if (Indent >= 4 || HeadUnit != '>') return false;
        SkipTo(Head + 1);
        SkipBlank();
        return true;
    }

    /// <summary>从 <paramref name="from"/> 起到行尾都是空白。</summary>
    public readonly bool IsBlankFrom(int from) => text.SkipBlanks(from, End) == End;

    public readonly bool IsMathFence => Indent < 4 && HeadUnit == '$' && text.Run('$', Head) == 2 && IsBlankFrom(Head + 2);
}
