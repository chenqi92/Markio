import MarkioText
import SwiftUI

/// 源码那一面：原文是什么就是什么，一行一行照样排。这里是两个平台一样的，各自的在旁边两个文件里。
///
/// 用老的那套 TextKit：只排看得见的，几十 MB 也一翻就开。新的那套不折行时，打一个字要等半秒。
extension CodeView: CodeSurface {
    /// 老的那套存字的地方本来就是它，随便取哪一段都快。
    var raw: NSString { own.mutableString }
    private var layout: NSLayoutManager { own.layoutManagers[0] }
    private var room: NSTextContainer { layout.textContainers[0] }

    /// 每一行从哪里开始。照编辑器手里的那一份，输入法还没定下来的字不在里面。
    var lines: LineIndex { isEmptied ? LineIndex([]) : editor.draft.lines }

    func shown(_ place: Int) -> Int { pending.shown(place) }
    func known(_ place: Int) -> Int { pending.known(place) }

    func lineNumber(at place: Int) -> Int { lines.line(at: known(place)) }

    /// 看得见的是哪几个字。
    var seenRange: Range<Int>? {
        own.length > 0 && sight.height > 0 ? Range(layout.characterRange(forGlyphRange: layout.glyphRange(forBoundingRect: sight, in: room), actualGlyphRange: nil)) : nil
    }

    func begin(_ editor: Editor) {
        self.editor = editor
        #if os(macOS)
        syncLayoutDelegate()
        #else
        layout.delegate = self
        #endif
        own.delegate = self
        room.lineFragmentPadding = 0
        restyle(CodeStyle(skin: editor.page.skin, scale: editor.zoom, isWrapped: true))
        load()
    }

    /// 界面的每一层都会造一个，真的上了屏的那个才算数。
    func load() {
        rewrite { $0.setAttributedString(NSAttributedString(string: editor.draft.text, attributes: style.plain)) }
        pick(NSRange(location: 0, length: 0))
        (pending, inked) = (nil, 0..<0)
        editor.code = self
    }

    func dress() {
        rewrite { $0.setAttributes(style.plain, range: NSRange(location: 0, length: $0.length)) }
        ink(anew: true)
        gutter?.redraw()
    }

    // MARK: 改

    func rewrite(_ change: (NSTextStorage) -> Void) {
        isOwn = true
        own.beginEditing()
        change(own)
        own.endEditing()
        isOwn = false
    }

    func retire() {
        isRetired = true
        if window == nil { empty() }
    }

    /// 离开窗口了，整篇的字放掉。行号、折着的、标着的都照着字算，一起归零，不然再画一次就越界。
    func empty() {
        guard isRetired, !isEmptied else { return }
        isEmptied = true
        (folds, pending, inked) = (Folds(), nil, 0..<0)
        marks.clearFlash()
        marks.set([], now: nil, skin: style.skin)
        #if os(macOS)
        held = nil
        strip?.lay([], .clear)
        for area in trackingAreas { removeTrackingArea(area) }
        NotificationCenter.default.removeObserver(self)
        #endif
        own.delegate = nil
        layout.delegate = nil
        delegate = nil
        rewrite { $0.setAttributedString(NSAttributedString()) }
    }

    /// 另一面改了，或者编辑器要改。`now` 空着，光标就跟着原来的字走。
    func take(_ edits: [TextEdit], carets now: [Range<Int>], _ moves: Moves) {
        let last = carets, next = now.isEmpty ? following(moves, last) : Carets(now)
        if !edits.isEmpty {
            moving(moves, lineEnd: { NSMaxRange(raw.lineRange(for: NSRange(location: $0, length: 0))) }) {
                tell {
                    rewrite { words in
                        for edit in edits { words.replaceCharacters(in: NSRange(edit.range), with: NSAttributedString(string: edit.text, attributes: style.plain)) }
                    }
                }
            }
        }
        if next != last || Range(selection) != next.all[next.main].range { hold(next) }
        if let first = edits.map(\.range.lowerBound).min() { changed(from: first) }
    }

