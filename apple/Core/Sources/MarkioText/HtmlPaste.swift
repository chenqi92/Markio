import Foundation

/// 从网页、剪藏、导入包、Word、电子表格转成干净的 Markdown。
/// 规则和共用用例在 `dialect/paste.json` 与 `intake/`。
public enum HtmlPaste {
    public struct Conversion: Equatable, Sendable {
        public var markdown: String
        public var mergedCells: Int

        public init(markdown: String, mergedCells: Int = 0) {
            (self.markdown, self.mergedCells) = (markdown, mergedCells)
        }
    }

    public static func toMarkdown(_ html: String, keepVisibilityHidden: Bool = false) -> String {
        convert(html, keepVisibilityHidden: keepVisibilityHidden).markdown
    }

    public static func convert(_ html: String, keepVisibilityHidden: Bool = false) -> Conversion {
        if html.isEmpty { return Conversion(markdown: "") }
        let rescued = rescueMathScripts(html)
        let cleaned = stripCommentsAndConditionals(rescued)
        let root = MiniDom.parse(cleaned)
        var ctx = Context(keepVisibilityHidden: keepVisibilityHidden)
        let blocks = renderBlocks(root.children, ctx: &ctx)
        return Conversion(markdown: blocks.trimmingCharacters(in: CharacterSet(charactersIn: "\n")), mergedCells: ctx.mergedCells)
    }

    // MARK: MathJax 2 `<script type="math/tex">` 预提取与 Word 注释清理

