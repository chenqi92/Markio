using Markio.Design;
using Markio.Text;
using Markio.Ui.Side;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using Span = Markio.Text.Span;

namespace Markio.Ui.Code;

/// <summary>画：看得见的几行字、行号、光标、选中的、找到的、折叠的小三角。</summary>
internal sealed partial class CodeView
{
    /// <summary>一截字的样子。一样的就还用上次那一块。</summary>
    private readonly record struct Face(string Words, Values<(Span Range, Use Use)> Inks);

    private Dictionary<Face, Stack<TextBlock>> live = [];
    private Batch<Rectangle> boxes = null!, lines = null!, sticks = null!, ticks = null!;
    private Batch<TextBlock> numbers = null!;
    private Batch<Border> badges = null!;
    private readonly Canvas digits = new() { IsHitTestVisible = false }, blades = new();
    private Batch<Path> triangles = null!, flags = null!;

    private IReadOnlyList<Span> marks = [];
    private int? markAt;

    /// <summary>右边那条细的记号画好了没有。它只跟着找到的变，滚的时候不用重画。</summary>
    private bool isMarked;

    /// <summary>哪几行能折。</summary>
    private Dictionary<int, Folding>? arrows;
    private bool isOverGutter;

    /// <summary>上过色的一段，和里面哪几个字是什么颜色。字变了、滚出去了才重新算。</summary>
    private (Span Range, long State, IReadOnlyList<(Span Range, Use Use)> Inks) painted = (default, -1, []);

