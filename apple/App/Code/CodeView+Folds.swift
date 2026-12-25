import MarkioText
import SwiftUI

/// 折起来的几节、有书签的几行。都记着是第几个字，前面改了就跟着挪。
struct Folds {
    /// 能折的一节：标题那一行从哪里开始，藏起来的最后一行从哪里开始。
    struct Section: Equatable, Sendable {
        var start: Int, last: Int

        static func all(in units: [UInt16], lines: LineIndex, language: String?) throws -> [Section] {
            try Folding.all(in: units, lines: lines, language: language).map { Section(start: lines.start(of: $0.line), last: lines.start(of: $0.hidden.upperBound)) }
        }
    }

    /// 这一篇里能折的，后台数好了送来。
    var all: [Section] = []
    /// 折着的，从标题那一行的末尾到最后一行的末尾。大的里面可以还有小的。
    private(set) var shut: [Range<Int>] = []
    /// 看不见的几段，互不重叠。
    private(set) var veils: [Range<Int>] = []
    /// 有书签的行，各从哪里开始。
    var flags: [Int] = []

    /// 这个位置藏着没有。标题行的末尾还看得见。
    func veil(at place: Int) -> Range<Int>? {
        let at = veils.cut(from: { $0.upperBound >= place })
        return at < veils.count && veils[at].lowerBound < place ? veils[at] : nil
    }

    /// 这几个字里有没有藏着的。
    func touches(_ range: Range<Int>) -> Bool {
        let at = veils.cut(from: { $0.upperBound > range.lowerBound })
        return at < veils.count && veils[at].lowerBound < range.upperBound
    }

    mutating func set(_ next: [Range<Int>]) {
        shut = next.sorted { ($0.lowerBound, -$0.upperBound) < ($1.lowerBound, -$1.upperBound) }
        veils = shut.reduce(into: []) { if $1.lowerBound >= $0.last?.upperBound ?? -1 { $0.append($1) } }
    }

    /// 改了几处。改到藏着的字上，那一段就打开。`lineEnd` 是原来那一行到哪里为止。
    mutating func move(_ moves: Moves, lineEnd: (Int) -> Int) {
        guard !(all.isEmpty && shut.isEmpty && flags.isEmpty) else { return }
        flags = flags.compactMap { place in moves.covers(place..<lineEnd(place)) ? nil : moves.line(place) }
        all = all.compactMap { one in
            guard let start = moves.line(one.start), let last = moves.line(one.last), start < last else { return nil }
            return Section(start: start, last: last)
        }
        if !shut.isEmpty { set(shut.compactMap(moves.veil)) }
    }
}

extension CodeView {
    private var layout: NSLayoutManager { own.layoutManagers[0] }

    /// 这一行从哪里到哪里，不算换行。
    private func content(of line: Int) -> Range<Int> {
        let range = lines.range(of: line)
        var end = range.upperBound
        while end > range.lowerBound, [10, 13].contains(raw.character(at: end - 1)) { end -= 1 }
        return range.lowerBound..<end
    }

    private func span(_ fold: Folds.Section) -> Range<Int>? {
        let lines = lines
        guard fold.last <= lines.length else { return nil }
        let (from, to) = (content(of: lines.line(at: fold.start)).upperBound, content(of: lines.line(at: fold.last)).upperBound)
        return from < to ? from..<to : nil
    }

    /// 从这里开始的一行管着的那一段。
    private func fold(from start: Int) -> Folds.Section? {
        let at = folds.all.cut(from: { $0.start >= start })
        return at < folds.all.count && folds.all[at].start == start ? folds.all[at] : nil
    }

    func fold(on line: Int) -> Folds.Section? { fold(from: lines.start(of: line)) }

    func isShut(_ line: Int) -> Bool {
        let end = content(of: line).upperBound
        return folds.shut.contains { $0.lowerBound == end }
    }

    func toggleFold(_ line: Int) {
        guard let fold = fold(on: line), let range = span(fold) else { return }
        veil(isShut(line) ? folds.shut.filter { $0.lowerBound != range.lowerBound } : folds.shut + [range])
    }

    /// 光标在的这一节，折上或者打开。
    func toggleFold() {
        let start = lines.start(of: lineNumber(at: selection.location))
        guard let fold = folds.all.last(where: { $0.start <= start && $0.last >= start }) else { return }
        toggleFold(lines.line(at: fold.start))
    }

    func foldAll(_ isShut: Bool) { veil(isShut ? folds.all.compactMap(span) : []) }

    /// 数好了新的。原来折着的，标题那一行还管着东西就照旧。
    func know(_ all: [Folds.Section]) {
        folds.all = all
        let next = folds.shut.compactMap { range in fold(on: lineNumber(at: range.lowerBound)).flatMap(span) }
        next == folds.shut ? gutter?.redraw() : veil(next)
    }

    /// 从第几个字开始的几节折着，重开的时候照着折。
    var shutPlaces: [Int] {
        get { folds.shut.map { lines.start(of: lineNumber(at: $0.lowerBound)) } }
        set {
            veil(newValue.compactMap { fold(from: $0).flatMap(span) })
        }
    }