    /// 输入法还没定下来的先不报。
    func settle() {
        guard let change = pending, !isComposing else { return }
        pending = nil
        let text = raw.substring(with: NSRange(change.new))
        let moves = Moves([TextEdit(range: change.old, text: text)])
        moving(moves, lineEnd: { [lines] in lines.range(of: lines.line(at: $0)).upperBound })
        editor.wrote(change.old, text)
        #if os(macOS)
        // 系统只改了一处，别的光标跟着字挪。
        if let held { self.held = following(moves, held) }
        #endif
    }

    private func following(_ moves: Moves, _ carets: Carets) -> Carets {
        Carets(carets.all.map { caret in
            let range = moves.range(caret.range)
            return caret.head < caret.anchor ? .init(anchor: range.upperBound, head: range.lowerBound) : .init(anchor: range.lowerBound, head: range.upperBound)
        }, main: carets.main)
    }

    func wrote() {
        settle()
        changed(from: selection.location)
        editor.align()
    }

    func heard(_ actions: PlatformEdits, _ range: NSRange, _ delta: Int) {
        if !isOwn, actions.contains(.editedCharacters) { pending.hear(range, delta) }
    }

    /// 从这里往后的颜色都不作数了。
    private func changed(from place: Int) {
        inked = min(inked.lowerBound, place)..<min(inked.upperBound, place)
        ink()
        gutter?.redraw()
        redraw()
    }

    // MARK: 上色

    /// 只管看得见的，上下各多半屏。
    func ink(anew: Bool = false) {
        guard own.length > 0, sight.height > 0, !isComposing else { return }
        if anew { inked = 0..<0 }
        let probeAt = min(selection.location, own.length - 1)
        let isLongLine = own.length > 8_000 && raw.lineRange(for: NSRange(location: max(0, probeAt), length: 0)).length > 8_000
        let lookRect = isLongLine ? sight : sight.insetBy(dx: 0, dy: -sight.height / 2)
        let glyphs = layout.glyphRange(forBoundingRect: lookRect, in: room), seen = layout.characterRange(forGlyphRange: glyphs, actualGlyphRange: nil)
        // 平常照整行上，一行十万个字的只管看得见的这一截。
        let line = raw.lineRange(for: seen)
        let pad = line.length > 8_000 ? 128 : 2_000
        let from = max(line.location, seen.location - pad)
        let range = NSRange(location: from, length: min(NSMaxRange(line), NSMaxRange(seen) + pad) - from)
        guard range.length > 0, range.location < inked.lowerBound || NSMaxRange(range) > inked.upperBound else { return }
        let inks = editor.inks(in: Range(range)!, of: raw).map { (NSIntersectionRange($0, range), $1) }.filter { $0.0.length > 0 }
        paint(inks, in: range)
        inked = Range(range)!
    }

    // MARK: 一行一行

    /// 正文里的这一整行，折成几行也算在里面。从正文顶上量起。
    func lineBox(at place: Int) -> CGRect? {
        if place >= raw.length, layout.extraLineFragmentTextContainer != nil { return layout.extraLineFragmentRect }
        guard raw.length > 0 else { return CGRect(x: 0, y: 0, width: 0, height: style.lineHeight) }
        let glyphs = layout.glyphRange(forCharacterRange: raw.lineRange(for: NSRange(location: min(place, raw.length - 1), length: 0)), actualCharacterRange: nil)
        let first = layout.lineFragmentRect(forGlyphAt: glyphs.location, effectiveRange: nil)
        return first.union(layout.lineFragmentRect(forGlyphAt: max(glyphs.location, NSMaxRange(glyphs) - 1), effectiveRange: nil))
    }

    /// 看得见的几行：第几行，画在多高的地方。
    var seenLines: [(line: Int, box: CGRect)] {
        var out: [(line: Int, box: CGRect)] = []
        if raw.length > 0 {
            let glyphs = layout.glyphRange(forBoundingRect: sight, in: room), range = layout.characterRange(forGlyphRange: glyphs, actualGlyphRange: nil)
            let lines = lines, last = lines.line(at: known(max(range.location, NSMaxRange(range) - 1)))
            var next = lines.line(at: known(range.location))
            while next <= last {
                let line = next, start = shown(lines.start(of: line))
                next += 1
                // 折起来的整段跳过。
                if let veil = folds.veil(at: lines.start(of: line)) {
                    next = lines.line(at: veil.upperBound) + 1
                    continue
                }
                if start < raw.length { out.append((line, layout.lineFragmentRect(forGlyphAt: layout.glyphIndexForCharacter(at: start), effectiveRange: nil))) }
            }
        }
        if layout.extraLineFragmentTextContainer != nil { out.append((lines.count - 1, layout.extraLineFragmentRect)) }
        return out
    }

