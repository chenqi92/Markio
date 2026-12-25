import Foundation
import MarkioText

// MARK: - 属性字典快速编解码（零 JSONSerialization 桥接开销，用于 catalog.sqlite）

enum PropsCodec {
    static func encode(_ props: [String: FrontMatter.Value]) -> String {
        if props.isEmpty { return "{}" }
        var lines: [String] = []
        lines.reserveCapacity(props.count)
        for key in props.keys.sorted() {
            guard let v = props[key] else { continue }
            let ek = esc(key)
            switch v {
            case .bool(let b): lines.append("b\t\(ek)\t\(b ? "1" : "0")")
            case .number(let n): lines.append("n\t\(ek)\t\(n)")
            case .text(let s): lines.append("s\t\(ek)\t\(esc(s))")
            case .raw(let r): lines.append("r\t\(ek)\t\(esc(r))")
            case .list(let arr):
                let tail = arr.map(esc).joined(separator: "\t")
                lines.append(arr.isEmpty ? "l\t\(ek)\t0" : "l\t\(ek)\t\(arr.count)\t\(tail)")
            }
        }
        return lines.joined(separator: "\n")
    }

    static func decode(_ text: String) -> [String: FrontMatter.Value] {
        if text.isEmpty || text == "{}" { return [:] }
        var out: [String: FrontMatter.Value] = [:]
        for line in text.split(separator: "\n", omittingEmptySubsequences: true) {
            let parts = line.split(separator: "\t", omittingEmptySubsequences: false).map(String.init)
            guard parts.count >= 3 else { continue }
            let key = unesc(parts[1])
            switch parts[0] {
            case "b": out[key] = .bool(parts[2] == "1" || parts[2] == "true")
            case "n": if let n = Double(parts[2]) { out[key] = .number(n) }
            case "s": out[key] = .text(unesc(parts[2]))
            case "r": out[key] = .raw(unesc(parts[2]))
            case "l":
                let count = Int(parts[2]) ?? 0
                var items: [String] = []
                items.reserveCapacity(count)
                for idx in 0..<count where 3 + idx < parts.count {
                    items.append(unesc(parts[3 + idx]))
                }
                out[key] = .list(items)
            default: break
            }
        }
        return out
    }

    private static func esc(_ s: String) -> String {
        if !s.contains("\\") && !s.contains("\n") && !s.contains("\r") && !s.contains("\t") { return s }
        var out = ""
        out.reserveCapacity(s.count + 4)
        for ch in s {
            switch ch {
            case "\\": out += "\\\\"
            case "\n": out += "\\n"
            case "\r": out += "\\r"
            case "\t": out += "\\t"
            default: out.append(ch)
            }
        }
        return out
    }

    private static func unesc(_ s: String) -> String {
        guard s.contains("\\") else { return s }
        var out = ""
        out.reserveCapacity(s.count)
        var it = s.makeIterator()
        while let ch = it.next() {
            if ch == "\\", let nxt = it.next() {
                switch nxt {
                case "\\": out.append("\\")
                case "n": out.append("\n")
                case "r": out.append("\r")
                case "t": out.append("\t")
                default: out.append(nxt)
                }
            } else {
                out.append(ch)
            }
        }
        return out
    }
}

// MARK: - 文集分章、章节号排序与 order 隔 10 最小重排

public enum BookSortMode: String, Codable, CaseIterable, Hashable, Sendable {
    case recent
    case name
    case custom
}

public struct BookChapter: Equatable, Sendable, Identifiable {
    /// 子文件夹名（文集根目录直属文档为 `""`）。
    public var subfolder: String
    public var docs: [DocCard]
    public var id: String { subfolder }

    public init(subfolder: String, docs: [DocCard]) {
        (self.subfolder, self.docs) = (subfolder, docs)
    }
}

