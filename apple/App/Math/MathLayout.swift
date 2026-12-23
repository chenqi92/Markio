import CoreText
import Foundation
import MarkioText

/// 把公式的语法树排成一块，规则是 TeX 的那一套，尺寸照数学字体里的表。
struct MathLayout {
    /// 夹在公式里的汉字用正文的字体。
    let words: (CGFloat, MathNode.Voice) -> CTFont
    private let fonts: [MathFont]

    private struct Way {
        var style: MathNode.Style
        /// 分母、根号里面的上标抬得低一点。
        var isCramped = false

        var script: Way { Way(style: style.rawValue < 2 ? .script : .tiny, isCramped: isCramped) }
        var lower: Way { Way(style: style.rawValue < 2 ? .script : .tiny, isCramped: true) }
        var cramped: Way { Way(style: style, isCramped: true) }
        var inside: Way { Way(style: MathNode.Style(rawValue: min(3, style.rawValue + 1)) ?? .tiny, isCramped: isCramped) }
        var isDisplay: Bool { style == .display }
    }

    init(size: CGFloat, words: @escaping (CGFloat, MathNode.Voice) -> CTFont) {
        let base = MathFont(size)
        self.words = words
        fonts = [base, base, base.scaled(base.scriptScale), base.scaled(base.tinyScale)]
    }

    func picture(_ formula: Formula, isDisplay: Bool) -> MathPicture { MathPicture(box(formula.root, Way(style: isDisplay ? .display : .text))) }

    private func font(_ way: Way) -> MathFont { fonts[way.style.rawValue] }

    // MARK: 一样东西

    private func box(_ node: MathNode, _ way: Way) -> MathBox {
        switch node {
        case let .row(nodes): return row(nodes, way)
        case let .sign(text, role): return sign(text, role, way)
        case let .name(text, _): return line(text, font(way).font)
        case let .words(text, voice): return line(text, words(font(way).size, voice))
        case let .space(width): return MathBox(width: width * font(way).size)
        case let .fraction(top, bottom, hasLine, style):
            return fraction(top, bottom, hasLine, style.map { Way(style: way.style.rawValue > 1 ? way.style : $0, isCramped: way.isCramped) } ?? way)
        case let .root(inside, index): return root(inside, index, way)
        case let .scripts(base, below, above, isLimits): return scripts(base, below, above, isLimits, way)
        case let .fenced(parts, left, middles, right): return fenced(parts, left, middles, right, way)
        case let .sized(text, height, _): return delimiter(text, height * font(way).size, way)
        case let .accent(base, mark, isWide, isBelow): return accent(base, mark, isWide, isBelow, way)
        case let .arrow(mark, above, below): return arrow(mark, above, below, way)
        case let .grid(rows, sides, isTight, isDisplay): return grid(rows, sides, isTight, isDisplay, way)
        case let .styled(style, inside): return box(inside, Way(style: style, isCramped: way.isCramped))
        case let .roled(inside, _): return box(inside, way)
        case let .phantom(inside):
            var own = box(inside, way)
            own.inks = []
            return own
        case let .boxed(inside):
            let own = box(inside, way), pad = font(way).size * 0.3, thick = font(way)[.fractionRuleThickness]
            var out = MathBox(width: own.width + 2 * pad)
            out.add(own, x: pad)
            (out.ascent, out.descent) = (own.ascent + pad, own.descent + pad)
            out.inks.append((CGPoint(x: 0, y: -out.descent), .frame(CGSize(width: out.width, height: out.height), width: thick)))
            return out
        case let .cancelled(inside):
            var own = box(inside, way)
            own.inks.append((.zero, .stroke(from: CGPoint(x: 0, y: -own.descent), to: CGPoint(x: own.width, y: own.ascent), width: font(way)[.fractionRuleThickness])))
            return own
        }
    }

