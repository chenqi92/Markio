import Foundation

/// 一篇文档写成网页的正文，标签和类名与服务端发布出去的一样，用的是同一份样式。
///
/// 账号块不写进来。直接写在文档里的 HTML 只留认得的标签，属性、脚本都不带。
public struct WebPage {
    /// 一张图放进网页里是什么：图片的地址，或者一段 `<svg>`。
    public enum Sight: Sendable {
        case address(String)
        case drawing(String)
    }

    /// 图从哪里来，不给就只写说明。
    public var picture: (String) -> Sight? = { _ in nil }
    /// 图表画成的 `<svg>`，不给就放原文。
    public var diagram: (String) -> String? = { _ in nil }
    /// 站外的图留不留着地址。
    public var keepsRemote = true

    private let document: Document
    private let anchors: [String]
    private let index: HeadingIndex
    private let headings: [Heading]

    public init(_ text: String) {
        document = Document(text)
        headings = analyze(text).headings
        anchors = headings.map(\.anchor)
        index = HeadingIndex(headings)
    }

    /// 里面用到的图和图表，先备好了再写。
    public var needs: (pictures: [String], diagrams: [String]) {
        var out: (pictures: [String], diagrams: [String]) = ([], [])
        document.read { text in
            for (at, chunk) in document.chunks.enumerated() {
                let own = document.local(at, text)
                for link in chunk.links { if let target = link.picture, !out.pictures.contains(target) { out.pictures.append(target) } }
                for node in chunk.nodes where node.kind == .diagram && Self.fence(node, own).name == "mermaid" {
                    out.diagrams.append(chunk.read(node, in: own) { $0.string(0, $0.count) })
                }
            }
        }
        return out
    }

    public var body: String {
        document.read { text in
            var pen = WebPen(page: self, text: text)
            return pen.write()
        }
    }

    fileprivate var chunks: [Chunk] { document.chunks }
    fileprivate func local(_ at: Int, _ text: Units) -> Units { document.local(at, text) }
    fileprivate func anchor(_ number: Int) -> String? { anchors.indices.contains(number) ? anchors[number] : nil }
    fileprivate func anchor(_ name: String) -> String? { index.find(name).map { anchors[$0] } }

    /// 围栏后面写的：什么语言，还说了什么。
    fileprivate static func fence(_ node: Node, _ text: Units) -> (name: String, info: String) {
        let start = Int(node.start), mark = text[start]
        guard mark == u("`") || mark == u("~") else { return ("", "") }
        let from = start + text.run(of: mark, at: start)
        var to = from
        while to < text.count, !isNewline(text.base[to]) { to += 1 }
        let info = Entity.unescape(text, from, to).trimmed
        return (info.prefix { $0 != " " && $0 != "\t" && $0 != "{" }.lowercased(), info)
    }
}

extension String {
    /// 放进标签中间。
    public var webSafe: String {
        var out = ""
        for unit in unicodeScalars {
            switch unit {
            case "&": out += "&amp;"
            case "<": out += "&lt;"
            case ">": out += "&gt;"
            case "\"": out += "&quot;"
            default: out.unicodeScalars.append(unit)
            }
        }
        return out
    }
}

/// 从头到尾写一遍。节点排成一列，走到哪里该关哪些标签记在 `frames` 里，套得再深也不用递归。
private struct WebPen {
    private struct Frame {
        var stop: Int
        var end: String
        /// 里面的段落不用 `<p>`。
        var isTight = false
        /// 里面用户自己开的、还没关的标签。
        var opened: [String] = []
    }

    private let page: WebPage
    private let whole: Units
    private var chunk = Chunk()
    private var chunkIndex = 0
    private var text: Units
    private var out = ""
    private var frames: [Frame] = []
    private var heading = 0
    /// 脚注按第一次用到的先后编号。
    private var notes: [(name: String, chunk: Int, node: Int)] = []
    private var uses: [String: Int] = [:]
    private var links = 0
    private var nodeIds: [Int: String] = [:]
    private var knownBlockIds: Set<String> = []

    init(page: WebPage, text: Units) { (self.page, whole, self.text) = (page, text, text) }

    private static func key(_ c: Int, _ n: Int) -> Int { (c << 20) | n }

