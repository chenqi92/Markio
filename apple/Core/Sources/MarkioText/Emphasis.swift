import Foundation

/// 强调、删除线、高亮的配对，算法和 CommonMark 的一样，挨着中日韩文字时放宽。
extension InlineParser {
    /// 一串同样的记号。配成对的从中间往外用掉，剩下 `lo` 到 `hi` 是文字。
    struct Sign {
        var unit: UInt16
        var lo: Int
        var hi: Int
        /// 原来有多长。
        var length: Int
        var canOpen: Bool
        var canClose: Bool
        var before: Int
        var after = -1
    }

    mutating func sign(_ unit: UInt16) {
        let start = at, length = text.run(of: unit, at: at)
        at += length
        // `~` 最多两个，`==` 正好两个。
        if unit == u("~"), length > 2 { return }
        if unit == u("="), length != 2 { return }
        let (before, twoBefore) = scalars(before: start)
        let after = scalar(after: at)
        var (canOpen, canClose) = Self.flanks(before, twoBefore, after)
        switch unit {
        case u("_"):
            let isSign = Self.isSelector(before) ? twoBefore.isSign : before.isSign
            (canOpen, canClose) = (canOpen && (!canClose || isSign), canClose && (!canOpen || after.isSign))
        case u("~") where length == 1:
            // “3~5 天，8~10 天”是范围，不是删除线。
            if start > 0, text.scalar(before: start).0.isAlphabetOrNumber { canOpen = false }
        case u("="):
            // “x==1 且 y==2”是比较，不是高亮。
            if start > 0, isAlphanumeric(text.base[start - 1]), isAlphanumeric(text[at]) { canOpen = false }
        default: break
        }
        guard canOpen || canClose else { return }
        signs.append(
            Sign(unit: unit, lo: start, hi: at, length: length, canOpen: canOpen, canClose: canClose, before: lastSign))
        if lastSign >= 0 { signs[lastSign].after = signs.count - 1 }
        lastSign = signs.count - 1
    }

    /// 记号前面的两个字。中间隔着的 `~`、`=` 不算。
    private func scalars(before at: Int) -> (Unicode.Scalar, Unicode.Scalar) {
        func one(_ at: inout Int) -> Unicode.Scalar {
            let floor = max(0, at - 64)
            while at > floor, text.base[at - 1] == u("~") || text.base[at - 1] == u("=") { at -= 1 }
            guard at > floor else { return "\n" }
            let (scalar, width) = text.scalar(before: at)
            at -= width
            return scalar
        }
        var at = at
        let first = one(&at)
        return (first, Self.isSelector(first) ? one(&at) : "\n")
    }

    private func scalar(after at: Int) -> Unicode.Scalar {
        var at = at
        let end = min(text.count, at + 64)
        while at < end, text.base[at] == u("~") || text.base[at] == u("=") { at += 1 }
        return at < end ? text.scalar(at: at).0 : "\n"
    }

    /// 选字形用的附加符，本身不显示。
    private static func isSelector(_ scalar: Unicode.Scalar) -> Bool { (0xFE00...0xFE0E).contains(scalar.value) }

    /// “这是**重点。**下一句”按标准规则不会加粗，中文里到处是这种写法，所以记号里外有一边是
    /// 中日韩文字时，标点不再碍事。
    private static func flanks(
        _ before: Unicode.Scalar, _ twoBefore: Unicode.Scalar, _ after: Unicode.Scalar
    ) -> (left: Bool, right: Bool) {
        let isSelected = isSelector(before)
        let base = isSelected ? twoBefore : before
        let isQuote = isSelected && before.value == 0xFE01 && [0x2018, 0x2019, 0x201C, 0x201D].contains(twoBefore.value)
        let isWide = base.isWide || isQuote || !isSelected && (0xE0100...0xE01EF).contains(before.value)
        let left = !after.isWhite && (!after.isSign || before.isWhite || after.isWide || isWide || base.isSign)
        let right = !before.isWhite && (after.isWide || base.isWide || isQuote || !base.isSign || after.isWhite || after.isSign)
        return (left, right)
    }

    /// 从第 `bottom` 个记号往后配对，配完的都不再用。
    mutating func pairSigns(from bottom: Int) {
        guard lastSign >= bottom else { return }
        // 找过一次没有的，下次不再往前翻那么远。
        for at in floors.indices { floors[at] = bottom }
        var closer = lastSign
        while signs[closer].before >= bottom { closer = signs[closer].before }
        while closer >= 0 {
            let close = signs[closer]
            guard close.canClose else { closer = close.after; continue }
            let kind = close.unit == u("~") ? 0 : close.unit == u("_") ? 1 : close.unit == u("*") ? 2 : 3
            let floor = kind * 6 + (close.canOpen ? 3 : 0) + close.length % 3
            var opener = close.before
            while opener >= floors[floor], !matches(signs[opener], close) { opener = signs[opener].before }
            if opener >= floors[floor], opener >= 0 {
                closer = pair(opener, closer)
            } else {
                floors[floor] = closer
                if !close.canOpen { remove(closer) }
                closer = close.after
            }
        }
        lastSign = bottom == 0 ? -1 : lastBefore(bottom)
        if lastSign >= 0 { signs[lastSign].after = -1 }
    }

    private func lastBefore(_ bottom: Int) -> Int {
        var at = lastSign
        while at >= bottom { at = signs[at].before }
        return at
    }

    private func matches(_ open: Sign, _ close: Sign) -> Bool {
        guard open.canOpen, open.unit == close.unit else { return false }
        // 一个 `~` 和两个 `~~` 不能凑成一对。
        if open.unit == u("~") { return open.length == close.length }
        // 既能开头又能结尾的，两边长度加起来是 3 的倍数就不配：`***a*b**`。
        let isOdd = (close.canOpen || open.canClose) && (open.length + close.length) % 3 == 0
        return !isOdd || open.length % 3 == 0 && close.length % 3 == 0
    }

    /// 配成一对，返回接着看哪一个。
    private mutating func pair(_ opener: Int, _ closer: Int) -> Int {
        let (open, close) = (signs[opener], signs[closer])
        let width = open.hi - open.lo >= 2 && close.hi - close.lo >= 2 ? 2 : 1
        // 中间的都没配上，只是文字。
        signs[opener].after = closer
        signs[closer].before = opener
        let kind: Kind = open.unit == u("~") ? .strike : open.unit == u("=") ? .highlight : width == 1 ? .emphasis : .strong
        marks.append(Mark(kind: kind, start: open.hi - width, from: open.hi, to: close.lo, end: close.lo + width))
        signs[opener].hi -= width
        signs[closer].lo += width
        if signs[opener].hi == signs[opener].lo { remove(opener) }
        guard signs[closer].hi == signs[closer].lo else { return closer }
        remove(closer)
        return close.after
    }

    private mutating func remove(_ at: Int) {
        let sign = signs[at]
        if sign.before >= 0 { signs[sign.before].after = sign.after }
        if sign.after >= 0 { signs[sign.after].before = sign.before } else { lastSign = sign.before }
    }
}