    private func line(_ text: String, _ font: CTFont) -> MathBox {
        let line = CTLineCreateWithAttributedString(NSAttributedString(string: text, attributes: [.init(kCTFontAttributeName as String): font, .init(kCTForegroundColorFromContextAttributeName as String): true]))
        var (ascent, descent) = (CGFloat.zero, CGFloat.zero)
        let width = CTLineGetTypographicBounds(line, &ascent, &descent, nil), ink = CTLineGetBoundsWithOptions(line, .useGlyphPathBounds)
        return MathBox(width: width, ascent: max(0, ink.isNull ? 0 : ink.maxY), descent: max(0, ink.isNull ? 0 : -ink.minY), inks: [(.zero, .line(line))])
    }

    private func glyph(_ glyph: CGGlyph, _ font: MathFont) -> MathBox {
        let ink = font.bounds(glyph)
        var out = MathBox(width: font.advance(glyph), ascent: max(0, ink.maxY), descent: max(0, -ink.minY), italic: font.italic(glyph), peak: font.attachment(glyph), isGlyph: true)
        out.inks = [(.zero, .glyph(glyph, font.font))]
        return out
    }

    private func sign(_ text: String, _ role: MathNode.Role, _ way: Way) -> MathBox {
        let font = font(way), scalars = Array(text.unicodeScalars)
        guard let first = scalars.first, let own = font.glyph(first) else { return line(text, words(font.size, .plain)) }
        if scalars.count > 1 {
            // `10`、`′′`、画了斜线的，一个挨一个；叠在前一个字上的不占地方。
            guard scalars.allSatisfy({ font.glyph($0) != nil }) else { return line(text, words(font.size, .plain)) }
            return .row(scalars.map { glyph(font.glyph($0)!, font) })
        }
        guard role == .large else { return glyph(own, font) }
        // 大号的求和、积分，中间对着分数线那么高。
        let tall = way.isDisplay ? font.variants(own, isVertical: true).first { $0.size >= font.displayHeight }?.glyph ?? font.variants(own, isVertical: true).last?.glyph : nil
        let ink = glyph(tall ?? own, font), lift = font[.axisHeight] - (ink.ascent - ink.descent) / 2
        var out = MathBox(width: ink.width, italic: ink.italic)
        out.add(ink, x: 0, y: lift)
        return out
    }

    // MARK: 一串

    private func role(_ node: MathNode) -> MathNode.Role? {
        switch node {
        case let .sign(_, role), let .roled(_, role), let .sized(_, _, role): role
        case .name: .large
        case .space: nil
        case .fenced: .inner
        case .fraction: .inner
        case .arrow: .relation
        case let .scripts(base, _, _, _): role(base)
        case let .accent(base, mark, _, _): mark == "⏞" || mark == "⏟" ? role(base) : .ordinary
        default: .ordinary
        }
    }

    /// 两样东西挨着空多少，单位是 1/18 字宽。负的表示写在上下标里就不空。
    private static let gaps: [[Int]] = [
        //   ord lrg bin rel opn cls pct inr
        [0, 3, -4, -5, 0, 0, 0, -3], [3, 3, 0, -5, 0, 0, 0, -3], [-4, -4, 0, 0, -4, 0, 0, -4], [-5, -5, 0, 0, -5, 0, 0, -5],
        [0, 0, 0, 0, 0, 0, 0, 0], [0, 3, -4, -5, 0, 0, 0, -3], [-3, -3, 0, -3, -3, -3, -3, -3], [-3, 3, -4, -5, -3, 0, -3, -3],
    ]

    private func row(_ nodes: [MathNode], _ way: Way) -> MathBox {
        var roles = nodes.map(role), last: Int?
        for at in roles.indices {
            guard let own = roles[at] else { continue }
            let before = last.flatMap { roles[$0] }
            // 前面没有东西可减的减号，是负号。
            if own == .binary, before == nil || [.binary, .large, .relation, .opening, .punctuation].contains(before!) { roles[at] = .ordinary }
            if let last, roles[last] == .binary, [.relation, .closing, .punctuation].contains(own) { roles[last] = .ordinary }
            last = at
        }
        if let last, roles[last] == .binary { roles[last] = .ordinary }
        var out: [MathBox] = [], before: MathNode.Role?
        for (node, role) in zip(nodes, roles) {
            if let role, let before {
                let gap = Self.gaps[before.rawValue][role.rawValue]
                if gap > 0 || gap < 0 && way.style.rawValue < 2 { out.append(MathBox(width: CGFloat(abs(gap)) / 18 * font(way).size)) }
            }
            out.append(box(node, way))
            if let role { before = role }
        }
        return .row(out)
    }

