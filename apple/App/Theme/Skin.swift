import SwiftUI

#if os(macOS)
typealias PlatformColor = NSColor
typealias PlatformFont = NSFont
typealias PlatformImage = NSImage
typealias PlatformView = NSView
typealias PlatformBezier = NSBezierPath
typealias PlatformEdits = NSTextStorageEditActions
#else
typealias PlatformColor = UIColor
typealias PlatformFont = UIFont
typealias PlatformImage = UIImage
typealias PlatformView = UIView
typealias PlatformBezier = UIBezierPath
typealias PlatformEdits = NSTextStorage.EditActions
#endif

/// 一套主题。数据来自 `design/themes`，各平台读同一份，这里只负责变成系统的颜色和字体。
///
/// 代码里不许出现某套主题的名字：组件只认位置和取值，加一套主题不用改代码。
struct Skin: Decodable, Identifiable, Equatable {
    let id: String
    let name: String
    /// 挑主题的时候排在第几个。
    let order: Int
    let fonts: Fonts
    let type: Metrics
    let chrome: Chrome
    let shape: Shape
    let covers: [String]
    let coversDark: [String]
    let slots: Slots
    let light: [String: String]
    let dark: [String: String]

    struct Fonts: Decodable, Equatable {
        let text, heading, ui, mono: [String]
    }

    struct Metrics: Decodable, Equatable {
        let size, leading, measure, headingWeight, titleSize, tracking, rowSize: CGFloat
    }

    struct Chrome: Decodable, Equatable {
        let line, row: CGFloat
    }

    struct Shape: Decodable, Equatable {
        let radius, radiusLarge, control: CGFloat
    }

    struct Slots: Decodable, Equatable {
        let surface, title, quote, need, link, table, cover, image, bar, list, msg, note, tint, digits: String
    }

    static let all: [Skin] = {
        let folder = Bundle.main.url(forResource: "themes", withExtension: nil)
        let files = folder.flatMap { try? FileManager.default.contentsOfDirectory(at: $0, includingPropertiesForKeys: nil) }
        let decoder = JSONDecoder()
        let skins = (files ?? []).compactMap { try? decoder.decode(Skin.self, from: Data(contentsOf: $0)) }
        return skins.sorted { $0.order < $1.order }
    }()

    /// 第一次打开用的那一套。
    static let first = "native"
    static var standard: Skin { all[0] }
    static func named(_ id: String) -> Skin { all.first { $0.id == id } ?? standard }

    static func == (a: Skin, b: Skin) -> Bool { a.id == b.id }

    /// 颜色只按用途叫，不按色相叫。
    enum Use: String, CaseIterable {
        case desk, bar, barInk, barInk2, side, sideInk, sideInk2, sideLine, sideWash, sideWashInk
        case list, page, raised, sunk, ink, ink2, ink3, heading, line, edge, rule
        case accent, onAccent, link, wash, washInk, mark, sel, syn, need, onNeed, needWash, lamp, ok, bad
        case coverPaper, coverInk, k1, k2, k3, k4, k5
    }

    /// 每套主题的颜色只造一次。跟着明暗换的颜色，另造一个就算另一种，几千行字各拿一个，比起来每一行都像是变过。
    private static let palettes = Dictionary(uniqueKeysWithValues: all.map { ($0.id, $0.palette()) })

    private func palette() -> [Use: PlatformColor] {
        Dictionary(uniqueKeysWithValues: Use.allCases.map {
            ($0, PlatformColor(light: PlatformColor(hex: light[$0.rawValue]), dark: PlatformColor(hex: dark[$0.rawValue])))
        })
    }

    /// 按用途取色，跟着明暗自动换。
    func platformColor(_ use: Use) -> PlatformColor { (Self.palettes[id] ?? palette())[use]! }

    func color(_ use: Use) -> Color { Color(platformColor(use)) }
    var lineWidth: CGFloat { chrome.line }

    /// 第几个文集用哪种封皮颜色。
    func coverColor(_ index: Int) -> PlatformColor {
        PlatformColor(light: PlatformColor(hex: covers[index % covers.count]), dark: PlatformColor(hex: coversDark[index % coversDark.count]))
    }
}

extension PlatformColor {
    /// 主题文件里写坏了的颜色显示成洋红，一眼看得见，不悄悄退回黑色。
    convenience init(hex: String?) {
        let digits = (hex ?? "").drop { $0 == "#" }
        let value = digits.count == 6 ? UInt32(digits, radix: 16) ?? 0xFF00FF : 0xFF00FF
        let part = { (shift: UInt32) in CGFloat((value >> shift) & 0xFF) / 255 }
        self.init(red: part(16), green: part(8), blue: part(0), alpha: 1)
    }

    convenience init(light: PlatformColor, dark: PlatformColor) {
        #if os(macOS)
        self.init(name: nil) { $0.bestMatch(from: [.aqua, .darkAqua]) == .darkAqua ? dark : light }
        #else
        self.init { $0.userInterfaceStyle == .dark ? dark : light }
        #endif
    }
}

extension Color {
    init(_ color: PlatformColor) {
        #if os(macOS)
        self.init(nsColor: color)
        #else
        self.init(uiColor: color)
        #endif
    }
}

extension EnvironmentValues {
    @Entry var skin: Skin = .standard
}
