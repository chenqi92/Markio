import Foundation
import MarkioText

/// 一篇读出来以后，目录和索引要用的东西。账号块不在里面。
struct Reading: Sendable {
    struct Mention: Sendable {
        var target: String
        var label: String?
        var range: Range<Int>
    }

    /// 再大的只有名字，不进搜索。
    static let mostBytes = 8 << 20

    var hash: String
    var title: String?
    var excerpt = ""
    var words = 0
    var aliases: [String] = []
    var order: Int?
    var isPinned = false
    var color: DocColor?
    var props: [String: FrontMatter.Value] = [:]
    var blocks: [Block] = []
    /// 里面有密钥的那几块，洗过是什么样。发出去只用这一份。照整篇认的：光看一段，认不出是密钥。
    var cleans: [Int: String] = [:]
    /// 未剥离行内记号时，`block.text` 在 `raw[block.range]` 里的起始 UTF-16 偏移，供搜索零读盘精准定位。
    var leads: [Int: Int] = [:]
    /// 每一节的标题，`Block.section` 是第几个。
    var sections: [String] = []
    var links: [Mention] = []
    var tags: [String] = []
    var todos: [(text: String, mark: Int)] = []

    /// 不是文字的、太大的，只记下是哪一版。
    init(_ data: Data) {
        hash = Folder.version(data)
        if data.count <= Self.mostBytes, let text = try? TextCodec.decode(data).text { take(text) }
    }

    private mutating func take(_ text: String) {
        let about = analyze(text)
        title = about.title.flatMap { $0.allSatisfy(\.isWhitespace) ? nil : $0 }
        let units = Array(text.utf16)
        words = Self.fastWordCount(text, units: units)
        aliases = about.front?.aliases ?? []
        if let front = about.front {
            var dict: [String: FrontMatter.Value] = [:]
            for field in front.fields where dict[field.key] == nil {
                dict[field.key] = field.value
            }
            props = dict
            order = Self.extractInt(dict["order"])
            isPinned = Self.extractBool(dict["pinned"])
            if case .text(let c)? = dict["color"] { color = DocColor(tag: c) }
            else if case .raw(let c)? = dict["color"] { color = DocColor(tag: c) }
        }
        blocks = about.blocks.filter { $0.kind != .credential && !$0.text.isEmpty }
        for (idx, block) in blocks.enumerated() {
            if let lead = Self.verbatimLead(units: units, block: block) {
                leads[idx] = lead
            }
        }
        clean(text, units: units, about)
        sections = about.headings.map(\.text)
        links = about.links.filter { !$0.isExternal && !$0.target.isEmpty }.map { Mention(target: $0.target, label: $0.label, range: $0.range) }
        tags = about.tags.map(\.name)
        todos = about.tasks.filter { !$0.isDone }.map { ($0.text, $0.mark.lowerBound) }
        excerpt = opening()
    }

    private static func verbatimLead(units: [UInt16], block: Block) -> Int? {
        if block.id != nil { return nil }
        let start = block.range.lowerBound, end = block.range.upperBound
        guard start >= 0, end <= units.count, end >= start else { return nil }
        let textUnits = Array(block.text.utf16)
        let lead = (end - start) - textUnits.count
        guard lead >= 0 else { return nil }
        for i in start..<(start + lead) {
            if !isBlockPrefixChar(units[i]) { return nil }
        }
        return units[(start + lead)..<end].elementsEqual(textUnits) ? lead : nil
    }

    @inline(__always) private static func isBlockPrefixChar(_ u: UInt16) -> Bool {
        switch u {
        case 0x20, 0x09, 0x23, 0x2D, 0x2A, 0x2B, 0x3E, 0x2E, 0x29, 0x5B, 0x5D, 0x78, 0x58, 0x30...0x39:
            return true
        default:
            return false
        }
    }

    private static func fastWordCount(_ text: String, units: [UInt16]) -> Int {
        let fast = units.withUnsafeBufferPointer { buf -> Int? in
            var c = 0
            for i in 0..<buf.count {
                let u = buf[i]
                if u <= 0x007F {
                    if u != 0x20 && u != 0x0A && u != 0x0D && u != 0x09 && u != 0x0B && u != 0x0C {
                        c &+= 1
                    }
                } else if (u >= 0x3001 && u <= 0x9FFF) || (u >= 0xFF01 && u <= 0xFF5E) {
                    c &+= 1
                } else if u == 0x3000 || u == 0x00A0 {
                    continue
                } else {
                    return nil
                }
            }
            return c
        }
        return fast ?? text.count { !$0.isWhitespace }
    }

