using Markio.Design;
using Markio.Handwriting;
using Markio.Text;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Block = Markio.Writing.Block;
using Bullet = Markio.Writing.Bullet;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Markio.Ui.Editing;

/// <summary>字以外的东西：底色、竖线、方框、图。字由文本框排，这些照 <see cref="LineLook"/> 画在字的下面和上面。</summary>
internal sealed class LineArt(Editor editor, Canvas below, Canvas above, Places places)
{
    /// <summary>画到纸边外面多远。</summary>
    private const double Spill = 4000;

    /// <summary>一行从哪里到哪里，连上下空着的一起算。</summary>
    private readonly record struct Place(Sheet.Row Row, double Top, double Bottom, double Baseline, bool IsTop, bool IsEnd)
    {
        public LineLook Look => Row.Look;
        public double Height => Bottom - Top;
    }

    private readonly Brushwork under = new(below), over = new(above);
    private readonly List<(Windows.Foundation.Rect Box, Goal Goal)> goals = [];
    private PageStyle page = editor.Page;

    /// <summary>点了方框，说的是哪一行。</summary>
    public Action<int> Check { get; init; } = _ => { };

    /// <summary>点了手写。</summary>
    public Action<string> OpenInk { get; init; } = _ => { };

    /// <summary>点了正文里的图，放大看。</summary>
    public Action<string> OpenPhoto { get; init; } = _ => { };

    private double Size => page.Size;
    private double Left => page.Margin;
    private double Right => page.Margin + page.Width;
    private Skin.Slots Slot => page.Skin.Slot;

    /// <summary>这个地方是不是一个链接。</summary>
    public Goal? GoalAt(Windows.Foundation.Point point) => goals.Find(it => it.Box.Contains(point)).Goal;

    /// <summary><paramref name="from"/> 到 <paramref name="to"/> 这段高度里的每一行，画一遍。返回真正画到了哪里。</summary>
    public (double From, double To) Paint(double from, double to)
    {
        page = editor.Page;
        under.Clear();
        over.Clear();
        goals.Clear();
        var rows = editor.Sheet.Rows;
        var first = First(from);
        var seen = new List<Place>();
        for (var at = first; at < rows.Count; at++)
        {
            var place = Of(rows[at], at == 0, at == rows.Count - 1);
            if (place.Top > to) break;
            seen.Add(place);
        }
        if (seen.Count == 0) return (from, to);
        Rules(seen);
        Grounds(seen);
        foreach (var place in seen) Draw(place);
        return (first == 0 ? double.NegativeInfinity : seen[0].Top, seen[^1].IsEnd ? double.PositiveInfinity : seen[^1].Bottom);
    }

