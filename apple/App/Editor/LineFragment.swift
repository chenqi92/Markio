import MarkioText

#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// 一行怎么画出来。字由系统排，底色、竖线、方框、图这些画在这里。
final class LineFragment: NSTextLayoutFragment {
    private let look: LineLook
    private let page: PageStyle
    /// 这一行的图，还没取来就是空的。
    private let sight: Pictures.Sight?
    private let pictureAlpha: @MainActor () -> CGFloat
    private let pad: CGFloat
    private let isRuled: Bool

    @MainActor
    init(
        _ paragraph: NSTextElement,
        look: LineLook,
        page: PageStyle,
        sight: Pictures.Sight?,
        pictureAlpha: @escaping @MainActor () -> CGFloat = { 1 }
    ) {
        self.look = look
        self.page = page
        self.sight = sight
        self.pictureAlpha = pictureAlpha
        isRuled = page.isRuled
        pad = switch look.block {
        case .code where look.kind == .fence && look.isFolded: 4
        case .code, .credential, .front: 14
        case .callout: 12
        case .quote where page.skin.slots.quote == "box": 14
        default: 0
        }
        super.init(textElement: paragraph, range: paragraph.elementRange)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) { nil }

    override var topMargin: CGFloat { look.above + (look.isFirst ? pad : 0) }
    override var bottomMargin: CGFloat { look.below + (look.isLast ? pad : 0) }

    /// 底色和横线比字宽，要画到字的外面去。
    override var renderingSurfaceBounds: CGRect {
        let frame = layoutFragmentFrame
        let bleed = isBand ? 1200 : 40.0, (above, below) = (isBand ? 200 : 2 + spill.above, 2 + spill.below)
        let whole = CGRect(x: -frame.minX - bleed, y: -above, width: 2 * bleed + 1600, height: frame.height + above + below)
        return super.renderingSurfaceBounds.union(whole)
    }

    /// 稿纸的横线，头一行往上、末一行往下，一直画到纸边外面。
    private var spill: (above: CGFloat, below: CGFloat) {
        guard isRuled, let all = textLayoutManager?.documentRange else { return (0, 0) }
        let isTop = all.location.compare(rangeInElement.location) == .orderedSame
        let isEnd = all.endLocation.compare(rangeInElement.endLocation) == .orderedSame
        return (isTop ? 600 : 0, isEnd ? 1600 : 0)
    }

    /// 有的主题把大标题印在一条通栏的色带上。
    private var isBand: Bool { look.isBand }

    override func draw(at point: CGPoint, in context: CGContext) {
        context.saveGState()
        defer { context.restoreGState() }
        if look.isDim { context.setAlpha(0.3) }
        decorate(at: point, in: context) { $0.under() }
        drawWords(at: point, in: context)
        decorate(at: point, in: context) { $0.over() }
    }

    /// 文本视图总在主线程上画。
    private func decorate(at point: CGPoint, in context: CGContext, _ work: @MainActor (Art) -> Void) {
        var (all, frame) = (textLineFragments, layoutFragmentFrame)
        // 全文最后空着的那一行，系统算在上一行里。底色、底线不跟着它往下多出一截。
        if all.count > 1, let last = all.last, last.characterRange.length == 0 {
            frame.size.height -= last.typographicBounds.height
            all.removeLast()
        }
        nonisolated(unsafe) let (context, lines) = (context, all)
        let (look, page, sight, room, pad, spill, pictureAlpha) = (look, page, sight, frame, pad, spill, pictureAlpha)
        MainActor.assumeIsolated {
            work(Art(look: look, page: page, sight: sight, pictureAlpha: pictureAlpha(), context: context, frame: room, point: point, lines: lines, pad: pad, spill: spill))
        }
    }

