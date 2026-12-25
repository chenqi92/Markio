import Foundation

/// 没连上的提及：正文里提到了某篇标题或别名、又没写成链接的地方，可逐处或全部连成双链。
/// 规则和用例在 `dialect/mention.json`。
public enum Mentions {
    public struct Hit: Equatable, Sendable {
        /// 原文里的 UTF-16 范围。
        public var range: Range<Int>
        /// 所在整行（不含行尾换行）的 UTF-16 范围。
        public var lineRange: Range<Int>
        /// 原文里命中的字面文字。
        public var matched: String
        /// 把命中处用 `‹…›` 标出来的整行预览文字。
        public var markedLine: String

        public init(range: Range<Int>, lineRange: Range<Int>, matched: String, markedLine: String) {
            (self.range, self.lineRange, self.matched, self.markedLine) = (range, lineRange, matched, markedLine)
        }
    }

    /// 找出 `text` 里对 `title` 或 `aliases` 的所有未链接提及。
    public static func find(in text: String, title: String, aliases: [String] = []) -> [Hit] {
        var seen = Set<String>()
        let terms = ([title] + aliases)
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { isSearchableName($0) && seen.insert($0.lowercased()).inserted }
            .sorted { $0.utf16.count > $1.utf16.count }
        guard !terms.isEmpty else { return [] }

        let units = Array(text.utf16)
        let excluded = excludedRanges(in: text, units: units)
        func isExcluded(_ span: Range<Int>) -> Bool {
            for r in excluded {
                if r.upperBound <= span.lowerBound { continue }
                if r.lowerBound >= span.upperBound { break }
                return true
            }
            return false
        }

        let termUnits: [(raw: String, lower: [UInt16], startsLatin: Bool, endsLatin: Bool)] = terms.map { term in
            let lowerUnits = Array(term.lowercased().utf16)
            let scalars = Array(term.unicodeScalars)
            return (
                term,
                lowerUnits,
                scalars.first.map(isLatinWordScalar) ?? false,
                scalars.last.map(isLatinWordScalar) ?? false
            )
        }

        var hits: [Hit] = []
        var lineStart = 0
        while lineStart < units.count {
            var lineEnd = lineStart
            while lineEnd < units.count && units[lineEnd] != 0x0A && units[lineEnd] != 0x0D { lineEnd += 1 }
            let lineRange = lineStart..<lineEnd

            var pos = lineStart
            while pos < lineEnd {
                if isExcluded(pos..<(pos + 1)) {
                    pos += 1
                    continue
                }
                var matchedHere: Range<Int>?
                for candidate in termUnits {
                    let len = candidate.lower.count
                    guard pos + len <= lineEnd else { continue }
                    let span = pos..<(pos + len)
                    if isExcluded(span) { continue }
                    if !matchesIgnoreCase(units, at: pos, lowerPattern: candidate.lower) { continue }
                    if candidate.startsLatin, let prev = scalarBefore(units, at: pos), isLatinWordScalar(prev) { continue }
                    if candidate.endsLatin, let next = scalarAt(units, at: pos + len), isLatinWordScalar(next) { continue }
                    matchedHere = span
                    break
                }
                if let span = matchedHere {
                    let matchedText = String(decoding: units[span], as: UTF16.self)
                    let before = String(decoding: units[lineStart..<span.lowerBound], as: UTF16.self)
                    let after = String(decoding: units[span.upperBound..<lineEnd], as: UTF16.self)
                    hits.append(Hit(range: span, lineRange: lineRange, matched: matchedText, markedLine: "\(before)‹\(matchedText)›\(after)"))
                    pos = span.upperBound
                } else {
                    pos += (pos + 1 < lineEnd && (0xD800...0xDBFF).contains(units[pos])) ? 2 : 1
                }
            }

            lineStart = lineEnd
            if lineStart < units.count && units[lineStart] == 0x0D { lineStart += 1 }
            if lineStart < units.count && units[lineStart] == 0x0A { lineStart += 1 }
        }
        return hits
    }

