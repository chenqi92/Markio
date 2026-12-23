import Foundation
import MarkioText

#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// 把“这一行是什么”变成字体、颜色和行距，涂到文字上。原文一个字都不动。
@MainActor
struct Styler {
    let page: PageStyle
    /// 图有多大。还没取到的先占一点地方。
    let picture: (String) -> LineLook.Picture
    /// 图表画好了没有。`isOpen` 的那一块正在写。
    let diagram: (_ source: String, _ isOpen: Bool) -> Diagrams.State

    typealias Attributes = [NSAttributedString.Key: Any]

    /// 收起来的字缩到看不见。宽度几乎是零，光标、选区照样能停在它两边。
    private static let folded: Attributes = [
        .font: PlatformFont.systemFont(ofSize: 0.01), .foregroundColor: PlatformColor.clear, .kern: 0,
    ]

    /// `caret` 在放不下的表格里时，那一行露出原文来改。
    func lay(_ lines: [PaintLine], into text: NSTextStorage, caret: NSRange) {
        guard !lines.isEmpty else { return }
        text.beginEditing()
        if page.isSource {
            for line in lines { lay(source: line, into: text) }
            return text.endEditing()
        }
        for line in lines { lay(line, into: text) }
        join(lines.map(\.range.lowerBound), in: text)
        var tables: [NSRange] = []
        for start in lines.map(\.range.lowerBound) {
            // 上下挨着的也看：旁边一行没了、不再是表格了，剩下的几行要重新对齐。
            for at in [line(start - 1, in: text).location, start, NSMaxRange(line(start, in: text))] where look(at: at, in: text)?.block == .table {
                if let last = tables.last, NSLocationInRange(at, last) { continue }
                tables.append(whole(.table, around: at, in: text))
            }
        }
        for table in tables { align(table, in: text, caret: caret) }
        text.endEditing()
    }

    /// 光标进出了放不下的表格的某一行。
    func reopen(tableAt place: Int, in text: NSTextStorage, caret: NSRange) {
        guard look(at: place, in: text)?.isWrapped == true else { return }
        text.beginEditing()
        align(whole(.table, around: place, in: text), in: text, caret: caret)
        text.endEditing()
    }

    /// `focus` 以外的画淡。空的就都照平常画。
    func dim(_ ranges: [NSRange], focus: NSRange?, in text: NSTextStorage) {
        for range in ranges {
            text.enumerateAttribute(.look, in: NSIntersectionRange(range, NSRange(location: 0, length: text.length))) { value, range, _ in
                guard let look = value as? LineLook else { return }
                let isDim = focus.map { NSIntersectionRange($0, range).length == 0 } ?? false
                if look.isDim != isDim { text.addAttribute(.look, value: look.with { $0.isDim = isDim }, range: range) }
            }
        }
    }

    // MARK: 源码

    /// 标记淡一点，内容照旧分颜色，字的大小都一样。
    private func lay(source line: PaintLine, into text: NSTextStorage) {
        let range = NSRange(line.range), color = page.skin.platformColor
        guard range.length > 0 else { return }
        let size = (page.size * 0.92 * 2).rounded() / 2, height = (size * 1.8).rounded()
        var (font, ink, hidden) = (page.mono(size), color(.ink), line.hidden)
        switch line.kind {
        case .heading: (font, ink) = (page.mono(size, weight: 650), color(.heading))
        // 收成一张图的，原文整段都算标记，这里要当内容看。
        case .drawing: hidden = []
        default: break
        }
        let shape = NSMutableParagraphStyle()
        (shape.minimumLineHeight, shape.maximumLineHeight, shape.lineBreakStrategy) = (height, height, [])
        let base: Attributes = [.font: font, .foregroundColor: ink, .kern: 0, .paragraphStyle: shape]
        text.setAttributes(base, range: range)
        for run in line.runs {
            let range = NSRange(run.range)
            switch run.kind {
            case .strong: refont(range, in: text) { Typeface.variant(of: $0, weight: 650) }
            case .emphasis: refont(range, in: text) { Typeface.variant(of: $0, italic: true) }
            case .strike: text.addAttribute(.foregroundColor, value: color(.ink3), range: range)
            case .highlight: text.addAttribute(.wash, value: Skin.Use.mark.rawValue, range: range)
            case .code, .math, .formula: text.addAttribute(.foregroundColor, value: color(.k2), range: range)
            case .html: text.addAttribute(.foregroundColor, value: color(.ink3), range: range)
            case let .ink(ink): text.addAttribute(.foregroundColor, value: color(ink.use), range: range)
            case .tag, .footnote, .image: text.addAttribute(.foregroundColor, value: color(.link), range: range)
            case let .link(target, anchor, isExternal):
                text.addAttributes([.foregroundColor: color(.link), .goal: Goal(target: target, anchor: anchor, isExternal: isExternal)], range: range)
            }
        }
        for mark in hidden + line.shown + (line.bullet.map { [$0.range] } ?? []) { text.addAttribute(.foregroundColor, value: color(.syn), range: NSRange(mark)) }
        var look = LineLook.Plan(kind: line.kind)
        (look.font, look.ink, look.baseline) = (font, ink, (height / 2 + PageStyle.middle(size)).rounded())
        text.addAttribute(.look, value: LineLook(look), range: range)
    }

