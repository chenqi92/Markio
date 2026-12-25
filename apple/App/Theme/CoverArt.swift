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

    static let all: CoverArt? = Bundle.main.url(forResource: "covers", withExtension: "json")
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
    @Environment(\.colorScheme) private var colorScheme

    var body: some View {
        let isDark = colorScheme == .dark
        let shapes = CoverArt.shapes(skin.slots.cover, book.color), color = Color(skin.coverColor(book.color))
        Canvas { context, size in
            var context = context
            context.scaleBy(x: size.width / CoverArt.size.width, y: size.height / CoverArt.size.height)
            CoverArt.draw(shapes, color: color, skin: skin, in: context)
        }
        .aspectRatio(CoverArt.size, contentMode: .fit)
        .overlay { GeometryReader { CoverTitle(book: book, shapes: shapes, isDark: isDark, color: color, unit: $0.size.width / 100) } }
        .compositingGroup()
        .shadow(color: .black.opacity(0.16), radius: 1, y: 1)
        .shadow(color: .black.opacity(0.14), radius: 5, y: 5)
    }
}

/// 书名印在哪里、多大，跟着封面的画法走。`unit` 是封面宽度的百分之一。
private struct CoverTitle: View {
    let book: Book
    let shapes: [CoverArt.Shape]
    let isDark: Bool
    let color: Color
    let unit: CGFloat
    @Environment(\.skin) private var skin

    var body: some View {
        switch skin.slots.cover {
        case "thread":
            // 每个字一格，不管哪种字体都不会撑出书签。
            let on = titleInk(at: CGPoint(x: 30, y: 80), preferred: .coverInk)
            let letters = Array(book.name.prefix(8)), size = min(12.5, 78 / (CGFloat(letters.count) * 1.18))
            VStack(spacing: 0) {
                ForEach(Array(letters.enumerated()), id: \.offset) {
                    Text(String($0.element)).fixedSize().frame(height: unit * size * 1.18)
                }
            }
            .font(font(size, 600)).foregroundStyle(on)
            .frame(width: unit * 22.67, height: unit * 89.33).offset(x: unit * 8.67, y: unit * 8.67)
        case "exercise":
            let on = titleInk(at: CGPoint(x: 75, y: 70), preferred: .coverInk)
            HStack(spacing: 0) {
                ForEach(Array(book.name.prefix(5).enumerated()), id: \.offset) {
                    Text(String($0.element)).frame(width: unit * 14.27, height: unit * 16.67)
                }
            }
            .font(font(12, 400)).foregroundStyle(on).offset(x: unit * 15, y: unit * 38.67)
        case "glaze":
            let on = titleInk(at: CGPoint(x: 75, y: 182), preferred: .coverInk)
            place(.bottom, x: 4, bottom: 9.4) { Text(book.name).font(font(11, 500)).kerning(unit * 0.66).foregroundStyle(on) }
        case "photogram":
            let on = titleInk(at: CGPoint(x: 60, y: 190), preferred: .coverPaper)
            place(.bottomLeading, x: 7, bottom: 3.6) { Text(book.name).font(font(10.5, 500)).kerning(unit * 0.63).foregroundStyle(on) }
        case "plate":
            let on = titleInk(at: CGPoint(x: 60, y: 170), preferred: .coverInk)
            let countOn = titleInk(at: CGPoint(x: 30, y: 30), preferred: .coverInk)
            Text(verbatim: String(format: "%03d", book.count)).font(Font(Typeface.font(skin.fonts.mono, size: unit * 9.3, weight: 500, mono: true) as CTFont))
                .foregroundStyle(countOn).offset(x: unit * 11.3, y: unit * 16.5)
            place(.bottomLeading, x: 11.5, bottom: 14) { Text(book.name).font(font(13.5, 650)).foregroundStyle(on) }
        case "cloth":
            let on = titleInk(at: CGPoint(x: 60, y: 45), preferred: .coverPaper)
            let size: CGFloat = book.name.count > 8 ? 14 : 19
            Text(book.lines(room: 74 / size)).font(font(size, 800)).lineSpacing(0).lineLimit(3).foregroundStyle(on)
                .padding(.leading, unit * 16).padding(.trailing, unit * 8).padding(.top, unit * 13)
        case "block":
            let on = titleInk(at: CGPoint(x: 60, y: 175), preferred: .coverInk)
            Text(book.glyph).font(font(52, 800)).foregroundStyle(on).offset(x: unit * 9, y: unit * 6)
            place(.bottomLeading, x: 11, bottom: 10) { Text(book.name).font(font(15, 700)).foregroundStyle(on) }
        default:
            let on = titleInk(at: CGPoint(x: 60, y: 175), preferred: .coverInk)
            Text(book.glyph).font(font(50, 800)).foregroundStyle(color).offset(x: unit * 12, y: unit * 15)
            place(.bottomLeading, x: 13, bottom: 12) { Text(book.name).font(font(11.5, 600)).foregroundStyle(on) }
        }
    }

