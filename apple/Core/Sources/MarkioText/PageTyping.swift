import Foundation

/// 排版视图里打字的帮手：括号和引号配对、选中包裹、跳过收尾、退格成对删除、美元符号公式与可选弯引号。
/// 规则和用例在 `dialect/typing.json`。
public enum PageTyping {
    public struct Outcome: Equatable, Sendable {
        public var text: String
        public var selection: Range<Int>
        public var editRange: Range<Int>?
        public var replacement: String?

        public init(text: String, selection: Range<Int>, editRange: Range<Int>? = nil, replacement: String? = nil) {
            (self.text, self.selection, self.editRange, self.replacement) = (text, selection, editRange, replacement)
        }
    }

    private static let bracketPairs: [(open: String, close: String)] = [
        ("(", ")"), ("[", "]"), ("{", "}"),
        ("（", "）"), ("《", "》"), ("「", "」"), ("『", "』"), ("【", "】"), ("〈", "〉"),
        ("“", "”"), ("‘", "’"),
    ]

    private static let alwaysTriggers: Set<String> = {
        var s = Set<String>(["\"", "$"])
        for pair in bracketPairs {
            s.insert(pair.open)
            s.insert(pair.close)
        }
        return s
    }()

    private static let deletePairs: Set<String> = [
        "()", "[]", "{}", "（）", "《》", "「」", "『』", "【】", "〈〉",
        "\"\"", "''", "“”", "‘’", "``", "$$",
    ]

    private static let symmetricWrappers: Set<String> = ["*", "_", "~", "`", "=", "$"]

    /// 常数时间判断这次按键是否需要配对/包裹处理；普通字直接放行，绝不扫整篇文档。
    public static func mayHandleTyping(_ input: String, hasSelection: Bool, smartQuotes: Bool) -> Bool {
        guard input.count == 1 else { return false }
        if alwaysTriggers.contains(input) { return true }
        if input == "'" { return smartQuotes || hasSelection }
        if hasSelection && symmetricWrappers.contains(input) { return true }
        return false
    }

    /// 常数时间判断光标两侧是否恰好是一对可成对删掉的空括号/引号。
    public static func mayHandleBackspace(in text: String, at caret: Int) -> Bool {
        let ns = text as NSString
        guard caret > 0, caret < ns.length else { return false }
        let u0 = ns.character(at: caret - 1)
        let u1 = ns.character(at: caret)
        guard !(0xD800...0xDFFF).contains(u0), !(0xD800...0xDFFF).contains(u1) else { return false }
        let pair = String(decoding: [u0, u1], as: UTF16.self)
        return deletePairs.contains(pair)
    }

