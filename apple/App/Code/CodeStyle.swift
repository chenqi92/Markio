import SwiftUI

/// 源码那一面的版面：等宽的字，每一行一样高。
@MainActor
struct CodeStyle: @MainActor Equatable {
    let skin: Skin
    let scale: CGFloat
    /// 太长的行折下来，还是一直往右。
    let isWrapped: Bool
    /// 空格和制表符也画出来。
    var showsBlanks = false
    let font: PlatformFont
    let lineHeight: CGFloat
    /// 一个西文字多宽，汉字正好两个。
    let cell: CGFloat

    static let tab = 4
    /// 字的脚站在一行的多高。
    var base: CGFloat { ((lineHeight + font.ascender + font.descender) / 2).rounded() }

    init(skin: Skin, scale: CGFloat, isWrapped: Bool, showsBlanks: Bool = false) {
        (self.skin, self.scale, self.isWrapped, self.showsBlanks) = (skin, scale, isWrapped, showsBlanks)
        let size = (skin.type.size * 0.82 * scale * 2).rounded() / 2
        font = Typeface.font(skin.fonts.mono, size: size, mono: true)
        lineHeight = (size * 1.65).rounded()
        cell = ("0" as NSString).size(withAttributes: [.font: font]).width
    }

    static func == (a: CodeStyle, b: CodeStyle) -> Bool { a.skin == b.skin && a.scale == b.scale && a.isWrapped == b.isWrapped && a.showsBlanks == b.showsBlanks && a.font == b.font }

    /// 每个字都一样，颜色另外盖上去，所以几十 MB 也只有一种样子。
    var plain: [NSAttributedString.Key: Any] {
        let shape = NSMutableParagraphStyle()
        (shape.minimumLineHeight, shape.maximumLineHeight) = (lineHeight, lineHeight)
        (shape.tabStops, shape.defaultTabInterval) = ([], cell * CGFloat(Self.tab))
        return [.font: font, .foregroundColor: skin.platformColor(.ink), .paragraphStyle: shape]
    }
}
