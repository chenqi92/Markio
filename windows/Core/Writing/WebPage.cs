using System.Globalization;
using System.Net;
using System.Text;
using Markio.Design;
using Markio.Handwriting;
using Markio.Text;
using Look = Markio.Design.Look;

namespace Markio.Writing;

/// <summary>
/// 照着主题排成一页网页，图片都装在里面，拿去打印、存成 PDF。字体、颜色、间距和屏幕上用同一份 <see cref="LineLook"/>，折行、分页交给浏览器。
/// </summary>
public sealed class WebPage
{
    /// <summary>表格由浏览器自己排，用不着量字。</summary>
    private sealed class NoRuler : IRuler
    {
        public double Width(string words, Values<Dressed> runs) => 0;

        public double Height(string words, Values<Dressed> runs, double width, double line) => line;
    }

    /// <summary>大概有几个汉字宽。</summary>
    private static double Wide(string words) => words.Sum(it => it < '\u2E80' ? 0.58 : 1);

    /// <summary>A4 纸两边各留 18 毫米，剩下这么宽。</summary>
    private const double Paper = 657;

    private readonly StringBuilder html = new();
    private readonly PageStyle page;
    private readonly Func<string, Pictures.Sight?> sight;
    private readonly string text;
    private readonly Sheet sheet = new();

    /// <param name="skin">印在白纸上，总是用白天的颜色。</param>
    /// <param name="face">一串候选字体里，这台机器上用哪个。</param>
    public static string Of(string title, string text, Skin skin, Func<IReadOnlyList<string>, string> face, Func<string, Pictures.Sight?> sight) =>
        new WebPage(text, new PageStyle(new Look(skin, false), Paper + 96, false, 14.5 / skin.Type.Size, face), sight).Make(title);

    private WebPage(string text, PageStyle page, Func<string, Pictures.Sight?> sight)
    {
        (this.page, this.sight) = (page, sight);
        var draft = new Draft(text);
        this.text = draft.Text;
        sheet.Renew(this.text);
        new Styler(page, new NoRuler(), Fit).Lay(draft.Paint(0, null).Lines, sheet, this.text, Span.At(-1));
    }

    private double Size => page.Size;
    private Skin.Slots Slot => page.Skin.Slot;

    private Picture Fit(string target)
    {
        if (sight(target) is not { } own) return new Picture(target);
        // 再高也要一页放得下。
        var scale = Math.Min(1, Math.Min(page.Width / Math.Max(1, own.Width), 860 / Math.Max(1, own.Height)));
        return new Picture(target, Width: Math.Round(own.Width * scale), Height: Math.Round(own.Height * scale), IsInk: own.Ink is not null);
    }

    // 样式和标签

    private static string N(double value) => Math.Round(value, 2).ToString(CultureInfo.InvariantCulture);

    private static string Px(double value) => N(value) + "px";

    private static string Paint(Tone tone) => tone.A == 255 ? $"#{tone.R:x2}{tone.G:x2}{tone.B:x2}" : $"rgba({tone.R},{tone.G},{tone.B},{N(tone.A / 255.0)})";

    private string Paint(Use use) => Paint(page[use]);

    private static string Safe(string words) => WebUtility.HtmlEncode(words);

    /// <summary>字体的名字放进样式里，引号和反斜杠都不许有。</summary>
    private static string Face(string name) => $"'{string.Concat(name.Where(it => char.IsLetterOrDigit(it) || it is ' ' or '-' or '_' or '.'))}'";

    private static string Style(TextLook look, TextLook? within = null)
    {
        var parts = new List<string>();
        if (look.Face != within?.Face) parts.Add($"font-family:{Face(look.Face)},sans-serif");
        if (look.Size != within?.Size) parts.Add($"font-size:{Px(look.Size)}");
        if (look.Weight != within?.Weight) parts.Add($"font-weight:{look.Weight}");
        if (look.Ink != within?.Ink) parts.Add($"color:{Paint(look.Ink)}");
        if (look.Spacing != within?.Spacing) parts.Add($"letter-spacing:{Px(look.Spacing)}");
        if (look.IsLeaning) parts.Add("font-style:italic");
        if (look.IsStruck) parts.Add("text-decoration:line-through");
        return string.Join(';', parts);
    }

