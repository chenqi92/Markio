import Foundation

/// 显式“中英文之间加空格”动作：只在用户触发该动作时改，不在存盘时偷偷改。
/// 规则和用例在 `dialect/spacing.json`。
public enum CjkSpacing {
    /// 对全文或选中范围执行中英文加空格。无需改动时返回 `nil`。
    public static func format(_ text: String, in range: Range<Int>? = nil) -> String? {
        let units = Array(text.utf16)
        let target = range ?? (0..<units.count)
        guard target.lowerBound >= 0, target.upperBound <= units.count, !target.isEmpty else { return nil }

        let analysis = analyze(text)
        var locked: [Range<Int>] = []
        var codeSpans: [Range<Int>] = []

        if let front = analysis.front {
            locked.append(0..<min(units.count, front.range.upperBound + 1))
        }
        for block in analysis.blocks {
            switch block.kind {
            case .code, .credential, .math, .diagram, .html:
                locked.append(block.range)
            default:
                break
            }
        }
        for tag in analysis.tags {
            locked.append(tag.range)
        }
        for link in analysis.links {
            switch link.kind {
            case .wiki, .embed:
                // `[[目标]]` 整段不动；`[[目标|说明]]` 只留 `|` 后面的说明可以加空格。
                if let barOffset = findWikiPipe(units, in: link.range) {
                    locked.append(link.range.lowerBound..<(barOffset + 1))
                    let closeStart = max(barOffset + 1, link.range.upperBound - 2)
                    locked.append(closeStart..<link.range.upperBound)
                } else {
                    locked.append(link.range)
                }
            case .markdown, .image:
                // `[文字](地址)` 的文字可排，`(...` 地址部分不动。
                if let closeBracket = findMarkdownCloseBracket(units, in: link.range) {
                    locked.append(closeBracket..<link.range.upperBound)
                } else {
                    locked.append(link.range)
                }
            case .auto:
                locked.append(link.range)
            }
        }

        // 扫描行内代码 `...` 和行内公式 `$...$` / `$$...$$`
        scanInlineCodeAndMath(units, existingLocked: locked, codeSpans: &codeSpans, mathSpans: &locked)
        let allLocked = mergeRanges(locked + codeSpans)

        func isLocked(_ index: Int) -> Bool {
            var (lo, hi) = (0, allLocked.count)
            while lo < hi {
                let mid = (lo + hi) / 2
                if allLocked[mid].upperBound <= index { lo = mid + 1 }
                else if allLocked[mid].lowerBound > index { hi = mid }
                else { return true }
            }
            return false
        }

        var insertions = Set<Int>()

        // 1. 行内代码反引号两侧与汉字相邻时加空格：`运行`ls`看看` -> `运行 `ls` 看看`
        for span in codeSpans {
            if span.lowerBound >= target.lowerBound && span.lowerBound <= target.upperBound,
               let prev = scalarBefore(units, at: span.lowerBound), isCjkIdeograph(prev) {
                insertions.insert(span.lowerBound)
            }
            if span.upperBound >= target.lowerBound && span.upperBound <= target.upperBound,
               let next = scalarAt(units, at: span.upperBound), isCjkIdeograph(next.scalar) {
                insertions.insert(span.upperBound)
            }
        }

        // 2. 普通文本里（可跨过加粗/斜体等行内星号记号）的汉字与西文/数字边界
        var i = target.lowerBound
        while i < target.upperBound {
            if isLocked(i) {
                i += 1
                continue
            }
            guard let (leftScalar, leftLen) = scalarAt(units, at: i) else {
                i += 1
                continue
            }
            let afterLeft = i + leftLen
            if afterLeft >= target.upperBound { break }

            // 允许中间夹着行内强调符号 `*` / `_` / `~` / `=`：
            // - 左边是汉字、后面是开头标记+西文：空格加在标记前面（`用**Go` -> `用 **Go`）
            // - 左边是西文、后面是收尾标记+汉字：空格加在标记后面（`Go**写` -> `Go** 写`）
            var markEnd = afterLeft
            while markEnd < target.upperBound && !isLocked(markEnd) && isEmphasisMark(units[markEnd]) {
                markEnd += 1
            }

            if markEnd < target.upperBound, !isLocked(markEnd), let (rightScalar, _) = scalarAt(units, at: markEnd) {
                let hasMarks = markEnd > afterLeft
                if isCjkIdeograph(leftScalar) && isLatinOrDigitStart(rightScalar) {
                    insertions.insert(afterLeft)
                } else if isLatinOrDigitEnd(leftScalar, units: units, index: i) && isCjkIdeograph(rightScalar) {
                    insertions.insert(hasMarks ? markEnd : afterLeft)
                }
            }
            i = afterLeft
        }

        let sortedInsertions = insertions.filter { pos in
            pos > 0 && pos < units.count && units[pos - 1] != 0x20 && units[pos] != 0x20
        }.sorted()
        guard !sortedInsertions.isEmpty else { return nil }

        var out: [UInt16] = []
        out.reserveCapacity(units.count + sortedInsertions.count)
        var cursor = 0
        for pos in sortedInsertions {
            out += units[cursor..<pos]
            out.append(0x20)
            cursor = pos
        }
        out += units[cursor...]
        return String(decoding: out, as: UTF16.self)
    }

