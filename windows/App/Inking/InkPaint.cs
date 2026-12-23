using Markio.Design;
using Markio.Handwriting;
using Microsoft.UI.Xaml.Media;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Markio.Ui;

/// <summary>画好的一张手写。颜色跟着主题走，夜里看还是看得清。</summary>
internal static class InkPaint
{
    /// <summary>同一支笔的画在一起，几百笔也只有三个形状。荧光笔压在字下面，先画。</summary>
    public static IEnumerable<Path> Of(InkFile file, Look look, double scale)
    {
        foreach (var pen in (Pen[])[Pen.Marker, Pen.Ink, Pen.Red])
        {
            var whole = new PathGeometry { FillRule = FillRule.Nonzero };
            foreach (var stroke in file.Strokes.Where(it => it.Pen == pen))
            {
                var own = Shapes.Geometry(stroke.Outline, scale, 0, -file.Top * scale);
                foreach (var figure in own.Figures.ToList())
                {
                    own.Figures.Remove(figure);
                    whole.Figures.Add(figure);
                }
            }
            if (whole.Figures.Count > 0) yield return new Path { Data = whole, Fill = Worn.Brush(look[pen.Use]), IsHitTestVisible = false };
        }
    }
}
