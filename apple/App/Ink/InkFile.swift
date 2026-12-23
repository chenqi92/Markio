import CoreGraphics
import Foundation

/// 一张手写。文件是普通的 SVG，别的软件里也看得到；笔画的采样点存在里面，拿回来还能接着写。
struct InkFile: Codable, Equatable, Sendable {
    struct Point: Equatable, Sendable {
        var x, y: Double
        /// 从落笔算起的秒数。
        var time: Double
        /// 笔画在这里多宽。
        var width, height: Double
        var opacity, force, azimuth, altitude: Double
    }

    enum Pen: String, Codable, Sendable { case ink, marker, red }

    struct Stroke: Codable, Equatable, Sendable {
        var pen: Pen
        /// 挨着写的一串数，每九个是一个点，省地方。
        var values: [Double]

        init(pen: Pen, points: [Point]) {
            self.pen = pen
            values = points.flatMap { [$0.x, $0.y, $0.time, $0.width, $0.height, $0.opacity, $0.force, $0.azimuth, $0.altitude] }
                .map { ($0 * 1000).rounded() / 1000 }
        }

        var points: [Point] {
            stride(from: 0, to: values.count - values.count % 9, by: 9).map { at in
                let v = values[at..<at + 9].map(\.self)
                return Point(x: v[0], y: v[1], time: v[2], width: v[3], height: v[4], opacity: v[5], force: v[6], azimuth: v[7], altitude: v[8])
            }
        }
    }

    var width, height: Double
    var strokes: [Stroke] = []
    /// 认出来的字，搜得到这一张。
    var text: String?

    var size: CGSize { CGSize(width: width, height: height) }

    /// 从纸的哪里开始有字。上面空着的不放进正文，坐标不变，再打开时还在原来的位置。
    var top: Double {
        let highest = strokes.lazy.flatMap(\.points).map { $0.y - $0.width / 2 }.min() ?? 0
        return max(0, highest - 16)
    }

    init(width: Double, height: Double, strokes: [Stroke] = [], text: String? = nil) {
        (self.width, self.height, self.strokes, self.text) = (width, height, strokes, text)
    }

    // MARK: 存成 SVG

    private static let open = "<metadata id=\"markio-ink\">", close = "</metadata>"

    /// 放进网页里的一段，墨色跟着页面的变量走。
    var webDrawing: String {
        let color: [Pen: String] = [.ink: "var(--ink)", .marker: "var(--mark)", .red: "var(--need)"]
        let shapes = strokes.sorted { ($0.pen == .marker ? 0 : 1) < ($1.pen == .marker ? 0 : 1) }.map {
            "<path d=\"\(Self.write(InkOutline.path($0.points)))\" fill=\"\(color[$0.pen] ?? "currentColor")\"/>"
        }
        let (w, h) = (Self.number(width), Self.number(height - top))
        return "<svg viewBox=\"0 \(Self.number(top)) \(w) \(h)\" width=\"\(w)\" height=\"\(h)\">\(shapes.joined())</svg>"
    }

    var svg: Data? {
        guard let data = try? JSONEncoder().encode(self) else { return nil }
        let color: [Pen: String] = [.ink: "var(--ink)", .marker: "#f2c94c", .red: "#c23b2a"]
        // 荧光笔压在字下面，先画。
        let shapes = strokes.sorted { ($0.pen == .marker ? 0 : 1) < ($1.pen == .marker ? 0 : 1) }.map { stroke in
            "<path d=\"\(Self.write(InkOutline.path(stroke.points)))\" fill=\"\(color[stroke.pen] ?? "#000")\"\(stroke.pen == .marker ? " fill-opacity=\".55\"" : "")/>"
        }
        let label = text.map { "<desc>\(Self.escape($0))</desc>" } ?? ""
        let top = top, (w, h) = (Self.number(width), Self.number(height - top))
        let head = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 \(Self.number(top)) \(w) \(h)\" width=\"\(w)\" height=\"\(h)\">"
        let style = "<style>:root{--ink:#1b1b1b}@media(prefers-color-scheme:dark){:root{--ink:#eee}}</style>"
        return Data(([head, label, Self.open + data.base64EncodedString() + Self.close, style] + shapes + ["</svg>\n"]).joined(separator: "\n").utf8)
    }

