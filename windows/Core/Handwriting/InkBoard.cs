namespace Markio.Handwriting;

/// <summary>画板上有什么、拿着哪支笔。坐标是纸上的，和屏幕多大没有关系。</summary>
public sealed class InkBoard
{
    private readonly List<IReadOnlyList<InkStroke>> past = [];
    private readonly List<IReadOnlyList<InkStroke>> future = [];

    /// <summary>认出来的字，别处存的，原样带着。画过就不准了。</summary>
    private string? text;
    private bool isKnown;

    /// <summary>这一下擦之前是什么样子。擦一下算一步，不管擦到几笔。</summary>
    private IReadOnlyList<InkStroke>? whole;

    /// <summary>空的是橡皮。</summary>
    public Pen? Pen { get; set; } = Pen.Ink;

    /// <summary>手指也能写。</summary>
    public bool UsesFinger { get; set; } = true;
    public IReadOnlyList<InkStroke> Strokes { get; private set; } = [];

    /// <summary>纸有多宽。新的一张等画布量好了才知道。</summary>
    public double Width { get; set; }
    public bool CanUndo => past.Count > 0;
    public bool CanRedo => future.Count > 0;

    public event Action? Changed;

    public void Load(InkFile file)
    {
        (Width, Strokes, text) = (file.Width, file.Strokes, file.Text);
        past.Clear();
        future.Clear();
        Changed?.Invoke();
    }

    /// <summary>用过一次笔，手指就改成翻页，手掌搁在屏幕上才不会画出东西来。想用手指还可以再打开。</summary>
    public void SawPen()
    {
        if (isKnown) return;
        (isKnown, UsesFinger) = (true, false);
        Changed?.Invoke();
    }

    public void Add(InkStroke stroke)
    {
        if (stroke.Points.Count == 0) return;
        Remember(Strokes);
        Strokes = [.. Strokes, stroke];
        Changed?.Invoke();
    }

    public void Undo() => Step(past, future);

    public void Redo() => Step(future, past);

    private void Step(List<IReadOnlyList<InkStroke>> from, List<IReadOnlyList<InkStroke>> to)
    {
        if (from.Count == 0) return;
        to.Add(Strokes);
        Strokes = from[^1];
        from.RemoveAt(from.Count - 1);
        Changed?.Invoke();
    }

    private void Remember(IReadOnlyList<InkStroke> old)
    {
        past.Add(old);
        future.Clear();
    }

    // 橡皮

    public void StartErasing() => whole = Strokes;

    public void StopErasing()
    {
        if (whole is not { } old) return;
        whole = null;
        if (ReferenceEquals(old, Strokes)) return;
        Remember(old);
        Changed?.Invoke();
    }

    /// <summary>擦掉碰到的那一截，剩下的还在。</summary>
    public void Erase(double x, double y, double radius)
    {
        var isHit = false;
        var left = new List<InkStroke>();
        foreach (var stroke in Strokes)
        {
            if (Cut(stroke, x, y, radius) is not { } pieces) left.Add(stroke);
            else
            {
                isHit = true;
                left.AddRange(pieces);
            }
        }
        if (!isHit) return;
        Strokes = left;
        Changed?.Invoke();
    }

    /// <summary>没碰到就返回空的。</summary>
    private static List<InkStroke>? Cut(InkStroke stroke, double x, double y, double radius)
    {
        bool IsHit(InkPoint point) => Far(point.X, point.Y, x, y) < radius + point.Radius;
        var near = radius + 24;
        var points = stroke.Points;
        // 写得快，两点隔得远，从中间擦过去也算。
        if (!points.Any(it => Far(it.X, it.Y, x, y) < near + it.Width) && !points.Zip(points.Skip(1)).Any(it => Distance(x, y, it.First, it.Second) < near)) return null;
        var dense = Dense(points);
        if (!dense.Exists(IsHit)) return null;
        var pieces = new List<InkStroke>();
        var run = new List<InkPoint>();
        void Close()
        {
            if (run.Count > 1) pieces.Add(new InkStroke(stroke.Pen, run));
            run = [];
        }
        foreach (var point in dense)
        {
            if (IsHit(point)) Close();
            else run.Add(point);
        }
        Close();
        return pieces;
    }

    /// <summary>四周裁掉空白，宽窄照纸来，再打开时还在原来的位置。</summary>
    public InkFile File()
    {
        var points = Strokes.SelectMany(it => it.Points).ToList();
        var right = points.Select(it => it.X + it.Width / 2).DefaultIfEmpty(0).Max();
        var bottom = points.Select(it => it.Y + it.Width / 2).DefaultIfEmpty(24).Max();
        return new InkFile(Math.Max(Width, right + 8), bottom + 16, Strokes, past.Count == 0 ? text : null);
    }

    private static double Far(double x, double y, double a, double b) => Math.Sqrt((x - a) * (x - a) + (y - b) * (y - b));

    private static double Distance(double x, double y, InkPoint a, InkPoint b)
    {
        var (dx, dy) = (b.X - a.X, b.Y - a.Y);
        var length = dx * dx + dy * dy;
        var along = length == 0 ? 0 : Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / length, 0, 1);
        return Far(a.X + dx * along, a.Y + dy * along, x, y);
    }

    /// <summary>隔得远的两点之间补上几点，擦出来的断口才整齐。</summary>
    private static List<InkPoint> Dense(IReadOnlyList<InkPoint> points)
    {
        var dense = new List<InkPoint>(points.Count);
        for (var at = 0; at < points.Count; at++)
        {
            if (at > 0)
            {
                var (from, to) = (points[at - 1], points[at]);
                var count = Math.Max(1, (int)Math.Ceiling(Far(from.X, from.Y, to.X, to.Y) / 2));
                for (var step = 1; step < count; step++) dense.Add(Mix(from, to, step / (double)count));
            }
            dense.Add(points[at]);
        }
        return dense;
    }

    private static InkPoint Mix(InkPoint a, InkPoint b, double t)
    {
        double At(double from, double to) => from + (to - from) * t;
        return new InkPoint(
            At(a.X, b.X), At(a.Y, b.Y), At(a.Time, b.Time), At(a.Width, b.Width), At(a.Height, b.Height), At(a.Opacity, b.Opacity), At(a.Force, b.Force), a.Azimuth, a.Altitude);
    }
}