    // MARK: 一行

    private func lay(_ line: PaintLine, into text: NSTextStorage) {
        var line = line, figure: LineLook.Figure?
        if case let .drawing(drawing) = line.kind {
            let state = figureState(drawing, line)
            figure = state.figure
            // 画不出来的图表，照代码放着。
            if state.isBroken, !drawing.isOpen { (line.kind, line.hidden, line.shown) = (drawing.isFence ? .fence : .code, [], []) }
        }
        let range = NSRange(line.range)
        guard range.length > 0 else { return }
        let words = text.string as NSString
        let hasBreak = words.character(at: NSMaxRange(range) - 1) == 10
        let content = NSRange(location: range.location, length: range.length - (hasBreak ? 1 : 0))
        let isFolded = line.hidden.count == 1 && NSRange(line.hidden[0]) == content

        var look = LineLook.Plan(kind: line.kind, quote: line.quote, isFolded: isFolded && content.length > 0)
        if case let .drawing(drawing) = line.kind { (look.isFolded, look.figure) = (!drawing.isOpen, figure) }
        var ground = ground(line, &look)
        if line.quote > 0 { ground.tail = max(ground.tail, page.quoteStep) }
        var base: Attributes = [.font: ground.font, .foregroundColor: ground.color, .kern: ground.tracking]
        if ground.isTabular { base[.font] = ground.font.withTabularDigits }

        look.edge = CGFloat(line.quote) * page.quoteStep + CGFloat(line.level) * page.step
        look.indent += look.edge
        (look.font, look.ink) = (base[.font] as? PlatformFont ?? ground.font, ground.color)
        if let bullet = line.bullet {
            look.bullet = switch bullet.kind {
            case .dot: .dot(level: line.level)
            case .number: .number(words.substring(with: NSRange(bullet.range)).trimmingCharacters(in: .whitespaces))
            case let .task(done, _): .task(done: done)
            }
            if case .task(true, _) = bullet.kind { base[.foregroundColor] = page.skin.platformColor(.ink3) }
        }
        look.baseline = (ground.height / 2 + PageStyle.middle(ground.font.pointSize)).rounded()
        // 字站在线上，大字也不压着线。
        if page.isRuled { look.baseline = min(look.baseline, ground.height - page.lineHeight / 6 - ground.font.pointSize * 0.2) }
        let maths = formulas(in: line, room: page.width - look.indent - ground.tail)
        // 有一行里放不下的高公式，这一段的行都高一点。
        let (rise, drop) = (maths.map(\.rise).max() ?? 0, maths.map(\.drop).max() ?? 0), extra = (above: max(0, rise + 2 - look.baseline), below: max(0, drop + 2 - ground.height + look.baseline))
        if !maths.isEmpty, extra.above + extra.below > 0 {
            let taller = page.isRuled ? ((extra.above + extra.below) / page.lineHeight).rounded(.up) * page.lineHeight : (extra.above + extra.below).rounded(.up)
            ground.height += taller
            look.baseline += (taller - extra.below).rounded()
        }
        let shape = NSMutableParagraphStyle()
        shape.minimumLineHeight = ground.height
        shape.maximumLineHeight = ground.height
        shape.firstLineHeadIndent = look.indent
        shape.headIndent = look.indent
        shape.tailIndent = -ground.tail
        shape.alignment = ground.alignment
        shape.lineBreakStrategy = .pushOut
        if !line.cells.isEmpty { shape.lineBreakMode = .byClipping }
        base[.paragraphStyle] = shape
        text.setAttributes(base, range: range)

        for run in line.runs { lay(run, on: ground, into: text) }
        for mark in line.shown { text.addAttributes(signs, range: NSRange(mark)) }
        for mark in line.hidden { fold(NSRange(mark), in: text) }
        if let bullet = line.bullet { fold(NSRange(bullet.range), in: text) }
        for run in line.runs where run.kind == .code || run.kind == .math { loosen(run, in: text) }
        for math in maths {
            text.addAttributes([.formula: math, .kern: math.width], range: NSRange(location: math.place, length: 1))
            // 划重点里夹着的，底色从它下面连过去。
            if line.runs.contains(where: { $0.kind == .highlight && $0.range.contains(math.place) }), let own = line.runs.first(where: { if case .formula = $0.kind { $0.range.lowerBound == math.place } else { false } }) {
                text.addAttribute(.wash, value: Skin.Use.mark.rawValue, range: NSRange(own.range))
            }
        }
        // 表格里隔着竖线的两格不算挨着。
        for part in !ground.isProse ? [] : line.cells.isEmpty ? [content] : line.cells.map({ NSRange($0.range) }) {
            space(part, folded: line.hidden, bullet: line.bullet, by: ground.tracking, in: text)
        }
        for cell in line.cells {
            let words = text.attributedSubstring(from: NSRange(cell.range))
            look.cells.append(.init(start: cell.range.lowerBound - line.range.lowerBound, end: cell.range.upperBound - line.range.lowerBound, align: cell.align, words: words, ink: ground.color))
        }
        if !line.cells.isEmpty { look.plain = line.shifted(by: -line.range.lowerBound) }
        text.addAttribute(.look, value: LineLook(look), range: range)
    }