    // MARK: 辅助

    private static func isEmphasisMark(_ u: UInt16) -> Bool {
        u == 0x2A || u == 0x5F || u == 0x7E || u == 0x3D // * _ ~ =
    }

    private static func isCjkIdeograph(_ s: Unicode.Scalar) -> Bool {
        let v = s.value
        return (0x3400...0x4DBF).contains(v)
            || (0x4E00...0x9FFF).contains(v)
            || (0xF900...0xFAFF).contains(v)
            || (0x20000...0x2FA1F).contains(v)
            || (0x3040...0x309F).contains(v)
            || (0x30A0...0x30FF).contains(v)
    }

    private static func isAsciiAlphaNum(_ s: Unicode.Scalar) -> Bool {
        let v = s.value
        return (0x30...0x39).contains(v) || (0x41...0x5A).contains(v) || (0x61...0x7A).contains(v)
    }

    private static func isLatinOrDigitStart(_ s: Unicode.Scalar) -> Bool {
        isAsciiAlphaNum(s)
    }

    private static func isLatinOrDigitEnd(_ s: Unicode.Scalar, units: [UInt16], index: Int) -> Bool {
        if isAsciiAlphaNum(s) { return true }
        // 数字后面的 `%`、`℃`、`°` 跟后面的汉字也要隔开：`涨了 5% 左右，85℃ 水`
        if s == "%" || s == "℃" || s == "°" {
            if let prev = scalarBefore(units, at: index), (0x30...0x39).contains(prev.value) {
                return true
            }
        }
        return false
    }

    private static func findWikiPipe(_ units: [UInt16], in range: Range<Int>) -> Int? {
        var i = range.lowerBound
        while i < range.upperBound {
            if units[i] == 0x5C { i += 2; continue }
            if units[i] == 0x7C { return i }
            i += 1
        }
        return nil
    }

    private static func findMarkdownCloseBracket(_ units: [UInt16], in range: Range<Int>) -> Int? {
        var depth = 0
        var i = range.lowerBound
        if i < range.upperBound && units[i] == 0x21 { i += 1 } // '!'
        while i < range.upperBound {
            let u = units[i]
            if u == 0x5C { i += 2; continue }
            if u == 0x5B { depth += 1 }
            else if u == 0x5D {
                depth -= 1
                if depth == 0 { return i }
            }
            i += 1
        }
        return nil
    }

    private static func scanInlineCodeAndMath(
        _ units: [UInt16], existingLocked: [Range<Int>], codeSpans: inout [Range<Int>], mathSpans: inout [Range<Int>]
    ) {
        let locked = mergeRanges(existingLocked)
        func inLocked(_ pos: Int) -> Range<Int>? {
            locked.first { pos >= $0.lowerBound && pos < $0.upperBound }
        }
        var i = 0
        while i < units.count {
            if let skip = inLocked(i) {
                i = skip.upperBound
                continue
            }
            let u = units[i]
            if u == 0x5C {
                i += 2
                continue
            }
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
                if let end = found {
                    codeSpans.append(i..<end)
                    i = end
                    continue
                }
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
                            found = close + 1
                            break
                        }
                    }
                    close += 1
                }
                if let end = found {
                    mathSpans.append(i..<end)
                    i = end
                    continue
                }
            }
            i += 1
        }
    }

    private static func mergeRanges(_ ranges: [Range<Int>]) -> [Range<Int>] {
        let sorted = ranges.filter { !$0.isEmpty }.sorted { $0.lowerBound < $1.lowerBound }
        var merged: [Range<Int>] = []
        for r in sorted {
            if let last = merged.last, r.lowerBound <= last.upperBound {
                merged[merged.count - 1] = last.lowerBound..<max(last.upperBound, r.upperBound)
            } else {
                merged.append(r)
            }
        }
        return merged
    }

    private static func scalarAt(_ units: [UInt16], at index: Int) -> (scalar: Unicode.Scalar, length: Int)? {
        guard index >= 0 && index < units.count else { return nil }
        let u0 = units[index]
        if (0xD800...0xDBFF).contains(u0), index + 1 < units.count, (0xDC00...0xDFFF).contains(units[index + 1]) {
            let hi = UInt32(u0 - 0xD800) << 10
            let lo = UInt32(units[index + 1] - 0xDC00)
            return Unicode.Scalar(0x10000 + hi + lo).map { ($0, 2) }
        }
        return Unicode.Scalar(u0).map { ($0, 1) }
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
