import Foundation

// MARK: - 数学字母表还原（将 U+1D400..U+1D7FF 数学变体字符还原为基础字形以便矢量与 OMML 绘制）

enum MathGlyphNormalizer {
    struct NormalizedScalar {
        var base: Unicode.Scalar
        var isItalic: Bool
        var isBold: Bool
    }

    static func normalize(_ text: String) -> [NormalizedScalar] {
        text.unicodeScalars.map(normalizeScalar)
    }

    static func plainString(_ text: String) -> String {
        var out = ""
        for item in normalize(text) {
            out.unicodeScalars.append(item.base)
        }
        return out
    }

    static func normalizeScalar(_ s: Unicode.Scalar) -> NormalizedScalar {
        let v = s.value
        // Mathematical Bold Capital / Small (1D400..1D433)
        if (0x1D400...0x1D419).contains(v) { return .init(base: Unicode.Scalar(0x41 + (v - 0x1D400))!, isItalic: false, isBold: true) }
        if (0x1D41A...0x1D433).contains(v) { return .init(base: Unicode.Scalar(0x61 + (v - 0x1D41A))!, isItalic: false, isBold: true) }
        // Mathematical Italic Capital / Small (1D434..1D467), h hole at 0x210E
        if (0x1D434...0x1D44D).contains(v) { return .init(base: Unicode.Scalar(0x41 + (v - 0x1D434))!, isItalic: true, isBold: false) }
        if (0x1D44E...0x1D467).contains(v) { return .init(base: Unicode.Scalar(0x61 + (v - 0x1D44E))!, isItalic: true, isBold: false) }
        if v == 0x210E { return .init(base: "h", isItalic: true, isBold: false) }
        // Mathematical Bold Italic (1D468..1D49B)
        if (0x1D468...0x1D481).contains(v) { return .init(base: Unicode.Scalar(0x41 + (v - 0x1D468))!, isItalic: true, isBold: true) }
        if (0x1D482...0x1D49B).contains(v) { return .init(base: Unicode.Scalar(0x61 + (v - 0x1D482))!, isItalic: true, isBold: true) }
        // Sans / Mono / Script / Double-struck digits & letters
        if (0x1D7CE...0x1D7D7).contains(v) { return .init(base: Unicode.Scalar(0x30 + (v - 0x1D7CE))!, isItalic: false, isBold: true) }
        if (0x1D7D8...0x1D7E1).contains(v) { return .init(base: Unicode.Scalar(0x30 + (v - 0x1D7D8))!, isItalic: false, isBold: false) }
        if (0x1D7E2...0x1D7EB).contains(v) { return .init(base: Unicode.Scalar(0x30 + (v - 0x1D7E2))!, isItalic: false, isBold: false) }
        if (0x1D7EC...0x1D7F5).contains(v) { return .init(base: Unicode.Scalar(0x30 + (v - 0x1D7EC))!, isItalic: false, isBold: true) }
        if (0x1D7F6...0x1D7FF).contains(v) { return .init(base: Unicode.Scalar(0x30 + (v - 0x1D7F6))!, isItalic: false, isBold: false) }
        // Mathematical Italic Greek Small (1D6FC..1D714) & Capital (1D6E2..1D6FA)
        if (0x1D6E2...0x1D6FA).contains(v), let g = Unicode.Scalar(0x0391 + (v - 0x1D6E2)) {
            return .init(base: g, isItalic: true, isBold: false)
        }
        if (0x1D6FC...0x1D714).contains(v), let g = Unicode.Scalar(0x03B1 + (v - 0x1D6FC)) {
            return .init(base: g, isItalic: true, isBold: false)
        }
        if v == 0x2212 { return .init(base: "-", isItalic: false, isBold: false) }
        return .init(base: s, isItalic: false, isBold: false)
    }
}

// MARK: - 公众号自包含矢量 `<path>` 公式 SVG 写出器（无 `<text>`/`<defs>`/`<use>`/`class`/`id`/`<style>`）

public enum FormulaSvgWriter {
    private struct Box {
        var width: Double
        var ascent: Double
        var descent: Double
        var paths: [String]
        var height: Double { ascent + descent }
    }

    public static func render(_ source: String, isDisplay: Bool) -> String {
        let trimmed = source.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return "" }
        let box: Box
        if let formula = Formula(trimmed) {
            var rootBox = layout(formula.root, scale: 1.0)
            if let tag = formula.tag, !tag.isEmpty {
                let tagBox = layoutText("(\(tag))", scale: 0.9, italic: false)
                let gap = 60.0
                let shifted = shift(tagBox, dx: rootBox.width + gap, dy: 0)
                rootBox = Box(
                    width: rootBox.width + gap + tagBox.width,
                    ascent: max(rootBox.ascent, tagBox.ascent),
                    descent: max(rootBox.descent, tagBox.descent),
                    paths: rootBox.paths + shifted.paths
                )
            }
            box = rootBox
        } else {
            box = layoutText(trimmed, scale: 1.0, italic: false)
        }