public enum ChapterOrder {
    /// 和服务端 `server/internal/shelf/order.go` 一致的中文数字章节号换算（`第十章` 排在 `第九章` 后面）。
    public static func sortKey(_ name: String) -> String {
        let pattern = #"第?[零〇一二三四五六七八九十百]+[章节回篇卷部讲课集、.．，]|第[零〇一二三四五六七八九十百]+"#
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return name }
        let matches = regex.matches(in: name, range: NSRange(name.startIndex..., in: name))
        if matches.isEmpty { return name }
        var out = name
        for match in matches.reversed() {
            guard let range = Range(match.range, in: out) else { continue }
            let slice = String(out[range])
            if let num = parseChineseChapterNumber(slice) {
                out.replaceSubrange(range, with: "\(num) ")
            }
        }
        return out
    }

    private static func parseChineseChapterNumber(_ slice: String) -> Int? {
        let digitsMap: [Character: Int] = [
            "零": 0, "〇": 0, "一": 1, "二": 2, "三": 3, "四": 4,
            "五": 5, "六": 6, "七": 7, "八": 8, "九": 9,
        ]
        var value = 0
        var section = 0
        var hasDigits = false
        for ch in slice {
            if let d = digitsMap[ch] {
                section = d
                hasDigits = true
            } else if ch == "十" || ch == "百" {
                let unit = ch == "百" ? 100 : 10
                value += max(section, 1) * unit
                section = 0
                hasDigits = true
            }
        }
        return hasDigits ? (value + section) : nil
    }

    /// 排一批文档：`pinned: true` 永远钉在最前，其余按 `mode` 排。
    public static func sort(_ cards: [DocCard], mode: BookSortMode) -> [DocCard] {
        cards.sorted { a, b in
            if a.isPinned != b.isPinned { return a.isPinned }
            switch mode {
            case .recent:
                let ta = a.modified.timeIntervalSinceReferenceDate
                let tb = b.modified.timeIntervalSinceReferenceDate
                if ta != tb { return ta > tb }
                return compareByChapterName(a, b)
            case .name:
                return compareByChapterName(a, b)
            case .custom:
                switch (a.order, b.order) {
                case (let oa?, let ob?) where oa != ob:
                    return oa < ob
                case (_?, nil):
                    return true
                case (nil, _?):
                    return false
                default:
                    return compareByChapterName(a, b)
                }
            }
        }
    }

    public static func compareByChapterName(_ a: DocCard, _ b: DocCard) -> Bool {
        let ka = sortKey(a.name)
        let kb = sortKey(b.name)
        let cmp = Natural.compare(ka, kb)
        if cmp != .orderedSame { return cmp == .orderedAscending }
        return a.path < b.path
    }

    /// 按文集下的子文件夹分章（直属文集的排在最前，其余章节按章节号自然排序）。
    public static func chapters(of cards: [DocCard], bookFolder: String, mode: BookSortMode) -> [BookChapter] {
        let prefix = bookFolder.isEmpty ? "" : bookFolder + "/"
        var grouped: [String: [DocCard]] = [:]
        for card in cards {
            let rel = card.path.hasPrefix(prefix) ? String(card.path.dropFirst(prefix.count)) : card.path
            let sub = rel.contains("/") ? String(rel.split(separator: "/", maxSplits: 1)[0]) : ""
            grouped[sub, default: []].append(card)
        }
        let sortedKeys = grouped.keys.sorted { a, b in
            if a.isEmpty != b.isEmpty { return a.isEmpty }
            return Natural.compare(sortKey(a), sortKey(b)) == .orderedAscending
        }
        return sortedKeys.map { key in
            BookChapter(subfolder: key, docs: sort(grouped[key] ?? [], mode: mode))
        }
    }

    /// 拖拽排好新的顺序 `orderedIds`（隔 10 编号），返回**只改必须改的** `(DocID, newOrder)` 列表。
    public static func minimalOrderUpdates(current: [DocCard], movedId: DocID, toIndex: Int) -> [(id: DocID, order: Int)] {
        var list = current
        guard let fromIndex = list.firstIndex(where: { $0.id == movedId }) else { return [] }
        let item = list.remove(at: fromIndex)
        let clamped = min(max(0, toIndex), list.count)
        list.insert(item, at: clamped)

        let prevOrder = clamped > 0 ? list[clamped - 1].order : nil
        let nextOrder = clamped + 1 < list.count ? list[clamped + 1].order : nil

        // 若前后邻居已有严格递增且留有空隙的 order，只改被拖动的这一篇！
        if let p = prevOrder, let n = nextOrder, n - p >= 2 {
            let mid = p + (n - p) / 2
            return item.order == mid ? [] : [(item.id, mid)]
        }
        if prevOrder == nil, let n = nextOrder, clamped == 0 {
            let candidate = n - 10
            if candidate > 0 {
                return item.order == candidate ? [] : [(item.id, candidate)]
            }
        }
        if let p = prevOrder, nextOrder == nil, clamped == list.count - 1 {
            let candidate = ((p / 10) + 1) * 10
            let target = candidate > p ? candidate : p + 10
            return item.order == target ? [] : [(item.id, target)]
        }

        // 需要按 10、20、30… 赋号时，原本已经是对应号码的绝对不动。
        var updates: [(id: DocID, order: Int)] = []
        for (idx, card) in list.enumerated() {
            let wanted = (idx + 1) * 10
            if card.order != wanted {
                updates.append((card.id, wanted))
            }
        }
        return updates
    }
}