    private mutating func scanBlockIds() {
        var lastTarget: (chunk: Int, node: Int, isHeading: Bool)?
        for c in page.chunks.indices {
            let ch = page.chunks[c], local = page.local(c, whole)
            var stack: [(idx: Int, stop: Int, kind: Kind, isTight: Bool)] = []
            for i in ch.nodes.indices {
                while let top = stack.last, top.stop <= i {
                    let popped = stack.removeLast()
                    var isHeading = false
                    if case .heading = popped.kind { isHeading = true }
                    lastTarget = (c, popped.idx, isHeading)
                }
                let node = ch.nodes[i]
                switch node.kind {
                case .list:
                    enter(chunk: c)
                    stack.append((i, Int(node.stop), node.kind, isTight(i)))
                case .quote, .callout, .paragraph, .heading, .table, .code, .indented, .math, .diagram:
                    stack.append((i, Int(node.stop), node.kind, false))
                case .item, .task:
                    let parentTight = stack.last.map { $0.kind == .list && $0.isTight } ?? false
                    stack.append((i, Int(node.stop), node.kind, parentTight))
                case .blockIdSpan:
                    let raw = ch.read(node, in: local) { $0.string(0, $0.count) }
                    guard !raw.isEmpty else { continue }
                    let full = "^" + raw
                    knownBlockIds.insert(full)
                    var target: Int?
                    if let top = stack.last, top.kind == .paragraph {
                        if stack.count >= 2, stack[stack.count - 2].isTight {
                            target = stack[stack.count - 2].idx
                        } else {
                            target = top.idx
                        }
                    }
                    if let target, nodeIds[Self.key(c, target)] == nil {
                        nodeIds[Self.key(c, target)] = full
                    }
                case .blockId:
                    let raw = ch.names[Int(node.from)]
                    guard !raw.isEmpty else { continue }
                    let full = "^" + raw
                    knownBlockIds.insert(full)
                    if let last = lastTarget, !last.isHeading, nodeIds[Self.key(last.chunk, last.node)] == nil {
                        nodeIds[Self.key(last.chunk, last.node)] = full
                    }
                default: break
                }
            }
            while let popped = stack.popLast() {
                var isHeading = false
                if case .heading = popped.kind { isHeading = true }
                lastTarget = (c, popped.idx, isHeading)
            }
        }
    }

    private func idAttr(_ at: Int) -> String {
        nodeIds[Self.key(chunkIndex, at)].map { " id=\"\($0.webSafe)\"" } ?? ""
    }

    mutating func write() -> String {
        scanBlockIds()
        // 垫在最底下的一层，放用户写在最外面的标签。
        frames = [Frame(stop: .max, end: "")]
        for at in page.chunks.indices {
            enter(chunk: at)
            walk(0, chunk.nodes.count)
        }
        leave(.max)
        shut(to: 0)
        footnotes()
        return out
    }

    private mutating func enter(chunk at: Int) { (chunkIndex, chunk, text) = (at, page.chunks[at], page.local(at, whole)) }

    private mutating func walk(_ from: Int, _ to: Int) {
        let bottom = frames.count
        var at = from
        while at < to {
            while frames.count > bottom, frames[frames.count - 1].stop <= at { pop() }
            at = visit(at)
        }
        while frames.count > bottom { pop() }
    }

    private mutating func leave(_ stop: Int) { while frames.count > 1, frames[frames.count - 1].stop <= stop { pop() } }

    private mutating func pop() {
        shut(to: 0)
        let frame = frames.removeLast()
        if frame.end == "</a>" { links -= 1 }
        out += frame.end
    }

    /// 用户自己开了没关的标签，在这一层里都关上。
    private mutating func shut(to count: Int) {
        let top = frames.count - 1
        while frames[top].opened.count > count { out += "</\(frames[top].opened.removeLast())>" }
    }

    // MARK: 写标签

    private mutating func line() { if let last = out.utf8.last, last != 10 { out += "\n" } }

    private mutating func block(_ at: Int, _ open: String, _ end: String, isTight: Bool = false) {
        line()
        out += open
        frames.append(Frame(stop: Int(chunk.nodes[at].stop), end: end + "\n", isTight: isTight))
    }

    private mutating func inline(_ at: Int, _ tag: String) {
        out += "<\(tag)>"
        frames.append(Frame(stop: Int(chunk.nodes[at].stop), end: "</\(tag)>"))
    }

    private func words(_ node: Node) -> String { chunk.read(node, in: text) { $0.string(0, $0.count) } }

    // MARK: 一个节点