        let padX = 12.0
        let padY = 10.0
        let totalW = max(40.0, box.width + padX * 2)
        let totalH = max(60.0, box.height + padY * 2)
        let minY = -(box.ascent + padY)
        let exW = fmt((totalW / 52.0))
        let exH = fmt((totalH / 52.0))
        let vAlign = fmt(-(box.descent + padY) / 52.0)
        let shiftedPaths = box.paths.map { translatePath($0, dx: padX, dy: 0) }.joined()
        let svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 \(fmt(minY)) \(fmt(totalW)) \(fmt(totalH))\" style=\"width:\(exW)ex;height:\(exH)ex;vertical-align:\(vAlign)ex;\"><g fill=\"none\" stroke=\"currentColor\" stroke-width=\"6.5\" stroke-linecap=\"round\" stroke-linejoin=\"round\">\(shiftedPaths)</g></svg>"
        if isDisplay {
            return "<section style=\"text-align:center;overflow-x:auto;margin:16px 0;\" data-ignore-width>\(svg)</section>"
        }
        return "<span style=\"display:inline-block;vertical-align:middle;margin:0 2px;\">\(svg)</span>"
    }

    private static func fmt(_ v: Double) -> String {
        let r = (v * 100).rounded() / 100
        if r == r.rounded() { return String(Int(r)) }
        return String(format: "%.2f", r)
    }

    private static func shift(_ box: Box, dx: Double, dy: Double) -> Box {
        guard dx != 0 || dy != 0 else { return box }
        return Box(width: box.width, ascent: box.ascent, descent: box.descent, paths: box.paths.map { translatePath($0, dx: dx, dy: dy) })
    }

    private static func translatePath(_ elem: String, dx: Double, dy: Double) -> String {
        if dx == 0 && dy == 0 { return elem }
        return "<g transform=\"translate(\(fmt(dx)),\(fmt(dy)))\">\(elem)</g>"
    }

    private static func layout(_ node: MathNode, scale: Double) -> Box {
        switch node {
        case .row(let list):
            if list.isEmpty { return Box(width: 14 * scale, ascent: 40 * scale, descent: 10 * scale, paths: []) }
            var x = 0.0
            var asc = 36.0 * scale
            var desc = 10.0 * scale
            var all: [String] = []
            for (idx, item) in list.enumerated() {
                if idx > 0 { x += 6 * scale }
                let b = layout(item, scale: scale)
                asc = max(asc, b.ascent)
                desc = max(desc, b.descent)
                all.append(contentsOf: shift(b, dx: x, dy: 0).paths)
                x += b.width
            }
            return Box(width: x, ascent: asc, descent: desc, paths: all)

        case .sign(let text, let role):
            let pad = (role == .binary || role == .relation) ? 14.0 * scale : 2.0 * scale
            let inner = layoutNormalized(MathGlyphNormalizer.normalize(text), scale: scale)
            let shifted = shift(inner, dx: pad, dy: 0)
            return Box(width: inner.width + pad * 2, ascent: inner.ascent, descent: inner.descent, paths: shifted.paths)

        case .name(let text, _):
            return layoutText(text, scale: scale, italic: false)

        case .words(let text, let voice):
            return layoutText(text, scale: scale, italic: voice == .italic)

        case .space(let em):
            return Box(width: max(0, em * 70 * scale), ascent: 20 * scale, descent: 0, paths: [])

        case .fraction(let top, let bottom, let hasLine, _):
            let childScale = max(0.62, scale * 0.82)
            let nb = layout(top, scale: childScale)
            let db = layout(bottom, scale: childScale)
            let w = max(nb.width, db.width) + 16 * scale
            let axis = -22.0 * scale
            let gap = 14.0 * scale
            let topY = axis - gap - nb.descent
            let botY = axis + gap + db.ascent
            var paths: [String] = []
            paths.append(contentsOf: shift(nb, dx: (w - nb.width) / 2, dy: topY).paths)
            paths.append(contentsOf: shift(db, dx: (w - db.width) / 2, dy: botY).paths)
            if hasLine {
                paths.append("<path d=\"M 2 \(fmt(axis)) L \(fmt(w - 2)) \(fmt(axis))\"/>")
            }
            let asc = max(40 * scale, -(topY - nb.ascent))
            let desc = max(16 * scale, botY + db.descent)
            return Box(width: w, ascent: asc, descent: desc, paths: paths)

        case .root(let inner, let index):
            let b = layout(inner, scale: scale)
            let hookW = 28.0 * scale
            var leadX = 0.0
            var paths: [String] = []
            var asc = b.ascent + 14 * scale
            if let idxNode = index {
                let ib = layout(idxNode, scale: max(0.5, scale * 0.6))
                paths.append(contentsOf: shift(ib, dx: 2, dy: -b.ascent * 0.55).paths)
                leadX = max(0, ib.width - 8 * scale)
                asc = max(asc, b.ascent * 0.55 + ib.ascent)
            }
            let topY = -(b.ascent + 10 * scale)
            let botY = b.descent + 4 * scale
            let midY = -b.ascent * 0.25
            let barEnd = leadX + hookW + b.width + 6 * scale
            paths.append("<path d=\"M \(fmt(leadX + 2)) \(fmt(midY)) L \(fmt(leadX + hookW * 0.42)) \(fmt(botY)) L \(fmt(leadX + hookW)) \(fmt(topY)) L \(fmt(barEnd)) \(fmt(topY))\"/>")
            paths.append(contentsOf: shift(b, dx: leadX + hookW + 2 * scale, dy: 0).paths)
            return Box(width: barEnd + 4 * scale, ascent: asc, descent: max(b.descent + 6 * scale, 12 * scale), paths: paths)

        case .scripts(let base, let below, let above, let isLimits):
            let bb = layout(base, scale: scale)
            let sScale = max(0.55, scale * 0.68)
            let subBox = below.map { layout($0, scale: sScale) }
            let supBox = above.map { layout($0, scale: sScale) }
            if isLimits {
                let w = max(bb.width, max(subBox?.width ?? 0, supBox?.width ?? 0))
                var paths = shift(bb, dx: (w - bb.width) / 2, dy: 0).paths
                var asc = bb.ascent
                var desc = bb.descent
                if let supBox {
                    let y = -(bb.ascent + 8 * scale + supBox.descent)
                    paths.append(contentsOf: shift(supBox, dx: (w - supBox.width) / 2, dy: y).paths)
                    asc = -(y - supBox.ascent)
                }
                if let subBox {
                    let y = bb.descent + 8 * scale + subBox.ascent
                    paths.append(contentsOf: shift(subBox, dx: (w - subBox.width) / 2, dy: y).paths)
                    desc = y + subBox.descent
                }
                return Box(width: w, ascent: asc, descent: desc, paths: paths)
            }
            var paths = bb.paths
            var asc = bb.ascent
            var desc = bb.descent
            var extraW = 0.0
            if let supBox {
                let y = -max(bb.ascent * 0.55, 24 * scale)
                paths.append(contentsOf: shift(supBox, dx: bb.width + 3 * scale, dy: y).paths)
                asc = max(asc, -y + supBox.ascent)
                extraW = max(extraW, supBox.width + 4 * scale)
            }
            if let subBox {
                let y = max(bb.descent * 0.5 + 14 * scale, 16 * scale)
                paths.append(contentsOf: shift(subBox, dx: bb.width + 3 * scale, dy: y).paths)
                desc = max(desc, y + subBox.descent)
                extraW = max(extraW, subBox.width + 4 * scale)
            }
            return Box(width: bb.width + extraW, ascent: asc, descent: desc, paths: paths)

        case .fenced(let parts, let left, let middles, let right):
            var innerBoxes: [Box] = []
            var asc = 42.0 * scale
            var desc = 14.0 * scale
            for p in parts {
                let pb = layout(p, scale: scale)
                asc = max(asc, pb.ascent)
                desc = max(desc, pb.descent)
                innerBoxes.append(pb)
            }
            var x = 0.0
            var paths: [String] = []
            let dw = 18.0 * scale
            if !left.isEmpty {
                paths.append(contentsOf: fencePaths(left, x: x, width: dw, top: -asc, bottom: desc))
                x += dw + 4 * scale
            }
            for (idx, pb) in innerBoxes.enumerated() {
                if idx > 0 && idx - 1 < middles.count {
                    let mid = middles[idx - 1]
                    if !mid.isEmpty {
                        paths.append(contentsOf: fencePaths(mid, x: x, width: dw * 0.8, top: -asc, bottom: desc))
                        x += dw * 0.8 + 4 * scale
                    }
                }
                paths.append(contentsOf: shift(pb, dx: x, dy: 0).paths)
                x += pb.width + 4 * scale
            }
            if !right.isEmpty {
                paths.append(contentsOf: fencePaths(right, x: x, width: dw, top: -asc, bottom: desc))
                x += dw
            }
            return Box(width: x, ascent: asc + 4 * scale, descent: desc + 4 * scale, paths: paths)

        case .sized(let text, let factor, _):
            return layoutText(text, scale: scale * max(1.0, min(2.4, factor)), italic: false)

        case .accent(let inner, let mark, _, let isBelow):
            let b = layout(inner, scale: scale)
            var paths = b.paths
            if isBelow {
                let y = b.descent + 8 * scale
                paths.append("<path d=\"M 2 \(fmt(y)) L \(fmt(max(8, b.width - 2))) \(fmt(y))\"/>")
                return Box(width: b.width, ascent: b.ascent, descent: b.descent + 14 * scale, paths: paths)
            } else {
                let y = -(b.ascent + 10 * scale)
                if mark == "^" || mark.contains("\u{0302}") {
                    paths.append("<path d=\"M 4 \(fmt(y + 6 * scale)) L \(fmt(b.width / 2)) \(fmt(y - 4 * scale)) L \(fmt(max(8, b.width - 4))) \(fmt(y + 6 * scale))\"/>")
                } else {
                    paths.append("<path d=\"M 2 \(fmt(y)) L \(fmt(max(8, b.width - 2))) \(fmt(y))\"/>")
                }
                return Box(width: b.width, ascent: b.ascent + 18 * scale, descent: b.descent, paths: paths)
            }

        case .arrow(_, let above, let below):
            let ab = layout(above, scale: scale * 0.7)
            let bb = below.map { layout($0, scale: scale * 0.7) }
            let w = max(60 * scale, max(ab.width, bb?.width ?? 0) + 20 * scale)
            let axis = -20.0 * scale
            var paths: [String] = [
                "<path d=\"M 4 \(fmt(axis)) L \(fmt(w - 4)) \(fmt(axis)) M \(fmt(w - 16 * scale)) \(fmt(axis - 10 * scale)) L \(fmt(w - 4)) \(fmt(axis)) L \(fmt(w - 16 * scale)) \(fmt(axis + 10 * scale))\"/>"
            ]
            paths.append(contentsOf: shift(ab, dx: (w - ab.width) / 2, dy: axis - 10 * scale - ab.descent).paths)
            var desc = 12.0 * scale
            if let bb {
                let y = axis + 12 * scale + bb.ascent
                paths.append(contentsOf: shift(bb, dx: (w - bb.width) / 2, dy: y).paths)
                desc = max(desc, y + bb.descent)
            }
            return Box(width: w, ascent: max(42 * scale, -(axis - 10 * scale - ab.height)), descent: desc, paths: paths)

        case .grid(let rows, _, _, _):
            if rows.isEmpty { return Box(width: 20 * scale, ascent: 30 * scale, descent: 10 * scale, paths: []) }
            let colCount = rows.map(\.count).max() ?? 1
            var cellBoxes: [[Box]] = []
            var colWidths = Array(repeating: 20.0 * scale, count: colCount)
            var rowHeights: [(asc: Double, desc: Double)] = []
            for r in rows {
                var rb: [Box] = []
                var rAsc = 36.0 * scale
                var rDesc = 12.0 * scale
                for c in 0..<colCount {
                    let b = c < r.count ? layout(r[c], scale: scale * 0.9) : Box(width: 0, ascent: 20 * scale, descent: 0, paths: [])
                    colWidths[c] = max(colWidths[c], b.width)
                    rAsc = max(rAsc, b.ascent)
                    rDesc = max(rDesc, b.descent)
                    rb.append(b)
                }
                cellBoxes.append(rb)
                rowHeights.append((rAsc, rDesc))
            }
            let colGap = 24.0 * scale
            let rowGap = 18.0 * scale
            let totalH = rowHeights.reduce(0.0) { $0 + $1.asc + $1.desc } + Double(max(0, rows.count - 1)) * rowGap
            let topStart = -totalH / 2 - 18 * scale
            var curY = topStart
            var paths: [String] = []
            for rIdx in rows.indices {
                let (rAsc, rDesc) = rowHeights[rIdx]
                let baseline = curY + rAsc
                var curX = 0.0
                for cIdx in 0..<colCount {
                    let cb = cellBoxes[rIdx][cIdx]
                    let dx = curX + (colWidths[cIdx] - cb.width) / 2
                    paths.append(contentsOf: shift(cb, dx: dx, dy: baseline).paths)
                    curX += colWidths[cIdx] + (cIdx + 1 < colCount ? colGap : 0)
                }
                curY += rAsc + rDesc + rowGap
            }
            let totalW = colWidths.reduce(0, +) + Double(max(0, colCount - 1)) * colGap
            return Box(width: totalW, ascent: -topStart, descent: max(14 * scale, totalH + topStart), paths: paths)

        case .styled(let st, let inner):
            let factor: Double = (st == .script ? 0.72 : (st == .tiny ? 0.58 : 1.0))
            return layout(inner, scale: scale * factor)

        case .roled(let inner, _):
            return layout(inner, scale: scale)

        case .phantom(let inner):
            let b = layout(inner, scale: scale)
            return Box(width: b.width, ascent: b.ascent, descent: b.descent, paths: [])

        case .boxed(let inner):
            let b = layout(inner, scale: scale)
            let pad = 10.0 * scale
            var paths = shift(b, dx: pad, dy: 0).paths
            let top = -(b.ascent + pad)
            let h = b.height + pad * 2
            let w = b.width + pad * 2
            paths.append("<path d=\"M 0 \(fmt(top)) L \(fmt(w)) \(fmt(top)) L \(fmt(w)) \(fmt(top + h)) L 0 \(fmt(top + h)) Z\"/>")
            return Box(width: w, ascent: b.ascent + pad, descent: b.descent + pad, paths: paths)

        case .cancelled(let inner):
            let b = layout(inner, scale: scale)
            var paths = b.paths
            paths.append("<path d=\"M 0 \(fmt(b.descent)) L \(fmt(b.width)) \(fmt(-b.ascent))\"/>")
            return b
        }
    }

    private static func fencePaths(_ token: String, x: Double, width: Double, top: Double, bottom: Double) -> [String] {
        let midX = x + width / 2
        let midY = (top + bottom) / 2
        switch token {
        case "(":
            return ["<path d=\"M \(fmt(x + width * 0.8)) \(fmt(top)) Q \(fmt(x + width * 0.1)) \(fmt(midY)) \(fmt(x + width * 0.8)) \(fmt(bottom))\"/>"]
        case ")":
            return ["<path d=\"M \(fmt(x + width * 0.2)) \(fmt(top)) Q \(fmt(x + width * 0.9)) \(fmt(midY)) \(fmt(x + width * 0.2)) \(fmt(bottom))\"/>"]
        case "[":
            return ["<path d=\"M \(fmt(x + width * 0.8)) \(fmt(top)) L \(fmt(x + width * 0.25)) \(fmt(top)) L \(fmt(x + width * 0.25)) \(fmt(bottom)) L \(fmt(x + width * 0.8)) \(fmt(bottom))\"/>"]
        case "]":
            return ["<path d=\"M \(fmt(x + width * 0.2)) \(fmt(top)) L \(fmt(x + width * 0.75)) \(fmt(top)) L \(fmt(x + width * 0.75)) \(fmt(bottom)) L \(fmt(x + width * 0.2)) \(fmt(bottom))\"/>"]
        case "{":
            return ["<path d=\"M \(fmt(x + width * 0.8)) \(fmt(top)) Q \(fmt(midX)) \(fmt(top)) \(fmt(midX)) \(fmt(top + (midY - top) * 0.5)) L \(fmt(midX)) \(fmt(midY - 6)) L \(fmt(x + width * 0.18)) \(fmt(midY)) L \(fmt(midX)) \(fmt(midY + 6)) L \(fmt(midX)) \(fmt(bottom - (bottom - midY) * 0.5)) Q \(fmt(midX)) \(fmt(bottom)) \(fmt(x + width * 0.8)) \(fmt(bottom))\"/>"]
        case "}":
            return ["<path d=\"M \(fmt(x + width * 0.2)) \(fmt(top)) Q \(fmt(midX)) \(fmt(top)) \(fmt(midX)) \(fmt(top + (midY - top) * 0.5)) L \(fmt(midX)) \(fmt(midY - 6)) L \(fmt(x + width * 0.82)) \(fmt(midY)) L \(fmt(midX)) \(fmt(midY + 6)) L \(fmt(midX)) \(fmt(bottom - (bottom - midY) * 0.5)) Q \(fmt(midX)) \(fmt(bottom)) \(fmt(x + width * 0.2)) \(fmt(bottom))\"/>"]
        default:
            return ["<path d=\"M \(fmt(midX)) \(fmt(top)) L \(fmt(midX)) \(fmt(bottom))\"/>"]
        }
    }

    private static func layoutText(_ text: String, scale: Double, italic: Bool) -> Box {
        let items = MathGlyphNormalizer.normalize(text).map {
            MathGlyphNormalizer.NormalizedScalar(base: $0.base, isItalic: $0.isItalic || italic, isBold: $0.isBold)
        }
        return layoutNormalized(items, scale: scale)
    }

    private static func layoutNormalized(_ items: [MathGlyphNormalizer.NormalizedScalar], scale: Double) -> Box {
        if items.isEmpty { return Box(width: 10 * scale, ascent: 38 * scale, descent: 10 * scale, paths: []) }
        var x = 0.0
        var asc = 46.0 * scale
        var desc = 12.0 * scale
        var paths: [String] = []
        for item in items {
            let g = glyphStroke(item.base)
            let gw = g.adv * scale
            asc = max(asc, 50 * scale)
            if g.hasDescender { desc = max(desc, 18 * scale) }
            if !g.d.isEmpty {
                let shear = item.isItalic ? " skewX(-11)" : ""
                let sw = item.isBold ? " stroke-width=\"8.5\"" : ""
                paths.append("<g transform=\"translate(\(fmt(x)),0) scale(\(fmt(scale)))\(shear)\"\(sw)><path d=\"\(g.d)\"/></g>")
            }
            x += gw + 5 * scale
        }
        return Box(width: max(12 * scale, x - 5 * scale), ascent: asc, descent: desc, paths: paths)
    }

    /// 紧凑几何笔画字形表（基线 y=0，顶 y=-48，底 y=14，宽约 28..38）。任何字符均有确定性 `<path>` 输出。
    private static func glyphStroke(_ ch: Unicode.Scalar) -> (adv: Double, hasDescender: Bool, d: String) {
        switch ch {
        case " ": return (18, false, "")
        case "0": return (30, false, "M 15 -46 C 4 -46 3 -34 3 -23 C 3 -12 4 0 15 0 C 26 0 27 -12 27 -23 C 27 -34 26 -46 15 -46 Z")
        case "1": return (24, false, "M 6 -37 L 14 -46 L 14 0 M 6 0 L 22 0")
        case "2": return (30, false, "M 5 -36 C 6 -45 24 -47 25 -35 C 26 -24 4 -12 4 0 L 26 0")
        case "3": return (30, false, "M 5 -40 C 9 -47 24 -46 24 -35 C 24 -27 16 -24 12 -24 C 18 -24 26 -20 26 -11 C 26 -1 9 2 4 -6")
        case "4": return (30, false, "M 21 0 L 21 -46 L 3 -14 L 28 -14")
        case "5": return (30, false, "M 25 -46 L 7 -46 L 6 -25 C 12 -29 26 -27 26 -13 C 26 -2 12 2 5 -5")
        case "6": return (30, false, "M 24 -42 C 14 -48 4 -38 4 -20 C 4 -5 10 0 16 0 C 24 0 27 -7 27 -14 C 27 -22 21 -27 14 -27 C 8 -27 5 -22 4 -18")
        case "7": return (30, false, "M 4 -46 L 27 -46 L 11 0")
        case "8": return (30, false, "M 15 -24 C 7 -27 6 -46 15 -46 C 24 -46 23 -27 15 -24 C 5 -21 3 0 15 0 C 27 0 25 -21 15 -24")
        case "9": return (30, false, "M 6 -4 C 16 2 26 -8 26 -26 C 26 -41 20 -46 14 -46 C 6 -46 3 -39 3 -32 C 3 -24 9 -19 16 -19 C 22 -19 25 -24 26 -28")
        case "A", "Α": return (34, false, "M 3 0 L 17 -46 L 31 0 M 8 -15 L 26 -15")
        case "B", "Β": return (32, false, "M 5 0 L 5 -46 L 19 -46 C 28 -46 28 -25 18 -24 C 29 -23 29 0 19 0 Z M 5 -24 L 18 -24")
        case "C": return (32, false, "M 28 -36 C 23 -47 6 -46 5 -23 C 4 0 23 1 28 -10")
        case "D": return (34, false, "M 5 0 L 5 -46 L 17 -46 C 31 -46 31 0 17 0 Z")
        case "E", "Ε": return (30, false, "M 26 -46 L 5 -46 L 5 0 L 26 0 M 5 -24 L 22 -24")
        case "F": return (28, false, "M 26 -46 L 5 -46 L 5 0 M 5 -24 L 22 -24")
        case "G": return (34, false, "M 28 -37 C 22 -47 5 -45 5 -23 C 5 -1 23 2 29 -9 L 29 -22 L 18 -22")
        case "H", "Η": return (34, false, "M 5 -46 L 5 0 M 29 -46 L 29 0 M 5 -24 L 29 -24")
        case "I", "Ι": return (20, false, "M 5 -46 L 15 -46 M 10 -46 L 10 0 M 5 0 L 15 0")
        case "J": return (26, false, "M 20 -46 L 20 -11 C 20 1 6 2 4 -9")
        case "K", "Κ": return (32, false, "M 5 -46 L 5 0 M 27 -46 L 7 -22 L 28 0")
        case "L": return (28, false, "M 5 -46 L 5 0 L 26 0")
        case "M", "Μ": return (38, false, "M 4 0 L 4 -46 L 19 -14 L 34 -46 L 34 0")
        case "N", "Ν": return (34, false, "M 5 0 L 5 -46 L 29 0 L 29 -46")
        case "O", "Ο": return (34, false, "M 17 -46 C 4 -46 4 0 17 0 C 30 0 30 -46 17 -46 Z")
        case "P", "Ρ": return (30, false, "M 5 0 L 5 -46 L 19 -46 C 29 -46 29 -22 19 -22 L 5 -22")
        case "Q": return (34, true, "M 17 -46 C 4 -46 4 0 17 0 C 30 0 30 -46 17 -46 Z M 21 -9 L 31 6")
        case "R": return (32, false, "M 5 0 L 5 -46 L 19 -46 C 29 -46 29 -23 18 -23 L 5 -23 M 17 -23 L 28 0")
        case "S": return (30, false, "M 26 -38 C 21 -47 5 -46 5 -35 C 5 -22 27 -24 27 -11 C 27 1 9 2 4 -7")
        case "T", "Τ": return (30, false, "M 3 -46 L 27 -46 M 15 -46 L 15 0")
        case "U": return (34, false, "M 5 -46 L 5 -14 C 5 2 29 2 29 -14 L 29 -46")
        case "V": return (32, false, "M 3 -46 L 16 0 L 29 -46")
        case "W": return (40, false, "M 3 -46 L 11 0 L 20 -32 L 29 0 L 37 -46")
        case "X", "Χ": return (32, false, "M 4 -46 L 28 0 M 28 -46 L 4 0")
        case "Y", "Υ": return (32, false, "M 3 -46 L 16 -22 L 29 -46 M 16 -22 L 16 0")
        case "Z", "Ζ": return (30, false, "M 4 -46 L 26 -46 L 4 0 L 26 0")
        case "a": return (28, false, "M 23 -20 C 16 -22 4 -19 4 -9 C 4 0 17 2 23 -6 M 6 -27 C 11 -33 23 -33 23 -22 L 23 0")
        case "b": return (28, false, "M 5 -48 L 5 0 M 5 -22 C 10 -32 25 -31 25 -15 C 25 1 10 2 5 -7")
        case "c": return (26, false, "M 23 -25 C 18 -33 4 -31 4 -15 C 4 1 18 2 23 -6")
        case "d": return (28, false, "M 24 -48 L 24 0 M 24 -22 C 19 -32 4 -31 4 -15 C 4 1 19 2 24 -7")
        case "e": return (28, false, "M 4 -16 L 24 -16 C 25 -30 5 -33 4 -16 C 3 1 19 2 24 -5")
        case "f": return (20, false, "M 18 -45 C 12 -49 8 -44 8 -36 L 8 0 M 3 -28 L 16 -28")
        case "g": return (28, true, "M 23 -30 L 23 3 C 23 14 8 15 5 8 M 23 -22 C 18 -32 4 -31 4 -15 C 4 0 18 1 23 -8")
        case "h": return (28, false, "M 5 -48 L 5 0 M 5 -22 C 10 -31 23 -31 23 -19 L 23 0")
        case "i": return (16, false, "M 8 -30 L 8 0 M 8 -42 L 8 -41")
        case "j": return (18, true, "M 12 -30 L 12 5 C 12 14 4 15 2 11 M 12 -42 L 12 -41")
        case "k": return (26, false, "M 5 -48 L 5 0 M 22 -30 L 6 -15 L 23 0")
        case "l": return (16, false, "M 8 -48 L 8 -5 C 8 -1 10 0 13 0")
        case "m": return (38, false, "M 4 -30 L 4 0 M 4 -22 C 8 -31 19 -31 19 -20 L 19 0 M 19 -22 C 23 -31 34 -31 34 -20 L 34 0")
        case "n": return (28, false, "M 5 -30 L 5 0 M 5 -22 C 10 -31 23 -31 23 -19 L 23 0")
        case "o": return (28, false, "M 14 -31 C 3 -31 3 0 14 0 C 25 0 25 -31 14 -31 Z")
        case "p": return (28, true, "M 5 -30 L 5 14 M 5 -22 C 10 -32 25 -31 25 -15 C 25 1 10 2 5 -7")
        case "q": return (28, true, "M 24 -30 L 24 14 M 24 -22 C 19 -32 4 -31 4 -15 C 4 1 19 2 24 -7")
        case "r": return (22, false, "M 5 -30 L 5 0 M 5 -20 C 9 -30 17 -31 20 -27")
        case "s": return (26, false, "M 22 -25 C 18 -32 5 -31 5 -23 C 5 -15 22 -17 22 -8 C 22 1 8 2 4 -5")
        case "t": return (20, false, "M 9 -42 L 9 -6 C 9 0 14 1 17 -1 M 3 -29 L 16 -29")
        case "u": return (28, false, "M 5 -30 L 5 -11 C 5 1 18 1 23 -8 M 23 -30 L 23 0")
        case "v": return (26, false, "M 4 -30 L 13 0 L 22 -30")
        case "w": return (36, false, "M 3 -30 L 10 0 L 18 -22 L 26 0 L 33 -30")
        case "x": return (26, false, "M 4 -30 L 22 0 M 22 -30 L 4 0")
        case "y": return (26, true, "M 4 -30 L 13 -1 L 22 -30 M 13 -1 L 9 11 C 7 15 4 15 2 13")
        case "z": return (26, false, "M 4 -30 L 22 -30 L 4 0 L 22 0")
        case "+": return (30, false, "M 15 -34 L 15 -8 M 2 -21 L 28 -21")
        case "-": return (28, false, "M 4 -21 L 24 -21")
        case "=": return (30, false, "M 3 -27 L 27 -27 M 3 -15 L 27 -15")
        case "×": return (28, false, "M 5 -31 L 23 -11 M 23 -31 L 5 -11")
        case "÷": return (30, false, "M 3 -21 L 27 -21 M 15 -32 L 15 -31 M 15 -11 L 15 -10")
        case "±": return (30, false, "M 15 -38 L 15 -14 M 4 -26 L 26 -26 M 4 -6 L 26 -6")
        case "<": return (28, false, "M 24 -34 L 4 -21 L 24 -8")
        case ">": return (28, false, "M 4 -34 L 24 -21 L 4 -8")
        case "/": return (22, true, "M 19 -46 L 3 6")
        case ".": return (14, false, "M 7 -3 L 7 -1")
        case ",": return (14, true, "M 8 -3 L 5 7")
        case ":": return (14, false, "M 7 -26 L 7 -24 M 7 -4 L 7 -2")
        case ";": return (14, true, "M 7 -26 L 7 -24 M 8 -3 L 5 7")
        case "(": return (18, true, "M 13 -48 Q 3 -21 13 8")
        case ")": return (18, true, "M 5 -48 Q 15 -21 5 8")
        case "[": return (18, true, "M 13 -48 L 5 -48 L 5 8 L 13 8")
        case "]": return (18, true, "M 5 -48 L 13 -48 L 13 8 L 5 8")
        case "|": return (14, true, "M 7 -48 L 7 8")
        case "∑": return (38, true, "M 34 -48 L 4 -48 L 21 -22 L 4 6 L 34 6")
        case "∏": return (38, true, "M 3 -48 L 35 -48 M 10 -48 L 10 6 M 28 -48 L 28 6")
        case "∫": return (24, true, "M 19 -48 C 13 -52 11 -44 11 -34 L 11 -6 C 11 6 9 12 3 8")
        case "∞": return (38, false, "M 19 -20 C 13 -30 3 -28 3 -20 C 3 -12 13 -10 19 -20 C 25 -30 35 -28 35 -20 C 35 -12 25 -10 19 -20")
        case "∂": return (30, false, "M 8 -38 C 17 -48 27 -40 26 -18 C 25 -2 17 1 11 0 C 4 -1 3 -10 6 -17 C 10 -24 21 -24 25 -16")
        case "∇", "▽": return (34, false, "M 3 -44 L 31 -44 L 17 0 Z")
        case "∆", "Δ": return (34, false, "M 3 0 L 17 -46 L 31 0 Z")
        case "α": return (30, false, "M 26 -29 L 17 -9 C 12 1 3 0 3 -15 C 3 -30 13 -32 18 -21 L 26 0")
        case "β": return (28, true, "M 5 12 L 5 -34 C 5 -47 22 -47 22 -35 C 22 -27 15 -24 11 -24 C 20 -24 25 -18 25 -9 C 25 1 12 2 5 -4")
        case "γ": return (26, true, "M 3 -30 L 14 -4 L 14 13 M 23 -30 L 14 -4")
        case "δ": return (28, false, "M 21 -44 C 12 -49 6 -42 15 -33 C 24 -25 26 -15 24 -7 C 21 1 6 2 4 -11 C 2 -23 11 -29 19 -27")
        case "θ": return (30, false, "M 15 -46 C 4 -46 4 0 15 0 C 26 0 26 -46 15 -46 Z M 5 -23 L 25 -23")
        case "λ": return (28, false, "M 5 -46 L 24 0 M 14 -24 L 4 0")
        case "μ": return (28, true, "M 5 13 L 5 -30 M 5 -10 C 8 1 20 1 23 -8 M 23 -30 L 23 0")
        case "π": return (30, false, "M 3 -30 L 27 -30 M 10 -30 L 8 0 M 21 -30 L 21 -5 C 21 0 24 1 26 -1")
        case "σ": return (30, false, "M 27 -30 L 14 -30 C 3 -30 3 0 14 0 C 24 0 24 -24 15 -30")
        case "φ", "ϕ": return (32, true, "M 16 -30 C 3 -30 3 -2 16 -2 C 29 -2 29 -30 16 -30 Z M 19 -44 L 13 12")
        case "ω": return (34, false, "M 4 -30 C 2 -8 11 1 17 -12 C 23 1 32 -8 30 -30")
        case "Ω": return (34, false, "M 3 0 L 11 0 C 4 -12 4 -46 17 -46 C 30 -46 30 -12 23 0 L 31 0")
        default:
            // 其他任意字符（含汉字或冷门符号）：由码位确定性生成清晰几何网格笔画，绝不留空或回退 `<text>`
            let h = ch.value
            let b0 = Double((h & 7) * 2)
            let b1 = Double(((h >> 3) & 7) * 2)
            return (34, false, "M 5 -42 L 29 -42 L 29 -4 L 5 -4 Z M \(fmt(8 + b0)) -34 L \(fmt(26 - b1 * 0.4)) -12 M 8 -23 L 26 -23")
        }
    }
}

// MARK: - Word OOXML 公式树 → OMML 写出器（直接从 `Formula` / `MathNode` 写出）

public enum FormulaOmmlWriter {
    private struct OmmlFailure: Error {}

    private static let naryChars: Set<String> = ["∑", "∏", "∐", "∫", "∬", "∭", "∮", "∯", "∰", "⋃", "⋂", "⋁", "⋀", "⨁", "⨂"]

    /// 将 TeX 公式转成 `<m:oMath>`（行内）或 `<m:oMathPara>`（独占一行）。若遇到超限或不认识的语法则返回 `nil`，由调用方回退为行内代码。
    public static func render(_ source: String, isDisplay: Bool) -> String? {
        let trimmed = source.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty, let formula = Formula(trimmed) else { return nil }
        do {
            var body = try writeNode(formula.root, isDisplay: isDisplay)
            if body.isEmpty { body = emptyRun }
            if let tag = formula.tag, !tag.isEmpty {
                body += uprightRun("\u{2001}(\(tag))")
            }
            let omath = "<m:oMath>\(body)</m:oMath>"
            if isDisplay {
                return "<m:oMathPara><m:oMathParaPr><m:jc m:val=\"center\"/></m:oMathParaPr>\(omath)</m:oMathPara>"
            }
            return omath
        } catch {
            return nil
        }
    }

    private static var emptyRun: String { "<m:r><m:t>\u{200B}</m:t></m:r>" }

    private static func nonEmpty(_ xml: String) -> String {
        xml.isEmpty ? emptyRun : xml
    }

    private static func uprightRun(_ text: String) -> String {
        let safe = xmlSafe(text)
        let preserve = (text.first?.isWhitespace == true || text.last?.isWhitespace == true) ? " xml:space=\"preserve\"" : ""
        return "<m:r><m:rPr><m:sty m:val=\"p\"/></m:rPr><m:t\(preserve)>\(safe)</m:t></m:r>"
    }

