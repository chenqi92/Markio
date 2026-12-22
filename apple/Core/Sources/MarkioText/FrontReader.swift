import Foundation

/// 属性里每个字段怎么读。
struct FrontReader {
    typealias Line = (start: Int, end: Int)

    let text: Units
    /// 键后面属于它的几行。
    let more: ArraySlice<Line>

    private struct Value {
        var value: FrontMatter.Value
        var shape: Front.Shape
        var range: Range<Int>
        var items: [Front.Item] = []
    }

    /// `key:` 后面跟空白或行尾才算；`https://…` 不算。返回键名，和冒号后面的位置。
    static func key(_ text: Units, _ start: Int, _ end: Int) -> (name: String, after: Int)? {
        guard start < end, ![32, 9, u("#"), u("["), u("{")].contains(text.base[start]), !isItem(text, start, end) else { return nil }
        func ends(_ colon: Int) -> Bool { colon + 1 >= end || isBlank(text.base[colon + 1]) }
        if let quoted = YAMLScalar.unquote(text, start, to: end) {
            let colon = text.trimWhite(quoted.end, end).0
            return colon < end && text.base[colon] == u(":") && ends(colon) ? (quoted.text, colon + 1) : nil
        }
        guard let colon = (start..<end).first(where: { text.base[$0] == u(":") && ends($0) }) else { return nil }
        let name = text.trimWhite(start, colon)
        return name.0 < name.1 ? (text.string(start, name.1), colon + 1) : nil
    }

    private static func isItem(_ text: Units, _ start: Int, _ end: Int) -> Bool {
        text.base[start] == u("-") && (start + 1 == end || text.base[start + 1] == 32)
    }

    /// 返回字段，以及有没有字段以外的内容。`end` 是结束那条 `---` 的行首。
    static func entries(_ text: Units, _ lines: [Line], end: Int) -> ([Front.Entry], Bool) {
        var entries: [Front.Entry] = [], hasOthers = false, at = 0
        while at < lines.count {
            let line = lines[at]
            guard let key = key(text, line.start, line.end) else {
                hasOthers = hasOthers || !text.isWhite(line.start, line.end)
                at += 1
                continue
            }
            // 缩进的行，以及和键对齐的 `- ` 列表，都属于这个字段。
            let isOpen = isEmpty(text, key.after, line.end)
            var next = at + 1
            for index in (at + 1)..<max(at + 1, lines.count) {
                let (start, end) = lines[index]
                if text.isWhite(start, end) || text.base[start] == u("#") { continue }
                guard isBlank(text.base[start]) || isOpen && isItem(text, start, end) else { break }
                next = index + 1
            }
            let reader = FrontReader(text: text, more: lines[(at + 1)..<next])
            let value = reader.read(key.after, line.end)
            // 空值的位置放在冒号后面，补值时好加空格。
            let range = value.shape == .empty ? key.after..<key.after : value.range
            entries.append(
                Front.Entry(
                    key: key.name, value: value.value, shape: value.shape, range: line.start..<range.upperBound,
                    afterColon: key.after, valueRange: range, items: value.items,
                    lines: line.start..<(next < lines.count ? lines[next].start : end)))
            at = next
        }
        return (entries, hasOthers)
    }

    private static func isEmpty(_ text: Units, _ from: Int, _ end: Int) -> Bool {
        let from = text.trimWhite(from, end).0
        return from == end || text.base[from] == u("#")
    }

    // MARK: 值

    private func read(_ after: Int, _ end: Int) -> Value {
        let start = text.trimWhite(after, end).0
        if let value = inline(start, end) { return value }
        // 看不懂的原样留着。
        let from = Self.isEmpty(text, after, end) ? moreStart ?? start : start
        let range = from..<max(from, more.last.map { text.trimWhite($0.start, $0.end).1 } ?? end)
        return Value(value: .raw(text.string(range.lowerBound, range.upperBound)), shape: .other, range: range)
    }

    private var moreStart: Int? { more.first { !text.isWhite($0.start, $0.end) }?.start }

    private func inline(_ start: Int, _ end: Int) -> Value? {
        if Self.isEmpty(text, start, end) {
            return more.isEmpty ? Value(value: .text(""), shape: .empty, range: start..<start) : blockList()
        }
        switch text.base[start] {
        case u("\""), u("'"): return more.isEmpty ? line(start, end) : nil
        case u("["): return flowList(start, more.last?.end ?? end)
        case u("|"), u(">"): return blockText(start, end)
        case u("{"), u("&"), u("*"), u("!"), u("%"), u("@"), u("`"): return nil
        case u("-") where Self.isItem(text, start, end): return nil
        default: return more.isEmpty ? line(start, end) : folded(start, end)
        }
    }

    /// 一行里写完的文字、数字、布尔。
    private func line(_ start: Int, _ end: Int) -> Value? {
        guard let item = scalar(start, end) else { return nil }
        let value = item.quote == .none ? YAMLScalar.typed(item.text) : .text(item.text)
        return Value(value: value, shape: .scalar(item.quote), range: item.range)
    }

    /// 从 `start` 到行尾的一个值，去掉行尾注释。
    private func scalar(_ start: Int, _ end: Int) -> Front.Item? {
        if start < end, text.base[start] == u("\"") || text.base[start] == u("'") {
            guard let item = quoted(start, end) else { return nil }
            let rest = text.trimWhite(item.range.upperBound, end).0
            let isClean = rest == end || text.base[rest] == u("#") && rest > item.range.upperBound
            return isClean ? item : nil
        }
        let comment = (start..<max(start, end)).first { $0 > start && text.base[$0] == u("#") && isBlank(text.base[$0 - 1]) }
        return plain(start, text.trimWhite(start, comment ?? end).1)
    }

