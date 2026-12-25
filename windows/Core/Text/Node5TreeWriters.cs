using System.Globalization;
using System.Net;
using System.Text;
using Markio.Formulas;

namespace Markio.Text;

// MARK: - Windows CF_HTML 剪贴板字节偏移打包器（UTF-8 字节位置计算，严格对齐 §4.3 实测样例）

public static class CfHtmlFormatter
{
    public static string CreateHtmlFormat(string htmlFragment)
    {
        const int startHtml = 105;
        const string prefix = "<html>\r\n<body>\r\n<!--StartFragment-->";
        const string suffix = "<!--EndFragment-->\r\n</body>\r\n</html>";

        var prefixBytes = Encoding.UTF8.GetByteCount(prefix);
        var fragmentBytes = Encoding.UTF8.GetByteCount(htmlFragment);
        var suffixBytes = Encoding.UTF8.GetByteCount(suffix);

        var startFragment = startHtml + prefixBytes;
        var endFragment = startFragment + fragmentBytes;
        var endHtml = endFragment + suffixBytes;

        return string.Create(CultureInfo.InvariantCulture,
            $"Version:0.9\r\nStartHTML:{startHtml:D10}\r\nEndHTML:{endHtml:D10}\r\nStartFragment:{startFragment:D10}\r\nEndFragment:{endFragment:D10}\r\n{prefix}{htmlFragment}{suffix}");
    }
}

// MARK: - 数学字母表还原（将 U+1D400..U+1D7FF 数学变体字符还原为基础字形以便矢量与 OMML 绘制）

internal static class MathGlyphNormalizer
{
    public readonly record struct NormalizedScalar(int Base, bool IsItalic, bool IsBold);

    public static List<NormalizedScalar> Normalize(string text)
    {
        var list = new List<NormalizedScalar>(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            list.Add(NormalizeCodePoint(rune.Value));
        }
        return list;
    }

    public static string PlainString(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var item in Normalize(text))
        {
            sb.Append(char.ConvertFromUtf32(item.Base));
        }
        return sb.ToString();
    }

    public static NormalizedScalar NormalizeCodePoint(int v) => v switch
    {
        >= 0x1D400 and <= 0x1D419 => new(0x41 + (v - 0x1D400), false, true),
        >= 0x1D41A and <= 0x1D433 => new(0x61 + (v - 0x1D41A), false, true),
        >= 0x1D434 and <= 0x1D44D => new(0x41 + (v - 0x1D434), true, false),
        >= 0x1D44E and <= 0x1D467 => new(0x61 + (v - 0x1D44E), true, false),
        0x210E => new('h', true, false),
        >= 0x1D468 and <= 0x1D481 => new(0x41 + (v - 0x1D468), true, true),
        >= 0x1D482 and <= 0x1D49B => new(0x61 + (v - 0x1D482), true, true),
        >= 0x1D7CE and <= 0x1D7D7 => new(0x30 + (v - 0x1D7CE), false, true),
        >= 0x1D7D8 and <= 0x1D7E1 => new(0x30 + (v - 0x1D7D8), false, false),
        >= 0x1D7E2 and <= 0x1D7EB => new(0x30 + (v - 0x1D7E2), false, false),
        >= 0x1D7EC and <= 0x1D7F5 => new(0x30 + (v - 0x1D7EC), false, true),
        >= 0x1D7F6 and <= 0x1D7FF => new(0x30 + (v - 0x1D7F6), false, false),
        >= 0x1D6E2 and <= 0x1D6FA => new(0x0391 + (v - 0x1D6E2), true, false),
        >= 0x1D6FC and <= 0x1D714 => new(0x03B1 + (v - 0x1D6FC), true, false),
        0x2212 => new('-', false, false),
        _ => new(v, false, false),
    };
}

// MARK: - 公众号自包含矢量 `<path>` 公式 SVG 写出器（无 `<text>`/`<defs>`/`<use>`/`class`/`id`/`<style>`）

public static class FormulaSvgWriter
{
    private readonly record struct Box(double Width, double Ascent, double Descent, List<string> Paths)
    {
        public double Height => Ascent + Descent;
    }

    public static string Render(string source, bool isDisplay)
    {
        var trimmed = source.Trim();
        if (trimmed.Length == 0) return "";
        Box box;
        if (Formula.Of(trimmed) is { } formula)
        {
            var rootBox = Layout(formula.Root, 1.0);
            if (!string.IsNullOrEmpty(formula.Tag))
            {
                var tagBox = LayoutText($"({formula.Tag})", 0.9, italic: false);
                const double gap = 60.0;
                var shifted = Shift(tagBox, rootBox.Width + gap, 0.0);
                var mergedPaths = new List<string>(rootBox.Paths.Count + shifted.Paths.Count);
                mergedPaths.AddRange(rootBox.Paths);
                mergedPaths.AddRange(shifted.Paths);
                rootBox = new Box(
                    rootBox.Width + gap + tagBox.Width,
                    Math.Max(rootBox.Ascent, tagBox.Ascent),
                    Math.Max(rootBox.Descent, tagBox.Descent),
                    mergedPaths);
            }
            box = rootBox;
        }
        else
        {
            box = LayoutText(trimmed, 1.0, italic: false);
        }

        const double padX = 12.0;
        const double padY = 10.0;
        var totalW = Math.Max(40.0, box.Width + padX * 2);
        var totalH = Math.Max(60.0, box.Height + padY * 2);
        var minY = -(box.Ascent + padY);
        var exW = Fmt(totalW / 52.0);
        var exH = Fmt(totalH / 52.0);
        var vAlign = Fmt(-(box.Descent + padY) / 52.0);
        var shiftedPaths = string.Concat(box.Paths.Select(p => TranslatePath(p, padX, 0.0)));
        var svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 {Fmt(minY)} {Fmt(totalW)} {Fmt(totalH)}\" style=\"width:{exW}ex;height:{exH}ex;vertical-align:{vAlign}ex;\"><g fill=\"none\" stroke=\"currentColor\" stroke-width=\"6.5\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{shiftedPaths}</g></svg>";
        return isDisplay
            ? $"<section style=\"text-align:center;overflow-x:auto;margin:16px 0;\" data-ignore-width>{svg}</section>"
            : $"<span style=\"display:inline-block;vertical-align:middle;margin:0 2px;\">{svg}</span>";
    }

