import Foundation

/// 从网页、Word、电子表格拷来的 HTML 转成干净的 Markdown。
/// 规则和用例在 `dialect/paste.json`。
public enum HtmlPaste {
    public static func toMarkdown(_ html: String) -> String {
        if html.isEmpty { return "" }
        let cleaned = stripCommentsAndConditionals(html)
        let root = MiniDom.parse(cleaned)
        var ctx = Context()
        let blocks = renderBlocks(root.children, ctx: &ctx)
        return blocks.trimmingCharacters(in: CharacterSet(charactersIn: "\n"))
    }

    // MARK: Word 条件注释和常规 HTML 注释清理

    private static func stripCommentsAndConditionals(_ src: String) -> String {
        var out = src
        // Word 的 `<![if !supportLists]>·<![endif]>` 和 `<!--[if !supportLists]-->·<!--[endif]-->`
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
        var boldDepth = 0
        var italicDepth = 0
        var strikeDepth = 0
        var listDepth = 0
        var inTable = false
    }

    private static let droppedTags: Set<String> = [
        "script", "style", "head", "meta", "link", "title", "noscript", "template",
    ]

    private static let blockTags: Set<String> = [
        "p", "div", "section", "article", "header", "footer", "main", "aside", "nav",
        "h1", "h2", "h3", "h4", "h5", "h6",
        "ul", "ol", "li", "blockquote", "pre", "table", "hr",
    ]

    private static func isHidden(_ el: MiniDom.Element) -> Bool {
        if el.attrs["hidden"] != nil { return true }
        if el.attrs["aria-hidden"]?.lowercased() == "true" { return true }
        guard let style = el.attrs["style"]?.lowercased() else { return false }
        for decl in style.split(separator: ";") {
            let parts = decl.split(separator: ":", maxSplits: 1).map { $0.trimmingCharacters(in: .whitespaces) }
            if parts.count == 2 {
                if parts[0] == "display" && parts[1] == "none" { return true }
                if parts[0] == "visibility" && parts[1] == "hidden" { return true }
            }
        }
        return false
    }

