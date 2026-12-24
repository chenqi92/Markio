/// 在文字里走：一个字、一个词、一行、一列。
extension Units {
    // MARK: 一行

    /// 这个位置所在的一行从哪里开始。
    func lineStart(_ at: Int) -> Int {
        var at = at
        while at > 0, !isLineStart(at) { at -= 1 }
        return at
    }

    /// 这一行到哪里为止，不含换行符。
    func lineEnd(_ at: Int) -> Int {
        var at = at
        while at < count, !isNewline(base[at]) { at += 1 }
        return at
    }

    /// `end` 是这一行的末尾，下一行从哪里开始。最后一行是空的。
    func lineAfter(_ end: Int) -> Int? { end < count ? end + (base[end] == 13 && self[end + 1] == 10 ? 2 : 1) : nil }

    /// 一对 `\r\n` 中间不算。
    func isLineStart(_ at: Int) -> Bool { at == 0 || base[at - 1] == 10 || base[at - 1] == 13 && self[at] != 10 }

    // MARK: 一个字

    /// 绝大多数的字都是一个位置一个，不用去问系统：半角的、希腊和俄文字母、汉字、假名、拼好的韩文、全角的。
    private static func isSimple(_ unit: UInt16) -> Bool {
        switch unit {
        case 13: false
        case ..<0x300, 0x370..<0x483, 0x48A..<0x530, 0x3000..<0x302A, 0x3030..<0x3099, 0x309B..<0x3100, 0x4E00..<0xA000, 0xAC00..<0xD7A4, 0xFF01..<0xFF61: true
        default: false
        }
    }

    /// 看上去是一个字的，再长也不会超过这么多。
    private static let longest = 64

    /// 从 `at` 开始的一个字到哪里为止：带附标的、拼出来的表情、`\r\n` 都算一个。
    func after(_ at: Int) -> Int {
        guard at < count else { return count }
        if Self.isSimple(base[at]), at + 1 == count || Self.isSimple(base[at + 1]) { return at + 1 }
        return at + max(1, string(at, min(at + Self.longest, count)).first?.utf16.count ?? 1)
    }

    /// 到 `at` 为止的一个字从哪里开始。
    func before(_ at: Int) -> Int {
        guard at > 1 else { return 0 }
        if Self.isSimple(base[at - 1]), Self.isSimple(base[at - 2]) { return at - 1 }
        // 退到一个肯定是字的开头的地方，再往回数。
        var from = at - 1
        while from > 0, at - from < Self.longest, !(Self.isSimple(base[from]) && Self.isSimple(base[from - 1])) { from -= 1 }
        if from > 0, base[from] & 0xFC00 == 0xDC00 { from -= 1 }
        while true {
            let next = after(from)
            if next >= at { return from }
            from = next
        }
    }

    /// 落在一个字中间的，退到这个字的前面。
    func floor(_ at: Int) -> Int { at <= 0 || at >= count ? at : before(at + 1) }

    // MARK: 一个词

    /// 连着的同一类算一个词。汉字之间不分词：那要词典，几端的词典不一样。
    enum Sort { case blank, newline, word, han, sign }

    func sort(at: Int) -> Sort {
        let scalar = scalar(at: at).0
        if isNewline(base[at]) { return .newline }
        return scalar.isWhite ? .blank : scalar.isWordy ? .word : scalar.isHanOrKana ? .han : .sign
    }

    private func sort(before at: Int) -> Sort { sort(at: at - scalar(before: at).width) }

    /// 往后到词尾。先过空格；在行尾就只过换行。
    func wordAfter(_ at: Int) -> Int {
        guard at < count else { return count }
        if sort(at: at) == .newline { return after(at) }
        var at = at
        while at < count, sort(at: at) == .blank { at += 1 }
        guard at < count, sort(at: at) != .newline else { return at }
        return runEnd(at)
    }

    /// 往前到词头。先过空格；在行首就只过换行。
    func wordBefore(_ at: Int) -> Int {
        guard at > 0 else { return 0 }
        if sort(before: at) == .newline { return before(at) }
        var at = at
        while at > 0, sort(before: at) == .blank { at -= 1 }
        guard at > 0, sort(before: at) != .newline else { return at }
        return runStart(at)
    }

    private func runEnd(_ at: Int) -> Int {
        let sort = sort(at: at)
        var at = at
        while at < count, self.sort(at: at) == sort { at += scalar(at: at).width }
        return at
    }

