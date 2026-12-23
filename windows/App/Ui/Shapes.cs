using Markio.Design;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace Markio.Ui;

/// <summary>路径数据变成系统的图形。图形不能两处共用，每次都新做一个。</summary>
internal static class Shapes
{
    public static PathGeometry Geometry(Outline outline, double scale = 1, double dx = 0, double dy = 0, bool isEvenOdd = false)
    {
        Point At(Outline.Dot dot) => new(dot.X * scale + dx, dot.Y * scale + dy);
        var geometry = new PathGeometry { FillRule = isEvenOdd ? FillRule.EvenOdd : FillRule.Nonzero };
        PathFigure? figure = null;
        foreach (var step in outline.Steps)
        {
            if (step.Kind == Outline.Kind.Move)
            {
                figure = new PathFigure { StartPoint = At(step.One), IsFilled = true };
                geometry.Figures.Add(figure);
                continue;
            }
            if (figure is null) continue;
            switch (step.Kind)
            {
                case Outline.Kind.Line:
                    figure.Segments.Add(new LineSegment { Point = At(step.One) });
                    break;
                case Outline.Kind.Quad:
                    figure.Segments.Add(new QuadraticBezierSegment { Point1 = At(step.One), Point2 = At(step.Two) });
                    break;
                case Outline.Kind.Cubic:
                    figure.Segments.Add(new BezierSegment { Point1 = At(step.One), Point2 = At(step.Two), Point3 = At(step.Three) });
                    break;
                default:
                    figure.IsClosed = true;
                    break;
            }
        }
        return geometry;
    }

    /// <summary>图标画在 <paramref name="size"/> 见方的格子里，左上角是原点。</summary>
    public static PathGeometry Icon(Glyph glyph, double size, double x = 0, double y = 0) => Geometry(glyph.Shape, size / Glyph.Side, x, y + size);
}