    /// 行高定死以后系统把字放在行底，往上挪一点才在正中。选区和光标照整行算，不受影响。
    private func drawWords(at point: CGPoint, in context: CGContext) {
        guard !look.isFolded, let first = textLineFragments.first else { return }
        let lift = { (line: NSTextLineFragment) in line.glyphOrigin.y - self.look.baseline }
        if textLineFragments.allSatisfy({ abs(lift($0) - lift(first)) < 0.5 }) {
            return super.draw(at: CGPoint(x: point.x, y: point.y - lift(first)), in: context)
        }
        // 混着别的字体的那几行，基线高低不一样，一行一行挪。
        for line in textLineFragments {
            let box = line.typographicBounds
            line.draw(at: CGPoint(x: point.x + box.minX, y: point.y + box.minY - lift(line)), in: context)
        }
    }
}

/// 一行里除了字以外的东西。
@MainActor
private struct Art {
    let look: LineLook
    let page: PageStyle
    let sight: Pictures.Sight?
    let pictureAlpha: CGFloat
    let context: CGContext
    let frame: CGRect
    let point: CGPoint
    let lines: [NSTextLineFragment]
    let pad: CGFloat
    let spill: (above: CGFloat, below: CGFloat)

    private var skin: Skin { page.skin }
    private var slots: Skin.Slots { page.skin.slots }
    /// 正文这一栏的左边。
    private var left: CGFloat { point.x - frame.minX }
    private var right: CGFloat { left + page.width }
    private var top: CGFloat { point.y }
    private var bottom: CGFloat { point.y + frame.height }
    private var size: CGFloat { page.size }

    /// 头一行字的基线。
    private var baseline: CGFloat { point.y + (lines.first?.typographicBounds.minY ?? 0) + look.baseline }

    private func ink(_ use: Skin.Use) -> CGColor { skin.platformColor(use).cgColor }

    // MARK: 字的下面

    func under() {
        rules()
        ground()
        if !look.isFolded { lines.forEach(washes) }
    }

    /// 稿纸上的横线，和两边的竖线。
    private func rules() {
        guard page.isRuled else { return }
        context.setFillColor(ink(.rule))
        if look.block == nil, !look.isFolded, look.picture == nil, let last = lines.last {
            // 从最后一行往上，一格一条。标题一行占两格的，中间那条会从字上穿过去，不画。
            let tall = max(1, Int((last.typographicBounds.height / page.lineHeight).rounded()))
            let bottom = last.typographicBounds.maxY - page.lineHeight / 6, top = lines[0].typographicBounds.minY
            var at = -Int(spill.below / page.lineHeight)
            while case let y = bottom - CGFloat(at) * page.lineHeight, y > -spill.above {
                if at <= 0 || at % tall == 0 || y < top {
                    context.fill([CGRect(x: left - 12, y: (point.y + y).rounded(), width: page.width + 24, height: 1)])
                }
                at += 1
            }
        }
        for x in [left - 13.5, right + 12] {
            context.fill([CGRect(x: x, y: top - spill.above, width: 1.5, height: frame.height + spill.above + spill.below)])
        }
    }

    /// 连成一片的几行共用的底。
    private func ground() {
        let start = left + look.edge
        switch look.block {
        case .code:
            fill(from: start, .sunk, radius: skin.shape.radiusLarge)
        case .credential:
            fill(from: start, .sunk, radius: skin.shape.radiusLarge)
        case .front:
            fill(from: start, .sunk, radius: skin.shape.radiusLarge)
        case let .callout(kind):
            fill(from: start - page.quoteStep, Callout(kind).ground, radius: skin.shape.radiusLarge)
        case .quote:
            quote()
        case .table:
            table()
        case nil:
            if look.isBand { band() }
        }
        // 引用里的代码、表格，外面那条竖线照样连着。
        if look.quote > 0, look.block != .quote, look.block?.calloutKind == nil { bars() }
    }

    private func quote() {
        if slots.quote == "box" {
            fill(from: left + look.edge - page.quoteStep, .sunk, radius: skin.shape.radiusLarge)
        } else {
            bars()
        }
    }

    private func bars() {
        guard slots.quote == "rule" else { return }
        context.setFillColor(ink(.edge))
        for level in 0..<look.quote {
            context.fill([CGRect(x: left + CGFloat(level) * page.quoteStep, y: top, width: 2, height: frame.height)])
        }
    }