    // MARK: 上下标

    private func scripts(_ base: MathNode, _ below: MathNode?, _ above: MathNode?, _ isLimits: Bool, _ way: Way) -> MathBox {
        let own = box(base, way), font = font(way)
        let isStacked = isLimits && (way.isDisplay || { if case .sign(_, .large) = base { false } else if case .name = base { false } else { true } }())
        if isStacked { return limits(own, below, above, way) }
        let (low, high) = (below.map { box($0, way.lower) }, above.map { box($0, way.script) })
        var up = font[way.isCramped ? .superscriptShiftUpCramped : .superscriptShiftUp], down = font[.subscriptShiftDown]
        if !own.isGlyph {
            up = max(up, own.ascent - font[.superscriptBaselineDropMax])
            down = max(down, own.descent + font[.subscriptBaselineDropMin])
        }
        if let high { up = max(up, high.descent + font[.superscriptBottomMin]) }
        if let low { down = max(down, low.ascent - font[.subscriptTopMax]) }
        if let low, let high {
            let gap = up - high.descent - (low.ascent - down)
            if gap < font[.subSuperscriptGapMin] {
                down += font[.subSuperscriptGapMin] - gap
                let lift = font[.superscriptBottomMaxWithSubscript] - (up - high.descent)
                if lift > 0 { (up, down) = (up + lift, down - lift) }
            }
        }
        // 一撇本来就画在上面，不再往上抬。
        var out = own
        let isSlanted = { if case .sign(_, .large) = base { true } else { false } }()
        if let low { out.add(low, x: own.width - (isSlanted ? own.italic : 0), y: -down) }
        if let high { out.add(high, x: own.width + (isSlanted ? 0 : own.italic), y: up) }
        out.width = own.width + max((low?.width ?? 0) - (isSlanted ? own.italic : 0), high.map { $0.width + (isSlanted ? 0 : own.italic) } ?? 0) + font[.spaceAfterScript]
        (out.italic, out.peak, out.isGlyph) = (0, nil, false)
        return out
    }

    private func limits(_ own: MathBox, _ below: MathNode?, _ above: MathNode?, _ way: Way) -> MathBox {
        let font = font(way), (low, high) = (below.map { box($0, way.lower) }, above.map { box($0, way.script) })
        let width = max(own.width, low?.width ?? 0, high?.width ?? 0)
        var out = MathBox(width: width)
        out.add(own, x: (width - own.width) / 2)
        if let high {
            let rise = own.ascent + max(font[.upperLimitGapMin] + high.descent, font[.upperLimitBaselineRiseMin])
            out.add(high, x: (width - high.width) / 2 + own.italic / 2, y: rise)
        }
        if let low {
            let drop = own.descent + max(font[.lowerLimitGapMin] + low.ascent, font[.lowerLimitBaselineDropMin])
            out.add(low, x: (width - low.width) / 2 - own.italic / 2, y: -drop)
        }
        return out
    }

    // MARK: 分数和根号