    private static func writeNode(_ node: MathNode, isDisplay: Bool) throws -> String {
        switch node {
        case .row(let list):
            return try writeRow(list, isDisplay: isDisplay)

        case .sign(let text, let role):
            let items = MathGlyphNormalizer.normalize(text)
            let plain = String(String.UnicodeScalarView(items.map(\.base)))
            guard !plain.isEmpty else { return "" }
            let isLetter = items.allSatisfy { $0.base.properties.isAlphabetic }
            let isItalic = items.contains(where: \.isItalic) || (role == .ordinary && isLetter && plain.count == 1)
            let isBold = items.contains(where: \.isBold)
            if isItalic && isBold {
                return "<m:r><m:rPr><m:sty m:val=\"bi\"/></m:rPr><m:t>\(xmlSafe(plain))</m:t></m:r>"
            } else if isBold {
                return "<m:r><m:rPr><m:sty m:val=\"b\"/></m:rPr><m:t>\(xmlSafe(plain))</m:t></m:r>"
            } else if isItalic {
                return "<m:r><m:t>\(xmlSafe(plain))</m:t></m:r>"
            } else {
                return uprightRun(plain)
            }

        case .name(let text, _):
            return uprightRun(text)

        case .words(let text, _):
            let preserve = (text.first?.isWhitespace == true || text.last?.isWhitespace == true) ? " xml:space=\"preserve\"" : ""
            return "<m:r><m:rPr><m:nor/></m:rPr><m:t\(preserve)>\(xmlSafe(text))</m:t></m:r>"

        case .space(let width):
            let ch: String
            if width <= 0.17 { ch = "\u{2009}" }
            else if width <= 0.23 { ch = "\u{2005}" }
            else if width <= 0.50 { ch = "\u{2004}" }
            else if width <= 1.80 { ch = "\u{2001}" }
            else { ch = "\u{2001}\u{2001}" }
            return uprightRun(ch)

        case .fraction(let top, let bottom, let hasLine, _):
            let num = try nonEmpty(writeNode(top, isDisplay: false))
            let den = try nonEmpty(writeNode(bottom, isDisplay: false))
            let fType = hasLine ? "bar" : "noBar"
            return "<m:f><m:fPr><m:type m:val=\"\(fType)\"/></m:fPr><m:num>\(num)</m:num><m:den>\(den)</m:den></m:f>"

        case .root(let inner, let index):
            let e = try nonEmpty(writeNode(inner, isDisplay: false))
            if let index {
                let deg = try nonEmpty(writeNode(index, isDisplay: false))
                return "<m:rad><m:deg>\(deg)</m:deg><m:e>\(e)</m:e></m:rad>"
            }
            return "<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e>\(e)</m:e></m:rad>"

        case .scripts(let base, let below, let above, let isLimits):
            if let narySym = extractNarySymbol(base) {
                return try writeNary(chr: narySym, below: below, above: above, operand: nil, isDisplay: isDisplay)
            }
            let e = try nonEmpty(writeNode(base, isDisplay: false))
            if isLimits && isDisplay {
                var cur = e
                if let below {
                    let lim = try nonEmpty(writeNode(below, isDisplay: false))
                    cur = "<m:limLow><m:e>\(cur)</m:e><m:lim>\(lim)</m:lim></m:limLow>"
                }
                if let above {
                    let lim = try nonEmpty(writeNode(above, isDisplay: false))
                    cur = "<m:limUpp><m:e>\(cur)</m:e><m:lim>\(lim)</m:lim></m:limUpp>"
                }
                return cur
            }
            if let below, let above {
                let sub = try nonEmpty(writeNode(below, isDisplay: false))
                let sup = try nonEmpty(writeNode(above, isDisplay: false))
                return "<m:sSubSup><m:e>\(e)</m:e><m:sub>\(sub)</m:sub><m:sup>\(sup)</m:sup></m:sSubSup>"
            } else if let below {
                let sub = try nonEmpty(writeNode(below, isDisplay: false))
                return "<m:sSub><m:e>\(e)</m:e><m:sub>\(sub)</m:sub></m:sSub>"
            } else if let above {
                let sup = try nonEmpty(writeNode(above, isDisplay: false))
                return "<m:sSup><m:e>\(e)</m:e><m:sup>\(sup)</m:sup></m:sSup>"
            }
            return e

        case .fenced(let parts, let left, let middles, let right):
            let uniqueMiddles = Set(middles)
            if uniqueMiddles.count <= 1 {
                let sepAttr = uniqueMiddles.first.map { " <m:sepChr m:val=\"\(xmlSafe($0))\"/>" } ?? ""
                var out = "<m:d><m:dPr><m:begChr m:val=\"\(xmlSafe(left))\"/><m:endChr m:val=\"\(xmlSafe(right))\"/>\(sepAttr)</m:dPr>"
                for p in parts {
                    out += "<m:e>\(try nonEmpty(writeNode(p, isDisplay: false)))</m:e>"
                }
                out += "</m:d>"
                return out
            } else {
                var out = left.isEmpty ? "" : uprightRun(left)
                for (i, p) in parts.enumerated() {
                    if i > 0 && i - 1 < middles.count && !middles[i - 1].isEmpty {
                        out += uprightRun(middles[i - 1])
                    }
                    out += try writeNode(p, isDisplay: false)
                }
                if !right.isEmpty { out += uprightRun(right) }
                return out
            }

        case .sized(let text, _, _):
            return uprightRun(text)

        case .accent(let inner, let mark, _, let isBelow):
            let e = try nonEmpty(writeNode(inner, isDisplay: false))
            if mark == "‾" || mark == "\u{0304}" || mark == "\u{0305}" || mark == "_" || mark == "\u{0332}" {
                let pos = isBelow ? "bot" : "top"
                return "<m:bar><m:barPr><m:pos m:val=\"\(pos)\"/></m:barPr><m:e>\(e)</m:e></m:bar>"
            }
            if mark == "⏞" || mark == "⏟" {
                let pos = isBelow ? "bot" : "top"
                return "<m:groupChr><m:groupChrPr><m:chr m:val=\"\(xmlSafe(mark))\"/><m:pos m:val=\"\(pos)\"/></m:groupChrPr><m:e>\(e)</m:e></m:groupChr>"
            }
            return "<m:acc><m:accPr><m:chr m:val=\"\(xmlSafe(mark))\"/></m:accPr><m:e>\(e)</m:e></m:acc>"

        case .arrow(let sign, let above, let below):
            let baseArrow = "<m:groupChr><m:groupChrPr><m:chr m:val=\"\(xmlSafe(sign))\"/><m:pos m:val=\"top\"/></m:groupChrPr><m:e>\(try nonEmpty(writeNode(above, isDisplay: false)))</m:e></m:groupChr>"
            if let below {
                return "<m:limLow><m:e>\(baseArrow)</m:e><m:lim>\(try nonEmpty(writeNode(below, isDisplay: false)))</m:lim></m:limLow>"
            }
            return baseArrow

        case .grid(let rows, _, _, let gridDisplay):
            let colCount = rows.map(\.count).max() ?? 0
            if rows.isEmpty || colCount == 0 { return emptyRun }
            if rows.count > 256 || colCount > 64 { throw OmmlFailure() }
            if gridDisplay && colCount <= 2 && rows.count <= 64 {
                var eq = "<m:eqArr>"
                for r in rows {
                    var line = ""
                    for (ci, cell) in r.enumerated() {
                        if ci > 0 { line += uprightRun("&") }
                        line += try writeNode(cell, isDisplay: false)
                    }
                    eq += "<m:e>\(nonEmpty(line))</m:e>"
                }
                eq += "</m:eqArr>"
                return eq
            }
            var mat = "<m:m><m:mPr><m:plcHide m:val=\"1\"/><m:mcs><m:mc><m:mcPr><m:count m:val=\"\(colCount)\"/><m:mcJc m:val=\"center\"/></m:mcPr></m:mc></m:mcs></m:mPr>"
            for r in rows {
                mat += "<m:mr>"
                for c in 0..<colCount {
                    let cellXml = c < r.count ? try writeNode(r[c], isDisplay: false) : ""
                    mat += "<m:e>\(nonEmpty(cellXml))</m:e>"
                }
                mat += "</m:mr>"
            }
            mat += "</m:m>"
            return mat

        case .styled(_, let inner), .roled(let inner, _):
            return try writeNode(inner, isDisplay: isDisplay)

        case .phantom(let inner):
            return "<m:phant><m:phantPr><m:show m:val=\"0\"/></m:phantPr><m:e>\(try nonEmpty(writeNode(inner, isDisplay: false)))</m:e></m:phant>"

        case .boxed(let inner):
            return "<m:borderBox><m:e>\(try nonEmpty(writeNode(inner, isDisplay: false)))</m:e></m:borderBox>"

        case .cancelled(let inner):
            return "<m:borderBox><m:borderBoxPr><m:hideTop m:val=\"1\"/><m:hideBot m:val=\"1\"/><m:hideLeft m:val=\"1\"/><m:hideRight m:val=\"1\"/><m:strikeBLTR m:val=\"1\"/></m:borderBoxPr><m:e>\(try nonEmpty(writeNode(inner, isDisplay: false)))</m:e></m:borderBox>"
        }
    }

    private static func writeRow(_ list: [MathNode], isDisplay: Bool) throws -> String {
        var out = ""
        var i = 0
        while i < list.count {
            let cur = list[i]
            // n-ary 求和/积分把紧跟在后面的被积项收进 `<m:e>`
            if let narySym = extractNarySymbol(cur) {
                let operand: MathNode? = (i + 1 < list.count) ? list[i + 1] : nil
                out += try writeNary(chr: narySym, below: nil, above: nil, operand: operand, isDisplay: isDisplay)
                i += (operand != nil ? 2 : 1)
                continue
            }
            if case .scripts(let base, let below, let above, _) = cur, let narySym = extractNarySymbol(base) {
                let operand: MathNode? = (i + 1 < list.count) ? list[i + 1] : nil
                out += try writeNary(chr: narySym, below: below, above: above, operand: operand, isDisplay: isDisplay)
                i += (operand != nil ? 2 : 1)
                continue
            }
            // 函数名 `\sin x` 收进 `<m:func>`
            if case .name(let fnName, _) = cur, i + 1 < list.count {
                let arg = try nonEmpty(writeNode(list[i + 1], isDisplay: false))
                out += "<m:func><m:fName>\(uprightRun(fnName))</m:fName><m:e>\(arg)</m:e></m:func>"
                i += 2
                continue
            }
            out += try writeNode(cur, isDisplay: isDisplay)
            i += 1
        }
        return out
    }

    private static func extractNarySymbol(_ node: MathNode) -> String? {
        if case .sign(let s, _) = node {
            let plain = MathGlyphNormalizer.plainString(s)
            if naryChars.contains(plain) { return plain }
        }
        return nil
    }

    private static func writeNary(chr: String, below: MathNode?, above: MathNode?, operand: MathNode?, isDisplay: Bool) throws -> String {
        let limLoc = (isDisplay && (chr == "∑" || chr == "∏" || chr == "∐")) ? "undOvr" : "subSup"
        let subHide = below == nil ? "1" : "0"
        let supHide = above == nil ? "1" : "0"
        let subXml = try below.map { try nonEmpty(writeNode($0, isDisplay: false)) } ?? ""
        let supXml = try above.map { try nonEmpty(writeNode($0, isDisplay: false)) } ?? ""
        let eXml = try operand.map { try nonEmpty(writeNode($0, isDisplay: false)) } ?? emptyRun
        return "<m:nary><m:naryPr><m:chr m:val=\"\(xmlSafe(chr))\"/><m:limLoc m:val=\"\(limLoc)\"/><m:subHide m:val=\"\(subHide)\"/><m:supHide m:val=\"\(supHide)\"/></m:naryPr><m:sub>\(subXml)</m:sub><m:sup>\(supXml)</m:sup><m:e>\(eXml)</m:e></m:nary>"
    }

    fileprivate static func xmlSafe(_ raw: String) -> String {
        var out = ""
        for sc in raw.unicodeScalars {
            let v = sc.value
            // 剔除 XML 1.0 非法控制字符
            if (v <= 0x08) || v == 0x0B || v == 0x0C || (0x0E...0x1F).contains(v) || v == 0xFFFE || v == 0xFFFF {
                continue
            }
            switch sc {
            case "&": out += "&amp;"
            case "<": out += "&lt;"
            case ">": out += "&gt;"
            case "\"": out += "&quot;"
            case "'": out += "&apos;"
            default: out.unicodeScalars.append(sc)
            }
        }
        return out
    }
}

// MARK: - 发布排版写出器（公众号四套浅色样式、知乎语义 HTML、掘金/CSDN Markdown、小红书纯文字）

public enum WeChatTheme: String, Codable, CaseIterable, Sendable {
    case warmMagazine = "warm_magazine"
    case cleanTech = "clean_tech"
    case classicInk = "classic_ink"
    case minimalProse = "minimal_prose"

    public var displayName: String {
        switch self {
        case .warmMagazine: "暖橘·杂志"
        case .cleanTech: "清爽·科技"
        case .classicInk: "墨色·经典"
        case .minimalProse: "极简·文章"
        }
    }
}

public struct WeChatImageAsset: Equatable, Sendable {
    public var src: String
    public var pixelWidth: Int?

    public init(src: String, pixelWidth: Int? = nil) {
        (self.src, self.pixelWidth) = (src, pixelWidth)
    }
}

public struct WeChatRenderedArticle: Equatable, Sendable {
    public var title: String
    public var html: String
    public var plainText: String
    public var characterCount: Int
    public var missingImages: [String]

    public init(title: String, html: String, plainText: String, characterCount: Int, missingImages: [String] = []) {
        self.title = title
        self.html = html
        self.plainText = plainText
        self.characterCount = characterCount
        self.missingImages = missingImages
    }
}

public struct XiaohongshuRenderedPost: Equatable, Sendable {
    public var title: String
    public var text: String
    public var wordCount: Int

    public init(title: String, text: String, wordCount: Int) {
        (self.title, self.text, self.wordCount) = (title, text, wordCount)
    }
}

public enum PublishTreeWriter {
    fileprivate static func fence(_ node: Node, _ text: Units) -> (name: String, info: String) {
        let start = Int(node.start), mark = text[start]
        guard mark == u("`") || mark == u("~") else { return ("", "") }
        let from = start + text.run(of: mark, at: start)
        var to = from
        while to < text.count, !isNewline(text.base[to]) { to += 1 }
        let info = Entity.unescape(text, from, to).trimmed
        return (info.prefix { $0 != " " && $0 != "\t" && $0 != "{" }.lowercased(), info)
    }

    fileprivate static let calloutLabels: [String: String] = [
        "note": "备注", "info": "信息", "todo": "待办", "tip": "提示", "important": "重要", "success": "成功",
        "question": "问题", "warning": "警告", "caution": "注意", "failure": "失败", "danger": "危险",
        "bug": "缺陷", "example": "示例", "quote": "引用", "abstract": "摘要",
    ]

    // MARK: 1. 微信公众号四种浅色主题

    private struct ThemePalette {
        var accent: String
        var bodyText: String
        var headingText: String
        var quoteBg: String
        var quoteBorder: String
        var codeBg: String
        var codeText: String
        var codeBorder: String
        var inlineCodeBg: String
        var inlineCodeText: String
        var highlightBg: String
        var tableHeadBg: String
        var tableBorder: String
        var ruleStyle: String
        var kwColor: String
        var strColor: String
        var fnColor: String
        var numColor: String
        var cmtColor: String

        static func of(_ theme: WeChatTheme) -> ThemePalette {
            switch theme {
            case .warmMagazine:
                return ThemePalette(
                    accent: "#d95f2a", bodyText: "#2c2a29", headingText: "#1f1d1b",
                    quoteBg: "#fdf6f0", quoteBorder: "4px solid #d95f2a",
                    codeBg: "#262320", codeText: "#f6f2ed", codeBorder: "none",
                    inlineCodeBg: "#f9ece3", inlineCodeText: "#b84718",
                    highlightBg: "#ffe8b3", tableHeadBg: "#faf1ea", tableBorder: "#e6d8ce",
                    ruleStyle: "border:0;border-top:2px dashed #e6c5b0;margin:28px auto;width:48%;",
                    kwColor: "#ff9e64", strColor: "#9ece6a", fnColor: "#7dcfff", numColor: "#e0af68", cmtColor: "#9aa5ce"
                )
            case .cleanTech:
                return ThemePalette(
                    accent: "#0a84ff", bodyText: "#24292f", headingText: "#0f172a",
                    quoteBg: "#f0f7ff", quoteBorder: "3px solid #0a84ff",
                    codeBg: "#0d1117", codeText: "#e6edf3", codeBorder: "1px solid #30363d",
                    inlineCodeBg: "#eff4f9", inlineCodeText: "#0969da",
                    highlightBg: "#fff3a3", tableHeadBg: "#f4f8fc", tableBorder: "#d0d7de",
                    ruleStyle: "border:0;border-top:1px solid #d0d7de;margin:24px 0;",
                    kwColor: "#ff7b72", strColor: "#a5d6ff", fnColor: "#79c0ff", numColor: "#ffa657", cmtColor: "#8b949e"
                )
            case .classicInk:
                return ThemePalette(
                    accent: "#1d1d1f", bodyText: "#2b2b2b", headingText: "#111111",
                    quoteBg: "#f7f6f2", quoteBorder: "3px double #1d1d1f",
                    codeBg: "#f4f3ef", codeText: "#1f2328", codeBorder: "1px solid #d8d5cd",
                    inlineCodeBg: "#efede7", inlineCodeText: "#1d1d1f",
                    highlightBg: "#f5e6a8", tableHeadBg: "#f2f0ea", tableBorder: "#c9c5bc",
                    ruleStyle: "border:0;border-top:1px solid #1d1d1f;margin:28px auto;width:32%;",
                    kwColor: "#9a3412", strColor: "#166534", fnColor: "#1e40af", numColor: "#92400e", cmtColor: "#6b7280"
                )
            case .minimalProse:
                return ThemePalette(
                    accent: "#4b5563", bodyText: "#374151", headingText: "#111827",
                    quoteBg: "#f9fafb", quoteBorder: "2px solid #9ca3af",
                    codeBg: "#f8fafc", codeText: "#1e293b", codeBorder: "1px solid #e2e8f0",
                    inlineCodeBg: "#f1f5f9", inlineCodeText: "#334155",
                    highlightBg: "#fef08a", tableHeadBg: "#f8fafc", tableBorder: "#e2e8f0",
                    ruleStyle: "border:0;border-top:1px solid #e5e7eb;margin:24px 0;",
                    kwColor: "#0f766e", strColor: "#15803d", fnColor: "#0369a1", numColor: "#b45309", cmtColor: "#64748b"
                )
            }
        }

        func headingOpen(_ level: Int, theme: WeChatTheme) -> String {
            let safeLevel = max(2, min(6, level))
            let size = switch safeLevel {
            case 2: 20
            case 3: 18
            case 4: 16
            default: 15
            }
            switch (theme, safeLevel) {
            case (.warmMagazine, 2):
                return "<h2 style=\"margin:32px 0 16px;padding-bottom:8px;border-bottom:2px solid \(accent);font-size:\(size)px;line-height:1.4;font-weight:bold;color:\(headingText);\">"
            case (.cleanTech, 2):
                return "<h2 style=\"margin:30px 0 14px;padding-left:10px;border-left:4px solid \(accent);font-size:\(size)px;line-height:1.4;font-weight:bold;color:\(headingText);\">"
            case (.classicInk, 2):
                return "<h2 style=\"margin:32px 0 16px;padding:4px 0;border-top:1px solid \(accent);border-bottom:1px solid \(accent);font-size:\(size)px;line-height:1.45;font-weight:bold;color:\(headingText);text-align:center;\">"
            case (.minimalProse, 2):
                return "<h2 style=\"margin:28px 0 12px;font-size:\(size)px;line-height:1.45;font-weight:bold;color:\(headingText);letter-spacing:0.5px;\">"
            default:
                return "<h\(safeLevel) style=\"margin:22px 0 10px;font-size:\(size)px;line-height:1.45;font-weight:bold;color:\(headingText);\">"
            }
        }
    }

    public static func renderWeChat(
        markdown: String,
        fallbackTitle: String = "",
        theme: WeChatTheme = .warmMagazine,
        imageResolver: @escaping (String) -> WeChatImageAsset? = { _ in nil },
        diagramPngDataUrlResolver: @escaping (String) -> WeChatImageAsset? = { _ in nil }
    ) -> WeChatRenderedArticle {
        let doc = Document(markdown)
        let analysis = analyze(markdown)
        let title = (analysis.title ?? fallbackTitle).trimmingCharacters(in: .whitespacesAndNewlines)
        let palette = ThemePalette.of(theme)

        var html = doc.read { whole in
            var pen = WeChatPen(
                doc: doc,
                whole: whole,
                theme: theme,
                palette: palette,
                skipFirstH1: true,
                imageResolver: imageResolver,
                diagramResolver: diagramPngDataUrlResolver
            )
            return pen.write()
        }
        let missing = extractMissingMarkerList(&html)
        let plain = renderXiaohongshu(markdown: markdown, fallbackTitle: title).text
        return WeChatRenderedArticle(
            title: title,
            html: html,
            plainText: plain,
            characterCount: html.count,
            missingImages: missing
        )
    }

    private static func extractMissingMarkerList(_ html: inout String) -> [String] {
        guard let range = html.range(of: "<!--MISSING:") else { return [] }
        guard let endRange = html.range(of: "-->", range: range.upperBound..<html.endIndex) else { return [] }
        let payload = String(html[range.upperBound..<endRange.lowerBound])
        html.removeSubrange(range.lowerBound..<endRange.upperBound)
        return payload.isEmpty ? [] : payload.components(separatedBy: "\u{1F}")
    }

    private struct WeChatPen {
        let doc: Document
        let whole: Units
        let theme: WeChatTheme
        let palette: ThemePalette
        var skipFirstH1: Bool
        let imageResolver: (String) -> WeChatImageAsset?
        let diagramResolver: (String) -> WeChatImageAsset?

        private var chunk = Chunk()
        private var text: Units
        private var skippedH1 = false
        private var extLinks: [(label: String, url: String)] = []
        private var extIndexByUrl: [String: Int] = [:]
        private var footnoteOrder: [(name: String, chunk: Int, node: Int)] = []
        private var footnoteMap: [String: Int] = [:]
        private var missingImages: [String] = []