    /// 返回接着看哪一个。
    private mutating func visit(_ at: Int) -> Int {
        let node = chunk.nodes[at]
        switch node.kind {
        case .paragraph:
            if chunk.isFormula(at) {
                formula(at, words(chunk.nodes[at + 1]))
                return Int(node.stop)
            }
            if frames[frames.count - 1].isTight { frames.append(Frame(stop: Int(node.stop), end: "")) } else { block(at, "<p\(idAttr(at))>", "</p>") }
        case .heading(let level):
            let id = page.anchor(heading).map { " id=\"\($0.webSafe)\"" } ?? ""
            heading += 1
            block(at, "<h\(level)\(id)>", "</h\(level)>")
        case .quote: block(at, "<blockquote\(idAttr(at))>", "</blockquote>")
        case .callout: callout(at, node)
        case .calloutTitle: break
        case .list: list(at, node)
        case .item: block(at, "<li\(idAttr(at))>", "</li>", isTight: frames[frames.count - 1].isTight)
        case .task(let isDone):
            block(at, "<li class=\"mk-task\"\(idAttr(at))><input type=\"checkbox\"\(isDone ? " checked" : "") disabled> ", "</li>", isTight: frames[frames.count - 1].isTight)
        case .table:
            table(at)
            return Int(node.stop)
        case .row, .cell: break
        case .code, .indented: code(at, node)
        case .diagram: diagram(at, node)
        case .math: formula(at, words(node))
        case .html:
            line()
            html(Int(node.from), Int(node.to), isPooled: node.isPooled)
            line()
        case .rule:
            line()
            out += "<hr>\n"
        case .footnote: return Int(node.stop)
        case .credential, .definition, .comment, .blockId: return Int(node.stop)
        case .text, .escape: out += words(node).webSafe
        case .softBreak: if !joins(at) { out += "\n" }
        case .hardBreak: out += "<br>\n"
        case .codeSpan: out += "<code>\(words(node).webSafe)</code>"
        case .mathSpan(let isDisplay): out += math(words(node), "span", id: "", isDisplay: isDisplay)
        case .htmlSpan: html(Int(node.from), Int(node.to), isPooled: node.isPooled)
        case .commentSpan, .blockIdSpan: break
        case .strong: inline(at, "strong")
        case .emphasis: inline(at, "em")
        case .strike: inline(at, "del")
        case .highlight: inline(at, "mark")
        case .link: return link(at, node)
        case .footnoteMark: mark(node)
        }
        return at + 1
    }

    /// 原文里为了好编辑折的行，中文之间接回去不留空格。
    private func joins(_ at: Int) -> Bool {
        guard at > 0 else { return false }
        var next = at + 1
        while next < chunk.nodes.count, [.strong, .emphasis, .strike, .highlight].contains(chunk.nodes[next].kind) { next += 1 }
        guard next < chunk.nodes.count, chunk.nodes[at - 1].kind == .text, chunk.nodes[next].kind == .text else { return false }
        guard let last = words(chunk.nodes[at - 1]).unicodeScalars.last, let first = words(chunk.nodes[next]).unicodeScalars.first else { return false }
        return last.joinsWithoutSpace && first.joinsWithoutSpace
    }

    private mutating func callout(_ at: Int, _ node: Node) {
        let name = chunk.names[Int(node.from)], next = at + 1
        // `]` 后面的加号、减号说它能不能折叠。
        let close = text.first(u("]"), from: Int(node.start), to: min(text.count, Int(node.end))) ?? 0
        let folds = text[close + 1] == u("-") || text[close + 1] == u("+")
        let (outer, inner) = folds ? ("details", "summary") : ("div", "div")
        block(at, "<\(outer) class=\"mk-callout\"\(idAttr(at)) data-callout=\"\(name.webSafe)\"\(text[close + 1] == u("+") ? " open" : "")>\n", "</div></\(outer)>")
        out += "<\(inner) class=\"mk-callout-title\">"
        let hasTitle = next < Int(node.stop) && chunk.nodes[next].kind == .calloutTitle
        if hasTitle { frames.append(Frame(stop: Int(chunk.nodes[next].stop), end: "</\(inner)>\n<div class=\"mk-callout-body\">")) } else {
            out += "\((Self.names[name] ?? name).webSafe)</\(inner)>\n<div class=\"mk-callout-body\">"
        }
    }

    /// 没写标题时显示的字。
    private static let names = [
        "note": "备注", "info": "信息", "todo": "待办", "tip": "提示", "important": "重要", "success": "成功", "question": "问题", "warning": "警告",
        "caution": "注意", "failure": "失败", "danger": "危险", "bug": "缺陷", "example": "示例", "quote": "引用", "abstract": "摘要",
    ]