    private func fold(_ range: NSRange, in text: NSTextStorage) {
        text.addAttributes(Self.folded, range: range)
        for key in [NSAttributedString.Key.wash, .formula, .dots, .underlineStyle, .strikethroughStyle, .link, .baselineOffset] {
            text.removeAttribute(key, range: range)
        }
    }

    /// 行内代码的底色比字宽一点，两头收起来的标记正好让出这点地方。
    private func loosen(_ run: PaintRun, in text: NSTextStorage) {
        for place in [run.range.lowerBound, run.range.upperBound - 1] {
            guard let font = text.attribute(.font, at: place, effectiveRange: nil) as? PlatformFont, font.pointSize < 1 else { continue }
            text.addAttribute(.kern, value: PageStyle.washPad(page.size), range: NSRange(location: place, length: 1))
        }
    }

    /// 露出来的标记，比正文淡。
    private var signs: Attributes { [.foregroundColor: page.skin.platformColor(.syn), .kern: 0] }

    // MARK: 整行的样子

    private struct Ground {
        var font: PlatformFont
        var color: PlatformColor
        var height: CGFloat
        var tracking: CGFloat = 0
        var tail: CGFloat = 0
        var alignment: NSTextAlignment = .natural
        var isTabular = false
        /// 是不是平常的文章，中文和西文之间要空一点。
        var isProse = true
    }