    private static string Fmt(double v)
    {
        var r = Math.Round(v * 100.0) / 100.0;
        return r == Math.Floor(r)
            ? ((int)r).ToString(CultureInfo.InvariantCulture)
            : r.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static Box Shift(Box box, double dx, double dy) =>
        dx == 0.0 && dy == 0.0 ? box : box with { Paths = [.. box.Paths.Select(p => TranslatePath(p, dx, dy))] };

    private static string TranslatePath(string elem, double dx, double dy) =>
        dx == 0.0 && dy == 0.0 ? elem : $"<g transform=\"translate({Fmt(dx)},{Fmt(dy)})\">{elem}</g>";

    private static Box Layout(MathNode node, double scale)
    {
        switch (node)
        {
            case MathNode.Row it:
            {
                if (it.Nodes.Count == 0) return new Box(0, 40 * scale, 10 * scale, []);
                var x = 0.0;
                var asc = 36.0 * scale;
                var desc = 10.0 * scale;
                var paths = new List<string>();
                for (var idx = 0; idx < it.Nodes.Count; idx++)
                {
                    if (idx > 0) x += 10.0 * scale;
                    var sub = Shift(Layout(it.Nodes[idx], scale), x, 0.0);
                    x += sub.Width;
                    asc = Math.Max(asc, sub.Ascent);
                    desc = Math.Max(desc, sub.Descent);
                    paths.AddRange(sub.Paths);
                }
                return new Box(x, asc, desc, paths);
            }
            case MathNode.Sign it: return LayoutMathRuns(it.Text, scale, defaultItalic: false);
            case MathNode.Name it: return LayoutText(it.Text, scale, italic: false);
            case MathNode.Words it: return LayoutText(it.Text, scale, italic: it.Voice == MathVoice.Italic);
            case MathNode.Space it: return new Box(Math.Max(0, it.Width * 52.0 * scale), 20 * scale, 0, []);
            case MathNode.Fraction it:
            {
                var childScale = Math.Max(0.55, scale * 0.82);
                var topBox = Layout(it.Top, childScale);
                var botBox = Layout(it.Bottom, childScale);
                var w = Math.Max(topBox.Width, botBox.Width) + 24.0 * scale;
                var axisY = -26.0 * scale;
                var topShiftY = axisY - 18.0 * scale - topBox.Descent;
                var botShiftY = axisY + 18.0 * scale + botBox.Ascent;
                var tPlaced = Shift(topBox, (w - topBox.Width) / 2.0, topShiftY);
                var bPlaced = Shift(botBox, (w - botBox.Width) / 2.0, botShiftY);
                var paths = new List<string>(tPlaced.Paths.Count + bPlaced.Paths.Count + 1);
                paths.AddRange(tPlaced.Paths);
                paths.AddRange(bPlaced.Paths);
                if (it.HasLine) paths.Add($"<path d=\"M 4 {Fmt(axisY)} L {Fmt(w - 4)} {Fmt(axisY)}\"/>");
                var asc = Math.Max(48.0 * scale, -(topShiftY - topBox.Ascent));
                var desc = Math.Max(20.0 * scale, botShiftY + botBox.Descent);
                return new Box(w, asc, desc, paths);
            }
            case MathNode.Root it:
            {
                var inner = Layout(it.Inside, scale);
                var radW = 36.0 * scale;
                var padTop = 14.0 * scale;
                var topY = -(inner.Ascent + padTop);
                var botY = inner.Descent + 4.0 * scale;
                var midY = (topY + botY) * 0.45;
                var totalW = radW + inner.Width + 10.0 * scale;
                var placed = Shift(inner, radW + 4.0 * scale, 0.0);
                var radPath = $"<path d=\"M 2 {Fmt(midY)} L {Fmt(radW * 0.35)} {Fmt(midY - 6 * scale)} L {Fmt(radW * 0.68)} {Fmt(botY)} L {Fmt(radW)} {Fmt(topY)} L {Fmt(totalW)} {Fmt(topY)}\"/>";
                var paths = new List<string> { radPath };
                paths.AddRange(placed.Paths);
                if (it.Index is { } index)
                {
                    var idxBox = Layout(index, Math.Max(0.45, scale * 0.6));
                    var idxPlaced = Shift(idxBox, 2.0, midY - 12.0 * scale);
                    paths.AddRange(idxPlaced.Paths);
                }
                return new Box(totalW, -topY + 4.0 * scale, botY + 2.0 * scale, paths);
            }
            case MathNode.Scripts it:
            {
                var bBox = Layout(it.Base, scale);
                var sScale = Math.Max(0.5, scale * 0.68);
                if (it.IsLimits)
                {
                    var w = bBox.Width;
                    var aboveBox = it.Above is { } ab ? Layout(ab, sScale) : (Box?)null;
                    var belowBox = it.Below is { } bl ? Layout(bl, sScale) : (Box?)null;
                    if (aboveBox is { } a0) w = Math.Max(w, a0.Width);
                    if (belowBox is { } b0) w = Math.Max(w, b0.Width);
                    var bPlaced = Shift(bBox, (w - bBox.Width) / 2.0, 0.0);
                    var paths = new List<string>(bPlaced.Paths);
                    var asc = bBox.Ascent;
                    var desc = bBox.Descent;
                    if (aboveBox is { } aBox)
                    {
                        var ay = -(bBox.Ascent + 10.0 * scale + aBox.Descent);
                        paths.AddRange(Shift(aBox, (w - aBox.Width) / 2.0, ay).Paths);
                        asc = -(ay - aBox.Ascent);
                    }
                    if (belowBox is { } blBox)
                    {
                        var by = bBox.Descent + 12.0 * scale + blBox.Ascent;
                        paths.AddRange(Shift(blBox, (w - blBox.Width) / 2.0, by).Paths);
                        desc = by + blBox.Descent;
                    }
                    return new Box(w, asc, desc, paths);
                }
                else
                {
                    var paths = new List<string>(bBox.Paths);
                    var scriptW = 0.0;
                    var asc = bBox.Ascent;
                    var desc = bBox.Descent;
                    var sx = bBox.Width + 4.0 * scale;
                    if (it.Above is { } ab)
                    {
                        var aBox = Layout(ab, sScale);
                        var ay = -Math.Max(28.0 * scale, bBox.Ascent * 0.55);
                        paths.AddRange(Shift(aBox, sx, ay).Paths);
                        scriptW = Math.Max(scriptW, aBox.Width);
                        asc = Math.Max(asc, -ay + aBox.Ascent);
                    }
                    if (it.Below is { } bl)
                    {
                        var blBox = Layout(bl, sScale);
                        var by = Math.Max(16.0 * scale, bBox.Descent * 0.6 + 14.0 * scale);
                        paths.AddRange(Shift(blBox, sx, by).Paths);
                        scriptW = Math.Max(scriptW, blBox.Width);
                        desc = Math.Max(desc, by + blBox.Descent);
                    }
                    return new Box(sx + scriptW + 2.0 * scale, asc, desc, paths);
                }
            }
            case MathNode.Fenced it:
            {
                var partBoxes = it.Parts.Select(p => Layout(p, scale)).ToList();
                var innerAsc = Math.Max(46.0 * scale, partBoxes.Count == 0 ? 46.0 * scale : partBoxes.Max(b => b.Ascent));
                var innerDesc = Math.Max(16.0 * scale, partBoxes.Count == 0 ? 16.0 * scale : partBoxes.Max(b => b.Descent));
                var x = 0.0;
                var paths = new List<string>();
                if (it.Left.Length > 0 && it.Left != ".")
                {
                    var lb = DrawDelimiter(it.Left, innerAsc, innerDesc, scale);
                    paths.AddRange(Shift(lb, x, 0.0).Paths);
                    x += lb.Width + 6.0 * scale;
                }
                for (var i = 0; i < partBoxes.Count; i++)
                {
                    if (i > 0 && i - 1 < it.Middles.Count)
                    {
                        var mb = DrawDelimiter(it.Middles[i - 1], innerAsc, innerDesc, scale);
                        paths.AddRange(Shift(mb, x, 0.0).Paths);
                        x += mb.Width + 6.0 * scale;
                    }
                    paths.AddRange(Shift(partBoxes[i], x, 0.0).Paths);
                    x += partBoxes[i].Width + 6.0 * scale;
                }
                if (it.Right.Length > 0 && it.Right != ".")
                {
                    var rb = DrawDelimiter(it.Right, innerAsc, innerDesc, scale);
                    paths.AddRange(Shift(rb, x, 0.0).Paths);
                    x += rb.Width;
                }
                return new Box(x, innerAsc + 4.0 * scale, innerDesc + 4.0 * scale, paths);
            }
            case MathNode.Sized it:
                return DrawDelimiter(it.Text, 44.0 * scale * Math.Max(1.0, it.Height * 0.8), 18.0 * scale * Math.Max(1.0, it.Height * 0.8), scale);
            case MathNode.Accent it:
            {
                var bBox = Layout(it.Base, scale);
                var paths = new List<string>(bBox.Paths);
                if (it.IsBelow)
                {
                    var y = bBox.Descent + 10.0 * scale;
                    paths.Add($"<path d=\"M 2 {Fmt(y)} L {Fmt(Math.Max(12.0, bBox.Width - 2))} {Fmt(y)}\"/>");
                    return new Box(bBox.Width, bBox.Ascent, y + 6.0 * scale, paths);
                }
                var topY = -(bBox.Ascent + 10.0 * scale);
                if (it.Mark is "^" or "\u0302")
                {
                    var mid = bBox.Width / 2.0;
                    paths.Add($"<path d=\"M 4 {Fmt(topY + 6 * scale)} L {Fmt(mid)} {Fmt(topY - 4 * scale)} L {Fmt(Math.Max(10, bBox.Width - 4))} {Fmt(topY + 6 * scale)}\"/>");
                }
                else
                {
                    paths.Add($"<path d=\"M 2 {Fmt(topY)} L {Fmt(Math.Max(12.0, bBox.Width - 2))} {Fmt(topY)}\"/>");
                }
                return new Box(bBox.Width, -topY + 8.0 * scale, bBox.Descent, paths);
            }
            case MathNode.Arrow it:
            {
                var ab = Layout(it.Above, Math.Max(0.5, scale * 0.72));
                var bl = it.Below is { } below ? Layout(below, Math.Max(0.5, scale * 0.72)) : (Box?)null;
                var w = Math.Max(64.0 * scale, Math.Max(ab.Width, bl?.Width ?? 0.0) + 20.0 * scale);
                var y = -22.0 * scale;
                var paths = new List<string>
                {
                    $"<path d=\"M 4 {Fmt(y)} L {Fmt(w - 4)} {Fmt(y)} M {Fmt(w - 16 * scale)} {Fmt(y - 10 * scale)} L {Fmt(w - 4)} {Fmt(y)} L {Fmt(w - 16 * scale)} {Fmt(y + 10 * scale)}\"/>",
                };
                var ay = y - 12.0 * scale - ab.Descent;
                paths.AddRange(Shift(ab, (w - ab.Width) / 2.0, ay).Paths);
                var desc = 12.0 * scale;
                if (bl is { } blBox)
                {
                    var by = y + 14.0 * scale + blBox.Ascent;
                    paths.AddRange(Shift(blBox, (w - blBox.Width) / 2.0, by).Paths);
                    desc = Math.Max(desc, by + blBox.Descent);
                }
                return new Box(w, -(ay - ab.Ascent), desc, paths);
            }
            case MathNode.Grid it:
            {
                if (it.Rows.Count == 0) return new Box(20, 30, 10, []);
                var colCount = it.Rows.Max(r => r.Count);
                var cellBoxes = it.Rows.Select(r => r.Select(c => Layout(c, scale * 0.92)).ToList()).ToList();
                var colWidths = new double[colCount];
                var rowAsc = new double[it.Rows.Count];
                var rowDesc = new double[it.Rows.Count];
                for (var r = 0; r < it.Rows.Count; r++)
                {
                    rowAsc[r] = 36.0 * scale;
                    rowDesc[r] = 12.0 * scale;
                    for (var c = 0; c < cellBoxes[r].Count; c++)
                    {
                        var cb = cellBoxes[r][c];
                        colWidths[c] = Math.Max(colWidths[c], cb.Width);
                        rowAsc[r] = Math.Max(rowAsc[r], cb.Ascent);
                        rowDesc[r] = Math.Max(rowDesc[r], cb.Descent);
                    }
                }
                var colGap = 28.0 * scale;
                var rowGap = 20.0 * scale;
                var totalH = rowAsc.Sum() + rowDesc.Sum() + Math.Max(0, it.Rows.Count - 1) * rowGap;
                var curY = -totalH / 2.0;
                var paths = new List<string>();
                for (var r = 0; r < it.Rows.Count; r++)
                {
                    var baselineY = curY + rowAsc[r];
                    var curX = 0.0;
                    for (var c = 0; c < cellBoxes[r].Count; c++)
                    {
                        var cb = cellBoxes[r][c];
                        paths.AddRange(Shift(cb, curX + (colWidths[c] - cb.Width) / 2.0, baselineY).Paths);
                        curX += colWidths[c] + colGap;
                    }
                    curY += rowAsc[r] + rowDesc[r] + rowGap;
                }
                var totalW = colWidths.Sum() + Math.Max(0, colCount - 1) * colGap;
                return new Box(totalW, totalH / 2.0 + 18.0 * scale, totalH / 2.0 - 10.0 * scale, paths);
            }
            case MathNode.Styled it:
            {
                var nextScale = it.Style switch
                {
                    MathStyle.Display or MathStyle.Text => scale,
                    MathStyle.Script => scale * 0.72,
                    MathStyle.Tiny => scale * 0.55,
                    _ => scale,
                };
                return Layout(it.Inside, nextScale);
            }
            case MathNode.Roled it: return Layout(it.Inside, scale);
            case MathNode.Phantom it:
            {
                var inner = Layout(it.Inside, scale);
                return new Box(inner.Width, inner.Ascent, inner.Descent, []);
            }
            case MathNode.Boxed it:
            {
                var inner = Layout(it.Inside, scale);
                var pad = 12.0 * scale;
                var w = inner.Width + pad * 2;
                var top = -(inner.Ascent + pad);
                var h = inner.Height + pad * 2;
                var rect = $"<path d=\"M 0 {Fmt(top)} L {Fmt(w)} {Fmt(top)} L {Fmt(w)} {Fmt(top + h)} L 0 {Fmt(top + h)} Z\"/>";
                var paths = new List<string> { rect };
                paths.AddRange(Shift(inner, pad, 0.0).Paths);
                return new Box(w, -top, inner.Descent + pad, paths);
            }
            case MathNode.Cancelled it:
            {
                var inner = Layout(it.Inside, scale);
                var strike = $"<path d=\"M 0 {Fmt(inner.Descent)} L {Fmt(inner.Width)} {Fmt(-inner.Ascent)}\"/>";
                var paths = new List<string>(inner.Paths) { strike };
                return new Box(inner.Width, inner.Ascent, inner.Descent, paths);
            }
            default:
                return new Box(0, 36 * scale, 10 * scale, []);
        }
    }

    private static Box DrawDelimiter(string text, double ascent, double descent, double scale)
    {
        var top = -ascent;
        var bot = descent;
        var mid = (top + bot) / 2.0;
        var w = 22.0 * scale;
        var d = text switch
        {
            "(" => $"M {Fmt(w * 0.8)} {Fmt(top)} Q {Fmt(w * 0.1)} {Fmt(mid)} {Fmt(w * 0.8)} {Fmt(bot)}",
            ")" => $"M {Fmt(w * 0.2)} {Fmt(top)} Q {Fmt(w * 0.9)} {Fmt(mid)} {Fmt(w * 0.2)} {Fmt(bot)}",
            "[" => $"M {Fmt(w * 0.8)} {Fmt(top)} L {Fmt(w * 0.25)} {Fmt(top)} L {Fmt(w * 0.25)} {Fmt(bot)} L {Fmt(w * 0.8)} {Fmt(bot)}",
            "]" => $"M {Fmt(w * 0.2)} {Fmt(top)} L {Fmt(w * 0.75)} {Fmt(top)} L {Fmt(w * 0.75)} {Fmt(bot)} L {Fmt(w * 0.2)} {Fmt(bot)}",
            "{" => $"M {Fmt(w * 0.8)} {Fmt(top)} Q {Fmt(w * 0.35)} {Fmt(top)} {Fmt(w * 0.35)} {Fmt(mid - 8 * scale)} L {Fmt(w * 0.15)} {Fmt(mid)} L {Fmt(w * 0.35)} {Fmt(mid + 8 * scale)} Q {Fmt(w * 0.35)} {Fmt(bot)} {Fmt(w * 0.8)} {Fmt(bot)}",
            "}" => $"M {Fmt(w * 0.2)} {Fmt(top)} Q {Fmt(w * 0.65)} {Fmt(top)} {Fmt(w * 0.65)} {Fmt(mid - 8 * scale)} L {Fmt(w * 0.85)} {Fmt(mid)} L {Fmt(w * 0.65)} {Fmt(mid + 8 * scale)} Q {Fmt(w * 0.65)} {Fmt(bot)} {Fmt(w * 0.2)} {Fmt(bot)}",
            "|" => $"M {Fmt(w * 0.5)} {Fmt(top)} L {Fmt(w * 0.5)} {Fmt(bot)}",
            "‖" => $"M {Fmt(w * 0.32)} {Fmt(top)} L {Fmt(w * 0.32)} {Fmt(bot)} M {Fmt(w * 0.68)} {Fmt(top)} L {Fmt(w * 0.68)} {Fmt(bot)}",
            _ => $"M {Fmt(w * 0.5)} {Fmt(top)} L {Fmt(w * 0.5)} {Fmt(bot)}",
        };
        return new Box(w, ascent, descent, [$"<path d=\"{d}\"/>"]);
    }

    private static Box LayoutMathRuns(string raw, double scale, bool defaultItalic)
    {
        var items = MathGlyphNormalizer.Normalize(raw);
        var x = 0.0;
        var asc = 46.0 * scale;
        var desc = 12.0 * scale;
        var paths = new List<string>();
        foreach (var item in items)
        {
            var g = DrawScalar(item.Base, scale, item.IsItalic || defaultItalic);
            paths.AddRange(Shift(g, x, 0.0).Paths);
            x += g.Width + 6.0 * scale;
            asc = Math.Max(asc, g.Ascent);
            desc = Math.Max(desc, g.Descent);
        }
        return new Box(Math.Max(0.0, x - 4.0 * scale), asc, desc, paths);
    }

    private static Box LayoutText(string raw, double scale, bool italic) => LayoutMathRuns(raw, scale, italic);

    private static Box DrawScalar(int code, double s, bool italic)
    {
        if (code == 0x20 || code == 0xA0) return new Box(22.0 * s, 40.0 * s, 10.0 * s, []);
        var (w, d, asc, desc) = GlyphData(code);
        string pathElem;
        if (italic)
        {
            var skew = Fmt(-10.0);
            var scaleStr = Fmt(s);
            pathElem = s == 1.0
                ? $"<g transform=\"skewX({skew})\"><path d=\"{d}\"/></g>"
                : $"<g transform=\"scale({scaleStr}) skewX({skew})\"><path d=\"{d}\"/></g>";
        }
        else
        {
            pathElem = s == 1.0
                ? $"<path d=\"{d}\"/>"
                : $"<g transform=\"scale({Fmt(s)})\"><path d=\"{d}\"/></g>";
        }
        return new Box(w * s, asc * s, desc * s, [pathElem]);
    }

    private static (double Width, string Path, double Ascent, double Descent) GlyphData(int cp) => cp switch
    {
        0x30 => (38, "M 19 -54 C 7 -54 3 -40 3 -27 C 3 -14 7 0 19 0 C 31 0 35 -14 35 -27 C 35 -40 31 -54 19 -54 Z", 56, 8),
        0x31 => (32, "M 8 -44 L 18 -54 L 18 0 M 8 0 L 28 0", 56, 8),
        0x32 => (38, "M 5 -42 C 7 -51 14 -54 20 -54 C 28 -54 33 -48 33 -40 C 33 -31 24 -23 4 0 L 34 0", 56, 8),
        0x33 => (38, "M 6 -46 C 9 -52 15 -54 21 -54 C 28 -54 33 -49 33 -42 C 33 -35 27 -30 17 -29 C 28 -28 34 -22 34 -14 C 34 -5 28 0 19 0 C 12 0 6 -3 4 -9", 56, 8),
        0x34 => (40, "M 26 0 L 26 -54 L 3 -16 L 36 -16", 56, 8),
        0x35 => (38, "M 32 -54 L 8 -54 L 6 -30 C 10 -33 15 -35 21 -35 C 29 -35 34 -28 34 -18 C 34 -7 28 0 18 0 C 11 0 6 -3 4 -9", 56, 8),
        0x36 => (38, "M 31 -49 C 28 -53 23 -54 19 -54 C 8 -54 4 -40 4 -24 C 4 -8 10 0 20 0 C 29 0 34 -7 34 -17 C 34 -27 28 -33 20 -33 C 12 -33 6 -28 4 -21", 56, 8),
        0x37 => (38, "M 4 -54 L 34 -54 L 14 0", 56, 8),
        0x38 => (38, "M 19 -29 C 11 -32 6 -36 6 -43 C 6 -50 12 -54 19 -54 C 26 -54 32 -50 32 -43 C 32 -36 27 -32 19 -29 Z M 19 -29 C 9 -25 4 -20 4 -12 C 4 -4 10 0 19 0 C 28 0 34 -4 34 -12 C 34 -20 29 -25 19 -29 Z", 56, 8),
        0x39 => (38, "M 7 -5 C 10 -1 15 0 19 0 C 30 0 34 -14 34 -30 C 34 -46 28 -54 18 -54 C 9 -54 4 -47 4 -37 C 4 -27 10 -21 18 -21 C 26 -21 32 -26 34 -33", 56, 8),
        0x41 => (42, "M 3 0 L 21 -54 L 39 0 M 9 -18 L 33 -18", 56, 8),
        0x42 => (40, "M 6 0 L 6 -54 L 24 -54 C 31 -54 35 -49 35 -41 C 35 -34 30 -29 23 -28 C 32 -27 37 -21 37 -13 C 37 -4 31 0 23 0 Z M 6 -28 L 23 -28", 56, 8),
        0x43 => (40, "M 36 -42 C 33 -50 27 -54 20 -54 C 9 -54 3 -43 3 -27 C 3 -11 9 0 20 0 C 27 0 33 -4 36 -12", 56, 8),
        0x44 => (42, "M 6 0 L 6 -54 L 21 -54 C 33 -54 39 -43 39 -27 C 39 -11 33 0 21 0 Z", 56, 8),
        0x45 => (38, "M 34 -54 L 6 -54 L 6 0 L 34 0 M 6 -28 L 28 -28", 56, 8),
        0x46 => (36, "M 33 -54 L 6 -54 L 6 0 M 6 -28 L 27 -28", 56, 8),
        0x47 => (42, "M 37 -42 C 34 -50 28 -54 20 -54 C 9 -54 3 -43 3 -27 C 3 -11 9 0 20 0 C 30 0 37 -7 37 -19 L 37 -25 L 22 -25", 56, 8),
        0x48 => (42, "M 6 -54 L 6 0 M 36 -54 L 36 0 M 6 -28 L 36 -28", 56, 8),
        0x49 => (24, "M 6 -54 L 18 -54 M 12 -54 L 12 0 M 6 0 L 18 0", 56, 8),
        0x4A => (34, "M 27 -54 L 27 -14 C 27 -5 22 0 14 0 C 8 0 4 -4 3 -11", 56, 8),
        0x4B => (40, "M 6 -54 L 6 0 M 35 -54 L 6 -24 M 16 -34 L 36 0", 56, 8),
        0x4C => (36, "M 6 -54 L 6 0 L 33 0", 56, 8),
        0x4D => (48, "M 5 0 L 5 -54 L 24 -12 L 43 -54 L 43 0", 56, 8),
        0x4E => (42, "M 6 0 L 6 -54 L 36 0 L 36 -54", 56, 8),
        0x4F => (42, "M 21 -54 C 9 -54 3 -43 3 -27 C 3 -11 9 0 21 0 C 33 0 39 -11 39 -27 C 39 -43 33 -54 21 -54 Z", 56, 8),
        0x50 => (38, "M 6 0 L 6 -54 L 23 -54 C 31 -54 36 -48 36 -39 C 36 -30 31 -24 23 -24 L 6 -24", 56, 8),
        0x51 => (44, "M 21 -54 C 9 -54 3 -43 3 -27 C 3 -11 9 0 21 0 C 33 0 39 -11 39 -27 C 39 -43 33 -54 21 -54 Z M 26 -10 L 40 6", 56, 10),
        0x52 => (40, "M 6 0 L 6 -54 L 23 -54 C 31 -54 36 -48 36 -39 C 36 -30 31 -25 23 -25 L 6 -25 M 22 -25 L 36 0", 56, 8),
        0x53 => (38, "M 34 -44 C 31 -51 25 -54 19 -54 C 11 -54 5 -49 5 -41 C 5 -33 12 -30 21 -27 C 30 -24 35 -20 35 -12 C 35 -4 28 0 19 0 C 11 0 5 -4 3 -11", 56, 8),
        0x54 => (38, "M 3 -54 L 35 -54 M 19 -54 L 19 0", 56, 8),
        0x55 => (42, "M 6 -54 L 6 -18 C 6 -6 12 0 21 0 C 30 0 36 -6 36 -18 L 36 -54", 56, 8),
        0x56 => (40, "M 3 -54 L 20 0 L 37 -54", 56, 8),
        0x57 => (50, "M 3 -54 L 14 0 L 25 -38 L 36 0 L 47 -54", 56, 8),
        0x58 => (40, "M 4 -54 L 36 0 M 36 -54 L 4 0", 56, 8),
        0x59 => (38, "M 3 -54 L 19 -26 L 35 -54 M 19 -26 L 19 0", 56, 8),
        0x5A => (38, "M 4 -54 L 34 -54 L 4 0 L 34 0", 56, 8),
        0x61 => (34, "M 29 0 L 29 -24 C 29 -32 24 -36 16 -36 C 11 -36 7 -34 5 -30 M 29 -19 C 22 -19 5 -18 5 -9 C 5 -3 10 0 16 0 C 22 0 27 -3 29 -8", 44, 8),
        0x62 => (34, "M 6 -54 L 6 0 M 6 -27 C 9 -33 14 -36 19 -36 C 27 -36 31 -29 31 -18 C 31 -7 27 0 19 0 C 14 0 9 -3 6 -9", 56, 8),
        0x63 => (32, "M 28 -28 C 26 -33 21 -36 16 -36 C 8 -36 4 -29 4 -18 C 4 -7 8 0 16 0 C 21 0 26 -3 28 -8", 44, 8),
        0x64 => (34, "M 28 -54 L 28 0 M 28 -27 C 25 -33 20 -36 15 -36 C 7 -36 3 -29 3 -18 C 3 -7 7 0 15 0 C 20 0 25 -3 28 -9", 56, 8),
        0x65 => (34, "M 4 -18 L 30 -18 C 30 -29 25 -36 17 -36 C 9 -36 4 -29 4 -18 C 4 -7 9 0 18 0 C 23 0 27 -2 30 -7", 44, 8),
        0x66 => (24, "M 21 -52 C 16 -54 11 -51 11 -43 L 11 0 M 4 -35 L 20 -35", 56, 8),
        0x67 => (34, "M 28 -36 L 28 4 C 28 13 23 17 15 17 C 10 17 6 15 4 11 M 28 -27 C 25 -33 20 -36 15 -36 C 7 -36 3 -29 3 -18 C 3 -7 7 0 15 0 C 20 0 25 -3 28 -9", 44, 20),
        0x68 => (34, "M 6 -54 L 6 0 M 6 -26 C 9 -32 15 -36 21 -36 C 27 -36 30 -31 30 -23 L 30 0", 56, 8),
        0x69 => (18, "M 9 -50 L 9 -48 M 9 -35 L 9 0", 54, 8),
        0x6A => (20, "M 12 -50 L 12 -48 M 12 -35 L 12 8 C 12 14 9 17 4 17", 54, 20),
        0x6B => (32, "M 6 -54 L 6 0 M 28 -36 L 6 -16 M 14 -23 L 29 0", 56, 8),
        0x6C => (18, "M 9 -54 L 9 0", 56, 8),
        0x6D => (46, "M 5 -36 L 5 0 M 5 -26 C 8 -32 13 -36 18 -36 C 23 -36 26 -32 26 -25 L 26 0 M 26 -26 C 29 -32 34 -36 39 -36 C 44 -36 46 -31 46 -23 L 46 0", 44, 8),
        0x6E => (34, "M 6 -36 L 6 0 M 6 -26 C 9 -32 15 -36 21 -36 C 27 -36 30 -31 30 -23 L 30 0", 44, 8),
        0x6F => (34, "M 17 -36 C 8 -36 3 -29 3 -18 C 3 -7 8 0 17 0 C 26 0 31 -7 31 -18 C 31 -29 26 -36 17 -36 Z", 44, 8),
        0x70 => (34, "M 6 -36 L 6 17 M 6 -27 C 9 -33 14 -36 19 -36 C 27 -36 31 -29 31 -18 C 31 -7 27 0 19 0 C 14 0 9 -3 6 -9", 44, 20),
        0x71 => (34, "M 28 -36 L 28 17 M 28 -27 C 25 -33 20 -36 15 -36 C 7 -36 3 -29 3 -18 C 3 -7 7 0 15 0 C 20 0 25 -3 28 -9", 44, 20),
        0x72 => (24, "M 6 -36 L 6 0 M 6 -23 C 9 -31 14 -36 21 -35", 44, 8),
        0x73 => (30, "M 26 -29 C 24 -34 19 -36 15 -36 C 9 -36 4 -33 4 -27 C 4 -21 10 -19 17 -17 C 23 -15 27 -13 27 -8 C 27 -2 22 0 15 0 C 9 0 5 -2 3 -7", 44, 8),
        0x74 => (24, "M 11 -48 L 11 -7 C 11 -2 14 0 19 0 M 4 -35 L 20 -35", 52, 8),
        0x75 => (34, "M 6 -36 L 6 -12 C 6 -4 10 0 16 0 C 22 0 27 -4 29 -10 M 29 -36 L 29 0", 44, 8),
        0x76 => (32, "M 3 -36 L 16 0 L 29 -36", 44, 8),
        0x77 => (44, "M 3 -36 L 11 0 L 22 -28 L 33 0 L 41 -36", 44, 8),
        0x78 => (32, "M 4 -36 L 28 0 M 28 -36 L 4 0", 44, 8),
        0x79 => (32, "M 3 -36 L 16 0 M 29 -36 L 11 14 C 9 18 6 19 3 18", 44, 20),
        0x7A => (30, "M 4 -36 L 26 -36 L 4 0 L 26 0", 44, 8),
        0x2B => (38, "M 19 -42 L 19 -6 M 3 -24 L 35 -24", 46, 8),
        0x2D or 0x2212 => (36, "M 4 -24 L 32 -24", 40, 8),
        0x3D => (38, "M 4 -30 L 34 -30 M 4 -16 L 34 -16", 44, 8),
        0x3C => (38, "M 32 -40 L 6 -23 L 32 -6", 46, 8),
        0x3E => (38, "M 6 -40 L 32 -23 L 6 -6", 46, 8),
        0x2264 => (38, "M 32 -42 L 6 -27 L 32 -12 M 6 -3 L 32 -3", 48, 8),
        0x2265 => (38, "M 6 -42 L 32 -27 L 6 -12 M 6 -3 L 32 -3", 48, 8),
        0x2260 => (38, "M 4 -30 L 34 -30 M 4 -16 L 34 -16 M 27 -42 L 11 -4", 48, 8),
        0x2248 => (38, "M 4 -28 Q 11 -36 19 -28 T 34 -28 M 4 -16 Q 11 -24 19 -16 T 34 -16", 46, 8),
        0xD7 => (36, "M 6 -38 L 30 -10 M 30 -38 L 6 -10", 46, 8),
        0xF7 => (38, "M 4 -24 L 34 -24 M 19 -38 L 19 -36 M 19 -12 L 19 -10", 46, 8),
        0xB1 => (38, "M 19 -44 L 19 -14 M 4 -29 L 34 -29 M 4 -4 L 34 -4", 48, 8),
        0x2E => (16, "M 8 -4 L 8 -1", 36, 8),
        0x2C => (16, "M 9 -6 L 6 7", 36, 12),
        0x3A => (16, "M 8 -30 L 8 -27 M 8 -6 L 8 -3", 40, 8),
        0x3B => (16, "M 8 -30 L 8 -27 M 9 -6 L 6 7", 40, 12),
        0x2F => (28, "M 24 -54 L 4 4", 56, 10),
        0x28 => (22, "M 17 -54 Q 4 -25 17 6", 56, 10),
        0x29 => (22, "M 5 -54 Q 18 -25 5 6", 56, 10),
        0x5B => (22, "M 16 -54 L 6 -54 L 6 6 L 16 6", 56, 10),
        0x5D => (22, "M 6 -54 L 16 -54 L 16 6 L 6 6", 56, 10),
        0x2192 => (46, "M 4 -24 L 42 -24 M 30 -35 L 42 -24 L 30 -13", 46, 8),
        0x2190 => (46, "M 42 -24 L 4 -24 M 16 -35 L 4 -24 L 16 -13", 46, 8),
        0x21D2 => (48, "M 4 -29 L 36 -29 M 4 -19 L 36 -19 M 28 -36 L 44 -24 L 28 -12", 46, 8),
        0x221E => (48, "M 24 -22 C 18 -32 6 -32 6 -22 C 6 -12 18 -12 24 -22 C 30 -32 42 -32 42 -22 C 42 -12 30 -12 24 -22 Z", 46, 8),
        0x2211 => (48, "M 42 -58 L 6 -58 L 26 -26 L 6 6 L 42 6", 62, 12),
        0x220F => (48, "M 4 -58 L 44 -58 M 12 -58 L 12 6 M 36 -58 L 36 6", 62, 12),
        0x222B => (30, "M 26 -58 C 20 -62 15 -56 15 -44 L 15 -4 C 15 8 10 14 4 10", 64, 16),
        0x2202 => (36, "M 10 -46 C 18 -54 31 -48 31 -26 C 31 -8 24 0 15 0 C 7 0 4 -6 4 -15 C 4 -25 11 -31 20 -31 C 25 -31 29 -28 31 -24", 56, 8),
        0x2207 => (42, "M 4 -52 L 38 -52 L 21 0 Z", 56, 8),
        0x2208 => (38, "M 32 -40 L 18 -40 C 9 -40 4 -33 4 -23 C 4 -13 9 -6 18 -6 L 32 -6 M 5 -23 L 30 -23", 46, 8),
        0x03B1 => (38, "M 33 -34 L 25 -12 C 21 -3 15 0 10 0 C 5 0 3 -6 3 -16 C 3 -27 8 -35 16 -35 C 23 -35 27 -27 30 -12 L 34 0", 44, 8),
        0x03B2 => (36, "M 6 14 L 6 -38 C 6 -48 12 -54 20 -54 C 27 -54 31 -49 31 -42 C 31 -35 26 -31 18 -30 C 28 -29 33 -23 33 -14 C 33 -5 27 0 18 0 C 13 0 9 -2 6 -5", 56, 16),
        0x03B3 => (34, "M 3 -35 L 17 -4 L 17 14 M 31 -35 L 17 -4", 44, 16),
        0x03B4 => (34, "M 27 -49 C 21 -54 11 -52 11 -45 C 11 -38 30 -33 30 -16 C 30 -6 24 0 16 0 C 8 0 3 -6 3 -16 C 3 -25 9 -32 18 -34", 56, 8),
        0x03B5 => (30, "M 26 -31 C 23 -34 18 -36 14 -36 C 8 -36 4 -32 4 -27 C 4 -22 9 -19 17 -19 L 22 -19 M 17 -19 C 8 -19 3 -15 3 -9 C 3 -3 8 0 15 0 C 20 0 24 -2 27 -5", 44, 8),
        0x03B8 => (36, "M 18 -54 C 8 -54 4 -40 4 -27 C 4 -14 8 0 18 0 C 28 0 32 -14 32 -27 C 32 -40 28 -54 18 -54 Z M 5 -27 L 31 -27", 56, 8),
        0x03BB => (36, "M 7 -54 L 15 -54 L 32 0 M 20 -26 L 5 0", 56, 8),
        0x03BC => (36, "M 6 14 L 6 -35 M 6 -10 C 9 -3 14 0 19 0 C 24 0 28 -4 30 -10 M 30 -35 L 30 0", 44, 16),
        0x03C0 => (38, "M 4 -35 L 34 -35 M 13 -35 L 10 0 M 26 -35 L 27 -7 C 27 -2 29 0 33 0", 44, 8),
        0x03C3 => (38, "M 35 -35 L 17 -35 C 8 -35 3 -28 3 -17 C 3 -6 8 0 17 0 C 26 0 31 -6 31 -17 C 31 -25 26 -32 19 -35", 44, 8),
        0x03C6 or 0x03D5 => (40, "M 20 -48 L 20 14 M 20 -35 C 9 -35 3 -27 3 -17 C 3 -7 9 0 20 0 C 31 0 37 -7 37 -17 C 37 -27 31 -35 20 -35 Z", 52, 16),
        0x03C9 => (44, "M 5 -35 C 3 -14 7 0 14 0 C 19 0 22 -6 22 -18 C 22 -6 25 0 30 0 C 37 0 41 -14 39 -35", 44, 8),
        0x0394 => (42, "M 21 -54 L 3 0 L 39 0 Z", 56, 8),
        0x03A3 => (38, "M 34 -54 L 5 -54 L 22 -27 L 5 0 L 34 0", 56, 8),
        0x03A9 => (42, "M 4 0 L 13 0 C 7 -8 4 -18 4 -29 C 4 -44 11 -54 21 -54 C 31 -54 38 -44 38 -29 C 38 -18 35 -8 29 0 L 38 0", 56, 8),
        _ => cp >= 0x2E80
            ? (50, "M 6 -48 L 44 -48 L 44 -4 L 6 -4 Z M 6 -26 L 44 -26 M 25 -48 L 25 -4", 54, 8)
            : (34, "M 5 -42 L 29 -42 L 29 -4 L 5 -4 Z", 48, 8),
    };
}

// MARK: - Word 原生公式 OMML (`m:oMath` / `m:oMathPara`) 写出器

public static class FormulaOmmlWriter
{
    private const string EmptyRun = "<m:r><m:rPr><m:sty m:val=\"p\"/></m:rPr><m:t>\u200B</m:t></m:r>";
    private static readonly HashSet<string> NaryChars = ["∑", "∏", "∐", "∫", "∬", "∭", "∮", "⋃", "⋂", "⋁", "⋀", "⨁", "⨂"];