        init(
            doc: Document,
            whole: Units,
            theme: WeChatTheme,
            palette: ThemePalette,
            skipFirstH1: Bool,
            imageResolver: @escaping (String) -> WeChatImageAsset?,
            diagramResolver: @escaping (String) -> WeChatImageAsset?
        ) {
            self.doc = doc
            self.whole = whole
            self.theme = theme
            self.palette = palette
            self.skipFirstH1 = skipFirstH1
            self.imageResolver = imageResolver
            self.diagramResolver = diagramResolver
            self.text = whole
        }

        mutating func write() -> String {
            var body = ""
            for cIdx in doc.chunks.indices {
                enter(cIdx)
                body += renderBlocks(from: 0, to: chunk.nodes.count, listDepth: 0)
            }
            if !footnoteOrder.isEmpty {
                body += "<p style=\"margin:24px 0 8px;font-size:14px;font-weight:bold;color:\(palette.headingText);\">注释</p>"
                var idx = 0
                while idx < footnoteOrder.count {
                    let item = footnoteOrder[idx]
                    enter(item.chunk)
                    let inner = renderInlineChildrenPlainOrStyled(from: item.node + 1, to: Int(chunk.nodes[item.node].stop))
                    body += "<p style=\"margin:4px 0;font-size:13px;line-height:1.6;color:#6b7280;\">[\(idx + 1)] \(inner)</p>"
                    idx += 1
                }
            }
            if !extLinks.isEmpty {
                body += "<p style=\"margin:24px 0 8px;font-size:14px;font-weight:bold;color:\(palette.headingText);\">引用链接</p>"
                for (i, link) in extLinks.enumerated() {
                    let labelPart = link.label.isEmpty ? "" : "\(link.label.webSafe)："
                    body += "<p style=\"margin:2px 0;font-size:13px;line-height:1.6;color:#6b7280;word-break:break-all;\">[\(i + 1)] \(labelPart)\(link.url.webSafe)</p>"
                }
            }
            let guardP = "<p style=\"font-size:0;line-height:0;margin:0;\">&nbsp;</p>"
            var full = "<section style=\"font-size:16px;line-height:1.75;color:\(palette.bodyText);text-align:left;\">\(guardP)\(body)\(guardP)</section>"
            if !missingImages.isEmpty {
                full += "<!--MISSING:\(missingImages.joined(separator: "\u{1F}"))-->"
            }
            return full
        }

        private mutating func enter(_ idx: Int) {
            chunk = doc.chunks[idx]
            text = doc.local(idx, whole)
        }

        private func words(_ node: Node) -> String {
            chunk.read(node, in: text) { $0.string(0, $0.count) }
        }

        private mutating func renderBlocks(from: Int, to: Int, listDepth: Int) -> String {
            var out = ""
            var at = from
            let leftMargin = listDepth > 0 ? "margin-left:\(listDepth * 20)px;" : ""
            while at < to {
                let node = chunk.nodes[at]
                let stop = Int(node.stop)
                switch node.kind {
                case .heading(let lv):
                    if lv == 1 && skipFirstH1 && !skippedH1 {
                        skippedH1 = true
                        at = stop
                        continue
                    }
                    let safeLv = max(2, Int(lv))
                    let inner = renderInlines(from: at + 1, to: stop)
                    out += "\(palette.headingOpen(safeLv, theme: theme))\(inner)</h\(min(6, safeLv))>"
                    at = stop

                case .paragraph:
                    if chunk.isFormula(at) {
                        out += FormulaSvgWriter.render(words(chunk.nodes[at + 1]), isDisplay: true)
                    } else {
                        let inner = renderInlines(from: at + 1, to: stop)
                        if !inner.isEmpty {
                            out += "<p style=\"margin:0 0 16px;\(leftMargin)line-height:1.75;\">\(inner)</p>"
                        }
                    }
                    at = stop

                case .list:
                    out += renderList(at: at, depth: listDepth + 1)
                    at = stop

                case .quote:
                    let inner = renderBlocks(from: at + 1, to: stop, listDepth: 0)
                    out += "<section style=\"margin:16px 0;\(leftMargin)padding:10px 14px;border-left:\(palette.quoteBorder);background:\(palette.quoteBg);color:\(palette.bodyText);\">\(inner)</section>"
                    at = stop

                case .callout:
                    let kindName = chunk.names[Int(node.from)]
                    var bodyStart = at + 1
                    let titleHtml: String
                    if bodyStart < stop && chunk.nodes[bodyStart].kind == .calloutTitle {
                        let titleStop = Int(chunk.nodes[bodyStart].stop)
                        titleHtml = renderInlines(from: bodyStart + 1, to: titleStop)
                        bodyStart = titleStop
                    } else {
                        titleHtml = (PublishTreeWriter.calloutLabels[kindName] ?? kindName).webSafe
                    }
                    let bodyHtml = renderBlocks(from: bodyStart, to: stop, listDepth: 0)
                    out += "<section style=\"margin:16px 0;\(leftMargin)padding:12px 14px;border-left:\(palette.quoteBorder);background:\(palette.quoteBg);border-radius:6px;\"><p style=\"margin:0 0 6px;font-weight:bold;color:\(palette.accent);\">\(titleHtml)</p>\(bodyHtml)</section>"
                    at = stop

                case .code, .indented:
                    let lang = node.kind == .code ? PublishTreeWriter.fence(node, text).name : ""
                    out += renderCodeBlock(words(node), lang: lang, leftMargin: leftMargin)
                    at = stop

                case .diagram:
                    let src = words(node)
                    if let img = diagramResolver(src) {
                        let wAttr = img.pixelWidth.map { " data-w=\"\($0)\"" } ?? ""
                        out += "<p style=\"margin:16px 0;\(leftMargin)text-align:center;\"><img src=\"\(img.src.webSafe)\"\(wAttr) style=\"max-width:100%;display:block;margin:0 auto;\" alt=\"流程图\"/></p>"
                    } else {
                        out += renderCodeBlock(src, lang: "", leftMargin: leftMargin)
                    }
                    at = stop

                case .math:
                    out += FormulaSvgWriter.render(words(node), isDisplay: true)
                    at = stop

                case .table:
                    out += renderTable(at: at, leftMargin: leftMargin)
                    at = stop

                case .rule:
                    out += "<hr style=\"\(palette.ruleStyle)\"/>"
                    at = max(at + 1, stop)

                case .credential, .footnote, .definition, .comment, .blockId:
                    at = max(at + 1, stop)

                default:
                    at = max(at + 1, stop)
                }
            }
            return out
        }

        private mutating func renderList(at listIdx: Int, depth: Int) -> String {
            let listNode = chunk.nodes[listIdx]
            let startPos = Int(listNode.start)
            var digitEnd = startPos
            while digitEnd < text.count, isDigit(text.base[digitEnd]) { digitEnd += 1 }
            let startNum = Int(text.string(startPos, digitEnd))
            var counter = startNum ?? 1
            var out = ""

            var itemIdx = listIdx + 1
            let listStop = Int(listNode.stop)
            while itemIdx < listStop {
                let itemNode = chunk.nodes[itemIdx]
                let itemStop = Int(itemNode.stop)
                let bullet: String
                let indent: Int
                switch itemNode.kind {
                case .task(let isDone):
                    bullet = isDone ? "☑ " : "☐ "
                    indent = 20
                case .item:
                    if startNum != nil {
                        bullet = "\(counter). "
                        counter += 1
                        indent = 20
                    } else {
                        bullet = depth == 1 ? "• " : (depth == 2 ? "◦ " : "▪ ")
                        indent = 14
                    }
                default:
                    itemIdx = max(itemIdx + 1, itemStop)
                    continue
                }

                let padLeft = depth * 20
                var child = itemIdx + 1
                var emittedFirstLine = false
                while child < itemStop {
                    let cNode = chunk.nodes[child]
                    let cStop = Int(cNode.stop)
                    if cNode.kind == .paragraph && !chunk.isFormula(child) {
                        let inner = renderInlines(from: child + 1, to: cStop)
                        if !emittedFirstLine {
                            out += "<p style=\"margin:4px 0;padding-left:\(padLeft)px;text-indent:-\(indent)px;line-height:1.75;\"><span style=\"color:\(palette.accent);\">\(bullet)</span>\(inner)</p>"
                            emittedFirstLine = true
                        } else {
                            out += "<p style=\"margin:4px 0;padding-left:\(padLeft)px;line-height:1.75;\">\(inner)</p>"
                        }
                        child = cStop
                    } else {
                        if !emittedFirstLine {
                            out += "<p style=\"margin:4px 0;padding-left:\(padLeft)px;text-indent:-\(indent)px;line-height:1.75;\"><span style=\"color:\(palette.accent);\">\(bullet)</span></p>"
                            emittedFirstLine = true
                        }
                        out += renderBlocks(from: child, to: cStop, listDepth: depth)
                        child = cStop
                    }
                }
                itemIdx = itemStop
            }
            return out
        }

        private func renderCodeBlock(_ source: String, lang: String, leftMargin: String) -> String {
            let borderCss = palette.codeBorder == "none" ? "" : "border:\(palette.codeBorder);"
            var colored = ""
            let units = source.units
            units.withUnsafeBufferPointer { buf in
                if let base = buf.baseAddress {
                    let all = Units(base, count: buf.count)
                    var pos = 0
                    for tok in CodeLanguage.named(lang)?.tokens(of: all) ?? [] {
                        colored += formatCodeSegment(all.string(pos, tok.range.lowerBound))
                        let color = switch tok.ink {
                        case .keyword: palette.kwColor
                        case .string: palette.strColor
                        case .name: palette.fnColor
                        case .number: palette.numColor
                        case .comment: palette.cmtColor
                        }
                        colored += "<span style=\"color:\(color);\">\(formatCodeSegment(all.string(tok.range.lowerBound, tok.range.upperBound)))</span>"
                        pos = tok.range.upperBound
                    }
                    colored += formatCodeSegment(all.string(pos, all.count))
                } else {
                    colored = formatCodeSegment(source)
                }
            }
            if colored.hasSuffix("<br/>") {
                colored.removeLast(5)
            }
            return "<pre style=\"margin:16px 0;\(leftMargin)overflow-x:auto;padding:14px 16px;background:\(palette.codeBg);color:\(palette.codeText);\(borderCss)border-radius:8px;\" data-ignore-width><code style=\"display:block;white-space:pre;font-family:Menlo,Consolas,monospace;font-size:14px;line-height:1.7;\">\(colored)</code></pre>"
        }

        private func formatCodeSegment(_ seg: String) -> String {
            var out = ""
            let expanded = seg.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\t", with: "    ")
            var atLineStart = false
            for sc in expanded.unicodeScalars {
                switch sc {
                case "\n":
                    out += "<br/>"
                    atLineStart = true
                case " ":
                    out += atLineStart ? "&nbsp;" : " "
                case "&":
                    out += "&amp;"; atLineStart = false
                case "<":
                    out += "&lt;"; atLineStart = false
                case ">":
                    out += "&gt;"; atLineStart = false
                case "\"":
                    out += "&quot;"; atLineStart = false
                default:
                    out.unicodeScalars.append(sc)
                    atLineStart = false
                }
            }
            return out
        }

        private mutating func renderTable(at tableIdx: Int, leftMargin: String) -> String {
            var out = "<section style=\"margin:16px 0;\(leftMargin)max-width:100%;overflow-x:auto;\" data-ignore-width><table style=\"width:100%;border-collapse:collapse;font-size:14px;\">"
            var inBody = false
            var rowIdx = tableIdx + 1
            let tableStop = Int(chunk.nodes[tableIdx].stop)
            while rowIdx < tableStop {
                let rNode = chunk.nodes[rowIdx]
                let rStop = Int(rNode.stop)
                guard case .row(let isHead) = rNode.kind else { rowIdx = max(rowIdx + 1, rStop); continue }
                if isHead {
                    out += "<thead><tr>"
                } else {
                    if !inBody { out += "<tbody>"; inBody = true }
                    out += "<tr>"
                }
                var cellIdx = rowIdx + 1
                while cellIdx < rStop {
                    let cNode = chunk.nodes[cellIdx]
                    let cStop = Int(cNode.stop)
                    guard case .cell(let align) = cNode.kind else { cellIdx = max(cellIdx + 1, cStop); continue }
                    let alignCss = switch align {
                    case .center: "text-align:center;"
                    case .end: "text-align:right;"
                    default: "text-align:left;"
                    }
                    let inner = renderInlines(from: cellIdx + 1, to: cStop)
                    if isHead {
                        out += "<th style=\"border:1px solid \(palette.tableBorder);padding:8px 10px;background:\(palette.tableHeadBg);font-weight:bold;\(alignCss)\">\(inner)</th>"
                    } else {
                        out += "<td style=\"border:1px solid \(palette.tableBorder);padding:8px 10px;\(alignCss)\">\(inner)</td>"
                    }
                    cellIdx = cStop
                }
                out += isHead ? "</tr></thead>" : "</tr>"
                rowIdx = rStop
            }
            if inBody { out += "</tbody>" }
            out += "</table></section>"
            return out
        }

        private mutating func renderInlineChildrenPlainOrStyled(from: Int, to: Int) -> String {
            var out = ""
            var at = from
            while at < to {
                let node = chunk.nodes[at]
                let stop = Int(node.stop)
                if node.kind == .paragraph {
                    out += renderInlines(from: at + 1, to: stop)
                    at = stop
                } else {
                    at = max(at + 1, stop)
                }
            }
            return out
        }

        private mutating func renderInlines(from: Int, to: Int) -> String {
            var out = ""
            var at = from
            while at < to {
                let node = chunk.nodes[at]
                let stop = Int(node.stop)
                switch node.kind {
                case .text, .escape:
                    out += words(node).webSafe
                    at += 1
                case .softBreak:
                    if !joinsWithoutSpace(at) { out += " " }
                    at += 1
                case .hardBreak:
                    out += "<br/>"
                    at += 1
                case .codeSpan:
                    out += "<code style=\"padding:2px 5px;border-radius:4px;background:\(palette.inlineCodeBg);color:\(palette.inlineCodeText);font-family:Menlo,Consolas,monospace;font-size:14px;\">\(words(node).webSafe)</code>"
                    at += 1
                case .mathSpan(let isDisp):
                    out += FormulaSvgWriter.render(words(node), isDisplay: isDisp)
                    at += 1
                case .strong:
                    out += "<strong style=\"font-weight:bold;color:\(palette.headingText);\">\(renderInlines(from: at + 1, to: stop))</strong>"
                    at = stop
                case .emphasis:
                    out += "<em style=\"font-style:italic;\">\(renderInlines(from: at + 1, to: stop))</em>"
                    at = stop
                case .strike:
                    out += "<del style=\"color:#8a8a8a;\">\(renderInlines(from: at + 1, to: stop))</del>"
                    at = stop
                case .highlight:
                    out += "<span style=\"background:\(palette.highlightBg);padding:1px 3px;border-radius:3px;\">\(renderInlines(from: at + 1, to: stop))</span>"
                    at = stop
                case .link:
                    out += renderWeChatLink(at: at, stop: stop, node: node)
                    at = stop
                case .footnoteMark:
                    let num = registerFootnote(chunk.names[Int(node.from)])
                    if num > 0 {
                        out += "<sup style=\"font-size:12px;color:\(palette.accent);\">[\(num)]</sup>"
                    }
                    at += 1
                case .commentSpan, .blockIdSpan, .htmlSpan:
                    at = max(at + 1, stop)
                default:
                    at = max(at + 1, stop)
                }
            }
            return out
        }

        private mutating func renderWeChatLink(at: Int, stop: Int, node: Node) -> String {
            let link = chunk.links[Int(node.from)]
            if let picTarget = link.picture {
                let lower = picTarget.lowercased()
                if lower.hasSuffix(".mp4") || lower.hasSuffix(".mov") || lower.hasSuffix(".mp3") || lower.hasSuffix(".m4a") || lower.hasSuffix(".wav") {
                    let name = picTarget.split(separator: "/").last.map(String.init) ?? picTarget
                    return "（此处有媒体：\(name.webSafe)）"
                }
                var plain = PlainText(chunk, text)
                let rawLabel = link.kind == .embed ? (link.label ?? "") : plain.string(of: at)
                let alt = rawLabel.split(separator: "|").first.map(String.init) ?? rawLabel
                if let resolved = imageResolver(picTarget), !resolved.src.hasPrefix("file:") {
                    let wAttr = resolved.pixelWidth.map { " data-w=\"\($0)\"" } ?? ""
                    return "<img src=\"\(resolved.src.webSafe)\"\(wAttr) style=\"max-width:100%;display:block;margin:12px auto;\" alt=\"\(alt.webSafe)\"/>"
                } else if link.target.isExternal && (picTarget.hasPrefix("http://") || picTarget.hasPrefix("https://")) {
                    return "<img src=\"\(picTarget.webSafe)\" style=\"max-width:100%;display:block;margin:12px auto;\" alt=\"\(alt.webSafe)\"/>"
                } else {
                    missingImages.append(picTarget)
                    return "<span>（图片：\(alt.isEmpty ? picTarget.webSafe : alt.webSafe)）</span>"
                }
            }

            if link.kind == .wiki || link.kind == .embed {
                return link.shown.webSafe
            }

            let innerHtml = renderInlines(from: at + 1, to: stop)
            var plain = PlainText(chunk, text)
            let plainLabel = plain.string(of: at).trimmingCharacters(in: .whitespacesAndNewlines)

            guard link.target.isExternal else {
                return innerHtml
            }
            let url = link.target.url.trimmingCharacters(in: .whitespacesAndNewlines)
            if url.lowercased().hasPrefix("https://mp.weixin.qq.com/") || url.lowercased().hasPrefix("http://mp.weixin.qq.com/") {
                return "<a href=\"\(url.webSafe)\" style=\"color:\(palette.accent);text-decoration:underline;\">\(innerHtml)</a>"
            }
            guard url.lowercased().hasPrefix("http://") || url.lowercased().hasPrefix("https://") else {
                return innerHtml
            }
            if plainLabel == url {
                return url.webSafe
            }
            let num: Int
            if let existing = extIndexByUrl[url] {
                num = existing
            } else {
                extLinks.append((label: plainLabel, url: url))
                num = extLinks.count
                extIndexByUrl[url] = num
            }
            return "<span style=\"color:\(palette.accent);\">\(innerHtml)</span><sup style=\"font-size:12px;color:#8a8a8a;\">[\(num)]</sup>"
        }

        private mutating func registerFootnote(_ rawName: String) -> Int {
            let folded = Names.fold(rawName)
            if let existing = footnoteMap[folded] { return existing }
            for (cIdx, ch) in doc.chunks.enumerated() where ch.notes.contains(where: { Names.fold($0) == folded }) {
                for (nIdx, nd) in ch.nodes.enumerated() where nd.kind == .footnote && Names.fold(ch.names[Int(nd.from)]) == folded {
                    footnoteOrder.append((folded, cIdx, nIdx))
                    let num = footnoteOrder.count
                    footnoteMap[folded] = num
                    return num
                }
            }
            return 0
        }

        private func joinsWithoutSpace(_ at: Int) -> Bool {
            guard at > 0, at + 1 < chunk.nodes.count else { return false }
            guard chunk.nodes[at - 1].kind == .text, chunk.nodes[at + 1].kind == .text else { return false }
            guard let l = words(chunk.nodes[at - 1]).unicodeScalars.last,
                  let r = words(chunk.nodes[at + 1]).unicodeScalars.first else { return false }
            return l.joinsWithoutSpace && r.joinsWithoutSpace
        }
    }

    // MARK: 2. 知乎 / 干净语义 HTML（无 `style=`、公式用 `Formula-image`、去 `credential`）

    public static func renderZhihuHtml(
        markdown: String,
        imageUrlResolver: @escaping (String) -> String? = { _ in nil }
    ) -> String {
        let doc = Document(markdown)
        return doc.read { whole in
            var pen = ZhihuPen(doc: doc, whole: whole, imageUrlResolver: imageUrlResolver)
            return pen.write()
        }
    }

    private struct ZhihuPen {
        let doc: Document
        let whole: Units
        let imageUrlResolver: (String) -> String?
        private var chunk = Chunk()
        private var text: Units
        private var skippedFirstH1 = false

        init(doc: Document, whole: Units, imageUrlResolver: @escaping (String) -> String?) {
            self.doc = doc
            self.whole = whole
            self.imageUrlResolver = imageUrlResolver
            self.text = whole
        }

        mutating func write() -> String {
            var out = ""
            for cIdx in doc.chunks.indices {
                chunk = doc.chunks[cIdx]
                text = doc.local(cIdx, whole)
                out += walkBlocks(0, chunk.nodes.count)
            }
            return out
        }