    private func ground(_ line: PaintLine, _ look: inout LineLook.Plan) -> Ground {
        let skin = page.skin, size = page.size
        let color = skin.platformColor
        let tracking = skin.type.tracking * size
        let body = Ground(font: page.text(size), color: color(line.quote > 0 ? .ink2 : .ink), height: page.lineHeight, tracking: tracking)
        let code = Ground(font: page.mono(page.codeSize), color: color(.ink), height: (page.codeSize * 1.7).rounded(), isProse: false)
        if line.quote > 0 { look.block = .quote }

        switch line.kind {
        case .gap:
            var gap = body
            gap.height = page.gap
            return gap
        case .blank, .body:
            return body
        case let .heading(level):
            let own = page.headingSize(level)
            var heading = body
            heading.font = page.heading(level)
            heading.color = color(.heading)
            heading.height = (own * (level == 1 ? 1.28 : 1.45)).rounded()
            heading.tracking = skin.type.tracking * own
            if skin.slots.title == "center", level == 1 { heading.alignment = .center }
            if skin.slots.title == "band", level == 1, line.range.lowerBound == 0 {
                look.isBand = true
                heading.color = color(.barInk)
                look.below = 24
                return heading
            }
            look.above = line.range.lowerBound == 0 ? 0 : (size * [0, 1.4, 1.2, 0.6, 0.3][min(level, 4)]).rounded()
            look.below = level == 1 ? (size * 0.2).rounded() : 0
            if page.isRuled {
                // 占整数行，前后空一行，后面的字才还落在线上。
                heading.height = page.lineHeight * (own * 1.15 / page.lineHeight).rounded(.up)
                (look.above, look.below) = (look.above > 0 ? page.lineHeight : 0, 0)
            }
            return heading
        case .code, .math, .fence:
            var block = code
            look.block = .code
            look.indent += 16
            block.tail = 16
            if line.kind == .fence {
                block.color = color(.syn)
                if look.isFolded { block.height = 12 }
            }
            return block
        case .credential:
            var block = code
            look.block = .credential
            look.indent += 16
            block.tail = 16
            return block
        case let .drawing(drawing):
            guard drawing.isOpen else {
                var row = code
                row.height = 0.02
                if drawing.isFirst { look.above = figureRoom(look.figure) }
                return row
            }
            var block = code
            look.block = .code
            look.indent += 16
            block.tail = 16
            if drawing.isFence { block.color = color(.syn) }
            if drawing.isLast { look.below = figureRoom(look.figure) }
            return block
        case .front:
            var front = code
            look.block = .front
            front.color = color(.ink3)
            return front
        case .html:
            var html = code
            html.color = color(.ink3)
            return html
        case .tableHead, .table:
            var row = body
            look.block = .table
            row.font = page.text((size * 0.94 * 2).rounded() / 2, weight: line.kind == .tableHead ? 600 : 400)
            row.color = color(line.kind == .tableHead ? .ink2 : .ink)
            row.height = (page.lineHeight * 1.18).rounded()
            row.isTabular = true
            return row
        case .tableRule:
            var rule = code
            look.block = .table
            rule.color = color(.syn)
            if look.isFolded { rule.height = 1 }
            return rule
        case .rule:
            var rule = body
            rule.color = color(.syn)
            return rule
        case let .picture(target, label):
            var source = code
            source.color = color(.syn)
            var picture = picture(target)
            picture.label = label
            look.picture = picture
            look.above = room(for: picture)
            if look.isFolded { source.height = 4 }
            return source
        case let .callout(kind):
            var title = body
            look.block = .callout(kind)
            look.indent += page.step
            title.font = page.text(size, weight: 600)
            title.color = color(.ink)
            return title
        case .footnote:
            var note = body
            note.font = page.text((size * 0.9).rounded())
            note.color = color(.ink2)
            return note
        }
    }

    private func room(for picture: LineLook.Picture) -> CGFloat {
        guard picture.size.height > 0 else { return 0 }
        return picture.size.height + (picture.label.isEmpty || picture.isInk ? 4 : page.lineHeight)
    }

    /// 图取来了，知道有多大了。
    func fit(_ look: LineLook) -> LineLook {
        guard let old = look.picture else { return look }
        var new = picture(old.target)
        new.label = old.label
        return look.with { ($0.picture, $0.above) = (new, room(for: new)) }
    }

    // MARK: 公式和图表

