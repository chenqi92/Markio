import Foundation

/// 一次给它看多少。放不下的从头放到放得下为止，没给看的有多少字要说出来。
public struct Room: Hashable, Sendable {
    /// 还放得下多少。
    public private(set) var left: Int

    /// 名单里说了装得下多少的，用它的七成；没说的按六万。
    public init(context: Int?) { left = context.map { max(1000, $0 * 7 / 10) } ?? 60_000 }

    init(left: Int) { self.left = max(0, left) }

    /// 估字数：一个汉字算一个，四个西文字母算一个。
    public static func size(_ text: String) -> Int {
        var (wide, narrow) = (0, 0)
        for scalar in text.unicodeScalars { if scalar.value >= 0x2E80 { wide += 1 } else { narrow += 1 } }
        return wide + (narrow + 3) / 4
    }

    /// 人数的字，不算空白。
    public static func count(_ text: some StringProtocol) -> Int { text.count { !$0.isWhitespace } }

    /// 一定要给它看的，先占好地方。
    public mutating func take(_ text: String) { left = max(0, left - Self.size(text)) }

    /// 从头放起，放得下多少放多少，尽量断在一行的末尾。`missing` 是后面没给它看的有多少字。
    public mutating func fit(_ text: Cleaned) -> (kept: Cleaned, missing: Int) { fit(text, isTail: false) }

    /// 从尾巴放起，光标前面的最近的那些最要紧。`missing` 是前面没给它看的。
    public mutating func fitTail(_ text: Cleaned) -> (kept: Cleaned, missing: Int) { fit(text, isTail: true) }

    private mutating func fit(_ text: Cleaned, isTail: Bool) -> (kept: Cleaned, missing: Int) {
        let size = Self.size(text.text)
        if size <= left {
            left -= size
            return (text, 0)
        }
        // 四分之一个、四分之一个地数，正好数满为止。
        var (quarters, units, line) = (left * 4, 0, 0)
        func walk(_ scalars: some Sequence<Unicode.Scalar>) {
            for scalar in scalars {
                let cost = scalar.value >= 0x2E80 ? 4 : 1
                if quarters < cost { return }
                quarters -= cost
                // 从尾巴数的，断点在换行的后面；从头数的，连换行一起留下。
                if isTail, scalar == "\n" { line = units }
                units += scalar.value > 0xFFFF ? 2 : 1
                if !isTail, scalar == "\n" { line = units }
            }
        }
        if isTail { walk(text.text.unicodeScalars.reversed()) } else { walk(text.text.unicodeScalars) }
        left = 0
        let end = line > units / 2 ? line : units
        let kept = isTail ? text.suffix(end) : text.prefix(end)
        return (kept, Self.count(text.text) - Self.count(kept.text))
    }
}