    /// 藏起来的变了，这几段重新排。
    private func veil(_ next: [Range<Int>]) {
        let last = folds.veils
        folds.set(next)
        guard folds.veils != last else { return }
        renew(Array(Set(last).symmetricDifference(folds.veils)))
        // 光标在藏起来的里面，就到标题那一行的末尾。
        if let range = folds.veil(at: selection.location) { hold(Carets([range.lowerBound..<range.lowerBound])) }
        resized()
    }

    /// 这几段重新排：藏起来的露出来，或者反过来。
    private func renew(_ ranges: [Range<Int>]) {
        #if os(macOS)
        syncLayoutDelegate()
        #endif
        for range in ranges {
            let range = NSRange(range.clamped(to: 0..<own.length))
            layout.invalidateGlyphs(forCharacterRange: range, changeInLength: 0, actualCharacterRange: nil)
            layout.invalidateLayout(forCharacterRange: raw.paragraphRange(for: range), actualCharacterRange: nil)
        }
    }

    /// 字改了，折着的和书签跟着挪。改到折着的里面去的，就打开。`change` 是真的去改。
    func moving(_ moves: Moves, lineEnd: (Int) -> Int, _ change: () -> Void = {}) {
        let last = folds.shut.count
        folds.move(moves, lineEnd: lineEnd)
        change()
        guard folds.shut.count != last else { return }
        renew([0..<own.length])
        resized()
    }

    private func resized() {
        #if os(macOS)
        sizeToFit()
        #else
        unrest()
        setNeedsLayout()
        #endif
        inked = 0..<0
        scrolled()
        redraw()
    }

    /// 找到的、要去的地方藏着，先打开。
    func unfold(_ range: Range<Int>) {
        guard !folds.shut.isEmpty, folds.touches(range.lowerBound..<max(range.upperBound, range.lowerBound + 1)) || folds.veil(at: range.lowerBound) != nil else { return }
        veil(folds.shut.filter { range.upperBound <= $0.lowerBound || range.lowerBound > $0.upperBound })
    }

    /// 光标要去的地方藏着。往右走的跳过去，点在行尾的停在标题后面。
    func pastVeil(_ next: NSRange, from last: Int) -> NSRange {
        guard next.length == 0, let range = folds.veil(at: next.location) else { return next }
        return NSRange(location: last == range.lowerBound ? min(range.upperBound + 1, own.length) : range.lowerBound, length: 0)
    }

    /// 排字的时候来问：藏着的不要排出来。
    func hide(_ glyphs: UnsafePointer<CGGlyph>, _ kinds: UnsafePointer<NSLayoutManager.GlyphProperty>, _ places: UnsafePointer<Int>, _ font: PlatformFont, _ range: NSRange) -> Int {
        guard !folds.veils.isEmpty, range.length > 0, folds.touches(known(places[0])..<known(places[range.length - 1]) + 1) else { return 0 }
        var out = Array(UnsafeBufferPointer(start: kinds, count: range.length))
        for index in 0..<range.length {
            let place = known(places[index])
            if folds.touches(place..<place + 1) { out[index] = .null }
        }
        layout.setGlyphs(glyphs, properties: out, characterIndexes: places, font: font, forGlyphRange: range)
        return range.length
    }

    // MARK: 书签

    func toggleFlag(_ line: Int? = nil) {
        let start = lines.start(of: line ?? lineNumber(at: selection.location))
        if let at = folds.flags.firstIndex(of: start) { folds.flags.remove(at: at) } else {
            folds.flags.append(start)
            folds.flags.sort()
        }
        gutter?.redraw()
    }

    func goFlag(back: Bool) {
        let here = lines.start(of: lineNumber(at: selection.location)), flags = folds.flags
        guard let next = back ? flags.last(where: { $0 < here }) ?? flags.last : flags.first(where: { $0 > here }) ?? flags.first else { return }
        hold(Carets([next..<next]))
        show(NSRange(location: next, length: 0), atTop: false)
    }

    /// 带书签的几行删掉，或者只留下它们。
    func dropFlagged(keeping: Bool) {
        let lines = lines, flagged = Set(folds.flags.map(lines.line(at:)))
        guard !flagged.isEmpty else { return }
        let edits = (0..<lines.count).reversed().filter { flagged.contains($0) != keeping }.map { TextEdit(range: lines.range(of: $0), text: "") }.filter { !$0.range.isEmpty }
        editor.change(TextChange(edits: edits))
        if !keeping { folds.flags = [] }
        gutter?.redraw()
    }

    // MARK: 画

    /// 折着的标题后面画一个小牌子，点它就打开。
    func pill(for range: Range<Int>) -> CGRect? {
        guard let box = caretBox(at: shown(range.lowerBound)) else { return nil }
        let height = (style.font.pointSize * 1.1).rounded()
        return CGRect(x: box.minX + style.cell, y: box.midY - height / 2, width: style.cell * 3, height: height)
    }