    private func figureState(_ drawing: Drawing, _ line: PaintLine) -> (figure: LineLook.Figure?, isBroken: Bool) {
        let edge = CGFloat(line.quote) * page.quoteStep + CGFloat(line.level) * page.step
        let room = page.width - edge - (line.quote > 0 ? page.quoteStep : 0) - (drawing.isOpen ? 32 : 0)
        let isShown = drawing.isOpen ? drawing.isLast : drawing.isFirst
        func fitted(_ sight: LineLook.Figure.Sight, _ size: CGSize) -> LineLook.Figure {
            let scale = min(1, room / max(1, size.width))
            return .init(sight: sight, size: CGSize(width: size.width * scale, height: size.height * scale), scale: scale, isPreview: drawing.isOpen)
        }
        switch drawing.kind {
        case .formula:
            guard isShown, let (picture, tag) = Maths.picture(drawing.source, size: page.size * 1.08, isDisplay: true, page: page) else { return (nil, false) }
            return (fitted(.formula(picture, tag: tag), picture.size), false)
        case .diagram:
            switch diagram(drawing.source, drawing.isOpen) {
            case let .ready(picture): return (isShown ? fitted(.diagram(picture), picture.size) : nil, false)
            case .loading: return (isShown ? .init(sight: .waiting, size: CGSize(width: room, height: page.lineHeight * 4)) : nil, false)
            case .broken: return (nil, true)
            }
        }
    }

    /// 图上下都要空一点。印着横线的纸上占整数行。
    private func figureRoom(_ figure: LineLook.Figure?) -> CGFloat {
        guard let figure else { return 0 }
        let height = figure.size.height + (figure.isPreview ? 2 : 1) * (page.size * 0.5).rounded()
        return page.isRuled ? (height / page.lineHeight).rounded(.up) * page.lineHeight : height.rounded(.up)
    }

    /// 收着的行内公式，各排成什么样。
    private func formulas(in line: PaintLine, room: CGFloat) -> [InlineMath] {
        line.runs.compactMap { run in
            guard case let .formula(source) = run.kind, line.hidden.contains(where: { $0.contains(run.range.lowerBound) }) else { return nil }
            let size: CGFloat = switch line.kind {
            case let .heading(level): page.headingSize(level)
            case .tableHead, .table: page.size * 0.94
            default: page.size
            }
            guard let (picture, _) = Maths.picture(source, size: size * 1.05, isDisplay: false, page: page) else { return nil }
            return InlineMath(picture, scale: min(1, room / max(1, picture.box.width + 4)), place: run.range.lowerBound)
        }
    }

    // MARK: 行里的几个字

    private func lay(_ run: PaintRun, on ground: Ground, into text: NSTextStorage) {
        let range = NSRange(run.range)
        let skin = page.skin
        switch run.kind {
        case .strong:
            refont(range, in: text) { Typeface.variant(of: $0, weight: 650) }
        case .emphasis:
            refont(range, in: text) { Typeface.variant(of: $0, italic: true) }
            text.addAttribute(.dots, value: true, range: range)
        case .strike:
            text.addAttributes([.strikethroughStyle: 1, .foregroundColor: skin.platformColor(.ink3)], range: range)
        case .highlight:
            text.addAttribute(.wash, value: Skin.Use.mark.rawValue, range: range)
        case .code, .math:
            let mono = page.mono((ground.font.pointSize * 0.88 * 2).rounded() / 2)
            text.addAttributes([.font: mono, .wash: Skin.Use.sunk.rawValue, .kern: 0], range: range)
        case .html:
            text.addAttribute(.foregroundColor, value: skin.platformColor(.ink3), range: range)
        case let .ink(ink):
            text.addAttribute(.foregroundColor, value: skin.platformColor(ink.use), range: range)
        case .formula:
            // 露着原文的时候和行内代码一个样。收着的由 `lay` 量好了再放。
            text.addAttributes([.font: page.mono((ground.font.pointSize * 0.88 * 2).rounded() / 2), .kern: 0], range: range)
        case .tag:
            text.addAttribute(.foregroundColor, value: skin.platformColor(.link), range: range)
        case .footnote:
            text.addAttributes([.foregroundColor: skin.platformColor(.link)], range: range)
        case .image:
            text.addAttribute(.foregroundColor, value: skin.platformColor(.link), range: range)
        case let .link(target, anchor, isExternal):
            var link: Attributes = [.foregroundColor: skin.platformColor(.link)]
            link[.goal] = Goal(target: target, anchor: anchor, isExternal: isExternal)
            if skin.slots.link == "underline" {
                link[.underlineStyle] = 1
                link[.underlineColor] = skin.platformColor(.link).withAlphaComponent(0.45)
            }
            text.addAttributes(link, range: range)
        }
    }

