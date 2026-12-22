using Markio.Text;
using Xunit;

namespace Markio.Tests.Text;

public class RandomTests
{
    /// <summary>屏幕上每个字现在的样子。界面就是这么做的：先按原来的挪，再把给出来的几行重新涂。</summary>
    private sealed class Canvas(int count)
    {
        private readonly List<(PaintLine Line, int At)?> dots = [.. new (PaintLine, int)?[count]];

        /// <summary>新打的字先跟着前一个字的样子，和系统的文本控件一样。</summary>
        public void Edit(Span range, int count)
        {
            var near = range.Start > 0 ? dots[range.Start - 1] : null;
            dots.RemoveRange(range.Start, range.Length);
            dots.InsertRange(range.Start, Enumerable.Repeat(near, count));
        }

        public void Lay(Values<PaintLine> lines)
        {
            foreach (var line in lines)
            {
                var shape = Moved(line, -line.Range.Start);
                for (var at = line.Range.Start; at < line.Range.End; at++) dots[at] = (shape, at - line.Range.Start);
            }
        }

        public static Canvas Whole(string text, Span? select)
        {
            var canvas = new Canvas(text.Length);
            canvas.Lay(new Draft(text).Paint(0, select).Lines);
            return canvas;
        }

        /// <summary>第一个不一样的字，说清楚两边各是什么。</summary>
        public string? Differs(Canvas other)
        {
            for (var at = 0; at < Math.Max(dots.Count, other.dots.Count); at++)
            {
                if (at >= dots.Count || at >= other.dots.Count || dots[at] != other.dots[at]) return $"第 {at} 个字\n屏幕上 {dots.ElementAtOrDefault(at)}\n应该是 {other.dots.ElementAtOrDefault(at)}";
            }
            return null;
        }

        private static PaintLine Moved(PaintLine line, int by) => line with
        {
            Range = line.Range.Shifted(by),
            Bullet = line.Bullet is not { } bullet ? null : new PaintBullet(
                bullet.Kind is BulletKind.Task task ? task with { Mark = task.Mark + by } : bullet.Kind, bullet.Range.Shifted(by)),
            Runs = [.. line.Runs.Select(it => it with { Range = it.Range.Shifted(by) })],
            Hidden = [.. line.Hidden.Select(it => it.Shifted(by))],
            Shown = [.. line.Shown.Select(it => it.Shifted(by))],
            Cells = [.. line.Cells.Select(it => it with { Range = it.Range.Shifted(by) })],
        };
    }

    private static bool IsSame(Document one, Document other) =>
        one.Starts.AsSpan().SequenceEqual(other.Starts) && one.Chunks.Zip(other.Chunks).All(it => IsSame(it.First, it.Second));

    private static bool IsSame(Chunk one, Chunk other) =>
        one.Length == other.Length && one.Nodes.All.SequenceEqual(other.Nodes.All) && one.Links.All.SequenceEqual(other.Links.All)
        && one.Names.All.SequenceEqual(other.Names.All) && one.Pool.All.SequenceEqual(other.Pool.All)
        && one.Definitions.All.SequenceEqual(other.Definitions.All) && one.Strays.AsSpan().SequenceEqual(other.Strays) && Shape(one.Front) == Shape(other.Front);

    /// <summary>一块写成一行，对不上时好看出是哪里。</summary>
    private static List<string> Shape(Document document) =>
    [
        .. document.Chunks.Zip(document.Starts, (chunk, start) =>
            $"{start} {chunk.Length} {List(chunk.Nodes.All)} {List(chunk.Links.All)} {List(chunk.Names.All)} {chunk.Pool.All} {List(chunk.Definitions.All)} "
            + $"{List<Stray>(chunk.Strays)} {Shape(chunk.Front)}"),
    ];

    private static string Shape(Front? front) => front is null ? "" : $"{front} {string.Join(';', front.Entries.Select(it => $"{it} {string.Join(',', it.Items)}"))}";

    private static string List<T>(ReadOnlySpan<T> items) => string.Join(',', items.ToArray());

    [Theory]
    [InlineData(100), InlineData(101), InlineData(102), InlineData(103), InlineData(104), InlineData(105)]
    public void 改一处只重算几块_结果和整篇重算完全一样(ulong seed)
    {
        var dice = new Dice(seed);
        for (var round = 0; round < 150; round++)
        {
            var text = dice.Scramble(70);
            var document = new Document(text);
            for (var step = 0; step < 20; step++)
            {
                var old = text;
                var patches = new List<Step.Patch>();
                // 多数时候改一处，也试试一次改好几处。
                for (var (left, from) = (dice.Chance(0.8) ? 1 : dice.Roll(2, 10), 0); left > 0 && from <= old.Length; left--)
                {
                    var start = dice.Edge(old, from);
                    var end = dice.Chance(0.5) ? dice.Edge(old, start, start + 8) : start;
                    patches.Add(new Step.Patch(start, old[start..end], dice.Scramble(dice.Chance(0.8) ? 2 : 8)));
                    from = end + 1;
                    if (from < old.Length && char.IsLowSurrogate(old[from])) from++;
                }
                document.Edit(patches);
                text = old.With(new Step(patches).Edits);
                Assert.Equal(text, document.Text.Text(0, document.Text.Count));
                var fresh = new Document(text);
                if (IsSame(document, fresh)) continue;
                var (got, want) = (Shape(document), Shape(fresh));
                var at = got.Zip(want).TakeWhile(it => it.First == it.Second).Count();
                Assert.Fail($"{old.Show()} 改了 {string.Join('；', patches)}\n第 {at} 块：{got.ElementAtOrDefault(at)}\n应该是：{want.ElementAtOrDefault(at)}");
            }
        }
    }

