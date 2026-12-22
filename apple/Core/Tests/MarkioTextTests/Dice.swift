import Foundation
@testable import MarkioText

/// 固定种子的随机数，出了错能原样再来一遍。
struct Dice: RandomNumberGenerator {
    private var state: UInt64

    init(_ seed: UInt64) { state = seed }

    mutating func next() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }

    mutating func roll(_ range: ClosedRange<Int>) -> Int { Int.random(in: range, using: &self) }
    mutating func chance(_ odds: Double) -> Bool { Double.random(in: 0..<1, using: &self) < odds }

    /// 随便拼一段。
    mutating func scramble(_ most: Int) -> String {
        (0..<roll(0...most)).map { _ in Self.pieces.randomElement(using: &self)! }.joined()
    }

    /// 从 `from` 到 `to` 里挑一个不切开字的位置。
    mutating func edge(_ units: [UInt16], _ from: Int = 0, _ to: Int? = nil) -> Int {
        while true {
            let at = roll(from...min(to ?? units.count, units.count))
            if at == units.count || units[at] & 0xFC00 != 0xDC00 { return at }
        }
    }

    /// 能改变后面意思的写法多放几个。
    static let pieces = [
        "茶", "茶", "水😀", " ", "\n", "\n", "\n", "\n\n", "\n\n", "\r\n", "\r", "**", "*", "==", "~~", "`", "```", "```\n", "~~~",
        "$", "$$", "$$\n", "\n$$\n", "# ", "## ", "> ", "> ", "- ", "- ", "  ", "1. ", "2. ", "- [ ] ", "[x] ", "[", "]", "(", ")", "[[", "]]",
        "|", "![", "#标签", "\\", "---\n", "---\n", "===\n", "    ", "\t", "<b>", "<div>\n", "<!--", "-->", "https://a.cn", "[^1]", "[^1]: ",
        "> [!tip] ", "| a | b |\n|---|---|\n", "a: b\n", "title: 茶\n", "[甲]", "[甲]: x.md\n", "[甲]: y.md 't'\n", "```server\n", "\u{200d}", "\u{3000}",
        "a\n", "正文\n", "x@y.cn",
    ]
}