    private sealed class OmmlFailure : Exception;

    public static string? Render(string source, bool isDisplay)
    {
        var trimmed = source.Trim();
        if (trimmed.Length == 0 || Formula.Of(trimmed) is not { } formula) return null;
        try
        {
            var body = WriteNode(formula.Root, isDisplay);
            if (!string.IsNullOrEmpty(formula.Tag)) body += UprightRun($"   ({formula.Tag})");
            var inner = body.Length == 0 ? EmptyRun : body;
            return isDisplay ? $"<m:oMathPara><m:oMath>{inner}</m:oMath></m:oMathPara>" : $"<m:oMath>{inner}</m:oMath>";
        }
        catch (OmmlFailure)
        {
            return null;
        }
    }

    private static string NonEmpty(string xml) => xml.Length == 0 ? EmptyRun : xml;
    private static string UprightRun(string s) => MathRun(s, "p");

    private static string MathRun(string raw, string sty)
    {
        if (raw.Length == 0) return EmptyRun;
        var safe = XmlSafe(raw);
        if (safe.Length == 0) return EmptyRun;
        var rPr = sty == "i" ? "" : $"<m:rPr><m:sty m:val=\"{sty}\"/></m:rPr>";
        var preserve = raw.StartsWith(' ') || raw.EndsWith(' ') ? " xml:space=\"preserve\"" : "";
        return $"<m:r>{rPr}<m:t{preserve}>{safe}</m:t></m:r>";
    }

    private static string WriteNormalizedRuns(string text, string defaultSty)
    {
        var items = MathGlyphNormalizer.Normalize(text);
        if (items.Count == 0) return EmptyRun;
        var sb = new StringBuilder();
        var curStr = new StringBuilder();
        string? curSty = null;

        void Flush()
        {
            if (curStr.Length == 0 || curSty is null) return;
            sb.Append(MathRun(curStr.ToString(), curSty));
            curStr.Clear();
        }

        foreach (var item in items)
        {
            var sty = item.IsBold && item.IsItalic ? "bi"
                : item.IsBold ? "b"
                : item.IsItalic ? "i"
                : defaultSty;
            if (curSty != sty)
            {
                Flush();
                curSty = sty;
            }
            curStr.Append(char.ConvertFromUtf32(item.Base));
        }
        Flush();
        return sb.Length == 0 ? EmptyRun : sb.ToString();
    }

    private static string WriteNode(MathNode node, bool isDisplay)
    {
        switch (node)
        {
            case MathNode.Row it: return WriteRow(it.Nodes, isDisplay);
            case MathNode.Sign it:
            {
                var defSty = it.Role == MathRole.Ordinary ? "i" : "p";
                var plain = MathGlyphNormalizer.PlainString(it.Text);
                var sty = plain.Length > 0 && plain.All(c => char.IsAsciiDigit(c) || c == '.') ? "p" : defSty;
                return WriteNormalizedRuns(it.Text, sty);
            }
            case MathNode.Name it: return UprightRun(it.Text);
            case MathNode.Words it:
            {
                var sty = it.Voice switch
                {
                    MathVoice.Bold => "b",
                    MathVoice.Italic => "i",
                    _ => "p",
                };
                return MathRun(it.Text, sty);
            }
            case MathNode.Space it: return it.Width > 0 ? UprightRun(" ") : "";
            case MathNode.Fraction it:
            {
                var t = NonEmpty(WriteNode(it.Top, false));
                var b = NonEmpty(WriteNode(it.Bottom, false));
                var pr = it.HasLine ? "" : "<m:fPr><m:type m:val=\"noBar\"/></m:fPr>";
                return $"<m:f>{pr}<m:num>{t}</m:num><m:den>{b}</m:den></m:f>";
            }
            case MathNode.Root it:
            {
                var e = NonEmpty(WriteNode(it.Inside, false));
                return it.Index is { } index
                    ? $"<m:rad><m:deg>{NonEmpty(WriteNode(index, false))}</m:deg><m:e>{e}</m:e></m:rad>"
                    : $"<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e>{e}</m:e></m:rad>";
            }
            case MathNode.Scripts it:
            {
                var narySym = ExtractNarySymbol(it.Base);
                if (narySym is not null) return WriteNary(narySym, it.Below, it.Above, null, isDisplay);
                var e = NonEmpty(WriteNode(it.Base, false));
                return (it.Below, it.Above) switch
                {
                    ({ } bl, { } ab) when it.IsLimits => $"<m:limUpp><m:e><m:limLow><m:e>{e}</m:e><m:lim>{NonEmpty(WriteNode(bl, false))}</m:lim></m:limLow></m:e><m:lim>{NonEmpty(WriteNode(ab, false))}</m:lim></m:limUpp>",
                    ({ } bl, { } ab) => $"<m:sSubSup><m:e>{e}</m:e><m:sub>{NonEmpty(WriteNode(bl, false))}</m:sub><m:sup>{NonEmpty(WriteNode(ab, false))}</m:sup></m:sSubSup>",
                    ({ } bl, null) when it.IsLimits => $"<m:limLow><m:e>{e}</m:e><m:lim>{NonEmpty(WriteNode(bl, false))}</m:lim></m:limLow>",
                    ({ } bl, null) => $"<m:sSub><m:e>{e}</m:e><m:sub>{NonEmpty(WriteNode(bl, false))}</m:sub></m:sSub>",
                    (null, { } ab) when it.IsLimits => $"<m:limUpp><m:e>{e}</m:e><m:lim>{NonEmpty(WriteNode(ab, false))}</m:lim></m:limUpp>",
                    (null, { } ab) => $"<m:sSup><m:e>{e}</m:e><m:sup>{NonEmpty(WriteNode(ab, false))}</m:sup></m:sSup>",
                    _ => e,
                };
            }
            case MathNode.Fenced it:
            {
                var beg = it.Left == "." ? "" : it.Left;
                var end = it.Right == "." ? "" : it.Right;
                var pr = new StringBuilder("<m:dPr>");
                pr.Append($"<m:begChr m:val=\"{XmlSafe(beg)}\"/>");
                if (it.Middles.Count > 0) pr.Append($"<m:sepChr m:val=\"{XmlSafe(it.Middles[0])}\"/>");
                pr.Append($"<m:endChr m:val=\"{XmlSafe(end)}\"/></m:dPr>");
                var es = it.Parts.Count == 0
                    ? $"<m:e>{EmptyRun}</m:e>"
                    : string.Concat(it.Parts.Select(p => $"<m:e>{NonEmpty(WriteNode(p, false))}</m:e>"));
                return $"<m:d>{pr}{es}</m:d>";
            }
            case MathNode.Sized it: return UprightRun(it.Text);
            case MathNode.Accent it:
            {
                var e = NonEmpty(WriteNode(it.Base, false));
                if (it.Mark is "‾" or "\u0304" or "\u0305" or "_" or "\u0332")
                {
                    return $"<m:bar><m:barPr><m:pos m:val=\"{(it.IsBelow ? "bot" : "top")}\"/></m:barPr><m:e>{e}</m:e></m:bar>";
                }
                if (it.Mark is "⏞" or "⏟")
                {
                    return $"<m:groupChr><m:groupChrPr><m:chr m:val=\"{XmlSafe(it.Mark)}\"/><m:pos m:val=\"{(it.IsBelow ? "bot" : "top")}\"/></m:groupChrPr><m:e>{e}</m:e></m:groupChr>";
                }
                return $"<m:acc><m:accPr><m:chr m:val=\"{XmlSafe(it.Mark)}\"/></m:accPr><m:e>{e}</m:e></m:acc>";
            }
            case MathNode.Arrow it:
            {
                var baseArrow = $"<m:groupChr><m:groupChrPr><m:chr m:val=\"{XmlSafe(it.Mark)}\"/><m:pos m:val=\"top\"/></m:groupChrPr><m:e>{NonEmpty(WriteNode(it.Above, false))}</m:e></m:groupChr>";
                return it.Below is { } below
                    ? $"<m:limLow><m:e>{baseArrow}</m:e><m:lim>{NonEmpty(WriteNode(below, false))}</m:lim></m:limLow>"
                    : baseArrow;
            }
            case MathNode.Grid it:
            {
                var colCount = it.Rows.Count == 0 ? 0 : it.Rows.Max(r => r.Count);
                if (it.Rows.Count == 0 || colCount == 0) return EmptyRun;
                if (it.Rows.Count > 256 || colCount > 64) throw new OmmlFailure();
                if (it.IsDisplay && colCount <= 2 && it.Rows.Count <= 64)
                {
                    var es = string.Concat(it.Rows.Select(r =>
                    {
                        var line = string.Concat(r.Select((cell, ci) => (ci > 0 ? UprightRun("&") : "") + WriteNode(cell, false)));
                        return $"<m:e>{NonEmpty(line)}</m:e>";
                    }));
                    return $"<m:eqArr>{es}</m:eqArr>";
                }
                var mrs = string.Concat(it.Rows.Select(r =>
                {
                    var cells = string.Concat(Enumerable.Range(0, colCount).Select(c => $"<m:e>{NonEmpty(c < r.Count ? WriteNode(r[c], false) : "")}</m:e>"));
                    return $"<m:mr>{cells}</m:mr>";
                }));
                return $"<m:m><m:mPr><m:plcHide m:val=\"1\"/><m:mcs><m:mc><m:mcPr><m:count m:val=\"{colCount}\"/><m:mcJc m:val=\"center\"/></m:mcPr></m:mc></m:mcs></m:mPr>{mrs}</m:m>";
            }
            case MathNode.Styled it: return WriteNode(it.Inside, isDisplay);
            case MathNode.Roled it: return WriteNode(it.Inside, isDisplay);
            case MathNode.Phantom it: return $"<m:phant><m:phantPr><m:show m:val=\"0\"/></m:phantPr><m:e>{NonEmpty(WriteNode(it.Inside, false))}</m:e></m:phant>";
            case MathNode.Boxed it: return $"<m:borderBox><m:e>{NonEmpty(WriteNode(it.Inside, false))}</m:e></m:borderBox>";
            case MathNode.Cancelled it:
                return $"<m:borderBox><m:borderBoxPr><m:hideTop m:val=\"1\"/><m:hideBot m:val=\"1\"/><m:hideLeft m:val=\"1\"/><m:hideRight m:val=\"1\"/><m:strikeBLTR m:val=\"1\"/></m:borderBoxPr><m:e>{NonEmpty(WriteNode(it.Inside, false))}</m:e></m:borderBox>";
            default:
                return EmptyRun;
        }
    }

    private static string WriteRow(Values<MathNode> list, bool isDisplay)
    {
        var sb = new StringBuilder();
        var i = 0;
        while (i < list.Count)
        {
            var cur = list[i];
            if (ExtractNarySymbol(cur) is { } narySym)
            {
                var op = i + 1 < list.Count ? list[i + 1] : null;
                sb.Append(WriteNary(narySym, null, null, op, isDisplay));
                i += op is not null ? 2 : 1;
                continue;
            }
            if (cur is MathNode.Scripts sc && ExtractNarySymbol(sc.Base) is { } baseNary)
            {
                var op = i + 1 < list.Count ? list[i + 1] : null;
                sb.Append(WriteNary(baseNary, sc.Below, sc.Above, op, isDisplay));
                i += op is not null ? 2 : 1;
                continue;
            }
            if (cur is MathNode.Name fn && i + 1 < list.Count)
            {
                sb.Append($"<m:func><m:fName>{UprightRun(fn.Text)}</m:fName><m:e>{NonEmpty(WriteNode(list[i + 1], false))}</m:e></m:func>");
                i += 2;
                continue;
            }
            sb.Append(WriteNode(cur, isDisplay));
            i++;
        }
        return sb.ToString();
    }

    private static string? ExtractNarySymbol(MathNode node)
    {
        if (node is MathNode.Sign sign)
        {
            var plain = MathGlyphNormalizer.PlainString(sign.Text);
            if (NaryChars.Contains(plain)) return plain;
        }
        return null;
    }

    private static string WriteNary(string chr, MathNode? below, MathNode? above, MathNode? operand, bool isDisplay)
    {
        var limLoc = isDisplay && chr is "∑" or "∏" or "∐" ? "undOvr" : "subSup";
        var subHide = below is null ? "1" : "0";
        var supHide = above is null ? "1" : "0";
        var subXml = below is not null ? NonEmpty(WriteNode(below, false)) : "";
        var supXml = above is not null ? NonEmpty(WriteNode(above, false)) : "";
        var eXml = operand is not null ? NonEmpty(WriteNode(operand, false)) : EmptyRun;
        return $"<m:nary><m:naryPr><m:chr m:val=\"{XmlSafe(chr)}\"/><m:limLoc m:val=\"{limLoc}\"/><m:subHide m:val=\"{subHide}\"/><m:supHide m:val=\"{supHide}\"/></m:naryPr><m:sub>{subXml}</m:sub><m:sup>{supXml}</m:sup><m:e>{eXml}</m:e></m:nary>";
    }

    internal static string XmlSafe(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var rune in raw.EnumerateRunes())
        {
            var cp = rune.Value;
            if (cp <= 0x08 || cp is 0x0B or 0x0C or >= 0x0E and <= 0x1F or 0xFFFE or 0xFFFF) continue;
            switch (cp)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                default: sb.Append(rune.ToString()); break;
            }
        }
        return sb.ToString();
    }
}

// MARK: - 发布排版写出器（公众号四套浅色样式、知乎语义 HTML、掘金/CSDN Markdown、小红书纯文字）

public enum WeChatTheme
{
    WarmMagazine,
    CleanTech,
    ClassicInk,
    MinimalProse,
}

public static class WeChatThemeExtensions
{
    public static string WireName(this WeChatTheme theme) => theme switch
    {
        WeChatTheme.WarmMagazine => "warm_magazine",
        WeChatTheme.CleanTech => "clean_tech",
        WeChatTheme.ClassicInk => "classic_ink",
        WeChatTheme.MinimalProse => "minimal_prose",
        _ => "warm_magazine",
    };

    public static string DisplayName(this WeChatTheme theme) => theme switch
    {
        WeChatTheme.WarmMagazine => "暖橘·杂志",
        WeChatTheme.CleanTech => "清爽·科技",
        WeChatTheme.ClassicInk => "墨色·经典",
        WeChatTheme.MinimalProse => "极简·文章",
        _ => "暖橘·杂志",
    };

    public static WeChatTheme? FromWire(string wire) => wire switch
    {
        "warm_magazine" => WeChatTheme.WarmMagazine,
        "clean_tech" => WeChatTheme.CleanTech,
        "classic_ink" => WeChatTheme.ClassicInk,
        "minimal_prose" => WeChatTheme.MinimalProse,
        _ => null,
    };
}

public sealed record WeChatImageAsset(string Src, int? PixelWidth = null);

public sealed record WeChatRenderedArticle(
    string Title,
    string Html,
    string PlainText,
    int CharacterCount,
    IReadOnlyList<string> MissingImages);

public sealed record XiaohongshuRenderedPost(string Title, string Text, int WordCount);