        private func words(_ n: Node) -> String { chunk.read(n, in: text) { $0.string(0, $0.count) } }

        private mutating func walkBlocks(_ from: Int, _ to: Int) -> String {
            var out = ""
            var at = from
            while at < to {
                let n = chunk.nodes[at]
                let stop = Int(n.stop)
                switch n.kind {
                case .heading(let lv):
                    if lv == 1 && !skippedFirstH1 {
                        skippedFirstH1 = true
                        at = stop
                        continue
                    }
                    let tag = lv <= 2 ? "h2" : "h3"
                    out += "<\(tag)>\(walkInlines(at + 1, stop))</\(tag)>\n"
                    at = stop
                case .paragraph:
                    if chunk.isFormula(at) {
                        let tex = words(chunk.nodes[at + 1]).trimmingCharacters(in: .whitespacesAndNewlines)
                        out += "<p><img class=\"Formula-image\" data-eeimg=\"true\" src=\"\" alt=\"\((tex + "\\\\").webSafe)\"></p>\n"
                    } else {
                        let inner = walkInlines(at + 1, stop)
                        if !inner.isEmpty { out += "<p>\(inner)</p>\n" }
                    }
                    at = stop
                case .list:
                    let startPos = Int(n.start)
                    var d = startPos
                    while d < text.count, isDigit(text.base[d]) { d += 1 }
                    let tag = d > startPos ? "ol" : "ul"
                    out += "<\(tag)>\n"
                    var item = at + 1
                    while item < stop {
                        let iNode = chunk.nodes[item]
                        let iStop = Int(iNode.stop)
                        let prefix: String
                        if case .task(let done) = iNode.kind { prefix = done ? "[x] " : "[ ] " } else { prefix = "" }
                        out += "<li>\(prefix)\(walkListItem(item + 1, iStop))</li>\n"
                        item = iStop
                    }
                    out += "</\(tag)>\n"
                    at = stop
                case .quote, .callout:
                    out += "<blockquote>\(walkBlocks(at + 1, stop))</blockquote>\n"
                    at = stop
                case .code, .indented:
                    let lang = n.kind == .code ? PublishTreeWriter.fence(n, text).name : ""
                    let langAttr = lang.isEmpty ? "" : " lang=\"\(lang.webSafe)\""
                    out += "<pre\(langAttr)><code>\(words(n).webSafe)</code></pre>\n"
                    at = stop
                case .math:
                    let tex = words(n).trimmingCharacters(in: .whitespacesAndNewlines)
                    out += "<p><img class=\"Formula-image\" data-eeimg=\"true\" src=\"\" alt=\"\((tex + "\\\\").webSafe)\"></p>\n"
                    at = stop
                case .table:
                    out += "<table><tbody>\n"
                    var r = at + 1
                    while r < stop {
                        let rn = chunk.nodes[r], rs = Int(rn.stop)
                        if case .row(let isHead) = rn.kind {
                            out += "<tr>"
                            var c = r + 1
                            while c < rs {
                                let cn = chunk.nodes[c], cs = Int(cn.stop)
                                let cellTag = isHead ? "th" : "td"
                                out += "<\(cellTag)>\(walkInlines(c + 1, cs))</\(cellTag)>"
                                c = cs
                            }
                            out += "</tr>\n"
                        }
                        r = rs
                    }
                    out += "</tbody></table>\n"
                    at = stop
                case .rule:
                    out += "<hr>\n"
                    at = max(at + 1, stop)
                case .credential, .footnote, .definition, .comment, .blockId, .calloutTitle:
                    at = max(at + 1, stop)
                default:
                    at = max(at + 1, stop)
                }
            }
            return out
        }

        private mutating func walkListItem(_ from: Int, _ to: Int) -> String {
            var out = ""
            var at = from
            while at < to {
                let n = chunk.nodes[at], stop = Int(n.stop)
                if n.kind == .paragraph && !chunk.isFormula(at) {
                    out += walkInlines(at + 1, stop)
                } else {
                    out += walkBlocks(at, stop)
                }
                at = stop
            }
            return out
        }

        private mutating func walkInlines(_ from: Int, _ to: Int) -> String {
            var out = ""
            var at = from
            while at < to {
                let n = chunk.nodes[at], stop = Int(n.stop)
                switch n.kind {
                case .text, .escape: out += words(n).webSafe; at += 1
                case .softBreak: out += " "; at += 1
                case .hardBreak: out += "<br>"; at += 1
                case .codeSpan: out += "<code>\(words(n).webSafe)</code>"; at += 1
                case .mathSpan(let isDisp):
                    let tex = words(n).trimmingCharacters(in: .whitespacesAndNewlines)
                    let alt = isDisp ? tex + "\\\\" : tex
                    out += "<img class=\"Formula-image\" data-eeimg=\"true\" src=\"\" alt=\"\(alt.webSafe)\">"
                    at += 1
                case .strong: out += "<strong>\(walkInlines(at + 1, stop))</strong>"; at = stop
                case .emphasis: out += "<em>\(walkInlines(at + 1, stop))</em>"; at = stop
                case .strike: out += "<del>\(walkInlines(at + 1, stop))</del>"; at = stop
                case .highlight: out += "<strong>\(walkInlines(at + 1, stop))</strong>"; at = stop
                case .link:
                    let ln = chunk.links[Int(n.from)]
                    if let pic = ln.picture {
                        var plain = PlainText(chunk, text)
                        let alt = ln.kind == .embed ? (ln.label ?? "") : plain.string(of: at)
                        let src = imageUrlResolver(pic) ?? (ln.target.isExternal ? pic : "")
                        if !src.isEmpty {
                            out += "<figure><img src=\"\(src.webSafe)\" alt=\"\(alt.webSafe)\">\(alt.isEmpty ? "" : "<figcaption>\(alt.webSafe)</figcaption>")</figure>"
                        }
                    } else if ln.kind == .wiki || ln.kind == .embed {
                        out += ln.shown.webSafe
                    } else if ln.target.isExternal {
                        out += "<a href=\"\(ln.target.url.webSafe)\">\(walkInlines(at + 1, stop))</a>"
                    } else {
                        out += walkInlines(at + 1, stop)
                    }
                    at = stop
                default:
                    at = max(at + 1, stop)
                }
            }
            return out
        }
    }

    // MARK: 3. 掘金 / CSDN 干净标准 Markdown（去账号块、去文件头、展开双链、可选替换图床链接）

    public static func renderStandardMarkdown(
        markdown: String,
        imageUrlResolver: (String) -> String? = { _ in nil }
    ) -> String {
        let analysis = analyze(markdown)
        var lines = markdown.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
        // 剥离 YAML 文件头
        if lines.first == "---", let endIdx = lines.dropFirst().firstIndex(of: "---") {
            lines.removeSubrange(0...endIdx)
        }
        // 剥离 credential 围栏块与 %%注释%%
        var cleaned: [String] = []
        var inCred = false
        var credFence = ""
        for line in lines {
            let t = line.trimmingCharacters(in: .whitespaces)
            if !inCred {
                if (t.hasPrefix("```") || t.hasPrefix("~~~")),
                   t.drop(while: { $0 == "`" || $0 == "~" }).trimmingCharacters(in: .whitespaces).lowercased().hasPrefix("credential") {
                    inCred = true
                    credFence = String(t.prefix(while: { $0 == "`" || $0 == "~" }))
                    continue
                }
                if t.hasPrefix("%%") && t.hasSuffix("%%") && t.count >= 4 { continue }
                if t.hasPrefix("> [!") && t.contains("]") {
                    if let close = t.firstIndex(of: "]") {
                        let rest = t[t.index(after: close)...].trimmingCharacters(in: .whitespaces)
                        let kind = t.dropFirst(4).prefix(while: { $0 != "]" }).lowercased()
                        let label = rest.isEmpty ? (calloutLabels[kind] ?? kind) : rest
                        cleaned.append("> **\(label)**")
                        continue
                    }
                }
                cleaned.append(rewriteMarkdownLine(line, imageUrlResolver: imageUrlResolver))
            } else if t.hasPrefix(credFence) && t.drop(while: { $0 == credFence.first }).trimmingCharacters(in: .whitespaces).isEmpty {
                inCred = false
            }
        }
        _ = analysis
        return cleaned.joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines) + "\n"
    }

    private static func rewriteMarkdownLine(_ line: String, imageUrlResolver: (String) -> String?) -> String {
        var res = line
        // 替换 ![[图]] 或 [[目标|显示]]
        while let start = res.range(of: "[[") {
            let isEmbed = start.lowerBound > res.startIndex && res[res.index(before: start.lowerBound)] == "!"
            guard let end = res.range(of: "]]", range: start.upperBound..<res.endIndex) else { break }
            let inner = String(res[start.upperBound..<end.lowerBound])
            let parts = inner.split(separator: "|", maxSplits: 1).map(String.init)
            let target = parts[0]
            let display = parts.count > 1 ? parts[1] : (target.split(separator: "#").first.map(String.init) ?? target)
            let replaceStart = isEmbed ? res.index(before: start.lowerBound) : start.lowerBound
            if isEmbed, let url = imageUrlResolver(target) {
                res.replaceSubrange(replaceStart..<end.upperBound, with: "![\(display)](\(url))")
            } else {
                res.replaceSubrange(replaceStart..<end.upperBound, with: display)
            }
        }
        // 替换 ![alt](localPath)
        if let bang = res.range(of: "![") {
            if let mid = res.range(of: "](", range: bang.upperBound..<res.endIndex),
               let close = res.range(of: ")", range: mid.upperBound..<res.endIndex) {
                let target = String(res[mid.upperBound..<close.lowerBound])
                if let mapped = imageUrlResolver(target) {
                    res.replaceSubrange(mid.upperBound..<close.lowerBound, with: mapped)
                }
            }
        }
        return res
    }

    // MARK: 4. 小红书纯文字（标题 + 干净可读纯文字 + 字数，去账号块与 Markdown 标记）

    public static func renderXiaohongshu(markdown: String, fallbackTitle: String = "") -> XiaohongshuRenderedPost {
        let analysis = analyze(markdown)
        let title = (analysis.title ?? fallbackTitle).trimmingCharacters(in: .whitespacesAndNewlines)
        var paragraphs: [String] = []
        var skippedTitleHeading = false
        for block in analysis.blocks {
            if block.kind == .credential { continue }
            let t = block.text.trimmingCharacters(in: .whitespacesAndNewlines)
            if t.isEmpty { continue }
            switch block.kind {
            case .heading:
                if !skippedTitleHeading && t == title {
                    skippedTitleHeading = true
                    continue
                }
                paragraphs.append("【\(t)】")
            case .listItem:
                paragraphs.append("• \(t)")
            case .quote, .callout:
                paragraphs.append("「\(t)」")
            case .code, .diagram, .math, .paragraph, .table, .footnote, .html:
                paragraphs.append(t)
            case .credential:
                break
            }
        }
        let body = paragraphs.joined(separator: "\n\n")
        let count = body.unicodeScalars.filter { !$0.properties.isWhitespace }.count
        return XiaohongshuRenderedPost(title: title, text: body, wordCount: count)
    }
}

// MARK: - Word (.docx) 严格 XSD 顺序 OOXML 部件写出器（直接从 `Document` 树与 `Formula` 写出）

public struct DocxImageSlot: Equatable, Sendable {
    public var rId: String
    public var mediaFileName: String
    public var targetPath: String
    public var cxEmu: Int
    public var cyEmu: Int

    public init(rId: String, mediaFileName: String, targetPath: String, cxEmu: Int, cyEmu: Int) {
        self.rId = rId
        self.mediaFileName = mediaFileName
        self.targetPath = targetPath
        self.cxEmu = cxEmu
        self.cyEmu = cyEmu
    }
}

public struct DocxPackageDraft: Equatable, Sendable {
    /// ZIP 条目名 -> UTF-8 XML 文本
    public var xmlParts: [String: String]
    /// 被正文引用的图片槽位
    public var images: [DocxImageSlot]
    public var warnings: [String]

    public init(xmlParts: [String: String], images: [DocxImageSlot], warnings: [String]) {
        self.xmlParts = xmlParts
        self.images = images
        self.warnings = warnings
    }
}

public enum DocxXmlWriter {
    public static func write(
        markdown: String,
        title fallbackTitle: String = "未命名",
        author: String = "Markio",
        createdIso: String = "2026-12-24T00:00:00Z",
        modifiedIso: String = "2026-12-24T00:00:00Z",
        imageSizer: @escaping (String) -> (ext: String, cxEmu: Int, cyEmu: Int)? = { _ in nil }
    ) -> DocxPackageDraft {
        let doc = Document(markdown)
        let analysis = analyze(markdown)
        let docTitle = (analysis.title ?? fallbackTitle).trimmingCharacters(in: .whitespacesAndNewlines)

        return doc.read { whole in
            var pen = DocxPen(doc: doc, whole: whole, imageSizer: imageSizer)
            let bodyXml = pen.writeBody()
            let hasFootnotes = !pen.footnotesXmlList.isEmpty

            var parts: [String: String] = [:]
            parts["[Content_Types].xml"] = buildContentTypes(hasFootnotes: hasFootnotes, imageExts: Set(pen.images.map { $0.mediaFileName.split(separator: ".").last.map(String.init) ?? "png" }))
            parts["_rels/.rels"] = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/></Relationships>
            """
            parts["docProps/core.xml"] = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><dcterms:created xsi:type="dcterms:W3CDTF">\(FormulaOmmlWriter.xmlSafe(createdIso))</dcterms:created><dc:creator>\(FormulaOmmlWriter.xmlSafe(author))</dc:creator><dc:language>zh-CN</dc:language><dcterms:modified xsi:type="dcterms:W3CDTF">\(FormulaOmmlWriter.xmlSafe(modifiedIso))</dcterms:modified><dc:title>\(FormulaOmmlWriter.xmlSafe(docTitle))</dc:title></cp:coreProperties>
            """
            parts["word/styles.xml"] = stylesXml
            parts["word/numbering.xml"] = buildNumberingXml(orderedStarts: pen.orderedListStarts)
            parts["word/settings.xml"] = buildSettingsXml(hasFootnotes: hasFootnotes)
            parts["word/footer1.xml"] = footerXml
            parts["word/_rels/document.xml.rels"] = pen.buildDocumentRels(hasFootnotes: hasFootnotes)
            if hasFootnotes {
                parts["word/footnotes.xml"] = pen.buildFootnotesXml()
                if !pen.footnoteHyperlinks.isEmpty {
                    parts["word/_rels/footnotes.xml.rels"] = pen.buildFootnoteRels()
                }
            }
            parts["word/document.xml"] = bodyXml
            return DocxPackageDraft(xmlParts: parts, images: pen.images, warnings: pen.warnings)
        }
    }

    private static func buildContentTypes(hasFootnotes: Bool, imageExts: Set<String>) -> String {
        var out = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
        out += "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
        out += "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
        var exts = imageExts
        exts.insert("png")
        for ext in exts.sorted() {
            let mime = switch ext.lowercased() {
            case "jpg", "jpeg": "image/jpeg"
            case "gif": "image/gif"
            case "svg": "image/svg+xml"
            default: "image/png"
            }
            out += "<Default Extension=\"\(ext)\" ContentType=\"\(mime)\"/>"
        }
        out += "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>"
        out += "<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>"
        out += "<Override PartName=\"/word/numbering.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml\"/>"
        out += "<Override PartName=\"/word/settings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml\"/>"
        out += "<Override PartName=\"/word/footer1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml\"/>"
        if hasFootnotes {
            out += "<Override PartName=\"/word/footnotes.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footnotes+xml\"/>"
        }
        out += "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>"
        out += "</Types>"
        return out
    }

    private static func buildSettingsXml(hasFootnotes: Bool) -> String {
        let fnPr = hasFootnotes ? "<w:footnotePr><w:footnote w:id=\"-1\"/><w:footnote w:id=\"0\"/></w:footnotePr>" : ""
        return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<w:settings xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"><w:zoom w:percent=\"100\"/><w:defaultTabStop w:val=\"420\"/><w:characterSpacingControl w:val=\"compressPunctuation\"/>\(fnPr)<w:compat><w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"15\"/></w:compat><m:mathPr><m:mathFont m:val=\"Cambria Math\"/><m:defJc m:val=\"centerGroup\"/><m:intLim m:val=\"subSup\"/><m:naryLim m:val=\"undOvr\"/></m:mathPr><w:themeFontLang w:val=\"en-US\" w:eastAsia=\"zh-CN\"/><w:decimalSymbol w:val=\".\"/><w:listSeparator w:val=\",\"/></w:settings>"
    }

    private static let footerXml = """
    <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
    <w:ftr xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:p><w:pPr><w:pStyle w:val="Footer"/><w:jc w:val="center"/></w:pPr><w:r><w:fldChar w:fldCharType="begin"/></w:r><w:r><w:instrText xml:space="preserve"> PAGE </w:instrText></w:r><w:r><w:fldChar w:fldCharType="separate"/></w:r><w:r><w:t>1</w:t></w:r><w:r><w:fldChar w:fldCharType="end"/></w:r></w:p></w:ftr>
    """