    private string Make(string title)
    {
        html.Append($$"""
            <!doctype html>
            <html lang="zh-CN"><head><meta charset="utf-8"><title>{{Safe(title)}}</title>
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'">
            <style>
            @page { margin: 18mm }
            :root { color-scheme: light }
            * { box-sizing: border-box; margin: 0; padding: 0; -webkit-print-color-adjust: exact; print-color-adjust: exact }
            body { background: #fff; color: {{Paint(Use.Ink)}} }
            main { max-width: {{Px(page.Width)}}; margin: 0 auto{{(page.IsRuled ? $"; border: solid {Paint(Use.Rule)}; border-width: 0 1.5px; padding: 0 12px" : "")}} }
            .row { position: relative; white-space: pre-wrap; overflow-wrap: anywhere; line-break: strict; orphans: 2; widows: 2 }
            .part { position: relative; isolation: isolate }
            .part > i, .row > i { position: absolute; font-style: normal }
            .part > .slab { top: 0; right: 0; bottom: 0; z-index: -1 }
            .part > .bar { top: 0; bottom: 0; width: 2px; background: {{Paint(Use.Edge)}} }
            .keep, tr, figure { break-inside: avoid }
            h1, h2, h3, h4, h5, h6, .after { break-after: avoid }
            table { width: 100%; border-collapse: collapse; break-inside: auto }
            td, th { vertical-align: top; white-space: pre-wrap; overflow-wrap: anywhere; text-align: left }
            a { color: inherit; text-decoration: none }
            img, svg { display: block }
            </style></head><body><main>

            """);
        var rows = sheet.Rows;
        for (var at = 0; at < rows.Count; at++)
        {
            var last = at;
            while (last + 1 < rows.Count && !rows[last].Look.IsLast && rows[last + 1].Look is { IsFirst: false } next && next.Block == rows[at].Look.Block && next.Quote == rows[at].Look.Quote) last++;
            Part(at, last);
            at = last;
        }
        // 篇末空着的一行不用印。
        return html.Append("</main></body></html>\n").ToString();
    }

    // 一片

    /// <summary>底色连成一片的几行。</summary>
    private void Part(int first, int last)
    {
        var look = sheet.Rows[first].Look;
        if (look.Block is null)
        {
            Row(first);
            return;
        }
        // 短的一片不拆到两页上。
        html.Append($"<div class=\"part{(last - first < 12 ? " keep" : "")}\">");
        (Use?, double) slab = look.Block switch
        {
            Block.Code or Block.Credential or Block.Front => (Use.Sunk, look.Edge),
            Block.Callout callout => (CalloutLook.Of(callout.Kind).Ground, look.Edge - page.QuoteStep),
            Block.Quote when Slot.Quote == "box" => (Use.Sunk, look.Edge - page.QuoteStep),
            _ => (null, 0),
        };
        if (slab is ({ } use, var left)) html.Append($"<i class=\"slab\" style=\"left:{Px(left)};background:{Paint(use)};border-radius:{Px(page.Skin.RadiusLarge)}\"></i>");
        if (Slot.Quote == "rule" && look.Block is not Block.Callout)
        {
            for (var level = 0; level < look.Quote; level++) html.Append($"<i class=\"bar\" style=\"left:{Px(level * page.QuoteStep)}\"></i>");
        }
        if (look.Block is Block.Table) Table(first, last);
        else for (var at = first; at <= last; at++) Row(at);
        html.Append("</div>\n");
    }

    // 一行

    private void Row(int at)
    {
        var row = sheet.Rows[at];
        var look = row.Look;
        if (look.Kind is PaintKind.Gap or PaintKind.Blank || (at == sheet.Rows.Count - 1 && row.Length == 0))
        {
            // 标题下面空的一行跟着标题走，不能让标题一个人留在页底。
            var isAfter = at > 0 && sheet.Rows[at - 1].Look.Kind is PaintKind.Heading;
            html.Append($"<div class=\"row{(isAfter ? " after" : "")}\" style=\"height:{Px(look.Height + look.SpaceAbove + look.SpaceBelow)}{Ruled(look)}\"></div>\n");
            return;
        }
        if (look.Picture is { } picture)
        {
            Show(look, picture);
            return;
        }
        var tag = look.Kind is PaintKind.Heading heading ? $"h{Math.Clamp(heading.Level, 1, 6)}" : "div";
        var (top, bottom) = (look.SpaceAbove, look.SpaceBelow);
        var style = $"padding:{Px(top)} 0 {Px(bottom)} {Px(look.Indent)};min-height:{Px(top + look.Height + bottom)};line-height:{Px(look.Height)};{Style(look.Text)}";
        // 色带印不到纸边，就印成一块。
        if (look.IsBand) style = $"padding:24px 20px 20px;margin-bottom:{Px(look.Below)};line-height:{Px(look.Height)};background:{Paint(Use.Bar)};{Style(look.Text)}";
        if (look.IsCentered) style += ";text-align:center";
        html.Append($"<{tag} class=\"row\" style=\"{style}{Ruled(look)}\">");
        if (look.Bullet is { } bullet) Mark(look, bullet);
        switch (look)
        {
            case { Kind: PaintKind.Rule, IsFolded: true }:
                html.Append($"<i style=\"left:{Px(look.Indent)};right:0;top:{Px(Math.Round(top + look.Height / 2))};height:1px;background:{Paint(Use.Edge)}\"></i>");
                break;
            case { Block: Block.Credential, IsFolded: true }:
                html.Append($"<span style=\"color:{Paint(Use.Ink3)};letter-spacing:.2em\">••••••••</span>");
                break;
            case { Kind: PaintKind.Callout callout }:
                Head(look, CalloutLook.Of(callout.Kind));
                if (!look.IsFolded) Words(row, look);
                break;
            case { IsFolded: false }:
                Words(row, look);
                break;
        }
        html.Append($"</{tag}>\n");
    }