    private mutating func list(_ at: Int, _ node: Node) {
        let start = Int(node.start)
        var end = start
        while end < text.count, isDigit(text.base[end]) { end += 1 }
        let number = Int(text.string(start, end)), tag = number == nil ? "ul" : "ol"
        block(at, "<\(tag)\(idAttr(at))\(number.map { $0 == 1 ? "" : " start=\"\($0)\"" } ?? "")>", "</\(tag)>", isTight: isTight(at))
    }

    /// 几项之间、一项里的几段之间都没有空行。
    private func isTight(_ list: Int) -> Bool {
        var last: Node?, isTight = true
        func look(_ next: Node) {
            if let last, isTight { isTight = !hasGap(Int(last.end), Int(next.start)) }
            last = next
        }
        chunk.forChildren(of: list) { item in
            look(chunk.nodes[item])
            last = nil
            chunk.forChildren(of: item) { look(chunk.nodes[$0]) }
            last = chunk.nodes[item]
        }
        return isTight
    }

    private func hasGap(_ from: Int, _ to: Int) -> Bool {
        // 上一块的结尾带不带自己的换行都有，从它最后一个字数起。
        var at = min(from, text.count), lines = 0
        while at > 0, isWhite(at - 1) { at -= 1 }
        while at < min(to, text.count) {
            if text.base[at] == 10 || text.base[at] == 13 && text[at + 1] != 10 { lines += 1 }
            at += 1
        }
        return lines > 1
    }

    private func isWhite(_ at: Int) -> Bool { isSpace(text.base[at]) || text.base[at] == u(">") }

    private mutating func table(_ at: Int) {
        line()
        out += "<div class=\"mk-table\"><table\(idAttr(at))>\n"
        var isBody = false
        chunk.forChildren(of: at) { row in
            guard case .row(let isHead) = chunk.nodes[row].kind else { return }
            if !isHead, !isBody {
                out += "<tbody>\n"
                isBody = true
            }
            out += isHead ? "<thead>\n<tr>\n" : "<tr>\n"
            chunk.forChildren(of: row) { cell in
                guard case .cell(let align) = chunk.nodes[cell].kind else { return }
                let side = switch align {
                case .center: " align=\"center\""
                case .end: " align=\"right\""
                default: ""
                }
                out += isHead ? "<th\(side)>" : "<td\(side)>"
                walk(cell + 1, Int(chunk.nodes[cell].stop))
                out += isHead ? "</th>\n" : "</td>\n"
            }
            out += isHead ? "</tr></thead>\n" : "</tr>\n"
        }
        out += "\(isBody ? "</tbody>" : "")</table></div>\n"
    }

    private mutating func code(_ at: Int, _ node: Node) {
        let source = words(node), fence = node.kind == .code ? WebPage.fence(node, text) : ("", "")
        line()
        out += "<pre\(idAttr(at))\(Self.title(fence.1).map { " data-title=\"\($0.webSafe)\"" } ?? "")><code\(fence.0.isEmpty ? "" : " class=\"language-\(fence.0.webSafe)\"")>"
        let units = source.units
        units.withUnsafeBufferPointer { buffer in
            guard let base = buffer.baseAddress else { return }
            let all = Units(base, count: buffer.count)
            var at = 0
            for token in CodeLanguage.named(fence.0)?.tokens(of: all) ?? [] {
                out += all.string(at, token.range.lowerBound).webSafe
                out += "<span class=\"syn-\(Self.ink(token.ink, isDiff: fence.0 == "diff"))\">\(all.string(token.range.lowerBound, token.range.upperBound).webSafe)</span>"
                at = token.range.upperBound
            }
            out += all.string(at, all.count).webSafe
        }
        out += "\n</code></pre>\n"
    }

    private static func ink(_ ink: CodeInk, isDiff: Bool) -> String {
        switch ink {
        case .keyword: isDiff ? "del" : "k"
        case .string: isDiff ? "add" : "s"
        case .name: "f"
        case .number: "n"
        case .comment: "c"
        }
    }

    private static func title(_ info: String) -> String? {
        for name in ["title=", "filename=", "file="] {
            guard let at = (" " + info).range(of: " " + name) else { continue }
            let rest = (" " + info)[at.upperBound...]
            if let quote = rest.first, quote == "\"" || quote == "'" { return String(rest.dropFirst().prefix { $0 != quote }) }
            return String(rest.prefix { $0 != " " && $0 != "{" })
        }
        return nil
    }

    private mutating func diagram(_ at: Int, _ node: Node) {
        let source = words(node)
        line()
        if WebPage.fence(node, text).name == "mermaid", let drawing = page.diagram(source) {
            out += "<figure class=\"mk-diagram\"\(idAttr(at))>\(drawing)</figure>\n"
        } else {
            out += "<div class=\"mk-diagram\"\(idAttr(at))><pre>\(source.webSafe)</pre></div>\n"
        }
    }

    private mutating func formula(_ at: Int, _ source: String) {
        line()
        out += math(source, "div", id: idAttr(at), isDisplay: true) + "\n"
    }

    private func math(_ source: String, _ tag: String, id: String, isDisplay: Bool) -> String {
        let name = isDisplay ? "mk-math mk-math-display" : "mk-math"
        guard let formula = Formula(source) else { return "<\(tag) class=\"\(name)\"\(id) data-tex=\"\(source.webSafe)\">\(source.webSafe)</\(tag)>" }
        return "<\(tag) class=\"\(name)\"\(id)>\(formula.web(source, isDisplay: isDisplay))</\(tag)>"
    }

    // MARK: 链接和图

    private static let schemes: Set<String> = ["http", "https", "mailto", "tel", "sms", "ftp"]

    private mutating func link(_ at: Int, _ node: Node) -> Int {
        let link = chunk.links[Int(node.from)]
        if let target = link.picture {
            var plain = PlainText(chunk, text)
            let label = link.kind == .embed ? link.label ?? "" : plain.string(of: at)
            out += image(target, isRemote: link.target.isExternal, label)
            return Int(node.stop)
        }
        let address = address(link)
        let isNamed = link.kind == .wiki || link.kind == .embed
        if let address, links == 0 {
            out += "<a href=\"\(address.webSafe)\"\(link.target.isExternal ? " rel=\"noopener noreferrer\"" : "")>"
            links += 1
            if !isNamed { frames.append(Frame(stop: Int(node.stop), end: "</a>")) } else {
                out += "\(link.shown.webSafe)</a>"
                links -= 1
            }
        } else if isNamed { out += link.shown.webSafe }
        return isNamed ? Int(node.stop) : at + 1
    }

    /// 单独一个文件里，连到别的文档的去不了，只剩文字。
    private func address(_ link: LinkNode) -> String? {
        if link.target.isExternal {
            let scheme = Target.scheme(link.target.url).map { $0.lowercased() }
            return scheme.map(Self.schemes.contains) ?? link.target.url.hasPrefix("//") ? link.target.url : nil
        }
        guard link.target.path.isEmpty, let anchor = link.target.anchor else { return nil }
        if anchor.hasPrefix("^"), knownBlockIds.contains(anchor) { return "#" + anchor }
        return page.anchor(anchor).map { "#" + $0 }
    }

    private func image(_ target: String, isRemote: Bool, _ label: String) -> String {
        // `![[图.png|300]]`、`|茶|300x200`：最后一段是大小。
        var parts = label.split(separator: "|", omittingEmptySubsequences: false).map(String.init), size = ""
        if let last = parts.last {
            let sides = last.split(separator: "x").map { Int($0) }
            if (1...2).contains(sides.count), let width = sides[0], sides.allSatisfy({ $0 != nil }) {
                size = " width=\"\(width)\""
                if sides.count == 2, let height = sides[1] { size += " height=\"\(height)\"" }
                parts.removeLast()
            }
        }
        let words = parts.joined(separator: "|").webSafe
        switch page.picture(target) {
        case .address(let url)?: return "<img src=\"\(url.webSafe)\" alt=\"\(words)\"\(size)>"
        case .drawing(let svg)?: return "<span class=\"mk-ink\" role=\"img\" aria-label=\"\(words)\">\(svg)</span>"
        case nil:
            guard isRemote, page.keepsRemote, ["http", "https"].contains(Target.scheme(target)?.lowercased()) else { return words }
            return "<img src=\"\(target.webSafe)\" alt=\"\(words)\"\(size)>"
        }
    }

    // MARK: 自己写的 HTML

    private static let allowed: Set<String> = Set("""
        a abbr b bdo blockquote br caption center cite code col colgroup dd del details dfn div dl dt em figcaption figure h1 h2 h3 h4 h5 h6 hr i img ins kbd li mark ol p pre \
        q rp rt ruby s samp section small span strong sub summary sup table tbody td tfoot th thead tr u ul var wbr
        """.split(separator: " ").map(String.init))
    private static let empty: Set<String> = ["br", "hr", "img", "col", "wbr"]
    private static let kept = ["align", "width", "height", "colspan", "rowspan", "start", "open", "title", "alt"]

    private mutating func html(_ from: Int, _ to: Int, isPooled: Bool) {
        if isPooled {
            chunk.pool.withUnsafeBufferPointer { html(Units($0.baseAddress!, count: $0.count), from, to) }
        } else {
            html(text, from, to)
        }
    }

    private mutating func html(_ source: Units, _ from: Int, _ to: Int) {
        var found: [(words: String?, tag: HTMLScan.Tag?)] = []
        HTMLScan.walk(source, from, to) { found.append((source.string($0, $1), nil)) } tag: { found.append((nil, $0)) }
        for (words, tag) in found {
            // 已经是网页的写法，`&amp;` 这些原样留着。
            if let words { out += words.replacingOccurrences(of: "<", with: "&lt;") }
            guard let tag, Self.allowed.contains(tag.name) else { continue }
            let top = frames.count - 1
            if tag.isClosing {
                if let at = frames[top].opened.lastIndex(of: tag.name) { shut(to: at) }
                continue
            }
            func value(_ name: String) -> String? { HTMLScan.attribute(name, of: tag, in: source).map { Entity.unescape(source, $0.from, $0.to) } }
            var more = Self.kept.compactMap { name in value(name).map { " \(name)=\"\($0.webSafe)\"" } }.joined()
            if tag.name == "a" {
                guard let url = value("href"), let address = address(LinkNode(kind: .markdown, target: Target(url.trimmed))) else { continue }
                more += " href=\"\(address.webSafe)\""
            } else if tag.name == "img" {
                guard let url = value("src") else { continue }
                let target = Target(url)
                let place = target.isExternal ? target.url : target.path
                switch page.picture(place) {
                case .address(let url)?: more += " src=\"\(url.webSafe)\""
                case nil where target.isExternal && page.keepsRemote && ["http", "https"].contains(Target.scheme(url)?.lowercased()): more += " src=\"\(url.webSafe)\""
                default: continue
                }
            }
            out += "<\(tag.name)\(more)>"
            if !Self.empty.contains(tag.name) { frames[top].opened.append(tag.name) }
        }
    }

    // MARK: 脚注

    private mutating func mark(_ node: Node) {
        let name = Names.fold(chunk.names[Int(node.from)])
        if uses[name] == nil {
            guard let place = place(of: name) else { return }
            notes.append((name, place.0, place.1))
        }
        uses[name, default: 0] += 1
        let number = (notes.firstIndex { $0.name == name } ?? 0) + 1, nth = uses[name] ?? 1
        if links > 0 { out += "<sup class=\"mk-footnote-ref\">\(number)</sup>" } else {
            out += "<sup class=\"mk-footnote-ref\"><a href=\"#fn:\(number)\" id=\"fnref:\(number)\(nth > 1 ? ":\(nth)" : "")\">\(number)</a></sup>"
        }
    }

    private func place(of name: String) -> (Int, Int)? {
        for (index, chunk) in page.chunks.enumerated() where chunk.notes.contains(where: { Names.fold($0) == name }) {
            for (at, node) in chunk.nodes.enumerated() where node.kind == .footnote && Names.fold(chunk.names[Int(node.from)]) == name { return (index, at) }
        }
        return nil
    }

    private mutating func footnotes() {
        guard !notes.isEmpty else { return }
        line()
        out += "<section class=\"mk-footnotes\">\n<ol>\n"
        var at = 0
        // 脚注里还能再引用脚注，边写边多出来。
        while at < notes.count {
            let note = notes[at], number = at + 1
            enter(chunk: note.chunk)
            let stop = Int(chunk.nodes[note.node].stop)
            let isLone = note.node + 1 < stop && Int(chunk.nodes[note.node + 1].stop) == stop
            out += "<li id=\"fn:\(number)\">"
            frames.append(Frame(stop: .max, end: "", isTight: isLone))
            walk(note.node + 1, stop)
            pop()
            // 不加后面这个字，手机上会显示成彩色表情。
            out += " <a class=\"mk-footnote-back\" href=\"#fnref:\(number)\">\u{21A9}\u{FE0E}</a></li>\n"
            at += 1
        }
        out += "</ol>\n</section>\n"
    }
}
