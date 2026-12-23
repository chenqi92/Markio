import CoreText
import Foundation

/// 排好的一块：多宽，基线上下各多高，里面有什么。位置从基线左端算起，往上是正的。
struct MathBox {
    enum Ink {
        case glyph(CGGlyph, CTFont)
        case line(CTLine)
        case rule(CGSize)
        case stroke(from: CGPoint, to: CGPoint, width: CGFloat)
        case frame(CGSize, width: CGFloat)
    }

    var width: CGFloat = 0
    var ascent: CGFloat = 0
    var descent: CGFloat = 0
    /// 斜体字右上角探出去多少，上标要让开。
    var italic: CGFloat = 0
    /// 帽子对着哪里。
    var peak: CGFloat?
    /// 只有一个字，上下标贴着它放。
    var isGlyph = false
    var inks: [(at: CGPoint, ink: Ink)] = []

    var height: CGFloat { ascent + descent }

    mutating func add(_ box: MathBox, x: CGFloat, y: CGFloat = 0) {
        for (at, ink) in box.inks { inks.append((CGPoint(x: at.x + x, y: at.y + y), ink)) }
        ascent = max(ascent, box.ascent + y)
        descent = max(descent, box.descent - y)
    }

    mutating func rule(x: CGFloat, y: CGFloat, width: CGFloat, height: CGFloat) {
        inks.append((CGPoint(x: x, y: y), .rule(CGSize(width: width, height: height))))
        ascent = max(ascent, y + height)
        descent = max(descent, -y)
    }

    /// 从左到右接起来。
    static func row(_ boxes: [MathBox]) -> MathBox {
        var out = MathBox()
        for box in boxes {
            out.add(box, x: out.width)
            out.width += box.width
        }
        if boxes.count == 1 { (out.italic, out.peak, out.isGlyph) = (boxes[0].italic, boxes[0].peak, boxes[0].isGlyph) }
        return out
    }
}

/// 一个排好的公式，可以反复画。
final class MathPicture: NSObject, @unchecked Sendable {
    let box: MathBox
    let size: CGSize

    init(_ box: MathBox) {
        self.box = box
        size = CGSize(width: ceil(box.width), height: ceil(box.ascent) + ceil(box.descent))
    }

    /// `baseline` 是左端基线，画布往下是正的。
    func draw(in context: CGContext, baseline: CGPoint, scale: CGFloat = 1, color: CGColor) {
        context.saveGState()
        context.translateBy(x: baseline.x, y: baseline.y)
        context.scaleBy(x: scale, y: -scale)
        context.textMatrix = .identity
        context.setFillColor(color)
        context.setStrokeColor(color)
        for (at, ink) in box.inks {
            switch ink {
            case let .glyph(glyph, font):
                withUnsafePointer(to: glyph) { glyph in withUnsafePointer(to: at) { CTFontDrawGlyphs(font, glyph, $0, 1, context) } }
            case let .line(line):
                context.textPosition = at
                CTLineDraw(line, context)
                // 画完一行字，位置会留在上下文里，后面的字就跟着偏了。
                context.textMatrix = .identity
            case let .rule(size): context.fill(CGRect(origin: at, size: size))
            case let .stroke(from, to, width):
                context.setLineWidth(width)
                context.strokeLineSegments(between: [CGPoint(x: at.x + from.x, y: at.y + from.y), CGPoint(x: at.x + to.x, y: at.y + to.y)])
            case let .frame(size, width):
                context.setLineWidth(width)
                context.stroke(CGRect(origin: at, size: size).insetBy(dx: width / 2, dy: width / 2))
            }
        }
        context.restoreGState()
    }
}