    /// 打进一个字符 `input`（单个字）。不用帮忙时返回 `nil`，由编辑器照常规输入。
    public static func type(_ input: String, in text: String, selection: Range<Int>, smartQuotes: Bool = false) -> Outcome? {
        guard mayHandleTyping(input, hasSelection: !selection.isEmpty, smartQuotes: smartQuotes) else { return nil }
        let units = Array(text.utf16)
        guard selection.lowerBound >= 0, selection.upperBound <= units.count else { return nil }

        let zone = contextZone(at: selection.lowerBound, in: text, units: units)
        if zone == .forbidden { return nil }
        if isEscapedByBackslash(units, at: selection.lowerBound) { return nil }

        if !selection.isEmpty {
            if zone == .math {
                guard let close = bracketClose(for: input, asciiOrCjkOnly: true) else { return nil }
                return wrapSelection(units, selection: selection, open: input, close: close)
            }
            let selectedText = String(decoding: units[selection], as: UTF16.self)
            if selectedText.contains("\n") || selectedText.contains("\r") { return nil }
            if smartQuotes && input == "\"" {
                return wrapSelection(units, selection: selection, open: "“", close: "”")
            }
            if smartQuotes && input == "'" {
                return wrapSelection(units, selection: selection, open: "‘", close: "’")
            }
            if let close = bracketClose(for: input, asciiOrCjkOnly: false) {
                return wrapSelection(units, selection: selection, open: input, close: close)
            }
            if input == "\"" || input == "'" || symmetricWrappers.contains(input) {
                return wrapSelection(units, selection: selection, open: input, close: input)
            }
            return nil
        }

        let caret = selection.lowerBound
        let before = charBefore(units, at: caret)
        let after = charAfter(units, at: caret)

        // `$‸$` 里接着打 `$` 升级成 `$$‸$$`（优先于普通行内公式判断）。
        if input == "$", before == "$", after == "$" {
            let beforePrev = caret >= 2 ? charBefore(units, at: caret - 1) : nil
            if beforePrev != "$" {
                return replace(units, range: caret..<caret, with: "$$", cursorOffsetInInserted: 1)
            }
        }

        if zone == .math {
            if let close = bracketClose(for: input, asciiOrCjkOnly: true), (after == "$" || canPairBefore(after)) {
                return replace(units, range: caret..<caret, with: input + close, cursorOffsetInInserted: input.utf16.count)
            }
            if isBracketCloser(input), after == input {
                return Outcome(text: text, selection: (caret + input.utf16.count)..<(caret + input.utf16.count))
            }
            return nil
        }

        // 弯引号模式
        if smartQuotes && input == "\"" {
            if after == "”" {
                return Outcome(text: text, selection: (caret + 1)..<(caret + 1))
            }
            if canPairBefore(after) {
                return replace(units, range: caret..<caret, with: "“”", cursorOffsetInInserted: 1)
            }
            let mark = (before == nil || isWhitespaceOrOpener(before!)) ? "“" : "”"
            return replace(units, range: caret..<caret, with: mark, cursorOffsetInInserted: 1)
        }
        if smartQuotes && input == "'" {
            if after == "’" {
                return Outcome(text: text, selection: (caret + 1)..<(caret + 1))
            }
            if let before, isWordScalar(before) {
                return replace(units, range: caret..<caret, with: "’", cursorOffsetInInserted: 1)
            }
            if canPairBefore(after) {
                return replace(units, range: caret..<caret, with: "‘’", cursorOffsetInInserted: 1)
            }
            return replace(units, range: caret..<caret, with: "’", cursorOffsetInInserted: 1)
        }

        // 收尾括号：后面正好是它就跳过去
        if isBracketCloser(input) {
            if after == input {
                return Outcome(text: text, selection: (caret + input.utf16.count)..<(caret + input.utf16.count))
            }
            return nil
        }

        // 开头括号
        if let close = bracketClose(for: input, asciiOrCjkOnly: false) {
            guard canPairBefore(after) else { return nil }
            return replace(units, range: caret..<caret, with: input + close, cursorOffsetInInserted: input.utf16.count)
        }

        // 美元符号：前面是空白、行首或左括号才配
        if input == "$" {
            if after == "$" {
                return Outcome(text: text, selection: (caret + 1)..<(caret + 1))
            }
            let allowedBefore = before == nil || isWhitespaceOrOpener(before!)
            guard allowedBefore, canPairBefore(after) else { return nil }
            return replace(units, range: caret..<caret, with: "$$", cursorOffsetInInserted: 1)
        }

        // 直双引号
        if input == "\"" {
            if after == "\"" {
                return Outcome(text: text, selection: (caret + 1)..<(caret + 1))
            }
            let allowedBefore = before == nil || (!isAsciiAlphaNum(before!) && before != "\"")
            guard allowedBefore, canPairBefore(after) else { return nil }
            return replace(units, range: caret..<caret, with: "\"\"", cursorOffsetInInserted: 1)
        }

        // 英文直单引号：当撇号时不配对
        if input == "'" {
            return nil
        }

        return nil
    }

