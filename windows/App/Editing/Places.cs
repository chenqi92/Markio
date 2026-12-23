using Markio.Text;
using Markio.Writing;
using Microsoft.UI.Text;
using Windows.Foundation;

namespace Markio.Ui.Editing;

/// <summary>字在哪里。文本框报的位置不一定从哪里算起，都换成从这一篇的顶上算起。</summary>
internal sealed class Places(RichEditTextDocument document, Func<Sheet> sheet)
{
    /// <summary>看不见的地方也要答，而且不许为了答就翻过去。</summary>
    private const PointOptions Whole = PointOptions.ClientCoordinates | PointOptions.AllowOffClient | PointOptions.NoHorizontalScroll | PointOptions.NoVerticalScroll;

    /// <summary>头一个字的基线，文本框报的和该在的差多少。</summary>
    private double shift;

    /// <summary>量之前先对一次。<paramref name="top"/> 是头一行上面多留的。</summary>
    public void Settle(double top)
    {
        var look = sheet().Rows[0].Look;
        shift = top + look.SpaceAbove + look.Baseline - Raw(0);
    }

    private double Raw(int at)
    {
        document.GetRange(at, at + 1).GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Baseline, Whole | PointOptions.Start, out var point);
        return point.Y;
    }

    /// <summary>这个字的基线。</summary>
    public double Baseline(int at) => Raw(at) + shift;

    /// <summary>一段字，折了行的一行一截。</summary>
    public IEnumerable<(double Left, double Right, double Baseline)> Pieces(Span range)
    {
        var from = range.Start;
        while (from < range.End)
        {
            var line = Baseline(from);
            var (low, high) = (from, range.End - 1);
            // 这一行到哪里为止。
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                if (Math.Abs(Baseline(middle) - line) < 1) low = middle;
                else high = middle - 1;
            }
            document.GetRange(from, low + 1).GetRect(Whole, out var rect, out _);
            if (rect.Width > 0) yield return (rect.Left, rect.Right, line);
            from = low + 1;
        }
    }

    public Rect Box(int at)
    {
        document.GetRange(at, at + 1).GetRect(Whole, out var rect, out _);
        return rect;
    }
}