    private func band() {
        context.setFillColor(ink(.bar))
        context.fill([CGRect(x: left - page.margin - 600, y: top - 200, width: page.width + 2 * page.margin + 1200, height: frame.height + 188)])
    }

    /// 头一行圆上面两个角，末一行圆下面两个角，中间的几行接得严丝合缝。
    private func fill(from start: CGFloat, _ use: Skin.Use, radius: CGFloat) {
        let box = CGRect(x: start, y: top, width: right - start, height: frame.height)
        let path = CGMutablePath()
        let (upper, lower) = (look.isFirst ? min(radius, frame.height / 2) : 0, look.isLast ? min(radius, frame.height / 2) : 0)
        path.move(to: CGPoint(x: box.minX, y: box.midY))
        path.addArc(tangent1End: CGPoint(x: box.minX, y: box.minY), tangent2End: CGPoint(x: box.midX, y: box.minY), radius: upper)
        path.addArc(tangent1End: CGPoint(x: box.maxX, y: box.minY), tangent2End: CGPoint(x: box.maxX, y: box.midY), radius: upper)
        path.addArc(tangent1End: CGPoint(x: box.maxX, y: box.maxY), tangent2End: CGPoint(x: box.midX, y: box.maxY), radius: lower)
        path.addArc(tangent1End: CGPoint(x: box.minX, y: box.maxY), tangent2End: CGPoint(x: box.minX, y: box.midY), radius: lower)
        path.closeSubpath()
        context.addPath(path)
        context.setFillColor(ink(use))
        context.fillPath()
    }

    // MARK: 表格

    private func table() {
        let start = left + look.indent, thin = 1.0
        let line = { (y: CGFloat, use: Skin.Use, width: CGFloat) in
            context.setFillColor(ink(use))
            context.fill([CGRect(x: start, y: y, width: right - start, height: width)])
        }
        let isHead = look.kind == .tableHead, isRule = look.kind == .tableRule
        guard !look.cells.isEmpty || isRule else { return }
        switch slots.table {
        case "three":
            if look.isFirst { line(top, .ink, 1.6) }
            if isRule { line(top, .ink, 0.8) }
            if look.isLast { line(bottom - 1.6, .ink, 1.6) }
        case "grid":
            if look.isFirst { line(top, .edge, 1.5) }
            if !isRule { line(bottom - thin, look.isLast ? .edge : .rule, thin) }
            context.setFillColor(ink(.rule))
            let gap = size * 1.4 / 2
            let inner = look.cells.dropFirst().map { start + $0.left - gap }
            for x in inner { context.fill([CGRect(x: x, y: top, width: thin, height: frame.height)]) }
            context.setFillColor(ink(.edge))
            for x in [start, right - 1.5] { context.fill([CGRect(x: x, y: top, width: 1.5, height: frame.height)]) }
        case "fill":
            if isHead {
                let box = CGRect(x: start, y: top, width: right - start, height: frame.height)
                context.addPath(CGPath(roundedRect: box, cornerWidth: min(skin.shape.radius, box.height / 2), cornerHeight: min(skin.shape.radius, box.height / 2), transform: nil))
                context.setFillColor(ink(.sunk))
                context.fillPath()
            } else if !isRule, !look.isLast {
                line(bottom - thin, .line, thin)
            }
        default:
            if !isRule { line(bottom - thin, .line, thin) }
        }
    }

    // MARK: 荧光、行内代码的底

    /// 底下已经垫着一层同样的颜色，再垫就看不出来了。
    private var isOnSunk: Bool {
        switch look.block {
        case let .callout(kind): Callout(kind).ground == .sunk
        case .quote: slots.quote == "box"
        default: look.kind == .tableHead && slots.table == "fill"
        }
    }