    /// 退格：光标夹在一对空的括号/引号中间时一起删掉；否则返回 `nil`。
    public static func backspace(in text: String, selection: Range<Int>) -> Outcome? {
        guard selection.isEmpty, mayHandleBackspace(in: text, at: selection.lowerBound) else { return nil }
        let units = Array(text.utf16)
        let caret = selection.lowerBound
        guard caret > 0, caret < units.count else { return nil }
        let zone = contextZone(at: caret, in: text, units: units)
        if zone == .forbidden { return nil }
        guard let before = charBefore(units, at: caret),
              let after = charAfter(units, at: caret),
              !isEscapedByBackslash(units, at: caret - before.utf16.count)
        else { return nil }
        let pair = before + after
        guard deletePairs.contains(pair) else { return nil }
        let start = caret - before.utf16.count
        let end = caret + after.utf16.count
        return replace(units, range: start..<end, with: "", cursorOffsetInInserted: 0)
    }

    // MARK: 辅助

    private enum Zone { case prose, math, forbidden }

    private static func contextZone(at offset: Int, in text: String, units: [UInt16]) -> Zone {
        let analysis = analyze(text)
        if let front = analysis.front, offset >= front.range.lowerBound && offset <= front.range.upperBound {
            return .forbidden
        }
        for block in analysis.blocks {
            if offset >= block.range.lowerBound && offset <= block.range.upperBound {
                switch block.kind {
                case .code, .credential, .diagram, .html:
                    return .forbidden
                case .math:
                    return .math
                default:
                    break
                }
            }
        }
        for link in analysis.links {
            if link.kind == .auto && offset > link.range.lowerBound && offset < link.range.upperBound {
                return .forbidden
            }
            if !link.targetRange.isEmpty && offset >= link.targetRange.lowerBound && offset <= link.targetRange.upperBound {
                return .forbidden
            }
        }
        // 扫描当前行的行内反引号、`$<...>` 尖括号网址、以及行内 `$...$` 公式
        let (lineStart, lineEnd) = lineBounds(units, around: offset)
        var i = lineStart
        while i < lineEnd {
            let u = units[i]
            if u == 0x5C { // '\'
                i += 2
                continue
            }
            if u == 0x60 { // '`'
                var ticks = 1
                while i + ticks < lineEnd && units[i + ticks] == 0x60 { ticks += 1 }
                var close = i + ticks
                var foundClose: Int?
                while close < lineEnd {
                    if units[close] == 0x60 {
                        var run = 1
                        while close + run < lineEnd && units[close + run] == 0x60 { run += 1 }
                        if run == ticks {
                            foundClose = close + run
                            break
                        }
                        close += run
                    } else {
                        close += 1
                    }
                }
                if let end = foundClose {
                    if offset > i && offset < end { return .forbidden }
                    i = end
                    continue
                }
                i += ticks
                continue
            }
            if u == 0x3C { // '<' autolink
                if let gt = (i + 1..<lineEnd).first(where: { units[$0] == 0x3E }) {
                    let inside = String(decoding: units[(i + 1)..<gt], as: UTF16.self)
                    if inside.contains("://") || inside.hasPrefix("mailto:") {
                        if offset > i && offset <= gt { return .forbidden }
                        i = gt + 1
                        continue
                    }
                }
            }
            if u == 0x24 { // '$'
                let double = (i + 1 < lineEnd && units[i + 1] == 0x24)
                let step = double ? 2 : 1
                var close = i + step
                var foundEnd: Int?
                while close < lineEnd {
                    if units[close] == 0x5C {
                        close += 2
                        continue
                    }
                    if units[close] == 0x24 {
                        if double {
                            if close + 1 < lineEnd && units[close + 1] == 0x24 {
                                foundEnd = close + 2
                                break
                            }
                        } else {
                            foundEnd = close + 1
                            break
                        }
                    }
                    close += 1
                }
                if let end = foundEnd {
                    if offset >= i + step && offset <= end - step && (end - step > i + step) {
                        return .math
                    }
                    i = end
                    continue
                }
            }
            i += 1
        }
        return .prose
    }

    private static func lineBounds(_ units: [UInt16], around offset: Int) -> (Int, Int) {
        var start = offset
        while start > 0 && units[start - 1] != 0x0A && units[start - 1] != 0x0D { start -= 1 }
        var end = offset
        while end < units.count && units[end] != 0x0A && units[end] != 0x0D { end += 1 }
        return (start, end)
    }