// MARK: - 字数与资料库统计

public struct TextStats: Equatable, Sendable {
    /// 非空白字符数。
    public var characters: Int
    /// 词数（每一个汉字/假名算 1，连续西文字母数字算 1）。
    public var words: Int
    /// 非空段落数。
    public var paragraphs: Int
    /// 标点符号数。
    public var punctuation: Int
    /// 预计读完需要几分钟（至少 1 分钟，空文为 0）。
    public var readingMinutes: Int

    public static func of(_ text: String) -> TextStats {
        if text.isEmpty {
            return TextStats(characters: 0, words: 0, paragraphs: 0, punctuation: 0, readingMinutes: 0)
        }
        var chars = 0
        var words = 0
        var punct = 0
        var inLatinWord = false

        for scalar in text.unicodeScalars {
            if CharacterSet.whitespacesAndNewlines.contains(scalar) {
                if inLatinWord { words += 1; inLatinWord = false }
                continue
            }
            chars += 1
            let v = scalar.value
            let isCjk = (0x3400...0x4DBF).contains(v)
                || (0x4E00...0x9FFF).contains(v)
                || (0xF900...0xFAFF).contains(v)
                || (0x20000...0x2FA1F).contains(v)
                || (0x3040...0x30FF).contains(v)
            if isCjk {
                if inLatinWord { words += 1; inLatinWord = false }
                words += 1
            } else if CharacterSet.alphanumerics.contains(scalar) || scalar == "_" {
                inLatinWord = true
            } else {
                if inLatinWord { words += 1; inLatinWord = false }
                if CharacterSet.punctuationCharacters.contains(scalar) || CharacterSet.symbols.contains(scalar) {
                    punct += 1
                }
            }
        }
        if inLatinWord { words += 1 }

        let paras = text.replacingOccurrences(of: "\r\n", with: "\n")
            .components(separatedBy: "\n\n")
            .filter { !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
            .count

        let minutes = words == 0 ? 0 : max(1, Int(ceil(Double(words) / 350.0)))
        return TextStats(characters: chars, words: words, paragraphs: paras, punctuation: punct, readingMinutes: minutes)
    }
}

public struct MonthlyWriting: Equatable, Sendable, Identifiable {
    /// `"YYYY-MM"`
    public var month: String
    public var words: Int
    public var docs: Int
    public var id: String { month }

    public init(month: String, words: Int, docs: Int) {
        (self.month, self.words, self.docs) = (month, words, docs)
    }
}

// MARK: - 五种拷贝格式（Markdown / 带样式 / HTML / 纯文字 / 微信公众号内联样式）

public enum CopyFormat: String, CaseIterable, Sendable {
    case markdown
    case richText
    case html
    case plainText
    case wechat