    private func fraction(_ top: MathNode, _ bottom: MathNode, _ hasLine: Bool, _ way: Way) -> MathBox {
        let font = font(way), isDisplay = way.isDisplay, thick = hasLine ? font[.fractionRuleThickness] : 0, axis = font[.axisHeight]
        let (over, under) = (box(top, way.inside), box(bottom, way.inside.cramped))
        var up = font[hasLine ? isDisplay ? .fractionNumeratorDisplayStyleShiftUp : .fractionNumeratorShiftUp : isDisplay ? .stackTopDisplayStyleShiftUp : .stackTopShiftUp]
        var down = font[hasLine ? isDisplay ? .fractionDenominatorDisplayStyleShiftDown : .fractionDenominatorShiftDown : isDisplay ? .stackBottomDisplayStyleShiftDown : .stackBottomShiftDown]
        if hasLine {
            up = max(up, axis + thick / 2 + font[isDisplay ? .fractionNumDisplayStyleGapMin : .fractionNumeratorGapMin] + over.descent)
            down = max(down, under.ascent + font[isDisplay ? .fractionDenomDisplayStyleGapMin : .fractionDenominatorGapMin] - axis + thick / 2)
        } else {
            let short = font[isDisplay ? .stackDisplayStyleGapMin : .stackGapMin] - (up - over.descent - under.ascent + down)
            if short > 0 { (up, down) = (up + short / 2, down + short / 2) }
        }
        let side = font.size * 0.12, width = max(over.width, under.width) + (hasLine ? font.size * 0.1 : 0)
        var out = MathBox(width: width + 2 * side)
        out.add(over, x: side + (width - over.width) / 2, y: up)
        out.add(under, x: side + (width - under.width) / 2, y: -down)
        if hasLine { out.rule(x: side, y: axis - thick / 2, width: width, height: thick) }
        return out
    }

    private func root(_ inside: MathNode, _ index: MathNode?, _ way: Way) -> MathBox {
        let font = font(way), own = box(inside, way.cramped), thick = font[.radicalRuleThickness]
        var gap = font[way.isDisplay ? .radicalDisplayStyleVerticalGap : .radicalVerticalGap]
        let sign = stretched("√", to: own.height + gap + thick, font, isVertical: true)
        let slack = sign.height - thick - own.height - gap
        if slack > 0 { gap += slack / 2 }
        let top = own.ascent + gap + thick
        var out = MathBox(), x: CGFloat = 0
        if let index {
            let degree = box(index, Way(style: .tiny))
            x = max(0, font[.radicalKernBeforeDegree] + degree.width + font[.radicalKernAfterDegree])
            out.add(degree, x: max(0, font[.radicalKernBeforeDegree]), y: top - sign.height + font.degreeRaise * sign.height + degree.descent)
        }
        out.add(sign, x: x, y: top - sign.ascent)
        out.rule(x: x + sign.width, y: top - thick, width: own.width + font.size * 0.06, height: thick)
        out.add(own, x: x + sign.width)
        out.width = x + sign.width + own.width + font.size * 0.1
        out.ascent = max(out.ascent, top + font[.radicalExtraAscender])
        return out
    }

    // MARK: 会长高、变宽的

    /// 照着要的大小挑一个现成的，再大就一段段拼。
    private func stretched(_ text: String, to size: CGFloat, _ font: MathFont, isVertical: Bool) -> MathBox {
        guard let scalar = text.unicodeScalars.first, let own = font.glyph(scalar) else { return line(text, words(font.size, .plain)) }
        let natural = glyph(own, font), extent = { (box: MathBox) in isVertical ? box.height : box.width }
        if extent(natural) >= size { return natural }
        let variants = font.variants(own, isVertical: isVertical)
        if let enough = variants.first(where: { $0.size >= size }) { return glyph(enough.glyph, font) }
        let parts = font.parts(own, isVertical: isVertical)
        guard !parts.isEmpty else { return variants.last.map { glyph($0.glyph, font) } ?? natural }
        return assembled(parts, to: size, font, isVertical: isVertical)
    }