    /// 把第 `at` 处未链接提及改成双链；表格里若带 `|` 说明则自动转义为 `\|`。
    public static func link(in text: String, at index: Int, title: String, aliases: [String] = []) -> String? {
        let all = find(in: text, title: title, aliases: aliases)
        guard all.indices.contains(index) else { return nil }
        return applyLinks([all[index]], in: text, title: title)
    }

    /// 把整篇里所有未链接提及一次全部连上。
    public static func linkAll(in text: String, title: String, aliases: [String] = []) -> String? {
        let all = find(in: text, title: title, aliases: aliases)
        guard !all.isEmpty else { return nil }
        return applyLinks(all, in: text, title: title)
    }

    private static func applyLinks(_ targets: [Hit], in text: String, title: String) -> String {
        let tableBlocks = analyze(text).blocks.filter { $0.kind == .table }.map(\.range)
        func isInTable(_ range: Range<Int>) -> Bool {
            tableBlocks.contains { range.lowerBound >= $0.lowerBound && range.upperBound <= $0.upperBound }
        }
        let units = Array(text.utf16)
        var out: [UInt16] = []
        var cursor = 0
        for hit in targets.sorted(by: { $0.range.lowerBound < $1.range.lowerBound }) {
            out += units[cursor..<hit.range.lowerBound]
            let replacement: String
            if hit.matched == title {
                replacement = "[[\(title)]]"
            } else {
                let sep = isInTable(hit.range) ? "\\|" : "|"
                replacement = "[[\(title)\(sep)\(hit.matched)]]"
            }
            out += replacement.utf16
            cursor = hit.range.upperBound
        }
        out += units[cursor...]
        return String(decoding: out, as: UTF16.self)
    }

    // MARK: 辅助

    /// 一个汉字的名字不找，两个及以下纯西文字母的名字也不找。
    private static func isSearchableName(_ name: String) -> Bool {
        let scalars = Array(name.unicodeScalars)
        guard !scalars.isEmpty else { return false }
        let hasCjk = scalars.contains(where: isCjkScalar)
        return hasCjk ? scalars.count >= 2 : scalars.count >= 3
    }

    private static func isCjkScalar(_ s: Unicode.Scalar) -> Bool {
        let v = s.value
        return (0x3400...0x4DBF).contains(v)
            || (0x4E00...0x9FFF).contains(v)
            || (0xF900...0xFAFF).contains(v)
            || (0x20000...0x2FA1F).contains(v)
            || (0x3040...0x30FF).contains(v)
            || (0xAC00...0xD7AF).contains(v)
    }

    private static func isLatinWordScalar(_ s: Unicode.Scalar) -> Bool {
        if isCjkScalar(s) { return false }
        return CharacterSet.alphanumerics.contains(s) || s == "_"
    }

    private static func matchesIgnoreCase(_ units: [UInt16], at start: Int, lowerPattern: [UInt16]) -> Bool {
        for i in 0..<lowerPattern.count {
            var u = units[start + i]
            if u >= 0x41 && u <= 0x5A { u += 32 }
            if u != lowerPattern[i] {
                // 非 ASCII 大小写回退
                let slice = String(decoding: units[start..<(start + lowerPattern.count)], as: UTF16.self).lowercased()
                let pat = String(decoding: lowerPattern, as: UTF16.self)
                return slice == pat
            }
        }
        return true
    }

