import CoreText
import Foundation

/// 数学字体里那张专门的表：上下标抬多高、分数线多粗、括号怎么一段段拼长。
///
/// 两个系统都自带 STIX Two Math，不用另外带字体。
final class MathFont: @unchecked Sendable {
    static let name = "STIXTwoMath-Regular"

    /// 按字体单位存着，用的时候乘上字号。
    enum Constant: Int {
        case axisHeight = 1, accentBaseHeight = 2
        case subscriptShiftDown = 4, subscriptTopMax, subscriptBaselineDropMin, superscriptShiftUp, superscriptShiftUpCramped, superscriptBottomMin
        case superscriptBaselineDropMax, subSuperscriptGapMin, superscriptBottomMaxWithSubscript, spaceAfterScript
        case upperLimitGapMin, upperLimitBaselineRiseMin, lowerLimitGapMin, lowerLimitBaselineDropMin
        case stackTopShiftUp, stackTopDisplayStyleShiftUp, stackBottomShiftDown, stackBottomDisplayStyleShiftDown, stackGapMin, stackDisplayStyleGapMin
        case fractionNumeratorShiftUp = 28, fractionNumeratorDisplayStyleShiftUp, fractionDenominatorShiftDown, fractionDenominatorDisplayStyleShiftDown
        case fractionNumeratorGapMin, fractionNumDisplayStyleGapMin, fractionRuleThickness, fractionDenominatorGapMin, fractionDenomDisplayStyleGapMin
        case overbarVerticalGap = 39, overbarRuleThickness, overbarExtraAscender, underbarVerticalGap, underbarRuleThickness, underbarExtraDescender
        case radicalVerticalGap, radicalDisplayStyleVerticalGap, radicalRuleThickness, radicalExtraAscender, radicalKernBeforeDegree, radicalKernAfterDegree
    }

    /// 拼长括号用的一段。
    struct Part {
        var glyph: CGGlyph
        var start, end, full: Int
        var isExtender: Bool
    }

    private struct Construction {
        var variants: [(glyph: CGGlyph, size: Int)]
        var parts: [Part]
    }

    let size: CGFloat
    let font: CTFont
    let unit: CGFloat
    private let table: MathTable

    init(_ size: CGFloat) {
        self.size = size
        font = CTFontCreateWithName(Self.name as CFString, size, nil)
        unit = size / CGFloat(CTFontGetUnitsPerEm(font))
        table = MathTable.shared
    }

    func scaled(_ share: CGFloat) -> MathFont { MathFont(size * share) }

    subscript(_ constant: Constant) -> CGFloat { CGFloat(table.constant(constant.rawValue)) * unit }

    var scriptScale: CGFloat { CGFloat(table.header(0)) / 100 }
    var tinyScale: CGFloat { CGFloat(table.header(2)) / 100 }
    var displayHeight: CGFloat { CGFloat(table.header(6)) * unit }
    var degreeRaise: CGFloat { CGFloat(table.degreeRaise) / 100 }
    var overlap: CGFloat { CGFloat(table.minOverlap) * unit }

    func italic(_ glyph: CGGlyph) -> CGFloat { CGFloat(table.italics[glyph] ?? 0) * unit }

    /// 字母上面的帽子对着哪里。
    func attachment(_ glyph: CGGlyph) -> CGFloat? { table.accents[glyph].map { CGFloat($0) * unit } }

    func variants(_ glyph: CGGlyph, isVertical: Bool) -> [(glyph: CGGlyph, size: CGFloat)] {
        (isVertical ? table.vertical : table.horizontal)[glyph]?.variants.map { ($0.glyph, CGFloat($0.size) * unit) } ?? []
    }

    func parts(_ glyph: CGGlyph, isVertical: Bool) -> [Part] { (isVertical ? table.vertical : table.horizontal)[glyph]?.parts ?? [] }

