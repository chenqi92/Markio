import CoreGraphics
import Foundation

/// 版面：字多大、一行多宽、行距多少。主题和这台设备一起决定。
@MainActor
struct PageStyle {
    let skin: Skin
    /// 正文字号，跟着系统里设的大小走。
    let size: CGFloat
    /// 一行有多宽。
    let width: CGFloat
    /// 手机上标题小一些。
    let isCompact: Bool
    /// 两边各留多少。
    let margin: CGFloat
    /// 字又放大了多少倍，跟着系统设置走。
    let scale: CGFloat
    /// 不是一张纸，是夹在别处的一段：不留边，不画横线、色带，标题也小。
    let isBare: Bool

    init(skin: Skin, room: CGFloat, isCompact: Bool, scale: CGFloat = 1, isBare: Bool = false) {
        self.skin = skin
        self.isCompact = isCompact
        self.scale = scale
        self.room = room
        self.isBare = isBare
        size = (skin.type.size * scale * 2).rounded() / 2
        width = isBare ? max(40, room.rounded(.down)) : max(size * 8, min(room - 2 * (isCompact ? 22 : 32), (skin.type.measure * size).rounded())).rounded(.down)
        margin = isBare ? 0 : max(0, ((room - width) / 2).rounded(.down))
    }

    private let room: CGFloat

    /// 换一套主题，别的照旧。
    func with(_ skin: Skin) -> PageStyle { PageStyle(skin: skin, room: room, isCompact: isCompact, scale: scale, isBare: isBare) }

    /// 第一行离纸边多远。
    var top: CGFloat { isCompact ? 18 : 34 }
    var lineHeight: CGFloat { (size * skin.type.leading).rounded() }
    /// 段和段之间。印着横线的纸上空一整行，字才落得在线上。
    var gap: CGFloat { isRuled ? lineHeight : (size * 0.95).rounded() }
    var isRuled: Bool { !isBare && skin.slots.surface == "ruled" }
    /// 大标题印在通栏的色带上。
    var hasBand: Bool { !isBare && skin.slots.title == "band" }
    /// 每进一层列表、引用，往里缩多少。
    var step: CGFloat { (size * 1.55).rounded() }
    /// 引用从左边缩进多少。
    var quoteStep: CGFloat { (skin.slots.quote == "hang" ? size * (isCompact ? 1 : 2) : size * 1.1).rounded() }
    /// 表格外边留多少。只有横线的表格贴着正文两边。
    var tablePad: CGFloat { skin.slots.table == "plain" ? 0 : (size * 0.6).rounded() }
    var codeSize: CGFloat { (size * 0.83 * 2).rounded() / 2 }

    func headingSize(_ level: Int) -> CGFloat {
        if isBare { return size * [1.32, 1.18, 1.08][min(level, 3) - 1] }
        return switch level {
        case 1: isCompact ? size * 1.72 : skin.type.titleSize * size / skin.type.size
        case 2: size * 1.3
        case 3: size * 1.13
        default: size
        }
    }

    /// 行内代码的底色，两头比字宽出多少。
    static func washPad(_ size: CGFloat) -> CGFloat { (size * 0.26).rounded() }

    /// 中文字身的正中在基线上面多少。
    static func middle(_ size: CGFloat) -> CGFloat { size * 0.38 }

    func text(_ size: CGFloat, weight: CGFloat = 400, italic: Bool = false) -> PlatformFont {
        Typeface.font(skin.fonts.text, size: size, weight: weight, italic: italic)
    }

    func heading(_ level: Int) -> PlatformFont {
        Typeface.font(skin.fonts.heading, size: headingSize(level), weight: max(skin.type.headingWeight, level > 2 ? 600 : 0))
    }

    func mono(_ size: CGFloat, weight: CGFloat = 400) -> PlatformFont {
        Typeface.font(skin.fonts.mono, size: size, weight: weight, mono: true)
    }

    func ui(_ size: CGFloat, weight: CGFloat = 400) -> PlatformFont {
        Typeface.font(skin.fonts.ui, size: size, weight: weight)
    }
}