    [Theory]
    [InlineData(200), InlineData(201), InlineData(202), InlineData(203), InlineData(204), InlineData(205)]
    public void 只涂变了的几行_屏幕上和全部重涂一样(ulong seed)
    {
        var dice = new Dice(seed);
        var (redrawn, total) = (0, 0);
        for (var round = 0; round < 60; round++)
        {
            var text = dice.Scramble(60);
            var (draft, canvas, ticket) = (new Draft(text), new Canvas(text.Length), 0);
            for (var step = 0; step < 30; step++)
            {
                if (dice.Chance(0.7))
                {
                    var start = dice.Edge(text);
                    var range = new Span(start, dice.Chance(0.4) ? dice.Edge(text, start, start + 6) : start);
                    // 有时原样贴回去：文字没变，样子却丢了。
                    var with = dice.Chance(0.1) ? text.Cut(range) : dice.Scramble(3);
                    draft.Edit(range, with);
                    canvas.Edit(range, with.Length);
                    text = text.With([new TextEdit(range, with)]);
                }
                else if (dice.Chance(0.5) && (dice.Chance(0.5) ? draft.Undo() : draft.Redo()) is { } change)
                {
                    foreach (var edit in change.Edits) canvas.Edit(edit.Range, edit.Text.Length);
                    text = text.With(change.Edits);
                }
                Assert.Equal(text, draft.Text);
                Span? select = dice.Chance(0.2) ? null : dice.Select(text, 0.7);
                var paint = draft.Paint(ticket, select);
                // 有时候算完已经晚了，这一次不用。
                if (step < 29 && dice.Chance(0.3)) continue;
                canvas.Lay(paint.Lines);
                ticket = paint.Ticket;
                if (canvas.Differs(Canvas.Whole(text, select)) is { } wrong) Assert.Fail($"{text.Show()}，光标 {select}，{wrong}");
                redrawn += paint.Lines.Count;
                total += new Draft(text).Paint(0, select).Lines.Count;
            }
        }
        Assert.True(redrawn * 2 < total, $"多数时候只重涂一小半：{redrawn} / {total}");
    }

    [Fact]
    public void 乱写也不会出界()
    {
        var dice = new Dice(5);
        for (var round = 0; round < 6000; round++)
        {
            var text = dice.Scramble(24);
            var at = 0;
            foreach (var line in new Draft(text).Paint(0, Span.At(dice.Edge(text))).Lines)
            {
                Assert.True(line.Range.Start == at, text.Show());
                at = line.Range.End;
                var isGood = line.Runs.All(it => IsSolid(it.Range))
                    && line.Hidden.Zip(line.Hidden.Skip(1)).All(it => it.First.End < it.Second.Start)
                    && line.Hidden.Concat(line.Shown).All(it => IsSolid(it) && !text.Cut(it).AsSpan().ContainsAny('\n', '\r'))
                    && line.Cells.All(it => IsInside(it.Range))
                    && (line.Bullet is null || IsSolid(line.Bullet.Range));
                Assert.True(isGood, $"{text.Show()} {line}");

                bool IsInside(Span range) => line.Range.Start <= range.Start && range.End <= line.Range.End && IsWhole(range);
                bool IsSolid(Span range) => !range.IsEmpty && IsInside(range);
            }
            Assert.True(at == text.Length, text.Show());

            var found = Analysis.Analyze(text);
            IEnumerable<Span> ranges =
            [
                .. found.Headings.Select(it => it.Range), .. found.Tags.Select(it => it.Range), .. found.Blocks.Select(it => it.Range),
                .. found.Links.SelectMany(it => (Span[])[it.Range, it.TargetRange]), .. found.Tasks.SelectMany(it => (Span[])[it.Range, it.Mark]),
                .. found.Front is { } front ? front.Fields.Select(it => it.Range).Append(front.Range) : [],
            ];
            Assert.True(ranges.All(it => it.End <= text.Length && IsWhole(it)), text.Show());

            bool IsWhole(Span range) => IsEdge(range.Start) && IsEdge(range.End);
            bool IsEdge(int place) => place == text.Length || place >= 0 && place < text.Length && !char.IsLowSurrogate(text[place]);
        }
    }
}