    private func quoted(_ start: Int, _ end: Int) -> Front.Item? {
        guard let (words, close) = YAMLScalar.unquote(text, start, to: end) else { return nil }
        let quote: YAMLScalar.Quote = text.base[start] == u("'") ? .single : .double
        return Front.Item(text: words, range: start..<close, inner: start + 1..<close - 1, quote: quote)
    }

    private func plain(_ start: Int, _ end: Int) -> Front.Item {
        Front.Item(text: text.string(start, end), range: start..<max(start, end), inner: start..<max(start, end))
    }

    private func list(_ items: [Front.Item], _ shape: Front.Shape, _ range: Range<Int>) -> Value {
        Value(value: .list(items.map(\.text)), shape: shape, range: range, items: items)
    }

    /// `[a, "b", c]`，可以跨行。里面再套列表或映射的不读。
    private func flowList(_ start: Int, _ limit: Int) -> Value? {
        var items: [Front.Item] = [], at = start + 1
        while true {
            at = text.trimWhite(at, limit).0
            guard at < limit else { return nil }
            switch text.base[at] {
            case u("]"):
                // 后面只能是注释。还有别的内容就是没写对，整个原样留着。
                var rest = at + 1
                while rest < limit {
                    let end = (rest..<limit).first { isNewline(text.base[$0]) } ?? limit
                    guard Self.isEmpty(text, rest, end) else { return nil }
                    rest = end + 1
                }
                return list(items, .flowList, start..<at + 1)
            case u(","): at += 1
            case u("["), u("{"), u("&"), u("*"), u("!"): return nil
            case u("\""), u("'"):
                guard let item = quoted(at, limit) else { return nil }
                items.append(item)
                at = item.range.upperBound
            default:
                guard let close = (at..<limit).first(where: { text.base[$0] == u(",") || text.base[$0] == u("]") }) else { return nil }
                let item = plain(at, text.trimWhite(at, close).1)
                if isNested(item.text) || item.text.unicodeScalars.contains(where: { $0 == "\n" || $0 == "\r" }) { return nil }
                items.append(item)
                at = item.range.upperBound
            }
        }
    }

    private func isNested(_ text: String) -> Bool { text.contains(": ") || text.hasSuffix(":") }

    /// 每项一行。缩进要一致，每项只能是一个值，否则不读。
    private func blockList() -> Value? {
        var items: [Front.Item] = [], indent: Int?
        for (start, end) in more where !text.isWhite(start, end) {
            let width = text.run(of: 32, at: start), sign = start + width
            if text.base[sign] == u("#") { continue }
            guard indent ?? width == width, text.base[sign] == u("-") else { return nil }
            indent = width
            guard sign + 1 == end || isBlank(text.base[sign + 1]) else { return nil }
            let from = text.trimWhite(sign + 1, end).0
            guard var item = scalar(from, end) else { return nil }
            if item.quote == .none {
                // `- # 说明` 整个是注释；`- #茶` 不合 YAML，但很多人这样写标签，当文字。
                if item.text == "#" || item.text.hasPrefix("# ") { item = plain(from, from) }
                let isOther = item.text.first.map { "[{&*!|>".contains($0) } ?? false
                if isOther || item.text.hasPrefix("- ") || isNested(item.text) { return nil }
            }
            items.append(item)
        }
        guard let last = items.last, let start = moreStart else { return nil }
        return list(items, .blockList(indent: indent ?? 0), start..<last.range.upperBound)
    }

    /// `|` 保留换行，`>` 把连着的行接起来。结尾的空行不要。
    private func blockText(_ start: Int, _ end: Int) -> Value? {
        var at = start + 1, explicit: Int?
        while at < end, !isBlank(text.base[at]) {
            let unit = text.base[at]
            guard unit == u("+") || unit == u("-") || isDigit(unit) && unit != u("0"), at - start <= 2 else { return nil }
            if isDigit(unit), explicit == nil { explicit = Int(unit - 48) }
            at += 1
        }
        guard Self.isEmpty(text, at, end), let last = more.last else { return nil }
        guard let indent = explicit ?? moreStart.map({ text.run(of: 32, at: $0) }) else { return nil }
        let lines = more.map { text.string($0.start + min(indent, text.run(of: 32, at: $0.start)), $0.end) }
        let content = text.base[start] == u("|") ? lines.joined(separator: "\n") : Self.fold(lines)
        return Value(value: .text(Self.trimEnd(content)), shape: .other, range: start..<text.trimWhite(last.start, last.end).1)
    }

    /// 没有引号、直接折到下一行的文字。
    private func folded(_ start: Int, _ end: Int) -> Value? {
        let first = text.string(start, text.trimWhite(start, end).1)
        guard !first.contains(" #"), let last = more.last else { return nil }
        let rest = more.map { let (from, to) = text.trimWhite($0.start, $0.end); return text.string(from, to) }
        return Value(value: .text(Self.fold([first] + rest)), shape: .other, range: start..<text.trimWhite(last.start, last.end).1)
    }

    private static func fold(_ lines: [String]) -> String {
        var out = ""
        for line in lines.map(trimEnd) {
            if line.isEmpty { out += "\n"; continue }
            if !out.isEmpty, !out.hasSuffix("\n") { out += " " }
            out += line
        }
        return out
    }

    private static func trimEnd(_ text: String) -> String {
        var text = Substring(text)
        while text.last?.isWhitespace == true { text.removeLast() }
        return String(text)
    }
}
