using Markio.Text;

namespace Markio.Writing;

/// <summary>专注：正在写的那一段清楚，别的画淡；光标那一行总在差不多高的地方。</summary>
public sealed partial class Editor
{
    /// <summary>光标那一行离这一屏的顶上有几成。</summary>
    public const double Steady = 0.42;

    private bool isDim;

    /// <summary>开始专注的时候选着哪里、最上面是哪里。没有动过，出来就回到那里。</summary>
    private (Span Select, int Top, long State)? came;

    public bool IsDim
    {
        get => isDim;
        set
        {
            if (isDim == value) return;
            isDim = value;
            if (surface is null) return;
            if (value) came = (surface.Selection, surface.Top, Draft.State);
            Shade();
            if (value) Hold();
            else if (came is var (select, top, state) && surface.Selection == select && Draft.State == state) surface.Turn(this.top = top);
        }
    }

    /// <summary>正在写的那一段。空的就是都照平常画。</summary>
    public Span? Focus { get; private set; }

    /// <summary>换了一段才说。</summary>
    private void Shade()
    {
        Span? now = isDim && IsWriting && surface is not null ? Passage(surface.Selection.Start) : null;
        if (now == Focus) return;
        Focus = now;
        surface?.Dim(now);
    }

    /// <summary>打了字、按了键，光标那一行回到老地方。</summary>
    private void Hold()
    {
        if (isDim && IsWriting && surface is { } paper) paper.Center(paper.Selection.Start);
    }

    /// <summary>光标在的那一段：上下到空行为止，代码块、公式、图表整个算一段。</summary>
    private Span Passage(int place)
    {
        var rows = Sheet.Rows;
        var at = Sheet.At(place);
        var isCode = rows[at].Look.Block is Block.Code;
        if (!Belongs(at)) return new Span(rows[at].Start, rows[at].End);
        var (first, last) = (at, at);
        while (first > 0 && Belongs(first - 1)) first--;
        while (last + 1 < rows.Count && Belongs(last + 1)) last++;
        return new Span(rows[first].Start, rows[last].End);

        bool Belongs(int row) => isCode && rows[row].Look.Block is Block.Code || !string.IsNullOrWhiteSpace(Draft.Words(new Span(rows[row].Start, rows[row].End)));
    }
}