    func glyph(_ scalar: Unicode.Scalar) -> CGGlyph? {
        let units = Array(String(scalar).utf16)
        var glyphs = [CGGlyph](repeating: 0, count: units.count)
        return CTFontGetGlyphsForCharacters(font, units, &glyphs, units.count) ? glyphs[0] : nil
    }

    func advance(_ glyph: CGGlyph) -> CGFloat {
        withUnsafePointer(to: glyph) { CTFontGetAdvancesForGlyphs(font, .horizontal, $0, nil, 1) }
    }

    func bounds(_ glyph: CGGlyph) -> CGRect {
        withUnsafePointer(to: glyph) { CTFontGetBoundingRectsForGlyphs(font, .horizontal, $0, nil, 1) }
    }

    // MARK: 读表

    private struct MathTable: @unchecked Sendable {
        static let shared = MathTable()

        private let data: [UInt8]
        private var constants = 0
        private(set) var minOverlap = 0
        private(set) var italics: [CGGlyph: Int] = [:]
        private(set) var accents: [CGGlyph: Int] = [:]
        private(set) var vertical: [CGGlyph: Construction] = [:]
        private(set) var horizontal: [CGGlyph: Construction] = [:]

        private init() {
            let font = CTFontCreateWithName(MathFont.name as CFString, 16, nil)
            data = (CTFontCopyTable(font, CTFontTableTag(kCTFontTableMATH), []) as Data?).map(Array.init) ?? []
            guard data.count > 10 else { return }
            constants = u16(4)
            let info = u16(6), variants = u16(8)
            italics = values(info + u16(info))
            accents = values(info + u16(info + 2))
            minOverlap = u16(variants)
            let (tall, wide, count) = (coverage(variants + u16(variants + 2)), coverage(variants + u16(variants + 4)), u16(variants + 6))
            for (index, glyph) in tall.enumerated() { vertical[glyph] = construction(variants + u16(variants + 10 + index * 2)) }
            for (index, glyph) in wide.enumerated() { horizontal[glyph] = construction(variants + u16(variants + 10 + (count + index) * 2)) }
        }

        private func u16(_ at: Int) -> Int { at + 1 < data.count ? Int(data[at]) << 8 | Int(data[at + 1]) : 0 }
        private func i16(_ at: Int) -> Int { Int(Int16(truncatingIfNeeded: u16(at))) }

        func header(_ at: Int) -> Int { at < 4 ? i16(constants + at) : u16(constants + at) }
        func constant(_ index: Int) -> Int { i16(constants + 8 + index * 4) }
        var degreeRaise: Int { i16(constants + 8 + 51 * 4) }

        private func coverage(_ at: Int) -> [CGGlyph] {
            let count = u16(at + 2)
            if u16(at) == 1 { return (0..<count).map { CGGlyph(u16(at + 4 + $0 * 2)) } }
            return (0..<count).flatMap { range -> [CGGlyph] in
                let (from, to) = (u16(at + 4 + range * 6), u16(at + 6 + range * 6))
                return from <= to ? (from...to).map { CGGlyph($0) } : []
            }
        }

        private func values(_ at: Int) -> [CGGlyph: Int] {
            let glyphs = coverage(at + u16(at))
            return Dictionary(uniqueKeysWithValues: glyphs.enumerated().map { ($1, i16(at + 4 + $0 * 4)) })
        }

        private func construction(_ at: Int) -> Construction {
            let variants = (0..<u16(at + 2)).map { (glyph: CGGlyph(u16(at + 4 + $0 * 4)), size: u16(at + 6 + $0 * 4)) }
            guard u16(at) > 0 else { return Construction(variants: variants, parts: []) }
            let assembly = at + u16(at)
            let parts = (0..<u16(assembly + 4)).map { index -> Part in
                let own = assembly + 6 + index * 10
                return Part(glyph: CGGlyph(u16(own)), start: u16(own + 2), end: u16(own + 4), full: u16(own + 6), isExtender: u16(own + 8) & 1 == 1)
            }
            return Construction(variants: variants, parts: parts)
        }
    }
}