public static class PublishTreeWriter
{
    internal static readonly Dictionary<string, string> CalloutLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["note"] = "备注", ["info"] = "信息", ["todo"] = "待办", ["tip"] = "提示", ["important"] = "重要", ["success"] = "成功",
        ["question"] = "问题", ["warning"] = "警告", ["caution"] = "注意", ["failure"] = "失败", ["danger"] = "危险",
        ["bug"] = "缺陷", ["example"] = "示例", ["quote"] = "引用", ["abstract"] = "摘要",
    };

    internal static string HtmlEscape(string s) => WebUtility.HtmlEncode(s);

    internal static (string Lang, int End) ReadCodeFenceInfo(in Node node, Units text)
    {
        if (node.Kind != NodeKind.Code) return ("", node.Start);
        var lineEnd = text.LineEnd(node.Start);
        var at = node.Start;
        while (at < lineEnd && (text[at] == '`' || text[at] == '~' || text[at] == ' ' || text[at] == '\t' || text[at] == '>')) at++;
        var info = text.Text(at, lineEnd).Trim();
        var space = info.IndexOfAny([' ', '\t', '{']);
        return (space >= 0 ? info[..space] : info, lineEnd);
    }

    private sealed record ThemePalette(
        string Accent, string BodyText, string HeadingText,
        string QuoteBg, string QuoteBorder,
        string CodeBg, string CodeText, string CodeBorder,
        string InlineCodeBg, string InlineCodeText,
        string HighlightBg, string TableHeadBg, string TableBorder,
        string RuleStyle,
        string KwColor, string StrColor, string FnColor, string NumColor, string CmtColor)
    {
        public string HeadingOpen(int level, WeChatTheme theme)
        {
            var safeLevel = Math.Clamp(level, 2, 6);
            var size = safeLevel switch { 2 => 20, 3 => 18, 4 => 16, _ => 15 };
            return (theme, safeLevel) switch
            {
                (WeChatTheme.WarmMagazine, 2) =>
                    $"<h2 style=\"margin:32px 0 16px;padding-bottom:8px;border-bottom:2px solid {Accent};font-size:{size}px;line-height:1.4;font-weight:bold;color:{HeadingText};\">",
                (WeChatTheme.CleanTech, 2) =>
                    $"<h2 style=\"margin:30px 0 14px;padding-left:10px;border-left:4px solid {Accent};font-size:{size}px;line-height:1.4;font-weight:bold;color:{HeadingText};\">",
                (WeChatTheme.ClassicInk, 2) =>
                    $"<h2 style=\"margin:32px 0 16px;padding:4px 0;border-top:1px solid {Accent};border-bottom:1px solid {Accent};font-size:{size}px;line-height:1.45;font-weight:bold;color:{HeadingText};text-align:center;\">",
                (WeChatTheme.MinimalProse, 2) =>
                    $"<h2 style=\"margin:28px 0 12px;font-size:{size}px;line-height:1.45;font-weight:bold;color:{HeadingText};letter-spacing:0.5px;\">",
                _ =>
                    $"<h{safeLevel} style=\"margin:22px 0 10px;font-size:{size}px;line-height:1.45;font-weight:bold;color:{HeadingText};\">",
            };
        }

        public static ThemePalette Of(WeChatTheme theme) => theme switch
        {
            WeChatTheme.WarmMagazine => new(
                "#d95f2a", "#2c2a29", "#1f1d1b", "#fdf6f0", "4px solid #d95f2a",
                "#262320", "#f6f2ed", "none", "#f9ece3", "#b84718",
                "#ffe8b3", "#faf1ea", "#e6d8ce", "border:0;border-top:2px dashed #e6c5b0;margin:28px auto;width:48%;",
                "#ff9e64", "#9ece6a", "#7dcfff", "#e0af68", "#9aa5ce"),
            WeChatTheme.CleanTech => new(
                "#0a84ff", "#24292f", "#0f172a", "#f0f7ff", "3px solid #0a84ff",
                "#0d1117", "#e6edf3", "1px solid #30363d", "#eff4f9", "#0969da",
                "#fff3a3", "#f4f8fc", "#d0d7de", "border:0;border-top:1px solid #d0d7de;margin:24px 0;",
                "#ff7b72", "#a5d6ff", "#79c0ff", "#ffa657", "#8b949e"),
            WeChatTheme.ClassicInk => new(
                "#1d1d1f", "#2b2b2b", "#111111", "#f7f6f2", "3px double #1d1d1f",
                "#f4f3ef", "#1f2328", "1px solid #d8d5cd", "#efede7", "#1d1d1f",
                "#f5e6a8", "#f2f0ea", "#c9c5bc", "border:0;border-top:1px solid #1d1d1f;margin:28px auto;width:32%;",
                "#9a3412", "#166534", "#1e40af", "#92400e", "#6b7280"),
            _ => new(
                "#4b5563", "#374151", "#111827", "#f9fafb", "2px solid #9ca3af",
                "#f8fafc", "#1e293b", "1px solid #e2e8f0", "#f1f5f9", "#334155",
                "#fef08a", "#f8fafc", "#e2e8f0", "border:0;border-top:1px solid #e5e7eb;margin:24px 0;",
                "#0f766e", "#15803d", "#0369a1", "#b45309", "#64748b"),
        };
    }

    public static WeChatRenderedArticle RenderWeChat(
        string markdown,
        string fallbackTitle = "",
        WeChatTheme theme = WeChatTheme.WarmMagazine,
        Func<string, WeChatImageAsset?>? imageResolver = null,
        Func<string, WeChatImageAsset?>? diagramResolver = null)
    {
        var doc = new Document(markdown);
        var analysis = Analysis.Analyze(markdown);
        var title = (analysis.Title ?? fallbackTitle).Trim();
        var palette = ThemePalette.Of(theme);
        var pen = new WeChatPen(doc, theme, palette, imageResolver ?? (_ => null), diagramResolver ?? (_ => null));
        var html = pen.Write();
        var plain = RenderXiaohongshu(markdown, title).Text;
        return new WeChatRenderedArticle(title, html, plain, html.Length, pen.MissingImages);
    }

    private sealed class WeChatPen(
        Document doc,
        WeChatTheme theme,
        ThemePalette palette,
        Func<string, WeChatImageAsset?> imageResolver,
        Func<string, WeChatImageAsset?> diagramResolver)
    {
        private Chunk chunk = new();
        private Units text;
        private bool skippedH1;
        private readonly List<(string Label, string Url)> extLinks = [];
        private readonly Dictionary<string, int> extIndexByUrl = new(StringComparer.Ordinal);
        private readonly List<(string Name, int ChunkIdx, int NodeIdx)> footnoteOrder = [];
        private readonly Dictionary<string, int> footnoteMap = new(Fold.Comparer.It);
        public List<string> MissingImages { get; } = [];

        private void Enter(int idx)
        {
            chunk = doc.Chunks[idx];
            text = doc.Local(idx);
        }

        private string WordsOf(in Node node) => chunk.Read(node, text).Text(0, chunk.Read(node, text).Count);

        public string Write()
        {
            var body = new StringBuilder();
            for (var cIdx = 0; cIdx < doc.Chunks.Length; cIdx++)
            {
                Enter(cIdx);
                body.Append(WalkBlocks(0, chunk.Nodes.Count, listLevel: 0));
            }
            for (var fIdx = 0; fIdx < footnoteOrder.Count; fIdx++)
            {
                _ = footnoteOrder[fIdx];
            }
            if (extLinks.Count > 0 || footnoteOrder.Count > 0)
            {
                body.Append($"<hr style=\"{palette.RuleStyle}\">");
                if (footnoteOrder.Count > 0)
                {
                    body.Append($"<h3 style=\"margin:20px 0 10px;font-size:15px;line-height:1.5;font-weight:bold;color:{palette.HeadingText};\">注释</h3>");
                    for (var idx = 0; idx < footnoteOrder.Count; idx++)
                    {
                        var (_, cIdx, nIdx) = footnoteOrder[idx];
                        Enter(cIdx);
                        var content = WalkFootnoteContent(nIdx);
                        body.Append($"<p style=\"margin:0 0 8px;font-size:13px;line-height:1.65;color:{palette.BodyText};\">[{idx + 1}] {content}</p>");
                    }
                }
                if (extLinks.Count > 0)
                {
                    body.Append($"<h3 style=\"margin:20px 0 10px;font-size:15px;line-height:1.5;font-weight:bold;color:{palette.HeadingText};\">引用链接</h3>");
                    for (var idx = 0; idx < extLinks.Count; idx++)
                    {
                        var (lbl, u) = extLinks[idx];
                        var prefix = lbl.Length == 0 || lbl == u ? "" : $"{HtmlEscape(lbl)}：";
                        body.Append($"<p style=\"margin:0 0 6px;font-size:13px;line-height:1.6;color:{palette.BodyText};word-break:break-all;\">[{idx + 1}] {prefix}{HtmlEscape(u)}</p>");
                    }
                }
            }
            return $"<section style=\"font-size:16px;line-height:1.75;color:{palette.BodyText};text-align:left;word-break:break-word;\">{body}</section>";
        }

        private string WalkFootnoteContent(int fnIdx)
        {
            var stop = chunk.Nodes[fnIdx].Stop;
            var parts = new List<string>();
            var at = fnIdx + 1;
            while (at < stop)
            {
                var n = chunk.Nodes[at];
                if (n.Kind == NodeKind.Paragraph) parts.Add(WalkInlines(at + 1, n.Stop));
                at = n.Stop;
            }
            return string.Join(" ", parts);
        }

        private string WalkBlocks(int from, int to, int listLevel)
        {
            var outSb = new StringBuilder();
            var at = from;
            while (at < to)
            {
                var node = chunk.Nodes[at];
                var stop = node.Stop;
                switch (node.Kind)
                {
                    case NodeKind.Heading:
                        if (node.Detail == 1 && !skippedH1) { skippedH1 = true; at = stop; break; }
                        var safeLvl = Math.Clamp((int)node.Detail, 2, 6);
                        outSb.Append(palette.HeadingOpen(safeLvl, theme))
                            .Append(WalkInlines(at + 1, stop))
                            .Append($"</h{safeLvl}>");
                        at = stop;
                        break;

                    case NodeKind.Paragraph:
                        if (chunk.IsFormula(at))
                        {
                            outSb.Append(FormulaSvgWriter.Render(WordsOf(chunk.Nodes[at + 1]), isDisplay: true));
                        }
                        else
                        {
                            var inner = WalkInlines(at + 1, stop);
                            if (inner.Length > 0) outSb.Append($"<p style=\"margin:0 0 16px;line-height:1.75;\">{inner}</p>");
                        }
                        at = stop;
                        break;

                    case NodeKind.List:
                        outSb.Append(WriteList(at, stop, listLevel));
                        at = stop;
                        break;

                    case NodeKind.Quote:
                        outSb.Append($"<section style=\"margin:16px 0;padding:12px 16px;background:{palette.QuoteBg};border-left:{palette.QuoteBorder};border-radius:4px;\">")
                            .Append(WalkBlocks(at + 1, stop, listLevel))
                            .Append("</section>");
                        at = stop;
                        break;

                    case NodeKind.Callout:
                    {
                        var kindName = chunk.Names[node.From];
                        var bodyStart = at + 1;
                        string titleHtml;
                        if (bodyStart < stop && chunk.Nodes[bodyStart].Kind == NodeKind.CalloutTitle)
                        {
                            var tStop = chunk.Nodes[bodyStart].Stop;
                            titleHtml = WalkInlines(bodyStart + 1, tStop);
                            bodyStart = tStop;
                        }
                        else
                        {
                            titleHtml = HtmlEscape(CalloutLabels.GetValueOrDefault(kindName, kindName));
                        }
                        outSb.Append($"<section style=\"margin:16px 0;padding:14px 16px;background:{palette.QuoteBg};border-left:{palette.QuoteBorder};border-radius:6px;\">")
                            .Append($"<p style=\"margin:0 0 8px;font-weight:bold;color:{palette.HeadingText};\">{titleHtml}</p>")
                            .Append(WalkBlocks(bodyStart, stop, listLevel))
                            .Append("</section>");
                        at = stop;
                        break;
                    }

                    case NodeKind.Code or NodeKind.Indented:
                    {
                        var lang = node.Kind == NodeKind.Code ? ReadCodeFenceInfo(node, text).Lang : "";
                        outSb.Append(WriteCodeBlock(WordsOf(node), lang));
                        at = stop;
                        break;
                    }

                    case NodeKind.Math:
                        outSb.Append(FormulaSvgWriter.Render(WordsOf(node), isDisplay: true));
                        at = stop;
                        break;

                    case NodeKind.Diagram:
                    {
                        var src = WordsOf(node);
                        if (diagramResolver(src) is { } asset)
                        {
                            var wAttr = asset.PixelWidth is { } pw ? $" data-w=\"{pw}\"" : "";
                            outSb.Append($"<section style=\"margin:16px 0;text-align:center;\"><img src=\"{HtmlEscape(asset.Src)}\"{wAttr} style=\"max-width:100%;display:block;margin:0 auto;\" alt=\"流程图\"></section>");
                        }
                        else
                        {
                            outSb.Append(WriteCodeBlock(src, ""));
                        }
                        at = stop;
                        break;
                    }

                    case NodeKind.Table:
                        outSb.Append(WriteTable(at, stop));
                        at = stop;
                        break;

                    case NodeKind.Rule:
                        outSb.Append($"<hr style=\"{palette.RuleStyle}\">");
                        at = Math.Max(at + 1, stop);
                        break;

                    default:
                        at = Math.Max(at + 1, stop);
                        break;
                }
            }
            return outSb.ToString();
        }

        private string WriteList(int at, int stop, int level)
        {
            var node = chunk.Nodes[at];
            var d = node.Start;
            while (d < text.Count && char.IsAsciiDigit(text[d])) d++;
            int? nextNum = int.TryParse(text.Text(node.Start, d), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedNum) ? parsedNum : null;

            var padLeft = (level + 1) * 22;
            var indent = nextNum is not null ? -20 : -14;
            var outSb = new StringBuilder();
            var item = at + 1;
            while (item < stop)
            {
                var itemNode = chunk.Nodes[item];
                var itemStop = itemNode.Stop;
                string marker;
                if (itemNode.Kind == NodeKind.Task)
                {
                    marker = itemNode.Detail != 0 ? "☑ " : "☐ ";
                }
                else if (nextNum is { } n)
                {
                    marker = $"{n}. ";
                    nextNum = n + 1;
                }
                else
                {
                    marker = "• ";
                }

                var sub = item + 1;
                var usedMarker = false;
                while (sub < itemStop)
                {
                    var subNode = chunk.Nodes[sub];
                    var subStop = subNode.Stop;
                    if (subNode.Kind == NodeKind.Paragraph && !chunk.IsFormula(sub))
                    {
                        var lineHtml = WalkInlines(sub + 1, subStop);
                        var pfx = usedMarker ? "" : $"<span style=\"color:{palette.Accent};font-weight:bold;\">{marker}</span>";
                        usedMarker = true;
                        var ti = pfx.Length == 0 ? 0 : indent;
                        outSb.Append($"<p style=\"margin:0 0 8px;padding-left:{padLeft}px;text-indent:{ti}px;line-height:1.75;\">{pfx}{lineHtml}</p>");
                    }
                    else if (subNode.Kind == NodeKind.List)
                    {
                        outSb.Append(WriteList(sub, subStop, level + 1));
                    }
                    else
                    {
                        outSb.Append(WalkBlocks(sub, subStop, level + 1));
                    }
                    sub = subStop;
                }
                item = itemStop;
            }
            return outSb.ToString();
        }

        private string WriteCodeBlock(string raw, string lang)
        {
            var body = raw.EndsWith('\n') ? raw[..^1] : raw;
            var runs = CodeLanguage.Named(lang)?.Read(body) ?? [];
            var sb = new StringBuilder();
            var cursor = 0;

            void AppendColored(string slice, CodeInk? ink)
            {
                if (slice.Length == 0) return;
                var escaped = HtmlEscape(slice)
                    .Replace("  ", " \u00A0", StringComparison.Ordinal)
                    .Replace("\t", "\u00A0\u00A0\u00A0\u00A0", StringComparison.Ordinal)
                    .Replace("\n", "<br>", StringComparison.Ordinal);
                if (ink is { } i)
                {
                    var c = i switch
                    {
                        CodeInk.Keyword => palette.KwColor,
                        CodeInk.String => palette.StrColor,
                        CodeInk.Name => palette.FnColor,
                        CodeInk.Number => palette.NumColor,
                        CodeInk.Comment => palette.CmtColor,
                        _ => palette.CodeText,
                    };
                    sb.Append($"<span style=\"color:{c};\">{escaped}</span>");
                }
                else
                {
                    sb.Append(escaped);
                }
            }

            foreach (var r in runs)
            {
                if (r.Range.Start > cursor && r.Range.Start <= body.Length)
                    AppendColored(body[cursor..r.Range.Start], null);
                if (r.Range.Start >= 0 && r.Range.End <= body.Length && r.Range.Start < r.Range.End)
                {
                    AppendColored(body[r.Range.Start..r.Range.End], r.Ink);
                    cursor = r.Range.End;
                }
            }
            if (cursor < body.Length) AppendColored(body[cursor..], null);

            var borderPart = palette.CodeBorder == "none" ? "" : $"border:{palette.CodeBorder};";
            return $"<pre style=\"margin:16px 0;overflow-x:auto;padding:16px;background:{palette.CodeBg};color:{palette.CodeText};{borderPart}border-radius:8px;\" data-ignore-width><code style=\"display:block;white-space:pre;font-family:Menlo,Consolas,monospace;font-size:14px;line-height:1.75;\">{sb}</code></pre>";
        }

        private string WriteTable(int at, int stop)
        {
            var sb = new StringBuilder("<section style=\"margin:16px 0;overflow-x:auto;\" data-ignore-width><table style=\"width:100%;border-collapse:collapse;font-size:14px;line-height:1.6;\">");
            var inBody = false;
            var row = at + 1;
            while (row < stop)
            {
                var rowNode = chunk.Nodes[row];
                var rowStop = rowNode.Stop;
                var isHead = rowNode.Kind == NodeKind.HeadRow;
                if (isHead) sb.Append("<thead><tr>");
                else
                {
                    if (!inBody) { sb.Append("<tbody>"); inBody = true; }
                    sb.Append("<tr>");
                }
                var cell = row + 1;
                while (cell < rowStop)
                {
                    var cellNode = chunk.Nodes[cell];
                    var cellStop = cellNode.Stop;
                    var align = (CellAlign)cellNode.Detail switch
                    {
                        CellAlign.Center => "center",
                        CellAlign.End => "right",
                        _ => "left",
                    };
                    var tag = isHead ? "th" : "td";
                    var bg = isHead ? $"background:{palette.TableHeadBg};font-weight:bold;" : "";
                    sb.Append($"<{tag} style=\"border:1px solid {palette.TableBorder};padding:8px 12px;text-align:{align};{bg}\">{WalkInlines(cell + 1, cellStop)}</{tag}>");
                    cell = cellStop;
                }
                sb.Append(isHead ? "</tr></thead>" : "</tr>");
                row = rowStop;
            }
            if (inBody) sb.Append("</tbody>");
            sb.Append("</table></section>");
            return sb.ToString();
        }

        private string WalkInlines(int from, int to)
        {
            var outSb = new StringBuilder();
            var at = from;
            while (at < to)
            {
                var node = chunk.Nodes[at];
                var stop = node.Stop;
                switch (node.Kind)
                {
                    case NodeKind.Text or NodeKind.Escape:
                        outSb.Append(HtmlEscape(WordsOf(node)));
                        at++;
                        break;
                    case NodeKind.SoftBreak:
                        if (!JoinsCjk(at)) outSb.Append(' ');
                        at++;
                        break;
                    case NodeKind.HardBreak:
                        outSb.Append("<br>");
                        at++;
                        break;
                    case NodeKind.CodeSpan:
                        outSb.Append($"<code style=\"padding:2px 5px;margin:0 2px;border-radius:4px;background:{palette.InlineCodeBg};color:{palette.InlineCodeText};font-family:Menlo,Consolas,monospace;font-size:14px;\">{HtmlEscape(WordsOf(node))}</code>");
                        at++;
                        break;
                    case NodeKind.MathSpan or NodeKind.DisplaySpan:
                        outSb.Append(FormulaSvgWriter.Render(WordsOf(node), isDisplay: node.Kind == NodeKind.DisplaySpan));
                        at++;
                        break;
                    case NodeKind.Strong:
                        outSb.Append($"<strong style=\"font-weight:bold;color:{palette.HeadingText};\">{WalkInlines(at + 1, stop)}</strong>");
                        at = stop;
                        break;
                    case NodeKind.Emphasis:
                        outSb.Append($"<em style=\"font-style:italic;\">{WalkInlines(at + 1, stop)}</em>");
                        at = stop;
                        break;
                    case NodeKind.Strike:
                        outSb.Append($"<del style=\"text-decoration:line-through;\">{WalkInlines(at + 1, stop)}</del>");
                        at = stop;
                        break;
                    case NodeKind.Highlight:
                        outSb.Append($"<span style=\"background:{palette.HighlightBg};padding:1px 4px;border-radius:3px;\">{WalkInlines(at + 1, stop)}</span>");
                        at = stop;
                        break;
                    case NodeKind.Link:
                        outSb.Append(WriteLinkOrImage(at, stop, node));
                        at = stop;
                        break;
                    case NodeKind.FootnoteMark:
                    {
                        var fnName = chunk.Names[node.From];
                        var fnNum = RegisterFootnote(fnName);
                        if (fnNum is { } num) outSb.Append($"<sup style=\"color:{palette.Accent};font-size:12px;\">[{num}]</sup>");
                        at++;
                        break;
                    }
                    default:
                        at = Math.Max(at + 1, stop);
                        break;
                }
            }
            return outSb.ToString();
        }

        private string WriteLinkOrImage(int at, int stop, in Node node)
        {
            var linkNode = chunk.Links[node.From];
            if (linkNode.Picture is { } pic)
            {
                var alt = linkNode.Kind == LinkKind.Embed ? linkNode.Label ?? "" : new PlainText(chunk, text).Of(at);
                if (imageResolver(pic) is { } asset)
                {
                    var wAttr = asset.PixelWidth is { } pw ? $" data-w=\"{pw}\"" : "";
                    var imgTag = $"<img src=\"{HtmlEscape(asset.Src)}\"{wAttr} style=\"max-width:100%;display:block;margin:12px auto;\" alt=\"{HtmlEscape(alt)}\">";
                    var cap = alt.Trim().Length == 0 ? "" : $"<p style=\"margin:4px 0 14px;text-align:center;font-size:13px;line-height:1.5;color:#7a7a7a;\">{HtmlEscape(alt)}</p>";
                    return imgTag + cap;
                }
                MissingImages.Add(pic);
                if (linkNode.Target.IsExternal)
                {
                    return $"<img src=\"{HtmlEscape(pic)}\" style=\"max-width:100%;display:block;margin:12px auto;\" alt=\"{HtmlEscape(alt)}\">";
                }
                return $"<span style=\"color:#888888;\">〔图片待补：{HtmlEscape(alt.Length == 0 ? pic : alt)}〕</span>";
            }

            if (linkNode.Kind is LinkKind.Wiki or LinkKind.Embed) return HtmlEscape(linkNode.Shown);

            var innerHtml = WalkInlines(at + 1, stop);
            var plainLabel = new PlainText(chunk, text).Of(at);
            var url = linkNode.Target.Url;
            if (!linkNode.Target.IsExternal || url.StartsWith('#')) return innerHtml;

            if (Uri.TryCreate(url, UriKind.Absolute, out var parsed) &&
                parsed.Host.Equals("mp.weixin.qq.com", StringComparison.OrdinalIgnoreCase))
            {
                var noFrag = url.Split('#', 2)[0];
                return $"<a href=\"{HtmlEscape(noFrag)}\" style=\"color:{palette.Accent};text-decoration:underline;\">{innerHtml}</a>";
            }

            if (!extIndexByUrl.TryGetValue(url, out var idx))
            {
                idx = extLinks.Count + 1;
                extIndexByUrl[url] = idx;
                extLinks.Add((plainLabel, url));
            }
            return $"<span style=\"border-bottom:1px dashed {palette.Accent};\">{innerHtml}</span><sup style=\"color:{palette.Accent};font-size:12px;\">[{idx}]</sup>";
        }

        private int? RegisterFootnote(string name)
        {
            if (footnoteMap.TryGetValue(name, out var existing)) return existing;
            for (var cIdx = 0; cIdx < doc.Chunks.Length; cIdx++)
            {
                var ch = doc.Chunks[cIdx];
                for (var nIdx = 0; nIdx < ch.Nodes.Count; nIdx++)
                {
                    if (ch.Nodes[nIdx].Kind == NodeKind.Footnote && Fold.Same(ch.Names[ch.Nodes[nIdx].From], name))
                    {
                        var num = footnoteOrder.Count + 1;
                        footnoteMap[name] = num;
                        footnoteOrder.Add((name, cIdx, nIdx));
                        return num;
                    }
                }
            }
            return null;
        }

        private bool JoinsCjk(int at)
        {
            if (at <= 0 || at + 1 >= chunk.Nodes.Count) return false;
            if (chunk.Nodes[at - 1].Kind != NodeKind.Text || chunk.Nodes[at + 1].Kind != NodeKind.Text) return false;
            var left = WordsOf(chunk.Nodes[at - 1]);
            var right = WordsOf(chunk.Nodes[at + 1]);
            if (left.Length == 0 || right.Length == 0) return false;
            var lc = Graphemes.CodeBefore(left, left.Length);
            var rc = Graphemes.Code(right, 0);
            return Letter.JoinsWithoutSpace(lc) && Letter.JoinsWithoutSpace(rc);
        }
    }

    public static string RenderZhihuHtml(
        string markdown,
        Func<string, string?>? imageUrlResolver = null)
    {
        var doc = new Document(markdown);
        var resolveImg = imageUrlResolver ?? (s => s);
        var outSb = new StringBuilder();
        var skippedH1 = false;

        for (var cIdx = 0; cIdx < doc.Chunks.Length; cIdx++)
        {
            var chunk = doc.Chunks[cIdx];
            var text = doc.Local(cIdx);
            string WordsOf(in Node n) => chunk.Read(n, text).Text(0, chunk.Read(n, text).Count);

            string WalkInlines(int from, int to)
            {
                var sb = new StringBuilder();
                var at = from;
                while (at < to)
                {
                    var n = chunk.Nodes[at];
                    var stop = n.Stop;
                    switch (n.Kind)
                    {
                        case NodeKind.Text or NodeKind.Escape: sb.Append(HtmlEscape(WordsOf(n))); at++; break;
                        case NodeKind.SoftBreak: sb.Append(' '); at++; break;
                        case NodeKind.HardBreak: sb.Append("<br>"); at++; break;
                        case NodeKind.CodeSpan: sb.Append($"<code>{HtmlEscape(WordsOf(n))}</code>"); at++; break;
                        case NodeKind.MathSpan or NodeKind.DisplaySpan:
                        {
                            var tex = WordsOf(n).Trim();
                            var enc = Uri.EscapeDataString(tex);
                            sb.Append($"<img src=\"https://www.zhihu.com/equation?tex={enc}\" alt=\"{HtmlEscape(tex)}\" eeimg=\"1\" class=\"Formula-image\" data-eeimg=\"true\">");
                            at++;
                            break;
                        }
                        case NodeKind.Strong: sb.Append($"<b>{WalkInlines(at + 1, stop)}</b>"); at = stop; break;
                        case NodeKind.Emphasis: sb.Append($"<i>{WalkInlines(at + 1, stop)}</i>"); at = stop; break;
                        case NodeKind.Strike: sb.Append($"<s>{WalkInlines(at + 1, stop)}</s>"); at = stop; break;
                        case NodeKind.Highlight: sb.Append($"<b>{WalkInlines(at + 1, stop)}</b>"); at = stop; break;
                        case NodeKind.Link:
                        {
                            var ln = chunk.Links[n.From];
                            if (ln.Picture is { } pic)
                            {
                                var alt = ln.Kind == LinkKind.Embed ? ln.Label ?? "" : new PlainText(chunk, text).Of(at);
                                var src = resolveImg(pic) ?? pic;
                                if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                                    sb.Append($"<figure><img src=\"{HtmlEscape(src)}\" alt=\"{HtmlEscape(alt)}\"></figure>");
                            }
                            else if (ln.Kind is LinkKind.Wiki or LinkKind.Embed)
                            {
                                sb.Append(HtmlEscape(ln.Shown));
                            }
                            else if (ln.Target.IsExternal)
                            {
                                sb.Append($"<a href=\"{HtmlEscape(ln.Target.Url)}\">{WalkInlines(at + 1, stop)}</a>");
                            }
                            else
                            {
                                sb.Append(WalkInlines(at + 1, stop));
                            }
                            at = stop;
                            break;
                        }
                        default:
                            at = Math.Max(at + 1, stop);
                            break;
                    }
                }
                return sb.ToString();
            }

            string WalkBlocks(int from, int to)
            {
                var sb = new StringBuilder();
                var at = from;
                while (at < to)
                {
                    var n = chunk.Nodes[at];
                    var stop = n.Stop;
                    switch (n.Kind)
                    {
                        case NodeKind.Heading:
                            if (n.Detail == 1 && !skippedH1) { skippedH1 = true; at = stop; break; }
                            var hTag = n.Detail <= 2 ? "h2" : "h3";
                            sb.Append($"<{hTag}>{WalkInlines(at + 1, stop)}</{hTag}>");
                            at = stop;
                            break;
                        case NodeKind.Paragraph:
                            if (chunk.IsFormula(at))
                            {
                                var tex = WordsOf(chunk.Nodes[at + 1]).Trim();
                                var enc = Uri.EscapeDataString(tex);
                                sb.Append($"<p><img src=\"https://www.zhihu.com/equation?tex={enc}\" alt=\"{HtmlEscape(tex)}\" eeimg=\"1\" class=\"Formula-image\" data-eeimg=\"true\"></p>");
                            }
                            else
                            {
                                sb.Append($"<p>{WalkInlines(at + 1, stop)}</p>");
                            }
                            at = stop;
                            break;
                        case NodeKind.List:
                        {
                            var d = n.Start;
                            while (d < text.Count && char.IsAsciiDigit(text[d])) d++;
                            var tag = d > n.Start ? "ol" : "ul";
                            sb.Append($"<{tag}>");
                            var item = at + 1;
                            while (item < stop)
                            {
                                var iNode = chunk.Nodes[item];
                                var pfx = iNode.Kind == NodeKind.Task ? (iNode.Detail != 0 ? "☑ " : "☐ ") : "";
                                sb.Append($"<li>{pfx}{WalkBlocks(item + 1, iNode.Stop)}</li>");
                                item = iNode.Stop;
                            }
                            sb.Append($"</{tag}>");
                            at = stop;
                            break;
                        }
                        case NodeKind.Quote or NodeKind.Callout:
                            sb.Append($"<blockquote>{WalkBlocks(at + 1, stop)}</blockquote>");
                            at = stop;
                            break;
                        case NodeKind.Code or NodeKind.Indented or NodeKind.Diagram:
                        {
                            var lang = n.Kind == NodeKind.Code ? ReadCodeFenceInfo(n, text).Lang : "";
                            var cls = lang.Length == 0 ? "" : $" class=\"language-{HtmlEscape(lang)}\"";
                            sb.Append($"<pre><code{cls}>{HtmlEscape(WordsOf(n))}</code></pre>");
                            at = stop;
                            break;
                        }
                        case NodeKind.Math:
                        {
                            var tex = WordsOf(n).Trim();
                            var enc = Uri.EscapeDataString(tex);
                            sb.Append($"<p><img src=\"https://www.zhihu.com/equation?tex={enc}\" alt=\"{HtmlEscape(tex)}\" eeimg=\"1\" class=\"Formula-image\" data-eeimg=\"true\"></p>");
                            at = stop;
                            break;
                        }
                        case NodeKind.Table:
                        {
                            sb.Append("<table><tbody>");
                            var r = at + 1;
                            while (r < stop)
                            {
                                sb.Append("<tr>");
                                var isHead = chunk.Nodes[r].Kind == NodeKind.HeadRow;
                                var c = r + 1;
                                while (c < chunk.Nodes[r].Stop)
                                {
                                    var ct = isHead ? "th" : "td";
                                    sb.Append($"<{ct}>{WalkInlines(c + 1, chunk.Nodes[c].Stop)}</{ct}>");
                                    c = chunk.Nodes[c].Stop;
                                }
                                sb.Append("</tr>");
                                r = chunk.Nodes[r].Stop;
                            }
                            sb.Append("</tbody></table>");
                            at = stop;
                            break;
                        }
                        case NodeKind.Rule:
                            sb.Append("<hr>");
                            at = Math.Max(at + 1, stop);
                            break;
                        default:
                            at = Math.Max(at + 1, stop);
                            break;
                    }
                }
                return sb.ToString();
            }

            outSb.Append(WalkBlocks(0, chunk.Nodes.Count));
        }
        return outSb.ToString();
    }

    public static string RenderStandardMarkdown(
        string markdown,
        Func<string, string?>? imageUrlResolver = null)
    {
        var doc = new Document(markdown);
        var resolveImg = imageUrlResolver ?? (s => s);
        var pieces = new List<string>();

        for (var cIdx = 0; cIdx < doc.Chunks.Length; cIdx++)
        {
            var chunk = doc.Chunks[cIdx];
            var text = doc.Local(cIdx);
            string WordsOf(in Node n) => chunk.Read(n, text).Text(0, chunk.Read(n, text).Count);

            string WalkInlines(int from, int to)
            {
                var sb = new StringBuilder();
                var at = from;
                while (at < to)
                {
                    var n = chunk.Nodes[at];
                    var stop = n.Stop;
                    switch (n.Kind)
                    {
                        case NodeKind.Text or NodeKind.Escape: sb.Append(WordsOf(n)); at++; break;
                        case NodeKind.SoftBreak: sb.Append('\n'); at++; break;
                        case NodeKind.HardBreak: sb.Append("  \n"); at++; break;
                        case NodeKind.CodeSpan: sb.Append($"`{WordsOf(n)}`"); at++; break;
                        case NodeKind.MathSpan: sb.Append($"${WordsOf(n)}$"); at++; break;
                        case NodeKind.DisplaySpan: sb.Append($"$${WordsOf(n)}$$"); at++; break;
                        case NodeKind.Strong: sb.Append($"**{WalkInlines(at + 1, stop)}**"); at = stop; break;
                        case NodeKind.Emphasis: sb.Append($"*{WalkInlines(at + 1, stop)}*"); at = stop; break;
                        case NodeKind.Strike: sb.Append($"~~{WalkInlines(at + 1, stop)}~~"); at = stop; break;
                        case NodeKind.Highlight: sb.Append($"**{WalkInlines(at + 1, stop)}**"); at = stop; break;
                        case NodeKind.Link:
                        {
                            var ln = chunk.Links[n.From];
                            if (ln.Picture is { } pic)
                            {
                                var alt = ln.Kind == LinkKind.Embed ? ln.Label ?? "" : new PlainText(chunk, text).Of(at);
                                var u = resolveImg(pic) ?? pic;
                                sb.Append($"![{alt}]({u})");
                            }
                            else if (ln.Kind is LinkKind.Wiki or LinkKind.Embed)
                            {
                                sb.Append(ln.Shown);
                            }
                            else if (ln.Target.IsExternal)
                            {
                                sb.Append($"[{WalkInlines(at + 1, stop)}]({ln.Target.Url})");
                            }
                            else
                            {
                                sb.Append(WalkInlines(at + 1, stop));
                            }
                            at = stop;
                            break;
                        }
                        default:
                            at = Math.Max(at + 1, stop);
                            break;
                    }
                }
                return sb.ToString();
            }

            string? WalkBlock(int at)
            {
                var n = chunk.Nodes[at];
                var stop = n.Stop;
                switch (n.Kind)
                {
                    case NodeKind.Heading:
                        return $"{new string('#', Math.Max(1, (int)n.Detail))} {WalkInlines(at + 1, stop)}";
                    case NodeKind.Paragraph:
                        return chunk.IsFormula(at) ? $"$$\n{WordsOf(chunk.Nodes[at + 1])}\n$$" : WalkInlines(at + 1, stop);
                    case NodeKind.List:
                    {
                        var d = n.Start;
                        while (d < text.Count && char.IsAsciiDigit(text[d])) d++;
                        int? num = int.TryParse(text.Text(n.Start, d), NumberStyles.None, CultureInfo.InvariantCulture, out var pn) ? pn : null;
                        var lines = new List<string>();
                        var item = at + 1;
                        while (item < stop)
                        {
                            var iNode = chunk.Nodes[item];
                            var pfx = iNode.Kind == NodeKind.Task
                                ? (iNode.Detail != 0 ? "- [x] " : "- [ ] ")
                                : num is { } curN ? $"{curN}. " : "- ";
                            if (num is { } cn) num = cn + 1;
                            var subParts = new List<string>();
                            var sub = item + 1;
                            while (sub < iNode.Stop)
                            {
                                if (WalkBlock(sub) is { } s) subParts.Add(s);
                                sub = chunk.Nodes[sub].Stop;
                            }
                            lines.Add(pfx + string.Join("\n  ", subParts));
                            item = iNode.Stop;
                        }
                        return string.Join('\n', lines);
                    }
                    case NodeKind.Quote or NodeKind.Callout:
                    {
                        var inner = new List<string>();
                        var sub = at + 1;
                        while (sub < stop)
                        {
                            if (chunk.Nodes[sub].Kind == NodeKind.CalloutTitle)
                                inner.Add($"**{WalkInlines(sub + 1, chunk.Nodes[sub].Stop)}**");
                            else if (WalkBlock(sub) is { } s)
                                inner.Add(s);
                            sub = chunk.Nodes[sub].Stop;
                        }
                        return string.Join('\n', string.Join("\n\n", inner).Split('\n').Select(l => $"> {l}"));
                    }
                    case NodeKind.Code or NodeKind.Indented or NodeKind.Diagram:
                    {
                        var lang = n.Kind == NodeKind.Code ? ReadCodeFenceInfo(n, text).Lang : n.Kind == NodeKind.Diagram ? "mermaid" : "";
                        var body = WordsOf(n);
                        var clean = body.EndsWith('\n') ? body[..^1] : body;
                        return $"```{lang}\n{clean}\n```";
                    }
                    case NodeKind.Math:
                    {
                        var body = WordsOf(n);
                        var clean = body.EndsWith('\n') ? body[..^1] : body;
                        return $"$$\n{clean}\n$$";
                    }
                    case NodeKind.Table:
                    {
                        var rows = new List<List<string>>();
                        var r = at + 1;
                        while (r < stop)
                        {
                            var cells = new List<string>();
                            var c = r + 1;
                            while (c < chunk.Nodes[r].Stop)
                            {
                                cells.Add(WalkInlines(c + 1, chunk.Nodes[c].Stop).Replace("|", "\\|", StringComparison.Ordinal));
                                c = chunk.Nodes[c].Stop;
                            }
                            rows.Add(cells);
                            r = chunk.Nodes[r].Stop;
                        }
                        if (rows.Count == 0) return null;
                        var cols = rows.Max(r0 => r0.Count);
                        var outRows = new List<string>
                        {
                            "| " + string.Join(" | ", rows[0]) + " |",
                            "| " + string.Join(" | ", Enumerable.Repeat("---", cols)) + " |",
                        };
                        foreach (var r0 in rows.Skip(1)) outRows.Add("| " + string.Join(" | ", r0) + " |");
                        return string.Join('\n', outRows);
                    }
                    case NodeKind.Rule:
                        return "---";
                    default:
                        return null;
                }
            }

            var at = 0;
            while (at < chunk.Nodes.Count)
            {
                if (WalkBlock(at) is { Length: > 0 } s) pieces.Add(s);
                at = Math.Max(at + 1, chunk.Nodes[at].Stop);
            }
        }
        return string.Join("\n\n", pieces);
    }

    public static XiaohongshuRenderedPost RenderXiaohongshu(string markdown, string fallbackTitle = "")
    {
        var doc = new Document(markdown);
        var analysis = Analysis.Analyze(markdown);
        var title = (analysis.Title ?? fallbackTitle).Trim();
        var paragraphs = new List<string>();
        var skippedH1 = false;

        for (var cIdx = 0; cIdx < doc.Chunks.Length; cIdx++)
        {
            var chunk = doc.Chunks[cIdx];
            var text = doc.Local(cIdx);
            var plain = new PlainText(chunk, text);
            string WordsOf(in Node n) => chunk.Read(n, text).Text(0, chunk.Read(n, text).Count);

            void CollectBlocks(int from, int to)
            {
                var at = from;
                while (at < to)
                {
                    var n = chunk.Nodes[at];
                    var stop = n.Stop;
                    switch (n.Kind)
                    {
                        case NodeKind.Heading:
                            if (n.Detail == 1 && !skippedH1) { skippedH1 = true; at = stop; break; }
                            var hText = plain.Of(at).Trim();
                            if (hText.Length > 0) paragraphs.Add($"【{hText}】");
                            at = stop;
                            break;
                        case NodeKind.Paragraph:
                        {
                            var p = PlainInlineWithUrls(chunk, text, at + 1, stop).Trim();
                            if (p.Length > 0) paragraphs.Add(p);
                            at = stop;
                            break;
                        }
                        case NodeKind.List:
                        {
                            var d = n.Start;
                            while (d < text.Count && char.IsAsciiDigit(text[d])) d++;
                            int? num = int.TryParse(text.Text(n.Start, d), NumberStyles.None, CultureInfo.InvariantCulture, out var pn) ? pn : null;
                            var lines = new List<string>();
                            var item = at + 1;
                            while (item < stop)
                            {
                                var iNode = chunk.Nodes[item];
                                var marker = iNode.Kind == NodeKind.Task
                                    ? (iNode.Detail != 0 ? "☑ " : "☐ ")
                                    : num is { } cn ? $"{cn}. " : "• ";
                                if (num is { } cn2) num = cn2 + 1;
                                var itemTxt = plain.Of(item).Trim();
                                if (itemTxt.Length > 0) lines.Add(marker + itemTxt);
                                item = iNode.Stop;
                            }
                            if (lines.Count > 0) paragraphs.Add(string.Join('\n', lines));
                            at = stop;
                            break;
                        }
                        case NodeKind.Quote or NodeKind.Callout:
                        {
                            var q = plain.Of(at).Trim();
                            if (q.Length > 0) paragraphs.Add($"「{q}」");
                            at = stop;
                            break;
                        }
                        case NodeKind.Code or NodeKind.Indented or NodeKind.Math:
                        {
                            var c = WordsOf(n).Trim();
                            if (c.Length > 0) paragraphs.Add(c);
                            at = stop;
                            break;
                        }
                        case NodeKind.Table:
                        {
                            var t = plain.Of(at).Trim();
                            if (t.Length > 0) paragraphs.Add(t);
                            at = stop;
                            break;
                        }
                        default:
                            at = Math.Max(at + 1, stop);
                            break;
                    }
                }
            }
            CollectBlocks(0, chunk.Nodes.Count);
        }

        var bodyText = string.Join("\n\n", paragraphs);
        var count = bodyText.EnumerateRunes().Count(r => !Rune.IsWhiteSpace(r));
        return new XiaohongshuRenderedPost(title, bodyText, count);
    }

    private static string PlainInlineWithUrls(Chunk chunk, Units text, int from, int to)
    {
        var sb = new StringBuilder();
        var at = from;
        while (at < to)
        {
            var n = chunk.Nodes[at];
            var stop = n.Stop;
            string W() => chunk.Read(n, text).Text(0, chunk.Read(n, text).Count);
            switch (n.Kind)
            {
                case NodeKind.Text or NodeKind.Escape or NodeKind.CodeSpan or NodeKind.MathSpan or NodeKind.DisplaySpan:
                    sb.Append(W()); at++; break;
                case NodeKind.SoftBreak or NodeKind.HardBreak:
                    sb.Append(' '); at++; break;
                case NodeKind.Strong or NodeKind.Emphasis or NodeKind.Strike or NodeKind.Highlight:
                    sb.Append(PlainInlineWithUrls(chunk, text, at + 1, stop)); at = stop; break;
                case NodeKind.Link:
                {
                    var ln = chunk.Links[n.From];
                    if (ln.Picture is not null) { at = stop; break; }
                    if (ln.Kind is LinkKind.Wiki or LinkKind.Embed) sb.Append(ln.Shown);
                    else
                    {
                        var label = PlainInlineWithUrls(chunk, text, at + 1, stop);
                        if (ln.Target.IsExternal && ln.Target.Url.Length > 0 && label != ln.Target.Url)
                            sb.Append($"{label}（{ln.Target.Url}）");
                        else sb.Append(label);
                    }
                    at = stop;
                    break;
                }
                default:
                    at = Math.Max(at + 1, stop);
                    break;
            }
        }
        return sb.ToString();
    }
}