    private static func rescueMathScripts(_ src: String) -> String {
        guard src.range(of: "math/tex", options: .caseInsensitive) != nil else { return src }
        let pattern = #"<script\b([^>]*?\btype\s*=\s*["']math/tex[^"']*["'][^>]*)>([\s\S]*?)</script>"#
        guard let regex = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]) else { return src }
        let matches = regex.matches(in: src, range: NSRange(src.startIndex..., in: src))
        if matches.isEmpty { return src }
        var out = src
        for m in matches.reversed() {
            guard let full = Range(m.range, in: out),
                  let attrRange = Range(m.range(at: 1), in: out),
                  let bodyRange = Range(m.range(at: 2), in: out)
            else { continue }
            let attrs = String(out[attrRange]).lowercased()
            let isDisplay = attrs.contains("mode=display") || attrs.contains("mode = display")
            let tex = String(out[bodyRange]).trimmingCharacters(in: .whitespacesAndNewlines)
            let escaped = tex
                .replacingOccurrences(of: "&", with: "&amp;")
                .replacingOccurrences(of: "\"", with: "&quot;")
                .replacingOccurrences(of: "<", with: "&lt;")
                .replacingOccurrences(of: ">", with: "&gt;")
            out.replaceSubrange(full, with: "<markio-math data-display=\"\(isDisplay ? "1" : "0")\" data-tex=\"\(escaped)\"></markio-math>")
        }
        return out
    }

    private static func stripCommentsAndConditionals(_ src: String) -> String {
        var out = src
        while let start = out.range(of: "<![if", options: .caseInsensitive) {
            if let end = out.range(of: "<![endif]>", options: .caseInsensitive, range: start.lowerBound..<out.endIndex) {
                out.removeSubrange(start.lowerBound..<end.upperBound)
            } else if let gt = out[start.lowerBound...].firstIndex(of: ">") {
                out.removeSubrange(start.lowerBound...gt)
            } else {
                break
            }
        }
        while let start = out.range(of: "<!--[if", options: .caseInsensitive) {
            if let end = out.range(of: "<![endif]-->", options: .caseInsensitive, range: start.lowerBound..<out.endIndex) {
                out.removeSubrange(start.lowerBound..<end.upperBound)
            } else if let commentEnd = out.range(of: "-->", range: start.lowerBound..<out.endIndex) {
                out.removeSubrange(start.lowerBound..<commentEnd.upperBound)
            } else {
                break
            }
        }
        while let start = out.range(of: "<!--") {
            if let end = out.range(of: "-->", range: start.upperBound..<out.endIndex) {
                out.removeSubrange(start.lowerBound..<end.upperBound)
            } else {
                out.removeSubrange(start.lowerBound..<out.endIndex)
                break
            }
        }
        return out
    }

    // MARK: 渲染上下文与块级生成

    private struct Context {
        var keepVisibilityHidden = false
        var boldDepth = 0
        var italicDepth = 0
        var strikeDepth = 0
        var highlightDepth = 0
        var listDepth = 0
        var inTable = false
        var mergedCells = 0
        var pictureSourceUrl: String?
    }

    private static let droppedTags: Set<String> = [
        "script", "style", "head", "meta", "link", "title", "noscript", "template",
    ]

    private static let blockTags: Set<String> = [
        "html", "body", "en-note",
        "p", "div", "section", "article", "header", "footer", "main", "aside", "nav",
        "figure", "details", "dl",
        "h1", "h2", "h3", "h4", "h5", "h6",
        "ul", "ol", "li", "blockquote", "pre", "table", "hr",
    ]

    private static let codeNoiseClasses: Set<String> = [
        "gutter", "lineno", "rouge-gutter", "lnt", "ln",
        "react-syntax-highlighter-line-number", "code-snippet__line-index",
        "hljs-button", "copy-button",
    ]

    private static func classTokens(_ el: MiniDom.Element) -> [String] {
        guard let cls = el.attrs["class"] else { return [] }
        return cls.split(whereSeparator: \.isWhitespace).map { $0.lowercased() }
    }

    private static func hasClass(_ el: MiniDom.Element, _ name: String) -> Bool {
        let target = name.lowercased()
        return classTokens(el).contains(target)
    }

    private static func isCodeNoise(_ el: MiniDom.Element) -> Bool {
        if el.tag == "button" || el.tag == "svg" { return true }
        let tokens = classTokens(el)
        if tokens.contains(where: { codeNoiseClasses.contains($0) }) { return true }
        return false
    }

    private static func isHidden(_ el: MiniDom.Element, keepVisibilityHidden: Bool) -> Bool {
        if el.attrs["hidden"] != nil { return true }
        if el.attrs["aria-hidden"]?.lowercased() == "true" {
            // KaTeX / MathJax 外层有时带 aria-hidden 子节点，但公式提取在 isHidden 之前单独接管
            if !hasClass(el, "katex") && !hasClass(el, "katex-display") && el.tag != "mjx-container" && el.tag != "mjx-math" {
                return true
            }
        }
        guard let style = el.attrs["style"]?.lowercased() else { return false }
        for decl in style.split(separator: ";") {
            let parts = decl.split(separator: ":", maxSplits: 1).map { $0.trimmingCharacters(in: .whitespaces) }
            if parts.count == 2 {
                if parts[0] == "display" && parts[1] == "none" { return true }
                if !keepVisibilityHidden && parts[0] == "visibility" && parts[1] == "hidden" { return true }
            }
        }
        return false
    }

    private static func styleFlags(_ el: MiniDom.Element) -> (bold: Bool, italic: Bool, strike: Bool, highlight: Bool) {
        guard let style = el.attrs["style"]?.lowercased() else { return (false, false, false, false) }
        var (b, i, s, h) = (false, false, false, false)
        for decl in style.split(separator: ";") {
            let parts = decl.split(separator: ":", maxSplits: 1).map { $0.trimmingCharacters(in: .whitespaces) }
            guard parts.count == 2 else { continue }
            let (k, v) = (parts[0], parts[1])
            if k == "font-weight" {
                if v == "bold" || v == "bolder" || (Int(v) ?? 0) >= 600 { b = true }
            } else if k == "font-style" && (v == "italic" || v == "oblique") {
                i = true
            } else if (k == "text-decoration" || k == "text-decoration-line") && v.contains("line-through") {
                s = true
            } else if k == "background-color" && v != "transparent" && v != "inherit" && v != "initial" && v != "#fff" && v != "#ffffff" && v != "white" && !v.hasPrefix("rgba(0,0,0,0") && !v.hasPrefix("rgba(255,255,255") {
                // 只把明显的高亮底色（如黄色/浅色标记 span）当标记
                if el.tag == "span" && (v.contains("yellow") || v.contains("#ff") || v.contains("rgb(255, 24") || v.contains("rgb(254,")) {
                    h = true
                }
            }
        }
        return (b, i, s, h)
    }

    private static func isWordListParagraph(_ el: MiniDom.Element) -> Bool {
        guard el.tag == "p", let cls = el.attrs["class"]?.lowercased() else { return false }
        return cls.contains("msolistparagraph")
    }

    private static func renderParagraphNodes(_ nodes: [MiniDom.Node], ctx: inout Context) -> String {
        var idx = 0
        while idx < nodes.count {
            if case .text(let s) = nodes[idx], s.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                idx += 1
                continue
            }
            break
        }
        if idx < nodes.count,
           case .element(let first) = nodes[idx],
           first.tag == "input",
           first.attrs["type"]?.lowercased() == "checkbox" {
            let checked = first.attrs["checked"] != nil
            let rest = finalizeParagraphLine(renderInlines(Array(nodes[(idx + 1)...]), ctx: &ctx))
            return "- [\(checked ? "x" : " ")]" + (rest.isEmpty ? "" : " " + rest)
        }
        return finalizeParagraphLine(renderInlines(nodes, ctx: &ctx))
    }

    private static func renderBlocks(_ nodes: [MiniDom.Node], ctx: inout Context) -> String {
        var chunks: [(text: String, tightList: Bool)] = []
        var inlineBuffer: [MiniDom.Node] = []

        func flushInline() {
            guard !inlineBuffer.isEmpty else { return }
            let text = renderParagraphNodes(inlineBuffer, ctx: &ctx)
            inlineBuffer.removeAll(keepingCapacity: true)
            if !text.isEmpty { chunks.append((text, text.hasPrefix("- ["))) }
        }

        for node in nodes {
            switch node {
            case .text:
                inlineBuffer.append(node)
            case .element(let el):
                if let math = extractMath(el), math.isDisplay {
                    flushInline()
                    if !math.tex.isEmpty {
                        chunks.append(("$$\n\(math.tex)\n$$", false))
                    }
                    continue
                }
                if droppedTags.contains(el.tag) || isCodeNoise(el) || isHidden(el, keepVisibilityHidden: ctx.keepVisibilityHidden) { continue }
                if blockTags.contains(el.tag) {
                    flushInline()
                    if isWordListParagraph(el) {
                        let line = finalizeParagraphLine(renderInlines(el.children, ctx: &ctx))
                        if !line.isEmpty { chunks.append(("- " + line, true)) }
                    } else if let rendered = renderBlockElement(el, ctx: &ctx), !rendered.isEmpty {
                        chunks.append((rendered, false))
                    }
                } else {
                    inlineBuffer.append(node)
                }
            }
        }
        flushInline()

        var out = ""
        for (idx, chunk) in chunks.enumerated() {
            if idx > 0 {
                let sep = (chunks[idx - 1].tightList && chunk.tightList) ? "\n" : "\n\n"
                out += sep
            }
            out += chunk.text
        }
        return out
    }

    private static func renderBlockElement(_ el: MiniDom.Element, ctx: inout Context) -> String? {
        if let highlighted = extractHighlightedCodeBlock(el, keepVisibilityHidden: ctx.keepVisibilityHidden) {
            return formatFencedCode(highlighted.code, lang: highlighted.lang)
        }
        switch el.tag {
        case "h1", "h2", "h3", "h4", "h5", "h6":
            let level = Int(String(el.tag.dropFirst())) ?? 1
            let content = finalizeParagraphLine(renderInlines(el.children, ctx: &ctx), isHeading: true)
            return content.isEmpty ? nil : String(repeating: "#", count: level) + " " + content

        case "p":
            let content = renderParagraphNodes(el.children, ctx: &ctx)
            return content.isEmpty ? nil : content

        case "figure":
            return renderFigure(el, ctx: &ctx)

        case "details":
            return renderDetails(el, ctx: &ctx)

        case "dl":
            return renderDefinitionList(el, ctx: &ctx)

        case "html", "body", "en-note", "div", "section", "article", "header", "footer", "main", "aside", "nav":
            return renderBlocks(el.children, ctx: &ctx)

        case "hr":
            return "---"

        case "blockquote":
            let inner = renderBlocks(el.children, ctx: &ctx)
            if inner.isEmpty { return nil }
            return inner.components(separatedBy: "\n").map { line in
                line.isEmpty ? ">" : "> " + line
            }.joined(separator: "\n")

        case "pre":
            let (codeText, lang) = extractPreCode(el, inheritedLang: "", keepVisibilityHidden: ctx.keepVisibilityHidden)
            return formatFencedCode(codeText, lang: lang)

        case "ul":
            return renderList(el, ordered: false, ctx: &ctx)

        case "ol":
            return renderList(el, ordered: true, ctx: &ctx)

        case "table":
            return renderTable(el, ctx: &ctx)

        default:
            let content = finalizeParagraphLine(renderInlines(el.children, ctx: &ctx))
            return content.isEmpty ? nil : content
        }
    }

    private static func formatFencedCode(_ codeText: String, lang: String) -> String {
        var body = codeText
        if body.hasSuffix("\n") { body.removeLast() }
        let fence = backtickFence(for: body)
        return "\(fence)\(lang)\n\(body)\n\(fence)"
    }

    private static func renderFigure(_ el: MiniDom.Element, ctx: inout Context) -> String? {
        var bodyNodes: [MiniDom.Node] = []
        var captionText = ""
        for child in el.children {
            if case .element(let sub) = child, sub.tag == "figcaption" {
                captionText = finalizeParagraphLine(renderInlines(sub.children, ctx: &ctx))
            } else {
                bodyNodes.append(child)
            }
        }
        let body = renderBlocks(bodyNodes, ctx: &ctx)
        if !body.isEmpty && !captionText.isEmpty {
            return "\(body)\n\n*\(captionText)*"
        }
        return !body.isEmpty ? body : (captionText.isEmpty ? nil : "*\(captionText)*")
    }

    private static func renderDetails(_ el: MiniDom.Element, ctx: inout Context) -> String? {
        var summaryText = ""
        var rest: [MiniDom.Node] = []
        for child in el.children {
            if case .element(let sub) = child, sub.tag == "summary", summaryText.isEmpty {
                summaryText = finalizeParagraphLine(renderInlines(sub.children, ctx: &ctx), isHeading: true)
            } else {
                rest.append(child)
            }
        }
        let body = renderBlocks(rest, ctx: &ctx)
        if !summaryText.isEmpty && !body.isEmpty {
            return "**\(summaryText)**\n\n\(body)"
        }
        if !summaryText.isEmpty { return "**\(summaryText)**" }
        return body.isEmpty ? nil : body
    }

    private static func renderDefinitionList(_ el: MiniDom.Element, ctx: inout Context) -> String? {
        var parts: [String] = []
        for child in el.children {
            guard case .element(let sub) = child else { continue }
            if sub.tag == "dt" {
                let term = finalizeParagraphLine(renderInlines(sub.children, ctx: &ctx), isHeading: true)
                if !term.isEmpty { parts.append("**\(term)**") }
            } else if sub.tag == "dd" {
                let desc = renderBlocks(sub.children, ctx: &ctx)
                if !desc.isEmpty { parts.append(desc) }
            }
        }
        return parts.isEmpty ? nil : parts.joined(separator: "\n\n")
    }

    private static func renderList(_ listEl: MiniDom.Element, ordered: Bool, ctx: inout Context) -> String? {
        let startNum = ordered ? (Int(listEl.attrs["start"] ?? "1") ?? 1) : 1
        var lines: [String] = []
        var number = startNum
        let indent = String(repeating: "  ", count: ctx.listDepth)

        for child in listEl.children {
            guard case .element(let li) = child, li.tag == "li", !isHidden(li, keepVisibilityHidden: ctx.keepVisibilityHidden) else { continue }
            var checkboxPrefix = ""
            var inlineChildren: [MiniDom.Node] = []
            var nestedLists: [MiniDom.Element] = []

            for sub in li.children {
                if case .element(let subEl) = sub {
                    if droppedTags.contains(subEl.tag) || isHidden(subEl, keepVisibilityHidden: ctx.keepVisibilityHidden) { continue }
                    if subEl.tag == "input", subEl.attrs["type"]?.lowercased() == "checkbox" {
                        let checked = subEl.attrs["checked"] != nil && subEl.attrs["checked"]?.lowercased() != "false"
                        checkboxPrefix = checked ? "[x] " : "[ ] "
                        continue
                    }
                    if subEl.tag == "ul" || subEl.tag == "ol" {
                        nestedLists.append(subEl)
                        continue
                    }
                }
                inlineChildren.append(sub)
            }

            let marker = ordered ? "\(number). " : "- "
            number += 1
            let textPart = finalizeParagraphLine(renderInlines(inlineChildren, ctx: &ctx))
            lines.append("\(indent)\(marker)\(checkboxPrefix)\(textPart)".replacingOccurrences(of: "\\s+$", with: "", options: .regularExpression))

            ctx.listDepth += 1
            for nested in nestedLists {
                if let subRendered = renderList(nested, ordered: nested.tag == "ol", ctx: &ctx), !subRendered.isEmpty {
                    lines.append(subRendered)
                }
            }
            ctx.listDepth -= 1
        }
        return lines.isEmpty ? nil : lines.joined(separator: "\n")
    }

    // MARK: 表格（含 colspan / rowspan 左上留值、其余留空占位）

    private static func renderTable(_ tableEl: MiniDom.Element, ctx: inout Context) -> String? {
        var rows: [[MiniDom.Element]] = []
        collectTableRows(tableEl, keepVisibilityHidden: ctx.keepVisibilityHidden, into: &rows)
        guard !rows.isEmpty else { return nil }

        let prevInTable = ctx.inTable
        ctx.inTable = true
        defer { ctx.inTable = prevInTable }

        var grid: [[String]] = []
        var occupied: Set<Int> = []
        func cellKey(_ r: Int, _ c: Int) -> Int { (r << 16) | c }
        func setCell(_ r: Int, _ c: Int, _ val: String) {
            while grid.count <= r { grid.append([]) }
            while grid[r].count <= c { grid[r].append("") }
            grid[r][c] = val
        }

        var maxCols = 0
        for (r, rowCells) in rows.enumerated() {
            var col = 0
            for cell in rowCells {
                while occupied.contains(cellKey(r, col)) {
                    setCell(r, col, "")
                    col += 1
                }
                let colspan = max(1, min(64, Int(cell.attrs["colspan"]?.trimmingCharacters(in: .whitespaces) ?? "1") ?? 1))
                let rowspan = max(1, min(256, Int(cell.attrs["rowspan"]?.trimmingCharacters(in: .whitespaces) ?? "1") ?? 1))
                if colspan > 1 || rowspan > 1 { ctx.mergedCells += 1 }
                let raw = renderInlines(cell.children, ctx: &ctx)
                let normalized = collapseSpaces(raw)
                    .trimmingCharacters(in: .whitespacesAndNewlines)
                    .replacingOccurrences(of: "|", with: "\\|")
                for dr in 0..<rowspan {
                    for dc in 0..<colspan {
                        occupied.insert(cellKey(r + dr, col + dc))
                        setCell(r + dr, col + dc, (dr == 0 && dc == 0) ? normalized : "")
                    }
                }
                col += colspan
                maxCols = max(maxCols, col)
            }
            while occupied.contains(cellKey(r, col)) {
                col += 1
                maxCols = max(maxCols, col)
            }
        }
        guard maxCols > 0, !grid.isEmpty else { return nil }

        func formatGridRow(_ row: [String]) -> String {
            var parts: [String] = []
            parts.reserveCapacity(maxCols)
            for c in 0..<maxCols {
                let text = c < row.count ? row[c] : ""
                parts.append(" \(text) ")
            }
            return "|" + parts.joined(separator: "|") + "|"
        }

        let ruleLine = "|" + Array(repeating: " --- ", count: maxCols).joined(separator: "|") + "|"
        var outLines: [String] = [formatGridRow(grid[0]), ruleLine]
        for row in grid.dropFirst() {
            outLines.append(formatGridRow(row))
        }
        return outLines.joined(separator: "\n")
    }

    private static func collectTableRows(_ el: MiniDom.Element, keepVisibilityHidden: Bool, into rows: inout [[MiniDom.Element]]) {
        for child in el.children {
            guard case .element(let sub) = child, !isHidden(sub, keepVisibilityHidden: keepVisibilityHidden) else { continue }
            if sub.tag == "tr" {
                let cells = sub.children.compactMap { node -> MiniDom.Element? in
                    guard case .element(let c) = node, (c.tag == "th" || c.tag == "td"), !isHidden(c, keepVisibilityHidden: keepVisibilityHidden) else { return nil }
                    return c
                }
                if !cells.isEmpty { rows.append(cells) }
            } else if sub.tag == "thead" || sub.tag == "tbody" || sub.tag == "tfoot" {
                collectTableRows(sub, keepVisibilityHidden: keepVisibilityHidden, into: &rows)
            }
        }
    }

    // MARK: 代码高亮结构识别（Hexo / Hugo Chroma / SyntaxHighlighter / 微信 / Prism / Shiki）

    private static func extractHighlightedCodeBlock(_ el: MiniDom.Element, keepVisibilityHidden: Bool) -> (code: String, lang: String)? {
        let tokens = classTokens(el)
        let isHighlightBox = (el.tag == "figure" || el.tag == "div")
            && (tokens.contains("highlight") || tokens.contains("syntaxhighlighter") || tokens.contains(where: { $0.hasPrefix("highlight-") }))
        guard isHighlightBox else { return nil }
        let inherited = extractLanguage(from: el)
        if let codeCell = findCodeTableCell(in: el) {
            if let pre = findFirstElement(in: codeCell, tag: "pre") {
                let (text, lang) = extractPreCode(pre, inheritedLang: inherited, keepVisibilityHidden: keepVisibilityHidden)
                return (text, lang)
            }
            return (plainCodeText(codeCell.children, keepVisibilityHidden: keepVisibilityHidden), inherited)
        }
        if let pre = findFirstElement(in: el, tag: "pre") {
            let (text, lang) = extractPreCode(pre, inheritedLang: inherited, keepVisibilityHidden: keepVisibilityHidden)
            return (text, lang)
        }
        return nil
    }

    private static func findCodeTableCell(in root: MiniDom.Element) -> MiniDom.Element? {
        guard findFirstElement(in: root, tag: "table") != nil else { return nil }
        var cells: [MiniDom.Element] = []
        func walk(_ e: MiniDom.Element) {
            for child in e.children {
                guard case .element(let sub) = child else { continue }
                if sub.tag == "td" {
                    let cls = classTokens(sub)
                    if cls.contains("code") { cells.insert(sub, at: 0); return }
                    if !cls.contains("gutter") && !cls.contains("lntd") {
                        // 留作兜底
                    } else if cls.contains("lntd") {
                        cells.append(sub)
                    }
                }
                walk(sub)
            }
        }
        walk(root)
        if let first = cells.first, hasClass(first, "code") { return first }
        if cells.count >= 2 { return cells.last }
        return nil
    }

    private static func findFirstElement(in root: MiniDom.Element, tag: String) -> MiniDom.Element? {
        for child in root.children {
            guard case .element(let sub) = child else { continue }
            if sub.tag == tag { return sub }
            if let found = findFirstElement(in: sub, tag: tag) { return found }
        }
        return nil
    }

    private static func extractPreCode(_ pre: MiniDom.Element, inheritedLang: String, keepVisibilityHidden: Bool) -> (text: String, lang: String) {
        var lang = extractLanguage(from: pre)
        if lang.isEmpty { lang = inheritedLang }
        let codeChildren = pre.children.compactMap { node -> MiniDom.Element? in
            if case .element(let e) = node, e.tag == "code", !isCodeNoise(e) { return e }
            return nil
        }
        if codeChildren.count > 1 {
            // 微信公众号每行一个 `<code>`
            if lang.isEmpty { lang = extractLanguage(from: codeChildren[0]) }
            let lines = codeChildren.map { plainCodeText($0.children, keepVisibilityHidden: keepVisibilityHidden) }
            return (lines.joined(separator: "\n"), lang)
        }
        if let codeEl = codeChildren.first {
            if lang.isEmpty { lang = extractLanguage(from: codeEl) }
            return (plainCodeText(codeEl.children, keepVisibilityHidden: keepVisibilityHidden), lang)
        }
        return (plainCodeText(pre.children, keepVisibilityHidden: keepVisibilityHidden), lang)
    }

    private static let plainLangAliases: Set<String> = ["text", "plaintext", "plain", "nohighlight", "none"]

    private static func normalizeCodeLang(_ raw: String) -> String {
        let cleaned = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        if cleaned.isEmpty || plainLangAliases.contains(cleaned) { return "" }
        return cleaned
    }

    private static func extractLanguage(from el: MiniDom.Element) -> String {
        for attr in ["data-lang", "data-language", "language"] {
            if let v = el.attrs[attr], !v.isEmpty {
                let norm = normalizeCodeLang(v)
                if !norm.isEmpty { return norm }
            }
        }
        let tokens = classTokens(el)
        for token in tokens {
            for prefix in ["language-", "lang-", "highlight-source-", "highlight-"] {
                if token.hasPrefix(prefix) {
                    let norm = normalizeCodeLang(String(token.dropFirst(prefix.count)))
                    if !norm.isEmpty { return norm }
                }
            }
            if token.hasPrefix("code-snippet__"), token != "code-snippet__fix", token != "code-snippet__line-index" {
                let norm = normalizeCodeLang(String(token.dropFirst("code-snippet__".count)))
                if !norm.isEmpty { return norm }
            }
        }
        if let cls = el.attrs["class"], let brushRange = cls.range(of: "brush:", options: .caseInsensitive) {
            let tail = cls[brushRange.upperBound...].trimmingCharacters(in: .whitespaces)
            let token = tail.prefix { $0.isLetter || $0.isNumber || $0 == "-" || $0 == "+" || $0 == "#" }
            let norm = normalizeCodeLang(String(token))
            if !norm.isEmpty { return norm }
        }
        if let idx = tokens.firstIndex(of: "highlight"), idx + 1 < tokens.count {
            let norm = normalizeCodeLang(tokens[idx + 1])
            if !norm.isEmpty { return norm }
        }
        return ""
    }

    private static func isCodeLineElement(_ el: MiniDom.Element) -> Bool {
        if el.attrs["data-line"] != nil { return true }
        return (el.tag == "span" || el.tag == "div") && hasClass(el, "line")
    }

    private static func plainCodeText(_ nodes: [MiniDom.Node], keepVisibilityHidden: Bool) -> String {
        var out = ""
        var justEndedLineSpan = false
        for node in nodes {
            switch node {
            case .text(let s):
                let normalized = s.replacingOccurrences(of: "\u{00A0}", with: " ")
                if justEndedLineSpan && normalized.trimmingCharacters(in: CharacterSet(charactersIn: " \t\r\n")).isEmpty && normalized.contains("\n") {
                    // Shiki `.line` 之间的换行已补过，不再重复加一行
                    continue
                }
                if justEndedLineSpan && !normalized.isEmpty {
                    out += "\n"
                    justEndedLineSpan = false
                }
                out += normalized
            case .element(let el):
                if droppedTags.contains(el.tag) || isCodeNoise(el) || isHidden(el, keepVisibilityHidden: keepVisibilityHidden) { continue }
                if el.tag == "br" {
                    out += "\n"
                    justEndedLineSpan = false
                } else if isCodeLineElement(el) {
                    if justEndedLineSpan { out += "\n" }
                    out += plainCodeText(el.children, keepVisibilityHidden: keepVisibilityHidden)
                    justEndedLineSpan = true
                } else {
                    if justEndedLineSpan { out += "\n"; justEndedLineSpan = false }
                    out += plainCodeText(el.children, keepVisibilityHidden: keepVisibilityHidden)
                }
            }
        }
        return out
    }

    private static func plainRawText(_ nodes: [MiniDom.Node]) -> String {
        plainCodeText(nodes, keepVisibilityHidden: true)
    }

    private static func backtickFence(for code: String) -> String {
        var maxTicks = 2
        var cur = 0
        for ch in code {
            if ch == "`" { cur += 1; maxTicks = max(maxTicks, cur) }
            else { cur = 0 }
        }
        return String(repeating: "`", count: maxTicks + 1)
    }

    // MARK: 公式识别（KaTeX / MathJax 2 / MathJax 4 / 维基百科 / 知乎公式图）

    private static func extractMath(_ el: MiniDom.Element) -> (tex: String, isDisplay: Bool)? {
        if el.tag == "markio-math" {
            let tex = (el.attrs["data-tex"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            return tex.isEmpty ? nil : (tex, el.attrs["data-display"] == "1")
        }
        let isKatexDisplay = hasClass(el, "katex-display")
        if isKatexDisplay || hasClass(el, "katex") || hasClass(el, "mwe-math-element") {
            if let tex = findMathAnnotation(in: el), !tex.isEmpty {
                return (tex, isKatexDisplay || hasClass(el, "mwe-math-fallback-image-display"))
            }
            if let img = findFirstElement(in: el, tag: "img"), let alt = img.attrs["alt"]?.trimmingCharacters(in: .whitespacesAndNewlines), !alt.isEmpty {
                return (alt, isKatexDisplay)
            }
        }
        if el.tag == "mjx-container" || el.tag == "mjx-math" {
            let isDisplay = el.attrs["display"]?.lowercased() == "true" || hasClass(el, "mathjax_display")
            if let direct = firstNonEmptyAttr(el, ["data-latex", "data-tex", "data-math"]) {
                return (direct, isDisplay)
            }
            if let inner = findOutermostDataLatex(in: el) {
                return (inner, isDisplay)
            }
            if let ann = findMathAnnotation(in: el) {
                return (ann, isDisplay)
            }
        }
        if let direct = firstNonEmptyAttr(el, ["data-latex", "data-tex", "data-math"]) {
            let isDisplay = el.tag == "div" || el.attrs["display"]?.lowercased() == "true"
            return (direct, isDisplay)
        }
        if el.tag == "math" {
            let isDisplay = el.attrs["display"]?.lowercased() == "block"
            if let alt = el.attrs["alttext"]?.trimmingCharacters(in: .whitespacesAndNewlines), !alt.isEmpty {
                return (alt, isDisplay)
            }
            if let ann = findMathAnnotation(in: el) {
                return (ann, isDisplay)
            }
        }
        if el.tag == "img" {
            if let src = el.attrs["src"], let tex = extractImageFormulaTex(from: src) {
                return (tex, false)
            }
            if hasClass(el, "latex") || hasClass(el, "tex"),
               let alt = el.attrs["alt"]?.trimmingCharacters(in: .whitespacesAndNewlines), !alt.isEmpty {
                return (alt, false)
            }
        }
        return nil
    }

    private static func firstNonEmptyAttr(_ el: MiniDom.Element, _ keys: [String]) -> String? {
        for key in keys {
            if let v = el.attrs[key]?.trimmingCharacters(in: .whitespacesAndNewlines), !v.isEmpty {
                return v
            }
        }
        return nil
    }

    private static func findOutermostDataLatex(in root: MiniDom.Element) -> String? {
        for child in root.children {
            guard case .element(let sub) = child else { continue }
            if let v = firstNonEmptyAttr(sub, ["data-latex", "data-tex", "data-math"]) {
                return v
            }
            if let nested = findOutermostDataLatex(in: sub) {
                return nested
            }
        }
        return nil
    }

    private static func findMathAnnotation(in root: MiniDom.Element) -> String? {
        for child in root.children {
            guard case .element(let sub) = child else { continue }
            if hasClass(sub, "katex-html") { continue }
            if sub.tag == "annotation" {
                let enc = sub.attrs["encoding"]?.lowercased() ?? ""
                if enc.isEmpty || enc.contains("tex") {
                    let raw = plainRawText(sub.children).trimmingCharacters(in: .whitespacesAndNewlines)
                    if !raw.isEmpty { return raw }
                }
            }
            if let found = findMathAnnotation(in: sub) { return found }
        }
        return nil
    }

    private static func extractImageFormulaTex(from url: String) -> String? {
        let lower = url.lowercased()
        guard lower.contains("equation?") || lower.contains("latex.php?") || (lower.contains("cht=tx") && lower.contains("chl=")) else {
            return nil
        }
        guard let qIndex = url.firstIndex(of: "?") else { return nil }
        let query = url[url.index(after: qIndex)...].split(separator: "#").first ?? ""
        for pair in query.split(separator: "&") {
            let kv = pair.split(separator: "=", maxSplits: 1)
            guard kv.count == 2 else { continue }
            let key = kv[0].lowercased()
            if key == "tex" || key == "latex" || key == "chl" {
                let plusDecoded = String(kv[1]).replacingOccurrences(of: "+", with: " ")
                let decoded = (plusDecoded.removingPercentEncoding ?? plusDecoded).trimmingCharacters(in: .whitespacesAndNewlines)
                if !decoded.isEmpty { return decoded }
            }
        }
        return nil
    }

    // MARK: 图片懒加载与 WHATWG `srcset`

    private static let lazyImgAttrs: [String] = [
        "data-current-src", "currentsrc",
        "data-original", "data-original-src", "data-actualsrc", "data-src", "data-lazy-src", "data-url", "data-echo",
    ]

    private static func isPlaceholderImageSrc(_ src: String) -> Bool {
        let s = src.trimmingCharacters(in: .whitespacesAndNewlines)
        if s.isEmpty || s.hasPrefix("about:") { return true }
        let lower = s.lowercased()
        if lower.hasPrefix("data:image/gif;base64,r0lgod") { return true }
        if lower.hasPrefix("data:image/svg+xml") && s.count < 240 { return true }
        if lower.hasPrefix("data:image/png;base64,ivborw0kggoaaaansuheugaaaaeaaaab") { return true }
        return false
    }

    private static func normalizeImageUrl(_ raw: String) -> String {
        let s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if s.hasPrefix("//") { return "https:" + s }
        return s
    }

    private static func pickBestImageSrc(_ el: MiniDom.Element, pictureFallback: String?) -> String? {
        for key in lazyImgAttrs {
            if let val = el.attrs[key]?.trimmingCharacters(in: .whitespacesAndNewlines), !val.isEmpty, !isPlaceholderImageSrc(val) {
                return normalizeImageUrl(val)
            }
        }
        if let srcset = el.attrs["data-srcset"] ?? el.attrs["srcset"], let best = parseBestSrcsetUrl(srcset) {
            return normalizeImageUrl(best)
        }
        if let pf = pictureFallback, !pf.isEmpty {
            return normalizeImageUrl(pf)
        }
        if let src = el.attrs["src"]?.trimmingCharacters(in: .whitespacesAndNewlines), !src.isEmpty {
            return normalizeImageUrl(src)
        }
        return nil
    }

    /// 按 WHATWG HTML 标准解析 `srcset`：网址内部可含逗号，只有空白分隔网址与描述符。
    public static func parseBestSrcsetUrl(_ srcset: String) -> String? {
        let chars = Array(srcset)
        let n = chars.count
        var i = 0
        func isSpace(_ c: Character) -> Bool {
            c == " " || c == "\t" || c == "\n" || c == "\r" || c == "\u{000C}"
        }
        var bestUrl: String?
        var bestScore = -1.0

        while i < n {
            while i < n && (isSpace(chars[i]) || chars[i] == ",") { i += 1 }
            if i >= n { break }
            let urlStart = i
            while i < n && !isSpace(chars[i]) { i += 1 }
            var url = String(chars[urlStart..<i])
            var endedWithComma = false
            while url.hasSuffix(",") {
                url.removeLast()
                endedWithComma = true
            }
            var descriptor = ""
            if !endedWithComma {
                while i < n && isSpace(chars[i]) { i += 1 }
                let descStart = i
                var parenDepth = 0
                while i < n {
                    let c = chars[i]
                    if c == "(" { parenDepth += 1 }
                    else if c == ")" && parenDepth > 0 { parenDepth -= 1 }
                    else if c == "," && parenDepth == 0 {
                        i += 1
                        break
                    }
                    i += 1
                }
                let descEnd = (i > descStart && chars[i - 1] == ",") ? i - 1 : i
                descriptor = String(chars[descStart..<descEnd]).trimmingCharacters(in: .whitespacesAndNewlines)
            }
            guard !url.isEmpty, !isPlaceholderImageSrc(url) else { continue }
            var score = 1.0
            let firstToken = descriptor.split(whereSeparator: \.isWhitespace).first.map { String($0).lowercased() } ?? ""
            if firstToken.hasSuffix("w"), let w = Double(firstToken.dropLast()) {
                score = w * 1000.0
            } else if firstToken.hasSuffix("x"), let x = Double(firstToken.dropLast()) {
                score = x
            }
            if score >= bestScore {
                bestScore = score
                bestUrl = url
            }
        }
        return bestUrl
    }

    // MARK: 行内生成

    private static let hardBreakSentinel = "\u{0000}BR\u{0000}"

    private static func renderInlines(_ nodes: [MiniDom.Node], ctx: inout Context) -> String {
        var pieces: [String] = []
        for node in nodes {
            switch node {
            case .text(let raw):
                let piece = escapeInlineText(normalizeInlineWhitespace(raw))
                if !piece.isEmpty { pieces.append(piece) }
            case .element(let el):
                if let math = extractMath(el) {
                    if !math.tex.isEmpty {
                        pieces.append(math.isDisplay ? "$$\(math.tex)$$" : "$\(math.tex)$")
                    }
                    continue
                }
                if droppedTags.contains(el.tag) || isCodeNoise(el) || isHidden(el, keepVisibilityHidden: ctx.keepVisibilityHidden) { continue }
                let piece = renderInlineElement(el, ctx: &ctx)
                if !piece.isEmpty { pieces.append(piece) }
            }
        }
        return fixCjkEmphasisBoundaries(pieces)
    }

    /// 修复 `**重点：**后面` 在 CommonMark 里无法闭合加粗的问题 -> `**重点**：后面`。
    private static let cjkBoundaryPunct: Set<Character> = [
        "：", "；", "，", "。", "！", "？", "、", "）", "】", "》", "”", "’",
    ]

    private static func fixCjkEmphasisBoundaries(_ pieces: [String]) -> String {
        if pieces.isEmpty { return "" }
        var list = pieces
        for idx in 0..<(list.count - 1) {
            let cur = list[idx]
            let nxt = list[idx + 1]
            guard let nextFirst = nxt.first, !nextFirst.isWhitespace else { continue }
            for marker in ["**", "*"] {
                if cur.hasPrefix(marker), cur.hasSuffix(marker), cur.count > marker.count * 2 + 1 {
                    if marker == "**" || !cur.hasPrefix("**") {
                        let innerEnd = cur.index(cur.endIndex, offsetBy: -marker.count)
                        let lastInner = cur[cur.index(before: innerEnd)]
                        if cjkBoundaryPunct.contains(lastInner) {
                            let prefixPart = cur[..<cur.index(before: innerEnd)]
                            list[idx] = String(prefixPart) + marker + String(lastInner)
                            break
                        }
                    }
                }
            }
        }
        return list.joined()
    }

    private static func renderInlineElement(_ el: MiniDom.Element, ctx: inout Context) -> String {
        let flags = styleFlags(el)
        switch el.tag {
        case "br":
            return ctx.inTable ? " " : hardBreakSentinel

        case "b", "strong":
            return wrapInlineMarker("**", el: el, alreadyActive: ctx.boldDepth > 0, ctx: &ctx, enter: { $0.boldDepth += 1 }, exit: { $0.boldDepth -= 1 })

        case "i", "em":
            return wrapInlineMarker("*", el: el, alreadyActive: ctx.italicDepth > 0, ctx: &ctx, enter: { $0.italicDepth += 1 }, exit: { $0.italicDepth -= 1 })

        case "s", "strike", "del":
            return wrapInlineMarker("~~", el: el, alreadyActive: ctx.strikeDepth > 0, ctx: &ctx, enter: { $0.strikeDepth += 1 }, exit: { $0.strikeDepth -= 1 })

        case "mark":
            return wrapInlineMarker("==", el: el, alreadyActive: ctx.highlightDepth > 0, ctx: &ctx, enter: { $0.highlightDepth += 1 }, exit: { $0.highlightDepth -= 1 })

        case "u":
            let inner = renderInlines(el.children, ctx: &ctx)
            return inner.isEmpty ? "" : "<u>\(inner)</u>"

        case "code":
            let raw = plainRawText(el.children)
            return formatInlineCode(raw)

        case "picture":
            var bestSource: String?
            for child in el.children {
                if case .element(let sub) = child, sub.tag == "source",
                   let srcset = sub.attrs["srcset"] ?? sub.attrs["data-srcset"],
                   let candidate = parseBestSrcsetUrl(srcset) {
                    bestSource = candidate
                    break
                }
            }
            let prev = ctx.pictureSourceUrl
            ctx.pictureSourceUrl = bestSource
            let rendered = renderInlines(el.children, ctx: &ctx)
            ctx.pictureSourceUrl = prev
            return rendered

        case "a":
            let inner = collapseSpaces(renderInlines(el.children, ctx: &ctx)).trimmingCharacters(in: .whitespaces)
            guard let rawHref = el.attrs["href"]?.trimmingCharacters(in: .whitespacesAndNewlines), !rawHref.isEmpty else {
                return inner
            }
            let lower = rawHref.lowercased()
            if lower.hasPrefix("javascript:") || lower.hasPrefix("vbscript:") || lower.hasPrefix("data:text/html") {
                return inner
            }
            let unescapedInner = unescapeForComparison(inner)
            if unescapedInner == rawHref && (lower.hasPrefix("http://") || lower.hasPrefix("https://") || lower.hasPrefix("mailto:")) {
                return "<\(rawHref)>"
            }
            return inner.isEmpty ? rawHref : "[\(inner)](\(rawHref))"

        case "img":
            guard let src = pickBestImageSrc(el, pictureFallback: ctx.pictureSourceUrl), !src.isEmpty else { return "" }
            let alt = (el.attrs["alt"] ?? "").replacingOccurrences(of: "]", with: "\\]")
            return "![\(alt)](\(src))"

        default:
            var result: String
            if flags.bold && ctx.boldDepth == 0 {
                result = wrapInlineMarker("**", el: el, alreadyActive: false, ctx: &ctx, enter: { $0.boldDepth += 1 }, exit: { $0.boldDepth -= 1 })
            } else {
                result = renderInlines(el.children, ctx: &ctx)
            }
            if flags.italic && ctx.italicDepth == 0 {
                result = wrapTextWithMarker("*", text: result)
            }
            if flags.strike && ctx.strikeDepth == 0 {
                result = wrapTextWithMarker("~~", text: result)
            }
            if flags.highlight && ctx.highlightDepth == 0 {
                result = wrapTextWithMarker("==", text: result)
            }
            return result
        }
    }

    private static func wrapInlineMarker(
        _ marker: String,
        el: MiniDom.Element,
        alreadyActive: Bool,
        ctx: inout Context,
        enter: (inout Context) -> Void,
        exit: (inout Context) -> Void
    ) -> String {
        enter(&ctx)
        let inner = renderInlines(el.children, ctx: &ctx)
        exit(&ctx)
        if alreadyActive { return inner }
        return wrapTextWithMarker(marker, text: inner)
    }

    private static func wrapTextWithMarker(_ marker: String, text: String) -> String {
        if text.isEmpty { return "" }
        let hasLeadSpace = text.first?.isWhitespace == true
        let hasTrailSpace = text.last?.isWhitespace == true
        let core = text.trimmingCharacters(in: .whitespaces)
        if core.isEmpty { return (hasLeadSpace || hasTrailSpace) ? " " : "" }
        return (hasLeadSpace ? " " : "") + marker + core + marker + (hasTrailSpace ? " " : "")
    }

    private static func formatInlineCode(_ code: String) -> String {
        if code.isEmpty { return "" }
        var maxRun = 0
        var cur = 0
        for ch in code {
            if ch == "`" { cur += 1; maxRun = max(maxRun, cur) }
            else { cur = 0 }
        }
        let ticks = String(repeating: "`", count: maxRun + 1)
        let needsSpace = code.hasPrefix("`") || code.hasSuffix("`")
        return needsSpace ? "\(ticks) \(code) \(ticks)" : "\(ticks)\(code)\(ticks)"
    }

    private static func normalizeInlineWhitespace(_ raw: String) -> String {
        var out = ""
        var prevSpace = false
        for scalar in raw.unicodeScalars {
            if scalar == " " || scalar == "\t" || scalar == "\n" || scalar == "\r" || scalar == "\u{00A0}" {
                if !prevSpace {
                    out.append(" ")
                    prevSpace = true
                }
            } else {
                out.unicodeScalars.append(scalar)
                prevSpace = false
            }
        }
        return out
    }

    private static func escapeInlineText(_ text: String) -> String {
        var out = ""
        let chars = Array(text)
        for i in chars.indices {
            let ch = chars[i]
            switch ch {
            case "\\": out += "\\\\"
            case "*": out += "\\*"
            case "[": out += "\\["
            case "]": out += "\\]"
            case "<": out += "\\<"
            default: out.append(ch)
            }
        }
        return out
    }

    private static func unescapeForComparison(_ s: String) -> String {
        s.replacingOccurrences(of: "\\*", with: "*")
            .replacingOccurrences(of: "\\[", with: "[")
            .replacingOccurrences(of: "\\]", with: "]")
            .replacingOccurrences(of: "\\<", with: "<")
            .replacingOccurrences(of: "\\\\", with: "\\")
    }

    private static func collapseSpaces(_ s: String) -> String {
        var out = ""
        var prevSpace = false
        for ch in s {
            if ch == " " {
                if !prevSpace { out.append(" "); prevSpace = true }
            } else {
                out.append(ch)
                prevSpace = false
            }
        }
        return out
    }

    private static func finalizeParagraphLine(_ raw: String, isHeading: Bool = false) -> String {
        let segments = raw.components(separatedBy: hardBreakSentinel)
        let cleanedSegments = segments.map { seg -> String in
            let collapsed = collapseSpaces(seg).trimmingCharacters(in: CharacterSet(charactersIn: " "))
            return isHeading ? collapsed : escapeLineLeadingTriggers(collapsed)
        }
        return isHeading ? cleanedSegments.joined(separator: " ") : cleanedSegments.joined(separator: "  \n")
    }

    private static func escapeLineLeadingTriggers(_ line: String) -> String {
        if line.isEmpty { return line }
        let chars = Array(line)
        var d = 0
        while d < chars.count && chars[d].isASCII && chars[d].isNumber { d += 1 }
        if d > 0 && d + 1 < chars.count && chars[d] == "." && chars[d + 1] == " " {
            return String(chars[0..<d]) + "\\." + String(chars[(d + 1)...])
        }
        if line.hasPrefix("- ") || line.hasPrefix("+ ") || line.hasPrefix("> ") {
            return "\\" + line
        }
        if line.first == "#" {
            var h = 0
            while h < chars.count && chars[h] == "#" { h += 1 }
            if h <= 6 && (h == chars.count || chars[h] == " ") {
                return "\\" + line
            }
        }
        return line
    }
}

// MARK: 零依赖轻量容错 HTML 解析器

package enum MiniDom {
    package indirect enum Node: Sendable {
        case text(String)
        case element(Element)
    }

    package struct Element: Sendable {
        package var tag: String
        package var attrs: [String: String]
        package var children: [Node]

        package init(tag: String, attrs: [String: String], children: [Node]) {
            (self.tag, self.attrs, self.children) = (tag, attrs, children)
        }
    }

    private static let voidTags: Set<String> = [
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    ]

    package static func parse(_ html: String) -> Element {
        let rawUnits = html.units
        guard !rawUnits.isEmpty else { return Element(tag: "root", attrs: [:], children: []) }
        return rawUnits.withUnsafeBufferPointer { buf in
            parseUnits(Units(buf.baseAddress!, count: buf.count))
        }
    }

    private static func parseUnits(_ units: Units) -> Element {
        var stack: [Element] = [Element(tag: "root", attrs: [:], children: [])]
        var i = 0

        func appendText(_ from: Int, _ to: Int) {
            guard from < to else { return }
            let decoded = Entity.decode(units, from, to)
            if !decoded.isEmpty {
                stack[stack.count - 1].children.append(.text(decoded))
            }
        }

        func popTop() {
            guard stack.count > 1 else { return }
            let finished = stack.removeLast()
            stack[stack.count - 1].children.append(.element(finished))
        }

        while i < units.count {
            guard let lt = units.first(u("<"), from: i, to: units.count) else {
                appendText(i, units.count)
                break
            }
            appendText(i, lt)

            if lt + 1 < units.count && (units[lt + 1] == u("!") || units[lt + 1] == u("?")) {
                if let gt = units.first(u(">"), from: lt + 2, to: units.count) {
                    i = gt + 1
                    continue
                } else {
                    break
                }
            }

            guard let parsed = readTag(units, at: lt) else {
                appendText(lt, lt + 1)
                i = lt + 1
                continue
            }
            i = parsed.next

            if parsed.isClosing {
                if let matchIdx = (1..<stack.count).reversed().first(where: { stack[$0].tag == parsed.tag }) {
                    while stack.count > matchIdx { popTop() }
                }
                continue
            }

            // 常见省略闭合标签的容错自动收口
            if parsed.tag == "p", stack.last?.tag == "p" {
                popTop()
            } else if parsed.tag == "li", stack.last?.tag == "li" {
                popTop()
            } else if (parsed.tag == "td" || parsed.tag == "th"), (stack.last?.tag == "td" || stack.last?.tag == "th") {
                popTop()
            } else if parsed.tag == "tr" {
                if stack.last?.tag == "td" || stack.last?.tag == "th" { popTop() }
                if stack.last?.tag == "tr" { popTop() }
            }

            if parsed.tag == "script" || parsed.tag == "style" {
                let closeMarker = "</\(parsed.tag)"
                let rest = units.string(i, units.count)
                if let closeRange = rest.range(of: closeMarker, options: .caseInsensitive),
                   let gtRange = rest.range(of: ">", range: closeRange.upperBound..<rest.endIndex) {
                    let skippedLen = rest[..<gtRange.upperBound].utf16.count
                    i += skippedLen
                } else {
                    i = units.count
                }
                continue
            }

            let element = Element(tag: parsed.tag, attrs: parsed.attrs, children: [])
            if parsed.isSelfClosing || voidTags.contains(parsed.tag) {
                stack[stack.count - 1].children.append(.element(element))
            } else {
                stack.append(element)
            }
        }

        while stack.count > 1 { popTop() }
        return stack[0]
    }

    private struct TagToken {
        var tag: String
        var attrs: [String: String]
        var isClosing: Bool
        var isSelfClosing: Bool
        var next: Int
    }

    private static func readTag(_ units: Units, at lt: Int) -> TagToken? {
        var p = lt + 1
        guard p < units.count else { return nil }
        var isClosing = false
        if units[p] == u("/") {
            isClosing = true
            p += 1
        }
        let nameStart = p
        while p < units.count && isTagNameChar(units[p], first: p == nameStart) { p += 1 }
        guard p > nameStart else { return nil }
        let tag = units.string(nameStart, p).lowercased()

        var attrs: [String: String] = [:]

        while p < units.count {
            while p < units.count && isHtmlSpace(units[p]) { p += 1 }
            if p >= units.count { return nil }
            if units[p] == u(">") {
                return TagToken(tag: tag, attrs: attrs, isClosing: isClosing, isSelfClosing: false, next: p + 1)
            }
            if units[p] == u("/") && p + 1 < units.count && units[p + 1] == u(">") {
                return TagToken(tag: tag, attrs: attrs, isClosing: isClosing, isSelfClosing: true, next: p + 2)
            }
            let attrStart = p
            while p < units.count && !isHtmlSpace(units[p]) && units[p] != u("=") && units[p] != u(">") && units[p] != u("/") {
                p += 1
            }
            if p == attrStart {
                p += 1
                continue
            }
            let attrName = units.string(attrStart, p).lowercased()
            while p < units.count && isHtmlSpace(units[p]) { p += 1 }
            var attrVal = ""
            if p < units.count && units[p] == u("=") {
                p += 1
                while p < units.count && isHtmlSpace(units[p]) { p += 1 }
                if p < units.count && (units[p] == u("\"") || units[p] == u("'")) {
                    let quote = units[p]
                    p += 1
                    let valStart = p
                    while p < units.count && units[p] != quote { p += 1 }
                    attrVal = Entity.decode(units, valStart, p)
                    if p < units.count { p += 1 }
                } else {
                    let valStart = p
                    while p < units.count && !isHtmlSpace(units[p]) && units[p] != u(">") { p += 1 }
                    attrVal = Entity.decode(units, valStart, p)
                }
            }
            attrs[attrName] = attrVal
        }
        return nil
    }

    private static func isTagNameChar(_ unit: UInt16, first: Bool) -> Bool {
        let isAlpha = (unit >= 0x41 && unit <= 0x5A) || (unit >= 0x61 && unit <= 0x7A)
        if first { return isAlpha }
        return isAlpha || (unit >= 0x30 && unit <= 0x39) || unit == 0x2D || unit == 0x3A
    }

    private static func isHtmlSpace(_ unit: UInt16) -> Bool {
        unit == 0x20 || unit == 0x09 || unit == 0x0A || unit == 0x0D || unit == 0x0C
    }
}