    /// 里面可能还套着别的样子，一段一段换字体，不把它们抹平。
    private func refont(_ range: NSRange, in text: NSTextStorage, _ change: (PlatformFont) -> PlatformFont) {
        text.enumerateAttribute(.font, in: range) { font, part, _ in
            guard let font = font as? PlatformFont else { return }
            text.addAttribute(.font, value: change(font), range: part)
        }
    }

    /// 中文和西文、数字挨着的地方空开一点。只是看起来，原文里不加空格。
    private func space(_ range: NSRange, folded: [Range<Int>], bullet: PaintBullet?, by tracking: CGFloat, in text: NSTextStorage) {
        let words = text.string as NSString
        var units = [unichar](repeating: 0, count: range.length)
        words.getCharacters(&units, range: range)
        var skip = folded.map(NSRange.init) + [bullet.map { NSRange($0.range) }].compactMap(\.self)
        skip.sort { $0.location < $1.location }
        var next = 0, last: (at: Int, script: Script)?
        for (offset, unit) in units.enumerated() {
            let at = range.location + offset
            while next < skip.count, NSMaxRange(skip[next]) <= at { next += 1 }
            if next < skip.count, NSLocationInRange(at, skip[next]) { continue }
            let script = Script(unit)
            if let last, last.script != script, last.script != .other, script != .other {
                let font = text.attribute(.font, at: last.at, effectiveRange: nil) as? PlatformFont
                text.addAttribute(.kern, value: tracking + (font?.pointSize ?? page.size) * 0.16, range: NSRange(location: last.at, length: 1))
            }
            last = (at, script)
        }
    }

    private enum Script {
        case han, latin, other

        init(_ unit: unichar) {
            switch unit {
            case 0x30...0x39, 0x41...0x5A, 0x61...0x7A, 0xC0...0x24F, 0x370...0x52F: self = .latin
            // 汉字、假名、谚文；标点自己带着空，不算。
            case 0x3041...0x30FF, 0x3400...0x4DBF, 0x4E00...0x9FFF, 0xAC00...0xD7A3, 0xF900...0xFAFF, 0xD840...0xD87F, 0xDC00...0xDFFF: self = .han
            default: self = .other
            }
        }
    }

    // MARK: 连成一片的几行

    private func look(at place: Int, in text: NSTextStorage) -> LineLook? {
        guard place >= 0, place < text.length else { return nil }
        return text.attribute(.look, at: place, effectiveRange: nil) as? LineLook
    }

    /// 重涂过的几行和上下相邻的行是不是同一片，决定圆角、竖线和外边的线画在哪里。
    private func join(_ starts: [Int], in text: NSTextStorage) {
        var touched: [Int] = []
        for start in starts {
            var at = start
            _ = settle(at, in: text)
            touched.append(at)
            // 提示块的头一行变了，下面几行跟着变。
            repeat {
                at = NSMaxRange(line(at, in: text))
                touched.append(at)
            } while settle(at, in: text)
        }
        var done: Set<Int> = []
        for start in touched {
            for at in [line(start - 1, in: text).location, start] where done.insert(at).inserted { edge(at, in: text) }
        }
    }

    /// 引用里的一行，要看上面才知道是不是在提示块里。返回有没有变。
    private func settle(_ start: Int, in text: NSTextStorage) -> Bool {
        guard let own = look(at: start, in: text), own.quote > 0, own.kind.calloutKind == nil else { return false }
        guard own.block == .quote || own.block?.calloutKind != nil else { return false }
        let before = look(at: start - 1, in: text)
        let kind = before?.quote == own.quote ? before?.block?.calloutKind : nil
        let block = kind.map(LineLook.Block.callout) ?? .quote
        guard block != own.block else { return false }
        text.addAttribute(.look, value: own.with { $0.block = block }, range: line(start, in: text))
        return true
    }