    private func washes(_ line: NSTextLineFragment) {
        let text = line.attributedString, own = line.characterRange, box = line.typographicBounds
        let origin = CGPoint(x: point.x + box.minX, y: point.y + box.minY + look.baseline)
        text.enumerateAttribute(.wash, in: own) { value, range, _ in
            guard let name = value as? String, let use = Skin.Use(rawValue: name) else { return }
            // 打头的是一个公式时，那几个字是收着的。
            let first = text.attribute(.font, at: range.location, effectiveRange: nil) as? PlatformFont, font = first.flatMap { $0.pointSize > 1 ? $0 : nil } ?? look.font
            let isCode = use == .sunk, em = font.pointSize
            let from = line.locationForCharacter(at: range.location).x
            let to = NSMaxRange(range) < NSMaxRange(own) ? line.locationForCharacter(at: NSMaxRange(range)).x : box.width
            let side = isCode ? PageStyle.washPad(size) : em * 0.08
            let above = isCode ? em * 1.16 : em * 0.98, below = isCode ? em * 0.42 : em * 0.24
            let rect = CGRect(x: origin.x + from - side, y: origin.y - above, width: to - from + 2 * side, height: above + below)
            let radius = min(skin.shape.radius, isCode ? 5 : 3, rect.height / 2, rect.width / 2)
            context.addPath(CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil))
            context.setFillColor(ink(use == .sunk && isOnSunk ? .line : use))
            context.fillPath()
        }
    }

    // MARK: 字的上面

    func over() {
        if !look.isFolded { lines.forEach(dots) }
        lines.forEach(formulas)
        bullet()
        picture()
        figure()
        if look.kind == .rule, look.isFolded { divider() }
        if look.isWrapped { cells() }
        if look.block == .credential { mask() }
        if look.block != nil, let kind = look.kind.calloutKind { callout(Callout(kind)) }
    }

    /// 中文的强调点在字下面。
    private func dots(_ line: NSTextLineFragment) {
        let text = line.attributedString, box = line.typographicBounds
        text.enumerateAttribute(.dots, in: line.characterRange) { value, range, _ in
            guard value != nil else { return }
            context.setFillColor(look.ink.cgColor)
            let words = text.string as NSString
            for index in range.location..<NSMaxRange(range) where (0x3400...0x9FFF).contains(words.character(at: index)) {
                let from = line.locationForCharacter(at: index).x
                let width = text.attributedSubstring(from: NSRange(location: index, length: 1)).size().width
                let center = CGPoint(x: point.x + box.minX + from + width / 2, y: point.y + box.minY + look.baseline + size * 0.3)
                let radius = size * 0.065
                context.fillEllipse(in: CGRect(x: center.x - radius, y: center.y - radius, width: 2 * radius, height: 2 * radius))
            }
        }
    }

    private func bullet() {
        guard let bullet = look.bullet else { return }
        let start = left + look.indent, middle = baseline - PageStyle.middle(size)
        switch bullet {
        case let .dot(level):
            let radius = size * 0.14, box = CGRect(x: start - size * 0.8 - radius, y: middle - radius, width: 2 * radius, height: 2 * radius)
            if level % 2 == 1 {
                context.setFillColor(ink(.ink2))
                context.fillEllipse(in: box)
            } else {
                context.setStrokeColor(ink(.ink2))
                context.setLineWidth(1.2)
                context.strokeEllipse(in: box.insetBy(dx: 0.3, dy: 0.3))
            }
        case let .number(text):
            let font = page.text(size).withTabularDigits
            let words = NSAttributedString(string: text, attributes: [.font: font, .foregroundColor: skin.platformColor(.ink2)])
            put(words, at: CGPoint(x: start - size * 0.42 - words.size().width, y: baseline - font.ascender))
        case let .task(done):
            box(LineFragment.box(look, page: page, left: left, baseline: baseline), done: done)
        }
    }

    private func box(_ rect: CGRect, done: Bool) {
        let radius = min(skin.shape.radius, 4)
        guard done else {
            context.addPath(CGPath(roundedRect: rect.insetBy(dx: 0.7, dy: 0.7), cornerWidth: radius, cornerHeight: radius, transform: nil))
            context.setStrokeColor(ink(.edge))
            context.setLineWidth(1.4)
            return context.strokePath()
        }
        context.addPath(CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil))
        context.setFillColor(ink(.accent))
        context.fillPath()
        let at = { (x: CGFloat, y: CGFloat) in CGPoint(x: rect.minX + rect.width * x, y: rect.minY + rect.height * y) }
        context.addLines(between: [at(0.26, 0.52), at(0.43, 0.69), at(0.76, 0.33)])
        context.setStrokeColor(ink(.onAccent))
        context.setLineWidth(1.8)
        context.setLineCap(.round)
        context.setLineJoin(.round)
        context.strokePath()
    }

    private func divider() {
        context.setFillColor(ink(.edge))
        context.fill([CGRect(x: left + look.indent, y: ((top + bottom) / 2).rounded(), width: right - left - look.indent, height: 1)])
    }

    private func picture() {
        guard let picture = look.picture, picture.size.height > 0 else { return }
        let start = top + (look.isFirst ? pad : 0)
        let rect = CGRect(origin: CGPoint(x: left + look.indent, y: start), size: picture.size)
        let radius = min(skin.shape.radius, rect.height / 2)
        context.saveGState()
        context.addPath(CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil))
        switch sight {
        case let .photo(image):
            context.clip()
            if pictureAlpha < 1 {
                context.setFillColor(ink(.sunk))
                context.fill(rect)
                context.setAlpha(pictureAlpha)
            }
            inPlatformContext { image.draw(in: rect) }
        case let .ink(ink):
            context.clip()
            if pictureAlpha < 1 {
                context.setAlpha(pictureAlpha)
            }
            context.translateBy(x: rect.minX, y: rect.minY)
            context.scaleBy(x: rect.width / max(1, ink.size.width), y: rect.height / max(1, ink.size.height))
            ink.draw(in: context, skin: skin)
        case nil where picture.isLater:
            context.setFillColor(ink(.sunk))
            context.fillPath()
            context.restoreGState()
            let icon = picture.percent == nil ? (picture.isRemote ? "globe" : "arrow.down.circle") : "xmark"
            symbol(icon, center: CGPoint(x: rect.minX + 25, y: rect.midY), side: 18, ink: .ink2)
            let labelText = picture.percent.map { "\($0)%" } ?? picture.laterName
            let font = page.ui((size * 0.86).rounded())
            let words = NSAttributedString(string: labelText, attributes: [.font: font, .foregroundColor: skin.platformColor(.ink2)])
            put(words, at: CGPoint(x: rect.minX + 44, y: (rect.midY - words.size().height / 2).rounded()))
            return
        case nil:
            context.setFillColor(ink(.sunk))
            context.fillPath()
        }
        context.restoreGState()
        guard !picture.label.isEmpty, !picture.isInk else { return }
        let font = page.ui((size * 0.82).rounded())
        let words = NSAttributedString(string: picture.label, attributes: [.font: font, .foregroundColor: skin.platformColor(.ink2)])
        let width = min(words.size().width, rect.width)
        put(words, at: CGPoint(x: rect.midX - width / 2, y: rect.maxY + size * 0.4))
    }

    /// 夹在字里的公式，落在同一条基线上。
    private func formulas(_ line: NSTextLineFragment) {
        guard !look.isWrapped else { return }
        let box = line.typographicBounds
        line.attributedString.enumerateAttribute(.formula, in: line.characterRange) { value, range, _ in
            guard let math = value as? InlineMath else { return }
            // 前一个字后面空出来的，系统把一半算在这个字前面。量下一个字，再退回公式的一半，才是它真正的左边。
            let from = line.locationForCharacter(at: range.location + 1).x - math.width / 2
            math.draw(in: context, baseline: CGPoint(x: point.x + box.minX + from, y: point.y + box.minY + look.baseline), color: look.ink.cgColor)
        }
    }

    /// 单独一段的公式和图表，放在正中。
    private func figure() {
        guard let figure = look.figure else { return }
        let gap = (size * 0.5).rounded() / 2, inset: CGFloat = figure.isPreview ? 16 : 0
        let (start, end) = (left + look.edge + inset, right - inset - (look.quote > 0 ? page.quoteStep : 0))
        let room = figure.isPreview ? look.below : look.above, head = figure.isPreview ? bottom - pad - room : top + (look.isFirst ? pad : 0)
        let box = CGRect(x: (start + max(0, end - start - figure.size.width) / 2).rounded(), y: head + max(gap, (room - figure.size.height) / 2), width: figure.size.width, height: figure.size.height)
        switch figure.sight {
        case let .formula(picture, tag):
            let baseline = box.minY + ceil(picture.box.ascent) * figure.scale
            picture.draw(in: context, baseline: CGPoint(x: box.minX, y: baseline), scale: figure.scale, color: ink(.ink))
            guard let tag else { return }
            let font = page.text(size), words = NSAttributedString(string: "(\(tag))", attributes: [.font: font, .foregroundColor: skin.platformColor(.ink2)])
            put(words, at: CGPoint(x: end - words.size().width, y: baseline - font.ascender))
        case let .diagram(picture):
            picture.draw(in: context, box: box, isDark: isDark)
        case .waiting:
            guard !figure.isPreview else { return }
            context.addPath(CGPath(roundedRect: box, cornerWidth: skin.shape.radius, cornerHeight: skin.shape.radius, transform: nil))
            context.setFillColor(ink(.sunk))
            context.fillPath()
        }
    }

    private var isDark: Bool {
        #if os(macOS)
        NSAppearance.currentDrawing().bestMatch(from: [.aqua, .darkAqua]) == .darkAqua
        #else
        UITraitCollection.current.userInterfaceStyle == .dark
        #endif
    }

    /// 放不下的表格，每一格自己折行。
    private func cells() {
        let start = left + look.indent, head = top + (size * 0.35).rounded()
        for cell in look.cells {
            let box = CGRect(x: start + cell.left, y: head, width: cell.width, height: .greatestFiniteMagnitude)
            inPlatformContext { TableCell.draw(cell, in: box, line: page.lineHeight * TableCell.leading, color: nil) }
        }
    }

    /// 账号密码不显示，长短也看不出来。光标进去才看得到。
    private func mask() {
        guard look.isFolded else { return }
        let middle = (top + (look.isFirst ? pad : 0) + bottom - (look.isLast ? pad : 0)) / 2
        context.setFillColor(ink(.ink3))
        for index in 0..<8 {
            let radius = size * 0.13
            let x = left + look.indent + size * 0.55 * CGFloat(index)
            context.fillEllipse(in: CGRect(x: x, y: middle - radius, width: 2 * radius, height: 2 * radius))
        }
    }

    private func callout(_ callout: Callout) {
        let font = page.ui((size * 0.95).rounded(), weight: 600)
        let start = left + look.edge, middle = baseline - PageStyle.middle(size)
        symbol(callout.symbol, center: CGPoint(x: start + size * 0.5, y: middle), side: size * 1.05, ink: callout.ink)
        // 没有自己写标题的，补上这一类的名字。
        guard look.isFolded else { return }
        let words = NSAttributedString(string: callout.name, attributes: [.font: font, .foregroundColor: skin.platformColor(callout.ink)])
        put(words, at: CGPoint(x: left + look.indent, y: baseline - font.ascender))
    }

    private func symbol(_ name: String, center: CGPoint, side: CGFloat, ink use: Skin.Use) {
        #if os(macOS)
        let tint = NSImage.SymbolConfiguration(pointSize: side * 0.86, weight: .semibold).applying(.init(paletteColors: [skin.platformColor(use)]))
        guard let image = NSImage(systemSymbolName: name, accessibilityDescription: nil)?.withSymbolConfiguration(tint) else { return }
        #else
        let shape = UIImage.SymbolConfiguration(pointSize: side * 0.86, weight: .semibold)
        guard let image = UIImage(systemName: name, withConfiguration: shape)?.withTintColor(skin.platformColor(use), renderingMode: .alwaysOriginal) else { return }
        #endif
        let box = image.size
        inPlatformContext { image.draw(in: CGRect(x: center.x - box.width / 2, y: center.y - box.height / 2, width: box.width, height: box.height)) }
    }

    private func put(_ words: NSAttributedString, at point: CGPoint) {
        inPlatformContext { words.draw(at: point) }
    }

    private func inPlatformContext(_ work: () -> Void) {
        #if os(macOS)
        NSGraphicsContext.saveGraphicsState()
        NSGraphicsContext.current = NSGraphicsContext(cgContext: context, flipped: true)
        work()
        NSGraphicsContext.restoreGraphicsState()
        #else
        UIGraphicsPushContext(context)
        work()
        UIGraphicsPopContext()
        #endif
    }
}