// MARK: - Word (.docx / ISO 29500 Strict OOXML) XML 部件写出器

public sealed record DocxImageSlot(string RelId, string MediaFileName, string TargetPath, int WidthEmu, int HeightEmu);

public sealed record DocxXmlPackageDraft(
    string Title,
    IReadOnlyDictionary<string, string> XmlParts,
    IReadOnlyList<DocxImageSlot> Images,
    IReadOnlyList<string> Warnings);

public static class DocxXmlWriter
{
    private const string NsW = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string NsR = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string NsM = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    private const string NsWp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private const string NsA = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string NsPic = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private const string NsW14 = "http://schemas.microsoft.com/office/word/2010/wordml";

    public static DocxXmlPackageDraft Write(
        string markdown,
        string title = "未命名",
        string author = "Markio",
        string createdIso = "2026-12-24T00:00:00Z",
        Func<string, (string Ext, int WidthEmu, int HeightEmu)?>? imageSizer = null)
    {
        var doc = new Document(markdown);
        var analysis = Analysis.Analyze(markdown);
        var effectiveTitle = (analysis.Title ?? title).Trim();
        var pen = new DocxPen(doc, imageSizer ?? (_ => null));
        var bodyXml = pen.WriteBody();
        var footnotesXml = pen.WriteFootnotesPart();

        var docXml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            $"<w:document xmlns:w=\"{NsW}\" xmlns:r=\"{NsR}\" xmlns:m=\"{NsM}\" xmlns:wp=\"{NsWp}\" xmlns:a=\"{NsA}\" xmlns:pic=\"{NsPic}\" xmlns:w14=\"{NsW14}\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" mc:Ignorable=\"w14\">" +
            $"<w:body>{bodyXml}<w:sectPr><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"720\" w:footer=\"720\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>";

        var parts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["word/document.xml"] = docXml,
            ["word/styles.xml"] = BuildStylesXml(),
            ["word/numbering.xml"] = pen.WriteNumberingXml(),
            ["word/settings.xml"] = BuildSettingsXml(),
            ["docProps/core.xml"] = BuildCorePropsXml(effectiveTitle, author, createdIso),
            ["_rels/.rels"] = BuildRootRelsXml(),
            ["word/_rels/document.xml.rels"] = pen.WriteDocumentRelsXml(footnotesXml is not null),
        };
        if (footnotesXml is not null)
        {
            parts["word/footnotes.xml"] = footnotesXml;
            if (pen.WriteFootnotesRelsXml() is { } fnRels) parts["word/_rels/footnotes.xml.rels"] = fnRels;
        }
        parts["[Content_Types].xml"] = BuildContentTypesXml(footnotesXml is not null, [.. pen.Images.Select(i => i.MediaFileName)]);
        return new DocxXmlPackageDraft(effectiveTitle, parts, pen.Images, pen.Warnings);
    }

    private static string BuildRootRelsXml() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/>" +
        "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>" +
        "</Relationships>";

    private static string BuildCorePropsXml(string title, string author, string isoDate) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
        $"<dc:title>{FormulaOmmlWriter.XmlSafe(title)}</dc:title>" +
        $"<dc:creator>{FormulaOmmlWriter.XmlSafe(author)}</dc:creator>" +
        $"<dcterms:created xsi:type=\"dcterms:W3CDTF\">{FormulaOmmlWriter.XmlSafe(isoDate)}</dcterms:created>" +
        $"<dcterms:modified xsi:type=\"dcterms:W3CDTF\">{FormulaOmmlWriter.XmlSafe(isoDate)}</dcterms:modified>" +
        "</cp:coreProperties>";

    private static string BuildSettingsXml() =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        $"<w:settings xmlns:w=\"{NsW}\" xmlns:m=\"{NsM}\">" +
        "<m:mathPr><m:mathFont m:val=\"Cambria Math\"/><m:brkBin m:val=\"before\"/><m:smallFrac m:val=\"0\"/><m:dispDef/><m:lMargin m:val=\"0\"/><m:rMargin m:val=\"0\"/><m:defJc m:val=\"centerGroup\"/><m:wrapIndent m:val=\"1440\"/><m:intLim m:val=\"subSup\"/><m:naryLim m:val=\"undOvr\"/></m:mathPr>" +
        "<w:characterSpacingControl w:val=\"compressPunctuation\"/>" +
        "<w:compat><w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"15\"/></w:compat>" +
        "</w:settings>";

    private static string BuildContentTypesXml(bool hasFootnotes, IReadOnlyList<string> mediaFiles)
    {
        var exts = new SortedSet<string>(mediaFiles.Select(f => f[(f.LastIndexOf('.') + 1)..].ToLowerInvariant()), StringComparer.Ordinal);
        var defaults = new StringBuilder();
        defaults.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
        defaults.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
        foreach (var ext in exts)
        {
            var mime = ext switch
            {
                "png" => "image/png",
                "jpg" or "jpeg" => "image/jpeg",
                "gif" => "image/gif",
                "webp" => "image/webp",
                "bmp" => "image/bmp",
                "svg" => "image/svg+xml",
                _ => "application/octet-stream",
            };
            defaults.Append($"<Default Extension=\"{ext}\" ContentType=\"{mime}\"/>");
        }
        var fnPart = hasFootnotes ? "<Override PartName=\"/word/footnotes.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footnotes+xml\"/>" : "";
        return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            $"{defaults}" +
            "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>" +
            "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>" +
            "<Override PartName=\"/word/numbering.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml\"/>" +
            "<Override PartName=\"/word/settings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml\"/>" +
            "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>" +
            $"{fnPart}</Types>";
    }

    private static string BuildStylesXml()
    {
        (int, int, int, int)[] specs = [(1, 44, 360, 160), (2, 32, 280, 120), (3, 28, 240, 80), (4, 24, 200, 60), (5, 22, 160, 40), (6, 21, 120, 40)];
        var headingXml = new StringBuilder();
        foreach (var (lv, sz, before, after) in specs)
        {
            headingXml.Append($"<w:style w:type=\"paragraph\" w:styleId=\"heading{lv}\"><w:name w:val=\"heading {lv}\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:qFormat/>")
                .Append($"<w:pPr><w:keepNext/><w:keepLines/><w:spacing w:before=\"{before}\" w:after=\"{after}\"/><w:outlineLvl w:val=\"{lv - 1}\"/></w:pPr>")
                .Append($"<w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:eastAsia=\"黑体\"/><w:b/><w:bCs/><w:sz w:val=\"{sz}\"/><w:szCs w:val=\"{sz}\"/></w:rPr></w:style>");
        }
        return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            $"<w:styles xmlns:w=\"{NsW}\">" +
            "<w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Times New Roman\" w:hAnsi=\"Times New Roman\" w:eastAsia=\"宋体\" w:cs=\"Times New Roman\"/><w:sz w:val=\"24\"/><w:szCs w:val=\"24\"/><w:lang w:val=\"en-US\" w:eastAsia=\"zh-CN\"/></w:rPr></w:rPrDefault>" +
            "<w:pPrDefault><w:pPr><w:kinsoku/><w:wordWrap/><w:overflowPunct/><w:autoSpaceDE/><w:autoSpaceDN/><w:spacing w:after=\"160\" w:line=\"360\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>" +
            "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:qFormat/></w:style>" +
            $"{headingXml}" +
            "<w:style w:type=\"paragraph\" w:styleId=\"Quote\"><w:name w:val=\"Quote\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:pBdr><w:left w:val=\"single\" w:sz=\"18\" w:space=\"12\" w:color=\"9CA3AF\"/></w:pBdr><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F9FAFB\"/><w:ind w:left=\"360\" w:right=\"180\"/></w:pPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:styleId=\"CodeBlock\"><w:name w:val=\"Code Block\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:pBdr><w:top w:val=\"single\" w:sz=\"4\" w:space=\"6\" w:color=\"E5E7EB\"/><w:left w:val=\"single\" w:sz=\"4\" w:space=\"8\" w:color=\"E5E7EB\"/><w:bottom w:val=\"single\" w:sz=\"4\" w:space=\"6\" w:color=\"E5E7EB\"/><w:right w:val=\"single\" w:sz=\"4\" w:space=\"8\" w:color=\"E5E7EB\"/></w:pBdr><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F3F4F6\"/><w:spacing w:after=\"0\" w:line=\"280\" w:lineRule=\"auto\"/></w:pPr><w:rPr><w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\" w:eastAsia=\"宋体\"/><w:sz w:val=\"20\"/><w:szCs w:val=\"20\"/><w:noProof/></w:rPr></w:style>" +
            "<w:style w:type=\"character\" w:styleId=\"Hyperlink\"><w:name w:val=\"Hyperlink\"/><w:rPr><w:color w:val=\"0563C1\"/><w:u w:val=\"single\"/></w:rPr></w:style>" +
            "<w:style w:type=\"character\" w:styleId=\"HTMLCode\"><w:name w:val=\"HTML Code\"/><w:rPr><w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\" w:eastAsia=\"宋体\"/><w:sz w:val=\"21\"/><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F3F4F6\"/></w:rPr></w:style>" +
            "<w:style w:type=\"character\" w:styleId=\"FootnoteReference\"><w:name w:val=\"footnote reference\"/><w:rPr><w:vertAlign w:val=\"superscript\"/></w:rPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:styleId=\"FootnoteText\"><w:name w:val=\"footnote text\"/><w:basedOn w:val=\"Normal\"/><w:pPr><w:spacing w:after=\"60\" w:line=\"260\" w:lineRule=\"auto\"/></w:pPr><w:rPr><w:sz w:val=\"20\"/><w:szCs w:val=\"20\"/></w:rPr></w:style>" +
            "<w:style w:type=\"table\" w:styleId=\"TableGrid\"><w:name w:val=\"Table Grid\"/><w:tblPr><w:tblBorders><w:top w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"D1D5DB\"/><w:left w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"D1D5DB\"/><w:bottom w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"D1D5DB\"/><w:right w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"D1D5DB\"/><w:insideH w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"E5E7EB\"/><w:insideV w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"E5E7EB\"/></w:tblBorders><w:tblCellMar><w:top w:w=\"100\" w:type=\"dxa\"/><w:left w:w=\"140\" w:type=\"dxa\"/><w:bottom w:w=\"100\" w:type=\"dxa\"/><w:right w:w=\"140\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr></w:style>" +
            "</w:styles>";
    }

    private readonly record struct RunStyle(
        string? RStyle = null,
        bool Bold = false,
        bool Italic = false,
        bool Strike = false,
        bool Highlight = false,
        bool EastAsiaHint = false)
    {
        public string Xml
        {
            get
            {
                var tags = new StringBuilder();
                if (RStyle is not null) tags.Append($"<w:rStyle w:val=\"{RStyle}\"/>");
                if (EastAsiaHint) tags.Append("<w:rFonts w:eastAsia=\"宋体\" w:hint=\"eastAsia\"/>");
                if (Bold) tags.Append("<w:b/><w:bCs/>");
                if (Italic) tags.Append("<w:i/><w:iCs/>");
                if (Strike) tags.Append("<w:strike/>");
                if (Highlight) tags.Append("<w:highlight w:val=\"yellow\"/>");
                return tags.Length == 0 ? "" : $"<w:rPr>{tags}</w:rPr>";
            }
        }
    }

    private sealed class DocxPen(Document doc, Func<string, (string Ext, int WidthEmu, int HeightEmu)?> imageSizer)
    {
        private Chunk chunk = new();
        private Units text;
        private int nextRelNumber = 10;
        private int nextDocPrId = 1;
        private int nextNumId = 2;
        private int nextBookmarkId = 1;
        private bool inFootnoteMode;

        public List<(string RelId, string Url)> Hyperlinks { get; } = [];
        public List<(string RelId, string Url)> FootnoteHyperlinks { get; } = [];
        public List<DocxImageSlot> Images { get; } = [];
        public List<string> Warnings { get; } = [];
        private readonly List<(int NumId, int Start)> orderedNums = [];
        private readonly List<(int Id, string Name, int ChunkIdx, int NodeIdx)> footnoteOrder = [];
        private readonly HashSet<int> footnoteEmittedRef = [];

        private void Enter(int idx)
        {
            chunk = doc.Chunks[idx];
            text = doc.Local(idx);
        }

        private string WordsOf(in Node n) => chunk.Read(n, text).Text(0, chunk.Read(n, text).Count);

        public string WriteBody()
        {
            var sb = new StringBuilder();
            for (var cIdx = 0; cIdx < doc.Chunks.Length; cIdx++)
            {
                Enter(cIdx);
                sb.Append(WalkBlocks(0, chunk.Nodes.Count, listNumId: null, listLevel: 0, quoteDepth: 0));
            }
            if (sb.Length == 0) sb.Append("<w:p/>");
            return sb.ToString();
        }

        public string? WriteFootnotesPart()
        {
            if (footnoteOrder.Count == 0) return null;
            inFootnoteMode = true;
            var fnItems = new StringBuilder();
            fnItems.Append("<w:footnote w:type=\"separator\" w:id=\"-1\"><w:p><w:r><w:separator/></w:r></w:p></w:footnote>");
            fnItems.Append("<w:footnote w:type=\"continuationSeparator\" w:id=\"0\"><w:p><w:r><w:continuationSeparator/></w:r></w:p></w:footnote>");
            var cursor = 0;
            while (cursor < footnoteOrder.Count)
            {
                var (fid, _, cIdx, nIdx) = footnoteOrder[cursor];
                Enter(cIdx);
                var stop = chunk.Nodes[nIdx].Stop;
                var inner = new StringBuilder();
                var at = nIdx + 1;
                var firstPara = true;
                while (at < stop)
                {
                    var n = chunk.Nodes[at];
                    if (n.Kind == NodeKind.Paragraph)
                    {
                        var refMark = firstPara ? "<w:r><w:rPr><w:rStyle w:val=\"FootnoteReference\"/></w:rPr><w:footnoteRef/></w:r><w:r><w:t xml:space=\"preserve\"> </w:t></w:r>" : "";
                        firstPara = false;
                        inner.Append($"<w:p>{MakePPr(pStyle: "FootnoteText")}{refMark}{WalkInlines(at + 1, n.Stop, new RunStyle())}</w:p>");
                    }
                    at = n.Stop;
                }
                if (inner.Length == 0) inner.Append($"<w:p>{MakePPr(pStyle: "FootnoteText")}</w:p>");
                fnItems.Append($"<w:footnote w:id=\"{fid}\">{inner}</w:footnote>");
                cursor++;
            }
            inFootnoteMode = false;
            return $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:footnotes xmlns:w=\"{NsW}\" xmlns:r=\"{NsR}\" xmlns:m=\"{NsM}\">{fnItems}</w:footnotes>";
        }

        public string WriteNumberingXml()
        {
            var abs = new StringBuilder();
            var nums = new StringBuilder();

            abs.Append("<w:abstractNum w:abstractNumId=\"1\"><w:multiLevelType w:val=\"hybridMultilevel\"/>");
            string[] bullets = ["•", "◦", "▪"];
            for (var lv = 0; lv <= 8; lv++)
            {
                var b = bullets[lv % bullets.Length];
                var left = (lv + 1) * 420;
                abs.Append($"<w:lvl w:ilvl=\"{lv}\"><w:start w:val=\"1\"/><w:numFmt w:val=\"bullet\"/><w:lvlText w:val=\"{b}\"/><w:lvlJc w:val=\"left\"/><w:pPr><w:ind w:left=\"{left}\" w:hanging=\"240\"/></w:pPr></w:lvl>");
            }
            abs.Append("</w:abstractNum>");
            nums.Append("<w:num w:numId=\"1\"><w:abstractNumId w:val=\"1\"/></w:num>");

            foreach (var (numId, startVal) in orderedNums)
            {
                abs.Append($"<w:abstractNum w:abstractNumId=\"{numId}\"><w:multiLevelType w:val=\"hybridMultilevel\"/>");
                for (var lv = 0; lv <= 8; lv++)
                {
                    var s = lv == 0 ? startVal : 1;
                    var left = (lv + 1) * 420;
                    abs.Append($"<w:lvl w:ilvl=\"{lv}\"><w:start w:val=\"{s}\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%{lv + 1}.\"/><w:lvlJc w:val=\"left\"/><w:pPr><w:ind w:left=\"{left}\" w:hanging=\"280\"/></w:pPr></w:lvl>");
                }
                abs.Append("</w:abstractNum>");
                nums.Append($"<w:num w:numId=\"{numId}\"><w:abstractNumId w:val=\"{numId}\"/></w:num>");
            }

            return $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:numbering xmlns:w=\"{NsW}\">{abs}{nums}</w:numbering>";
        }

        public string WriteDocumentRelsXml(bool hasFootnotes)
        {
            var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            sb.Append("<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            sb.Append("<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering\" Target=\"numbering.xml\"/>");
            sb.Append("<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings\" Target=\"settings.xml\"/>");
            if (hasFootnotes) sb.Append("<Relationship Id=\"rId4\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footnotes\" Target=\"footnotes.xml\"/>");
            foreach (var (rid, url) in Hyperlinks)
                sb.Append($"<Relationship Id=\"{rid}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"{FormulaOmmlWriter.XmlSafe(url)}\" TargetMode=\"External\"/>");
            foreach (var img in Images)
                sb.Append($"<Relationship Id=\"{img.RelId}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/{FormulaOmmlWriter.XmlSafe(img.MediaFileName)}\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        public string? WriteFootnotesRelsXml()
        {
            if (FootnoteHyperlinks.Count == 0) return null;
            var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            foreach (var (rid, url) in FootnoteHyperlinks)
                sb.Append($"<Relationship Id=\"{rid}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"{FormulaOmmlWriter.XmlSafe(url)}\" TargetMode=\"External\"/>");
            sb.Append("</Relationships>");
            return sb.ToString();
        }

        private static string MakePPr(
            string? pStyle = null,
            (int NumId, int Ilvl)? numPr = null,
            string? pBdrBottom = null,
            int? indLeft = null,
            string? jc = null)
        {
            var sb = new StringBuilder();
            if (pStyle is not null) sb.Append($"<w:pStyle w:val=\"{pStyle}\"/>");
            if (numPr is { } np)
            {
                var safeLv = Math.Clamp(np.Ilvl, 0, 8);
                sb.Append($"<w:numPr><w:ilvl w:val=\"{safeLv}\"/><w:numId w:val=\"{np.NumId}\"/></w:numPr>");
            }
            if (pBdrBottom is not null) sb.Append($"<w:pBdr>{pBdrBottom}</w:pBdr>");
            if (indLeft is { } il && il > 0) sb.Append($"<w:ind w:left=\"{il}\"/>");
            if (jc is not null) sb.Append($"<w:jc w:val=\"{jc}\"/>");
            return sb.Length == 0 ? "" : $"<w:pPr>{sb}</w:pPr>";
        }

        private string WalkBlocks(int from, int to, int? listNumId, int listLevel, int quoteDepth)
        {
            var outSb = new StringBuilder();
            var at = from;
            var basePStyle = quoteDepth > 0 ? "Quote" : null;
            var extraInd = quoteDepth > 1 ? (quoteDepth - 1) * 240 : (int?)null;

            while (at < to)
            {
                var n = chunk.Nodes[at];
                var stop = n.Stop;
                switch (n.Kind)
                {
                    case NodeKind.Heading:
                    {
                        var lv = Math.Clamp((int)n.Detail, 1, 6);
                        outSb.Append($"<w:p>{MakePPr(pStyle: $"heading{lv}")}{WalkInlines(at + 1, stop, new RunStyle())}</w:p>");
                        at = stop;
                        break;
                    }
                    case NodeKind.Paragraph:
                    {
                        if (chunk.IsFormula(at))
                        {
                            var tex = WordsOf(chunk.Nodes[at + 1]);
                            if (FormulaOmmlWriter.Render(tex, isDisplay: true) is { } omml) outSb.Append($"<w:p>{MakePPr(jc: "center")}{omml}</w:p>");
                            else outSb.Append($"<w:p>{MakePPr(pStyle: "CodeBlock")}{EmitTextRuns(tex, new RunStyle())}</w:p>");
                        }
                        else
                        {
                            var pPr = MakePPr(pStyle: basePStyle, numPr: listNumId is { } nid ? (nid, listLevel) : null, indLeft: extraInd);
                            outSb.Append($"<w:p>{pPr}{WalkInlines(at + 1, stop, new RunStyle())}</w:p>");
                        }
                        at = stop;
                        break;
                    }
                    case NodeKind.List:
                    {
                        var d = n.Start;
                        while (d < text.Count && char.IsAsciiDigit(text[d])) d++;
                        int numId;
                        if (int.TryParse(text.Text(n.Start, d), NumberStyles.None, CultureInfo.InvariantCulture, out var startNum))
                        {
                            numId = nextNumId++;
                            orderedNums.Add((numId, Math.Max(1, startNum)));
                        }
                        else numId = 1;

                        var item = at + 1;
                        while (item < stop)
                        {
                            var iNode = chunk.Nodes[item];
                            var isTask = iNode.Kind == NodeKind.Task;
                            var sub = item + 1;
                            var firstParaDone = false;
                            while (sub < iNode.Stop)
                            {
                                var sn = chunk.Nodes[sub];
                                if (sn.Kind == NodeKind.Paragraph && !chunk.IsFormula(sub) && !firstParaDone)
                                {
                                    firstParaDone = true;
                                    if (isTask)
                                    {
                                        var checkedVal = iNode.Detail != 0 ? "1" : "0";
                                        var glyph = iNode.Detail != 0 ? "☑" : "☐";
                                        var sdt = $"<w:sdt><w:sdtPr><w14:checkbox><w14:checked w14:val=\"{checkedVal}\"/><w14:checkedState w14:val=\"2612\" w14:font=\"MS Gothic\"/><w14:uncheckedState w14:val=\"2610\" w14:font=\"MS Gothic\"/></w14:checkbox></w:sdtPr><w:sdtContent><w:r><w:rPr><w:rFonts w:ascii=\"MS Gothic\" w:eastAsia=\"MS Gothic\" w:hAnsi=\"MS Gothic\"/></w:rPr><w:t>{glyph}</w:t></w:r></w:sdtContent></w:sdt><w:r><w:t xml:space=\"preserve\"> </w:t></w:r>";
                                        var pPr = MakePPr(pStyle: basePStyle, indLeft: (listLevel + 1) * 360);
                                        outSb.Append($"<w:p>{pPr}{sdt}{WalkInlines(sub + 1, sn.Stop, new RunStyle())}</w:p>");
                                    }
                                    else
                                    {
                                        var pPr = MakePPr(pStyle: basePStyle, numPr: (numId, listLevel));
                                        outSb.Append($"<w:p>{pPr}{WalkInlines(sub + 1, sn.Stop, new RunStyle())}</w:p>");
                                    }
                                }
                                else if (sn.Kind == NodeKind.List)
                                {
                                    outSb.Append(WalkBlocks(sub, sn.Stop, listNumId: null, listLevel: Math.Min(8, listLevel + 1), quoteDepth: quoteDepth));
                                }
                                else
                                {
                                    outSb.Append(WalkBlocks(sub, sn.Stop, listNumId: null, listLevel: listLevel, quoteDepth: quoteDepth));
                                }
                                sub = sn.Stop;
                            }
                            item = iNode.Stop;
                        }
                        at = stop;
                        break;
                    }
                    case NodeKind.Quote:
                        outSb.Append(WalkBlocks(at + 1, stop, listNumId: null, listLevel: listLevel, quoteDepth: quoteDepth + 1));
                        at = stop;
                        break;
                    case NodeKind.Callout:
                    {
                        var kindName = chunk.Names[n.From];
                        var bodyStart = at + 1;
                        string titleRuns;
                        if (bodyStart < stop && chunk.Nodes[bodyStart].Kind == NodeKind.CalloutTitle)
                        {
                            var ts = chunk.Nodes[bodyStart].Stop;
                            titleRuns = WalkInlines(bodyStart + 1, ts, new RunStyle(Bold: true));
                            bodyStart = ts;
                        }
                        else
                        {
                            titleRuns = EmitTextRuns(PublishTreeWriter.CalloutLabels.GetValueOrDefault(kindName, kindName), new RunStyle(Bold: true));
                        }
                        outSb.Append($"<w:p>{MakePPr(pStyle: "Quote")}{titleRuns}</w:p>");
                        outSb.Append(WalkBlocks(bodyStart, stop, listNumId: null, listLevel: listLevel, quoteDepth: quoteDepth + 1));
                        at = stop;
                        break;
                    }
                    case NodeKind.Code or NodeKind.Indented or NodeKind.Diagram:
                    {
                        var raw = WordsOf(n);
                        var clean = raw.EndsWith('\n') ? raw[..^1] : raw;
                        foreach (var line in clean.Split('\n'))
                            outSb.Append($"<w:p>{MakePPr(pStyle: "CodeBlock")}{EmitTextRuns(line, new RunStyle())}</w:p>");
                        at = stop;
                        break;
                    }
                    case NodeKind.Math:
                    {
                        var tex = WordsOf(n);
                        if (FormulaOmmlWriter.Render(tex, isDisplay: true) is { } omml) outSb.Append($"<w:p>{MakePPr(jc: "center")}{omml}</w:p>");
                        else outSb.Append($"<w:p>{MakePPr(pStyle: "CodeBlock")}{EmitTextRuns(tex, new RunStyle())}</w:p>");
                        at = stop;
                        break;
                    }
                    case NodeKind.Table:
                        outSb.Append(WriteTable(at, stop));
                        at = stop;
                        break;
                    case NodeKind.Rule:
                        outSb.Append($"<w:p>{MakePPr(pBdrBottom: "<w:bottom w:val=\"single\" w:sz=\"6\" w:space=\"1\" w:color=\"D1D5DB\"/>")}</w:p>");
                        at = Math.Max(at + 1, stop);
                        break;
                    default:
                        at = Math.Max(at + 1, stop);
                        break;
                }
            }
            return outSb.ToString();
        }

        private string WriteTable(int at, int stop)
        {
            var rows = new List<(bool IsHead, List<(CellAlign Align, int From, int To, int Vw)> Cells)>();
            var plain = new PlainText(chunk, text);
            var r = at + 1;
            while (r < stop)
            {
                var rNode = chunk.Nodes[r];
                var isHead = rNode.Kind == NodeKind.HeadRow;
                var cells = new List<(CellAlign, int, int, int)>();
                var c = r + 1;
                while (c < rNode.Stop)
                {
                    var cNode = chunk.Nodes[c];
                    var s = plain.Of(c);
                    var vw = Math.Clamp(s.EnumerateRunes().Sum(ch => ch.Value >= 0x2E80 ? 2 : 1), 4, 40);
                    cells.Add(((CellAlign)cNode.Detail, c + 1, cNode.Stop, vw));
                    c = cNode.Stop;
                }
                if (cells.Count > 0) rows.Add((isHead, cells));
                r = rNode.Stop;
            }
            if (rows.Count == 0) return "";
            var colCount = rows.Max(r0 => r0.Cells.Count);
            if (colCount > 63)
            {
                Warnings.Add("表格超过 63 列，已截断至前 63 列");
                colCount = 63;
            }
            var weights = Enumerable.Repeat(4, colCount).ToArray();
            foreach (var (_, cells) in rows)
                for (var ci = 0; ci < Math.Min(colCount, cells.Count); ci++)
                    weights[ci] = Math.Max(weights[ci], cells[ci].Vw);

            var totalWeight = Math.Max(1, weights.Sum());
            const int totalDxa = 9026;
            var minCol = Math.Max(140, 720 / Math.Max(1, colCount / 12));
            var colWidths = weights.Select(w => Math.Max(minCol, totalDxa * w / totalWeight)).ToArray();
            var sumExceptLast = colWidths.Take(colCount - 1).Sum();
            if (sumExceptLast < totalDxa - 360) colWidths[colCount - 1] = totalDxa - sumExceptLast;
            var actualTotal = colWidths.Sum();

            var outSb = new StringBuilder();
            outSb.Append($"<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/><w:tblW w:w=\"{actualTotal}\" w:type=\"dxa\"/><w:tblLayout w:type=\"fixed\"/><w:tblLook w:val=\"0420\" w:firstRow=\"1\" w:lastRow=\"0\" w:firstColumn=\"0\" w:lastColumn=\"0\" w:noHBand=\"0\" w:noVBand=\"1\"/></w:tblPr><w:tblGrid>");
            foreach (var w in colWidths) outSb.Append($"<w:gridCol w:w=\"{w}\"/>");
            outSb.Append("</w:tblGrid>");

            foreach (var (isHead, cells) in rows)
            {
                var trPr = isHead ? "<w:trPr><w:cantSplit/><w:tblHeader/></w:trPr>" : "<w:trPr><w:cantSplit/></w:trPr>";
                outSb.Append($"<w:tr>{trPr}");
                for (var ci = 0; ci < colCount; ci++)
                {
                    var cw = colWidths[ci];
                    outSb.Append($"<w:tc><w:tcPr><w:tcW w:w=\"{cw}\" w:type=\"dxa\"/></w:tcPr>");
                    if (ci < cells.Count)
                    {
                        var cell = cells[ci];
                        var jc = cell.Align switch { CellAlign.Center => "center", CellAlign.End => "right", _ => null };
                        var inner = WalkInlines(cell.From, cell.To, new RunStyle());
                        outSb.Append(inner.Length == 0 && jc is null ? "<w:p/>" : $"<w:p>{MakePPr(jc: jc)}{inner}</w:p>");
                    }
                    else outSb.Append("<w:p/>");
                    outSb.Append("</w:tc>");
                }
                outSb.Append("</w:tr>");
            }
            outSb.Append("</w:tbl>");
            return outSb.ToString();
        }

        private string WalkInlines(int from, int to, RunStyle style)
        {
            var outSb = new StringBuilder();
            var at = from;
            var prevWasMath = false;
            while (at < to)
            {
                var n = chunk.Nodes[at];
                var stop = n.Stop;
                switch (n.Kind)
                {
                    case NodeKind.Text or NodeKind.Escape:
                        prevWasMath = false;
                        outSb.Append(EmitTextRuns(WordsOf(n), style));
                        at++;
                        break;
                    case NodeKind.SoftBreak:
                        prevWasMath = false;
                        if (!Joins(at)) outSb.Append(EmitTextRuns(" ", style));
                        at++;
                        break;
                    case NodeKind.HardBreak:
                        prevWasMath = false;
                        outSb.Append("<w:r><w:br/></w:r>");
                        at++;
                        break;
                    case NodeKind.CodeSpan:
                        prevWasMath = false;
                        outSb.Append(EmitTextRuns(WordsOf(n), style with { RStyle = "HTMLCode" }));
                        at++;
                        break;
                    case NodeKind.MathSpan or NodeKind.DisplaySpan:
                    {
                        var tex = WordsOf(n);
                        if (FormulaOmmlWriter.Render(tex, isDisplay: false) is { } omml)
                        {
                            if (prevWasMath) outSb.Append("<w:r><w:t>\u200B</w:t></w:r>");
                            outSb.Append(omml);
                            prevWasMath = true;
                        }
                        else
                        {
                            prevWasMath = false;
                            outSb.Append(EmitTextRuns(tex, style with { RStyle = "HTMLCode" }));
                        }
                        at++;
                        break;
                    }
                    case NodeKind.Strong:
                        prevWasMath = false;
                        outSb.Append(WalkInlines(at + 1, stop, style with { Bold = true }));
                        at = stop;
                        break;
                    case NodeKind.Emphasis:
                        prevWasMath = false;
                        outSb.Append(WalkInlines(at + 1, stop, style with { Italic = true }));
                        at = stop;
                        break;
                    case NodeKind.Strike:
                        prevWasMath = false;
                        outSb.Append(WalkInlines(at + 1, stop, style with { Strike = true }));
                        at = stop;
                        break;
                    case NodeKind.Highlight:
                        prevWasMath = false;
                        outSb.Append(WalkInlines(at + 1, stop, style with { Highlight = true }));
                        at = stop;
                        break;
                    case NodeKind.Link:
                        prevWasMath = false;
                        outSb.Append(WriteLinkOrImage(at, stop, n, style));
                        at = stop;
                        break;
                    case NodeKind.FootnoteMark:
                    {
                        prevWasMath = false;
                        if (!inFootnoteMode && ResolveFootnoteId(chunk.Names[n.From]) is { } fnId)
                        {
                            if (footnoteEmittedRef.Add(fnId))
                            {
                                var bmId = nextBookmarkId++;
                                outSb.Append($"<w:bookmarkStart w:id=\"{bmId}\" w:name=\"fn_{fnId}\"/><w:r><w:rPr><w:rStyle w:val=\"FootnoteReference\"/></w:rPr><w:footnoteReference w:id=\"{fnId}\"/></w:r><w:bookmarkEnd w:id=\"{bmId}\"/>");
                            }
                            else
                            {
                                outSb.Append($"<w:hyperlink w:anchor=\"fn_{fnId}\" w:history=\"1\"><w:r><w:rPr><w:rStyle w:val=\"FootnoteReference\"/></w:rPr><w:t>{fnId}</w:t></w:r></w:hyperlink>");
                            }
                        }
                        at++;
                        break;
                    }
                    default:
                        at = Math.Max(at + 1, stop);
                        break;
                }
            }
            return outSb.ToString();
        }

        private string WriteLinkOrImage(int at, int stop, in Node node, RunStyle style)
        {
            var ln = chunk.Links[node.From];
            if (ln.Picture is { } pic)
            {
                var alt = ln.Kind == LinkKind.Embed ? ln.Label ?? "" : new PlainText(chunk, text).Of(at);
                if (imageSizer(pic) is { } sized)
                {
                    var rId = $"rId{nextRelNumber++}";
                    var docPrId = nextDocPrId++;
                    var mediaFile = $"image{docPrId}.{sized.Ext}";
                    Images.Add(new DocxImageSlot(rId, mediaFile, pic, sized.WidthEmu, sized.HeightEmu));
                    var safeAlt = FormulaOmmlWriter.XmlSafe(alt);
                    return $"<w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"{sized.WidthEmu}\" cy=\"{sized.HeightEmu}\"/><wp:docPr id=\"{docPrId}\" name=\"图 {docPrId}\" descr=\"{safeAlt}\"/><wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic><pic:nvPicPr><pic:cNvPr id=\"{docPrId}\" name=\"{mediaFile}\"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed=\"{rId}\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"{sized.WidthEmu}\" cy=\"{sized.HeightEmu}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>";
                }
                return EmitTextRuns($"〔图：{(alt.Length == 0 ? pic : alt)}〕", style);
            }
            if (ln.Kind is LinkKind.Wiki or LinkKind.Embed) return EmitTextRuns(ln.Shown, style);
            if (ln.Target.IsExternal &&
                (ln.Target.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 ln.Target.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                 ln.Target.Url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)))
            {
                var rId = $"rId{nextRelNumber++}";
                if (inFootnoteMode) FootnoteHyperlinks.Add((rId, ln.Target.Url));
                else Hyperlinks.Add((rId, ln.Target.Url));
                return $"<w:hyperlink r:id=\"{rId}\" w:history=\"1\">{WalkInlines(at + 1, stop, style with { RStyle = "Hyperlink" })}</w:hyperlink>";
            }
            return WalkInlines(at + 1, stop, style);
        }

        private int? ResolveFootnoteId(string rawName)
        {
            foreach (var item in footnoteOrder)
            {
                if (Fold.Same(item.Name, rawName)) return item.Id;
            }
            for (var cIdx = 0; cIdx < doc.Chunks.Length; cIdx++)
            {
                var ch = doc.Chunks[cIdx];
                for (var nIdx = 0; nIdx < ch.Nodes.Count; nIdx++)
                {
                    if (ch.Nodes[nIdx].Kind == NodeKind.Footnote && Fold.Same(ch.Names[ch.Nodes[nIdx].From], rawName))
                    {
                        var id = footnoteOrder.Count + 1;
                        if (id > 32767) return null;
                        footnoteOrder.Add((id, rawName, cIdx, nIdx));
                        return id;
                    }
                }
            }
            return null;
        }

        private static string EmitTextRuns(string raw, RunStyle style)
        {
            if (raw.Length == 0) return "";
            var hasCjk = raw.EnumerateRunes().Any(r => r.Value >= 0x2E80);
            var outSb = new StringBuilder();
            var buf = new StringBuilder();
            var bufHint = false;

            void Flush()
            {
                if (buf.Length == 0) return;
                var s = buf.ToString();
                var rs = bufHint ? style with { EastAsiaHint = true } : style;
                var preserve = s.StartsWith(' ') || s.EndsWith(' ') ? " xml:space=\"preserve\"" : "";
                outSb.Append($"<w:r>{rs.Xml}<w:t{preserve}>{FormulaOmmlWriter.XmlSafe(s)}</w:t></w:r>");
                buf.Clear();
            }

            foreach (var rune in raw.EnumerateRunes())
            {
                if (rune.Value == '\t')
                {
                    Flush();
                    outSb.Append($"<w:r>{style.Xml}<w:tab/></w:r>");
                    continue;
                }
                var isAmbiguous = rune.Value is '\u201C' or '\u201D' or '\u2018' or '\u2019' or '\u2014' or '\u2026';
                var needsHint = hasCjk && (isAmbiguous || rune.Value >= 0x4E00);
                if (buf.Length > 0 && needsHint != bufHint) Flush();
                bufHint = needsHint;
                buf.Append(rune.ToString());
            }
            Flush();
            return outSb.ToString();
        }

        private bool Joins(int at)
        {
            if (at <= 0 || at + 1 >= chunk.Nodes.Count) return false;
            if (chunk.Nodes[at - 1].Kind != NodeKind.Text || chunk.Nodes[at + 1].Kind != NodeKind.Text) return false;
            var left = WordsOf(chunk.Nodes[at - 1]);
            var right = WordsOf(chunk.Nodes[at + 1]);
            if (left.Length == 0 || right.Length == 0) return false;
            return Letter.JoinsWithoutSpace(Graphemes.CodeBefore(left, left.Length)) &&
                   Letter.JoinsWithoutSpace(Graphemes.Code(right, 0));
        }
    }
}

