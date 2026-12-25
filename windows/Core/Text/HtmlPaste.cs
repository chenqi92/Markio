using System.Text;
using System.Text.RegularExpressions;

namespace Markio.Text;

/// <summary>
/// 从网页、剪藏、导入包、Word、电子表格转成干净的 Markdown。
/// 规则和共用用例在 <c>dialect/paste.json</c> 与 <c>intake/</c>。
/// </summary>
public static partial class HtmlPaste
{
    public readonly record struct Conversion(string Markdown, int MergedCells = 0);

    [GeneratedRegex(@"<script\b([^>]*?\btype\s*=\s*[""']math/tex[^""']*[""'][^>]*)>([\s\S]*?)</script>", RegexOptions.IgnoreCase)]
    private static partial Regex MathScriptRegex();

    public static string ToMarkdown(string html, bool keepVisibilityHidden = false) =>
        Convert(html, keepVisibilityHidden).Markdown;

    public static Conversion Convert(string html, bool keepVisibilityHidden = false)
    {
        if (string.IsNullOrEmpty(html)) return new Conversion("");
        var rescued = RescueMathScripts(html);
        var cleaned = StripCommentsAndConditionals(rescued);
        var root = MiniDom.Parse(cleaned);
        var ctx = new Context { KeepVisibilityHidden = keepVisibilityHidden };
        return new Conversion(RenderBlocks(root.Children, ctx).Trim('\n'), ctx.MergedCells);
    }

    private static string RescueMathScripts(string src)
    {
        if (!src.Contains("math/tex", StringComparison.OrdinalIgnoreCase)) return src;
        return MathScriptRegex().Replace(src, m =>
        {
            var attrs = m.Groups[1].Value.ToLowerInvariant();
            var isDisplay = attrs.Contains("mode=display", StringComparison.Ordinal) || attrs.Contains("mode = display", StringComparison.Ordinal);
            var tex = m.Groups[2].Value.Trim();
            var escaped = tex
                .Replace("&", "&amp;", StringComparison.Ordinal)
                .Replace("\"", "&quot;", StringComparison.Ordinal)
                .Replace("<", "&lt;", StringComparison.Ordinal)
                .Replace(">", "&gt;", StringComparison.Ordinal);
            return $"<markio-math data-display=\"{(isDisplay ? "1" : "0")}\" data-tex=\"{escaped}\"></markio-math>";
        });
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
        public bool KeepVisibilityHidden;
        public int BoldDepth;
        public int ItalicDepth;
        public int StrikeDepth;
        public int HighlightDepth;
        public int ListDepth;
        public bool InTable;
        public int MergedCells;
        public string? PictureSourceUrl;
    }

    private static readonly HashSet<string> DroppedTags =
    [
        "script", "style", "head", "meta", "link", "title", "noscript", "template",
    ];

    private static readonly HashSet<string> BlockTags =
    [
        "html", "body", "en-note",
        "p", "div", "section", "article", "header", "footer", "main", "aside", "nav",
        "figure", "details", "dl",
        "h1", "h2", "h3", "h4", "h5", "h6",
        "ul", "ol", "li", "blockquote", "pre", "table", "hr",
    ];

    private static readonly HashSet<string> CodeNoiseClasses =
    [
        "gutter", "lineno", "rouge-gutter", "lnt", "ln",
        "react-syntax-highlighter-line-number", "code-snippet__line-index",
        "hljs-button", "copy-button",
    ];

    private static string[] ClassTokens(MiniDom.Element el) =>
        el.Attrs.TryGetValue("class", out var cls)
            ? [.. cls.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(t => t.ToLowerInvariant())]
            : [];

    private static bool HasClass(MiniDom.Element el, string name) =>
        ClassTokens(el).Contains(name.ToLowerInvariant(), StringComparer.Ordinal);

    private static bool IsCodeNoise(MiniDom.Element el) =>
        el.Tag is "button" or "svg" || ClassTokens(el).Any(CodeNoiseClasses.Contains);

    private static bool IsHidden(MiniDom.Element el, bool keepVisibilityHidden)
    {
        if (el.Attrs.ContainsKey("hidden")) return true;
        if (el.Attrs.TryGetValue("aria-hidden", out var ah) && ah.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            if (!HasClass(el, "katex") && !HasClass(el, "katex-display") && el.Tag is not ("mjx-container" or "mjx-math"))
                return true;
        }
        if (!el.Attrs.TryGetValue("style", out var styleRaw)) return false;
        var style = styleRaw.ToLowerInvariant();
        foreach (var decl in style.Split(';'))
        {
            var parts = decl.Split(':', 2);
            if (parts.Length != 2) continue;
            var (k, v) = (parts[0].Trim(), parts[1].Trim());
            if (k == "display" && v == "none") return true;
            if (!keepVisibilityHidden && k == "visibility" && v == "hidden") return true;
        }
        return false;
    }