    /// <summary>稿纸上的横线，字站在线上。</summary>
    private string Ruled(LineLook look)
    {
        if (!page.IsRuled || look.Block is not null || look is { IsFolded: true, Kind: PaintKind.Rule }) return "";
        // 标题一行占两格的，中间那条不画。
        var tall = page.LineHeight * Math.Max(1, Math.Round(look.Height / page.LineHeight));
        var line = tall - Math.Round(page.LineHeight / 6);
        return $";background:linear-gradient(transparent {Px(line)},{Paint(Use.Rule)} {Px(line)},{Paint(Use.Rule)} {Px(line + 1)},transparent {Px(line + 1)}) left bottom / 100% {Px(tall)}";
    }

    private void Mark(LineLook look, Bullet bullet)
    {
        var middle = look.SpaceAbove + look.Baseline - PageStyle.Middle(Size);
        switch (bullet)
        {
            case Bullet.Dot dot:
                var (radius, isFull) = (Size * 0.14, dot.Level % 2 == 1);
                var fill = isFull ? $"background:{Paint(Use.Ink2)}" : $"border:1.2px solid {Paint(Use.Ink2)}";
                html.Append($"<i style=\"left:{Px(look.Indent - Size * 0.8 - radius)};top:{Px(middle - radius)};width:{Px(radius * 2)};height:{Px(radius * 2)};border-radius:50%;{fill}\"></i>");
                break;
            case Bullet.Number number:
                html.Append($"<i style=\"right:calc(100% - {Px(look.Indent - Size * 0.42)});top:{Px(look.SpaceAbove)};color:{Paint(Use.Ink2)};white-space:nowrap\">{Safe(number.Text)}</i>");
                break;
            case Bullet.Task task:
                var side = Math.Round(Size * 1.02);
                var place = $"left:{Px(look.Indent - Size * 0.5 - side)};top:{Px(Math.Round(middle - side / 2))};width:{Px(side)};height:{Px(side)};border-radius:{Px(Math.Min(page.Skin.Radius, 4))}";
                html.Append(task.IsDone
                    ? $"<i style=\"{place};background:{Paint(Use.Accent)}\"><svg viewBox=\"0 0 1 1\"><path d=\"M.26 .52L.43 .69L.76 .33\" fill=\"none\" stroke=\"{Paint(Use.OnAccent)}\" stroke-width=\".12\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/></svg></i>"
                    : $"<i style=\"{place};border:1.4px solid {Paint(Use.Edge)}\"></i>");
                break;
        }
    }

    private void Head(LineLook look, CalloutLook callout)
    {
        var side = Size * 1.15;
        var top = look.SpaceAbove + look.Baseline - PageStyle.Middle(Size) - side / 2;
        html.Append($"<i style=\"left:{Px(look.Edge + Size * 0.5 - side / 2)};top:{Px(top)};width:{Px(side)};height:{Px(side)}\"><svg viewBox=\"0 {-Glyph.Side} {Glyph.Side} {Glyph.Side}\"><path d=\"{Path(callout.Glyph.Shape)}\" fill=\"{Paint(callout.Ink)}\"/></svg></i>");
        // 没有自己写标题的，补上这一类的名字。
        if (look.IsFolded) html.Append($"<span style=\"font-family:{Face(page.Font(Voice.Ui))},sans-serif;color:{Paint(callout.Ink)}\">{Safe(callout.Name)}</span>");
    }