    public static func render(_ format: CopyFormat, markdown source: String) -> String {
        switch format {
        case .markdown:
            return source
        case .plainText:
            return analyze(source).blocks.filter { $0.kind != .credential }.map(\.text).joined(separator: "\n\n")
        case .html, .richText:
            return WebPage.bodyHtml(of: source)
        case .wechat:
            return renderWeChatInlineHtml(source)
        }
    }

    /// 微信公众号专用：不依赖 `<style>`，所有样式直接写进每个标签的 `style="..."` 里，无紫色。
    private static func renderWeChatInlineHtml(_ source: String) -> String {
        let rawHtml = WebPage.bodyHtml(of: source)
        let tagStyles: [(tag: String, style: String)] = [
            ("h1", "font-size:22px;font-weight:700;line-height:1.4;margin:24px 0 12px;color:#1f2328;"),
            ("h2", "font-size:19px;font-weight:700;line-height:1.45;margin:20px 0 10px;padding-bottom:6px;border-bottom:1px solid #e5e7eb;color:#1f2328;"),
            ("h3", "font-size:17px;font-weight:600;line-height:1.5;margin:16px 0 8px;color:#1f2328;"),
            ("h4", "font-size:15px;font-weight:600;line-height:1.5;margin:14px 0 6px;color:#1f2328;"),
            ("p", "font-size:15px;line-height:1.8;margin:0 0 14px;color:#2b2f36;"),
            ("blockquote", "margin:14px 0;padding:10px 14px;border-left:3px solid #8b949e;background:#f6f8fa;color:#57606a;"),
            ("pre", "margin:14px 0;padding:12px 14px;background:#f6f8fa;border-radius:6px;overflow-x:auto;font-family:Menlo,Consolas,monospace;font-size:13px;line-height:1.6;color:#1f2328;"),
            ("code", "padding:2px 5px;background:#f3f4f6;border-radius:4px;font-family:Menlo,Consolas,monospace;font-size:13px;color:#1f2328;"),
            ("ul", "margin:0 0 14px;padding-left:22px;line-height:1.8;color:#2b2f36;"),
            ("ol", "margin:0 0 14px;padding-left:22px;line-height:1.8;color:#2b2f36;"),
            ("li", "font-size:15px;line-height:1.8;margin:4px 0;color:#2b2f36;"),
            ("table", "width:100%;border-collapse:collapse;margin:14px 0;font-size:14px;"),
            ("th", "border:1px solid #d0d7de;padding:8px 10px;background:#f6f8fa;font-weight:600;text-align:left;color:#1f2328;"),
            ("td", "border:1px solid #d0d7de;padding:8px 10px;color:#2b2f36;"),
            ("a", "color:#0969da;text-decoration:underline;"),
            ("hr", "border:none;border-top:1px solid #d0d7de;margin:20px 0;"),
            ("img", "max-width:100%;height:auto;border-radius:4px;display:block;margin:12px auto;"),
        ]
        var styled = rawHtml
        for (tag, css) in tagStyles {
            styled = styled.replacingOccurrences(
                of: "<\(tag)>",
                with: "<\(tag) style=\"\(css)\">"
            )
            styled = styled.replacingOccurrences(
                of: "<\(tag) ",
                with: "<\(tag) style=\"\(css)\" "
            )
        }
        return "<section style=\"font-family:-apple-system,BlinkMacSystemFont,'PingFang SC','Microsoft YaHei',sans-serif;font-size:15px;line-height:1.8;color:#2b2f36;\">\(styled)</section>"
    }
}

extension WebPage {
    /// 导出供剪贴板使用的干净 HTML 正文片段。
    package static func bodyHtml(of markdown: String) -> String {
        let about = analyze(markdown)
        let units = Array(markdown.utf16)
        var out: [String] = []
        for block in about.blocks where block.kind != .credential {
            let slice = String(decoding: units[block.range], as: UTF16.self).trimmingCharacters(in: .whitespacesAndNewlines)
            switch block.kind {
            case .heading:
                let hashes = slice.prefix { $0 == "#" }.count
                let level = min(max(1, hashes), 6)
                out.append("<h\(level)>\(escapeHtml(block.text))</h\(level)>")
            case .code:
                out.append("<pre><code>\(escapeHtml(block.text))</code></pre>")
            case .quote, .callout:
                out.append("<blockquote><p>\(escapeHtml(block.text))</p></blockquote>")
            case .table:
                out.append(renderTableHtml(slice))
            case .listItem:
                out.append("<p>• \(escapeHtml(block.text))</p>")
            default:
                if !block.text.isEmpty {
                    out.append("<p>\(escapeHtml(block.text))</p>")
                }
            }
        }
        return out.joined(separator: "\n")
    }