    private mutating func clean(_ text: String, units: [UInt16], _ about: Analysis) {
        let holes = Withheld.holes(in: text, units, about, canStop: false)
        if holes.isEmpty { return }
        for (at, block) in blocks.enumerated() {
            var (out, from, isHit) = ([UInt16](), block.range.lowerBound, false)
            for hole in holes where hole.range.overlaps(block.range) {
                let own = hole.range.clamped(to: block.range)
                (out, from, isHit) = (out + units[from..<own.lowerBound] + Withheld.mark(hole.isAccount).utf16, own.upperBound, true)
            }
            guard isHit else { continue }
            let part = String(decoding: out + units[from..<block.range.upperBound], as: UTF16.self), plain = analyze(part).blocks.map(\.text).joined(separator: "\n")
            let words = plain.isEmpty ? part : plain
            if words != block.text { cleans[at] = words }
        }
    }

    /// 没起名字时拿什么当名字：标题，没有就是第一行的头一句。
    static func opener(of text: String) -> String? {
        let about = analyze(text)
        if let title = about.title, !title.allSatisfy(\.isWhitespace) { return title }
        guard let block = about.blocks.first(where: { shown.contains($0.kind) && !$0.text.allSatisfy(\.isWhitespace) }) else { return nil }
        // 块里的换行已经并掉了，回到原文只取第一行。
        let line = (text as NSString).substring(with: NSRange(block.range)).split(whereSeparator: \.isNewline).first.map { analyze(String($0)).blocks.first?.text ?? "" } ?? ""
        let words = (line.isEmpty ? block.text : line).drop { $0.isWhitespace || stops.contains($0) }
        return String(words.prefix { !stops.contains($0) }.prefix(30))
    }

    private static let stops = "。！？!?；;"
    private static let shown: [Block.Kind] = [.paragraph, .listItem, .quote, .callout]

    /// 正文的开头。标题在列表上已经有了，代码和表格当摘要看不懂。
    private func opening() -> String {
        var out = ""
        for block in blocks where Self.shown.contains(block.kind) {
            let text = block.text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
            if text.isEmpty { continue }
            out += out.isEmpty ? text : " " + text
            if out.count >= 160 { break }
        }
        return String(out.prefix(160))
    }

    /// 切成能拿来回答的段落：一小节里挨着的几块凑到差不多长。和服务端一样切。
    func passages(title: String) -> [(about: Passage, blocks: Range<Int>, range: Range<Int>)] {
        var (out, from, size) = ([(about: Passage, blocks: Range<Int>, range: Range<Int>)](), 0, 0)
        func flush(_ end: Int) {
            defer { (from, size) = (end, 0) }
            guard from < end, size > 0 else { return }
            let own = blocks[from..<end], name = own.first!.section.flatMap { sections.indices.contains($0) ? sections[$0].trimmingCharacters(in: .whitespacesAndNewlines) : nil } ?? ""
            out.append((Passage(title: title, section: name == title ? "" : name, text: own.map(\.text).joined(separator: "\n")), from..<end, own.first!.range.lowerBound..<own.last!.range.upperBound))
        }
        for (at, block) in blocks.enumerated() {
            let long = block.text.unicodeScalars.count
            if at > from, block.section != blocks[from].section || size + long > 260 { flush(at) }
            size += long
        }
        flush(blocks.count)
        // 只有题目没有正文的也要找得到。
        if blocks.isEmpty { out.append((Passage(title: title, section: "", text: ""), 0..<0, 0..<0)) }
        return out
    }

    private static func extractInt(_ value: FrontMatter.Value?) -> Int? {
        switch value {
        case .number(let n)?: return Int(n.rounded())
        case .text(let s)?, .raw(let s)?: return Int(s.trimmingCharacters(in: .whitespaces))
        default: return nil
        }
    }

    private static func extractBool(_ value: FrontMatter.Value?) -> Bool {
        switch value {
        case .bool(let b)?: return b
        case .text(let s)?, .raw(let s)?:
            let lower = s.trimmingCharacters(in: .whitespaces).lowercased()
            return lower == "true" || lower == "是" || lower == "yes" || lower == "1"
        default: return false
        }
    }
}