    private func edge(_ start: Int, in text: NSTextStorage) {
        guard let own = look(at: start, in: text), let block = own.block else { return }
        let line = line(start, in: text)
        let same = { (other: LineLook?) in other?.block == block && other?.quote == own.quote }
        let after = look(at: NSMaxRange(line), in: text)
        let isFirst = own.kind.calloutKind != nil || !same(look(at: start - 1, in: text))
        let isLast = !same(after) || after?.kind.calloutKind != nil
        guard isFirst != own.isFirst || isLast != own.isLast else { return }
        text.addAttribute(.look, value: own.with { ($0.isFirst, $0.isLast) = (isFirst, isLast) }, range: line)
    }

    private func line(_ place: Int, in text: NSTextStorage) -> NSRange {
        (text.string as NSString).paragraphRange(for: NSRange(location: min(max(0, place), text.length), length: 0))
    }

    /// `place` 所在的那一片从哪里到哪里。
    private func whole(_ block: LineLook.Block, around place: Int, in text: NSTextStorage) -> NSRange {
        let words = text.string as NSString
        var range = words.paragraphRange(for: NSRange(location: place, length: 0))
        while range.location > 0, look(at: range.location - 1, in: text)?.block == block {
            range = NSUnionRange(range, words.paragraphRange(for: NSRange(location: range.location - 1, length: 0)))
        }
        while NSMaxRange(range) < text.length, look(at: NSMaxRange(range), in: text)?.block == block {
            range = NSUnionRange(range, words.paragraphRange(for: NSRange(location: NSMaxRange(range), length: 0)))
        }
        return range
    }

    // MARK: 表格

    private struct Row {
        var line: NSRange
        var look: LineLook
        var widths: [CGFloat]
    }

    private func align(_ table: NSRange, in text: NSTextStorage, caret: NSRange) {
        var rows: [Row] = [], at = table.location
        while at < NSMaxRange(table) {
            let line = line(at, in: text)
            at = NSMaxRange(line)
            guard let look = look(at: line.location, in: text), !look.cells.isEmpty else { continue }
            rows.append(Row(line: line, look: look, widths: look.cells.map { $0.words.length == 0 ? 0 : ceil($0.words.size().width) }))
        }
        let count = rows.map(\.widths.count).max() ?? 0
        guard count > 0 else { return }
        let gap = page.size * 1.4, pad = page.tablePad
        var columns = (0..<count).map { column in rows.map { column < $0.widths.count ? $0.widths[column] : 0 }.max() ?? 0 }
        let room = page.width - (rows.first?.look.indent ?? 0) - gap * CGFloat(count - 1) - 2 * pad - 2
        let isWrapped = columns.reduce(0, +) > room
        columns = isWrapped ? squeeze(columns, into: room) : spread(columns, into: room)

        for row in rows {
            var left = pad, cells = row.look.cells
            for index in cells.indices {
                (cells[index].left, cells[index].width) = (left, columns[index])
                left += columns[index] + gap
            }
            if !isWrapped {
                push(row.look.isWrapped ? restored(row, in: text) : row, cells, in: text)
            } else if holds(row.line, caret.location, text) || holds(row.line, NSMaxRange(caret), text) {
                expose(row, cells, in: text)
            } else {
                wrap(row, cells, in: text)
            }
        }
    }

    /// 先前折着行、露着原文的，照原本的样子重涂。
    private func restored(_ row: Row, in text: NSTextStorage) -> Row {
        guard let plain = row.look.plain else { return row }
        lay(plain.shifted(by: row.line.location), into: text)
        guard let look = look(at: row.line.location, in: text) else { return row }
        return Row(line: row.line, look: look.with { ($0.isFirst, $0.isLast) = (row.look.isFirst, row.look.isLast) }, widths: row.widths)
    }

    /// 每一格还是原来的字，靠格子前面那个收起来的竖线把它推到该在的地方。
    private func push(_ row: Row, _ cells: [LineLook.Cell], in text: NSTextStorage) {
        var end: CGFloat = 0
        for (cell, width) in zip(cells, row.widths) {
            let slack = max(0, cell.width - width)
            let start = cell.left + (cell.align == .end ? slack : cell.align == .center ? slack / 2 : 0)
            let sign = row.line.location + cell.start - 1
            if sign >= row.line.location { text.addAttribute(.kern, value: start - end, range: NSRange(location: sign, length: 1)) }
            end = start + width
        }
        set(row.look.with { $0.cells = cells }, on: row, in: text)
    }