extension LineFragment {
    /// 任务方框在哪里。画的时候和点的时候用同一个。
    @MainActor
    static func box(_ look: LineLook, page: PageStyle, left: CGFloat, baseline: CGFloat) -> CGRect {
        let side = (page.size * 1.02).rounded(), middle = baseline - PageStyle.middle(page.size)
        return CGRect(x: left + look.indent - page.size * 0.5 - side, y: (middle - side / 2).rounded(), width: side, height: side)
    }
}

/// 提示块的几种。
@MainActor
struct Callout {
    let name: String
    let symbol: String
    let ink: Skin.Use
    let ground: Skin.Use

    init(_ kind: String) {
        (name, symbol, ink, ground) = switch kind {
        case "tip": ("提示", "lightbulb", .ok, .sunk)
        case "important": ("重要", "exclamationmark.bubble", .accent, .wash)
        case "warning": ("注意", "exclamationmark.triangle", .need, .needWash)
        case "caution": ("小心", "exclamationmark.octagon", .bad, .needWash)
        default: ("说明", "info.circle", .washInk, .wash)
        }
    }
}

/// 表格里自己折行的一格。
enum TableCell {
    /// 折了行的格子，行距比正文紧一点。
    static let leading = 0.88

    static func height(_ cell: LineLook.Cell, line: CGFloat) -> CGFloat {
        guard cell.words.length > 0 else { return 0 }
        let box = words(cell, line: line).boundingRect(with: CGSize(width: cell.width, height: .greatestFiniteMagnitude), options: .usesLineFragmentOrigin, context: nil)
        return ceil(box.height)
    }