// MARK: - EPUB 3.3 严格 XHTML 1.1 章节写出器

public sealed record EpubHeadingEntry(int Level, string Title, string Id);

public sealed record EpubChapterXhtml(
    string Title,
    string Xhtml,
    IReadOnlyList<EpubHeadingEntry> Headings,
    bool HasMathML,
    bool HasSvg);

public static class EpubXhtmlWriter
{
    public static EpubChapterXhtml WriteChapter(
        string markdown,
        string fallbackTitle,
        int chapterIndex,
        string cssRelativeHref = "../book.css",
        Func<string, string?>? imageHrefResolver = null,
        Func<string, string?, string?>? docHrefResolver = null)
    {
        var doc = new Document(markdown);
        var analysis = Analysis.Analyze(markdown);
        var chTitle = (analysis.Title ?? fallbackTitle).Trim();
        var chapterPrefix = $"c{chapterIndex}";
        var resolveImg = imageHrefResolver ?? (_ => null);
        var resolveDoc = docHrefResolver ?? ((_, _) => null);

        var headingSeq = 0;
        var headings = new List<EpubHeadingEntry>();
        var hasMathML = false;
        var footnoteOrder = new List<(int Num, string Name, int ChunkIdx, int NodeIdx)>();

        int? ResolveFootnote(string rawName)
        {
            foreach (var f in footnoteOrder)
                if (Fold.Same(f.Name, rawName)) return f.Num;
            for (var cIdx = 0; cIdx < doc.Chunks.Length; cIdx++)
            {
                var ch = doc.Chunks[cIdx];
                for (var nIdx = 0; nIdx < ch.Nodes.Count; nIdx++)
                {
                    if (ch.Nodes[nIdx].Kind == NodeKind.Footnote && Fold.Same(ch.Names[ch.Nodes[nIdx].From], rawName))
                    {
                        var num = footnoteOrder.Count + 1;
                        footnoteOrder.Add((num, rawName, cIdx, nIdx));
                        return num;
                    }
                }
            }
            return null;
        }

        string RenderMath(string source, bool isDisplay)
        {
            var trimmed = source.Trim();
            if (Formula.Of(trimmed) is not { } formula) return $"<code>{FormulaOmmlWriter.XmlSafe(trimmed)}</code>";
            hasMathML = true;
            var raw = WebMath.Of(formula, trimmed, isDisplay);
            var dispAttr = isDisplay ? " display=\"block\"" : "";
            if (raw.StartsWith("<math>", StringComparison.Ordinal))
                return $"<math xmlns=\"http://www.w3.org/1998/Math/MathML\" alttext=\"{FormulaOmmlWriter.XmlSafe(trimmed)}\">" + raw["<math>".Length..];
            if (raw.StartsWith("<math display=\"block\">", StringComparison.Ordinal))
                return $"<math xmlns=\"http://www.w3.org/1998/Math/MathML\"{dispAttr} alttext=\"{FormulaOmmlWriter.XmlSafe(trimmed)}\">" + raw["<math display=\"block\">".Length..];
            return raw;
        }

        string WalkChunkInlines(Chunk chunk, Units text, int from, int to)
        {
            var sb = new StringBuilder();
            var at = from;
            while (at < to)
            {
                var n = chunk.Nodes[at];
                var stop = n.Stop;
                string W() => chunk.Read(n, text).Text(0, chunk.Read(n, text).Count);
                switch (n.Kind)
                {
                    case NodeKind.Text or NodeKind.Escape: sb.Append(FormulaOmmlWriter.XmlSafe(W())); at++; break;
                    case NodeKind.SoftBreak: sb.Append(' '); at++; break;
                    case NodeKind.HardBreak: sb.Append("<br/>"); at++; break;
                    case NodeKind.CodeSpan: sb.Append($"<code>{FormulaOmmlWriter.XmlSafe(W())}</code>"); at++; break;
                    case NodeKind.MathSpan or NodeKind.DisplaySpan: sb.Append(RenderMath(W(), n.Kind == NodeKind.DisplaySpan)); at++; break;
                    case NodeKind.Strong: sb.Append($"<strong>{WalkChunkInlines(chunk, text, at + 1, stop)}</strong>"); at = stop; break;
                    case NodeKind.Emphasis: sb.Append($"<em>{WalkChunkInlines(chunk, text, at + 1, stop)}</em>"); at = stop; break;
                    case NodeKind.Strike: sb.Append($"<del>{WalkChunkInlines(chunk, text, at + 1, stop)}</del>"); at = stop; break;
                    case NodeKind.Highlight: sb.Append($"<mark>{WalkChunkInlines(chunk, text, at + 1, stop)}</mark>"); at = stop; break;
                    case NodeKind.Link:
                    {
                        var ln = chunk.Links[n.From];
                        if (ln.Picture is { } pic)
                        {
                            var alt = ln.Kind == LinkKind.Embed ? ln.Label ?? "" : new PlainText(chunk, text).Of(at);
                            if (resolveImg(pic) is { } href)
                                sb.Append($"<img src=\"{FormulaOmmlWriter.XmlSafe(href)}\" alt=\"{FormulaOmmlWriter.XmlSafe(alt)}\"/>");
                            else sb.Append(FormulaOmmlWriter.XmlSafe(alt.Length == 0 ? pic : alt));
                        }
                        else if (ln.Kind is LinkKind.Wiki or LinkKind.Embed)
                        {
                            if (resolveDoc(ln.Target.Path, ln.Target.Anchor) is { } href)
                                sb.Append($"<a href=\"{FormulaOmmlWriter.XmlSafe(href)}\">{FormulaOmmlWriter.XmlSafe(ln.Shown)}</a>");
                            else sb.Append(FormulaOmmlWriter.XmlSafe(ln.Shown));
                        }
                        else if (ln.Target.IsExternal &&
                                 (ln.Target.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                  ln.Target.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                        {
                            sb.Append($"<a href=\"{FormulaOmmlWriter.XmlSafe(ln.Target.Url)}\">{WalkChunkInlines(chunk, text, at + 1, stop)}</a>");
                        }
                        else if (resolveDoc(ln.Target.Path, ln.Target.Anchor) is { } href)
                        {
                            sb.Append($"<a href=\"{FormulaOmmlWriter.XmlSafe(href)}\">{WalkChunkInlines(chunk, text, at + 1, stop)}</a>");
                        }
                        else
                        {
                            sb.Append(WalkChunkInlines(chunk, text, at + 1, stop));
                        }
                        at = stop;
                        break;
                    }
                    case NodeKind.FootnoteMark:
                    {
                        if (ResolveFootnote(chunk.Names[n.From]) is { } num)
                            sb.Append($"<a epub:type=\"noteref\" role=\"doc-noteref\" id=\"{chapterPrefix}-r{num}\" href=\"#{chapterPrefix}-fn{num}\">{num}</a>");
                        at++;
                        break;
                    }
                    default:
                        at = Math.Max(at + 1, stop);
                        break;
                }
            }
            return sb.ToString();
        }

        string WalkChunkBlocks(Chunk chunk, Units text, int from, int to)
        {
            var sb = new StringBuilder();
            var at = from;
            while (at < to)
            {
                var n = chunk.Nodes[at];
                var stop = n.Stop;
                string W() => chunk.Read(n, text).Text(0, chunk.Read(n, text).Count);
                switch (n.Kind)
                {
                    case NodeKind.Heading:
                    {
                        var safeLv = Math.Clamp((int)n.Detail, 1, 6);
                        var hid = $"{chapterPrefix}-h{++headingSeq}";
                        headings.Add(new EpubHeadingEntry(safeLv, new PlainText(chunk, text).Of(at), hid));
                        sb.Append($"<h{safeLv} id=\"{hid}\">{WalkChunkInlines(chunk, text, at + 1, stop)}</h{safeLv}>\n");
                        at = stop;
                        break;
                    }
                    case NodeKind.Paragraph:
                        if (chunk.IsFormula(at))
                        {
                            var src = chunk.Read(chunk.Nodes[at + 1], text);
                            sb.Append($"<div class=\"math-block\">{RenderMath(src.Text(0, src.Count), true)}</div>\n");
                        }
                        else
                        {
                            var inner = WalkChunkInlines(chunk, text, at + 1, stop);
                            if (inner.Length > 0) sb.Append($"<p>{inner}</p>\n");
                        }
                        at = stop;
                        break;
                    case NodeKind.List:
                    {
                        var d = n.Start;
                        while (d < text.Count && char.IsAsciiDigit(text[d])) d++;
                        int? startNum = int.TryParse(text.Text(n.Start, d), NumberStyles.None, CultureInfo.InvariantCulture, out var pn) ? pn : null;
                        var tag = startNum is null ? "ul" : "ol";
                        var sAttr = startNum is { } sn && sn != 1 ? $" start=\"{sn}\"" : "";
                        sb.Append($"<{tag}{sAttr}>\n");
                        var item = at + 1;
                        while (item < stop)
                        {
                            var iNode = chunk.Nodes[item];
                            var pfx = iNode.Kind == NodeKind.Task ? (iNode.Detail != 0 ? "☑ " : "☐ ") : "";
                            sb.Append($"<li>{pfx}");
                            var sub = item + 1;
                            while (sub < iNode.Stop)
                            {
                                var subNode = chunk.Nodes[sub];
                                if (subNode.Kind == NodeKind.Paragraph && !chunk.IsFormula(sub))
                                    sb.Append(WalkChunkInlines(chunk, text, sub + 1, subNode.Stop));
                                else sb.Append(WalkChunkBlocks(chunk, text, sub, subNode.Stop));
                                sub = subNode.Stop;
                            }
                            sb.Append("</li>\n");
                            item = iNode.Stop;
                        }
                        sb.Append($"</{tag}>\n");
                        at = stop;
                        break;
                    }
                    case NodeKind.Quote:
                        sb.Append($"<blockquote>{WalkChunkBlocks(chunk, text, at + 1, stop)}</blockquote>\n");
                        at = stop;
                        break;
                    case NodeKind.Callout:
                    {
                        var kindName = chunk.Names[n.From];
                        var bodyStart = at + 1;
                        string titleXml;
                        if (bodyStart < stop && chunk.Nodes[bodyStart].Kind == NodeKind.CalloutTitle)
                        {
                            var ts = chunk.Nodes[bodyStart].Stop;
                            titleXml = WalkChunkInlines(chunk, text, bodyStart + 1, ts);
                            bodyStart = ts;
                        }
                        else titleXml = FormulaOmmlWriter.XmlSafe(PublishTreeWriter.CalloutLabels.GetValueOrDefault(kindName, kindName));
                        sb.Append($"<blockquote><p><strong>{titleXml}</strong></p>{WalkChunkBlocks(chunk, text, bodyStart, stop)}</blockquote>\n");
                        at = stop;
                        break;
                    }
                    case NodeKind.Code or NodeKind.Indented or NodeKind.Diagram:
                        sb.Append($"<pre><code>{FormulaOmmlWriter.XmlSafe(W())}</code></pre>\n");
                        at = stop;
                        break;
                    case NodeKind.Math:
                        sb.Append($"<div class=\"math-block\">{RenderMath(W(), true)}</div>\n");
                        at = stop;
                        break;
                    case NodeKind.Table:
                    {
                        sb.Append("<table>\n");
                        var inBody = false;
                        var r = at + 1;
                        while (r < stop)
                        {
                            var isHead = chunk.Nodes[r].Kind == NodeKind.HeadRow;
                            if (isHead) sb.Append("<thead><tr>");
                            else
                            {
                                if (!inBody) { sb.Append("<tbody>"); inBody = true; }
                                sb.Append("<tr>");
                            }
                            var c = r + 1;
                            while (c < chunk.Nodes[r].Stop)
                            {
                                var ct = isHead ? "th" : "td";
                                sb.Append($"<{ct}>{WalkChunkInlines(chunk, text, c + 1, chunk.Nodes[c].Stop)}</{ct}>");
                                c = chunk.Nodes[c].Stop;
                            }
                            sb.Append(isHead ? "</tr></thead>\n" : "</tr>\n");
                            r = chunk.Nodes[r].Stop;
                        }
                        if (inBody) sb.Append("</tbody>");
                        sb.Append("</table>\n");
                        at = stop;
                        break;
                    }
                    case NodeKind.Rule:
                        sb.Append("<hr/>\n");
                        at = Math.Max(at + 1, stop);
                        break;
                    default:
                        at = Math.Max(at + 1, stop);
                        break;
                }
            }
            return sb.ToString();
        }

        var body = new StringBuilder();
        for (var cIdx = 0; cIdx < doc.Chunks.Length; cIdx++)
            body.Append(WalkChunkBlocks(doc.Chunks[cIdx], doc.Local(cIdx), 0, doc.Chunks[cIdx].Nodes.Count));

        for (var fIdx = 0; fIdx < footnoteOrder.Count; fIdx++)
        {
            var (num, _, cIdx, nIdx) = footnoteOrder[fIdx];
            var ch = doc.Chunks[cIdx];
            var tx = doc.Local(cIdx);
            var stop = ch.Nodes[nIdx].Stop;
            var inner = new StringBuilder();
            var sub = nIdx + 1;
            while (sub < stop)
            {
                if (ch.Nodes[sub].Kind == NodeKind.Paragraph)
                    inner.Append(WalkChunkInlines(ch, tx, sub + 1, ch.Nodes[sub].Stop));
                sub = ch.Nodes[sub].Stop;
            }
            body.Append($"<aside epub:type=\"footnote\" role=\"doc-footnote\" id=\"{chapterPrefix}-fn{num}\"><p><a href=\"#{chapterPrefix}-r{num}\">{num}</a> {inner}</p></aside>\n");
        }

        var full = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE html>\n" +
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\" lang=\"zh-Hans\" xml:lang=\"zh-Hans\">" +
            $"<head><meta charset=\"UTF-8\"/><title>{FormulaOmmlWriter.XmlSafe(chTitle)}</title><link rel=\"stylesheet\" type=\"text/css\" href=\"{FormulaOmmlWriter.XmlSafe(cssRelativeHref)}\"/></head>" +
            $"<body>\n{body}</body></html>";
        return new EpubChapterXhtml(chTitle, full, headings, hasMathML, HasSvg: false);
    }
}

// MARK: - 静态网站页面 HTML 写出器（逐段 RFC 3986 编码、去 `credential`、支持带 `#` 的文件名双链）

public static class StaticSiteHtmlWriter
{
    public static string EncodePathSegments(string relativePath) =>
        string.Join('/', relativePath.Split('/').Select(EncodeSegment));

    public static string EncodeSegment(string segment)
    {
        var nfc = segment.Normalize(NormalizationForm.FormC);
        var bytes = Encoding.UTF8.GetBytes(nfc);
        var sb = new StringBuilder(bytes.Length * 3);
        foreach (var b in bytes)
        {
            var isUnreserved = b is >= 0x41 and <= 0x5A or >= 0x61 and <= 0x7A or >= 0x30 and <= 0x39 or 0x2D or 0x5F or 0x2E or 0x7E;
            if (isUnreserved) sb.Append((char)b);
            else sb.Append($"%{b:X2}");
        }
        return sb.ToString();
    }

    public static string RelativeEncodedHref(string fromHtmlPath, string toPath, string? anchor = null)
    {
        var fromParts = fromHtmlPath.Split('/');
        var fromDirs = fromParts[..^1];
        var toParts = toPath.Split('/');
        var common = 0;
        while (common < fromDirs.Length && common < toParts.Length - 1 && fromDirs[common] == toParts[common]) common++;
        var rel = new List<string>();
        for (var i = 0; i < fromDirs.Length - common; i++) rel.Add("..");
        rel.AddRange(toParts[common..]);
        var encoded = string.Join('/', rel.Select(p => p == ".." ? ".." : EncodeSegment(p)));
        if (!string.IsNullOrEmpty(anchor)) encoded += "#" + EncodeSegment(anchor);
        return encoded;
    }

    public static (string BodyHtml, IReadOnlyList<string> BrokenLinks) RenderArticleBody(
        string markdown,
        Func<string, string?, string?> resolveDocHref,
        Func<string, string?> resolveAssetHref)
    {
        var doc = new Document(markdown);
        var headings = Analysis.Analyze(markdown).Headings;
        var anchors = headings.Select(h => h.Anchor).ToArray();
        var headingIndex = new HeadingIndex(headings);
        var broken = new List<string>();
        var outSb = new StringBuilder();
        var headingCursor = 0;

        for (var cIdx = 0; cIdx < doc.Chunks.Length; cIdx++)
        {
            var chunk = doc.Chunks[cIdx];
            var text = doc.Local(cIdx);
            string W(in Node n) => chunk.Read(n, text).Text(0, chunk.Read(n, text).Count);

            string WalkInlines(int from, int to)
            {
                var sb = new StringBuilder();
                var at = from;
                while (at < to)
                {
                    var n = chunk.Nodes[at];
                    var stop = n.Stop;
                    switch (n.Kind)
                    {
                        case NodeKind.Text or NodeKind.Escape: sb.Append(PublishTreeWriter.HtmlEscape(W(n))); at++; break;
                        case NodeKind.SoftBreak: sb.Append('\n'); at++; break;
                        case NodeKind.HardBreak: sb.Append("<br>\n"); at++; break;
                        case NodeKind.CodeSpan: sb.Append($"<code>{PublishTreeWriter.HtmlEscape(W(n))}</code>"); at++; break;
                        case NodeKind.MathSpan or NodeKind.DisplaySpan:
                        {
                            var src = W(n);
                            if (Formula.Of(src) is { } f) sb.Append($"<span class=\"mk-math\">{WebMath.Of(f, src, n.Kind == NodeKind.DisplaySpan)}</span>");
                            else sb.Append($"<span class=\"mk-math\">{PublishTreeWriter.HtmlEscape(src)}</span>");
                            at++;
                            break;
                        }
                        case NodeKind.Strong: sb.Append($"<strong>{WalkInlines(at + 1, stop)}</strong>"); at = stop; break;
                        case NodeKind.Emphasis: sb.Append($"<em>{WalkInlines(at + 1, stop)}</em>"); at = stop; break;
                        case NodeKind.Strike: sb.Append($"<del>{WalkInlines(at + 1, stop)}</del>"); at = stop; break;
                        case NodeKind.Highlight: sb.Append($"<mark>{WalkInlines(at + 1, stop)}</mark>"); at = stop; break;
                        case NodeKind.Link:
                        {
                            var ln = chunk.Links[n.From];
                            if (ln.Picture is { } pic)
                            {
                                var alt = ln.Kind == LinkKind.Embed ? ln.Label ?? "" : new PlainText(chunk, text).Of(at);
                                if (ln.Target.IsExternal &&
                                    (pic.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || pic.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                                {
                                    sb.Append($"<img src=\"{PublishTreeWriter.HtmlEscape(pic)}\" alt=\"{PublishTreeWriter.HtmlEscape(alt)}\">");
                                }
                                else if (resolveAssetHref(pic) is { } assetHref)
                                {
                                    sb.Append($"<img src=\"{PublishTreeWriter.HtmlEscape(assetHref)}\" alt=\"{PublishTreeWriter.HtmlEscape(alt)}\">");
                                }
                                else
                                {
                                    broken.Add(pic);
                                    sb.Append(PublishTreeWriter.HtmlEscape(alt));
                                }
                            }
                            else if (ln.Kind is LinkKind.Wiki or LinkKind.Embed)
                            {
                                var rawWhole = n.Start >= 0 && n.End <= text.Count && n.Start < n.End ? text.Text(n.Start, n.End) : "";
                                var trimmedEx = rawWhole.StartsWith('!') ? rawWhole[1..] : rawWhole;
                                var rawInner = trimmedEx.StartsWith("[[", StringComparison.Ordinal) && trimmedEx.EndsWith("]]", StringComparison.Ordinal)
                                    ? trimmedEx[2..^2].Split('|', 2)[0].Trim()
                                    : "";

                                if (ln.Target.Path.Length == 0 && ln.Target.Anchor is { } localAnc)
                                {
                                    var resolvedAnc = headingIndex.Find(localAnc) is { } hi ? anchors[hi] : localAnc;
                                    sb.Append($"<a class=\"mk-link\" href=\"#{PublishTreeWriter.HtmlEscape(EncodeSegment(resolvedAnc))}\">{PublishTreeWriter.HtmlEscape(ln.Shown)}</a>");
                                }
                                else if (resolveDocHref(ln.Target.Path, ln.Target.Anchor) is { } href)
                                {
                                    sb.Append($"<a class=\"mk-link\" href=\"{PublishTreeWriter.HtmlEscape(href)}\">{PublishTreeWriter.HtmlEscape(ln.Shown)}</a>");
                                }
                                else if (rawInner.Length > 0 && resolveDocHref(rawInner, null) is { } literalHref)
                                {
                                    sb.Append($"<a class=\"mk-link\" href=\"{PublishTreeWriter.HtmlEscape(literalHref)}\">{PublishTreeWriter.HtmlEscape(ln.Label ?? rawInner)}</a>");
                                }
                                else
                                {
                                    broken.Add(ln.Target.Path);
                                    sb.Append(PublishTreeWriter.HtmlEscape(ln.Shown));
                                }
                            }
                            else if (ln.Target.IsExternal)
                            {
                                sb.Append($"<a href=\"{PublishTreeWriter.HtmlEscape(ln.Target.Url)}\" rel=\"noopener noreferrer\">{WalkInlines(at + 1, stop)}</a>");
                            }
                            else if ((resolveDocHref(ln.Target.Path, ln.Target.Anchor) ?? resolveAssetHref(ln.Target.Path)) is { } href)
                            {
                                sb.Append($"<a href=\"{PublishTreeWriter.HtmlEscape(href)}\">{WalkInlines(at + 1, stop)}</a>");
                            }
                            else
                            {
                                broken.Add(ln.Target.Path);
                                sb.Append(WalkInlines(at + 1, stop));
                            }
                            at = stop;
                            break;
                        }
                        default:
                            at = Math.Max(at + 1, stop);
                            break;
                    }
                }
                return sb.ToString();
            }

            string WalkBlocks(int from, int to)
            {
                var sb = new StringBuilder();
                var at = from;
                while (at < to)
                {
                    var n = chunk.Nodes[at];
                    var stop = n.Stop;
                    switch (n.Kind)
                    {
                        case NodeKind.Heading:
                        {
                            var id = headingCursor < anchors.Length ? $" id=\"{PublishTreeWriter.HtmlEscape(anchors[headingCursor++])}\"" : "";
                            sb.Append($"<h{n.Detail}{id}>{WalkInlines(at + 1, stop)}</h{n.Detail}>\n");
                            at = stop;
                            break;
                        }
                        case NodeKind.Paragraph:
                            if (chunk.IsFormula(at))
                            {
                                var src = W(chunk.Nodes[at + 1]);
                                var rendered = Formula.Of(src) is { } f ? WebMath.Of(f, src, true) : PublishTreeWriter.HtmlEscape(src);
                                sb.Append($"<div class=\"mk-math mk-math-display\">{rendered}</div>\n");
                            }
                            else sb.Append($"<p>{WalkInlines(at + 1, stop)}</p>\n");
                            at = stop;
                            break;
                        case NodeKind.List:
                        {
                            var d = n.Start;
                            while (d < text.Count && char.IsAsciiDigit(text[d])) d++;
                            var tag = d > n.Start ? "ol" : "ul";
                            sb.Append($"<{tag}>\n");
                            var item = at + 1;
                            while (item < stop)
                            {
                                var iNode = chunk.Nodes[item];
                                if (iNode.Kind == NodeKind.Task)
                                    sb.Append($"<li class=\"mk-task\"><input type=\"checkbox\"{(iNode.Detail != 0 ? " checked" : "")} disabled> {WalkBlocks(item + 1, iNode.Stop)}</li>\n");
                                else sb.Append($"<li>{WalkBlocks(item + 1, iNode.Stop)}</li>\n");
                                item = iNode.Stop;
                            }
                            sb.Append($"</{tag}>\n");
                            at = stop;
                            break;
                        }
                        case NodeKind.Quote:
                            sb.Append($"<blockquote>{WalkBlocks(at + 1, stop)}</blockquote>\n");
                            at = stop;
                            break;
                        case NodeKind.Callout:
                        {
                            var kindName = chunk.Names[n.From];
                            var bodyStart = at + 1;
                            string titleHtml;
                            if (bodyStart < stop && chunk.Nodes[bodyStart].Kind == NodeKind.CalloutTitle)
                            {
                                var ts = chunk.Nodes[bodyStart].Stop;
                                titleHtml = WalkInlines(bodyStart + 1, ts);
                                bodyStart = ts;
                            }
                            else titleHtml = PublishTreeWriter.HtmlEscape(PublishTreeWriter.CalloutLabels.GetValueOrDefault(kindName, kindName));
                            sb.Append($"<div class=\"mk-callout\" data-callout=\"{PublishTreeWriter.HtmlEscape(kindName)}\"><div class=\"mk-callout-title\">{titleHtml}</div><div class=\"mk-callout-body\">{WalkBlocks(bodyStart, stop)}</div></div>\n");
                            at = stop;
                            break;
                        }
                        case NodeKind.Code or NodeKind.Indented or NodeKind.Diagram:
                        {
                            var lang = n.Kind == NodeKind.Code ? PublishTreeWriter.ReadCodeFenceInfo(n, text).Lang : "";
                            var cls = lang.Length == 0 ? "" : $" class=\"language-{PublishTreeWriter.HtmlEscape(lang)}\"";
                            sb.Append($"<pre><code{cls}>{PublishTreeWriter.HtmlEscape(W(n))}</code></pre>\n");
                            at = stop;
                            break;
                        }
                        case NodeKind.Math:
                        {
                            var src = W(n);
                            var rendered = Formula.Of(src) is { } f ? WebMath.Of(f, src, true) : PublishTreeWriter.HtmlEscape(src);
                            sb.Append($"<div class=\"mk-math mk-math-display\">{rendered}</div>\n");
                            at = stop;
                            break;
                        }
                        case NodeKind.Table:
                        {
                            sb.Append("<div class=\"mk-table\"><table>\n");
                            var inBody = false;
                            var r = at + 1;
                            while (r < stop)
                            {
                                var isHead = chunk.Nodes[r].Kind == NodeKind.HeadRow;
                                if (isHead) sb.Append("<thead><tr>");
                                else
                                {
                                    if (!inBody) { sb.Append("<tbody>"); inBody = true; }
                                    sb.Append("<tr>");
                                }
                                var c = r + 1;
                                while (c < chunk.Nodes[r].Stop)
                                {
                                    var ct = isHead ? "th" : "td";
                                    sb.Append($"<{ct}>{WalkInlines(c + 1, chunk.Nodes[c].Stop)}</{ct}>");
                                    c = chunk.Nodes[c].Stop;
                                }
                                sb.Append(isHead ? "</tr></thead>\n" : "</tr>\n");
                                r = chunk.Nodes[r].Stop;
                            }
                            if (inBody) sb.Append("</tbody>");
                            sb.Append("</table></div>\n");
                            at = stop;
                            break;
                        }
                        case NodeKind.Rule:
                            sb.Append("<hr>\n");
                            at = Math.Max(at + 1, stop);
                            break;
                        default:
                            at = Math.Max(at + 1, stop);
                            break;
                    }
                }
                return sb.ToString();
            }

            outSb.Append(WalkBlocks(0, chunk.Nodes.Count));
        }

        return (outSb.ToString(), broken);
    }
}