    /// 栏里放不下，每一格自己折行。原文收起来，字由 `LineFragment` 照着画。
    private func wrap(_ row: Row, _ cells: [LineLook.Cell], in text: NSTextStorage) {
        let heights = cells.map { TableCell.height($0, line: page.lineHeight * 0.88) }
        let height = max(page.lineHeight, heights.max() ?? 0) + (page.size * 0.7).rounded()
        text.setAttributes(Self.folded.merging([.look: row.look]) { $1 }, range: row.line)
        reshape(row, height: 1, in: text)
        set(row.look.with { ($0.cells, $0.isWrapped, $0.isFolded, $0.above, $0.baseline) = (cells, true, true, height, 1) }, on: row, in: text)
    }

    /// 光标在这一行：露出原文。
    private func expose(_ row: Row, _ cells: [LineLook.Cell], in text: NSTextStorage) {
        let plain: Attributes = [.font: page.mono(page.codeSize), .foregroundColor: page.skin.platformColor(.syn), .kern: 0, .look: row.look]
        text.setAttributes(plain, range: row.line)
        for cell in cells where cell.end > cell.start {
            let range = NSRange(location: row.line.location + cell.start, length: cell.end - cell.start)
            text.addAttribute(.foregroundColor, value: page.skin.platformColor(.ink), range: range)
        }
        let height = (page.codeSize * 1.7).rounded()
        reshape(row, height: height, in: text)
        set(row.look.with {
            ($0.cells, $0.isWrapped, $0.isFolded, $0.above) = (cells, true, false, 6)
            $0.baseline = (height / 2 + PageStyle.middle(page.codeSize)).rounded()
        }, on: row, in: text)
    }

    private func reshape(_ row: Row, height: CGFloat, in text: NSTextStorage) {
        let shape = NSMutableParagraphStyle()
        (shape.minimumLineHeight, shape.maximumLineHeight) = (height, height)
        (shape.firstLineHeadIndent, shape.headIndent) = (row.look.indent, row.look.indent)
        text.addAttribute(.paragraphStyle, value: shape, range: row.line)
    }

    private func set(_ look: LineLook, on row: Row, in text: NSTextStorage) {
        if !look.isSame(as: row.look) { text.addAttribute(.look, value: look, range: row.line) }
    }

    /// 光标在不在这一行。篇末没有换行的那一行，停在最后也算。
    private func holds(_ line: NSRange, _ place: Int, _ text: NSTextStorage) -> Bool {
        NSLocationInRange(place, line)
            || place == NSMaxRange(line) && place == text.length && (text.string as NSString).character(at: place - 1) != 10
    }

    /// 地方有多的，匀给每一栏，表格和正文一样宽。
    private func spread(_ columns: [CGFloat], into room: CGFloat) -> [CGFloat] {
        let extra = (room - columns.reduce(0, +)) / CGFloat(columns.count)
        return columns.map { $0 + extra }
    }

    /// 窄的几栏不动，宽的几栏平分剩下的。
    private func squeeze(_ columns: [CGFloat], into room: CGFloat) -> [CGFloat] {
        var fixed: Set<Int> = [], rest = room
        while fixed.count < columns.count {
            let share = rest / CGFloat(columns.count - fixed.count)
            guard let narrow = columns.indices.first(where: { !fixed.contains($0) && columns[$0] <= share }) else { break }
            fixed.insert(narrow)
            rest -= columns[narrow]
        }
        let share = max(page.size * 2, rest / CGFloat(max(1, columns.count - fixed.count)))
        return columns.indices.map { fixed.contains($0) ? columns[$0] : share }
    }
}

extension PaintKind {
    var calloutKind: String? {
        if case let .callout(kind) = self { kind } else { nil }
    }
}

extension LineLook.Block {
    var calloutKind: String? {
        if case let .callout(kind) = self { kind } else { nil }
    }
}