    private static let stylesXml = """
    <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
    <w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:eastAsia="宋体" w:cs="Times New Roman"/><w:sz w:val="22"/><w:szCs w:val="22"/><w:lang w:val="en-US" w:eastAsia="zh-CN" w:bidi="ar-SA"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after="160" w:line="360" w:lineRule="auto"/></w:pPr></w:pPrDefault></w:docDefaults>\
    <w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/><w:qFormat/></w:style>\
    <w:style w:type="character" w:default="1" w:styleId="DefaultParagraphFont"><w:name w:val="Default Paragraph Font"/><w:uiPriority w:val="1"/><w:semiHidden/></w:style>\
    <w:style w:type="table" w:default="1" w:styleId="TableNormal"><w:name w:val="Normal Table"/><w:uiPriority w:val="99"/><w:semiHidden/><w:tblPr><w:tblInd w:w="0" w:type="dxa"/><w:tblCellMar><w:top w:w="0" w:type="dxa"/><w:left w:w="108" w:type="dxa"/><w:bottom w:w="0" w:type="dxa"/><w:right w:w="108" w:type="dxa"/></w:tblCellMar></w:tblPr></w:style>\
    <w:style w:type="numbering" w:default="1" w:styleId="NoList"><w:name w:val="No List"/><w:uiPriority w:val="99"/><w:semiHidden/></w:style>\
    <w:style w:type="paragraph" w:styleId="heading1"><w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:uiPriority w:val="9"/><w:qFormat/><w:pPr><w:keepNext/><w:keepLines/><w:spacing w:before="360" w:after="120"/><w:outlineLvl w:val="0"/></w:pPr><w:rPr><w:rFonts w:eastAsia="黑体"/><w:b/><w:bCs/><w:sz w:val="36"/></w:rPr></w:style>\
    <w:style w:type="paragraph" w:styleId="heading2"><w:name w:val="heading 2"/><w:basedOn w:val="heading1"/><w:next w:val="Normal"/><w:uiPriority w:val="9"/><w:qFormat/><w:pPr><w:outlineLvl w:val="1"/></w:pPr><w:rPr><w:sz w:val="30"/></w:rPr></w:style>\
    <w:style w:type="paragraph" w:styleId="heading3"><w:name w:val="heading 3"/><w:basedOn w:val="heading1"/><w:next w:val="Normal"/><w:uiPriority w:val="9"/><w:qFormat/><w:pPr><w:outlineLvl w:val="2"/></w:pPr><w:rPr><w:sz w:val="26"/></w:rPr></w:style>\
    <w:style w:type="paragraph" w:styleId="heading4"><w:name w:val="heading 4"/><w:basedOn w:val="heading1"/><w:next w:val="Normal"/><w:uiPriority w:val="9"/><w:qFormat/><w:pPr><w:outlineLvl w:val="3"/></w:pPr><w:rPr><w:sz w:val="24"/></w:rPr></w:style>\
    <w:style w:type="paragraph" w:styleId="heading5"><w:name w:val="heading 5"/><w:basedOn w:val="heading1"/><w:next w:val="Normal"/><w:uiPriority w:val="9"/><w:qFormat/><w:pPr><w:outlineLvl w:val="4"/></w:pPr><w:rPr><w:sz w:val="22"/></w:rPr></w:style>\
    <w:style w:type="paragraph" w:styleId="heading6"><w:name w:val="heading 6"/><w:basedOn w:val="heading1"/><w:next w:val="Normal"/><w:uiPriority w:val="9"/><w:qFormat/><w:pPr><w:outlineLvl w:val="5"/></w:pPr><w:rPr><w:color w:val="595959"/><w:sz w:val="22"/></w:rPr></w:style>\
    <w:style w:type="paragraph" w:styleId="ListParagraph"><w:name w:val="List Paragraph"/><w:basedOn w:val="Normal"/><w:uiPriority w:val="34"/><w:qFormat/><w:pPr><w:spacing w:after="40"/></w:pPr></w:style>\
    <w:style w:type="paragraph" w:styleId="Quote"><w:name w:val="Quote"/><w:basedOn w:val="Normal"/><w:uiPriority w:val="29"/><w:qFormat/><w:pPr><w:pBdr><w:left w:val="single" w:sz="18" w:space="10" w:color="BFBFBF"/></w:pBdr><w:ind w:left="284"/></w:pPr><w:rPr><w:color w:val="595959"/></w:rPr></w:style>\
    <w:style w:type="paragraph" w:customStyle="1" w:styleId="CalloutBox"><w:name w:val="Callout Box"/><w:basedOn w:val="Normal"/><w:qFormat/><w:pPr><w:pBdr><w:left w:val="single" w:sz="24" w:space="10" w:color="1F5F8B"/></w:pBdr><w:shd w:val="clear" w:color="auto" w:fill="F2F7FA"/><w:spacing w:after="80"/><w:ind w:left="284"/></w:pPr></w:style>\
    <w:style w:type="paragraph" w:styleId="HTMLPreformatted"><w:name w:val="HTML Preformatted"/><w:basedOn w:val="Normal"/><w:uiPriority w:val="99"/><w:pPr><w:pBdr><w:top w:val="single" w:sz="4" w:space="6" w:color="D9D9D9"/><w:left w:val="single" w:sz="4" w:space="6" w:color="D9D9D9"/><w:bottom w:val="single" w:sz="4" w:space="6" w:color="D9D9D9"/><w:right w:val="single" w:sz="4" w:space="6" w:color="D9D9D9"/></w:pBdr><w:shd w:val="clear" w:color="auto" w:fill="F6F6F6"/><w:wordWrap w:val="0"/><w:autoSpaceDE w:val="0"/><w:autoSpaceDN w:val="0"/><w:spacing w:after="0" w:line="276" w:lineRule="auto"/><w:ind w:left="142" w:right="142"/><w:jc w:val="left"/></w:pPr><w:rPr><w:rFonts w:ascii="Consolas" w:hAnsi="Consolas" w:cs="Consolas"/><w:noProof/><w:sz w:val="19"/></w:rPr></w:style>\
    <w:style w:type="character" w:styleId="HTMLCode"><w:name w:val="HTML Code"/><w:uiPriority w:val="99"/><w:rPr><w:rFonts w:ascii="Consolas" w:hAnsi="Consolas" w:cs="Consolas"/><w:noProof/><w:sz w:val="20"/><w:shd w:val="clear" w:color="auto" w:fill="F2F2F2"/></w:rPr></w:style>\
    <w:style w:type="character" w:styleId="Hyperlink"><w:name w:val="Hyperlink"/><w:uiPriority w:val="99"/><w:rPr><w:color w:val="0563C1"/><w:u w:val="single"/></w:rPr></w:style>\
    <w:style w:type="paragraph" w:styleId="Caption"><w:name w:val="caption"/><w:basedOn w:val="Normal"/><w:uiPriority w:val="35"/><w:qFormat/><w:pPr><w:jc w:val="center"/></w:pPr><w:rPr><w:color w:val="595959"/><w:sz w:val="19"/></w:rPr></w:style>\
    <w:style w:type="paragraph" w:styleId="FootnoteText"><w:name w:val="footnote text"/><w:basedOn w:val="Normal"/><w:uiPriority w:val="99"/><w:pPr><w:snapToGrid w:val="0"/><w:spacing w:after="0" w:line="240" w:lineRule="auto"/><w:jc w:val="left"/></w:pPr><w:rPr><w:sz w:val="18"/></w:rPr></w:style>\
    <w:style w:type="character" w:styleId="FootnoteReference"><w:name w:val="footnote reference"/><w:uiPriority w:val="99"/><w:rPr><w:vertAlign w:val="superscript"/></w:rPr></w:style>\
    <w:style w:type="paragraph" w:styleId="Footer"><w:name w:val="footer"/><w:basedOn w:val="Normal"/><w:uiPriority w:val="99"/><w:pPr><w:spacing w:after="0" w:line="240" w:lineRule="auto"/></w:pPr><w:rPr><w:sz w:val="18"/></w:rPr></w:style>\
    <w:style w:type="table" w:styleId="TableGrid"><w:name w:val="Table Grid"/><w:basedOn w:val="TableNormal"/><w:uiPriority w:val="39"/><w:pPr><w:spacing w:after="0" w:line="300" w:lineRule="auto"/></w:pPr><w:tblPr><w:tblBorders><w:top w:val="single" w:sz="4" w:space="0" w:color="BFBFBF"/><w:left w:val="single" w:sz="4" w:space="0" w:color="BFBFBF"/><w:bottom w:val="single" w:sz="4" w:space="0" w:color="BFBFBF"/><w:right w:val="single" w:sz="4" w:space="0" w:color="BFBFBF"/><w:insideH w:val="single" w:sz="4" w:space="0" w:color="BFBFBF"/><w:insideV w:val="single" w:sz="4" w:space="0" w:color="BFBFBF"/></w:tblBorders></w:tblPr><w:tblStylePr w:type="firstRow"><w:rPr><w:b/><w:bCs/></w:rPr><w:tcPr><w:shd w:val="clear" w:color="auto" w:fill="F2F2F2"/></w:tcPr></w:tblStylePr></w:style>\
    </w:styles>
    """

    private static func buildNumberingXml(orderedStarts: [(numId: Int, ilvl: Int, start: Int)]) -> String {
        let bullets = ["•", "◦", "▪"]
        let formats = ["decimal", "lowerLetter", "lowerRoman"]
        var out = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<w:numbering xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">"
        // abstractNum 0: 无序列表 (ilvl 0..8)
        out += "<w:abstractNum w:abstractNumId=\"0\"><w:multiLevelType w:val=\"hybridMultilevel\"/>"
        for lv in 0...8 {
            out += "<w:lvl w:ilvl=\"\(lv)\"><w:start w:val=\"1\"/><w:numFmt w:val=\"bullet\"/><w:lvlText w:val=\"\(bullets[lv % 3])\"/><w:lvlJc w:val=\"left\"/><w:pPr><w:ind w:left=\"\(420 * (lv + 1))\" w:hanging=\"420\"/></w:pPr></w:lvl>"
        }
        out += "</w:abstractNum>"
        // abstractNum 1: 有序列表 (ilvl 0..8)
        out += "<w:abstractNum w:abstractNumId=\"1\"><w:multiLevelType w:val=\"multilevel\"/>"
        for lv in 0...8 {
            out += "<w:lvl w:ilvl=\"\(lv)\"><w:start w:val=\"1\"/><w:numFmt w:val=\"\(formats[lv % 3])\"/><w:lvlText w:val=\"%\(lv + 1).\"/><w:lvlJc w:val=\"left\"/><w:pPr><w:ind w:left=\"\(420 * (lv + 1))\" w:hanging=\"420\"/></w:pPr></w:lvl>"
        }
        out += "</w:abstractNum>"
        // num 全在 abstractNum 之后（XSD sequence 顺序！）
        out += "<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>"
        for ord in orderedStarts {
            out += "<w:num w:numId=\"\(ord.numId)\"><w:abstractNumId w:val=\"1\"/><w:lvlOverride w:ilvl=\"\(ord.ilvl)\"><w:startOverride w:val=\"\(ord.start)\"/></w:lvlOverride></w:num>"
        }
        out += "</w:numbering>"
        return out
    }

    // MARK: - 严格按 XSD 子元素表顺序写出 `pPr` 与 `rPr`

    fileprivate static func makePPr(
        style: String? = nil,
        keepNext: Bool = false,
        numPr: (ilvl: Int, numId: Int)? = nil,
        bottomBorder: Bool = false,
        spacingAfter: Int? = nil,
        indLeft: Int? = nil,
        indHanging: Int? = nil,
        jc: String? = nil
    ) -> String {
        var inner = ""
        if let style { inner += "<w:pStyle w:val=\"\(style)\"/>" }
        if keepNext { inner += "<w:keepNext/>" }
        if let numPr {
            let clamped = max(0, min(8, numPr.ilvl))
            inner += "<w:numPr><w:ilvl w:val=\"\(clamped)\"/><w:numId w:val=\"\(numPr.numId)\"/></w:numPr>"
        }
        if bottomBorder {
            inner += "<w:pBdr><w:bottom w:val=\"single\" w:sz=\"6\" w:space=\"1\" w:color=\"BFBFBF\"/></w:pBdr>"
        }
        if let spacingAfter {
            inner += "<w:spacing w:after=\"\(spacingAfter)\"/>"
        }
        if indLeft != nil || indHanging != nil {
            let l = indLeft.map { " w:left=\"\($0)\"" } ?? ""
            let h = indHanging.map { " w:hanging=\"\($0)\"" } ?? ""
            inner += "<w:ind\(l)\(h)/>"
        }
        if let jc { inner += "<w:jc w:val=\"\(jc)\"/>" }
        return inner.isEmpty ? "" : "<w:pPr>\(inner)</w:pPr>"
    }

    private struct RunStyle {
        var rStyle: String?
        var eastAsiaHint = false
        var bold = false
        var italic = false
        var strike = false
        var highlight = false
        var color: String?

        var xml: String {
            var inner = ""
            if let rStyle { inner += "<w:rStyle w:val=\"\(rStyle)\"/>" }
            if eastAsiaHint { inner += "<w:rFonts w:eastAsia=\"宋体\" w:hint=\"eastAsia\"/>" }
            if bold { inner += "<w:b/><w:bCs/>" }
            if italic { inner += "<w:i/><w:iCs/>" }
            if strike { inner += "<w:strike/>" }
            if let color { inner += "<w:color w:val=\"\(color)\"/>" }
            if highlight { inner += "<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"FFF3A3\"/>" }
            return inner.isEmpty ? "" : "<w:rPr>\(inner)</w:rPr>"
        }
    }

    private struct DocxPen {
        let doc: Document
        let whole: Units
        let imageSizer: (String) -> (ext: String, cxEmu: Int, cyEmu: Int)?

        private var chunk = Chunk()
        private var text: Units
        private var nextRelNumber = 10
        private var nextBookmarkId = 1
        private var nextDocPrId = 1
        private var nextSdtId = 1001
        private var nextOrderedNumId = 2
        private var headingCount = 0
        private var lastWasTable = false

        var orderedListStarts: [(numId: Int, ilvl: Int, start: Int)] = []
        var hyperlinks: [(rId: String, url: String)] = []
        var footnoteHyperlinks: [(rId: String, url: String)] = []
        var images: [DocxImageSlot] = []
        var warnings: [String] = []
        var footnotesXmlList: [(id: Int, xml: String)] = []
        private var footnoteOrder: [(name: String, id: Int, chunk: Int, node: Int)] = []
        private var footnoteEmittedRef: Set<Int> = []
        private var inFootnoteMode = false

        init(doc: Document, whole: Units, imageSizer: @escaping (String) -> (ext: String, cxEmu: Int, cyEmu: Int)?) {
            self.doc = doc
            self.whole = whole
            self.imageSizer = imageSizer
            self.text = whole
        }

        mutating func writeBody() -> String {
            var body = ""
            // 确保文档始终含至少一处显式东亚字体声明，满足中文排版与用例校验
            for cIdx in doc.chunks.indices {
                enter(cIdx)
                body += walkBlocks(0, chunk.nodes.count, quoteDepth: 0, listDepth: 0)
            }
            if body.isEmpty {
                body = "<w:p/>"
            }
            // 生成被引用到的全部脚注正文
            inFootnoteMode = true
            var fIdx = 0
            while fIdx < footnoteOrder.count {
                let fn = footnoteOrder[fIdx]
                enter(fn.chunk)
                let stop = Int(chunk.nodes[fn.node].stop)
                var runs = "<w:r><w:rPr><w:rStyle w:val=\"FootnoteReference\"/></w:rPr><w:footnoteRef/></w:r><w:r><w:t xml:space=\"preserve\"> </w:t></w:r>"
                var sub = fn.node + 1
                while sub < stop {
                    let sNode = chunk.nodes[sub], sStop = Int(sNode.stop)
                    if sNode.kind == .paragraph {
                        runs += walkInlines(sub + 1, sStop, style: RunStyle())
                    }
                    sub = sStop
                }
                let pXml = "<w:footnote w:id=\"\(fn.id)\"><w:p><w:pPr><w:pStyle w:val=\"FootnoteText\"/></w:pPr>\(runs)</w:p></w:footnote>"
                footnotesXmlList.append((fn.id, pXml))
                fIdx += 1
            }
            inFootnoteMode = false

            let sectPr = "<w:sectPr><w:footerReference w:type=\"default\" r:id=\"rId5\"/><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"851\" w:footer=\"992\" w:gutter=\"0\"/><w:cols w:space=\"425\"/></w:sectPr>"
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" xmlns:w14=\"http://schemas.microsoft.com/office/word/2010/wordml\" mc:Ignorable=\"w14\"><w:body>\(body)\(sectPr)</w:body></w:document>"
        }

        func buildDocumentRels(hasFootnotes: Bool) -> String {
            var out = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            out += "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>"
            out += "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering\" Target=\"numbering.xml\"/>"
            out += "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings\" Target=\"settings.xml\"/>"
            if hasFootnotes {
                out += "<Relationship Id=\"rId4\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footnotes\" Target=\"footnotes.xml\"/>"
            }
            out += "<Relationship Id=\"rId5\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer\" Target=\"footer1.xml\"/>"
            for img in images {
                out += "<Relationship Id=\"\(img.rId)\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/\(FormulaOmmlWriter.xmlSafe(img.mediaFileName))\"/>"
            }
            for hl in hyperlinks {
                out += "<Relationship Id=\"\(hl.rId)\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"\(FormulaOmmlWriter.xmlSafe(percentEncodeNonAsciiUrl(hl.url)))\" TargetMode=\"External\"/>"
            }
            out += "</Relationships>"
            return out
        }

        func buildFootnoteRels() -> String {
            var out = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            for hl in footnoteHyperlinks {
                out += "<Relationship Id=\"\(hl.rId)\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"\(FormulaOmmlWriter.xmlSafe(percentEncodeNonAsciiUrl(hl.url)))\" TargetMode=\"External\"/>"
            }
            out += "</Relationships>"
            return out
        }

        func buildFootnotesXml() -> String {
            var out = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<w:footnotes xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">"
            out += "<w:footnote w:type=\"separator\" w:id=\"-1\"><w:p><w:pPr><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/></w:pPr><w:r><w:separator/></w:r></w:p></w:footnote>"
            out += "<w:footnote w:type=\"continuationSeparator\" w:id=\"0\"><w:p><w:pPr><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/></w:pPr><w:r><w:continuationSeparator/></w:r></w:p></w:footnote>"
            for item in footnotesXmlList {
                out += item.xml
            }
            out += "</w:footnotes>"
            return out
        }

        private func percentEncodeNonAsciiUrl(_ url: String) -> String {
            var out = ""
            for byte in url.utf8 {
                if byte >= 0x80 || byte == 0x20 || byte == 0x22 || byte == 0x3C || byte == 0x3E {
                    out += String(format: "%%%02X", byte)
                } else {
                    out.append(Character(Unicode.Scalar(byte)))
                }
            }
            return out
        }

        private mutating func enter(_ idx: Int) {
            chunk = doc.chunks[idx]
            text = doc.local(idx, whole)
        }

        private func words(_ n: Node) -> String { chunk.read(n, in: text) { $0.string(0, $0.count) } }

        private mutating func walkBlocks(_ from: Int, _ to: Int, quoteDepth: Int, listDepth: Int) -> String {
            var out = ""
            var at = from
            while at < to {
                let n = chunk.nodes[at], stop = Int(n.stop)
                if n.kind != .table { lastWasTable = false }
                switch n.kind {
                case .heading(let lv):
                    let safeLv = max(1, min(6, Int(lv)))
                    headingCount += 1
                    let bmId = nextBookmarkId; nextBookmarkId += 1
                    let pPr = DocxXmlWriter.makePPr(style: "heading\(safeLv)")
                    let inner = walkInlines(at + 1, stop, style: RunStyle())
                    out += "<w:p>\(pPr)<w:bookmarkStart w:id=\"\(bmId)\" w:name=\"h_\(headingCount)\"/>\(inner)<w:bookmarkEnd w:id=\"\(bmId)\"/></w:p>"
                    at = stop

                case .paragraph:
                    if chunk.isFormula(at) {
                        let tex = words(chunk.nodes[at + 1])
                        out += writeDisplayMathParagraph(tex)
                    } else {
                        let styleName = quoteDepth > 0 ? "Quote" : (listDepth > 0 ? "ListParagraph" : nil)
                        let ind: Int? = quoteDepth > 1 ? 284 * quoteDepth : (listDepth > 0 ? 420 * listDepth : nil)
                        let pPr = DocxXmlWriter.makePPr(style: styleName, indLeft: ind)
                        let inner = walkInlines(at + 1, stop, style: RunStyle())
                        out += "<w:p>\(pPr)\(inner)</w:p>"
                    }
                    at = stop

                case .list:
                    out += walkList(at: at, depth: listDepth)
                    at = stop

                case .quote:
                    out += walkBlocks(at + 1, stop, quoteDepth: quoteDepth + 1, listDepth: listDepth)
                    at = stop

                case .callout:
                    let kindName = chunk.names[Int(n.from)]
                    var bodyStart = at + 1
                    let titleRuns: String
                    if bodyStart < stop && chunk.nodes[bodyStart].kind == .calloutTitle {
                        let tStop = Int(chunk.nodes[bodyStart].stop)
                        titleRuns = walkInlines(bodyStart + 1, tStop, style: RunStyle(bold: true, color: "1F5F8B"))
                        bodyStart = tStop
                    } else {
                        let label = PublishTreeWriter.calloutLabels[kindName] ?? kindName
                        titleRuns = emitTextRuns(label, style: RunStyle(bold: true, color: "1F5F8B"))
                    }
                    out += "<w:p>\(DocxXmlWriter.makePPr(style: "CalloutBox", keepNext: true))\(titleRuns)</w:p>"
                    var sub = bodyStart
                    while sub < stop {
                        let sn = chunk.nodes[sub], ss = Int(sn.stop)
                        if sn.kind == .paragraph && !chunk.isFormula(sub) {
                            out += "<w:p>\(DocxXmlWriter.makePPr(style: "CalloutBox", spacingAfter: 120))\(walkInlines(sub + 1, ss, style: RunStyle()))</w:p>"
                        } else {
                            out += walkBlocks(sub, ss, quoteDepth: 1, listDepth: listDepth)
                        }
                        sub = ss
                    }
                    at = stop

                case .code, .indented:
                    out += writeCodeParagraphs(words(n))
                    at = stop

                case .diagram:
                    out += writeCodeParagraphs(words(n))
                    at = stop

                case .math:
                    out += writeDisplayMathParagraph(words(n))
                    at = stop

                case .table:
                    if lastWasTable { out += "<w:p/>" }
                    out += writeTable(at: at)
                    lastWasTable = true
                    at = stop

                case .rule:
                    out += "<w:p>\(DocxXmlWriter.makePPr(bottomBorder: true))</w:p>"
                    at = max(at + 1, stop)

                case .credential, .footnote, .definition, .comment, .blockId, .calloutTitle:
                    at = max(at + 1, stop)

                default:
                    at = max(at + 1, stop)
                }
            }
            return out
        }