    /// 光标在的这一行底色深一点。
    func washLine(_ origin: CGPoint, _ width: CGFloat) {
        guard isFirst, held == nil, selection.length == 0 else { return }
        let box: CGRect?
        if raw.length > 4_000 {
            let place = min(selection.location, raw.length - 1)
            let line = raw.lineRange(for: NSRange(location: place, length: 0))
            if line.length > 4_000 {
                let visible = sight
                let seenGlyphs = layout.glyphRange(forBoundingRect: visible, in: room)
                let seenChars = layout.characterRange(forGlyphRange: seenGlyphs, actualGlyphRange: nil)
                let overlap = NSIntersectionRange(line, seenChars)
                if overlap.length == 0 {
                    box = nil
                } else {
                    let topY: CGFloat = if line.location < seenChars.location {
                        visible.minY
                    } else {
                        layout.lineFragmentRect(forGlyphAt: layout.glyphIndexForCharacter(at: line.location), effectiveRange: nil).minY
                    }
                    let bottomY: CGFloat = if NSMaxRange(line) > NSMaxRange(seenChars) {
                        visible.maxY
                    } else {
                        layout.lineFragmentRect(forGlyphAt: layout.glyphIndexForCharacter(at: max(line.location, NSMaxRange(line) - 1)), effectiveRange: nil).maxY
                    }
                    box = bottomY > topY ? CGRect(x: 0, y: topY, width: width, height: bottomY - topY) : nil
                }
            } else {
                box = lineBox(at: selection.location)
            }
        } else {
            box = lineBox(at: selection.location)
        }
        guard let box else { return }
        style.skin.platformColor(.sunk).setFill()
        PlatformBezier(rect: CGRect(x: 0, y: box.minY + origin.y, width: width, height: box.height)).fill()
    }

    /// 汉字换了一种字体，行高和基线也不许跟着变。
    func level(_ rect: UnsafeMutablePointer<CGRect>, _ used: UnsafeMutablePointer<CGRect>, _ base: UnsafeMutablePointer<CGFloat>) -> Bool {
        rect.pointee.size.height = style.lineHeight
        used.pointee.size.height = style.lineHeight
        base.pointee = style.base
        return true
    }

    // MARK: 停在哪里

    var perch: Perch {
        let top = sight.minY
        guard top > 1, own.length > 0 else { return Perch() }
        // 对齐的时候会差半个点，正好露着的那一行不能算成上面一行。
        let at = layout.characterIndexForGlyph(at: layout.glyphIndex(for: CGPoint(x: 0, y: top + 1), in: room)), start = shown(lines.start(of: lineNumber(at: at)))
        guard let box = lineBox(at: start), box.height > 0 else { return Perch() }
        return Perch(place: start, part: min(max((top - box.minY) / box.height, 0), 1), isEnd: isAtEnd)
    }

    func sit(at perch: Perch) {
        if perch == Perch() { return scroll(toTop: -1_000_000) }
        if perch.isEnd {
            // 翻过去才排出来，全篇的高矮跟着变，要再翻一次才真的到底。
            for _ in 0..<4 {
                scroll(toTop: layout.usedRect(for: room).maxY)
                if seenRange == nil || isAtEnd { return }
            }
            return
        }
        let start = lines.start(of: lineNumber(at: min(perch.place, own.length)))
        // 问一次最上面是哪一行，又会排出几行来，把刚对好的挤开。问到是它为止。
        for _ in 0..<4 {
            reach { lineBox(at: shown(start)).map { $0.minY + $0.height * perch.part } }
            if self.perch.place == shown(start) { return }
        }
    }