    /// 按封面矢量数据算出标题落点处的真实底色，并保证书名与底色对比度不低于 4.5（完全不看主题名）。
    private func titleInk(at point: CGPoint, preferred: Skin.Use) -> Color {
        let palette = isDark ? skin.dark : skin.light
        let covers = isDark ? skin.coversDark : skin.covers
        let c = CoverContrast.RGB(hex: covers[book.color % covers.count])
        let paper = CoverContrast.RGB(hex: palette[Skin.Use.coverPaper.rawValue])
        let ink = CoverContrast.RGB(hex: palette[Skin.Use.coverInk.rawValue])
        let lamp = CoverContrast.RGB(hex: palette[Skin.Use.lamp.rawValue])
        let page = CoverContrast.RGB(hex: palette[Skin.Use.page.rawValue])
        let ground = CoverContrast.ground(shapes: shapes, at: point, cover: c, paper: paper, ink: ink, lamp: lamp, page: page)
        let first = preferred == .coverPaper ? paper : ink
        let second = preferred == .coverPaper ? ink : paper
        let chosen = CoverContrast.readable(on: ground, preferred: first, fallback: second)
        return Color(red: chosen.r, green: chosen.g, blue: chosen.b)
    }

    private func font(_ size: CGFloat, _ weight: CGFloat) -> Font {
        Font(Typeface.font(skin.fonts.heading, size: unit * size, weight: weight) as CTFont)
    }

    private func place(_ corner: Alignment, x: CGFloat, bottom: CGFloat, @ViewBuilder _ words: () -> some View) -> some View {
        words().lineLimit(1).minimumScaleFactor(0.7)
            .padding(.horizontal, unit * x).padding(.bottom, unit * bottom)
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: corner)
    }
}

/// 纯按矢量路径与调色板数据计算封面任意位置的底色及满足 WCAG 4.5 对比度的字色。
enum CoverContrast {
    struct RGB: Equatable, Sendable {
        var r: Double
        var g: Double
        var b: Double

        static let black = RGB(r: 0, g: 0, b: 0)
        static let white = RGB(r: 1, g: 1, b: 1)

        init(r: Double, g: Double, b: Double) {
            self.r = min(1, max(0, r))
            self.g = min(1, max(0, g))
            self.b = min(1, max(0, b))
        }

        init(hex: String?) {
            var digits = String((hex ?? "").drop { $0 == "#" })
            if digits.count == 3 { digits = digits.map { "\($0)\($0)" }.joined() }
            if digits.count == 6, let v = UInt32(digits, radix: 16) {
                self.init(
                    r: Double((v >> 16) & 0xFF) / 255.0,
                    g: Double((v >> 8) & 0xFF) / 255.0,
                    b: Double(v & 0xFF) / 255.0
                )
            } else {
                self.init(r: 1, g: 0, b: 1)
            }
        }

        func mixed(with other: RGB, by share: Double) -> RGB {
            let s = min(1, max(0, share))
            return RGB(r: r + (other.r - r) * s, g: g + (other.g - g) * s, b: b + (other.b - b) * s)
        }

        var luminance: Double {
            func linear(_ v: Double) -> Double {
                v <= 0.04045 ? v / 12.92 : pow((v + 0.055) / 1.055, 2.4)
            }
            return 0.2126 * linear(r) + 0.7152 * linear(g) + 0.0722 * linear(b)
        }

        func contrast(with other: RGB) -> Double {
            let l1 = luminance + 0.05
            let l2 = other.luminance + 0.05
            return max(l1, l2) / min(l1, l2)
        }
    }

