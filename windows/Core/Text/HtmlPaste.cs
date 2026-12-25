using System.Text;

namespace Markio.Text;

/// <summary>
/// 从网页、Word、电子表格拷来的 HTML 转成干净的 Markdown。
/// 规则和用例在 <c>dialect/paste.json</c>。
/// </summary>
public static class HtmlPaste
{
    public static string ToMarkdown(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var cleaned = StripCommentsAndConditionals(html);
        var root = MiniDom.Parse(cleaned);
        var ctx = new Context();
        return RenderBlocks(root.Children, ctx).Trim('\n');
    }

    private static string StripCommentsAndConditionals(string src)
    {
        var outStr = src;
        while (true)
        {
            var start = outStr.IndexOf("<![if", StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;
            var end = outStr.IndexOf("<![endif]>", start, StringComparison.OrdinalIgnoreCase);
            if (end >= 0) outStr = outStr.Remove(start, end + "<![endif]>".Length - start);
            else if (outStr.IndexOf('>', start) is >= 0 and var gt) outStr = outStr.Remove(start, gt + 1 - start);
            else break;
        }
        while (true)
        {
            var start = outStr.IndexOf("<!--[if", StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;
            var end = outStr.IndexOf("<![endif]-->", start, StringComparison.OrdinalIgnoreCase);
            if (end >= 0) outStr = outStr.Remove(start, end + "<![endif]-->".Length - start);
            else if (outStr.IndexOf("-->", start, StringComparison.Ordinal) is >= 0 and var cEnd) outStr = outStr.Remove(start, cEnd + 3 - start);
            else break;
        }
        while (true)
        {
            var start = outStr.IndexOf("<!--", StringComparison.Ordinal);
            if (start < 0) break;
            var end = outStr.IndexOf("-->", start + 4, StringComparison.Ordinal);
            outStr = end >= 0 ? outStr.Remove(start, end + 3 - start) : outStr[..start];
        }
        return outStr;
    }

    private sealed class Context
    {
        public int BoldDepth;
        public int ItalicDepth;
        public int StrikeDepth;
        public int ListDepth;
        public bool InTable;
    }

    private static readonly HashSet<string> DroppedTags =
    [
        "script", "style", "head", "meta", "link", "title", "noscript", "template",
    ];

    private static readonly HashSet<string> BlockTags =
    [
        "p", "div", "section", "article", "header", "footer", "main", "aside", "nav",
        "h1", "h2", "h3", "h4", "h5", "h6",
        "ul", "ol", "li", "blockquote", "pre", "table", "hr",
    ];

    private static bool IsHidden(MiniDom.Element el)
    {
        if (el.Attrs.ContainsKey("hidden")) return true;
        if (el.Attrs.TryGetValue("aria-hidden", out var ah) && ah.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (!el.Attrs.TryGetValue("style", out var styleRaw)) return false;
        var style = styleRaw.ToLowerInvariant();
        foreach (var decl in style.Split(';'))
        {
            var parts = decl.Split(':', 2);
            if (parts.Length != 2) continue;
            var (k, v) = (parts[0].Trim(), parts[1].Trim());
            if (k == "display" && v == "none") return true;
            if (k == "visibility" && v == "hidden") return true;
        }
        return false;
    }

    private static (bool Bold, bool Italic, bool Strike) StyleFlags(MiniDom.Element el)
    {
        if (!el.Attrs.TryGetValue("style", out var styleRaw)) return (false, false, false);
        var (b, i, s) = (false, false, false);
        foreach (var decl in styleRaw.ToLowerInvariant().Split(';'))
        {
            var parts = decl.Split(':', 2);
            if (parts.Length != 2) continue;
            var (k, v) = (parts[0].Trim(), parts[1].Trim());
            if (k == "font-weight" && (v is "bold" or "bolder" || (int.TryParse(v, out var w) && w >= 600))) b = true;
            else if (k == "font-style" && v is "italic" or "oblique") i = true;
            else if (k is "text-decoration" or "text-decoration-line" && v.Contains("line-through", StringComparison.Ordinal)) s = true;
        }
        return (b, i, s);
    }

    private static bool IsWordListParagraph(MiniDom.Element el) =>
        el.Tag == "p" && el.Attrs.TryGetValue("class", out var cls) && cls.Contains("msolistparagraph", StringComparison.OrdinalIgnoreCase);

    private static string RenderBlocks(List<MiniDom.Node> nodes, Context ctx)
    {
        var chunks = new List<(string Text, bool TightList)>();
        var inlineBuffer = new List<MiniDom.Node>();

        void FlushInline()
        {
            if (inlineBuffer.Count == 0) return;
            var text = FinalizeParagraphLine(RenderInlines(inlineBuffer, ctx));
            inlineBuffer.Clear();
            if (text.Length > 0) chunks.Add((text, false));
        }

        foreach (var node in nodes)
        {
            switch (node)
            {
                case MiniDom.Node.Text:
                    inlineBuffer.Add(node);
                    break;
                case MiniDom.Node.Elem(var el):
                    if (DroppedTags.Contains(el.Tag) || IsHidden(el)) continue;
                    if (BlockTags.Contains(el.Tag))
                    {
                        FlushInline();
                        if (IsWordListParagraph(el))
                        {
                            var line = FinalizeParagraphLine(RenderInlines(el.Children, ctx));
                            if (line.Length > 0) chunks.Add(("- " + line, true));
                        }
                        else if (RenderBlockElement(el, ctx) is { Length: > 0 } rendered)
                        {
                            chunks.Add((rendered, false));
                        }
                    }
                    else inlineBuffer.Add(node);
                    break;
            }
        }
        FlushInline();

        var sb = new StringBuilder();
        for (var idx = 0; idx < chunks.Count; idx++)
        {
            if (idx > 0) sb.Append(chunks[idx - 1].TightList && chunks[idx].TightList ? "\n" : "\n\n");
            sb.Append(chunks[idx].Text);
        }
        return sb.ToString();
    }

    private static string? RenderBlockElement(MiniDom.Element el, Context ctx)
    {
        switch (el.Tag)
        {
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
            {
                var level = int.TryParse(el.Tag.AsSpan(1), out var lv) ? lv : 1;
                var content = FinalizeParagraphLine(RenderInlines(el.Children, ctx), isHeading: true);
                return content.Length == 0 ? null : new string('#', level) + " " + content;
            }
            case "p":
            {
                var content = FinalizeParagraphLine(RenderInlines(el.Children, ctx));
                return content.Length == 0 ? null : content;
            }
            case "div" or "section" or "article" or "header" or "footer" or "main" or "aside" or "nav":
                return RenderBlocks(el.Children, ctx);
            case "hr":
                return "---";
            case "blockquote":
            {
                var inner = RenderBlocks(el.Children, ctx);
                return inner.Length == 0 ? null : string.Join("\n", inner.Split('\n').Select(l => l.Length == 0 ? ">" : "> " + l));
            }
            case "pre":
            {
                var (codeText, lang) = ExtractPreCode(el);
                var body = codeText.EndsWith('\n') ? codeText[..^1] : codeText;
                var fence = BacktickFence(body);
                return $"{fence}{lang}\n{body}\n{fence}";
            }
            case "ul":
                return RenderList(el, ordered: false, ctx);
            case "ol":
                return RenderList(el, ordered: true, ctx);
            case "table":
                return RenderTable(el, ctx);
            default:
            {
                var content = FinalizeParagraphLine(RenderInlines(el.Children, ctx));
                return content.Length == 0 ? null : content;
            }
        }
    }

    private static string? RenderList(MiniDom.Element listEl, bool ordered, Context ctx)
    {
        var startNum = ordered && listEl.Attrs.TryGetValue("start", out var st) && int.TryParse(st, out var sn) ? sn : 1;
        var lines = new List<string>();
        var number = startNum;
        var indent = new string(' ', ctx.ListDepth * 2);

        foreach (var child in listEl.Children)
        {
            if (child is not MiniDom.Node.Elem(var li) || li.Tag != "li" || IsHidden(li)) continue;
            var checkboxPrefix = "";
            var inlineChildren = new List<MiniDom.Node>();
            var nestedLists = new List<MiniDom.Element>();

            foreach (var sub in li.Children)
            {
                if (sub is MiniDom.Node.Elem(var subEl))
                {
                    if (DroppedTags.Contains(subEl.Tag) || IsHidden(subEl)) continue;
                    if (subEl.Tag == "input" && subEl.Attrs.TryGetValue("type", out var tp) && tp.Equals("checkbox", StringComparison.OrdinalIgnoreCase))
                    {
                        var isChecked = subEl.Attrs.TryGetValue("checked", out var cv) && !cv.Equals("false", StringComparison.OrdinalIgnoreCase);
                        checkboxPrefix = isChecked ? "[x] " : "[ ] ";
                        continue;
                    }
                    if (subEl.Tag is "ul" or "ol")
                    {
                        nestedLists.Add(subEl);
                        continue;
                    }
                }
                inlineChildren.Add(sub);
            }

            var marker = ordered ? $"{number}. " : "- ";
            number++;
            var textPart = FinalizeParagraphLine(RenderInlines(inlineChildren, ctx));
            lines.Add($"{indent}{marker}{checkboxPrefix}{textPart}".TrimEnd());

            ctx.ListDepth++;
            foreach (var nested in nestedLists)
            {
                if (RenderList(nested, ordered: nested.Tag == "ol", ctx) is { Length: > 0 } subRendered)
                    lines.Add(subRendered);
            }
            ctx.ListDepth--;
        }
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    private static string? RenderTable(MiniDom.Element tableEl, Context ctx)
    {
        var rows = new List<List<MiniDom.Element>>();
        CollectTableRows(tableEl, rows);
        if (rows.Count == 0) return null;
        var colCount = rows.Max(r => r.Count);
        if (colCount <= 0) return null;

        var prevInTable = ctx.InTable;
        ctx.InTable = true;
        try
        {
            string FormatRow(List<MiniDom.Element> cells)
            {
                var parts = new List<string>(colCount);
                for (var c = 0; c < colCount; c++)
                {
                    var raw = c < cells.Count ? RenderInlines(cells[c].Children, ctx) : "";
                    var normalized = CollapseSpaces(raw).Trim().Replace("|", "\\|", StringComparison.Ordinal);
                    parts.Add($" {normalized} ");
                }
                return "|" + string.Join("|", parts) + "|";
            }

            var ruleLine = "|" + string.Join("|", Enumerable.Repeat(" --- ", colCount)) + "|";
            var outLines = new List<string>(rows.Count + 1) { FormatRow(rows[0]), ruleLine };
            foreach (var row in rows.Skip(1)) outLines.Add(FormatRow(row));
            return string.Join("\n", outLines);
        }
        finally
        {
            ctx.InTable = prevInTable;
        }
    }

    private static void CollectTableRows(MiniDom.Element el, List<List<MiniDom.Element>> rows)
    {
        foreach (var child in el.Children)
        {
            if (child is not MiniDom.Node.Elem(var sub) || IsHidden(sub)) continue;
            if (sub.Tag == "tr")
            {
                var cells = sub.Children
                    .OfType<MiniDom.Node.Elem>()
                    .Select(n => n.El)
                    .Where(c => c.Tag is "th" or "td" && !IsHidden(c))
                    .ToList();
                if (cells.Count > 0) rows.Add(cells);
            }
            else if (sub.Tag is "thead" or "tbody" or "tfoot")
            {
                CollectTableRows(sub, rows);
            }
        }
    }

    private static (string Text, string Lang) ExtractPreCode(MiniDom.Element pre)
    {
        var lang = ExtractLanguage(pre);
        var codeEl = pre.Children.OfType<MiniDom.Node.Elem>().Select(n => n.El).FirstOrDefault(e => e.Tag == "code");
        if (codeEl is not null)
        {
            if (lang.Length == 0) lang = ExtractLanguage(codeEl);
            return (PlainRawText(codeEl.Children), lang);
        }
        return (PlainRawText(pre.Children), lang);
    }

    private static string ExtractLanguage(MiniDom.Element el)
    {
        if (!el.Attrs.TryGetValue("class", out var cls)) return "";
        foreach (var token in cls.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith("language-", StringComparison.Ordinal)) return token["language-".Length..];
            if (token.StartsWith("lang-", StringComparison.Ordinal)) return token["lang-".Length..];
        }
        return "";
    }

    private static string PlainRawText(List<MiniDom.Node> nodes)
    {
        var sb = new StringBuilder();
        foreach (var node in nodes)
        {
            switch (node)
            {
                case MiniDom.Node.Text(var s):
                    sb.Append(s);
                    break;
                case MiniDom.Node.Elem(var el):
                    if (DroppedTags.Contains(el.Tag) || IsHidden(el)) continue;
                    if (el.Tag == "br") sb.Append('\n');
                    else sb.Append(PlainRawText(el.Children));
                    break;
            }
        }
        return sb.ToString();
    }

    private static string BacktickFence(string code)
    {
        var maxTicks = 2;
        var cur = 0;
        foreach (var ch in code)
        {
            if (ch == '`') { cur++; maxTicks = Math.Max(maxTicks, cur); }
            else cur = 0;
        }
        return new string('`', maxTicks + 1);
    }

    private const string HardBreakSentinel = "\u0000BR\u0000";

    private static string RenderInlines(List<MiniDom.Node> nodes, Context ctx)
    {
        var sb = new StringBuilder();
        foreach (var node in nodes)
        {
            switch (node)
            {
                case MiniDom.Node.Text(var raw):
                    sb.Append(EscapeInlineText(NormalizeInlineWhitespace(raw)));
                    break;
                case MiniDom.Node.Elem(var el):
                    if (!DroppedTags.Contains(el.Tag) && !IsHidden(el))
                        sb.Append(RenderInlineElement(el, ctx));
                    break;
            }
        }
        return sb.ToString();
    }

    private static string RenderInlineElement(MiniDom.Element el, Context ctx)
    {
        var flags = StyleFlags(el);
        switch (el.Tag)
        {
            case "br":
                return ctx.InTable ? " " : HardBreakSentinel;
            case "b" or "strong":
                return WrapInlineMarker("**", el, ctx.BoldDepth > 0, ctx, () => ctx.BoldDepth++, () => ctx.BoldDepth--);
            case "i" or "em":
                return WrapInlineMarker("*", el, ctx.ItalicDepth > 0, ctx, () => ctx.ItalicDepth++, () => ctx.ItalicDepth--);
            case "s" or "strike" or "del":
                return WrapInlineMarker("~~", el, ctx.StrikeDepth > 0, ctx, () => ctx.StrikeDepth++, () => ctx.StrikeDepth--);
            case "u":
            {
                var inner = RenderInlines(el.Children, ctx);
                return inner.Length == 0 ? "" : $"<u>{inner}</u>";
            }
            case "code":
                return FormatInlineCode(PlainRawText(el.Children));
            case "a":
            {
                var inner = CollapseSpaces(RenderInlines(el.Children, ctx)).Trim();
                if (!el.Attrs.TryGetValue("href", out var hrefRaw) || string.IsNullOrWhiteSpace(hrefRaw)) return inner;
                var rawHref = hrefRaw.Trim();
                var lower = rawHref.ToLowerInvariant();
                if (lower.StartsWith("javascript:", StringComparison.Ordinal) ||
                    lower.StartsWith("vbscript:", StringComparison.Ordinal) ||
                    lower.StartsWith("data:text/html", StringComparison.Ordinal))
                {
                    return inner;
                }
                if (UnescapeForComparison(inner) == rawHref &&
                    (lower.StartsWith("http://", StringComparison.Ordinal) ||
                     lower.StartsWith("https://", StringComparison.Ordinal) ||
                     lower.StartsWith("mailto:", StringComparison.Ordinal)))
                {
                    return $"<{rawHref}>";
                }
                return inner.Length == 0 ? rawHref : $"[{inner}]({rawHref})";
            }
            case "img":
            {
                if (!el.Attrs.TryGetValue("src", out var srcRaw) || string.IsNullOrWhiteSpace(srcRaw)) return "";
                var alt = el.Attrs.GetValueOrDefault("alt", "").Replace("]", "\\]", StringComparison.Ordinal);
                return $"![{alt}]({srcRaw.Trim()})";
            }
            default:
            {
                var result = flags.Bold && ctx.BoldDepth == 0
                    ? WrapInlineMarker("**", el, false, ctx, () => ctx.BoldDepth++, () => ctx.BoldDepth--)
                    : RenderInlines(el.Children, ctx);
                if (flags.Italic && ctx.ItalicDepth == 0) result = WrapTextWithMarker("*", result);
                if (flags.Strike && ctx.StrikeDepth == 0) result = WrapTextWithMarker("~~", result);
                return result;
            }
        }
    }

    private static string WrapInlineMarker(string marker, MiniDom.Element el, bool alreadyActive, Context ctx, Action enter, Action exit)
    {
        enter();
        var inner = RenderInlines(el.Children, ctx);
        exit();
        return alreadyActive ? inner : WrapTextWithMarker(marker, inner);
    }

    private static string WrapTextWithMarker(string marker, string text)
    {
        if (text.Length == 0) return "";
        var hasLead = char.IsWhiteSpace(text[0]);
        var hasTrail = char.IsWhiteSpace(text[^1]);
        var core = text.Trim();
        if (core.Length == 0) return hasLead || hasTrail ? " " : "";
        return (hasLead ? " " : "") + marker + core + marker + (hasTrail ? " " : "");
    }

    private static string FormatInlineCode(string code)
    {
        if (code.Length == 0) return "";
        var maxRun = 0;
        var cur = 0;
        foreach (var ch in code)
        {
            if (ch == '`') { cur++; maxRun = Math.Max(maxRun, cur); }
            else cur = 0;
        }
        var ticks = new string('`', maxRun + 1);
        var needsSpace = code.StartsWith('`') || code.EndsWith('`');
        return needsSpace ? $"{ticks} {code} {ticks}" : $"{ticks}{code}{ticks}";
    }

    private static string NormalizeInlineWhitespace(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        var prevSpace = false;
        foreach (var ch in raw)
        {
            if (ch is ' ' or '\t' or '\n' or '\r' or '\u00A0')
            {
                if (!prevSpace) { sb.Append(' '); prevSpace = true; }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }

    private static string EscapeInlineText(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '*': sb.Append("\\*"); break;
                case '[': sb.Append("\\["); break;
                case ']': sb.Append("\\]"); break;
                case '<': sb.Append("\\<"); break;
                default: sb.Append(ch); break;
            }
        }
        return sb.ToString();
    }

    private static string UnescapeForComparison(string s) =>
        s.Replace("\\*", "*", StringComparison.Ordinal)
            .Replace("\\[", "[", StringComparison.Ordinal)
            .Replace("\\]", "]", StringComparison.Ordinal)
            .Replace("\\<", "<", StringComparison.Ordinal)
            .Replace("\\\\", "\\", StringComparison.Ordinal);

    private static string CollapseSpaces(string s)
    {
        var sb = new StringBuilder(s.Length);
        var prevSpace = false;
        foreach (var ch in s)
        {
            if (ch == ' ')
            {
                if (!prevSpace) { sb.Append(' '); prevSpace = true; }
            }
            else { sb.Append(ch); prevSpace = false; }
        }
        return sb.ToString();
    }

    private static string FinalizeParagraphLine(string raw, bool isHeading = false)
    {
        var segments = raw.Split(HardBreakSentinel, StringSplitOptions.None);
        var cleaned = segments.Select(seg =>
        {
            var collapsed = CollapseSpaces(seg).Trim(' ');
            return isHeading ? collapsed : EscapeLineLeadingTriggers(collapsed);
        });
        return string.Join(isHeading ? " " : "  \n", cleaned);
    }

    private static string EscapeLineLeadingTriggers(string line)
    {
        if (line.Length == 0) return line;
        var d = 0;
        while (d < line.Length && line[d] is >= '0' and <= '9') d++;
        if (d > 0 && d + 1 < line.Length && line[d] == '.' && line[d + 1] == ' ')
            return line[..d] + "\\." + line[(d + 1)..];
        if (line.StartsWith("- ", StringComparison.Ordinal) ||
            line.StartsWith("+ ", StringComparison.Ordinal) ||
            line.StartsWith("> ", StringComparison.Ordinal))
        {
            return "\\" + line;
        }
        if (line[0] == '#')
        {
            var h = 0;
            while (h < line.Length && line[h] == '#') h++;
            if (h <= 6 && (h == line.Length || line[h] == ' ')) return "\\" + line;
        }
        return line;
    }

    private static class MiniDom
    {
        public abstract record Node
        {
            private Node() { }
            public sealed record Text(string Value) : Node;
            public sealed record Elem(Element El) : Node;
        }

        public sealed class Element(string tag, Dictionary<string, string> attrs)
        {
            public string Tag { get; } = tag;
            public Dictionary<string, string> Attrs { get; } = attrs;
            public List<Node> Children { get; } = [];
        }

        private static readonly HashSet<string> VoidTags =
        [
            "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
        ];

        public static Element Parse(string html)
        {
            var root = new Element("root", []);
            if (html.Length == 0) return root;
            var units = new Units(html);
            var stack = new List<Element> { root };
            var i = 0;

            void AppendText(int from, int to)
            {
                if (from >= to) return;
                var decoded = Entity.Decode(units, from, to);
                if (decoded.Length > 0) stack[^1].Children.Add(new Node.Text(decoded));
            }

            while (i < units.Count)
            {
                var lt = units.Find('<', i, units.Count);
                if (lt < 0)
                {
                    AppendText(i, units.Count);
                    break;
                }
                AppendText(i, lt);

                if (lt + 1 < units.Count && units[lt + 1] is '!' or '?')
                {
                    var gt = units.Find('>', lt + 2, units.Count);
                    if (gt >= 0) { i = gt + 1; continue; }
                    break;
                }

                if (ReadTag(units, lt) is not { } parsed)
                {
                    AppendText(lt, lt + 1);
                    i = lt + 1;
                    continue;
                }
                i = parsed.Next;

                if (parsed.IsClosing)
                {
                    for (var idx = stack.Count - 1; idx >= 1; idx--)
                    {
                        if (stack[idx].Tag == parsed.Tag)
                        {
                            while (stack.Count > idx)
                            {
                                var finished = stack[^1];
                                stack.RemoveAt(stack.Count - 1);
                                stack[^1].Children.Add(new Node.Elem(finished));
                            }
                            break;
                        }
                    }
                    continue;
                }

                if ((parsed.Tag == "p" && stack[^1].Tag == "p") || (parsed.Tag == "li" && stack[^1].Tag == "li"))
                {
                    var finished = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    stack[^1].Children.Add(new Node.Elem(finished));
                }

                if (parsed.Tag is "script" or "style")
                {
                    var closeMarker = "</" + parsed.Tag;
                    var rest = units.Text(i, units.Count);
                    var closeIdx = rest.IndexOf(closeMarker, StringComparison.OrdinalIgnoreCase);
                    var gtIdx = closeIdx >= 0 ? rest.IndexOf('>', closeIdx + closeMarker.Length) : -1;
                    i = gtIdx >= 0 ? i + gtIdx + 1 : units.Count;
                    continue;
                }

                var element = new Element(parsed.Tag, parsed.Attrs);
                if (parsed.IsSelfClosing || VoidTags.Contains(parsed.Tag))
                    stack[^1].Children.Add(new Node.Elem(element));
                else stack.Add(element);
            }

            while (stack.Count > 1)
            {
                var finished = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                stack[^1].Children.Add(new Node.Elem(finished));
            }
            return stack[0];
        }

        private readonly record struct TagToken(string Tag, Dictionary<string, string> Attrs, bool IsClosing, bool IsSelfClosing, int Next);

        private static TagToken? ReadTag(Units units, int lt)
        {
            var p = lt + 1;
            if (p >= units.Count) return null;
            var isClosing = false;
            if (units[p] == '/') { isClosing = true; p++; }
            var nameStart = p;
            while (p < units.Count && IsTagNameChar(units[p], first: p == nameStart)) p++;
            if (p <= nameStart) return null;
            var tag = units.Text(nameStart, p).ToLowerInvariant();
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);

            while (p < units.Count)
            {
                while (p < units.Count && IsHtmlSpace(units[p])) p++;
                if (p >= units.Count) return null;
                if (units[p] == '>') return new TagToken(tag, attrs, isClosing, false, p + 1);
                if (units[p] == '/' && p + 1 < units.Count && units[p + 1] == '>')
                    return new TagToken(tag, attrs, isClosing, true, p + 2);
                var attrStart = p;
                while (p < units.Count && !IsHtmlSpace(units[p]) && units[p] is not ('=' or '>' or '/')) p++;
                if (p == attrStart) { p++; continue; }
                var attrName = units.Text(attrStart, p).ToLowerInvariant();
                while (p < units.Count && IsHtmlSpace(units[p])) p++;
                var attrVal = "";
                if (p < units.Count && units[p] == '=')
                {
                    p++;
                    while (p < units.Count && IsHtmlSpace(units[p])) p++;
                    if (p < units.Count && units[p] is '"' or '\'')
                    {
                        var quote = units[p++];
                        var valStart = p;
                        while (p < units.Count && units[p] != quote) p++;
                        attrVal = Entity.Decode(units, valStart, p);
                        if (p < units.Count) p++;
                    }
                    else
                    {
                        var valStart = p;
                        while (p < units.Count && !IsHtmlSpace(units[p]) && units[p] != '>') p++;
                        attrVal = Entity.Decode(units, valStart, p);
                    }
                }
                attrs[attrName] = attrVal;
            }
            return null;
        }

        private static bool IsTagNameChar(char ch, bool first)
        {
            var isAlpha = ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z');
            return first ? isAlpha : isAlpha || ch is (>= '0' and <= '9') or '-' or ':';
        }

        private static bool IsHtmlSpace(char ch) => ch is ' ' or '\t' or '\n' or '\r' or '\f';
    }
}
