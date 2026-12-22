import SwiftUI

/// 八种封面的画法。路径是数据，和主题放在一起，各平台画出来一个样；颜色在画的时候才定。
struct CoverArt: Decodable {
    struct Mark: Decodable {
        let d: String
        var fill: String?
        var fillAlpha: Double?
        var stroke: String?
        var width: Double?
        var strokeAlpha: Double?
        var round: Bool?
        var evenOdd: Bool?
        var clip: String?
    }

    /// 解开了的一笔，画很多次只解一次。
    struct Shape {
        let path: Path
        let clip: Path?
        let mark: Mark
    }

    let width: Double
    let height: Double
    let styles: [String: [[Mark]]]

    static let size = CGSize(width: 150, height: 204)

    private static let all: CoverArt? = Bundle.main.url(forResource: "covers", withExtension: "json")
        .flatMap { try? JSONDecoder().decode(CoverArt.self, from: Data(contentsOf: $0)) }

    @MainActor private static var opened: [String: [Shape]] = [:]

    /// 同一本书每次画出来都一样，相邻的几本不重样。
    @MainActor
    static func shapes(_ style: String, _ index: Int) -> [Shape] {
        guard let variants = all?.styles[style], !variants.isEmpty else { return [] }
        let at = index % variants.count, key = "\(style)\(at)"
        if let shapes = opened[key] { return shapes }
        let shapes = variants[at].map { Shape(path: Path(marks: $0.d), clip: $0.clip.map(Path.init(marks:)), mark: $0) }
        opened[key] = shapes
        return shapes
    }

    /// `color` 是这本书的颜色。
    @MainActor
    static func draw(_ shapes: [Shape], color: Color, skin: Skin, in context: GraphicsContext) {
        let paint = { (name: String, alpha: Double?) -> GraphicsContext.Shading in
            let base: Color = switch name {
            case "c": color
            case "paper": skin.color(.coverPaper)
            case "ink": skin.color(.coverInk)
            case "lamp": skin.color(.lamp)
            case "glaze": skin.color(.coverPaper).mix(with: color, by: 0.38)
            case "paperLight": skin.color(.coverPaper).mix(with: .white, by: 0.22)
            case "burn": .clear
            default: Color(PlatformColor(hex: name.count == 4 ? "#" + name.dropFirst().map { "\($0)\($0)" }.joined() : name))
            }
            return .color(base.opacity(alpha ?? 1))
        }
        for shape in shapes {
            var context = context
            if let clip = shape.clip { context.clip(to: clip) }
            let mark = shape.mark
            if mark.fill == "burn" {
                // 晒印四角压暗，中间保持原色。
                let burn = Gradient(stops: [.init(color: .clear, location: 0.62), .init(color: .black.opacity(0.26), location: 1)])
                context.fill(shape.path, with: .radialGradient(burn, center: CGPoint(x: 75, y: 92), startRadius: 0, endRadius: 143))
            } else if let fill = mark.fill {
                context.fill(shape.path, with: paint(fill, mark.fillAlpha), style: FillStyle(eoFill: mark.evenOdd ?? false))
            }
            if let stroke = mark.stroke {
                let style = StrokeStyle(lineWidth: mark.width ?? 1, lineCap: mark.round == true ? .round : .butt)
                context.stroke(shape.path, with: paint(stroke, mark.strokeAlpha), style: style)
            }
        }
    }
}

extension Path {
    /// 只认绝对坐标的 M L C Q Z，数据里就这五种。
    init(marks: String) {
        self.init()
        var numbers: [Double] = [], command: Character = "M"
        let point = { (numbers: [Double], at: Int) in CGPoint(x: numbers[at], y: numbers[at + 1]) }
        func finish(_ path: inout Path) {
            switch (command, numbers.count) {
            case ("M", 2): path.move(to: point(numbers, 0))
            case ("L", 2): path.addLine(to: point(numbers, 0))
            case ("Q", 4): path.addQuadCurve(to: point(numbers, 2), control: point(numbers, 0))
            case ("C", 6): path.addCurve(to: point(numbers, 4), control1: point(numbers, 0), control2: point(numbers, 2))
            case ("Z", _): path.closeSubpath()
            default: break
            }
            numbers.removeAll(keepingCapacity: true)
        }
        var digits = "", isFirst = true
        for letter in marks {
            if letter == " " || letter.isLetter {
                if let number = Double(digits) { numbers.append(number) }
                digits = ""
                guard letter != " " else { continue }
                if !isFirst { finish(&self) }
                (command, isFirst) = (letter, false)
            } else {
                digits.append(letter)
            }
        }
        if let number = Double(digits) { numbers.append(number) }
        if !isFirst { finish(&self) }
    }
}

