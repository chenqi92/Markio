import CoreText
import MarkioText

#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// 排过的公式记着，翻页、打字的时候不重排。
@MainActor
enum Maths {
    private struct Key: Hashable {
        var source: String
        var size: CGFloat
        var isDisplay: Bool
        var skin: String
    }

    private static var done: [Key: (picture: MathPicture, tag: String?)] = [:]
    private static var layouts: [String: MathLayout] = [:]

    static func picture(_ source: String, size: CGFloat, isDisplay: Bool, page: PageStyle) -> (picture: MathPicture, tag: String?)? {
        let key = Key(source: source, size: size, isDisplay: isDisplay, skin: page.skin.id)
        if let ready = done[key] { return ready }
        guard let formula = Formula(source) else { return nil }
        // 边打字边排，旧的样子用不上了。
        if done.count > 600 { done = [:] }
        let out = (layout(size, page).picture(formula, isDisplay: isDisplay), formula.tag)
        done[key] = out
        return out
    }

    private static func layout(_ size: CGFloat, _ page: PageStyle) -> MathLayout {
        let name = "\(page.skin.id) \(size)"
        if let ready = layouts[name] { return ready }
        if layouts.count > 40 { layouts = [:] }
        let made = MathLayout(size: size) { size, voice in
            // 夹在公式里的汉字，照正文的字体来。
            switch voice {
            case .mono: page.mono(size * 0.92) as CTFont
            case .bold: page.text(size * 0.95, weight: 650) as CTFont
            case .italic: page.text(size * 0.95, italic: true) as CTFont
            default: page.text(size * 0.95) as CTFont
            }
        }
        layouts[name] = made
        return made
    }
}

/// 一行字中间的一个公式。
final class InlineMath: NSObject, @unchecked Sendable {
    let picture: MathPicture
    let scale: CGFloat
    /// 挂在第几个字上。
    let place: Int

    init(_ picture: MathPicture, scale: CGFloat, place: Int) { (self.picture, self.scale, self.place) = (picture, scale, place) }

    /// 两边各空一点。
    private static let side: CGFloat = 2
    var width: CGFloat { picture.box.width * scale + 2 * Self.side }
    var rise: CGFloat { picture.box.ascent * scale }
    var drop: CGFloat { picture.box.descent * scale }

    override func isEqual(_ object: Any?) -> Bool {
        guard let other = object as? InlineMath else { return false }
        return picture === other.picture && scale == other.scale
    }

    override var hash: Int { ObjectIdentifier(picture).hashValue }

    func draw(in context: CGContext, baseline: CGPoint, color: CGColor) {
        picture.draw(in: context, baseline: CGPoint(x: baseline.x + Self.side, y: baseline.y), scale: scale, color: color)
    }

    func attachment(_ color: PlatformColor) -> NSAttributedString {
        let size = CGSize(width: ceil(width), height: ceil(rise) + ceil(drop)), base = CGPoint(x: 0, y: ceil(rise))
        let piece = NSTextAttachment()
        #if os(macOS)
        piece.image = NSImage(size: size, flipped: true) { [self] _ in
            guard let context = NSGraphicsContext.current?.cgContext else { return false }
            draw(in: context, baseline: base, color: color.cgColor)
            return true
        }
        #else
        piece.image = UIGraphicsImageRenderer(size: size).image { draw(in: $0.cgContext, baseline: base, color: color.cgColor) }
        #endif
        piece.bounds = CGRect(x: 0, y: -ceil(drop), width: size.width, height: size.height)
        return NSAttributedString(attachment: piece)
    }
}

extension CodeInk {
    var use: Skin.Use {
        switch self {
        case .keyword: .k1
        case .string: .k2
        case .name: .k3
        case .number: .k4
        case .comment: .k5
        }
    }
}
