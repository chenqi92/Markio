import CoreGraphics
import MarkioCore

/// 一张手写画出来的样子。笔画的外形由核心算好，颜色跟着主题走。
@MainActor
struct InkPicture {
    struct Stroke {
        let id: String
        let path: CGPath
        let bounds: CGRect
        let tool: InkTool
        let color: InkColor

        init(_ shape: InkShape) {
            id = shape.id
            path = InkPicture.path(shape.outline)
            bounds = path.boundingBoxOfPath.insetBy(dx: -1, dy: -1)
            (tool, color) = (shape.tool, shape.color)
        }
    }

    let size: CGSize
    var strokes: [Stroke]

    init(_ paper: InkPaper) {
        let own = paper.size()
        size = CGSize(width: CGFloat(own.width), height: CGFloat(own.height))
        strokes = paper.shapes().map(Stroke.init)
    }

    /// 只画落在 `area` 里的。
    func draw(in context: CGContext, area: CGRect? = nil, skin: Skin) {
        // 荧光笔压在字下面，先画。
        for isMarker in [true, false] {
            for stroke in strokes where (stroke.tool == .marker) == isMarker && area.map(stroke.bounds.intersects) ?? true {
                context.addPath(stroke.path)
                context.setFillColor(Self.color(stroke.color, stroke.tool, skin: skin).cgColor)
                context.fillPath()
            }
        }
    }

    static func color(_ color: InkColor, _ tool: InkTool, skin: Skin) -> PlatformColor {
        let base = switch color {
        case .ink: skin.platformColor(tool == .marker ? .mark : .ink)
        case .accent: skin.platformColor(.accent)
        case .alert: skin.platformColor(.need)
        case let .fixed(red, green, blue):
            PlatformColor(red: CGFloat(red) / 255, green: CGFloat(green) / 255, blue: CGFloat(blue) / 255, alpha: 1)
        }
        return tool == .marker ? base.withAlphaComponent(0.75) : base
    }

    static func path(_ outline: [Float]) -> CGPath {
        let path = CGMutablePath()
        guard outline.count >= 4 else { return path }
        path.move(to: CGPoint(x: CGFloat(outline[0]), y: CGFloat(outline[1])))
        for i in stride(from: 2, to: outline.count - 1, by: 2) {
            path.addLine(to: CGPoint(x: CGFloat(outline[i]), y: CGFloat(outline[i + 1])))
        }
        path.closeSubpath()
        return path
    }
}