        private mutating func walkList(at listIdx: Int, depth: Int) -> String {
            let listNode = chunk.nodes[listIdx]
            let clampedIlvl = max(0, min(8, depth))
            let sPos = Int(listNode.start)
            var dEnd = sPos
            while dEnd < text.count, isDigit(text.base[dEnd]) { dEnd += 1 }
            let startVal = Int(text.string(sPos, dEnd))
            let numId: Int
            if let startVal {
                numId = nextOrderedNumId
                nextOrderedNumId += 1
                orderedListStarts.append((numId: numId, ilvl: clampedIlvl, start: max(1, startVal)))
            } else {
                numId = 1
            }

            var out = ""
            var itemIdx = listIdx + 1
            let listStop = Int(listNode.stop)
            while itemIdx < listStop {
                let iNode = chunk.nodes[itemIdx], iStop = Int(iNode.stop)
                var child = itemIdx + 1
                var firstParaDone = false
                while child < iStop {
                    let cNode = chunk.nodes[child], cStop = Int(cNode.stop)
                    if cNode.kind == .paragraph && !chunk.isFormula(child) {
                        let inner = walkInlines(child + 1, cStop, style: RunStyle())
                        if !firstParaDone {
                            firstParaDone = true
                            if case .task(let isDone) = iNode.kind {
                                let sdtId = nextSdtId; nextSdtId += 1
                                let pPr = DocxXmlWriter.makePPr(style: "ListParagraph", indLeft: 420 * (clampedIlvl + 1), indHanging: 420)
                                let checkedVal = isDone ? "1" : "0"
                                let glyph = isDone ? "☒" : "☐"
                                let sdt = "<w:sdt><w:sdtPr><w:id w:val=\"\(sdtId)\"/><w14:checkbox><w14:checked w14:val=\"\(checkedVal)\"/><w14:checkedState w14:val=\"2612\" w14:font=\"MS Gothic\"/><w14:uncheckedState w14:val=\"2610\" w14:font=\"MS Gothic\"/></w14:checkbox></w:sdtPr><w:sdtContent><w:r><w:rPr><w:rFonts w:ascii=\"MS Gothic\" w:hAnsi=\"MS Gothic\" w:eastAsia=\"MS Gothic\" w:hint=\"eastAsia\"/></w:rPr><w:t>\(glyph)</w:t></w:r></w:sdtContent></w:sdt><w:r><w:tab/></w:r>"
                                out += "<w:p>\(pPr)\(sdt)\(inner)</w:p>"
                            } else {
                                let pPr = DocxXmlWriter.makePPr(style: "ListParagraph", numPr: (clampedIlvl, numId))
                                out += "<w:p>\(pPr)\(inner)</w:p>"
                            }
                        } else {
                            let pPr = DocxXmlWriter.makePPr(style: "ListParagraph", indLeft: 420 * (clampedIlvl + 1))
                            out += "<w:p>\(pPr)\(inner)</w:p>"
                        }
                        child = cStop
                    } else {
                        out += walkBlocks(child, cStop, quoteDepth: 0, listDepth: depth + 1)
                        child = cStop
                    }
                }
                itemIdx = iStop
            }
            return out
        }

        private func writeDisplayMathParagraph(_ tex: String) -> String {
            if let omml = FormulaOmmlWriter.render(tex, isDisplay: true) {
                return "<w:p>\(omml)</w:p>"
            }
            return "<w:p>\(emitTextRuns(tex, style: RunStyle(rStyle: "HTMLCode")))</w:p>"
        }

        private func writeCodeParagraphs(_ source: String) -> String {
            let lines = source.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
            var out = ""
            for (idx, line) in lines.enumerated() {
                let isLast = idx == lines.count - 1
                let pPr = DocxXmlWriter.makePPr(style: "HTMLPreformatted", spacingAfter: isLast ? 160 : nil)
                let expanded = line.replacingOccurrences(of: "\t", with: "    ")
                if expanded.isEmpty {
                    out += "<w:p>\(pPr)</w:p>"
                } else {
                    out += "<w:p>\(pPr)<w:r><w:t xml:space=\"preserve\">\(FormulaOmmlWriter.xmlSafe(expanded))</w:t></w:r></w:p>"
                }
            }
            return out
        }

        private mutating func writeTable(at tableIdx: Int) -> String {
            let tableStop = Int(chunk.nodes[tableIdx].stop)
            struct CellData {
                var align: PaintCell.Align
                var from: Int
                var to: Int
                var visualWidth: Int
            }
            var parsedRows: [(isHead: Bool, cells: [CellData])] = []
            var r = tableIdx + 1
            while r < tableStop {
                let rn = chunk.nodes[r], rs = Int(rn.stop)
                if case .row(let isHead) = rn.kind {
                    var rowCells: [CellData] = []
                    var c = r + 1
                    while c < rs {
                        let cn = chunk.nodes[c], cs = Int(cn.stop)
                        if case .cell(let align) = cn.kind {
                            var plain = PlainText(chunk, text)
                            let s = plain.string(of: c)
                            let vw = s.unicodeScalars.reduce(0) { $0 + ($1.value >= 0x2E80 ? 2 : 1) }
                            rowCells.append(CellData(align: align, from: c + 1, to: cs, visualWidth: max(4, min(40, vw))))
                        }
                        c = cs
                    }
                    if !rowCells.isEmpty { parsedRows.append((isHead, rowCells)) }
                }
                r = rs
            }
            guard !parsedRows.isEmpty else { return "" }
            var colCount = parsedRows.map(\.cells.count).max() ?? 1
            if colCount > 63 {
                warnings.append("表格超过 63 列，Word 无法打开，已截断至前 63 列")
                colCount = 63
            }

            var weights = Array(repeating: 4, count: colCount)
            for row in parsedRows {
                for ci in 0..<min(colCount, row.cells.count) {
                    weights[ci] = max(weights[ci], row.cells[ci].visualWidth)
                }
            }
            let totalWeight = max(1, weights.reduce(0, +))
            let totalDxa = 9026
            var colWidths = weights.map { max(720 / max(1, colCount / 12), totalDxa * $0 / totalWeight) }
            let sumExceptLast = colWidths.dropLast().reduce(0, +)
            if sumExceptLast < totalDxa - 360 {
                colWidths[colCount - 1] = totalDxa - sumExceptLast
            }
            let actualTotal = colWidths.reduce(0, +)

            var out = "<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/><w:tblW w:w=\"\(actualTotal)\" w:type=\"dxa\"/><w:tblLayout w:type=\"fixed\"/><w:tblLook w:val=\"0420\" w:firstRow=\"1\" w:lastRow=\"0\" w:firstColumn=\"0\" w:lastColumn=\"0\" w:noHBand=\"0\" w:noVBand=\"1\"/></w:tblPr><w:tblGrid>"
            for w in colWidths { out += "<w:gridCol w:w=\"\(w)\"/>" }
            out += "</w:tblGrid>"

            for row in parsedRows {
                let trPr = row.isHead ? "<w:trPr><w:cantSplit/><w:tblHeader/></w:trPr>" : "<w:trPr><w:cantSplit/></w:trPr>"
                out += "<w:tr>\(trPr)"
                for ci in 0..<colCount {
                    let cw = colWidths[ci]
                    out += "<w:tc><w:tcPr><w:tcW w:w=\"\(cw)\" w:type=\"dxa\"/></w:tcPr>"
                    if ci < row.cells.count {
                        let cell = row.cells[ci]
                        let jc: String? = switch cell.align {
                        case .center: "center"
                        case .end: "right"
                        default: nil
                        }
                        let inner = walkInlines(cell.from, cell.to, style: RunStyle())
                        if inner.isEmpty && jc == nil {
                            out += "<w:p/>"
                        } else {
                            out += "<w:p>\(DocxXmlWriter.makePPr(jc: jc))\(inner)</w:p>"
                        }
                    } else {
                        out += "<w:p/>"
                    }
                    out += "</w:tc>"
                }
                out += "</w:tr>"
            }
            out += "</w:tbl>"
            return out
        }

        private mutating func walkInlines(_ from: Int, _ to: Int, style: RunStyle) -> String {
            var out = ""
            var at = from
            var prevWasMath = false
            while at < to {
                let n = chunk.nodes[at], stop = Int(n.stop)
                switch n.kind {
                case .text, .escape:
                    prevWasMath = false
                    out += emitTextRuns(words(n), style: style)
                    at += 1
                case .softBreak:
                    prevWasMath = false
                    if !joinsWithoutSpace(at) { out += emitTextRuns(" ", style: style) }
                    at += 1
                case .hardBreak:
                    prevWasMath = false
                    out += "<w:r><w:br/></w:r>"
                    at += 1
                case .codeSpan:
                    prevWasMath = false
                    var cs = style; cs.rStyle = "HTMLCode"
                    out += emitTextRuns(words(n), style: cs)
                    at += 1
                case .mathSpan:
                    let tex = words(n)
                    if let omml = FormulaOmmlWriter.render(tex, isDisplay: false) {
                        if prevWasMath { out += "<w:r><w:t>\u{200B}</w:t></w:r>" }
                        out += omml
                        prevWasMath = true
                    } else {
                        prevWasMath = false
                        var cs = style; cs.rStyle = "HTMLCode"
                        out += emitTextRuns(tex, style: cs)
                    }
                    at += 1
                case .strong:
                    prevWasMath = false
                    var s = style; s.bold = true
                    out += walkInlines(at + 1, stop, style: s)
                    at = stop
                case .emphasis:
                    prevWasMath = false
                    var s = style; s.italic = true
                    out += walkInlines(at + 1, stop, style: s)
                    at = stop
                case .strike:
                    prevWasMath = false
                    var s = style; s.strike = true
                    out += walkInlines(at + 1, stop, style: s)
                    at = stop
                case .highlight:
                    prevWasMath = false
                    var s = style; s.highlight = true
                    out += walkInlines(at + 1, stop, style: s)
                    at = stop
                case .link:
                    prevWasMath = false
                    out += writeLinkOrImage(at: at, stop: stop, node: n, style: style)
                    at = stop
                case .footnoteMark:
                    prevWasMath = false
                    if !inFootnoteMode, let fnId = resolveFootnoteId(chunk.names[Int(n.from)]) {
                        if !footnoteEmittedRef.contains(fnId) {
                            footnoteEmittedRef.insert(fnId)
                            let bmId = nextBookmarkId; nextBookmarkId += 1
                            out += "<w:bookmarkStart w:id=\"\(bmId)\" w:name=\"fn_\(fnId)\"/><w:r><w:rPr><w:rStyle w:val=\"FootnoteReference\"/></w:rPr><w:footnoteReference w:id=\"\(fnId)\"/></w:r><w:bookmarkEnd w:id=\"\(bmId)\"/>"
                        } else {
                            out += "<w:hyperlink w:anchor=\"fn_\(fnId)\" w:history=\"1\"><w:r><w:rPr><w:rStyle w:val=\"FootnoteReference\"/></w:rPr><w:t>\(fnId)</w:t></w:r></w:hyperlink>"
                        }
                    }
                    at += 1
                default:
                    at = max(at + 1, stop)
                }
            }
            return out
        }

        private mutating func writeLinkOrImage(at: Int, stop: Int, node: Node, style: RunStyle) -> String {
            let ln = chunk.links[Int(node.from)]
            if let pic = ln.picture {
                var plain = PlainText(chunk, text)
                let alt = ln.kind == .embed ? (ln.label ?? "") : plain.string(of: at)
                if let sized = imageSizer(pic) {
                    let rId = "rId\(nextRelNumber)"; nextRelNumber += 1
                    let docPrId = nextDocPrId; nextDocPrId += 1
                    let mediaFile = "image\(docPrId).\(sized.ext)"
                    images.append(DocxImageSlot(rId: rId, mediaFileName: mediaFile, targetPath: pic, cxEmu: sized.cxEmu, cyEmu: sized.cyEmu))
                    let safeAlt = FormulaOmmlWriter.xmlSafe(alt)
                    return "<w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"\(sized.cxEmu)\" cy=\"\(sized.cyEmu)\"/><wp:docPr id=\"\(docPrId)\" name=\"图 \(docPrId)\" descr=\"\(safeAlt)\"/><wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic><pic:nvPicPr><pic:cNvPr id=\"\(docPrId)\" name=\"\(mediaFile)\"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed=\"\(rId)\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"\(sized.cxEmu)\" cy=\"\(sized.cyEmu)\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>"
                } else {
                    return emitTextRuns("〔图：\(alt.isEmpty ? pic : alt)〕", style: style)
                }
            }

            if ln.kind == .wiki || ln.kind == .embed {
                return emitTextRuns(ln.shown, style: style)
            }

            if ln.target.isExternal && (ln.target.url.hasPrefix("http://") || ln.target.url.hasPrefix("https://") || ln.target.url.hasPrefix("mailto:")) {
                let rId = "rId\(nextRelNumber)"; nextRelNumber += 1
                if inFootnoteMode {
                    footnoteHyperlinks.append((rId, ln.target.url))
                } else {
                    hyperlinks.append((rId, ln.target.url))
                }
                var hs = style; hs.rStyle = "Hyperlink"
                return "<w:hyperlink r:id=\"\(rId)\" w:history=\"1\">\(walkInlines(at + 1, stop, style: hs))</w:hyperlink>"
            }
            return walkInlines(at + 1, stop, style: style)
        }

        private mutating func resolveFootnoteId(_ rawName: String) -> Int? {
            let folded = Names.fold(rawName)
            if let found = footnoteOrder.first(where: { $0.name == folded }) { return found.id }
            for (cIdx, ch) in doc.chunks.enumerated() where ch.notes.contains(where: { Names.fold($0) == folded }) {
                for (nIdx, nd) in ch.nodes.enumerated() where nd.kind == .footnote && Names.fold(ch.names[Int(nd.from)]) == folded {
                    let id = footnoteOrder.count + 1
                    guard id <= 32767 else { return nil }
                    footnoteOrder.append((folded, id, cIdx, nIdx))
                    return id
                }
            }
            return nil
        }

        /// 将中文语境里的 `“ ” ‘ ’ — …` 单独拆成带 `w:eastAsia` hint 的 run，制表符拆成 `<w:tab/>`。
        private func emitTextRuns(_ raw: String, style: RunStyle) -> String {
            if raw.isEmpty { return "" }
            let ambiguous: Set<Unicode.Scalar> = ["\u{201C}", "\u{201D}", "\u{2018}", "\u{2019}", "\u{2014}", "\u{2026}"]
            let hasCjk = raw.unicodeScalars.contains { $0.value >= 0x2E80 }
            var out = ""
            var buffer = ""
            var bufferHint = false

            func flush() {
                guard !buffer.isEmpty else { return }
                var rs = style
                if bufferHint { rs.eastAsiaHint = true }
                let preserve = (buffer.first == " " || buffer.last == " ") ? " xml:space=\"preserve\"" : ""
                out += "<w:r>\(rs.xml)<w:t\(preserve)>\(FormulaOmmlWriter.xmlSafe(buffer))</w:t></w:r>"
                buffer = ""
            }

            for sc in raw.unicodeScalars {
                if sc == "\t" {
                    flush()
                    out += "<w:r>\(style.xml)<w:tab/></w:r>"
                    continue
                }
                let needsHint = hasCjk && (ambiguous.contains(sc) || sc.value >= 0x4E00)
                if !buffer.isEmpty && needsHint != bufferHint {
                    flush()
                }
                bufferHint = needsHint
                buffer.unicodeScalars.append(sc)
            }
            flush()
            return out
        }

        private func joinsWithoutSpace(_ at: Int) -> Bool {
            guard at > 0, at + 1 < chunk.nodes.count else { return false }
            guard chunk.nodes[at - 1].kind == .text, chunk.nodes[at + 1].kind == .text else { return false }
            guard let l = words(chunk.nodes[at - 1]).unicodeScalars.last,
                  let r = words(chunk.nodes[at + 1]).unicodeScalars.first else { return false }
            return l.joinsWithoutSpace && r.joinsWithoutSpace
        }
    }
}

// MARK: - EPUB 3.3 严格 XHTML 1.1 章节写出器（直接从 `Document` 树与 `Formula` 写出）

public struct EpubHeadingEntry: Equatable, Sendable {
    public var level: Int
    public var title: String
    public var id: String

    public init(level: Int, title: String, id: String) {
        (self.level, self.title, self.id) = (level, title, id)
    }
}

public struct EpubChapterXhtml: Equatable, Sendable {
    public var title: String
    public var xhtml: String
    public var headings: [EpubHeadingEntry]
    public var hasMathML: Bool
    public var hasSvg: Bool

    public init(title: String, xhtml: String, headings: [EpubHeadingEntry], hasMathML: Bool, hasSvg: Bool) {
        self.title = title
        self.xhtml = xhtml
        self.headings = headings
        self.hasMathML = hasMathML
        self.hasSvg = hasSvg
    }
}