    /// 不是自己写的 SVG 返回空的。
    init?(svg: Data) {
        guard let text = String(data: svg, encoding: .utf8), let from = text.range(of: Self.open),
              let to = text.range(of: Self.close, range: from.upperBound..<text.endIndex),
              let data = Data(base64Encoded: String(text[from.upperBound..<to.lowerBound]), options: .ignoreUnknownCharacters),
              let file = try? JSONDecoder().decode(InkFile.self, from: data), file.width > 0, file.height > 0
        else { return nil }
        self = file
    }

    private static func escape(_ text: String) -> String {
        text.replacing("&", with: "&amp;").replacing("<", with: "&lt;").replacing(">", with: "&gt;")
    }

    private static func number(_ value: Double) -> String {
        let short = (value * 10).rounded() / 10
        return short == short.rounded() ? String(Int(short)) : String(short)
    }

    private static func write(_ path: CGPath) -> String {
        var out = ""
        path.applyWithBlock { element in
            let at = { (i: Int) in "\(number(element.pointee.points[i].x)) \(number(element.pointee.points[i].y))" }
            switch element.pointee.type {
            case .moveToPoint: out += "M\(at(0))"
            case .addLineToPoint: out += "L\(at(0))"
            case .addQuadCurveToPoint: out += "Q\(at(0)) \(at(1))"
            case .addCurveToPoint: out += "C\(at(0)) \(at(1)) \(at(2))"
            case .closeSubpath: out += "Z"
            @unknown default: break
            }
        }
        return out
    }
}

/// 把一串有粗细的点变成一笔的外形：两边各走一遍，两头收圆。
enum InkOutline {
    static func path(_ points: [InkFile.Point]) -> CGPath {
        let path = CGMutablePath()
        guard let first = points.first else { return path }
        let radius = { (point: InkFile.Point) in max(0.3, min(point.width, point.height) / 2) }
        let thin = points.dropFirst().reduce(into: [first]) { kept, point in
            if hypot(point.x - kept[kept.count - 1].x, point.y - kept[kept.count - 1].y) > 0.6 { kept.append(point) }
        }
        guard thin.count > 1 else {
            let r = radius(first)
            path.addEllipse(in: CGRect(x: first.x - r, y: first.y - r, width: 2 * r, height: 2 * r))
            return path
        }
        var left: [CGPoint] = [], right: [CGPoint] = []
        for (at, point) in thin.enumerated() {
            let from = thin[max(0, at - 1)], to = thin[min(thin.count - 1, at + 1)]
            let length = max(0.001, hypot(to.x - from.x, to.y - from.y)), r = radius(point)
            let side = CGVector(dx: -(to.y - from.y) / length * r, dy: (to.x - from.x) / length * r)
            left.append(CGPoint(x: point.x + side.dx, y: point.y + side.dy))
            right.append(CGPoint(x: point.x - side.dx, y: point.y - side.dy))
        }
        let last = thin[thin.count - 1], turn = atan2(last.y - thin[thin.count - 2].y, last.x - thin[thin.count - 2].x)
        let start = atan2(thin[1].y - first.y, thin[1].x - first.x)
        path.move(to: left[0])
        smooth(left, into: path)
        path.addArc(center: CGPoint(x: last.x, y: last.y), radius: radius(last), startAngle: turn + .pi / 2, endAngle: turn - .pi / 2, clockwise: true)
        smooth(right.reversed(), into: path)
        path.addArc(center: CGPoint(x: first.x, y: first.y), radius: radius(first), startAngle: start - .pi / 2, endAngle: start - .pi * 1.5, clockwise: true)
        path.closeSubpath()
        return path
    }

    /// 采样点当控制点，中点当端点，折线就顺了。
    private static func smooth(_ points: [CGPoint], into path: CGMutablePath) {
        for at in 1..<points.count {
            let from = points[at - 1], to = points[at]
            path.addQuadCurve(to: CGPoint(x: (from.x + to.x) / 2, y: (from.y + to.y) / 2), control: from)
        }
        path.addLine(to: points[points.count - 1])
    }
}