    /// <summary>这个高度上是第几行。</summary>
    public int First(double y)
    {
        var rows = editor.Sheet.Rows;
        var (low, high) = (0, rows.Count - 1);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (Top(rows[middle]) <= y) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    /// <summary>末一行的底在哪里。</summary>
    public double Bottom => editor.Sheet.Rows is [.., var last] ? Of(last, false, true).Bottom : 0;

    public double Top(Sheet.Row row) => places.Baseline(row.Start) - row.Look.Baseline - row.Look.SpaceAbove;

    public (double Top, double Bottom) Bounds(int rowIndex)
    {
        var rows = editor.Sheet.Rows;
        var clamped = Math.Clamp(rowIndex, 0, rows.Count - 1);
        var p = Of(rows[clamped], clamped == 0, clamped == rows.Count - 1);
        return (p.Top, p.Bottom);
    }

    private Place Of(Sheet.Row row, bool isTop, bool isEnd)
    {
        var look = row.Look;
        var baseline = places.Baseline(row.Start);
        var last = row.Length > 1 ? places.Baseline(row.End - 1) : baseline;
        return new Place(row, baseline - look.Baseline - look.SpaceAbove, last + look.Height - look.Baseline + look.SpaceBelow, baseline, isTop, isEnd);
    }

    private static CornerRadius Corner(double size, double height, bool isFirst = true, bool isLast = true)
    {
        var round = Math.Min(size, height / 2);
        return new CornerRadius(isFirst ? round : 0, isFirst ? round : 0, isLast ? round : 0, isLast ? round : 0);
    }

    /// <summary>从 <paramref name="first"/> 到 <paramref name="last"/> 以外的蒙上一层。</summary>
    public void Veil(Sheet.Row first, Sheet.Row last)
    {
        var tone = page[Use.Page].Faded(0.7);
        var bottom = Of(last, false, false).Bottom;
        over.Fill(-Spill, Top(first) - Spill * 10, page.Room + Spill, Top(first), tone);
        over.Fill(-Spill, bottom, page.Room + Spill, bottom + Spill * 10, tone);
    }

    // 字的下面

    /// <summary>稿纸上的横线，和两边的竖线，一直画到纸边。</summary>
    private void Rules(List<Place> seen)
    {
        if (!page.IsRuled) return;
        foreach (var place in seen)
        {
            var top = place.Top - (place.IsTop ? Spill : 0);
            if (place.Look is { Block: not null } or { Picture: not null } or { Kind: PaintKind.Drawing } or { IsFolded: true, Kind: PaintKind.Rule }) continue;
            // 从最后一行往上，一格一条。标题一行占两格的，中间那条会从字上穿过去，不画。
            var tall = Math.Max(1, (int)Math.Round(place.Look.Height / page.LineHeight));
            for (var at = place.IsEnd ? -(int)(Spill / page.LineHeight) : 0; ; at++)
            {
                var y = place.Bottom - page.LineHeight / 6 - at * page.LineHeight;
                if (y <= top) break;
                if (at <= 0 || at % tall == 0 || y < place.Top + place.Look.SpaceAbove) under.Fill(Left - 12, Math.Round(y), Right + 12, Math.Round(y) + 1, page[Use.Rule]);
            }
        }
        var (from, to) = (seen[0].Top - Spill, seen[^1].Bottom + Spill);
        under.Fill(Left - 13.5, from, Left - 12, to, page[Use.Rule]);
        under.Fill(Right + 12, from, Right + 13.5, to, page[Use.Rule]);
    }

    /// <summary>连成一片的几行共用一块底，一次画完，中间不留缝。</summary>
    private void Grounds(List<Place> seen)
    {
        for (var at = 0; at < seen.Count; at++)
        {
            var (place, last) = (seen[at], at);
            if (place.Look.IsBand) under.Fill(-Spill, place.Top - Spill, page.Room + Spill, place.Bottom - 12, page[Use.Bar]);
            while (last + 1 < seen.Count && !seen[last].Look.IsLast && seen[last + 1].Look is { IsFirst: false } next && next.Block == place.Look.Block && next.Quote == place.Look.Quote) last++;
            Ground(place, seen[last]);
            for (var row = at; row <= last; row++) if (seen[row].Look.Block is Block.Table) Table(seen[row]);
            at = last;
        }
    }

    private void Ground(Place first, Place last)
    {
        var look = first.Look;
        switch (look.Block)
        {
            case null:
                return;
            case Block.Code or Block.Credential or Block.Front:
                Slab(first, last, look.Edge, Use.Sunk);
                break;
            case Block.Callout callout:
                Slab(first, last, look.Edge - page.QuoteStep, CalloutLook.Of(callout.Kind).Ground);
                return;
            case Block.Quote when Slot.Quote == "box":
                Slab(first, last, look.Edge - page.QuoteStep, Use.Sunk);
                return;
        }
        // 引用里的代码、表格，外面那条竖线照样连着。
        if (Slot.Quote != "rule") return;
        for (var level = 0; level < look.Quote; level++) under.Fill(Left + level * page.QuoteStep, first.Top, Left + level * page.QuoteStep + 2, last.Bottom, page[Use.Edge]);
    }

    private void Slab(Place first, Place last, double left, Use use) =>
        under.Slab(Left + left, first.Top, Right, last.Bottom, page[use], Corner(page.Skin.RadiusLarge, last.Bottom - first.Top, first.Look.IsFirst, last.Look.IsLast));

    private void Table(Place place)
    {
        const double thin = 1, thick = 1.5;
        var look = place.Look;
        var isRule = look.Kind is PaintKind.TableRule;
        if (look.Cells.Count == 0 && !isRule) return;
        var (left, top, bottom) = (Left + look.Indent, Math.Round(place.Top), Math.Round(place.Bottom));
        void Line(double y, double width, Use use) => under.Fill(left, y, Right, y + width, page[use]);
        switch (Slot.Table)
        {
            case "three":
                if (look.IsFirst) Line(top, thick, Use.Ink);
                if (isRule) Line(top, 0.8, Use.Ink);
                if (look.IsLast) Line(bottom - thick, thick, Use.Ink);
                break;
            case "grid":
                if (look.IsFirst) Line(top, thick, Use.Edge);
                if (!isRule) Line(bottom - thin, thin, look.IsLast ? Use.Edge : Use.Rule);
                foreach (var cell in look.Cells.Skip(1)) under.Fill(left + cell.Left - Size * 0.7, top, left + cell.Left - Size * 0.7 + thin, bottom, page[Use.Rule]);
                foreach (var x in (double[])[left, Right - thick]) under.Fill(x, top, x + thick, bottom, page[Use.Edge]);
                break;
            case "fill" when look.Kind is PaintKind.TableHead:
                under.Slab(left, top, Right, bottom, page[Use.Sunk], Corner(page.Skin.Radius, place.Height));
                break;
            case "fill" when isRule || look.IsLast:
                break;
            default:
                if (!isRule) Line(bottom - thin, thin, Use.Line);
                break;
        }
    }

    /// <summary>底下已经垫着一层同样的颜色，再垫就看不出来了。</summary>
    private bool IsOnSunk(LineLook look) => look.Block switch
    {
        Block.Callout callout => CalloutLook.Of(callout.Kind).Ground == Use.Sunk,
        Block.Quote => Slot.Quote == "box",
        _ => look.Kind is PaintKind.TableHead && Slot.Table == "fill",
    };

    /// <summary>荧光、行内代码的底。</summary>
    private void Washes(Place place)
    {
        foreach (var wash in place.Look.Washes)
        {
            var isCode = wash.Use == Use.Sunk;
            var side = isCode ? PageStyle.WashPad(Size) : wash.Size * 0.08;
            var tone = page[isCode && IsOnSunk(place.Look) ? Use.Line : wash.Use];
            foreach (var (left, right, y) in places.Pieces(wash.Range.Shifted(place.Row.Start)))
            {
                var (top, bottom) = (y - wash.Size * (isCode ? 1.16 : 0.98), y + wash.Size * (isCode ? 0.42 : 0.24));
                // 末一个字后面让出来的地方算在字宽里了。
                under.Slab(left - side, top, right + (isCode ? 0 : side), bottom, tone, Corner(Math.Min(page.Skin.Radius, isCode ? 5 : 3), bottom - top));
            }
        }
    }

    // 字的上面

    private void Draw(Place place)
    {
        var look = place.Look;
        if (!look.IsFolded)
        {
            Washes(place);
            Leads(place);
            Dots(place);
        }
        if (look.Bullet is { } bullet) Mark(place, bullet);
        if (look.Picture is { Height: > 0 } picture) Show(place, picture);
        if (look.Figure is { } figure) Show(place, figure);
        foreach (var sum in look.Maths) Show(place, sum);
        if (look is { Kind: PaintKind.Rule, IsFolded: true }) over.Fill(Left + look.Indent, Math.Round((place.Top + place.Bottom) / 2), Right, Math.Round((place.Top + place.Bottom) / 2) + 1, page[Use.Edge]);
        if (look is { IsWrapped: true, IsFolded: true }) Cells(place);
        if (look is { Block: Block.Credential, IsFolded: true }) Mask(place);
        if (look.Kind is PaintKind.Callout callout) Head(place, CalloutLook.Of(callout.Kind));
    }

    /// <summary>链接下面淡淡的一条线，同时记下它在哪里，点的时候用。</summary>
    private void Leads(Place place)
    {
        foreach (var lead in place.Look.Leads)
        {
            foreach (var (left, right, y) in places.Pieces(lead.Range.Shifted(place.Row.Start)))
            {
                goals.Add((new Windows.Foundation.Rect(left, y - Size, right - left, Size * 1.4), lead.Goal));
                if (Slot.Link == "underline") over.Fill(left, Math.Round(y + Size * 0.22), right, Math.Round(y + Size * 0.22) + 1, page[Use.Link].Faded(0.45));
            }
        }
    }

    /// <summary>中文的强调点在字下面。</summary>
    private void Dots(Place place)
    {
        foreach (var mark in place.Look.Dots)
        {
            for (var at = mark.Range.Start; at < mark.Range.End; at++)
            {
                if (editor.Draft.Text[place.Row.Start + at] is < '\u3400' or > '\u9FFF') continue;
                foreach (var (left, _, y) in places.Pieces(new Span(at, at + 1).Shifted(place.Row.Start))) over.Dot(left + mark.Size / 2, y + mark.Size * 0.3, mark.Size * 0.065, mark.Ink);
            }
        }
    }

    private void Mark(Place place, Bullet bullet)
    {
        var (start, middle) = (Left + place.Look.Indent, place.Baseline - PageStyle.Middle(Size));
        switch (bullet)
        {
            case Bullet.Dot { Level: var level } when level % 2 == 1:
                over.Dot(start - Size * 0.8, middle, Size * 0.14, page[Use.Ink2]);
                break;
            case Bullet.Dot:
                over.Ring(start - Size * 0.8, middle, Size * 0.14 - 0.9, 1.2, page[Use.Ink2]);
                break;
            case Bullet.Number number:
                over.Words(Make.Words(number.Text, Voice.Text, Size, use: Use.Ink2), 0, place.Baseline, right: start - Size * 0.42);
                break;
            case Bullet.Task task:
                Box(place, start, middle, task.IsDone);
                break;
        }
    }

    /// <summary>任务方框，点得着的地方比看上去大一圈。</summary>
    private void Box(Place place, double start, double middle, bool isDone)
    {
        const double spare = 5;
        var side = Math.Round(Size * 1.02);
        var corner = new CornerRadius(Math.Min(page.Skin.Radius, 4));
        var box = new Border { Width = side, Height = side, CornerRadius = corner, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (isDone)
        {
            box.Background = Worn.Brush(Use.Accent);
            var tick = new PathFigure { StartPoint = new(side * 0.26, side * 0.52), Segments = { new LineSegment { Point = new(side * 0.43, side * 0.69) }, new LineSegment { Point = new(side * 0.76, side * 0.33) } } };
            box.Child = new Path
            {
                Data = new PathGeometry { Figures = { tick } }, Stroke = Worn.Brush(Use.OnAccent), StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
            };
        }
        else (box.BorderBrush, box.BorderThickness) = (Worn.Brush(Use.Edge), new Thickness(1.4));
        var at = place.Row.Start;
        var words = editor.Draft.Text.Substring(at, place.Row.Length).Trim();
        var button = new Flat(box, isDone ? $"去掉勾：{words}" : $"做完了：{words}", () => Check(at))
        {
            Width = side + spare * 2, Height = side + spare * 2, CornerRadius = corner, IsTabStop = false, AllowFocusOnInteraction = false, IsHitTestVisible = !editor.IsLocked,
        };
        over.Put(button, start - Size * 0.5 - side - spare, Math.Round(middle - side / 2) - spare);
    }

    private void Show(Place place, Picture picture)
    {
        var (left, top) = (Left + place.Look.Indent, place.Top);
        var corner = Corner(page.Skin.Radius, picture.Height);
        switch (editor.Pictures.Find(picture.Target))
        {
            case { Ink: { } ink } sight:
                var paper = new Canvas { Width = picture.Width, Height = picture.Height, Background = Worn.Brush(Tone.White.Faded(0)) };
                foreach (var stroke in InkPaint.Of(ink, page.Look, picture.Width / Math.Max(1, sight.Width))) paper.Children.Add(stroke);
                over.Put(new Flat(paper, editor.IsLocked ? "手写" : "手写，点开接着写", () => OpenInk(picture.Target))
                {
                    Width = picture.Width, Height = picture.Height, IsTabStop = false, AllowFocusOnInteraction = false, IsHitTestVisible = !editor.IsLocked,
                }, left, top);
                return;
            case { } sight:
                var photoLabel = picture.Label.Length > 0 ? picture.Label : "图片";
                Border? photo = null;
                var bitmap = Images.Of(sight, out var isReady, () =>
                {
                    if (photo is { } readyPhoto) Motion.ToOpacity(readyPhoto, 1, Motion.ImageFadeMs, from: 0);
                });
                if (!isReady) under.Slab(left, top, left + picture.Width, top + picture.Height, page[Use.Sunk], corner);
                var photoBox = photo = new Border
                {
                    Width = picture.Width,
                    Height = picture.Height,
                    CornerRadius = corner,
                    Opacity = isReady ? 1 : 0,
                    Background = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.Fill },
                };
                over.Put(new Flat(photoBox, $"{photoLabel}，点开看大图", () => OpenPhoto(picture.Target))
                {
                    Width = picture.Width,
                    Height = picture.Height,
                    CornerRadius = corner,
                    IsTabStop = false,
                    AllowFocusOnInteraction = false,
                }, left, top);
                break;
            // 站外图片默认不取：显示域名框，点一下取这一张，右键可允许整个网站。
            case null when picture.IsRemoteBlocked:
                var hostWords = Make.Words($"{picture.RemoteHost} · 点一下取这一张", Voice.Ui, Math.Round(Size * 0.86), use: Use.Ink2);
                var hostLine = Make.Line("Auto,*", 10, Make.Icon(Glyph.Globe, 18, Use.Ink2), hostWords);
                (hostLine.Padding, hostLine.VerticalAlignment) = (new Thickness(16, 0, 16, 0), VerticalAlignment.Center);
                var remoteBox = new Flat(hostLine, $"加载来自 {picture.RemoteHost} 的图片", () => editor.Pictures.AllowOnce(picture.Target))
                {
                    Width = picture.Width, Height = picture.Height, CornerRadius = corner, Background = Worn.Brush(Use.Sunk), HorizontalContentAlignment = HorizontalAlignment.Left,
                    IsTabStop = false, AllowFocusOnInteraction = false,
                };
                Menus.Context(remoteBox, () => Menus.Of(
                    Menus.Item("取这一张", Glyph.PutDown, () => editor.Pictures.AllowOnce(picture.Target)),
                    picture.RemoteHost.Length > 0 ? Menus.Item($"“{picture.RemoteHost}”的图都取", Glyph.Globe, () => editor.Model.AllowImageDomain(picture.RemoteHost)) : null,
                    Menus.Item("拷贝图片地址", Glyph.Copy, () => Copier.Put(picture.Target))));
                over.Put(remoteBox, left, top);
                break;
            // 附件还没取到这台设备上：点一下就取，取着的时候再点就不取了。
            case null when picture.IsLater:
                var name = editor.Pictures.Later(picture.Target) is { } path ? path[(path.LastIndexOf('/') + 1)..] : "";
                var words = Make.Words(picture.Percent is { } percent ? $"{percent}%" : name, Voice.Ui, Math.Round(Size * 0.86), use: Use.Ink2);
                var line = Make.Line("Auto,*", 10, Make.Icon(picture.Percent is null ? Glyph.PutDown : Glyph.Close, 18, Use.Ink2), words);
                (line.Padding, line.VerticalAlignment) = (new Thickness(16, 0, 16, 0), VerticalAlignment.Center);
                over.Put(new Flat(line, picture.Percent is null ? $"取下来：{name}" : $"不取了：{name}", () =>
                {
                    if (picture.Percent is not null) editor.Pictures.Stop(picture.Target);
                    else _ = editor.Model.Attempt(() => editor.Pictures.Fetch(picture.Target));
                })
                {
                    Width = picture.Width, Height = picture.Height, CornerRadius = corner, Background = Worn.Brush(Use.Sunk), HorizontalContentAlignment = HorizontalAlignment.Left,
                    IsTabStop = false, AllowFocusOnInteraction = false,
                }, left, top);
                break;
            default:
                under.Slab(left, top, left + picture.Width, top + picture.Height, page[Use.Sunk], corner);
                break;
        }
        if (picture.Label.Length == 0) return;
        var label = Make.Words(picture.Label, Voice.Ui, Math.Round(Size * 0.82), use: Use.Ink2);
        (label.Width, label.TextAlignment) = (picture.Width, TextAlignment.Center);
        over.Words(label, left, top + picture.Height + Size * 1.25);
    }

    // 公式和图表

    /// <summary>夹在字里的公式，落在同一条基线上。</summary>
    private void Show(Place place, Sum sum)
    {
        var at = place.Row.Start + sum.Place;
        over.Formula(sum.Picture, places.Box(at).Left + Sum.Side, places.Baseline(at), sum.Scale, place.Look.Text.Ink, editor.Maths).Named(sum.Source);
    }

    /// <summary>单独一段的公式和图表，放在正中。露着原文的，画在底下。</summary>
    private void Show(Place place, Figure figure)
    {
        var (look, inset) = (place.Look, figure.IsPreview ? Figure.Inset : 0);
        var (start, end) = (Left + look.Edge + inset, Right - inset);
        var room = figure.IsPreview ? look.Below : look.Above;
        var head = figure.IsPreview ? place.Bottom - (look.IsLast ? look.Pad : 0) - room : place.Top + (look.IsFirst ? look.Pad : 0);
        var (left, top) = (Math.Round(start + Math.Max(0, end - start - figure.Width) / 2), head + Math.Max(Math.Round(Size * 0.5) / 2, (room - figure.Height) / 2));
        switch (figure.Sight)
        {
            case Sight.Formula it:
                var baseline = top + it.Picture.Ascent * figure.Scale;
                over.Formula(it.Picture, left, baseline, figure.Scale, page[Use.Ink], editor.Maths).Named(it.Source);
                if (it.Tag is { } tag) over.Words(Make.Words($"({tag})", Voice.Text, Size, use: Use.Ink2), 0, baseline, right: end);
                break;
            case Sight.Diagram it:
                over.Put(new Border { Width = figure.Width, Height = figure.Height, IsHitTestVisible = false, Background = new ImageBrush { ImageSource = Images.Of(it.Drawing, page.Look.IsDark), Stretch = Stretch.Fill } }, left, top).Named("图表");
                break;
            case Sight.Waiting when !figure.IsPreview:
                under.Slab(left, top, left + figure.Width, top + figure.Height, page[Use.Sunk], Corner(page.Skin.Radius, figure.Height));
                break;
        }
    }

    /// <summary>夹着公式的一格，字和公式照折好的几行摆。</summary>
    private void Flow(Cell cell, double left, double top, Tone ink)
    {
        var flow = CellFlow.Of(cell, ruler, cell.Width, page.CellLine);
        foreach (var piece in flow.Pieces)
        {
            var (x, baseline) = (left + piece.Left, top + piece.Row * flow.Line + flow.Baseline);
            if (piece.Sum is { } sum) over.Formula(sum.Picture, x + Sum.Side, baseline, sum.Scale, ink, editor.Maths).Named(sum.Source);
            else over.Words(Ruler.Words(cell.Words, cell.Runs, piece.Range), x, baseline);
        }
    }

    private readonly Ruler ruler = new();

    /// <summary>放不下的表格，每一格自己折行。</summary>
    private void Cells(Place place)
    {
        // 有一格夹着公式，这一行的几格都一样排，字才在一条线上。
        var hasMath = CellFlow.Needs(place.Look.Cells);
        foreach (var cell in place.Look.Cells)
        {
            if (hasMath)
            {
                Flow(cell, Left + place.Look.Indent + cell.Left, place.Top + Math.Round(Size * 0.35), place.Look.Text.Ink);
                continue;
            }
            var words = Ruler.Words(cell.Words, cell.Runs);
            (words.Width, words.TextWrapping, words.IsHitTestVisible) = (cell.Width, TextWrapping.Wrap, false);
            (words.LineHeight, words.LineStackingStrategy) = (page.CellLine, LineStackingStrategy.BlockLineHeight);
            words.TextAlignment = cell.Align switch { CellAlign.Center => TextAlignment.Center, CellAlign.End => TextAlignment.Right, _ => TextAlignment.Left };
            AutomationProperties.SetAccessibilityView(words, AccessibilityView.Raw);
            over.Put(words, Left + place.Look.Indent + cell.Left, place.Top + Math.Round(Size * 0.35));
        }
    }

    /// <summary>账号密码不显示，长短也看不出来。光标进去才看得到。</summary>
    private void Mask(Place place)
    {
        for (var at = 0; at < 8; at++) over.Dot(Left + place.Look.Indent + Size * 0.13 + Size * 0.55 * at, place.Baseline - PageStyle.Middle(page.CodeSize), Size * 0.13, page[Use.Ink3]);
    }

    private void Head(Place place, CalloutLook callout)
    {
        var side = Size * 1.15;
        over.Icon(callout.Glyph, Left + place.Look.Edge + Size * 0.5 - side / 2, place.Baseline - PageStyle.Middle(Size) - side / 2, side, page[callout.Ink]);
        // 没有自己写标题的，补上这一类的名字。
        if (place.Look.IsFolded) over.Words(Make.Words(callout.Name, Voice.Ui, Math.Round(Size * 0.95), 600, callout.Ink), Left + place.Look.Indent, place.Baseline);
    }
}