    private static string Path(Outline outline) => string.Concat(outline.Steps.Select(it => it.Kind switch
    {
        Outline.Kind.Move => $"M{N(it.One.X)} {N(it.One.Y)}",
        Outline.Kind.Line => $"L{N(it.One.X)} {N(it.One.Y)}",
        Outline.Kind.Quad => $"Q{N(it.One.X)} {N(it.One.Y)} {N(it.Two.X)} {N(it.Two.Y)}",
        Outline.Kind.Cubic => $"C{N(it.One.X)} {N(it.One.Y)} {N(it.Two.X)} {N(it.Two.Y)} {N(it.Three.X)} {N(it.Three.Y)}",
        _ => "Z",
    }));

    // 行里的字

    private void Words(Sheet.Row row, LineLook look)
    {
        var words = text.Substring(row.Start, row.Length).TrimEnd('\n');
        Words(words, look.Runs, look.Text, look, 0);
    }

    /// <summary>从 <paramref name="from"/> 起的几个字。样子、底色、着重号、链接各有各的头尾，在每个头尾处断开。</summary>
    private void Words(string words, Values<Dressed> runs, TextLook ground, LineLook look, int from)
    {
        var whole = new Span(from, from + words.Length);
        var cuts = new SortedSet<int> { 0, words.Length };
        void Cut(Span range)
        {
            foreach (var at in (int[])[range.Start - from, range.End - from]) if (at > 0 && at < words.Length) cuts.Add(at);
        }
        foreach (var run in runs) Cut(run.Range.Shifted(from));
        foreach (var wash in look.Washes) Cut(wash.Range);
        foreach (var dots in look.Dots) Cut(dots.Range);
        foreach (var lead in look.Leads) Cut(lead.Range);
        foreach (var (start, end) in cuts.Zip(cuts.Skip(1)))
        {
            var (own, at) = (ground, from + start);
            foreach (var run in runs) if (run.Range.Start <= start && start < run.Range.End) own = run.Look;
            if (own.IsHidden) continue;
            var style = new List<string> { Style(own, ground) };
            if (look.Dots.Any(it => it.Range.Start <= at && at < it.Range.End) && !own.IsLeaning) style.Add("text-emphasis:filled dot;-webkit-text-emphasis:filled dot;text-emphasis-position:under right;-webkit-text-emphasis-position:under right");
            foreach (var wash in look.Washes.Where(it => it.Range.Start <= at && at < it.Range.End))
            {
                var isCode = wash.Use == Use.Sunk;
                var (side, corner) = (Px(isCode ? PageStyle.WashPad(Size) : wash.Size * 0.08), Px(Math.Min(page.Skin.Radius, isCode ? 5 : 3)));
                var (isStart, isEnd) = (at == Math.Max(wash.Range.Start, whole.Start), from + end == Math.Min(wash.Range.End, whole.End));
                style.Add($"background:{Paint(isCode && IsOnSunk(look) ? Use.Line : wash.Use)};border-radius:{(isStart ? corner : "0")} {(isEnd ? corner : "0")} {(isEnd ? corner : "0")} {(isStart ? corner : "0")}");
                // 两头让出来的地方已经算在字距里了，底色往外伸，不再占地方。
                if (isStart) style.Add($"padding-left:{side};margin-left:-{side}");
                if (isCode) style.Add("padding-top:1px;padding-bottom:2px");
            }
            var goal = look.Leads.FirstOrDefault(it => it.Range.Start <= at && at < it.Range.End).Goal;
            if (goal is not null && Slot.Link == "underline") style.Add($"text-decoration:underline {Paint(page[Use.Link].Faded(0.45))} 1px;text-underline-offset:.18em");
            var css = string.Join(';', style.Where(it => it.Length > 0));
            var isWeb = goal is { IsExternal: true } && Uri.TryCreate(goal.Target, UriKind.Absolute, out var link) && link.Scheme is "http" or "https" or "mailto";
            var body = Safe(words[start..end]);
            if (css.Length == 0 && !isWeb) html.Append(body);
            else html.Append(isWeb ? $"<a href=\"{Safe(goal!.Target)}\" style=\"{css}\">{body}</a>" : $"<span style=\"{css}\">{body}</span>");
        }
    }

    /// <summary>底下已经垫着一层同样的颜色，再垫就看不出来了。</summary>
    private bool IsOnSunk(LineLook look) => look.Block switch
    {
        Block.Callout callout => CalloutLook.Of(callout.Kind).Ground == Use.Sunk,
        Block.Quote => Slot.Quote == "box",
        _ => look.Kind is PaintKind.TableHead && Slot.Table == "fill",
    };

    // 表格和图