/// 一本书的封面。
struct Cover: View {
    let book: Book
    @Environment(\.skin) private var skin

    var body: some View {
        let shapes = CoverArt.shapes(skin.slots.cover, book.color), color = Color(skin.coverColor(book.color))
        Canvas { context, size in
            var context = context
            context.scaleBy(x: size.width / CoverArt.size.width, y: size.height / CoverArt.size.height)
            CoverArt.draw(shapes, color: color, skin: skin, in: context)
        }
        .aspectRatio(CoverArt.size, contentMode: .fit)
        .overlay { GeometryReader { CoverTitle(book: book, color: color, unit: $0.size.width / 100) } }
        .compositingGroup()
        .shadow(color: .black.opacity(0.16), radius: 1, y: 1)
        .shadow(color: .black.opacity(0.14), radius: 5, y: 5)
        .accessibilityElement(children: .ignore)
        .accessibilityLabel("\(book.name)，\(book.count) 篇")
    }
}

/// 书名印在哪里、多大，跟着封面的画法走。`unit` 是封面宽度的百分之一。
private struct CoverTitle: View {
    let book: Book
    let color: Color
    let unit: CGFloat
    @Environment(\.skin) private var skin

    var body: some View {
        switch skin.slots.cover {
        case "thread":
            // 每个字一格，不管哪种字体都不会撑出书签。
            let letters = Array(book.name.prefix(8)), size = min(12.5, 78 / (CGFloat(letters.count) * 1.18))
            VStack(spacing: 0) {
                ForEach(Array(letters.enumerated()), id: \.offset) {
                    Text(String($0.element)).fixedSize().frame(height: unit * size * 1.18)
                }
            }
            .font(font(size, 600)).foregroundStyle(ink)
            .frame(width: unit * 22.67, height: unit * 89.33).offset(x: unit * 8.67, y: unit * 8.67)
        case "exercise":
            HStack(spacing: 0) {
                ForEach(Array(book.name.prefix(5).enumerated()), id: \.offset) {
                    Text(String($0.element)).frame(width: unit * 14.27, height: unit * 16.67)
                }
            }
            .font(font(12, 400)).foregroundStyle(ink).offset(x: unit * 15, y: unit * 38.67)
        case "glaze":
            place(.bottom, x: 4, bottom: 9.4) { Text(book.name).font(font(11, 500)).kerning(unit * 0.66).foregroundStyle(ink) }
        case "photogram":
            place(.bottomLeading, x: 7, bottom: 3.6) { Text(book.name).font(font(10.5, 500)).kerning(unit * 0.63).foregroundStyle(paper) }
        case "plate":
            let on = Self.isLight(Color(skin.coverColor(book.color))) ? ink : paper
            Text(verbatim: String(format: "%03d", book.count)).font(Font(Typeface.font(skin.fonts.mono, size: unit * 9.3, weight: 500, mono: true) as CTFont))
                .foregroundStyle(on).offset(x: unit * 11.3, y: unit * 16.5)
            place(.bottomLeading, x: 11.5, bottom: 14) { Text(book.name).font(font(13.5, 650)).foregroundStyle(on) }
        case "cloth":
            Text(book.name).font(font(book.name.count > 8 ? 14 : 19, 800)).lineSpacing(0).lineLimit(3).foregroundStyle(paper)
                .padding(.leading, unit * 16).padding(.trailing, unit * 8).padding(.top, unit * 13)
        case "block":
            Text(book.glyph).font(font(52, 800)).foregroundStyle(ink).offset(x: unit * 9, y: unit * 6)
            place(.bottomLeading, x: 11, bottom: 10) { Text(book.name).font(font(15, 700)).foregroundStyle(ink) }
        default:
            Text(book.glyph).font(font(50, 800)).foregroundStyle(color).offset(x: unit * 12, y: unit * 15)
            place(.bottomLeading, x: 13, bottom: 12) { Text(book.name).font(font(11.5, 600)).foregroundStyle(ink) }
        }
    }

    private var ink: Color { skin.color(.coverInk) }
    private var paper: Color { skin.color(.coverPaper) }

    private func font(_ size: CGFloat, _ weight: CGFloat) -> Font {
        Font(Typeface.font(skin.fonts.heading, size: unit * size, weight: weight) as CTFont)
    }

    private func place(_ corner: Alignment, x: CGFloat, bottom: CGFloat, @ViewBuilder _ words: () -> some View) -> some View {
        words().lineLimit(1).minimumScaleFactor(0.7)
            .padding(.horizontal, unit * x).padding(.bottom, unit * bottom)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: corner)
    }

    private static func isLight(_ color: Color) -> Bool {
        let own = color.resolve(in: EnvironmentValues())
        return 0.2126 * own.red + 0.7152 * own.green + 0.0722 * own.blue > 0.45
    }
}