    private func assembled(_ parts: [MathFont.Part], to size: CGFloat, _ font: MathFont, isVertical: Bool) -> MathBox {
        var (all, count) = (parts, 1)
        let least = { (all: [MathFont.Part]) in all.map { CGFloat($0.full) * font.unit }.reduce(0, +) - CGFloat(all.count - 1) * font.overlap }
        while least(all) < size, count < 200, parts.contains(where: \.isExtender) {
            count += 1
            all = parts.flatMap { Array(repeating: $0, count: $0.isExtender ? count : 1) }
        }
        // 拼得太长就多叠一点。
        let joints = max(1, all.count - 1), extra = max(0, least(all) - size) / CGFloat(joints)
        var out = MathBox(), at: CGFloat = 0
        for (index, part) in all.enumerated() {
            if index > 0 {
                let most = CGFloat(min(all[index - 1].end, part.start)) * font.unit
                at -= min(max(font.overlap, most), font.overlap + extra)
            }
            let ink = font.bounds(part.glyph)
            out.inks.append((isVertical ? CGPoint(x: 0, y: at - ink.minY) : CGPoint(x: at, y: 0), .glyph(part.glyph, font.font)))
            if isVertical { out.width = max(out.width, font.advance(part.glyph)) } else {
                (out.ascent, out.descent) = (max(out.ascent, ink.maxY), max(out.descent, -ink.minY))
            }
            at += CGFloat(part.full) * font.unit
        }
        if isVertical { out.ascent = at } else { out.width = at }
        return out
    }

    /// 上下对着分数线那么高的括号。
    private func delimiter(_ text: String, _ height: CGFloat, _ way: Way) -> MathBox {
        guard !text.isEmpty else { return MathBox(width: font(way).size * 0.1) }
        let font = font(way), own = stretched(text, to: height, font, isVertical: true)
        var out = MathBox(width: own.width)
        out.add(own, x: 0, y: font[.axisHeight] - (own.ascent - own.descent) / 2)
        return out
    }

    private func fenced(_ parts: [MathNode], _ left: String, _ middles: [String], _ right: String, _ way: Way) -> MathBox {
        let boxes = parts.map { box($0, way) }, axis = font(way)[.axisHeight]
        let reach = boxes.map { max($0.ascent - axis, $0.descent + axis) }.max() ?? 0
        // 和 TeX 一样，差一点点就不再长一级。
        let height = max(2 * reach * 0.901, 2 * reach - font(way).size * 0.5)
        var out = [delimiter(left, height, way)]
        for (index, own) in boxes.enumerated() {
            if index > 0 { out += [MathBox(width: font(way).size * 0.17), delimiter(middles[index - 1], height, way), MathBox(width: font(way).size * 0.17)] }
            out.append(own)
        }
        return .row(out + [delimiter(right, height, way)])
    }

    // MARK: 帽子、横线、长箭头

    private static let combining: [String: Unicode.Scalar] = [
        "^": "\u{302}", "ˇ": "\u{30C}", "˘": "\u{306}", "´": "\u{301}", "`": "\u{300}", "~": "\u{303}", "‾": "\u{304}", "→": "\u{20D7}", "˙": "\u{307}", "¨": "\u{308}",
        "⃛": "\u{20DB}", "˚": "\u{30A}", "←": "\u{20D6}", "↔": "\u{20E1}",
    ]

    private func accent(_ base: MathNode, _ mark: String, _ isWide: Bool, _ isBelow: Bool, _ way: Way) -> MathBox {
        let font = font(way), own = box(base, isBelow ? way : way.cramped)
        var out = own
        (out.isGlyph, out.italic, out.peak) = (false, 0, nil)
        if isWide, mark == "‾" || mark == "_" {
            let (gap, thick) = isBelow ? (font[.underbarVerticalGap], font[.underbarRuleThickness]) : (font[.overbarVerticalGap], font[.overbarRuleThickness])
            out.rule(x: 0, y: isBelow ? -own.descent - gap - thick : own.ascent + gap, width: own.width, height: thick)
            if isBelow { out.descent += font[.underbarExtraDescender] } else { out.ascent += font[.overbarExtraAscender] }
            return out
        }
        let isHat = mark == "^" || mark == "~"
        if isWide, !isHat {
            // 大括号、长箭头，跟着内容变宽。
            let cap = stretched(mark, to: own.width, font, isVertical: false), gap = font.size * 0.08, width = max(own.width, cap.width)
            var wide = MathBox(width: width)
            wide.add(own, x: (width - own.width) / 2)
            wide.add(cap, x: (width - cap.width) / 2, y: isBelow ? -own.descent - gap - cap.ascent : own.ascent + gap + cap.descent)
            return wide
        }
        guard let scalar = Self.combining[mark], let glyph = font.glyph(scalar) else { return own }
        let cap = isWide ? stretched(String(scalar), to: own.width, font, isVertical: false) : self.glyph(glyph, font)
        // 帽子的字身往左探，照字里标好的点对齐。
        let ink = { () -> CGFloat in
            guard case let .glyph(glyph, _)? = cap.inks.first?.ink else { return cap.width / 2 }
            return font.attachment(glyph) ?? font.bounds(glyph).midX
        }()
        let peak = own.isGlyph ? own.peak ?? (own.width + own.italic) / 2 : own.width / 2
        out.add(cap, x: peak - ink, y: max(0, own.ascent - font[.accentBaseHeight]))
        return out
    }

