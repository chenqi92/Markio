import Foundation

/// 几行内容接成一段，记着每个字原来在哪里。行和行之间是一个 `\n`，不管原来怎么换行。
struct Content {
    private(set) var units: [UInt16] = []
    private var places: [(at: Int, from: Int)] = []
    /// 上次找到了第几段。多半是从前往后问的，不用每次从头找。
    private var near = 0

    /// 原文里本来就连着的，不用抄一遍。
    static func isContiguous(_ segments: ArraySlice<Segment>, in text: Units) -> Bool {
        var end: Int?
        for segment in segments {
            if segment.pad > 0 { return false }
            if let end, end + 1 != segment.from || text[end] != 10 { return false }
            end = segment.endsLine ? segment.to : -9
        }
        return true
    }

    mutating func fill(_ segments: ArraySlice<Segment>, from text: Units) {
        units.removeAll(keepingCapacity: true)
        places.removeAll(keepingCapacity: true)
        near = 0
        for segment in segments {
            units.append(contentsOf: repeatElement(32, count: segment.pad))
            places.append((units.count, segment.from))
            units.append(contentsOf: UnsafeBufferPointer(start: text.base + segment.from, count: segment.to - segment.from))
            if segment.endsLine { units.append(10) }
        }
    }

    mutating func origin(_ at: Int) -> Int {
        guard !places.isEmpty else { return at }
        if at < places[near].at { near = 0 }
        if near + 8 < places.count, places[near + 8].at <= at {
            var (low, high) = (near + 8, places.count)
            while high - low > 1 {
                let middle = (low + high) / 2
                if places[middle].at <= at { low = middle } else { high = middle }
            }
            near = low
        }
        while near + 1 < places.count, places[near + 1].at <= at { near += 1 }
        return places[near].from + at - places[near].at
    }
}

/// 链接写法里的几个部分，规则和 CommonMark 一样。
enum LinkScan {
    /// 方括号里的名字，返回 `]` 后面的位置。里面不能再有方括号。
    static func label(_ text: Units, _ at: Int) -> Int? {
        guard text[at] == u("[") else { return nil }
        var end = at + 1
        while end < text.count, end - at <= 1000 {
            switch text.base[end] {
            case u("]"): return end + 1
            case u("["): return nil
            case u("\\"): end += isPunctuation(text[end + 1]) ? 2 : 1
            default: end += 1
            }
        }
        return nil
    }

    /// 地址从哪里到哪里，不含尖括号；`end` 是整个写法的结尾。
    static func destination(_ text: Units, _ at: Int) -> (from: Int, to: Int, end: Int)? {
        guard at < text.count else { return nil }
        var end = at
        if text.base[at] == u("<") {
            end += 1
            while end < text.count {
                switch text.base[end] {
                case u(">"): return (at + 1, end, end + 1)
                case u("<"), 10: return nil
                case u("\\"): end += 2
                default: end += 1
                }
            }
            return nil
        }
        var depth = 0
        while end < text.count {
            let unit = text.base[end]
            if unit == u("\\"), isPunctuation(text[end + 1]) { end += 2; continue }
            if unit == u("(") {
                depth += 1
                if depth > 32 { return nil }
            } else if unit == u(")") {
                if depth == 0 { break }
                depth -= 1
            } else if unit <= 32 && unit != 0 || unit == 127 {
                if end == at { return nil }
                break
            }
            end += 1
        }
        return depth == 0 ? (at, end, end) : nil
    }

    /// 引号里的标题，返回后面的位置。
    static func title(_ text: Units, _ at: Int) -> Int? {
        let open = text[at]
        guard open == u("\"") || open == u("'") || open == u("(") else { return nil }
        let close = open == u("(") ? u(")") : open
        var end = at + 1
        while end < text.count {
            let unit = text.base[end]
            if unit == u("\\"), isPunctuation(text[end + 1]) { end += 2; continue }
            if unit == close { return end + 1 }
            if unit == u("("), open == u("(") { return nil }
            end += 1
        }
        return nil
    }

    static func skipSpaces(_ text: Units, _ at: Int) -> Int {
        var at = at
        while at < text.count, isSpace(text.base[at]) { at += 1 }
        return at
    }

    /// 比较名字用的写法：不分大小写，连着的空白算一个空格。
    static func key(_ text: Units, _ from: Int, _ to: Int) -> String {
        text.string(from, to).split(whereSeparator: \.isWhitespace).joined(separator: " ").lowercased()
    }

    /// `[名字]: 目标 '标题'`。返回目标的位置，和整个定义的结尾（换行符后面）。
    static func definition(_ text: Units, _ at: Int) -> (key: String, from: Int, to: Int, end: Int)? {
        guard let label = label(text, at), text[label] == u(":") else { return nil }
        let key = key(text, at + 1, label - 1)
        guard !key.isEmpty, let place = destination(text, skipLine(text, label + 1)) else { return nil }
        var end = text.skipBlanks(place.end, to: text.count)
        let next = skipLine(text, place.end)
        if next > place.end, let title = title(text, next) {
            let after = text.skipBlanks(title, to: text.count)
            if after >= text.count || text.base[after] == 10 { end = after }
        }
        guard end >= text.count || text.base[end] == 10 else { return nil }
        return (key, place.from, place.to, min(end + 1, text.count))
    }

    /// 空白，中间最多换一行。
    private static func skipLine(_ text: Units, _ at: Int) -> Int {
        let end = text.skipBlanks(at, to: text.count)
        return text[end] == 10 ? text.skipBlanks(end + 1, to: text.count) : end
    }
}

extension BlockParser {
    /// 段落开头的链接定义拿出来，剩下的才是正文。返回还有没有正文，和定义到哪里为止。
    mutating func settleDefinitions(of node: Int) -> (hasContent: Bool, end: Int) {
        let first = Int(out.nodes[node].from), whole = (true, 0)
        guard first < out.segments.count, text[out.segments[first].from] == u("[") else { return whole }
        // `[[双链]]`、`[ ] 任务` 打头的段落多得多，先看一眼就能放过。
        let line = out.segments[first]
        var at = line.from + 1
        while at < line.to, text.base[at] != u("]"), text.base[at] != u("[") { at += text.base[at] == u("\\") ? 2 : 1 }
        if at < line.to, text.base[at] == u("[") || text[at + 1] != u(":") { return whole }

        var content = Content()
        content.fill(out.segments[first...], from: text)
        var lines = 0, end = 0
        content.units.withUnsafeBufferPointer { buffer in
            let units = Units(buffer.baseAddress!, count: buffer.count)
            var at = 0
            while at < units.count, units.base[at] == u("["), let found = LinkScan.definition(units, at) {
                lines += buffer[at..<found.end].reduce(0) { $0 + ($1 == 10 ? 1 : 0) }
                end = out.segments[first + lines - 1].to
                at = found.end
                let from = content.origin(found.from), to = found.to > found.from ? content.origin(found.to - 1) + 1 : from
                let url = Entity.unescape(units, found.from, found.to)
                let place = Target.place(in: text, from, to, url: url)
                let target = Target(url)
                out.chunk.definitions.append(
                    Definition(name: found.key, target: target, place: place.lowerBound - out.start..<place.upperBound - out.start))
            }
        }
        guard lines > 0 else { return whole }
        out.nodes[node].from += Int32(lines)
        guard first + lines < out.segments.count else { return (false, end) }
        out.nodes[node].start = Int32(out.segments[first + lines].from)
        return (true, end)
    }
}