    private static func renderTableHtml(_ tableMd: String) -> String {
        let lines = tableMd.components(separatedBy: .newlines).filter { !$0.trimmingCharacters(in: .whitespaces).isEmpty }
        guard lines.count >= 2 else { return "<p>\(escapeHtml(tableMd))</p>" }
        func splitRow(_ line: String) -> [String] {
            var s = line.trimmingCharacters(in: .whitespaces)
            if s.hasPrefix("|") { s.removeFirst() }
            if s.hasSuffix("|") { s.removeLast() }
            return s.split(separator: "|", omittingEmptySubsequences: false).map { escapeHtml($0.trimmingCharacters(in: .whitespaces)) }
        }
        let head = splitRow(lines[0]).map { "<th>\($0)</th>" }.joined()
        let rows = lines.dropFirst(2).map { row in
            "<tr>" + splitRow(row).map { "<td>\($0)</td>" }.joined() + "</tr>"
        }.joined()
        return "<table><thead><tr>\(head)</tr></thead><tbody>\(rows)</tbody></table>"
    }

    private static func escapeHtml(_ s: String) -> String {
        s.replacingOccurrences(of: "&", with: "&amp;")
            .replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;")
            .replacingOccurrences(of: "\"", with: "&quot;")
    }
}

// MARK: - 嵌入展开（`![[甲]]`、`![[甲#节]]`，最多套三层，自己套自己就停）

public struct EmbeddedNote: Equatable, Sendable {
    public var path: String
    public var title: String
    public var anchor: String?
    public var body: String
    public var nested: [EmbeddedNote]

    public init(path: String, title: String, anchor: String?, body: String, nested: [EmbeddedNote] = []) {
        (self.path, self.title, self.anchor, self.body, self.nested) = (path, title, anchor, body, nested)
    }
}

public enum EmbedResolver {
    public static let maxDepth = 3

    /// 解析 `fromPath` 这一篇正文里的所有笔记嵌入（跳过图片附件），最多递归 3 层，遇到环立即停止。
    public static func resolveEmbeds(
        in text: String,
        fromPath: String,
        catalog: Links.Catalog,
        readDoc: (String) -> String?
    ) -> [Range<Int>: EmbeddedNote] {
        resolveRecursive(in: text, fromPath: fromPath, catalog: catalog, readDoc: readDoc, visited: [fromPath], depth: 1)
    }

    private static func resolveRecursive(
        in text: String,
        fromPath: String,
        catalog: Links.Catalog,
        readDoc: (String) -> String?,
        visited: Set<String>,
        depth: Int
    ) -> [Range<Int>: EmbeddedNote] {
        guard depth <= maxDepth else { return [:] }
        let about = analyze(text)
        var result: [Range<Int>: EmbeddedNote] = [:]
        for link in about.links where link.kind == .embed && !link.isExternal && !link.target.isEmpty {
            guard let targetPath = Links.resolve(link.target, from: fromPath, in: catalog).first,
                  Paths.isDoc(targetPath),
                  !visited.contains(targetPath),
                  let rawTarget = readDoc(targetPath)
            else { continue }
            let extracted = extractSection(from: rawTarget, anchor: link.anchor)
            var nextVisited = visited
            nextVisited.insert(targetPath)
            let nested = depth < maxDepth
                ? Array(resolveRecursive(in: extracted, fromPath: targetPath, catalog: catalog, readDoc: readDoc, visited: nextVisited, depth: depth + 1).values)
                : []
            let title = analyze(rawTarget).title ?? Paths.stem(targetPath)
            result[link.range] = EmbeddedNote(path: targetPath, title: title, anchor: link.anchor, body: extracted, nested: nested)
        }
        return result
    }