    private static (bool Bold, bool Italic, bool Strike, bool Highlight) StyleFlags(MiniDom.Element el)
    {
        if (!el.Attrs.TryGetValue("style", out var styleRaw)) return (false, false, false, false);
        var (b, i, s, h) = (false, false, false, false);
        foreach (var decl in styleRaw.ToLowerInvariant().Split(';'))
        {
            var parts = decl.Split(':', 2);
            if (parts.Length != 2) continue;
            var (k, v) = (parts[0].Trim(), parts[1].Trim());
            if (k == "font-weight" && (v is "bold" or "bolder" || (int.TryParse(v, out var w) && w >= 600))) b = true;
            else if (k == "font-style" && v is "italic" or "oblique") i = true;
            else if (k is "text-decoration" or "text-decoration-line" && v.Contains("line-through", StringComparison.Ordinal)) s = true;
            else if (k == "background-color" && el.Tag == "span" && (v.Contains("yellow", StringComparison.Ordinal) || v.Contains("#ff", StringComparison.Ordinal) || v.Contains("rgb(255, 24", StringComparison.Ordinal) || v.Contains("rgb(254,", StringComparison.Ordinal))) h = true;
        }
        return (b, i, s, h);
    }

    private static bool IsWordListParagraph(MiniDom.Element el) =>
        el.Tag == "p" && el.Attrs.TryGetValue("class", out var cls) && cls.Contains("msolistparagraph", StringComparison.OrdinalIgnoreCase);

    private static string RenderParagraphNodes(List<MiniDom.Node> nodes, Context ctx)
    {
        var idx = 0;
        while (idx < nodes.Count && nodes[idx] is MiniDom.Node.Text(var ws) && string.IsNullOrWhiteSpace(ws)) idx++;
        if (idx < nodes.Count && nodes[idx] is MiniDom.Node.Elem(var first)
            && first.Tag == "input"
            && first.Attrs.TryGetValue("type", out var tp)
            && tp.Equals("checkbox", StringComparison.OrdinalIgnoreCase))
        {
            var isChecked = first.Attrs.ContainsKey("checked");
            var rest = FinalizeParagraphLine(RenderInlines(nodes.GetRange(idx + 1, nodes.Count - idx - 1), ctx));
            return $"- [{(isChecked ? "x" : " ")}]" + (rest.Length == 0 ? "" : " " + rest);
        }
        return FinalizeParagraphLine(RenderInlines(nodes, ctx));
    }

