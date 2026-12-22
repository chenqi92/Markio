import CoreGraphics

/// 一张手写画在正文里的样子，墨色跟着主题走。
@MainActor
struct InkPicture {
    let size: CGSize
    private let strokes: [(pen: InkFile.Pen, path: CGPath)]

    init(_ file: InkFile) {
        size = file.size
        strokes = file.strokes.map { ($0.pen, InkOutline.path($0.points)) }
    }

    func draw(in context: CGContext, skin: Skin) {
        // 荧光笔压在字下面，先画。
        for isMarker in [true, false] {
            for stroke in strokes where (stroke.pen == .marker) == isMarker {
                context.addPath(stroke.path)
                context.setFillColor(Self.color(stroke.pen, skin: skin).cgColor)
                context.fillPath()
            }
        }
    }

    static func color(_ pen: InkFile.Pen, skin: Skin) -> PlatformColor {
        switch pen {
        case .ink: skin.platformColor(.ink)
        case .marker: skin.platformColor(.mark)
        case .red: skin.platformColor(.need)
        }
    }
}
