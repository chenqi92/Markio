namespace Markio.Text;

/// <summary>一块画出来的样子，还没有算上光标和前后的空行。</summary>
internal sealed class Look(Look.Row[] rows)
{
    public Row[] Rows => rows;

    /// <summary>
    /// 一段平时收起来的标记，从行首数起。光标碰到 <paramref name="From"/> 到 <paramref name="To"/>（含两端，从块的开头数起）才露出来，
    /// <paramref name="From"/> 比 <paramref name="To"/> 大就是一直收着。
    /// </summary>
    public readonly record struct Mark(int Start, int End, int From, int To);

    /// <summary>一行。里面的位置都从行首数起，前面增减了字也还能比。</summary>
    public struct Row
    {
        /// <summary>从块的开头数起。</summary>
        public int Start;

        /// <summary>不含换行符。</summary>
        public int End;

        /// <summary>引用和列表的记号过去以后，里面的内容从哪里开始。</summary>
        public int Inner;

        /// <summary>含换行符。</summary>
        public int Length;

        public PaintKind Kind;
        public int Quote;
        public int Level;
        public PaintBullet? Bullet;
        public Pile<PaintRun> Runs;
        public Pile<PaintCell> Cells;
        public Pile<Mark> Marks;

        public readonly bool IsBlank => Kind is PaintKind.Blank;

        /// <summary>除了收着的标记，看起来是不是一样。</summary>
        public readonly bool Resembles(in Row other) => Length == other.Length && Quote == other.Quote && Level == other.Level && Kind == other.Kind
            && Bullet == other.Bullet && Runs.All.SequenceEqual(other.Runs.All) && Cells.All.SequenceEqual(other.Cells.All);

        /// <summary>挪到整篇里的位置。<paramref name="at"/> 是行首。</summary>
        /// <param name="isOpen">光标碰着。</param>
        public readonly PaintLine Drawn(int at, bool isGap, bool isOpen, Values<Span> hidden, Values<Span> shown)
        {
            var (runs, cells) = (Runs.All.ToArray(), Cells.All.ToArray());
            foreach (ref var run in runs.AsSpan()) run = run with { Range = run.Range.Shifted(at) };
            foreach (ref var cell in cells.AsSpan()) cell = cell with { Range = cell.Range.Shifted(at) };
            return new PaintLine(new Span(at, at + Length), isGap ? PaintKind.Gap.It : Kind is PaintKind.Drawing drawing ? drawing with { IsOpen = isOpen } : Kind)
            {
                Quote = Quote,
                Level = Level,
                Bullet = ShiftedBullet(at),
                Runs = new Values<PaintRun>(runs),
                Cells = new Values<PaintCell>(cells),
                Hidden = hidden,
                Shown = shown,
            };
        }

        public readonly PaintBullet? ShiftedBullet(int by)
        {
            if (Bullet is null) return null;
            var kind = Bullet.Kind is BulletKind.Task task ? task with { Mark = task.Mark + by } : Bullet.Kind;
            return new PaintBullet(kind, Bullet.Range.Shifted(by));
        }
    }
}
