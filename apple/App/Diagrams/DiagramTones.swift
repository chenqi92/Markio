import Foundation

/// 图表里写在颜色块上的字，和块的颜色。
///
/// 块照主题的封面颜色来，字在纸和墨里挑看得清的那一个；怎么都不够清楚的，块自己深一点或者浅一点。
@MainActor
struct DiagramTones {
    /// 一个颜色。
    struct Tone: Hashable {
        var red, green, blue: Double

        init(_ hex: String) {
            let value = Int(hex.dropFirst(), radix: 16) ?? 0x808080
            (red, green, blue) = (Double(value >> 16 & 255) / 255, Double(value >> 8 & 255) / 255, Double(value & 255) / 255)
        }

        private init(_ red: Double, _ green: Double, _ blue: Double) { (self.red, self.green, self.blue) = (red, green, blue) }

        var hex: String { String(format: "#%02x%02x%02x", Int((red * 255).rounded()), Int((green * 255).rounded()), Int((blue * 255).rounded())) }

        private var light: Double {
            func even(_ part: Double) -> Double { part <= 0.04045 ? part / 12.92 : pow((part + 0.055) / 1.055, 2.4) }
            return 0.2126 * even(red) + 0.7152 * even(green) + 0.0722 * even(blue)
        }

        /// 差多少倍，照 WCAG 算。
        func contrast(_ other: Tone) -> Double { (max(light, other.light) + 0.05) / (min(light, other.light) + 0.05) }

        /// 掺进去一些别的颜色。留到能写成 `#rrggbb` 的那么细，算出来的和画出来的才是一个颜色。
        func mixed(_ other: Tone, _ share: Double) -> Tone {
            Tone(Tone(red + (other.red - red) * share, green + (other.green - green) * share, blue + (other.blue - blue) * share).hex)
        }
    }

    /// 正文那么大的字要差到这么多倍才看得清。
    static let clear = 4.5

    private let page: Tone, ink: Tone
    private let covers: [Tone]
    /// 饼图、甘特图里几块共用一种字。
    let common: Tone
    /// 上面写 `common` 看得清的几块，至少有一块。
    let blocks: [Tone]

    init(_ skin: Skin, isDark: Bool) {
        let colors = isDark ? skin.dark : skin.light, covers = (isDark ? skin.coversDark : skin.covers).map(Tone.init)
        let page = Tone(colors["page"] ?? "#ffffff"), ink = Tone(colors["ink"] ?? "#000000")
        let count = { (text: Tone) in covers.count { text.contrast($0) >= Self.clear } }
        // 挑合得来的颜色多的那种字，合不来的颜色不用。
        let common = count(page) >= count(ink) ? page : ink, other = common == page ? ink : page
        var blocks: [Tone] = []
        func add(_ more: [Tone]) { for one in more where common.contrast(one) >= Self.clear && !blocks.contains(one) { blocks.append(one) } }
        add(covers)
        // 颜色少的主题，几块要分得开，再添几种深浅不同的。
        if blocks.count < 4 { add(blocks.flatMap { [$0.mixed(common, 0.2), $0.mixed(common, 0.35), $0.mixed(other, 0.3)] }) }
        if blocks.isEmpty { blocks = [other] }
        (self.page, self.ink, self.covers, self.common, self.blocks) = (page, ink, covers, common, blocks)
    }

    /// 自己一种字的一块：一个分支、时间线上的一段。
    func pair(_ index: Int) -> (block: Tone, text: Tone) {
        let cover = covers[index % covers.count], text = page.contrast(cover) >= ink.contrast(cover) ? page : ink
        return (block(cover, for: text), text)
    }

    /// 做着的、做完的两种，写的都是正文的颜色，也要分得开。`line` 是主题里线的颜色。
    func stages(_ line: Tone) -> (active: Tone, done: Tone) {
        let active = inked(1), done = inked(line)
        return (active, done == active ? done.mixed(page, 0.5) : done)
    }

    /// 上面写正文颜色的一块。
    func inked(_ index: Int) -> Tone { inked(covers[index % covers.count]) }
    func inked(_ color: Tone) -> Tone { block(color, for: ink) }

    /// 上面写的是 `text`，尽量还是原来的颜色，看不清就一点点往另一头挪。
    func block(_ color: Tone, for text: Tone) -> Tone {
        let away = text == page ? ink : page
        return (0...20).lazy.map { color.mixed(away, Double($0) / 20) }.first { text.contrast($0) >= Self.clear } ?? away
    }
}