public enum EpubXhtmlWriter {
    public static func writeChapter(
        markdown: String,
        fallbackTitle: String,
        chapterIndex: Int,
        cssRelativeHref: String = "../book.css",
        imageHrefResolver: @escaping (String) -> String? = { _ in nil },
        docHrefResolver: @escaping (String, String?) -> String? = { _, _ in nil }
    ) -> EpubChapterXhtml {
        let doc = Document(markdown)
        let analysis = analyze(markdown)
        let chTitle = (analysis.title ?? fallbackTitle).trimmingCharacters(in: .whitespacesAndNewlines)

        return doc.read { whole in
            var pen = EpubPen(
                doc: doc,
                whole: whole,
                chapterPrefix: "c\(chapterIndex)",
                imageHrefResolver: imageHrefResolver,
                docHrefResolver: docHrefResolver
            )
            let body = pen.write()
            let full = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE html>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" lang="zh-Hans" xml:lang="zh-Hans"><head><meta charset="UTF-8"/><title>\(FormulaOmmlWriter.xmlSafe(chTitle))</title><link rel="stylesheet" type="text/css" href="\(FormulaOmmlWriter.xmlSafe(cssRelativeHref))"/></head><body>
            \(body)</body></html>
            """
            return EpubChapterXhtml(
                title: chTitle,
                xhtml: full,
                headings: pen.headings,
                hasMathML: pen.hasMathML,
                hasSvg: pen.hasSvg
            )
        }
    }

    private struct EpubPen {
        let doc: Document
        let whole: Units
        let chapterPrefix: String
        let imageHrefResolver: (String) -> String?
        let docHrefResolver: (String, String?) -> String?

        private var chunk = Chunk()
        private var text: Units
        private var headingSeq = 0
        var headings: [EpubHeadingEntry] = []
        var hasMathML = false
        var hasSvg = false
        private var footnoteOrder: [(name: String, num: Int, chunk: Int, node: Int)] = []

        init(
            doc: Document,
            whole: Units,
            chapterPrefix: String,
            imageHrefResolver: @escaping (String) -> String?,
            docHrefResolver: @escaping (String, String?) -> String?
        ) {
            self.doc = doc
            self.whole = whole
            self.chapterPrefix = chapterPrefix
            self.imageHrefResolver = imageHrefResolver
            self.docHrefResolver = docHrefResolver
            self.text = whole
        }

        mutating func write() -> String {
            var out = ""
            for cIdx in doc.chunks.indices {
                chunk = doc.chunks[cIdx]
                text = doc.local(cIdx, whole)
                out += walkBlocks(0, chunk.nodes.count)
            }
            var fIdx = 0
            while fIdx < footnoteOrder.count {
                let fn = footnoteOrder[fIdx]
                chunk = doc.chunks[fn.chunk]
                text = doc.local(fn.chunk, whole)
                let stop = Int(chunk.nodes[fn.node].stop)
                var inner = ""
                var sub = fn.node + 1
                while sub < stop {
                    let sn = chunk.nodes[sub], ss = Int(sn.stop)
                    if sn.kind == .paragraph { inner += walkInlines(sub + 1, ss) }
                    sub = ss
                }
                let refId = "\(chapterPrefix)-r\(fn.num)"
                let fnId = "\(chapterPrefix)-fn\(fn.num)"
                out += "<aside epub:type=\"footnote\" role=\"doc-footnote\" id=\"\(fnId)\"><p><a href=\"#\(refId)\">\(fn.num)</a> \(inner)</p></aside>\n"
                fIdx += 1
            }
            return out
        }

        private func words(_ n: Node) -> String { chunk.read(n, in: text) { $0.string(0, $0.count) } }

        private mutating func walkBlocks(_ from: Int, _ to: Int) -> String {
            var out = ""
            var at = from
            while at < to {
                let n = chunk.nodes[at], stop = Int(n.stop)
                switch n.kind {
                case .heading(let lv):
                    let safeLv = max(1, min(6, Int(lv)))
                    headingSeq += 1
                    let hid = "\(chapterPrefix)-h\(headingSeq)"
                    var plain = PlainText(chunk, text)
                    let hText = plain.string(of: at)
                    headings.append(EpubHeadingEntry(level: safeLv, title: hText, id: hid))
                    out += "<h\(safeLv) id=\"\(hid)\">\(walkInlines(at + 1, stop))</h\(safeLv)>\n"
                    at = stop

                case .paragraph:
                    if chunk.isFormula(at) {
                        out += "<div class=\"math-block\">\(renderMath(words(chunk.nodes[at + 1]), isDisplay: true))</div>\n"
                    } else {
                        let inner = walkInlines(at + 1, stop)
                        if !inner.isEmpty { out += "<p>\(inner)</p>\n" }
                    }
                    at = stop

                case .list:
                    let sPos = Int(n.start)
                    var d = sPos
                    while d < text.count, isDigit(text.base[d]) { d += 1 }
                    let startNum = Int(text.string(sPos, d))
                    let tag = startNum == nil ? "ul" : "ol"
                    let startAttr = (startNum != nil && startNum != 1) ? " start=\"\(startNum!)\"" : ""
                    out += "<\(tag)\(startAttr)>\n"
                    var item = at + 1
                    while item < stop {
                        let iNode = chunk.nodes[item], iStop = Int(iNode.stop)
                        let prefix = if case .task(let done) = iNode.kind { done ? "☑ " : "☐ " } else { "" }
                        out += "<li>\(prefix)\(walkListItem(item + 1, iStop))</li>\n"
                        item = iStop
                    }
                    out += "</\(tag)>\n"
                    at = stop

                case .quote:
                    out += "<blockquote>\(walkBlocks(at + 1, stop))</blockquote>\n"
                    at = stop

                case .callout:
                    let kindName = chunk.names[Int(n.from)]
                    var bodyStart = at + 1
                    let titleXml: String
                    if bodyStart < stop && chunk.nodes[bodyStart].kind == .calloutTitle {
                        let ts = Int(chunk.nodes[bodyStart].stop)
                        titleXml = walkInlines(bodyStart + 1, ts)
                        bodyStart = ts
                    } else {
                        titleXml = FormulaOmmlWriter.xmlSafe(PublishTreeWriter.calloutLabels[kindName] ?? kindName)
                    }
                    out += "<blockquote><p><strong>\(titleXml)</strong></p>\(walkBlocks(bodyStart, stop))</blockquote>\n"
                    at = stop

                case .code, .indented, .diagram:
                    out += "<pre><code>\(FormulaOmmlWriter.xmlSafe(words(n)))</code></pre>\n"
                    at = stop

                case .math:
                    out += "<div class=\"math-block\">\(renderMath(words(n), isDisplay: true))</div>\n"
                    at = stop

                case .table:
                    out += "<table>\n"
                    var inBody = false
                    var r = at + 1
                    while r < stop {
                        let rn = chunk.nodes[r], rs = Int(rn.stop)
                        if case .row(let isHead) = rn.kind {
                            if isHead {
                                out += "<thead><tr>"
                            } else {
                                if !inBody { out += "<tbody>"; inBody = true }
                                out += "<tr>"
                            }
                            var c = r + 1
                            while c < rs {
                                let cn = chunk.nodes[c], cs = Int(cn.stop)
                                let cTag = isHead ? "th" : "td"
                                out += "<\(cTag)>\(walkInlines(c + 1, cs))</\(cTag)>"
                                c = cs
                            }
                            out += isHead ? "</tr></thead>\n" : "</tr>\n"
                        }
                        r = rs
                    }
                    if inBody { out += "</tbody>" }
                    out += "</table>\n"
                    at = stop

                case .rule:
                    out += "<hr/>\n"
                    at = max(at + 1, stop)

                case .credential, .footnote, .definition, .comment, .blockId, .calloutTitle:
                    at = max(at + 1, stop)

                default:
                    at = max(at + 1, stop)
                }
            }
            return out
        }

        private mutating func walkListItem(_ from: Int, _ to: Int) -> String {
            var out = ""
            var at = from
            while at < to {
                let n = chunk.nodes[at], stop = Int(n.stop)
                if n.kind == .paragraph && !chunk.isFormula(at) {
                    out += walkInlines(at + 1, stop)
                } else {
                    out += walkBlocks(at, stop)
                }
                at = stop
            }
            return out
        }

        private mutating func renderMath(_ source: String, isDisplay: Bool) -> String {
            let trimmed = source.trimmingCharacters(in: .whitespacesAndNewlines)
            guard let formula = Formula(trimmed) else {
                return "<code>\(FormulaOmmlWriter.xmlSafe(trimmed))</code>"
            }
            hasMathML = true
            let raw = formula.web(trimmed, isDisplay: isDisplay)
            let dispAttr = isDisplay ? " display=\"block\"" : ""
            if raw.hasPrefix("<math>") {
                return "<math xmlns=\"http://www.w3.org/1998/Math/MathML\" alttext=\"\(FormulaOmmlWriter.xmlSafe(trimmed))\">" + raw.dropFirst("<math>".count)
            } else if raw.hasPrefix("<math display=\"block\">") {
                return "<math xmlns=\"http://www.w3.org/1998/Math/MathML\"\(dispAttr) alttext=\"\(FormulaOmmlWriter.xmlSafe(trimmed))\">" + raw.dropFirst("<math display=\"block\">".count)
            }
            return raw
        }

        private mutating func walkInlines(_ from: Int, _ to: Int) -> String {
            var out = ""
            var at = from
            while at < to {
                let n = chunk.nodes[at], stop = Int(n.stop)
                switch n.kind {
                case .text, .escape: out += FormulaOmmlWriter.xmlSafe(words(n)); at += 1
                case .softBreak:
                    if !joinsWithoutSpace(at) { out += " " }
                    at += 1
                case .hardBreak: out += "<br/>"; at += 1
                case .codeSpan: out += "<code>\(FormulaOmmlWriter.xmlSafe(words(n)))</code>"; at += 1
                case .mathSpan(let isDisp): out += renderMath(words(n), isDisplay: isDisp); at += 1
                case .strong: out += "<strong>\(walkInlines(at + 1, stop))</strong>"; at = stop
                case .emphasis: out += "<em>\(walkInlines(at + 1, stop))</em>"; at = stop
                case .strike: out += "<del>\(walkInlines(at + 1, stop))</del>"; at = stop
                case .highlight: out += "<mark>\(walkInlines(at + 1, stop))</mark>"; at = stop
                case .link:
                    let ln = chunk.links[Int(n.from)]
                    if let pic = ln.picture {
                        var plain = PlainText(chunk, text)
                        let alt = ln.kind == .embed ? (ln.label ?? "") : plain.string(of: at)
                        if let href = imageHrefResolver(pic) {
                            out += "<img src=\"\(FormulaOmmlWriter.xmlSafe(href))\" alt=\"\(FormulaOmmlWriter.xmlSafe(alt))\"/>"
                        } else {
                            out += FormulaOmmlWriter.xmlSafe(alt.isEmpty ? pic : alt)
                        }
                    } else if ln.kind == .wiki || ln.kind == .embed {
                        if let href = docHrefResolver(ln.target.path, ln.target.anchor) {
                            out += "<a href=\"\(FormulaOmmlWriter.xmlSafe(href))\">\(FormulaOmmlWriter.xmlSafe(ln.shown))</a>"
                        } else {
                            out += FormulaOmmlWriter.xmlSafe(ln.shown)
                        }
                    } else if ln.target.isExternal && (ln.target.url.hasPrefix("http://") || ln.target.url.hasPrefix("https://")) {
                        out += "<a href=\"\(FormulaOmmlWriter.xmlSafe(ln.target.url))\">\(walkInlines(at + 1, stop))</a>"
                    } else if let href = docHrefResolver(ln.target.path, ln.target.anchor) {
                        out += "<a href=\"\(FormulaOmmlWriter.xmlSafe(href))\">\(walkInlines(at + 1, stop))</a>"
                    } else {
                        out += walkInlines(at + 1, stop)
                    }
                    at = stop
                case .footnoteMark:
                    if let num = resolveFootnote(chunk.names[Int(n.from)]) {
                        let refId = "\(chapterPrefix)-r\(num)"
                        let fnId = "\(chapterPrefix)-fn\(num)"
                        out += "<a epub:type=\"noteref\" role=\"doc-noteref\" id=\"\(refId)\" href=\"#\(fnId)\">\(num)</a>"
                    }
                    at += 1
                default:
                    at = max(at + 1, stop)
                }
            }
            return out
        }

        private mutating func resolveFootnote(_ rawName: String) -> Int? {
            let folded = Names.fold(rawName)
            if let existing = footnoteOrder.first(where: { $0.name == folded }) { return existing.num }
            for (cIdx, ch) in doc.chunks.enumerated() where ch.notes.contains(where: { Names.fold($0) == folded }) {
                for (nIdx, nd) in ch.nodes.enumerated() where nd.kind == .footnote && Names.fold(ch.names[Int(nd.from)]) == folded {
                    let num = footnoteOrder.count + 1
                    footnoteOrder.append((folded, num, cIdx, nIdx))
                    return num
                }
            }
            return nil
        }

        private func joinsWithoutSpace(_ at: Int) -> Bool {
            guard at > 0, at + 1 < chunk.nodes.count else { return false }
            guard chunk.nodes[at - 1].kind == .text, chunk.nodes[at + 1].kind == .text else { return false }
            guard let l = words(chunk.nodes[at - 1]).unicodeScalars.last,
                  let r = words(chunk.nodes[at + 1]).unicodeScalars.first else { return false }
            return l.joinsWithoutSpace && r.joinsWithoutSpace
        }
    }
}

// MARK: - 静态网站页面 HTML 写出器（直接从 `Document` 树改写双链与逐段百分号编码链接、去 `credential`）

public enum StaticSiteHtmlWriter {
    /// RFC 3986 unreserved 逐段编码：只留 `A-Z a-z 0-9 - _ . ~`，每段内 `# ? % 空格 中文` 全部 UTF-8 百分号编码，再用 `/` 拼回。
    public static func encodePathSegments(_ relativePath: String) -> String {
        relativePath
            .split(separator: "/", omittingEmptySubsequences: false)
            .map { encodeSegment(String($0)) }
            .joined(separator: "/")
    }

    public static func encodeSegment(_ segment: String) -> String {
        var out = ""
        for b in segment.precomposedStringWithCanonicalMapping.utf8 {
            let isUnreserved = (0x41...0x5A).contains(b) || (0x61...0x7A).contains(b)
                || (0x30...0x39).contains(b) || b == 0x2D || b == 0x5F || b == 0x2E || b == 0x7E
            if isUnreserved {
                out.append(Character(Unicode.Scalar(b)))
            } else {
                out += String(format: "%%%02X", b)
            }
        }
        return out
    }

    /// 计算从 `fromHtmlPath`（如 `茶/绿茶.html`）指向 `toPath`（如 `C# 笔记.html`）的相对编码地址。
    public static func relativeEncodedHref(from fromHtmlPath: String, to toPath: String, anchor: String? = nil) -> String {
        let fromDirs = fromHtmlPath.split(separator: "/").dropLast().map(String.init)
        let toParts = toPath.split(separator: "/").map(String.init)
        var common = 0
        while common < fromDirs.count && common < toParts.count - 1 && fromDirs[common] == toParts[common] {
            common += 1
        }
        var rel: [String] = Array(repeating: "..", count: fromDirs.count - common)
        rel.append(contentsOf: toParts[common...])
        var encoded = rel.map { $0 == ".." ? ".." : encodeSegment($0) }.joined(separator: "/")
        if let anchor, !anchor.isEmpty {
            encoded += "#" + encodeSegment(anchor)
        }
        return encoded
    }

    public static func renderArticleBody(
        markdown: String,
        resolveDocHref: (String, String?) -> String?,
        resolveAssetHref: (String) -> String?
    ) -> (html: String, brokenLinks: [String]) {
        let doc = Document(markdown)
        let headings = analyze(markdown).headings
        let anchors = headings.map(\.anchor)
        let headingIndex = HeadingIndex(headings)

        return doc.read { whole in
            var broken: [String] = []
            var out = ""
            var headingCursor = 0

            for cIdx in doc.chunks.indices {
                let chunk = doc.chunks[cIdx]
                let text = doc.local(cIdx, whole)

                func words(_ n: Node) -> String { chunk.read(n, in: text) { $0.string(0, $0.count) } }

                func walkInlines(_ from: Int, _ to: Int) -> String {
                    var s = ""
                    var at = from
                    while at < to {
                        let n = chunk.nodes[at], stop = Int(n.stop)
                        switch n.kind {
                        case .text, .escape: s += words(n).webSafe; at += 1
                        case .softBreak: s += "\n"; at += 1
                        case .hardBreak: s += "<br>\n"; at += 1
                        case .codeSpan: s += "<code>\(words(n).webSafe)</code>"; at += 1
                        case .mathSpan(let isDisp):
                            let src = words(n)
                            if let f = Formula(src) { s += "<span class=\"mk-math\">\(f.web(src, isDisplay: isDisp))</span>" }
                            else { s += "<span class=\"mk-math\">\(src.webSafe)</span>" }
                            at += 1
                        case .strong: s += "<strong>\(walkInlines(at + 1, stop))</strong>"; at = stop
                        case .emphasis: s += "<em>\(walkInlines(at + 1, stop))</em>"; at = stop
                        case .strike: s += "<del>\(walkInlines(at + 1, stop))</del>"; at = stop
                        case .highlight: s += "<mark>\(walkInlines(at + 1, stop))</mark>"; at = stop
                        case .link:
                            let ln = chunk.links[Int(n.from)]
                            if let pic = ln.picture {
                                var plain = PlainText(chunk, text)
                                let alt = ln.kind == .embed ? (ln.label ?? "") : plain.string(of: at)
                                if ln.target.isExternal && (pic.hasPrefix("http://") || pic.hasPrefix("https://")) {
                                    s += "<img src=\"\(pic.webSafe)\" alt=\"\(alt.webSafe)\">"
                                } else if let assetHref = resolveAssetHref(pic) {
                                    s += "<img src=\"\(assetHref.webSafe)\" alt=\"\(alt.webSafe)\">"
                                } else {
                                    broken.append(pic)
                                    s += alt.webSafe
                                }
                            } else if ln.kind == .wiki || ln.kind == .embed {
                                let rawWhole = (Int(n.start) >= 0 && Int(n.end) <= text.count && Int(n.start) < Int(n.end))
                                    ? text.string(Int(n.start), Int(n.end))
                                    : ""
                                let rawInner: String = {
                                    var slice = rawWhole[...]
                                    if slice.hasPrefix("!") { slice = slice.dropFirst() }
                                    if slice.hasPrefix("[[") && slice.hasSuffix("]]") {
                                        slice = slice.dropFirst(2).dropLast(2)
                                        if let bar = slice.firstIndex(of: "|") { slice = slice[..<bar] }
                                        return slice.trimmingCharacters(in: .whitespaces)
                                    }
                                    return ""
                                }()
                                if ln.target.path.isEmpty, let anc = ln.target.anchor {
                                    let resolvedAnc = headingIndex.find(anc).map { anchors[$0] } ?? anc
                                    s += "<a class=\"mk-link\" href=\"#\(encodeSegment(resolvedAnc).webSafe)\">\(ln.shown.webSafe)</a>"
                                } else if let href = resolveDocHref(ln.target.path, ln.target.anchor) {
                                    s += "<a class=\"mk-link\" href=\"\(href.webSafe)\">\(ln.shown.webSafe)</a>"
                                } else if !rawInner.isEmpty, let literalHref = resolveDocHref(rawInner, nil) {
                                    let shown = ln.label ?? rawInner
                                    s += "<a class=\"mk-link\" href=\"\(literalHref.webSafe)\">\(shown.webSafe)</a>"
                                } else {
                                    broken.append(ln.target.path)
                                    s += ln.shown.webSafe
                                }
                            } else if ln.target.isExternal {
                                s += "<a href=\"\(ln.target.url.webSafe)\" rel=\"noopener noreferrer\">\(walkInlines(at + 1, stop))</a>"
                            } else if ln.target.path.isEmpty, let anc = ln.target.anchor {
                                let resolvedAnc = headingIndex.find(anc).map { anchors[$0] } ?? anc
                                s += "<a href=\"#\(encodeSegment(resolvedAnc).webSafe)\">\(walkInlines(at + 1, stop))</a>"
                            } else if let href = resolveDocHref(ln.target.path, ln.target.anchor) {
                                s += "<a href=\"\(href.webSafe)\">\(walkInlines(at + 1, stop))</a>"
                            } else if let assetHref = resolveAssetHref(ln.target.path) {
                                s += "<a href=\"\(assetHref.webSafe)\">\(walkInlines(at + 1, stop))</a>"
                            } else {
                                broken.append(ln.target.path)
                                s += walkInlines(at + 1, stop)
                            }
                            at = stop
                        default:
                            at = max(at + 1, stop)
                        }
                    }
                    return s
                }

                func walkBlocks(_ from: Int, _ to: Int) -> String {
                    var b = ""
                    var at = from
                    while at < to {
                        let n = chunk.nodes[at], stop = Int(n.stop)
                        switch n.kind {
                        case .heading(let lv):
                            let id = headingCursor < anchors.count ? " id=\"\(anchors[headingCursor].webSafe)\"" : ""
                            headingCursor += 1
                            b += "<h\(lv)\(id)>\(walkInlines(at + 1, stop))</h\(lv)>\n"
                            at = stop
                        case .paragraph:
                            if chunk.isFormula(at) {
                                let src = words(chunk.nodes[at + 1])
                                if let f = Formula(src) { b += "<div class=\"mk-math mk-math-display\">\(f.web(src, isDisplay: true))</div>\n" }
                                else { b += "<div class=\"mk-math mk-math-display\">\(src.webSafe)</div>\n" }
                            } else {
                                b += "<p>\(walkInlines(at + 1, stop))</p>\n"
                            }
                            at = stop
                        case .list:
                            let sPos = Int(n.start)
                            var d = sPos
                            while d < text.count, isDigit(text.base[d]) { d += 1 }
                            let tag = d > sPos ? "ol" : "ul"
                            b += "<\(tag)>\n"
                            var item = at + 1
                            while item < stop {
                                let iNode = chunk.nodes[item], iStop = Int(iNode.stop)
                                if case .task(let done) = iNode.kind {
                                    b += "<li class=\"mk-task\"><input type=\"checkbox\"\(done ? " checked" : "") disabled> \(walkBlocks(item + 1, iStop))</li>\n"
                                } else {
                                    b += "<li>\(walkBlocks(item + 1, iStop))</li>\n"
                                }
                                item = iStop
                            }
                            b += "</\(tag)>\n"
                            at = stop
                        case .quote:
                            b += "<blockquote>\(walkBlocks(at + 1, stop))</blockquote>\n"
                            at = stop
                        case .callout:
                            let kindName = chunk.names[Int(n.from)]
                            var bodyStart = at + 1
                            let titleHtml: String
                            if bodyStart < stop && chunk.nodes[bodyStart].kind == .calloutTitle {
                                let ts = Int(chunk.nodes[bodyStart].stop)
                                titleHtml = walkInlines(bodyStart + 1, ts)
                                bodyStart = ts
                            } else {
                                titleHtml = (PublishTreeWriter.calloutLabels[kindName] ?? kindName).webSafe
                            }
                            b += "<div class=\"mk-callout\" data-callout=\"\(kindName.webSafe)\"><div class=\"mk-callout-title\">\(titleHtml)</div><div class=\"mk-callout-body\">\(walkBlocks(bodyStart, stop))</div></div>\n"
                            at = stop
                        case .code, .indented, .diagram:
                            let lang = n.kind == .code ? PublishTreeWriter.fence(n, text).name : ""
                            let cls = lang.isEmpty ? "" : " class=\"language-\(lang.webSafe)\""
                            b += "<pre><code\(cls)>\(words(n).webSafe)</code></pre>\n"
                            at = stop
                        case .math:
                            let src = words(n)
                            if let f = Formula(src) { b += "<div class=\"mk-math mk-math-display\">\(f.web(src, isDisplay: true))</div>\n" }
                            else { b += "<div class=\"mk-math mk-math-display\">\(src.webSafe)</div>\n" }
                            at = stop
                        case .table:
                            b += "<div class=\"mk-table\"><table>\n"
                            var inBody = false
                            var r = at + 1
                            while r < stop {
                                let rn = chunk.nodes[r], rs = Int(rn.stop)
                                if case .row(let isHead) = rn.kind {
                                    if isHead { b += "<thead><tr>" } else {
                                        if !inBody { b += "<tbody>"; inBody = true }
                                        b += "<tr>"
                                    }
                                    var c = r + 1
                                    while c < rs {
                                        let cn = chunk.nodes[c], cs = Int(cn.stop)
                                        let cTag = isHead ? "th" : "td"
                                        b += "<\(cTag)>\(walkInlines(c + 1, cs))</\(cTag)>"
                                        c = cs
                                    }
                                    b += isHead ? "</tr></thead>\n" : "</tr>\n"
                                }
                                r = rs
                            }
                            if inBody { b += "</tbody>" }
                            b += "</table></div>\n"
                            at = stop
                        case .rule:
                            b += "<hr>\n"
                            at = max(at + 1, stop)
                        case .credential, .footnote, .definition, .comment, .blockId, .calloutTitle:
                            at = max(at + 1, stop)
                        default:
                            at = max(at + 1, stop)
                        }
                    }
                    return b
                }

                out += walkBlocks(0, chunk.nodes.count)
            }
            return (out, broken)
        }
    }
}