    private static func excludedRanges(in text: String, units: [UInt16]) -> [Range<Int>] {
        let analysis = analyze(text)
        var ranges: [Range<Int>] = []
        if let front = analysis.front {
            ranges.append(0..<min(units.count, front.range.upperBound + 1))
        }
        for block in analysis.blocks {
            switch block.kind {
            case .code, .credential, .math, .diagram, .html:
                ranges.append(block.range)
            default:
                break
            }
        }
        for link in analysis.links {
            ranges.append(link.range)
        }
        // 行内反引号与行内公式、尖括号网址
        let preMerged = merge(ranges)
        var i = 0
        while i < units.count {
            if let hit = preMerged.first(where: { i >= $0.lowerBound && i < $0.upperBound }) {
                i = hit.upperBound
                continue
            }
            let u = units[i]
            if u == 0x5C { i += 2; continue }
            if u == 0x60 {
                var ticks = 1
                while i + ticks < units.count && units[i + ticks] == 0x60 { ticks += 1 }
                var close = i + ticks
                var found: Int?
                while close < units.count && units[close] != 0x0A && units[close] != 0x0D {
                    if units[close] == 0x60 {
                        var run = 1
                        while close + run < units.count && units[close + run] == 0x60 { run += 1 }
                        if run == ticks { found = close + run; break }
                        close += run
                    } else {
                        close += 1
                    }
                }
                if let end = found { ranges.append(i..<end); i = end; continue }
                i += ticks
                continue
            }
            if u == 0x24 {
                let double = (i + 1 < units.count && units[i + 1] == 0x24)
                let step = double ? 2 : 1
                var close = i + step
                var found: Int?
                while close < units.count && (double || (units[close] != 0x0A && units[close] != 0x0D)) {
                    if units[close] == 0x5C { close += 2; continue }
                    if units[close] == 0x24 {
                        if double {
                            if close + 1 < units.count && units[close + 1] == 0x24 { found = close + 2; break }
                        } else {
                            found = close + 1; break
                        }
                    }
                    close += 1
                }
                if let end = found { ranges.append(i..<end); i = end; continue }
            }
            if u == 0x3C {
                var close = i + 1
                while close < units.count && units[close] != 0x0A && units[close] != 0x0D && units[close] != 0x3E { close += 1 }
                if close < units.count && units[close] == 0x3E {
                    let inner = String(decoding: units[(i + 1)..<close], as: UTF16.self)
                    if inner.contains("://") || inner.hasPrefix("mailto:") {
                        ranges.append(i..<(close + 1))
                        i = close + 1
                        continue
                    }
                }
            }
            i += 1
        }
        return merge(ranges)
    }

    private static func merge(_ ranges: [Range<Int>]) -> [Range<Int>] {
        let sorted = ranges.filter { !$0.isEmpty }.sorted { $0.lowerBound < $1.lowerBound }
        var out: [Range<Int>] = []
        for r in sorted {
            if let last = out.last, r.lowerBound <= last.upperBound {
                out[out.count - 1] = last.lowerBound..<max(last.upperBound, r.upperBound)
            } else {
                out.append(r)
            }
        }
        return out
    }

    private static func scalarAt(_ units: [UInt16], at index: Int) -> Unicode.Scalar? {
        guard index >= 0 && index < units.count else { return nil }
        let u0 = units[index]
        if (0xD800...0xDBFF).contains(u0), index + 1 < units.count, (0xDC00...0xDFFF).contains(units[index + 1]) {
            let hi = UInt32(u0 - 0xD800) << 10
            let lo = UInt32(units[index + 1] - 0xDC00)
            return Unicode.Scalar(0x10000 + hi + lo)
        }
        return Unicode.Scalar(u0)
    }

    private static func scalarBefore(_ units: [UInt16], at index: Int) -> Unicode.Scalar? {
        guard index > 0 else { return nil }
        if index >= 2, (0xDC00...0xDFFF).contains(units[index - 1]), (0xD800...0xDBFF).contains(units[index - 2]) {
            let hi = UInt32(units[index - 2] - 0xD800) << 10
            let lo = UInt32(units[index - 1] - 0xDC00)
            return Unicode.Scalar(0x10000 + hi + lo)
        }
        return Unicode.Scalar(units[index - 1])
    }
}
