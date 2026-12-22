#if os(iOS)
import PencilKit

/// 写的时候用系统的画布，存的时候换成自己的格式，别的平台也打得开。
extension InkFile {
    /// 朱笔固定是红的，墨笔跟着明暗走：存成黑的，夜里系统自己反过来。
    static let red = UIColor(red: 0.76, green: 0.23, blue: 0.16, alpha: 1)
    static let marker = UIColor(red: 0.95, green: 0.79, blue: 0.3, alpha: 1)

    init(_ drawing: PKDrawing, size: CGSize, text: String?) {
        self.init(width: size.width, height: size.height, strokes: drawing.strokes.flatMap(Self.pieces), text: text)
    }

    /// 被橡皮擦断的一笔，系统记成一整笔加上还看得见的几段，这里拆成几笔。
    private static func pieces(_ stroke: PKStroke) -> [Stroke] {
        let pen: Pen = switch stroke.ink.inkType {
        case .marker: .marker
        default: isRed(stroke.ink.color) ? .red : .ink
        }
        let ranges = stroke.mask == nil ? [0...CGFloat(max(0, stroke.path.count - 1))] : stroke.maskedPathRanges
        return ranges.map { range in
            let samples = stroke.path.interpolatedPoints(in: range, by: .distance(2))
            return Stroke(pen: pen, points: samples.map { point in
                let at = point.location.applying(stroke.transform)
                return Point(
                    x: at.x, y: at.y, time: point.timeOffset, width: point.size.width, height: point.size.height,
                    opacity: point.opacity, force: point.force, azimuth: point.azimuth, altitude: point.altitude
                )
            })
        }
    }

    private static func isRed(_ color: UIColor) -> Bool {
        var (red, green, blue) = (CGFloat.zero, CGFloat.zero, CGFloat.zero)
        color.getRed(&red, green: &green, blue: &blue, alpha: nil)
        return red > green + 0.25 && red > blue + 0.25
    }

    var drawing: PKDrawing {
        PKDrawing(strokes: strokes.map { stroke in
            let points = stroke.points.map {
                PKStrokePoint(
                    location: CGPoint(x: $0.x, y: $0.y), timeOffset: $0.time, size: CGSize(width: $0.width, height: $0.height),
                    opacity: $0.opacity, force: $0.force, azimuth: $0.azimuth, altitude: $0.altitude
                )
            }
            let ink = switch stroke.pen {
            case .ink: PKInk(.pen, color: .black)
            case .marker: PKInk(.marker, color: Self.marker)
            case .red: PKInk(.pen, color: Self.red)
            }
            return PKStroke(ink: ink, path: PKStrokePath(controlPoints: points, creationDate: .now))
        })
    }
}
#endif