    /// 翻到 `goal` 说的高度，每次现问。没排过的高矮是估的，翻过去排好了再对，对准了才停。
    private func reach(_ goal: () -> CGFloat?) {
        for _ in 0..<8 {
            guard let goal = goal() else { return }
            let last = sight.minY
            if abs(goal - last) < 1 { return }
            scroll(toTop: goal)
            _ = seenRange
            if abs(sight.minY - last) < 1 { return }
        }
    }

    func show(_ range: NSRange, atTop: Bool) {
        unfold(Range(range)!)
        if atTop { return sit(at: Perch(place: range.location)) }
        // 看的是光标在的那一截，不是整行：一行十万个字折下来有几十屏。
        reach {
            guard let box = caretBox(at: range.location) else { return nil }
            return box.minY >= sight.minY && box.maxY <= sight.maxY ? nil : box.minY - sight.height / 4
        }
        #if os(macOS)
        // 不折行的，左右也要翻到。
        if !style.isWrapped { scrollRangeToVisible(NSRange(location: range.location, length: min(range.length, 80))) }
        #endif
    }

    func jump(_ range: NSRange, atTop: Bool) -> Task<Void, Never>? {
        let startTop = sight.minY
        let viewHeight = max(1, sight.height)
        show(range, atTop: atTop)
        let goalTop = sight.minY
        let delta = goalTop - startTop
        guard Motion.allowsScrollAnimation, abs(delta) >= 2 else { return nil }
        let maxGlide = viewHeight * 0.6
        let glideStart = abs(delta) > maxGlide ? (goalTop - (delta > 0 ? maxGlide : -maxGlide)) : startTop
        scroll(toTop: glideStart)
        return Task { @MainActor [weak self] in
            await Motion.animateScalar(from: glideStart, to: goalTop, duration: Motion.jump) { [weak self] y in
                self?.scroll(toTop: y)
            }
        }
    }

    // MARK: 标出找到的

    func mark(_ ranges: [Range<Int>], now: Int?) {
        marks.set(ranges, now: now, skin: style.skin)
        layMarks()
        #if os(macOS)
        let lines = lines, count = CGFloat(max(1, lines.count - 1))
        strip?.lay(ranges.map { CGFloat(lines.line(at: min($0.lowerBound, lines.length))) / count }, style.skin.platformColor(.accent))
        #endif
    }

    func layMarks() {
        guard own.length > 0 else { return }
        let sight = sight, seen = layout.characterRange(forGlyphRange: layout.glyphRange(forBoundingRect: sight, in: room), actualGlyphRange: nil)
        marks.lay(over: sight.offsetBy(dx: 0, dy: origin.y), seen: Range(seen)!, boxes)
    }

    /// 这几个字占着哪几块。
    private func boxes(_ range: Range<Int>) -> [CGRect] {
        let glyphs = layout.glyphRange(forCharacterRange: NSRange(range), actualCharacterRange: nil), origin = origin
        var out: [CGRect] = []
        layout.enumerateEnclosingRects(forGlyphRange: glyphs, withinSelectedGlyphRange: NSRange(location: NSNotFound, length: 0), in: room) { box, _ in
            out.append(box.offsetBy(dx: origin.x, dy: origin.y))
        }
        return out
    }

    func flash(_ range: Range<Int>) {
        guard range.lowerBound <= own.length else { return }
        let clamped = min(max(0, range.lowerBound), own.length)
        let lineNS = raw.lineRange(for: NSRange(location: clamped, length: 0))
        let lineText = raw.substring(with: lineNS).trimmingCharacters(in: .whitespaces)
        let isHeadingOrTodo = lineText.hasPrefix("#") || lineText.hasPrefix("- [ ]") || lineText.hasPrefix("- [x]") || lineText.hasPrefix("- [X]") || lineText.hasPrefix("* [ ]") || lineText.hasPrefix("* [x]")
        if range.isEmpty || isHeadingOrTodo {
            var end = NSMaxRange(lineNS)
            while end > lineNS.location {
                let ch = raw.character(at: end - 1)
                if ch == 10 || ch == 13 { end -= 1 } else { break }
            }
            if end > lineNS.location {
                marks.flash(boxes(lineNS.location..<end), style.skin)
            }
            return
        }
        let end = min(range.upperBound, own.length)
        if clamped < end {
            marks.flash(boxes(clamped..<end), style.skin)
        }
    }