    private static func styleFlags(_ el: MiniDom.Element) -> (bold: Bool, italic: Bool, strike: Bool) {
        guard let style = el.attrs["style"]?.lowercased() else { return (false, false, false) }
        var (b, i, s) = (false, false, false)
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
            }
        }
        return (b, i, s)
    }

    private static func isWordListParagraph(_ el: MiniDom.Element) -> Bool {
        guard el.tag == "p", let cls = el.attrs["class"]?.lowercased() else { return false }
        return cls.contains("msolistparagraph")
    }

    private static func renderBlocks(_ nodes: [MiniDom.Node], ctx: inout Context) -> String {
        var chunks: [(text: String, tightList: Bool)] = []
        var inlineBuffer: [MiniDom.Node] = []

        func flushInline() {
            guard !inlineBuffer.isEmpty else { return }
            let text = finalizeParagraphLine(renderInlines(inlineBuffer, ctx: &ctx))
            inlineBuffer.removeAll(keepingCapacity: true)
            if !text.isEmpty { chunks.append((text, false)) }
        }

        for node in nodes {
            switch node {
            case .text:
                inlineBuffer.append(node)
            case .element(let el):
                if droppedTags.contains(el.tag) || isHidden(el) { continue }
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
        switch el.tag {
        case "h1", "h2", "h3", "h4", "h5", "h6":
            let level = Int(String(el.tag.dropFirst())) ?? 1
            let content = finalizeParagraphLine(renderInlines(el.children, ctx: &ctx), isHeading: true)
            return content.isEmpty ? nil : String(repeating: "#", count: level) + " " + content

        case "p":
            let content = finalizeParagraphLine(renderInlines(el.children, ctx: &ctx))
            return content.isEmpty ? nil : content

        case "div", "section", "article", "header", "footer", "main", "aside", "nav":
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
            let (codeText, lang) = extractPreCode(el)
            var body = codeText
            if body.hasSuffix("\n") { body.removeLast() }
            let fence = backtickFence(for: body)
            return "\(fence)\(lang)\n\(body)\n\(fence)"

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

    private static func renderList(_ listEl: MiniDom.Element, ordered: Bool, ctx: inout Context) -> String? {
        let startNum = ordered ? (Int(listEl.attrs["start"] ?? "1") ?? 1) : 1
        var lines: [String] = []
        var number = startNum
        let indent = String(repeating: "  ", count: ctx.listDepth)

        for child in listEl.children {
            guard case .element(let li) = child, li.tag == "li", !isHidden(li) else { continue }
            var checkboxPrefix = ""
            var inlineChildren: [MiniDom.Node] = []
            var nestedLists: [MiniDom.Element] = []

            for sub in li.children {
                if case .element(let subEl) = sub {
                    if droppedTags.contains(subEl.tag) || isHidden(subEl) { continue }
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

    private static func renderTable(_ tableEl: MiniDom.Element, ctx: inout Context) -> String? {
        var rows: [[MiniDom.Element]] = []
        collectTableRows(tableEl, into: &rows)
        guard !rows.isEmpty else { return nil }
        let colCount = rows.map(\.count).max() ?? 0
        guard colCount > 0 else { return nil }

        let prevInTable = ctx.inTable
        ctx.inTable = true
        defer { ctx.inTable = prevInTable }

        func formatRow(_ cells: [MiniDom.Element]) -> String {
            var parts: [String] = []
            for c in 0..<colCount {
                let raw = c < cells.count ? renderInlines(cells[c].children, ctx: &ctx) : ""
                let normalized = collapseSpaces(raw)
                    .trimmingCharacters(in: .whitespacesAndNewlines)
                    .replacingOccurrences(of: "|", with: "\\|")
                parts.append(" \(normalized) ")
            }
            return "|" + parts.joined(separator: "|") + "|"
        }

        let ruleLine = "|" + Array(repeating: " --- ", count: colCount).joined(separator: "|") + "|"
        var outLines: [String] = []
        outLines.append(formatRow(rows[0]))
        outLines.append(ruleLine)
        for row in rows.dropFirst() {
            outLines.append(formatRow(row))
        }
        return outLines.joined(separator: "\n")
    }

    private static func collectTableRows(_ el: MiniDom.Element, into rows: inout [[MiniDom.Element]]) {
        for child in el.children {
            guard case .element(let sub) = child, !isHidden(sub) else { continue }
            if sub.tag == "tr" {
                let cells = sub.children.compactMap { node -> MiniDom.Element? in
                    guard case .element(let c) = node, (c.tag == "th" || c.tag == "td"), !isHidden(c) else { return nil }
                    return c
                }
                if !cells.isEmpty { rows.append(cells) }
            } else if sub.tag == "thead" || sub.tag == "tbody" || sub.tag == "tfoot" {
                collectTableRows(sub, into: &rows)
            }
        }
    }

    private static func extractPreCode(_ pre: MiniDom.Element) -> (text: String, lang: String) {
        var lang = extractLanguage(from: pre)
        if let codeEl = pre.children.compactMap({ node -> MiniDom.Element? in
            if case .element(let e) = node, e.tag == "code" { return e }
            return nil
        }).first {
            if lang.isEmpty { lang = extractLanguage(from: codeEl) }
            return (plainRawText(codeEl.children), lang)
        }
        return (plainRawText(pre.children), lang)
    }

    private static func extractLanguage(from el: MiniDom.Element) -> String {
        guard let cls = el.attrs["class"] else { return "" }
        for token in cls.split(whereSeparator: \.isWhitespace) {
            if token.hasPrefix("language-") { return String(token.dropFirst("language-".count)) }
            if token.hasPrefix("lang-") { return String(token.dropFirst("lang-".count)) }
        }
        return ""
    }

    private static func plainRawText(_ nodes: [MiniDom.Node]) -> String {
        var out = ""
        for node in nodes {
            switch node {
            case .text(let s):
                out += s
            case .element(let el):
                if droppedTags.contains(el.tag) || isHidden(el) { continue }
                if el.tag == "br" { out += "\n" }
                else { out += plainRawText(el.children) }
            }
        }
        return out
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

    // MARK: 行内生成

    private static let hardBreakSentinel = "\u{0000}BR\u{0000}"

    private static func renderInlines(_ nodes: [MiniDom.Node], ctx: inout Context) -> String {
        var out = ""
        for node in nodes {
            switch node {
            case .text(let raw):
                out += escapeInlineText(normalizeInlineWhitespace(raw))
            case .element(let el):
                if droppedTags.contains(el.tag) || isHidden(el) { continue }
                out += renderInlineElement(el, ctx: &ctx)
            }
        }
        return out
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

        case "u":
            let inner = renderInlines(el.children, ctx: &ctx)
            return inner.isEmpty ? "" : "<u>\(inner)</u>"

        case "code":
            let raw = plainRawText(el.children)
            return formatInlineCode(raw)

        case "a":
            let inner = collapseSpaces(renderInlines(el.children, ctx: &ctx)).trimmingCharacters(in: .whitespaces)
            guard let rawHref = el.attrs["href"]?.trimmingCharacters(in: .whitespacesAndNewlines), !rawHref.isEmpty else {
                return inner
            }
            let lower = rawHref.lowercased()
            if lower.hasPrefix("javascript:") || lower.hasPrefix("vbscript:") || lower.hasPrefix("data:text/html") {
                return inner
            }
            // `<a href="https://a.example/">https://a.example/</a>` -> `<https://a.example/>`
            let unescapedInner = unescapeForComparison(inner)
            if unescapedInner == rawHref && (lower.hasPrefix("http://") || lower.hasPrefix("https://") || lower.hasPrefix("mailto:")) {
                return "<\(rawHref)>"
            }
            return inner.isEmpty ? rawHref : "[\(inner)](\(rawHref))"

        case "img":
            guard let src = el.attrs["src"]?.trimmingCharacters(in: .whitespacesAndNewlines), !src.isEmpty else { return "" }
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

    /// 把加粗/斜体/删除线里头尾的空格挪到记号外面：`<p>一<b> 粗 </b>二</p>` -> `一 **粗** 二`。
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

    /// 挡住段首会被误认成列表/标题/引用的写法：`1. 不是列表` -> `1\. 不是列表`。
    private static func escapeLineLeadingTriggers(_ line: String) -> String {
        if line.isEmpty { return line }
        let chars = Array(line)
        // `12. xxx`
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

private enum MiniDom {
    indirect enum Node {
        case text(String)
        case element(Element)
    }

    struct Element {
        var tag: String
        var attrs: [String: String]
        var children: [Node]
    }

    private static let voidTags: Set<String> = [
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    ]

    static func parse(_ html: String) -> Element {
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

        while i < units.count {
            guard let lt = units.first(u("<"), from: i, to: units.count) else {
                appendText(i, units.count)
                break
            }
            appendText(i, lt)

            // `<!DOCTYPE ...>` 或 `<?xml ...?>`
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
                    while stack.count > matchIdx {
                        let finished = stack.removeLast()
                        stack[stack.count - 1].children.append(.element(finished))
                    }
                }
                continue
            }

            // `<p>` 遇到新的块级 `<p>` 自动闭合上一层 `<p>`，`<li` 遇到同级 `<li` 自动闭合
            if parsed.tag == "p", stack.last?.tag == "p" {
                let finished = stack.removeLast()
                stack[stack.count - 1].children.append(.element(finished))
            } else if parsed.tag == "li", stack.last?.tag == "li" {
                let finished = stack.removeLast()
                stack[stack.count - 1].children.append(.element(finished))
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

        while stack.count > 1 {
            let finished = stack.removeLast()
            stack[stack.count - 1].children.append(.element(finished))
        }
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
        let isSelfClosing = false

        while p < units.count {
            while p < units.count && isHtmlSpace(units[p]) { p += 1 }
            if p >= units.count { return nil }
            if units[p] == u(">") {
                return TagToken(tag: tag, attrs: attrs, isClosing: isClosing, isSelfClosing: isSelfClosing, next: p + 1)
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