    /// 截取某一小节（含其下级子标题，直到同级或更高级标题为止）或 `^块编号` 指定的那一块；`anchor` 为空时去掉 YAML 属性返回正文。
    public static func extractSection(from text: String, anchor: String?) -> String {
        let about = analyze(text)
        let units = Array(text.utf16)
        guard let anchor, !anchor.isEmpty else {
            let start = about.front.map { min(units.count, $0.range.upperBound + 1) } ?? 0
            return String(decoding: units[start...], as: UTF16.self).trimmingCharacters(in: .whitespacesAndNewlines)
        }
        if anchor.hasPrefix("^") {
            let blockId = String(anchor.dropFirst())
            guard let block = about.blocks.first(where: { $0.id == blockId }) else { return "" }
            var slice = String(decoding: units[block.range], as: UTF16.self).trimmingCharacters(in: .whitespacesAndNewlines)
            if let range = slice.range(of: "\\s+\\^\(NSRegularExpression.escapedPattern(for: blockId))$", options: .regularExpression) {
                slice.removeSubrange(range)
            }
            return slice.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        guard let idx = Links.heading(anchor, in: about.headings) else { return "" }
        let target = about.headings[idx]
        let start = target.range.lowerBound
        let endHeading = about.headings[(idx + 1)...].first { $0.level <= target.level }
        let end = endHeading?.range.lowerBound ?? units.count
        return String(decoding: units[start..<end], as: UTF16.self).trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

// MARK: - 附件盘点（把嵌入、链接、HTML `<img>`/`<a>` 以及正在写而未落盘的草稿全部算进去）

public struct AttachmentUsage: Equatable, Sendable, Identifiable {
    public var path: String
    public var size: Int
    public var isPicture: Bool
    /// 用到它的文档路径列表（排好序）。空列表代表“没用到的”。
    public var usedBy: [String]
    public var id: String { path }

    public var isUnused: Bool { usedBy.isEmpty }

    public init(path: String, size: Int, isPicture: Bool, usedBy: [String]) {
        (self.path, self.size, self.isPicture, self.usedBy) = (path, size, isPicture, usedBy)
    }
}

public enum AttachmentAudit {
    /// 盘点一处来源里的全部附件（非 `.md`、非代码工程 `isAside` 的文件），包含正在编辑的未存盘草稿 `openDrafts`（键为文档相对路径）。
    public static func scan(
        files: [FileNode],
        docTexts: [String: String],
        openDrafts: [String: String] = [:]
    ) -> [AttachmentUsage] {
        let attachmentNodes = files.filter { $0.kind != .folder && $0.kind != .doc && !$0.isAside }
        if attachmentNodes.isEmpty { return [] }

        var allPaths = attachmentNodes.map(\.path)
        var mergedDocs = docTexts
        for (k, v) in openDrafts { mergedDocs[k] = v }
        allPaths.append(contentsOf: mergedDocs.keys)
        let catalog = Links.Catalog(Array(Set(allPaths)))

        var references: [String: Set<String>] = [:]
        for (docPath, text) in mergedDocs {
            let targets = extractAllTargets(in: text)
            for rawTarget in targets {
                let decoded = rawTarget.removingPercentEncoding ?? rawTarget
                for resolved in Links.resolve(decoded, from: docPath, in: catalog) where !Paths.isDoc(resolved) {
                    references[resolved, default: []].insert(docPath)
                }
            }
        }

        return attachmentNodes
            .sorted { Natural.compare($0.path, $1.path) == .orderedAscending }
            .map { node in
                let users = Array(references[node.path] ?? []).sorted { Natural.compare($0, $1) == .orderedAscending }
                return AttachmentUsage(path: node.path, size: max(0, node.size), isPicture: node.kind == .picture, usedBy: users)
            }
    }

    private static func extractAllTargets(in text: String) -> [String] {
        let about = analyze(text)
        var out = about.links.filter { !$0.isExternal && !$0.target.isEmpty }.map(\.target)
        // 额外扫 HTML `<img src="...">`、`<a href="...">`、`<source src="...">`（含 HTML 块与行内 HTML）
        let pattern = #"<(?:img|a|source|video|audio)\b[^>]*?\b(?:src|href)\s*=\s*["']([^"']+)["']"#
        if let regex = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]) {
            let matches = regex.matches(in: text, range: NSRange(text.startIndex..., in: text))
            for m in matches {
                if let r = Range(m.range(at: 1), in: text) {
                    let raw = String(text[r]).trimmingCharacters(in: .whitespacesAndNewlines)
                    if !raw.isEmpty && !raw.contains("://") && !raw.hasPrefix("data:") && !raw.hasPrefix("#") {
                        let clean = raw.split(separator: "#", maxSplits: 1).first.map(String.init) ?? raw
                        out.append(clean)
                    }
                }
            }
        }
        return out
    }
}

// MARK: - Library 扩展：跨来源安全搬移、附件盘点与统计

extension Library {
    /// 盘点一处来源里的全部附件（连同正打开编辑的草稿 `openDrafts` 一起算）。
    public func attachments(in place: Place.ID, openDrafts: [DocID: String] = [:]) async throws -> [AttachmentUsage] {
        let tree = try await self.tree(of: place)
        let allNodes = tree.files(under: "")
        let rows = records.catalog.rows(in: place)
        let srcFolder = try folder(place)
        let docTexts: [String: String] = try await srcFolder.run { folder in
            var map: [String: String] = [:]
            for (path, _) in rows {
                if let data = try? folder.read(path), let decoded = try? TextCodec.decode(data).text {
                    map[path] = decoded
                }
            }
            return map
        }
        var draftByPath: [String: String] = [:]
        for (id, draft) in openDrafts {
            if let known = records.catalog.known(id), known.place == place {
                draftByPath[known.path] = draft
            }
        }
        return AttachmentAudit.scan(files: allNodes, docTexts: docTexts, openDrafts: draftByPath)
    }