    @MainActor
    static func draw(_ cell: LineLook.Cell, in box: CGRect, line: CGFloat, color: PlatformColor?) {
        guard cell.words.length > 0 else { return }
        let words = words(cell, line: line)
        let font = words.attribute(.font, at: words.length - 1, effectiveRange: nil) as? PlatformFont
        // 和正文一样，把字从行底挪到正中。
        let lift = font.map { max(0, (line - ($0.ascender - $0.descender)) / 2) } ?? 0
        words.draw(with: box.offsetBy(dx: 0, dy: -lift), options: .usesLineFragmentOrigin, context: nil)
    }

    private static func words(_ cell: LineLook.Cell, line: CGFloat) -> NSAttributedString {
        let words = NSMutableAttributedString(attributedString: cell.words)
        let shape = NSMutableParagraphStyle()
        (shape.minimumLineHeight, shape.maximumLineHeight) = (line, line)
        shape.alignment = cell.align == .end ? .right : cell.align == .center ? .center : .natural
        shape.lineBreakStrategy = .pushOut
        words.addAttribute(.paragraphStyle, value: shape, range: NSRange(location: 0, length: words.length))
        // 自己折行的格子由系统整段画，公式要换成一张小图才在里面。
        words.enumerateAttribute(.formula, in: NSRange(location: 0, length: words.length), options: .reverse) { value, range, _ in
            guard let math = value as? InlineMath else { return }
            let color = words.attribute(.foregroundColor, at: max(0, range.location - 1), effectiveRange: nil) as? PlatformColor
            words.replaceCharacters(in: range, with: math.attachment(color.flatMap { $0 == .clear ? nil : $0 } ?? cell.ink))
        }
        return words
    }
}