    private static string RenderBlocks(List<MiniDom.Node> nodes, Context ctx)
    {
        var chunks = new List<(string Text, bool TightList)>();
        var inlineBuffer = new List<MiniDom.Node>();

        void FlushInline()
        {
            if (inlineBuffer.Count == 0) return;
            var text = RenderParagraphNodes(inlineBuffer, ctx);
            inlineBuffer.Clear();
            if (text.Length > 0) chunks.Add((text, text.StartsWith("- [", StringComparison.Ordinal)));
        }

        foreach (var node in nodes)
        {
            switch (node)
            {
                case MiniDom.Node.Text:
                    inlineBuffer.Add(node);
                    break;
                case MiniDom.Node.Elem(var el):
                    if (ExtractMath(el) is { IsDisplay: true } math)
                    {
                        FlushInline();
                        if (math.Tex.Length > 0) chunks.Add(($"$$\n{math.Tex}\n$$", false));
                        continue;
                    }
                    if (DroppedTags.Contains(el.Tag) || IsCodeNoise(el) || IsHidden(el, ctx.KeepVisibilityHidden)) continue;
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
        if (ExtractHighlightedCodeBlock(el, ctx.KeepVisibilityHidden) is var (hlCode, hlLang))
            return FormatFencedCode(hlCode, hlLang);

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
                var content = RenderParagraphNodes(el.Children, ctx);
                return content.Length == 0 ? null : content;
            }
            case "figure":
                return RenderFigure(el, ctx);
            case "details":
                return RenderDetails(el, ctx);
            case "dl":
                return RenderDefinitionList(el, ctx);
            case "html" or "body" or "en-note" or "div" or "section" or "article" or "header" or "footer" or "main" or "aside" or "nav":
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
                var (codeText, lang) = ExtractPreCode(el, "", ctx.KeepVisibilityHidden);
                return FormatFencedCode(codeText, lang);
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

    private static string FormatFencedCode(string codeText, string lang)
    {
        var body = codeText.EndsWith('\n') ? codeText[..^1] : codeText;
        var fence = BacktickFence(body);
        return $"{fence}{lang}\n{body}\n{fence}";
    }

    private static string? RenderFigure(MiniDom.Element el, Context ctx)
    {
        var bodyNodes = new List<MiniDom.Node>();
        var captionText = "";
        foreach (var child in el.Children)
        {
            if (child is MiniDom.Node.Elem(var sub) && sub.Tag == "figcaption")
                captionText = FinalizeParagraphLine(RenderInlines(sub.Children, ctx));
            else bodyNodes.Add(child);
        }
        var body = RenderBlocks(bodyNodes, ctx);
        if (body.Length > 0 && captionText.Length > 0) return $"{body}\n\n*{captionText}*";
        return body.Length > 0 ? body : (captionText.Length > 0 ? $"*{captionText}*" : null);
    }

    private static string? RenderDetails(MiniDom.Element el, Context ctx)
    {
        var summaryText = "";
        var rest = new List<MiniDom.Node>();
        foreach (var child in el.Children)
        {
            if (child is MiniDom.Node.Elem(var sub) && sub.Tag == "summary" && summaryText.Length == 0)
                summaryText = FinalizeParagraphLine(RenderInlines(sub.Children, ctx), isHeading: true);
            else rest.Add(child);
        }
        var body = RenderBlocks(rest, ctx);
        if (summaryText.Length > 0 && body.Length > 0) return $"**{summaryText}**\n\n{body}";
        if (summaryText.Length > 0) return $"**{summaryText}**";
        return body.Length == 0 ? null : body;
    }

    private static string? RenderDefinitionList(MiniDom.Element el, Context ctx)
    {
        var parts = new List<string>();
        foreach (var child in el.Children)
        {
            if (child is not MiniDom.Node.Elem(var sub)) continue;
            if (sub.Tag == "dt")
            {
                var term = FinalizeParagraphLine(RenderInlines(sub.Children, ctx), isHeading: true);
                if (term.Length > 0) parts.Add($"**{term}**");
            }
            else if (sub.Tag == "dd")
            {
                var desc = RenderBlocks(sub.Children, ctx);
                if (desc.Length > 0) parts.Add(desc);
            }
        }
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    private static string? RenderList(MiniDom.Element listEl, bool ordered, Context ctx)
    {
        var startNum = ordered && listEl.Attrs.TryGetValue("start", out var st) && int.TryParse(st, out var sn) ? sn : 1;
        var lines = new List<string>();
        var number = startNum;
        var indent = new string(' ', ctx.ListDepth * 2);

        foreach (var child in listEl.Children)
        {
            if (child is not MiniDom.Node.Elem(var li) || li.Tag != "li" || IsHidden(li, ctx.KeepVisibilityHidden)) continue;
            var checkboxPrefix = "";
            var inlineChildren = new List<MiniDom.Node>();
            var nestedLists = new List<MiniDom.Element>();

            foreach (var sub in li.Children)
            {
                if (sub is MiniDom.Node.Elem(var subEl))
                {
                    if (DroppedTags.Contains(subEl.Tag) || IsHidden(subEl, ctx.KeepVisibilityHidden)) continue;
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
        CollectTableRows(tableEl, ctx.KeepVisibilityHidden, rows);
        if (rows.Count == 0) return null;

        var prevInTable = ctx.InTable;
        ctx.InTable = true;
        try
        {
            var grid = new List<List<string>>();
            var occupied = new HashSet<int>();
            static int CellKey(int r, int c) => (r << 16) | c;
            void SetCell(int r, int c, string v)
            {
                while (grid.Count <= r) grid.Add([]);
                while (grid[r].Count <= c) grid[r].Add("");
                grid[r][c] = v;
            }

            var maxCols = 0;
            for (var r = 0; r < rows.Count; r++)
            {
                var col = 0;
                foreach (var cell in rows[r])
                {
                    while (occupied.Contains(CellKey(r, col)))
                    {
                        SetCell(r, col, "");
                        col++;
                    }
                    var colspan = cell.Attrs.TryGetValue("colspan", out var cs) && int.TryParse(cs.Trim(), out var csn) ? Math.Clamp(csn, 1, 64) : 1;
                    var rowspan = cell.Attrs.TryGetValue("rowspan", out var rs) && int.TryParse(rs.Trim(), out var rsn) ? Math.Clamp(rsn, 1, 256) : 1;
                    if (colspan > 1 || rowspan > 1) ctx.MergedCells++;
                    var raw = RenderInlines(cell.Children, ctx);
                    var normalized = CollapseSpaces(raw).Trim().Replace("|", "\\|", StringComparison.Ordinal);
                    for (var dr = 0; dr < rowspan; dr++)
                    {
                        for (var dc = 0; dc < colspan; dc++)
                        {
                            occupied.Add(CellKey(r + dr, col + dc));
                            SetCell(r + dr, col + dc, dr == 0 && dc == 0 ? normalized : "");
                        }
                    }
                    col += colspan;
                    maxCols = Math.Max(maxCols, col);
                }
                while (occupied.Contains(CellKey(r, col)))
                {
                    col++;
                    maxCols = Math.Max(maxCols, col);
                }
            }
            if (maxCols <= 0 || grid.Count == 0) return null;

            string FormatGridRow(List<string> row)
            {
                var parts = new List<string>(maxCols);
                for (var c = 0; c < maxCols; c++)
                {
                    var text = c < row.Count ? row[c] : "";
                    parts.Add($" {text} ");
                }
                return "|" + string.Join("|", parts) + "|";
            }

            var ruleLine = "|" + string.Join("|", Enumerable.Repeat(" --- ", maxCols)) + "|";
            var outLines = new List<string>(grid.Count + 1) { FormatGridRow(grid[0]), ruleLine };
            foreach (var row in grid.Skip(1)) outLines.Add(FormatGridRow(row));
            return string.Join("\n", outLines);
        }
        finally
        {
            ctx.InTable = prevInTable;
        }
    }

    private static void CollectTableRows(MiniDom.Element el, bool keepVisibilityHidden, List<List<MiniDom.Element>> rows)
    {
        foreach (var child in el.Children)
        {
            if (child is not MiniDom.Node.Elem(var sub) || IsHidden(sub, keepVisibilityHidden)) continue;
            if (sub.Tag == "tr")
            {
                var cells = sub.Children
                    .OfType<MiniDom.Node.Elem>()
                    .Select(n => n.El)
                    .Where(c => c.Tag is "th" or "td" && !IsHidden(c, keepVisibilityHidden))
                    .ToList();
                if (cells.Count > 0) rows.Add(cells);
            }
            else if (sub.Tag is "thead" or "tbody" or "tfoot")
            {
                CollectTableRows(sub, keepVisibilityHidden, rows);
            }
        }
    }

    private static (string Code, string Lang)? ExtractHighlightedCodeBlock(MiniDom.Element el, bool keepVisibilityHidden)
    {
        var tokens = ClassTokens(el);
        var isBox = el.Tag is "figure" or "div" &&
            (tokens.Contains("highlight") || tokens.Contains("syntaxhighlighter") || tokens.Any(t => t.StartsWith("highlight-", StringComparison.Ordinal)));
        if (!isBox) return null;
        var inherited = ExtractLanguage(el);
        if (FindCodeTableCell(el) is { } codeCell)
        {
            return FindFirstElement(codeCell, "pre") is { } innerPre
                ? ExtractPreCode(innerPre, inherited, keepVisibilityHidden)
                : (PlainCodeText(codeCell.Children, keepVisibilityHidden), inherited);
        }
        return FindFirstElement(el, "pre") is { } pre ? ExtractPreCode(pre, inherited, keepVisibilityHidden) : null;
    }

    private static MiniDom.Element? FindCodeTableCell(MiniDom.Element root)
    {
        if (FindFirstElement(root, "table") is null) return null;
        var cells = new List<MiniDom.Element>();
        void Walk(MiniDom.Element e)
        {
            foreach (var child in e.Children)
            {
                if (child is not MiniDom.Node.Elem(var sub)) continue;
                if (sub.Tag == "td")
                {
                    var cls = ClassTokens(sub);
                    if (cls.Contains("code")) { cells.Insert(0, sub); return; }
                    if (cls.Contains("lntd")) cells.Add(sub);
                }
                Walk(sub);
            }
        }
        Walk(root);
        if (cells.Count > 0 && HasClass(cells[0], "code")) return cells[0];
        return cells.Count >= 2 ? cells[^1] : null;
    }

    private static MiniDom.Element? FindFirstElement(MiniDom.Element root, string tag)
    {
        foreach (var child in root.Children)
        {
            if (child is not MiniDom.Node.Elem(var sub)) continue;
            if (sub.Tag == tag) return sub;
            if (FindFirstElement(sub, tag) is { } found) return found;
        }
        return null;
    }

    private static (string Text, string Lang) ExtractPreCode(MiniDom.Element pre, string inheritedLang, bool keepVisibilityHidden)
    {
        var lang = ExtractLanguage(pre);
        if (lang.Length == 0) lang = inheritedLang;
        var codeChildren = pre.Children.OfType<MiniDom.Node.Elem>().Select(n => n.El).Where(e => e.Tag == "code" && !IsCodeNoise(e)).ToList();
        if (codeChildren.Count > 1)
        {
            if (lang.Length == 0) lang = ExtractLanguage(codeChildren[0]);
            return (string.Join("\n", codeChildren.Select(c => PlainCodeText(c.Children, keepVisibilityHidden))), lang);
        }
        if (codeChildren.Count == 1)
        {
            if (lang.Length == 0) lang = ExtractLanguage(codeChildren[0]);
            return (PlainCodeText(codeChildren[0].Children, keepVisibilityHidden), lang);
        }
        return (PlainCodeText(pre.Children, keepVisibilityHidden), lang);
    }

    private static readonly HashSet<string> PlainLangAliases = ["text", "plaintext", "plain", "nohighlight", "none"];

    private static string NormalizeCodeLang(string raw)
    {
        var cleaned = raw.Trim().ToLowerInvariant();
        return cleaned.Length == 0 || PlainLangAliases.Contains(cleaned) ? "" : cleaned;
    }

    private static string ExtractLanguage(MiniDom.Element el)
    {
        foreach (var attr in (string[])["data-lang", "data-language", "language"])
        {
            if (el.Attrs.TryGetValue(attr, out var v) && NormalizeCodeLang(v) is { Length: > 0 } norm) return norm;
        }
        var tokens = ClassTokens(el);
        foreach (var token in tokens)
        {
            foreach (var prefix in (string[])["language-", "lang-", "highlight-source-", "highlight-"])
            {
                if (token.StartsWith(prefix, StringComparison.Ordinal) && NormalizeCodeLang(token[prefix.Length..]) is { Length: > 0 } norm)
                    return norm;
            }
            if (token.StartsWith("code-snippet__", StringComparison.Ordinal) &&
                token is not ("code-snippet__fix" or "code-snippet__line-index") &&
                NormalizeCodeLang(token["code-snippet__".Length..]) is { Length: > 0 } csNorm)
            {
                return csNorm;
            }
        }
        if (el.Attrs.TryGetValue("class", out var cls) && cls.IndexOf("brush:", StringComparison.OrdinalIgnoreCase) is >= 0 and var bIdx)
        {
            var tail = cls[(bIdx + 6)..].TrimStart();
            var end = 0;
            while (end < tail.Length && (char.IsLetterOrDigit(tail[end]) || tail[end] is '-' or '+' or '#')) end++;
            if (NormalizeCodeLang(tail[..end]) is { Length: > 0 } bNorm) return bNorm;
        }
        var hIdx = Array.IndexOf(tokens, "highlight");
        if (hIdx >= 0 && hIdx + 1 < tokens.Length && NormalizeCodeLang(tokens[hIdx + 1]) is { Length: > 0 } hNorm)
            return hNorm;
        return "";
    }

    private static bool IsCodeLineElement(MiniDom.Element el) =>
        el.Attrs.ContainsKey("data-line") || (el.Tag is "span" or "div" && HasClass(el, "line"));

    private static string PlainCodeText(List<MiniDom.Node> nodes, bool keepVisibilityHidden)
    {
        var sb = new StringBuilder();
        var justEndedLineSpan = false;
        foreach (var node in nodes)
        {
            switch (node)
            {
                case MiniDom.Node.Text(var s):
                {
                    var normalized = s.Replace('\u00A0', ' ');
                    if (justEndedLineSpan && normalized.Trim(' ', '\t', '\r', '\n').Length == 0 && normalized.Contains('\n')) continue;
                    if (justEndedLineSpan && normalized.Length > 0)
                    {
                        sb.Append('\n');
                        justEndedLineSpan = false;
                    }
                    sb.Append(normalized);
                    break;
                }
                case MiniDom.Node.Elem(var el):
                    if (DroppedTags.Contains(el.Tag) || IsCodeNoise(el) || IsHidden(el, keepVisibilityHidden)) continue;
                    if (el.Tag == "br")
                    {
                        sb.Append('\n');
                        justEndedLineSpan = false;
                    }
                    else if (IsCodeLineElement(el))
                    {
                        if (justEndedLineSpan) sb.Append('\n');
                        sb.Append(PlainCodeText(el.Children, keepVisibilityHidden));
                        justEndedLineSpan = true;
                    }
                    else
                    {
                        if (justEndedLineSpan) { sb.Append('\n'); justEndedLineSpan = false; }
                        sb.Append(PlainCodeText(el.Children, keepVisibilityHidden));
                    }
                    break;
            }
        }
        return sb.ToString();
    }

    private static string PlainRawText(List<MiniDom.Node> nodes) => PlainCodeText(nodes, keepVisibilityHidden: true);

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

    private static (string Tex, bool IsDisplay)? ExtractMath(MiniDom.Element el)
    {
        if (el.Tag == "markio-math")
        {
            var tex = el.Attrs.GetValueOrDefault("data-tex", "").Trim();
            return tex.Length == 0 ? null : (tex, el.Attrs.GetValueOrDefault("data-display") == "1");
        }
        var isKatexDisplay = HasClass(el, "katex-display");
        if (isKatexDisplay || HasClass(el, "katex") || HasClass(el, "mwe-math-element"))
        {
            if (FindMathAnnotation(el) is { Length: > 0 } tex)
                return (tex, isKatexDisplay || HasClass(el, "mwe-math-fallback-image-display"));
            if (FindFirstElement(el, "img") is { } img && img.Attrs.GetValueOrDefault("alt", "").Trim() is { Length: > 0 } alt)
                return (alt, isKatexDisplay);
        }
        if (el.Tag is "mjx-container" or "mjx-math")
        {
            var isDisplay = el.Attrs.GetValueOrDefault("display", "").Equals("true", StringComparison.OrdinalIgnoreCase) || HasClass(el, "mathjax_display");
            if (FirstNonEmptyAttr(el, ["data-latex", "data-tex", "data-math"]) is { } direct) return (direct, isDisplay);
            if (FindOutermostDataLatex(el) is { } inner) return (inner, isDisplay);
            if (FindMathAnnotation(el) is { } ann) return (ann, isDisplay);
        }
        if (FirstNonEmptyAttr(el, ["data-latex", "data-tex", "data-math"]) is { } dAttr)
        {
            var isDisplay = el.Tag == "div" || el.Attrs.GetValueOrDefault("display", "").Equals("true", StringComparison.OrdinalIgnoreCase);
            return (dAttr, isDisplay);
        }
        if (el.Tag == "math")
        {
            var isDisplay = el.Attrs.GetValueOrDefault("display", "").Equals("block", StringComparison.OrdinalIgnoreCase);
            if (el.Attrs.GetValueOrDefault("alttext", "").Trim() is { Length: > 0 } alt) return (alt, isDisplay);
            if (FindMathAnnotation(el) is { } ann) return (ann, isDisplay);
        }
        if (el.Tag == "img")
        {
            if (el.Attrs.TryGetValue("src", out var src) && ExtractImageFormulaTex(src) is { } tex) return (tex, false);
            if ((HasClass(el, "latex") || HasClass(el, "tex")) && el.Attrs.GetValueOrDefault("alt", "").Trim() is { Length: > 0 } alt)
                return (alt, false);
        }
        return null;
    }

    private static string? FirstNonEmptyAttr(MiniDom.Element el, string[] keys)
    {
        foreach (var k in keys)
        {
            if (el.Attrs.TryGetValue(k, out var v) && v.Trim() is { Length: > 0 } trimmed) return trimmed;
        }
        return null;
    }

    private static string? FindOutermostDataLatex(MiniDom.Element root)
    {
        foreach (var child in root.Children)
        {
            if (child is not MiniDom.Node.Elem(var sub)) continue;
            if (FirstNonEmptyAttr(sub, ["data-latex", "data-tex", "data-math"]) is { } v) return v;
            if (FindOutermostDataLatex(sub) is { } nested) return nested;
        }
        return null;
    }

    private static string? FindMathAnnotation(MiniDom.Element root)
    {
        foreach (var child in root.Children)
        {
            if (child is not MiniDom.Node.Elem(var sub)) continue;
            if (HasClass(sub, "katex-html")) continue;
            if (sub.Tag == "annotation")
            {
                var enc = sub.Attrs.GetValueOrDefault("encoding", "").ToLowerInvariant();
                if (enc.Length == 0 || enc.Contains("tex", StringComparison.Ordinal))
                {
                    var raw = PlainRawText(sub.Children).Trim();
                    if (raw.Length > 0) return raw;
                }
            }
            if (FindMathAnnotation(sub) is { } found) return found;
        }
        return null;
    }

    private static string? ExtractImageFormulaTex(string url)
    {
        var lower = url.ToLowerInvariant();
        if (!lower.Contains("equation?", StringComparison.Ordinal) &&
            !lower.Contains("latex.php?", StringComparison.Ordinal) &&
            !(lower.Contains("cht=tx", StringComparison.Ordinal) && lower.Contains("chl=", StringComparison.Ordinal)))
        {
            return null;
        }
        var qIdx = url.IndexOf('?');
        if (qIdx < 0) return null;
        var query = url[(qIdx + 1)..].Split('#', 2)[0];
        foreach (var pair in query.Split('&'))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length != 2) continue;
            var key = kv[0].ToLowerInvariant();
            if (key is "tex" or "latex" or "chl")
            {
                var decoded = Uri.UnescapeDataString(kv[1].Replace('+', ' ')).Trim();
                if (decoded.Length > 0) return decoded;
            }
        }
        return null;
    }

    private static readonly string[] LazyImgAttrs =
    [
        "data-current-src", "currentsrc",
        "data-original", "data-original-src", "data-actualsrc", "data-src", "data-lazy-src", "data-url", "data-echo",
    ];

    private static bool IsPlaceholderImageSrc(string src)
    {
        var s = src.Trim();
        if (s.Length == 0 || s.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.StartsWith("data:image/gif;base64,R0lGOD", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.StartsWith("data:image/svg+xml", StringComparison.OrdinalIgnoreCase) && s.Length < 240) return true;
        if (s.StartsWith("data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAAB", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static string NormalizeImageUrl(string raw)
    {
        var s = raw.Trim();
        return s.StartsWith("//", StringComparison.Ordinal) ? "https:" + s : s;
    }

    private static string? PickBestImageSrc(MiniDom.Element el, string? pictureFallback)
    {
        foreach (var key in LazyImgAttrs)
        {
            if (el.Attrs.TryGetValue(key, out var v) && v.Trim() is { Length: > 0 } tv && !IsPlaceholderImageSrc(tv))
                return NormalizeImageUrl(tv);
        }
        if ((el.Attrs.GetValueOrDefault("data-srcset") ?? el.Attrs.GetValueOrDefault("srcset")) is { } srcset &&
            ParseBestSrcsetUrl(srcset) is { } best)
        {
            return NormalizeImageUrl(best);
        }
        if (!string.IsNullOrEmpty(pictureFallback)) return NormalizeImageUrl(pictureFallback);
        return el.Attrs.TryGetValue("src", out var src) && src.Trim() is { Length: > 0 } ts ? NormalizeImageUrl(ts) : null;
    }

    public static string? ParseBestSrcsetUrl(string srcset)
    {
        var n = srcset.Length;
        var i = 0;
        static bool IsSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';
        string? bestUrl = null;
        var bestScore = -1.0;

        while (i < n)
        {
            while (i < n && (IsSpace(srcset[i]) || srcset[i] == ',')) i++;
            if (i >= n) break;
            var urlStart = i;
            while (i < n && !IsSpace(srcset[i])) i++;
            var url = srcset[urlStart..i];
            var endedWithComma = false;
            while (url.EndsWith(','))
            {
                url = url[..^1];
                endedWithComma = true;
            }
            var descriptor = "";
            if (!endedWithComma)
            {
                while (i < n && IsSpace(srcset[i])) i++;
                var descStart = i;
                var parenDepth = 0;
                while (i < n)
                {
                    var c = srcset[i];
                    if (c == '(') parenDepth++;
                    else if (c == ')' && parenDepth > 0) parenDepth--;
                    else if (c == ',' && parenDepth == 0) { i++; break; }
                    i++;
                }
                var descEnd = i > descStart && srcset[i - 1] == ',' ? i - 1 : i;
                descriptor = srcset[descStart..descEnd].Trim();
            }
            if (url.Length == 0 || IsPlaceholderImageSrc(url)) continue;
            var score = 1.0;
            var firstToken = descriptor.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() ?? "";
            if (firstToken.EndsWith('w') && double.TryParse(firstToken[..^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var w))
                score = w * 1000.0;
            else if (firstToken.EndsWith('x') && double.TryParse(firstToken[..^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x))
                score = x;
            if (score >= bestScore)
            {
                bestScore = score;
                bestUrl = url;
            }
        }
        return bestUrl;
    }

    private const string HardBreakSentinel = "\u0000BR\u0000";

    private static readonly HashSet<char> CjkBoundaryPunct = ['：', '；', '，', '。', '！', '？', '、', '）', '】', '》', '”', '’'];

    private static string RenderInlines(List<MiniDom.Node> nodes, Context ctx)
    {
        var pieces = new List<string>();
        foreach (var node in nodes)
        {
            switch (node)
            {
                case MiniDom.Node.Text(var raw):
                {
                    var piece = EscapeInlineText(NormalizeInlineWhitespace(raw));
                    if (piece.Length > 0) pieces.Add(piece);
                    break;
                }
                case MiniDom.Node.Elem(var el):
                    if (ExtractMath(el) is { } math)
                    {
                        if (math.Tex.Length > 0) pieces.Add(math.IsDisplay ? $"$${math.Tex}$$" : $"${math.Tex}$");
                        continue;
                    }
                    if (!DroppedTags.Contains(el.Tag) && !IsCodeNoise(el) && !IsHidden(el, ctx.KeepVisibilityHidden))
                    {
                        var piece = RenderInlineElement(el, ctx);
                        if (piece.Length > 0) pieces.Add(piece);
                    }
                    break;
            }
        }
        return FixCjkEmphasisBoundaries(pieces);
    }

    private static string FixCjkEmphasisBoundaries(List<string> pieces)
    {
        if (pieces.Count == 0) return "";
        for (var idx = 0; idx < pieces.Count - 1; idx++)
        {
            var cur = pieces[idx];
            var nxt = pieces[idx + 1];
            if (nxt.Length == 0 || char.IsWhiteSpace(nxt[0])) continue;
            foreach (var marker in (string[])["**", "*"])
            {
                if (cur.StartsWith(marker, StringComparison.Ordinal) &&
                    cur.EndsWith(marker, StringComparison.Ordinal) &&
                    cur.Length > marker.Length * 2 + 1 &&
                    (marker == "**" || !cur.StartsWith("**", StringComparison.Ordinal)))
                {
                    var lastInner = cur[^(marker.Length + 1)];
                    if (CjkBoundaryPunct.Contains(lastInner))
                    {
                        pieces[idx] = cur[..^(marker.Length + 1)] + marker + lastInner;
                        break;
                    }
                }
            }
        }
        return string.Concat(pieces);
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
            case "mark":
                return WrapInlineMarker("==", el, ctx.HighlightDepth > 0, ctx, () => ctx.HighlightDepth++, () => ctx.HighlightDepth--);
            case "u":
            {
                var inner = RenderInlines(el.Children, ctx);
                return inner.Length == 0 ? "" : $"<u>{inner}</u>";
            }
            case "code":
                return FormatInlineCode(PlainRawText(el.Children));
            case "picture":
            {
                string? bestSource = null;
                foreach (var child in el.Children)
                {
                    if (child is MiniDom.Node.Elem(var sub) && sub.Tag == "source" &&
                        (sub.Attrs.GetValueOrDefault("srcset") ?? sub.Attrs.GetValueOrDefault("data-srcset")) is { } ss &&
                        ParseBestSrcsetUrl(ss) is { } cand)
                    {
                        bestSource = cand;
                        break;
                    }
                }
                var prev = ctx.PictureSourceUrl;
                ctx.PictureSourceUrl = bestSource;
                var rendered = RenderInlines(el.Children, ctx);
                ctx.PictureSourceUrl = prev;
                return rendered;
            }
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
                if (PickBestImageSrc(el, ctx.PictureSourceUrl) is not { Length: > 0 } src) return "";
                var alt = el.Attrs.GetValueOrDefault("alt", "").Replace("]", "\\]", StringComparison.Ordinal);
                return $"![{alt}]({src})";
            }
            default:
            {
                var result = flags.Bold && ctx.BoldDepth == 0
                    ? WrapInlineMarker("**", el, false, ctx, () => ctx.BoldDepth++, () => ctx.BoldDepth--)
                    : RenderInlines(el.Children, ctx);
                if (flags.Italic && ctx.ItalicDepth == 0) result = WrapTextWithMarker("*", result);
                if (flags.Strike && ctx.StrikeDepth == 0) result = WrapTextWithMarker("~~", result);
                if (flags.Highlight && ctx.HighlightDepth == 0) result = WrapTextWithMarker("==", result);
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

    internal static class MiniDom
    {
        public abstract record Node
        {
            private Node() { }
            public sealed record Text(string Value) : Node;
            public sealed record Elem(Element El) : Node;
        }

        public sealed class Element(string tag, Dictionary<string, string> attrs, IEnumerable<Node>? initialChildren = null)
        {
            public string Tag { get; } = tag;
            public Dictionary<string, string> Attrs { get; } = attrs;
            public List<Node> Children { get; } = initialChildren is null ? [] : [.. initialChildren];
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

            void PopTop()
            {
                if (stack.Count <= 1) return;
                var finished = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                stack[^1].Children.Add(new Node.Elem(finished));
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
                            while (stack.Count > idx) PopTop();
                            break;
                        }
                    }
                    continue;
                }

                if ((parsed.Tag == "p" && stack[^1].Tag == "p") || (parsed.Tag == "li" && stack[^1].Tag == "li"))
                {
                    PopTop();
                }
                else if (parsed.Tag is "td" or "th" && stack[^1].Tag is "td" or "th")
                {
                    PopTop();
                }
                else if (parsed.Tag == "tr")
                {
                    if (stack[^1].Tag is "td" or "th") PopTop();
                    if (stack[^1].Tag == "tr") PopTop();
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

            while (stack.Count > 1) PopTop();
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