    /// 跨来源挪动一篇文档：先在目标来源写好正文与引用的本地附件、核对落盘内容一致，再把原来源里的放进回收站。
    @discardableResult
    public func moveAcrossPlaces(_ id: DocID, to targetPlace: Place.ID, folder targetFolder: String = "") async throws -> DocCard {
        guard let sourceRow = records.catalog.row(id) else { throw Self.gone }
        guard sourceRow.place != targetPlace else {
            let dest = Paths.join(targetFolder, Paths.name(sourceRow.path))
            _ = try await move(id, to: dest)
            return try await card(id)
        }
        let srcFiles = try writable(sourceRow.place)
        let dstFiles = try writable(targetPlace)

        let rawData = try await srcFiles.run { try $0.read(sourceRow.path) }
        let decoded = try? TextCodec.decode(rawData)
        let docText = decoded?.text ?? String(decoding: rawData, as: UTF8.self)
        let encoding = decoded?.encoding ?? .utf8
        let srcLinksCatalog = records.catalog.links(in: sourceRow.place)
        let about = analyze(docText)

        // 1. 先在原来源读出所有引用的本来源附件
        var localAttachments: [(link: Link, srcPath: String, data: Data)] = []
        for link in about.links where !link.isExternal && !link.target.isEmpty && !link.targetRange.isEmpty {
            guard let resolved = Links.resolve(link.target, from: sourceRow.path, in: srcLinksCatalog).first,
                  !Paths.isDoc(resolved),
                  let attData = try? await srcFiles.run({ try $0.read(resolved) })
            else { continue }
            localAttachments.append((link, resolved, attData))
        }

        // 2. 在目标来源写入附件与正文，并逐份回读核对字节完全一致
        let frozenAttachments = localAttachments
        let baseGoalDoc = try Paths.check(Paths.join(targetFolder, Paths.name(sourceRow.path)))
        let newDocId: DocID = try await dstFiles.run { [records] dst in
            var targetDocPath = baseGoalDoc
            for candidate in Paths.numbered(baseGoalDoc) where dst.item(candidate) == nil {
                targetDocPath = candidate
                break
            }
            let attFolder = Paths.join(Paths.folder(targetDocPath), "附件")
            var updatedText = docText
            for entry in frozenAttachments.reversed() {
                let attGoal = try Paths.check(Paths.join(attFolder, Paths.name(entry.srcPath)))
                let writtenAttPath = try dst.add(entry.data, at: attGoal)
                let verifiedAtt = try dst.read(writtenAttPath)
                guard verifiedAtt == entry.data else {
                    throw Trouble(.other, "目标来源附件校验不一致，已中止搬移")
                }
                try records.note(writtenAttPath, entry.data, in: targetPlace, id: nil, dst)
                if let rel = Self.relativePath(from: targetDocPath, to: writtenAttPath),
                   let currentLink = analyze(updatedText).links.first(where: { $0.range == entry.link.range }),
                   let edits = try? Edits.setTarget(of: currentLink, to: rel, in: updatedText),
                   let applied = try? Edits.apply(edits, to: updatedText) {
                    updatedText = applied
                }
            }
            let encodedOut = (try? TextCodec.encode(updatedText, as: encoding)) ?? Data(updatedText.utf8)
            let writtenDocPath = try dst.add(encodedOut, at: targetDocPath)
            let verifiedDoc = try dst.read(writtenDocPath)
            guard verifiedDoc == encodedOut else {
                throw Trouble(.other, "目标来源正文校验不一致，原文档未改动")
            }
            guard let id = try records.note(writtenDocPath, encodedOut, in: targetPlace, id: nil, dst).id else {
                throw Self.gone
            }
            return id
        }
        wrote(in: targetPlace)

        // 3. 目标来源全部核对无误后，再把原来源的文档（以及没有被别篇引用的随迁附件）移入回收站
        let remainingUsages = try await attachments(in: sourceRow.place)
        try await trash(id)
        for attPath in Set(localAttachments.map(\.srcPath)) {
            let otherUsers = remainingUsages.first { $0.path == attPath }?.usedBy.filter { $0 != sourceRow.path } ?? []
            if otherUsers.isEmpty {
                try? await trash(path: attPath, in: sourceRow.place)
            }
        }
        return try await card(newDocId)
    }

    private static func relativePath(from docPath: String, to targetPath: String) -> String? {
        let fromParts = Paths.folder(docPath).split(separator: "/").map(String.init)
        let toParts = targetPath.split(separator: "/").map(String.init)
        var common = 0
        while common < fromParts.count && common < toParts.count - 1 && fromParts[common] == toParts[common] {
            common += 1
        }
        let ups = Array(repeating: "..", count: fromParts.count - common)
        let downs = Array(toParts[common...])
        return (ups + downs).joined(separator: "/")
    }

    /// 按月份统计整个资料库每月写了多少字和多少篇。
    public func monthlyWritingStats() async -> [MonthlyWriting] {
        let allCards = (try? await docs()) ?? []
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM"
        var buckets: [String: (words: Int, docs: Int)] = [:]
        for card in allCards {
            let key = formatter.string(from: card.modified)
            var cur = buckets[key] ?? (0, 0)
            cur.words += card.words
            cur.docs += 1
            buckets[key] = cur
        }
        return buckets.keys.sorted().map { key in
            let v = buckets[key]!
            return MonthlyWriting(month: key, words: v.words, docs: v.docs)
        }
    }
}