    private static func isEscapedByBackslash(_ units: [UInt16], at offset: Int) -> Bool {
        var count = 0
        var i = offset - 1
        while i >= 0 && units[i] == 0x5C {
            count += 1
            i -= 1
        }
        return (count & 1) == 1
    }

    private static func bracketClose(for open: String, asciiOrCjkOnly: Bool) -> String? {
        for pair in bracketPairs where pair.open == open {
            if asciiOrCjkOnly && (open == "“" || open == "‘") { return nil }
            return pair.close
        }
        return nil
    }

    private static func isBracketCloser(_ ch: String) -> Bool {
        bracketPairs.contains { $0.close == ch }
    }

    private static func canPairBefore(_ after: String?) -> Bool {
        guard let after, let scalar = after.unicodeScalars.first else { return true }
        if CharacterSet.whitespacesAndNewlines.contains(scalar) { return true }
        if isBracketCloser(after) || after == "\"" || after == "'" { return true }
        if ",;.:!?，。；：！？、".unicodeScalars.contains(scalar) { return true }
        return false
    }

    private static func isWhitespaceOrOpener(_ ch: String) -> Bool {
        guard let scalar = ch.unicodeScalars.first else { return true }
        if CharacterSet.whitespacesAndNewlines.contains(scalar) { return true }
        return bracketPairs.contains { $0.open == ch }
    }

    private static func isAsciiAlphaNum(_ ch: String) -> Bool {
        guard let s = ch.unicodeScalars.first, s.isASCII else { return false }
        return (s.value >= 0x30 && s.value <= 0x39) || (s.value >= 0x41 && s.value <= 0x5A) || (s.value >= 0x61 && s.value <= 0x7A)
    }

    private static func isWordScalar(_ ch: String) -> Bool {
        guard let s = ch.unicodeScalars.first else { return false }
        return CharacterSet.alphanumerics.contains(s) || s == "_"
    }

    private static func charBefore(_ units: [UInt16], at offset: Int) -> String? {
        guard offset > 0 else { return nil }
        if offset >= 2, (0xDC00...0xDFFF).contains(units[offset - 1]), (0xD800...0xDBFF).contains(units[offset - 2]) {
            return String(decoding: units[(offset - 2)..<offset], as: UTF16.self)
        }
        return String(decoding: units[(offset - 1)..<offset], as: UTF16.self)
    }

    private static func charAfter(_ units: [UInt16], at offset: Int) -> String? {
        guard offset < units.count else { return nil }
        if offset + 1 < units.count, (0xD800...0xDBFF).contains(units[offset]), (0xDC00...0xDFFF).contains(units[offset + 1]) {
            return String(decoding: units[offset..<(offset + 2)], as: UTF16.self)
        }
        return String(decoding: units[offset..<(offset + 1)], as: UTF16.self)
    }

    private static func wrapSelection(_ units: [UInt16], selection: Range<Int>, open: String, close: String) -> Outcome {
        var out: [UInt16] = []
        out.reserveCapacity(units.count + open.utf16.count + close.utf16.count)
        out += units[0..<selection.lowerBound]
        out += open.utf16
        let selStart = out.count
        out += units[selection]
        let selEnd = out.count
        out += close.utf16
        out += units[selection.upperBound...]
        let inner = String(decoding: units[selection], as: UTF16.self)
        return Outcome(text: String(decoding: out, as: UTF16.self), selection: selStart..<selEnd, editRange: selection, replacement: open + inner + close)
    }

    private static func replace(_ units: [UInt16], range: Range<Int>, with inserted: String, cursorOffsetInInserted: Int) -> Outcome {
        var out: [UInt16] = []
        out.reserveCapacity(units.count - range.count + inserted.utf16.count)
        out += units[0..<range.lowerBound]
        out += inserted.utf16
        out += units[range.upperBound...]
        let caret = range.lowerBound + cursorOffsetInInserted
        return Outcome(text: String(decoding: out, as: UTF16.self), selection: caret..<caret, editRange: range, replacement: inserted)
    }
}
