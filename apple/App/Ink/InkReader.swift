#if os(iOS)
import PencilKit
import Vision

/// 认手写。全在这台机器上做，不联网。
enum InkReader {
    /// 认出来的字，一行一行的。一个字也没有是空串，没认成是空的。
    @concurrent static func read(_ drawing: PKDrawing) async -> String? {
        // 荧光笔盖在字上，只会碍事。
        let drawing = PKDrawing(strokes: drawing.strokes.filter { $0.ink.inkType != .marker }), used = drawing.bounds.insetBy(dx: -24, dy: -24)
        guard !drawing.strokes.isEmpty, !used.isNull else { return "" }
        guard let picture = picture(of: drawing, in: used) else { return nil }
        var request = RecognizeTextRequest()
        request.recognitionLevel = .accurate
        request.recognitionLanguages = ["zh-Hans", "zh-Hant", "en-US"].map(Locale.Language.init(identifier:))
        guard let found = try? await request.perform(on: picture) else { return nil }
        return found.compactMap { $0.topCandidates(1).first }.filter { $0.confidence >= 0.3 }.map(\.string).joined(separator: "\n")
    }

    /// 白纸黑字地画出来。夜里系统会把墨笔反成白的，所以说明是白天。
    private static func picture(of drawing: PKDrawing, in box: CGRect) -> CGImage? {
        let format = UIGraphicsImageRendererFormat()
        (format.scale, format.opaque) = (min(2, 4096 / max(box.width, box.height)), true)
        var out: CGImage?
        UITraitCollection(userInterfaceStyle: .light).performAsCurrent {
            let ink = drawing.image(from: box, scale: format.scale)
            out = UIGraphicsImageRenderer(size: box.size, format: format).image { context in
                UIColor.white.setFill()
                context.fill(CGRect(origin: .zero, size: box.size))
                ink.draw(at: .zero)
            }.cgImage
        }
        return out
    }
}
#endif