    static func ground(
        shapes: [CoverArt.Shape],
        at point: CGPoint,
        cover: RGB,
        paper: RGB,
        ink: RGB,
        lamp: RGB,
        page: RGB
    ) -> RGB {
        var acc = page
        for shape in shapes {
            let mark = shape.mark
            guard let fill = mark.fill else { continue }
            let eo = mark.evenOdd ?? false
            if let clip = shape.clip, !clip.cgPath.contains(point, using: .winding) { continue }
            guard shape.path.cgPath.contains(point, using: eo ? .evenOdd : .winding) else { continue }
            if fill == "burn" {
                let dist = hypot(point.x - 75, point.y - 92) / 143.0
                if dist > 0.62 {
                    let t = min(1, (dist - 0.62) / (1 - 0.62))
                    acc = acc.mixed(with: .black, by: 0.26 * t)
                }
                continue
            }
            let base: RGB = switch fill {
            case "c": cover
            case "paper": paper
            case "ink": ink
            case "lamp": lamp
            case "glaze": paper.mixed(with: cover, by: 0.38)
            case "paperLight": paper.mixed(with: .white, by: 0.22)
            default: RGB(hex: fill)
            }
            acc = acc.mixed(with: base, by: mark.fillAlpha ?? 1.0)
        }
        return acc
    }

    /// 按封面画法返回标题中心落点及首选字色槽位（只看画法位置，不看主题名）。
    @MainActor
    static func titleSpot(for style: String) -> (point: CGPoint, preferred: Skin.Use) {
        switch style {
        case "thread": (CGPoint(x: 30, y: 80), .coverInk)
        case "exercise": (CGPoint(x: 75, y: 70), .coverInk)
        case "glaze": (CGPoint(x: 75, y: 182), .coverInk)
        case "photogram": (CGPoint(x: 60, y: 190), .coverPaper)
        case "plate": (CGPoint(x: 60, y: 170), .coverInk)
        case "cloth": (CGPoint(x: 60, y: 45), .coverPaper)
        case "block": (CGPoint(x: 60, y: 175), .coverInk)
        default: (CGPoint(x: 60, y: 175), .coverInk)
        }
    }

    @MainActor
    static func titlePair(skin: Skin, style: String, index: Int, isDark: Bool) -> (fg: RGB, bg: RGB) {
        let spot = titleSpot(for: style)
        let shapes = CoverArt.shapes(style, index)
        let palette = isDark ? skin.dark : skin.light
        let covers = isDark ? skin.coversDark : skin.covers
        let c = RGB(hex: covers[index % covers.count])
        let paper = RGB(hex: palette[Skin.Use.coverPaper.rawValue])
        let ink = RGB(hex: palette[Skin.Use.coverInk.rawValue])
        let lamp = RGB(hex: palette[Skin.Use.lamp.rawValue])
        let page = RGB(hex: palette[Skin.Use.page.rawValue])
        let bg = ground(shapes: shapes, at: spot.point, cover: c, paper: paper, ink: ink, lamp: lamp, page: page)
        let first = spot.preferred == .coverPaper ? paper : ink
        let second = spot.preferred == .coverPaper ? ink : paper
        let fg = readable(on: bg, preferred: first, fallback: second)
        return (fg, bg)
    }

    /// 保证返回字色与 `ground` 的对比度 >= 4.5。
    static func readable(on ground: RGB, preferred: RGB, fallback: RGB, minimum: Double = 4.5) -> RGB {
        if preferred.contrast(with: ground) >= minimum { return preferred }
        if fallback.contrast(with: ground) >= minimum { return fallback }
        let start = preferred.contrast(with: ground) >= fallback.contrast(with: ground) ? preferred : fallback
        let pole: RGB = RGB.white.contrast(with: ground) >= RGB.black.contrast(with: ground) ? .white : .black
        var lo = 0.0, hi = 1.0
        for _ in 0..<16 {
            let mid = (lo + hi) * 0.5
            if start.mixed(with: pole, by: mid).contrast(with: ground) >= minimum {
                hi = mid
            } else {
                lo = mid
            }
        }
        return start.mixed(with: pole, by: hi)
    }
}