    private void Table(int first, int last)
    {
        var (thin, thick, edge) = ($"1px solid {Paint(Use.Line)}", $"1.5px solid {Paint(Use.Ink)}", $"1.5px solid {Paint(Use.Edge)}");
        var grid = $"1px solid {Paint(Use.Rule)}";
        var frame = Slot.Table switch { "three" => $"border-top:{thick};border-bottom:{thick}", "grid" => $"border:{edge}", _ => "" };
        html.Append($"<table style=\"margin-left:{Px(sheet.Rows[first].Look.Edge)};width:calc(100% - {Px(sheet.Rows[first].Look.Edge)});{frame}\">");
        // 字少的几栏不许折行，不然浏览器会把地方都让给字多的，“三天”也断成两行。
        var cells = Enumerable.Range(first, last - first + 1).Select(it => sheet.Rows[it].Look.Cells).Where(it => it.Count > 0).ToList();
        if (cells.Count == 0) return;
        var count = cells.Max(it => it.Count);
        var isShort = Enumerable.Range(0, count).Select(column => cells.Max(it => column < it.Count ? Wide(it[column].Words) : 0) * Size + Size * 1.4 < page.Width / count).ToList();
        for (var at = first; at <= last; at++)
        {
            var row = sheet.Rows[at];
            var look = row.Look;
            if (look.Cells.Count == 0) continue;
            var isHead = look.Kind is PaintKind.TableHead;
            var line = Slot.Table switch
            {
                "three" => isHead ? $"border-bottom:.8px solid {Paint(Use.Ink)}" : "",
                "grid" => at == last ? "" : $"border-bottom:{grid}",
                "fill" => isHead ? $"background:{Paint(Use.Sunk)}" : at == last ? "" : $"border-bottom:{thin}",
                _ => $"border-bottom:{thin}",
            };
            html.Append(isHead ? "<thead>" : "").Append($"<tr style=\"{line}\">");
            for (var column = 0; column < look.Cells.Count; column++)
            {
                var cell = look.Cells[column];
                var (left, right) = (column == 0 ? page.TablePad : Size * 0.7, column == look.Cells.Count - 1 ? page.TablePad : Size * 0.7);
                var align = cell.Align switch { CellAlign.Center => ";text-align:center", CellAlign.End => ";text-align:right", _ => "" };
                var side = Slot.Table == "grid" && column > 0 ? $";border-left:{grid}" : "";
                html.Append($"<{(isHead ? "th" : "td")} style=\"padding:{Px(Size * 0.35)} {Px(right)} {Px(Size * 0.35)} {Px(left)};line-height:{Px(page.CellLine)};{Style(look.Text)}{align}{side}{(isShort[column] ? ";white-space:nowrap" : "")}\">");
                Words(cell.Words, cell.Runs, look.Text, look, cell.Range.Start);
                html.Append(isHead ? "</th>" : "</td>");
            }
            html.Append("</tr>").Append(isHead ? "</thead>" : "");
        }
        html.Append("</table>");
    }

    private void Show(LineLook look, Picture picture)
    {
        if (picture.Height <= 0 || sight(picture.Target) is not { } own) return;
        html.Append($"<figure style=\"width:{Px(picture.Width)};margin:0 0 {Px(look.Height)} {Px(look.Indent)}\">");
        if (own.Ink is { } ink)
        {
            html.Append($"<svg width=\"{N(picture.Width)}\" height=\"{N(picture.Height)}\" viewBox=\"0 {InkOutline.Number(ink.Top)} {InkOutline.Number(ink.Width)} {InkOutline.Number(ink.Height - ink.Top)}\">");
            foreach (var stroke in ink.Drawn) html.Append($"<path d=\"{InkOutline.Svg(stroke.Outline)}\" fill=\"{Paint(stroke.Pen.Use)}\"{(stroke.Pen == Pen.Marker ? " fill-opacity=\".55\"" : "")}/>");
            html.Append("</svg>");
        }
        else
        {
            var kind = own.Data switch { [0x89, ..] => "png", [(byte)'G', ..] => "gif", [(byte)'R', ..] => "webp", [(byte)'B', ..] => "bmp", _ => "jpeg" };
            html.Append($"<img alt=\"{Safe(picture.Label)}\" src=\"data:image/{kind};base64,{Convert.ToBase64String(own.Data)}\" style=\"width:{Px(picture.Width)};height:{Px(picture.Height)};border-radius:{Px(page.Skin.Radius)}\">");
            if (picture.Label.Length > 0) html.Append($"<figcaption style=\"font-family:{Face(page.Font(Voice.Ui))},sans-serif;font-size:{Px(Size * 0.82)};line-height:{Px(page.LineHeight)};color:{Paint(Use.Ink2)};text-align:center\">{Safe(picture.Label)}</figcaption>");
        }
        html.Append("</figure>\n");
    }
}
