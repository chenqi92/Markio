using Markio.Design;
using Markio.Handwriting;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Markio.Ui;

/// <summary>写字的画布。笔落下就写；手指要么写要么翻，看 <see cref="InkBoard.UsesFinger"/>，两根手指一定是翻。</summary>
internal sealed partial class InkCanvas : UserControl
{
    private const double RubberSize = 11;

    private readonly InkBoard board;
    private readonly Grid root = new() { Background = Worn.Brush(Tone.White.Faded(0)) };

    // 写好的和正写着的分两层：写一笔的时候，前面几百笔不用动。荧光笔压在字下面，单独一层。
    private readonly Canvas markers = new(), dry = new(), wet = new();
    private readonly CompositeTransform turn = new();
    private readonly Dictionary<InkStroke, Path> drawn = [];
    private readonly Path now = new() { IsHitTestVisible = false };
    private readonly Ellipse ring = new() { Stroke = Worn.Brush(Use.Ink3), StrokeThickness = 1, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Dictionary<uint, double> fingers = [];

    /// <summary>纸往上翻了多少。</summary>
    private double offset;

    /// <summary>正写着的那支笔、那根手指。</summary>
    private uint? holder;
    private bool isPen;
    private ulong began;
    private Pencil? pencil;
    private Windows.Foundation.Point? rubber;

    public InkCanvas(InkBoard board)
    {
        this.board = board;
        (Content, IsTabStop, UseSystemFocusVisuals) = (root, true, false);
        foreach (var layer in (Canvas[])[markers, dry, wet])
        {
            (layer.IsHitTestVisible, layer.RenderTransform) = (false, turn);
            root.Children.Add(layer);
        }
        wet.Children.Add(now);
        wet.Children.Add(ring);
        SizeChanged += (_, args) =>
        {
            if (board.Width == 0) board.Width = args.NewSize.Width;
            root.Clip = new RectangleGeometry { Rect = new(default, args.NewSize) };
            Turn(offset);
        };
        board.Changed += Show;
        Show();
        // 触摸、笔、鼠标都自己接，不让系统拿去当滚动。
        ManipulationMode = ManipulationModes.None;
        PointerPressed += (_, args) => Land(args);
        PointerMoved += (_, args) => Move(args);
        PointerReleased += (_, args) => Lift(args, true);
        PointerCanceled += (_, args) => Lift(args, false);
        PointerCaptureLost += (_, args) => Lift(args, isPen);
        PointerWheelChanged += (_, args) => Turn(offset - args.GetCurrentPoint(this).Properties.MouseWheelDelta * 0.6);
    }

    /// <summary>这张纸撤走了，笔画还有人在用。写到一半的那一笔也留下。</summary>
    public void Leave()
    {
        if (holder is not null) Finish(isKept: true);
        board.Changed -= Show;
    }

    /// <summary>比这一栏宽的纸缩到放得下。</summary>
    private double Zoom => board.Width > 0 && ActualWidth > 0 ? Math.Min(1, ActualWidth / board.Width) : 1;

    // 画

    private void Show()
    {
        var left = new HashSet<InkStroke>(board.Strokes);
        foreach (var (stroke, path) in drawn.Where(it => !left.Contains(it.Key)).ToList())
        {
            (stroke.Pen == Pen.Marker ? markers : dry).Children.Remove(path);
            drawn.Remove(stroke);
        }
        foreach (var stroke in board.Strokes)
        {
            if (drawn.ContainsKey(stroke)) continue;
            var path = drawn[stroke] = new Path { Data = Shapes.Geometry(stroke.Outline), Fill = Worn.Brush(stroke.Pen.Use) };
            (stroke.Pen == Pen.Marker ? markers : dry).Children.Add(path);
        }
        Turn(offset);
    }

    private void Turn(double to)
    {
        // 写到底了还能再往下翻大半屏，纸总是够长。
        var bottom = board.Strokes.SelectMany(it => it.Points).Select(it => it.Y).DefaultIfEmpty(0).Max() * Zoom;
        offset = Math.Clamp(to, 0, Math.Max(0, bottom - ActualHeight * 0.4));
        (turn.ScaleX, turn.ScaleY, turn.TranslateY) = (Zoom, Zoom, -offset);
    }

    // 写

    private void Land(PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(this);
        var kind = point.PointerDeviceType;
        if (kind == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed) return;
        CapturePointer(args.Pointer);
        args.Handled = true;
        if (kind == PointerDeviceType.Pen)
        {
            board.SawPen();
            // 笔来之前画的那一点是手掌。
            if (holder is not null && !isPen) Finish(isKept: false);
            fingers.Clear();
            if (holder is null) Start(point, true);
        }
        else if (kind == PointerDeviceType.Touch)
        {
            // 已经写了一会儿，另一根手指只是碰到了；刚落下就来第二根，是要翻。
            if (holder is not null && (isPen || point.Timestamp - began > 150_000)) return;
            fingers[point.PointerId] = point.Position.Y;
            if (board.UsesFinger && fingers.Count == 1) Start(point, false);
            else if (holder is not null) Finish(isKept: false);
        }
        else if (holder is null) Start(point, false);
    }

    private void Start(PointerPoint point, bool withPen)
    {
        (holder, isPen, began) = (point.PointerId, withPen, point.Timestamp);
        var held = point.Properties;
        // 笔尾的橡皮、按着笔身的按钮，都是擦。
        if (board.Pen is { } pen && !held.IsEraser && !held.IsBarrelButtonPressed)
        {
            pencil = new Pencil(pen, withPen, point.Timestamp / 1000.0);
            now.Fill = Worn.Brush(pen.Use);
        }
        else
        {
            board.StartErasing();
            rubber = Paper(point.Position);
        }
        Draw(point);
    }

    private void Move(PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(this);
        if (point.PointerId == holder)
        {
            // 两次刷新之间的点也要，字才圆。最近的在前面。
            foreach (var one in args.GetIntermediatePoints(this).Reverse()) Draw(one);
            args.Handled = true;
        }
        else if (fingers.TryGetValue(point.PointerId, out var last))
        {
            Turn(offset + (last - point.Position.Y) / fingers.Count);
            fingers[point.PointerId] = point.Position.Y;
            args.Handled = true;
        }
    }

    private void Draw(PointerPoint point)
    {
        var at = Paper(point.Position);
        if (pencil is not null)
        {
            var (across, along) = (Math.Tan(point.Properties.XTilt * Math.PI / 180), Math.Tan(point.Properties.YTilt * Math.PI / 180));
            pencil.Add(at.X, at.Y, point.Timestamp / 1000.0, point.Properties.Pressure, Math.Atan2(along, across), Math.PI / 2 - Math.Atan(Math.Sqrt(across * across + along * along)));
            now.Data = Shapes.Geometry(new InkStroke(pencil.Pen, pencil.Points).Outline);
        }
        if (rubber is not { } last) return;
        var size = RubberSize / Zoom;
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(Math.Pow(at.X - last.X, 2) + Math.Pow(at.Y - last.Y, 2)) / size));
        for (var step = 1; step <= steps; step++) board.Erase(last.X + (at.X - last.X) * step / steps, last.Y + (at.Y - last.Y) * step / steps, size);
        rubber = at;
        (ring.Width, ring.Height, ring.Visibility) = (size * 2, size * 2, Visibility.Visible);
        Canvas.SetLeft(ring, at.X - size);
        Canvas.SetTop(ring, at.Y - size);
    }

    private void Lift(PointerRoutedEventArgs args, bool isKept)
    {
        var id = args.Pointer.PointerId;
        fingers.Remove(id);
        if (id == holder) Finish(isKept);
    }

    private void Finish(bool isKept)
    {
        var done = pencil;
        (holder, pencil) = (null, null);
        if (rubber is not null) board.StopErasing();
        (rubber, ring.Visibility) = (null, Visibility.Collapsed);
        if (done is not null && isKept) board.Add(done.Stroke());
        now.Data = null;
    }

    private Windows.Foundation.Point Paper(Windows.Foundation.Point at) => new(at.X / Zoom, (at.Y + offset) / Zoom);
}