    private void Draws()
    {
        (boxes, lines, sticks, ticks) = (Boxes.On(under), Boxes.On(over), Boxes.On(sticksFloor), Boxes.On(strip));
        over.Children.Add(sticksFloor);
        gutter.Background = Worn.Brush(Use.Page);
        gutter.Children.Add(digits);
        gutter.Children.Add(blades);
        numbers = new(digits, () => style.Words().With(it => (it.FontSize, it.TextAlignment) = (Math.Round(style.Size * 0.88 * 2) / 2, TextAlignment.Right)));
        triangles = new(blades, () => (Path)SideRow.Arrow(true, Use.Ink2, 15));
        flags = new(digits, () => Make.Icon(Glyph.Flag, 13, Use.Accent));
        badges = new(over, () => new Border { Background = Worn.Brush(Use.Wash), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0, 6, 0), Child = Make.Icon(Glyph.More, 15, Use.WashInk) });
    }

    private void Forget() => painted = (default, -1, []);

    private double GutterWide => Math.Round(Math.Max(3, editor.Draft.Lines.Count.ToString(System.Globalization.CultureInfo.InvariantCulture).Length) * ruler.Cell * 0.88) + 42;

    private void Draw()
    {
        if (Wide < 1) return;
        gutter.Width = GutterWide;
        // 刚铺上来量不准有多高，这时收一下不算翻过。
        var isPut = IsPut;
        top = Math.Clamp(top, 0, Most);
        if (isPut) put = top;
        left = Math.Clamp(left, 0, MostLeft);
        // 落在半个像素上字会发虚。
        var scale = XamlRoot?.RasterizationScale ?? 1;
        var (from, shift) = ((int)(top / High), Math.Round(top % High * scale) / scale);
        var rows = new List<CodeRow>();
        for (var at = from; at < layout.Count && (at - from) * High - shift < Tall; at++) rows.Add(layout.Row(at));
        if (rows.Count == 0) return;
        var seen = new Span(rows[0].Range.Start, rows[^1].Range.End);
        var inks = Inks(seen);
        var next = new Dictionary<Face, Stack<TextBlock>>();
        for (var at = 0; at < rows.Count; at++) DrawRow(rows[at], at * High - shift, inks, next);
        foreach (var gone in live.Values.SelectMany(it => it)) text.Children.Remove(gone);
        live = next;
        DrawGround(rows, seen, shift);
        DrawCarets(rows, shift);
        DrawGutter(rows, shift);
        DrawStrip();
        Bars();
        Place();
        Scrolled?.Invoke();
    }

    // 字

    /// <summary>多算上下各一屏，慢慢滚的时候不用每一下都来算。</summary>
    private IReadOnlyList<(Span Range, Use Use)> Inks(Span seen)
    {
        if (painted.State == editor.Draft.State && painted.Range.Start <= seen.Start && painted.Range.End >= seen.End) return painted.Inks;
        var (index, spare) = (editor.Draft.Lines, (int)(Tall / High) + 1);
        var range = new Span(index.Start(Math.Max(0, index.LineAt(seen.Start) - spare)), index.Range(Math.Min(index.Count - 1, index.LineAt(seen.End) + spare)).End);
        // 一行几百万字的，只算露着的那一截。
        if (range.Length > 400_000) range = seen.Length > 400_000 ? new Span(seen.Start, seen.Start + 400_000) : seen;
        painted = (range, editor.Draft.State, [.. editor.Inks(range).Where(it => !it.Range.IsEmpty)]);
        return painted.Inks;
    }

    /// <summary>制表符画成一个箭头。</summary>
    private static readonly Face Stop = new("→", [(new Span(0, 1), Use.Ink3)]);

    private void DrawRow(CodeRow row, double y, IReadOnlyList<(Span Range, Use Use)> inks, Dictionary<Face, Stack<TextBlock>> next)
    {
        foreach (var piece in layout.Pieces(row, left - Lead, left + Wide)) Put(new Face(Shown(editor.Draft.Words(piece.Range)), InksOf(piece.Range, inks)), piece.X);
        if (!style.ShowsBlanks) return;
        foreach (var stop in layout.Stops(row, left - Lead, left + Wide)) Put(Stop, stop);

        void Put(Face face, double x)
        {
            if (!live.TryGetValue(face, out var old) || !old.TryPop(out var block))
            {
                block = Block(face);
                text.Children.Add(block);
            }
            Canvas.SetLeft(block, Lead + x - left);
            Canvas.SetTop(block, y);
            if (!next.TryGetValue(face, out var stack)) next[face] = stack = new Stack<TextBlock>();
            stack.Push(block);
        }
    }

    /// <summary>控制符、别的分行符画成一个点，不然文本块会在那里另起一行。看得见空格的时候，空格也画成点。</summary>
    private string Shown(string words) => string.Create(words.Length, (words, style.ShowsBlanks), static (to, from) =>
    {
        for (var at = 0; at < to.Length; at++)
        {
            var one = from.words[at];
            to[at] = one == ' ' ? from.ShowsBlanks ? '·' : '\u00A0' : one < ' ' || one is '\x7F' or '\x85' or '\u2028' or '\u2029' ? '¤' : one;
        }
    });

    private Values<(Span, Use)> InksOf(Span piece, IReadOnlyList<(Span Range, Use Use)> inks)
    {
        var some = new List<(Span, Use)>();
        // 上过色的几段可能套着，后说的盖着先说的。
        foreach (var (range, use) in inks)
        {
            var (from, to) = (Math.Max(range.Start, piece.Start), Math.Min(range.End, piece.End));
            if (from < to) some.Add((new Span(from - piece.Start, to - piece.Start), use));
        }
        if (style.ShowsBlanks)
        {
            var words = editor.Draft.Words(piece);
            for (var at = 0; at < words.Length; at++)
            {
                var end = at;
                while (end < words.Length && words[end] == ' ') end++;
                if (end > at) some.Add((new Span(at, end), Use.Ink3));
                at = Math.Max(at, end);
            }
        }
        return [.. some];
    }

    private TextBlock Block(Face face)
    {
        var block = style.Words();
        if (face.Inks.Count == 0)
        {
            block.Text = face.Words;
            return block;
        }
        var uses = new Use?[face.Words.Length];
        foreach (var (range, use) in face.Inks) Array.Fill(uses, use, range.Start, range.Length);
        for (var at = 0; at < uses.Length;)
        {
            var end = at + 1;
            while (end < uses.Length && uses[end] == uses[at]) end++;
            block.Inlines.Add(new Run { Text = face.Words[at..end], Foreground = Worn.Brush(uses[at] ?? Use.Ink) });
            at = end;
        }
        return block;
    }

    // 底色

    private void DrawGround(List<CodeRow> rows, Span seen, double shift)
    {
        var carets = editor.Carets;
        var own = carets.All[carets.Main];
        var line = editor.Draft.Lines.LineAt(own.Head);
        if (carets.All.Count == 1 && own.Range.IsEmpty)
        {
            for (var at = 0; at < rows.Count; at++) if (rows[at].Line == line) boxes.Put(0, at * High - shift, Wide, High, Worn.Brush(Use.Sunk));
        }
        DrawGuides(rows, shift);
        var (mark, now, sel) = (Worn.Brush(Worn.Look[Use.Mark].Faded(0.75)), Worn.Brush(Use.Mark), Worn.Brush(Use.Sel));
        for (var at = FirstAfter(marks, seen.Start); at < marks.Count && marks[at].Start <= seen.End; at++)
        {
            Cover(marks[at], rows, shift, at == markAt ? now : mark, isLine: false);
            if (at == markAt) Cover(marks[at], rows, shift, Worn.Brush(Use.Accent), isLine: false, isUnder: true);
        }
        if (lamp is { } lit && lampAlpha > 0.01 && lit.End >= seen.Start && lit.Start <= seen.End)
        {
            var lineIndex = editor.Draft.Lines.LineAt(Math.Clamp(lit.Start, 0, editor.Draft.Length));
            var lineRange = editor.Draft.Lines.Range(lineIndex);
            var trimmedEnd = lineRange.Start + editor.Draft.Words(lineRange).TrimEnd('\r', '\n').Length;
            var isWholeLine = lit.Start <= lineRange.Start && lit.End >= trimmedEnd && trimmedEnd > lineRange.Start;
            var flashBrush = Worn.Brush(Worn.Look[Use.Mark].Faded(lampAlpha));
            if (isWholeLine)
            {
                for (var at = 0; at < rows.Count; at++) if (rows[at].Line == lineIndex) boxes.Put(0, at * High - shift, Wide, High, flashBrush);
            }
            else Cover(lit, rows, shift, flashBrush, isLine: false);
        }
        foreach (var caret in carets.All)
        {
            if (!caret.Range.IsEmpty && caret.Range.End >= seen.Start && caret.Range.Start <= seen.End) Cover(caret.Range, rows, shift, sel, isLine: true);
        }
        if (input.Composing is { IsEmpty: false } composing) Cover(composing, rows, shift, Worn.Brush(Use.Ink2), isLine: false, isUnder: true);
        boxes.Done();
        lines.Done();
    }

    /// <summary>头一个末尾在 <paramref name="place"/> 后面的。</summary>
    private static int FirstAfter(IReadOnlyList<Span> ranges, int place)
    {
        var (low, high) = (0, ranges.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (ranges[middle].End < place) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    /// <param name="isLine">连着换行一起的，行尾多盖一点。</param>
    /// <param name="isUnder">只在底下画一条线。</param>
    private void Cover(Span range, List<CodeRow> rows, double shift, Microsoft.UI.Xaml.Media.Brush brush, bool isLine, bool isUnder = false)
    {
        for (var at = 0; at < rows.Count; at++)
        {
            var row = rows[at];
            if (row.Range.Start > range.End || row.Range.End < range.Start || row.Range.Start == range.End && range.Length > 0 && !(row.Range.IsEmpty && row.Range.Start < range.End)) continue;
            var from = layout.X(row, Math.Max(range.Start, row.Range.Start));
            var to = layout.X(row, Math.Min(range.End, row.Range.End));
            if (isLine && row.IsLast && range.End > row.Range.End) to += ruler.Cell * 0.6;
            var y = at * High - shift;
            if (isUnder) lines.Put(Lead + from - left, y + High - 2.5, to - from, 1.5, brush);
            else boxes.Put(Lead + from - left, y, to - from, High, brush);
        }
    }

    /// <summary>缩进线：每四列一条，画在这一行开头空着的地方。空行照上下两行里浅的那个画，一段一段才连得起来。</summary>
    private void DrawGuides(List<CodeRow> rows, double shift)
    {
        var (brush, indents) = (Worn.Brush(Use.Line), rows.ConvertAll(row => layout.Indent(row.Line)));
        for (var at = 0; at < rows.Count; at++)
        {
            var own = indents[at];
            if (own < 0) own = Math.Min(indents.FindLastIndex(at, it => it >= 0) is >= 0 and var above ? indents[above] : 0, indents.FindIndex(at, it => it >= 0) is >= 0 and var below ? indents[below] + 1 : 0);
            for (var column = CodeLayout.Tab; column < own; column += CodeLayout.Tab) boxes.Put(Math.Round(Lead + column * ruler.Cell - left), at * High - shift, 1, High, brush);
        }
    }

    // 光标

    /// <summary>光标自己一层，一闪一闪的时候只动它。</summary>
    private readonly Canvas sticksFloor = new() { IsHitTestVisible = false };

    private void DrawCarets(List<CodeRow> rows, double shift)
    {
        var brush = Worn.Brush(Use.Accent);
        foreach (var caret in editor.Carets.All)
        {
            var at = rows.FindIndex(row => row.Range.Start <= caret.Head && (caret.Head < row.Range.End || row.IsLast && caret.Head <= row.Range.End));
            if (at >= 0) sticks.Put(Math.Round(Lead + layout.X(rows[at], caret.Head) - left) - 1, at * High - shift + 1, 2, High - 2, brush);
        }
        sticks.Done();
        foreach (var row in rows)
        {
            if (!row.IsLast || !Arrows.TryGetValue(row.Line, out var fold) || !editor.IsShut(fold)) continue;
            var badge = badges.Next(Lead + layout.X(row, row.Range.End) - left + 8, rows.IndexOf(row) * High - shift + (High - 16) / 2);
            badge.Height = 16;
        }
        badges.Done();
    }

    // 左边

    private Dictionary<int, Folding> Arrows => arrows ??= editor.Folds.GroupBy(fold => fold.Line).ToDictionary(same => same.Key, same => same.First());

    private void DrawGutter(List<CodeRow> rows, double shift)
    {
        var (own, marked, room) = (editor.Draft.Lines.LineAt(editor.Carets.All[editor.Carets.Main].Head), editor.Bookmarks.ToHashSet(), GutterWide);
        for (var at = 0; at < rows.Count; at++)
        {
            var row = rows[at];
            if (row.Part > 0) continue;
            var y = at * High - shift;
            var number = numbers.Next(0, y);
            (number.Text, number.Width, number.Foreground, number.LineHeight) = ((row.Line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), room - 26, Worn.Brush(row.Line == own ? Use.Ink : Use.Ink3), High);
            if (marked.Contains(row.Line)) flags.Next(3, y + (High - 13) / 2);
            // 展开着的，鼠标到了左边才显示，平常不添乱。
            if (!Arrows.TryGetValue(row.Line, out var fold) || !(editor.IsShut(fold) is var isShut && isShut) && !isOverGutter) continue;
            var arrow = triangles.Next(room - 21, y + (High - 15) / 2);
            arrow.RenderTransform = new Microsoft.UI.Xaml.Media.RotateTransform { Angle = isShut ? 0 : 90 };
        }
        numbers.Done();
        flags.Done();
        triangles.Done();
    }

    // 右边

    /// <summary>找到的在整篇的哪里。挤在一个像素上的只画一条。</summary>
    private void DrawStrip()
    {
        if (isMarked) return;
        isMarked = true;
        var (total, last) = (Math.Max(1, layout.Count * High), -10.0);
        var most = Math.Min(marks.Count, 100_000);
        for (var at = 0; at < most; at++)
        {
            var y = Math.Round(layout.At(marks[at].Start) * High / total * (Tall - 4));
            if (y - last < 3 && at != markAt) continue;
            ticks.Put(1.5, y, 3, at == markAt ? 3 : 2, Worn.Brush(at == markAt ? Use.Accent : Use.Need), 1);
            last = y;
        }
        ticks.Done();
    }

    private void Bars()
    {
        (down.Maximum, down.ViewportSize, down.LargeChange, down.SmallChange, down.Value) = (Most, Tall, Math.Max(High, Tall - High * 2), High * 3, top);
        down.Visibility = Most > 0 ? Visibility.Visible : Visibility.Collapsed;
        var most = MostLeft;
        (across.Maximum, across.ViewportSize, across.LargeChange, across.SmallChange, across.Value) = (most, Wide, Wide * 0.8, ruler.Cell * 8, left);
        across.Visibility = most > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