    func drawPills(_ origin: CGPoint) {
        guard !folds.veils.isEmpty, let seen = seenRange else { return }
        for range in folds.veils where range.upperBound >= seen.lowerBound && range.lowerBound <= seen.upperBound {
            guard let box = pill(for: range)?.offsetBy(dx: origin.x, dy: origin.y) else { continue }
            style.skin.platformColor(.wash).setFill()
            PlatformBezier(rounded: box, 4).fill()
            style.skin.platformColor(.washInk).setFill()
            for step in -1...1 { PlatformBezier(ovalIn: CGRect(x: box.midX + CGFloat(step) * 5 - 1.25, y: box.midY - 1.25, width: 2.5, height: 2.5)).fill() }
        }
    }

    /// 缩进线。一格是四个空格，附近有只缩两个的就按两个。
    func drawGuides(_ origin: CGPoint) {
        guard !lines.isEmptyText else { return }
        var deep: [(box: CGRect, columns: Int)] = [], last = 0
        for (line, box) in seenLines {
            let range = content(of: line)
            var (at, columns) = (shown(range.lowerBound), 0)
            let end = min(shown(range.upperBound), raw.length)
            while at < end, columns < 200 {
                let unit = raw.character(at: at)
                if unit == 32 { columns += 1 } else if unit == 9 { columns += CodeStyle.tab - columns % CodeStyle.tab } else { break }
                at += 1
            }
            // 空行接着上一行画，线才不断。
            if at >= end { columns = last }
            last = columns
            if columns > 0 { deep.append((lineBox(at: shown(range.lowerBound)) ?? box, columns)) }
        }
        let step = deep.contains { $0.columns % 4 == 2 } ? 2 : 4
        style.skin.platformColor(.line).setFill()
        for (box, columns) in deep {
            for column in stride(from: 0, to: columns, by: step) {
                PlatformBezier(rect: CGRect(x: (origin.x + CGFloat(column) * style.cell).rounded(), y: box.minY + origin.y, width: 1, height: box.height)).fill()
            }
        }
    }

    /// 空格画成小点，制表符画成短箭头。
    func drawBlanks(_ origin: CGPoint) {
        guard style.showsBlanks, let seen = seenRange else { return }
        style.skin.platformColor(.ink3).withAlphaComponent(0.7).setFill()
        for place in seen where [32, 9, 0x3000].contains(raw.character(at: place)) && folds.veil(at: place) == nil {
            guard let box = caretBox(at: place) else { continue }
            let (x, y, wide) = (box.minX + origin.x, box.midY + origin.y, caretBox(at: place + 1).map { $0.minY == box.minY ? $0.minX - box.minX : style.cell } ?? style.cell)
            switch raw.character(at: place) {
            case 9:
                let path = PlatformBezier(), right = x + max(6, wide - 2)
                path.move(to: CGPoint(x: x + 2, y: y))
                path.addLine(to: CGPoint(x: right, y: y))
                path.move(to: CGPoint(x: right - 3, y: y - 2.5))
                path.addLine(to: CGPoint(x: right, y: y))
                path.addLine(to: CGPoint(x: right - 3, y: y + 2.5))
                style.skin.platformColor(.ink3).withAlphaComponent(0.7).setStroke()
                path.stroke()
            case 32: PlatformBezier(ovalIn: CGRect(x: x + wide / 2 - 1, y: y - 1, width: 2, height: 2)).fill()
            default: PlatformBezier(rounded: CGRect(x: x + 2, y: y - 3, width: max(4, wide - 4), height: 6), 1).stroke()
            }
        }
    }
}

extension LineIndex {
    var isEmptyText: Bool { length == 0 }
}

extension PlatformBezier {
    convenience init(rounded box: CGRect, _ radius: CGFloat) {
        #if os(macOS)
        self.init(roundedRect: box, xRadius: radius, yRadius: radius)
        #else
        self.init(roundedRect: box, cornerRadius: radius)
        #endif
    }

    #if os(macOS)
    func addLine(to point: CGPoint) { line(to: point) }
    #endif
}

#if os(macOS)
/// 滚动条旁边细细的一条，标出命中的在全篇哪里。
final class HitStrip: NSView {
    private var rows: [CGFloat] = []
    private var color = NSColor.clear

    override var isFlipped: Bool { true }
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
    override func isAccessibilityElement() -> Bool { false }

    /// `shares` 是各在全篇的几分之几。
    func lay(_ shares: [CGFloat], _ color: NSColor) {
        // 挨得很近的画在一起，几万处也只有几百条。
        var out: [CGFloat] = []
        for share in shares { if out.last.map({ share - $0 > 0.002 }) ?? true { out.append(share) } }
        (rows, self.color) = (out, color)
        needsDisplay = true
    }

    override func draw(_ dirty: NSRect) {
        color.setFill()
        for row in rows { CGRect(x: 0, y: (row * (bounds.height - 3)).rounded(), width: bounds.width, height: 3).fill() }
    }
}
#endif