    func clearFlash() {
        marks.clearFlash()
    }

    func box(of range: Range<Int>) -> CGRect? {
        guard let head = caretBox(at: shown(range.lowerBound)), let tail = caretBox(at: shown(max(range.lowerBound, range.upperBound - 1))) else { return nil }
        #if os(macOS)
        let seen = enclosingScrollView?.contentView.bounds.minY ?? 0, side = enclosingScrollView?.frame.minX ?? 0
        #else
        let seen = contentOffset.y, side: CGFloat = 0
        #endif
        // 从正文那一栏的左边量起，从一行中间选起的也一样。
        return CGRect(x: origin.x + side, y: head.minY + origin.y - seen, width: max(head.maxX, tail.maxX), height: tail.maxY - head.minY)
    }

    func scrolled() {
        gutter?.redraw()
        layMarks()
        #if os(macOS)
        if held != nil { layCarets() }
        #endif
        ink()
        editor.scrolled(.code)
    }
}

/// 行号。
extension Gutter {
    /// 最少留三位数，多一位就宽一点。
    static func digits(_ view: CodeView) -> Int { max(3, String(view.lines.count).count) }

    static func room(_ view: CodeView) -> CGFloat { (CGFloat(digits(view)) * view.style.cell).rounded(.up) + 36 }

    /// `shift` 是正文顶上在这里的多高。
    func drawNumbers(_ view: CodeView, shift: CGFloat) {
        guard let style = view.style else { return }
        let skin = style.skin, now = view.lineNumber(at: view.selection.location), size = (style.font.pointSize * 0.86 * 2).rounded() / 2
        let font = Typeface.font(skin.fonts.mono, size: size, mono: true).withTabularDigits
        let flags = Set(view.folds.flags)
        for (line, box) in view.seenLines {
            let isFlagged = flags.contains(view.lines.start(of: line))
            if isFlagged {
                skin.platformColor(.wash).setFill()
                PlatformBezier(rounded: CGRect(x: 4, y: box.minY + shift + 2, width: bounds.width - Self.reach - 4, height: style.lineHeight - 4), 4).fill()
            }
            let text = NSAttributedString(string: String(line + 1), attributes: [.font: font, .foregroundColor: skin.platformColor(isFlagged ? .washInk : line == now ? .ink : .ink3)])
            text.draw(at: CGPoint(x: bounds.width - Self.reach - 4 - text.size().width, y: box.minY + shift + style.base - font.ascender))
            if view.fold(on: line) != nil { drawArrow(isShut: view.isShut(line), at: CGPoint(x: bounds.width - Self.reach / 2 - 1, y: box.minY + shift + style.lineHeight / 2), skin) }
        }
    }

    /// 小三角占多宽，点在这里是折叠，点在数字上是书签。
    static let reach: CGFloat = 18

    private func drawArrow(isShut: Bool, at middle: CGPoint, _ skin: Skin) {
        // 没折的只在鼠标过来时露面，不然一排箭头太吵。
        guard isShut || showsArrows else { return }
        let path = PlatformBezier(), size: CGFloat = 3
        path.move(to: isShut ? CGPoint(x: middle.x - size / 2, y: middle.y - size) : CGPoint(x: middle.x - size, y: middle.y - size / 2))
        path.addLine(to: isShut ? CGPoint(x: middle.x + size / 2, y: middle.y) : CGPoint(x: middle.x, y: middle.y + size / 2))
        path.addLine(to: isShut ? CGPoint(x: middle.x - size / 2, y: middle.y + size) : CGPoint(x: middle.x + size, y: middle.y - size / 2))
        path.lineWidth = 1.5
        skin.platformColor(.ink2).setStroke()
        path.stroke()
    }

    /// 点在行号这一栏的哪里。
    func tapped(_ view: CodeView, at point: CGPoint, shift: CGFloat) {
        guard let line = view.seenLines.last(where: { $0.box.minY + shift <= point.y })?.line else { return }
        if point.x > bounds.width - Self.reach { view.toggleFold(line) } else { view.toggleFlag(line) }
    }
}