    private func runStart(_ at: Int) -> Int {
        let sort = sort(before: at)
        var at = at
        while at > 0, self.sort(before: at) == sort { at -= scalar(before: at).width }
        return at
    }

    /// 光标挨着的词，两边都是的取后面那个。
    func word(at: Int) -> Range<Int>? {
        func isWord(_ sort: Sort) -> Bool { sort == .word || sort == .han }
        if at < count, isWord(sort(at: at)) {
            let isInside = at > 0 && sort(before: at) == sort(at: at)
            return (isInside ? runStart(at) : at)..<runEnd(at)
        }
        return at > 0 && isWord(sort(before: at)) ? runStart(at)..<at : nil
    }

    // MARK: 一列

    /// 制表符到下一个 4 的倍数。
    static let tab = 4

    /// 从 `start` 到 `at` 占几列：汉字、表情两列，别的一列。`start` 是行首。
    func column(of at: Int, from start: Int) -> Int {
        var (column, place) = (0, start)
        while place < at {
            let next = after(place)
            column += width(place, next, column)
            place = next
        }
        return column
    }

    /// 这一行里第 `column` 列在哪里。落在一个字中间的，靠哪头近在哪头，一样近算前面。不够长就是行尾。
    func place(column: Int, from start: Int, to end: Int) -> Int {
        var (now, place) = (0, start)
        while place < end, now < column {
            let next = after(place), width = width(place, next, now)
            if now + width > column { return column - now <= now + width - column ? place : next }
            (now, place) = (now + width, next)
        }
        return place
    }

    /// 从 `from` 到 `to` 的一个字占几列，`column` 是它前面有几列。
    private func width(_ from: Int, _ to: Int, _ column: Int) -> Int {
        let unit = base[from]
        if unit == 9 { return Self.tab - column % Self.tab }
        if unit < 0x300 { return to == from + 1 || unit == 13 ? 1 : isPicture(from, to) ? 2 : 1 }
        var at = from, isHidden = true
        while at < to {
            let (scalar, width) = scalar(at: at)
            if scalar.isDouble { return 2 }
            if !scalar.isHidden { isHidden = false }
            at += width
        }
        return isPicture(from, to) ? 2 : isHidden ? 0 : 1
    }

    /// 后面跟着 U+FE0F 的画成表情。
    private func isPicture(_ from: Int, _ to: Int) -> Bool { (from..<to).contains { base[$0] == 0xFE0F } }
}

extension Unicode.Scalar {
    /// 占两列的字：Unicode 的东亚宽度是 W 和 F 的，和国旗的两半。
    var isDouble: Bool {
        guard value >= 0x1100 else { return false }
        return switch value {
        case 0x1100...0x115F, 0x231A...0x231B, 0x2329...0x232A, 0x23E9...0x23EC, 0x23F0, 0x23F3, 0x25FD...0x25FE, 0x2614...0x2615,
            0x2630...0x2637, 0x2648...0x2653, 0x267F, 0x268A...0x268F, 0x2693, 0x26A1, 0x26AA...0x26AB, 0x26BD...0x26BE, 0x26C4...0x26C5, 0x26CE,
            0x26D4, 0x26EA, 0x26F2...0x26F3, 0x26F5, 0x26FA, 0x26FD, 0x2705, 0x270A...0x270B, 0x2728, 0x274C, 0x274E, 0x2753...0x2755, 0x2757,
            0x2795...0x2797, 0x27B0, 0x27BF, 0x2B1B...0x2B1C, 0x2B50, 0x2B55, 0x2E80...0x303E, 0x3041...0x3247, 0x3250...0xA4C6, 0xA960...0xA97C,
            0xAC00...0xD7A3, 0xF900...0xFAFF, 0xFE10...0xFE19, 0xFE30...0xFE6B, 0xFF01...0xFF60, 0xFFE0...0xFFE6: true
        case 0x16FE0...0x18DF2, 0x1AFF0...0x1B2FB, 0x1D300...0x1D376, 0x1F004, 0x1F0CF, 0x1F18E, 0x1F191...0x1F19A, 0x1F1E6...0x1F265,
            0x1F300...0x1F64F, 0x1F680...0x1F6FC, 0x1F7E0...0x1F7F0, 0x1F90C...0x1F9FF, 0x1FA70...0x1FAF8, 0x20000...0x3FFFD: true
        default: false
        }
    }

    /// 看不见、不占地方的。
    var isHidden: Bool { isMark || value >= 0x200B && properties.generalCategory == .format }
}