    private func arrow(_ mark: String, _ above: MathNode, _ below: MathNode?, _ way: Way) -> MathBox {
        let font = font(way), (high, low) = (box(above, way.script), below.map { box($0, way.lower) })
        let width = max(high.width, low?.width ?? 0) + font.size, own = stretched(mark, to: width, font, isVertical: false)
        var out = MathBox(width: max(own.width, width))
        let gap = font.size * 0.12
        out.add(own, x: (out.width - own.width) / 2)
        out.add(high, x: (out.width - high.width) / 2, y: own.ascent + gap + high.descent)
        if let low { out.add(low, x: (out.width - low.width) / 2, y: -own.descent - gap - low.ascent) }
        return out
    }

    // MARK: 矩阵、对齐

    private func grid(_ rows: [[MathNode]], _ sides: [MathNode.Side], _ isTight: Bool, _ isDisplay: Bool, _ way: Way) -> MathBox {
        let way = isTight ? way.script : isDisplay ? Way(style: .display, isCramped: way.isCramped) : Way(style: way.isDisplay ? .text : way.style, isCramped: way.isCramped)
        let font = font(way), cells = rows.map { row in
            row.enumerated().map { index, cell in
                // 对齐的等号写在一列的开头，前面照样要空开。
                if isDisplay, index % 2 == 1, case let .row(nodes) = cell { return box(.row([.words("", .plain)] + nodes), way) }
                return box(isDisplay && index % 2 == 1 ? .row([.words("", .plain), cell]) : cell, way)
            }
        }
        let count = cells.map(\.count).max() ?? 0
        guard count > 0 else { return MathBox() }
        let widths = (0..<count).map { column in cells.map { column < $0.count ? $0[column].width : 0 }.max() ?? 0 }
        let isPaired = isDisplay && sides.count == 2
        let gaps = (0..<count).map { column -> CGFloat in column == 0 ? 0 : isPaired ? column % 2 == 1 ? 0 : font.size * 2 : font.size * (isTight ? 0.5 : 1) }
        let (tall, deep, between) = (font.size * (isTight ? 0.7 : 0.85), font.size * (isTight ? 0.2 : 0.35), font.size * (isTight ? 0.12 : isDisplay ? 0.35 : 0.2))
        var lines: [(y: CGFloat, cells: [MathBox])] = [], y: CGFloat = 0, bottom: CGFloat = 0
        for (index, line) in cells.enumerated() {
            let (up, down) = (max(tall, line.map(\.ascent).max() ?? 0), max(deep, line.map(\.descent).max() ?? 0))
            y -= index == 0 ? up : bottom + between + up
            bottom = down
            lines.append((y, line))
        }
        let height = -(y - bottom), lift = height / 2 + font[.axisHeight]
        var out = MathBox()
        for line in lines {
            var x: CGFloat = 0
            for (column, cell) in line.cells.enumerated() {
                x += gaps[column]
                let slack = widths[column] - cell.width
                let shift: CGFloat = switch sides[column % sides.count] {
                case .leading: 0
                case .center: slack / 2
                case .trailing: slack
                }
                out.add(cell, x: x + shift, y: line.y + lift)
                x += widths[column]
            }
        }
        out.width = widths.reduce(0, +) + gaps.reduce(0, +)
        (out.ascent, out.descent) = (max(out.ascent, lift), max(out.descent, height - lift))
        return out
    }
}
