import MarkioText
import SwiftUI

/// 几个光标一起写。只有一个的时候用系统自己的，多出来的才自己画、自己管。
extension CodeView {
    var carets: Carets {
        let now = Carets([Range(selection)!])
        // 刚选中一个词的，接着选下一处的时候还记得要整个词。
        return held ?? alone.flatMap { $0.ranges == now.ranges ? $0 : nil } ?? now
    }

    /// 做一个动作，每个光标都跟着动。输入法还没定下来的时候不行，返回假。
    @discardableResult
    func act(_ action: CaretAction) -> Bool {
        settle()
        guard !isComposing else { return false }
        var now = carets
        editor.act(action, &now)
        hold(now)
        bring(now.all[now.main].head)
        return true
    }

    /// 光标在的那一行要看得见。
    private func bring(_ place: Int) { show(NSRange(location: place, length: 0), atTop: false) }

    /// 打的这一个字，要不要先问成对的规矩。
    static func isSpecial(_ text: String) -> Bool {
        guard text.utf16.count == 1, let unit = text.utf16.first else { return false }
        return unit > 32 && unit < 127 && !(48...57).contains(unit) && !(65...90).contains(unit) && !(97...122).contains(unit)
    }

    /// 这个位置的光标画在哪里，从正文左上角量起。
    func caretBox(at place: Int) -> CGRect? {
        let layout = own.layoutManagers[0], room = layout.textContainers[0], count = raw.length
        if place >= count, layout.extraLineFragmentTextContainer != nil || count == 0 {
            let box = lineBox(at: count) ?? .zero
            return CGRect(x: box.minX, y: box.minY, width: 0, height: box.height)
        }
        let glyph = layout.glyphIndexForCharacter(at: min(place, count - 1)), line = layout.lineFragmentRect(forGlyphAt: glyph, effectiveRange: nil)
        let x = place < count ? line.minX + layout.location(forGlyphAt: glyph).x : layout.boundingRect(forGlyphRange: NSRange(location: glyph, length: 1), in: room).maxX
        return CGRect(x: x, y: line.minY, width: 0, height: line.height)
    }
}

#if os(macOS)
extension CodeView {
    func hold(_ now: Carets) {
        let wasMany = held != nil
        (held, alone) = now.all.count > 1 ? (now, nil) : (nil, now)
        isHolding = true
        pick(NSRange(now.all[now.main].range))
        isHolding = false
        editor.noteCaret()
        if wasMany || held != nil { showCarets() }
    }

    /// 点了别处，或者系统自己挪了光标，就回到一个。
    func letGo() {
        guard held != nil, !isHolding, !hasMarkedText() else { return }
        held = nil
        showCarets()
    }

    /// 多出来的光标都由自己画，系统的那个先藏起来，好一起闪。
    func showCarets() {
        insertionPointColor = held == nil ? style.skin.platformColor(.accent) : .clear
        needsDisplay = true
        layCarets()
        bars.wake()
    }

    func layCarets() {
        guard let held, let seen = seenRange else { return bars.lay([], over: .zero, color: .clear) }
        let origin = textContainerOrigin, sight = sight.offsetBy(dx: 0, dy: origin.y)
        let boxes = held.all.compactMap { caret -> CGRect? in
            let place = shown(caret.head)
            guard place >= seen.lowerBound, place <= seen.upperBound, let box = caretBox(at: place) else { return nil }
            return CGRect(x: (box.minX + origin.x).rounded() - sight.minX, y: box.minY + origin.y - sight.minY, width: 2, height: box.height).insetBy(dx: 0, dy: 1)
        }
        bars.lay(boxes, over: sight, color: style.skin.platformColor(.accent))
    }

    /// 别的几段选区。最后那一段系统自己会画。
    func washPicked() {
        guard let held, let seen = seenRange, let layout = layoutManager, let room = textContainer else { return }
        let origin = textContainerOrigin
        style.skin.platformColor(.sel).setFill()
        for (index, caret) in held.all.enumerated() where index != held.main && !caret.range.isEmpty {
            let range = shown(caret.range.lowerBound)..<shown(caret.range.upperBound)
            guard range.upperBound >= seen.lowerBound, range.lowerBound <= seen.upperBound else { continue }
            let glyphs = layout.glyphRange(forCharacterRange: NSRange(range), actualCharacterRange: nil)
            layout.enumerateEnclosingRects(forGlyphRange: glyphs, withinSelectedGlyphRange: glyphs, in: room) { box, _ in
                box.offsetBy(dx: origin.x, dy: origin.y).fill()
            }
        }
    }

    // MARK: 打字

    override func insertText(_ string: Any, replacementRange: NSRange) {
        let text = (string as? NSAttributedString)?.string ?? string as? String ?? "", isPlain = replacementRange.location == NSNotFound
        if isPlain, held != nil, hasMarkedText() {
            // 输入法只在一处写。定下来了先收走，再给每个光标各写一份。
            isHolding = true
            super.insertText("", replacementRange: markedRange())
            isHolding = false
            act(.type(text))
        } else if !isPlain || hasMarkedText() || held == nil && !Self.isSpecial(text) || !act(.type(text)) {
            super.insertText(string, replacementRange: replacementRange)
        }
    }

    /// 打字、贴、拖、删、输入法，系统改字之前都来问这一句。
    override func shouldChangeText(inRanges ranges: [NSValue], replacementStrings strings: [String]?) -> Bool {
        editor?.admits(isComposing: hasMarkedText()) ?? true && super.shouldChangeText(inRanges: ranges, replacementStrings: strings)
    }

    /// 正在拼的字只在一处，别的光标留着等它定下来。
    override func setMarkedText(_ string: Any, selectedRange: NSRange, replacementRange: NSRange) {
        guard editor.admits(isComposing: hasMarkedText()) else { return }
        isHolding = held != nil
        super.setMarkedText(string, selectedRange: selectedRange, replacementRange: replacementRange)
        isHolding = false
        if held != nil { showCarets() }
    }

    override func insertNewline(_ sender: Any?) { if !act(.enter) { super.insertNewline(sender) } }
    override func insertTab(_ sender: Any?) { if !act(.tab) { super.insertTab(sender) } }
    override func insertBacktab(_ sender: Any?) { if !act(.backTab) { super.insertBacktab(sender) } }
    override func deleteBackward(_ sender: Any?) { if !act(.delete(.left)) { super.deleteBackward(sender) } }

    override func doCommand(by selector: Selector) {
        if held != nil, let action = Self.steps[selector], act(action) { return }
        if held == nil, !folds.veils.isEmpty, hop(selector) { return }
        if selector == #selector(cancelOperation(_:)), editor.choose(.cancel) { return }
        super.doCommand(by: selector)
    }

    /// 左右走到折起来的一段跟前，一步跨过去。系统在这里会走回行首。
    private func hop(_ selector: Selector) -> Bool {
        let select = selectedRange(), end = NSMaxRange(select), isPicking = selector.description.hasSuffix("AndModifySelection:")
        guard isPicking || select.length == 0, let action = Self.steps[selector] else { return false }
        switch action {
        case .move(.right), .select(.right):
            guard let veil = folds.veils.first(where: { $0.lowerBound == end }), veil.upperBound < own.length else { return false }
            setSelectedRange(isPicking ? NSRange(location: select.location, length: veil.upperBound + 1 - select.location) : NSRange(location: veil.upperBound + 1, length: 0))
        case .move(.left), .select(.left):
            guard let veil = folds.veils.first(where: { $0.upperBound == select.location - 1 }), select.length == 0 else { return false }
            setSelectedRange(isPicking ? NSRange(location: veil.lowerBound, length: end - veil.lowerBound) : NSRange(location: veil.lowerBound, length: 0))
        default: return false
        }
        return true
    }

    /// 几个光标的时候，这些键每个光标都做一遍。
    private static let steps: [Selector: CaretAction] = {
        var out: [Selector: CaretAction] = [
            #selector(cancelOperation(_:)): .single, #selector(NSResponder.selectAll(_:)): .everything,
            #selector(deleteForward(_:)): .delete(.right), #selector(deleteWordBackward(_:)): .delete(.wordLeft), #selector(deleteWordForward(_:)): .delete(.wordRight),
            #selector(deleteToBeginningOfLine(_:)): .delete(.lineStart), #selector(deleteToEndOfLine(_:)): .delete(.lineEnd), #selector(deleteToEndOfParagraph(_:)): .delete(.lineEnd),
        ]
        let moves: [(String, CaretStep)] = [
            ("moveLeft", .left), ("moveRight", .right), ("moveUp", .up), ("moveDown", .down), ("moveBackward", .left), ("moveForward", .right),
            ("moveWordLeft", .wordLeft), ("moveWordRight", .wordRight), ("moveWordBackward", .wordLeft), ("moveWordForward", .wordRight),
            ("moveToLeftEndOfLine", .lineStart), ("moveToRightEndOfLine", .lineEnd), ("moveToBeginningOfLine", .lineStart), ("moveToEndOfLine", .lineEnd),
            ("moveToBeginningOfParagraph", .lineStart), ("moveToEndOfParagraph", .lineEnd), ("moveToBeginningOfDocument", .top), ("moveToEndOfDocument", .bottom),
        ]
        for (name, step) in moves {
            out[Selector(name + ":")] = .move(step)
            out[Selector(name + "AndModifySelection:")] = .select(step)
        }
        return out
    }()

    override func copy(_ sender: Any?) {
        guard let held else { return super.copy(sender) }
        let words = held.words(in: editor.draft.units)
        guard !words.isEmpty else { return }
        Clip.board.clearContents()
        Clip.board.setString(words, forType: .string)
    }

    override func cut(_ sender: Any?) {
        guard held != nil else { return super.cut(sender) }
        copy(sender)
        if carets.ranges.contains(where: { !$0.isEmpty }) { act(.delete(.left)) }
    }

    override func paste(_ sender: Any?) {
        // 贴进来的照原样放，一个括号也不替人配成对。
        if isEditable, let text = Clip.board.string(forType: .string) { act(.paste(text)) }
    }

    // MARK: 用鼠标加

    /// 按住 option 点一下加一个，拖一片选一列。
    override func mouseDown(with event: NSEvent) {
        let point = convert(event.locationInWindow, from: nil), origin = textContainerOrigin
        if let veil = folds.veils.first(where: { pill(for: $0)?.offsetBy(dx: origin.x, dy: origin.y).contains(point) == true }) {
            return toggleFold(lineNumber(at: veil.lowerBound))
        }
        guard event.modifierFlags.contains(.option), !event.modifierFlags.contains(.command), let window else { return super.mouseDown(with: event) }
        window.makeFirstResponder(self)
        settle()
        let base = carets, start = event.locationInWindow, from = corner(event)
        var isDragged = false
        while let next = window.nextEvent(matching: [.leftMouseDragged, .leftMouseUp]), next.type == .leftMouseDragged {
            if !isDragged, abs(next.locationInWindow.x - start.x) < 3, abs(next.locationInWindow.y - start.y) < 3 { continue }
            isDragged = true
            autoscroll(with: next)
            let to = corner(next)
            var now = base
            editor.act(.column(line: from.line, column: from.column, toLine: to.line, toColumn: to.column), &now)
            hold(now)
        }
        if !isDragged { toggle(from.place, base) }
    }

    /// 这里已经有一个了就拿掉。
    func toggle(_ place: Int, _ base: Carets) {
        if let at = base.all.firstIndex(where: { $0.head == place && $0.range.isEmpty }), base.all.count > 1 {
            var rest = base.all
            rest.remove(at: at)
            hold(Carets(rest))
        } else { hold(Carets(base.all + [.init(anchor: place, head: place)])) }
    }

    private func corner(_ event: NSEvent) -> (line: Int, column: Int, place: Int) { corner(at: convert(event.locationInWindow, from: nil)) }

    /// 点在第几行第几列。点在行尾右边的，也算得出是第几列。
    func corner(at point: CGPoint) -> (line: Int, column: Int, place: Int) {
        let lines = lines, place = min(characterIndexForInsertion(at: point), lines.length), line = lines.line(at: place), start = lines.start(of: line)
        var column = Columns.of(place, from: start, in: editor.draft.units)
        if let box = caretBox(at: place), point.x - textContainerOrigin.x > box.minX + style.cell { column += Int(((point.x - textContainerOrigin.x - box.minX) / style.cell).rounded()) }
        return (line, column, place)
    }
}

/// 几个光标，一起闪。
final class CaretBars: NSView {
    private var boxes: [CGRect] = []
    private var color = NSColor.clear
    private var beat: Timer?

    override var isFlipped: Bool { true }
    override func hitTest(_ point: NSPoint) -> NSView? { nil }
    override func isAccessibilityElement() -> Bool { false }

    func lay(_ boxes: [CGRect], over sight: CGRect, color: NSColor) {
        if boxes.isEmpty, self.boxes.isEmpty { return }
        (self.boxes, self.color) = (boxes, color)
        if frame != sight { frame = sight }
        needsDisplay = true
    }

    /// 刚动过的时候先亮着，不然看不出到了哪里。
    func wake() {
        beat?.invalidate()
        isHidden = false
        beat = boxes.isEmpty ? nil : Timer.scheduledTimer(withTimeInterval: 0.55, repeats: true) { [weak self] beat in
            // 这一面已经收掉了，不停下它会一直空转。
            if self == nil { beat.invalidate() }
            MainActor.assumeIsolated {
                guard let self else { return }
                self.isHidden = self.window?.firstResponder === self.superview && !self.isHidden
            }
        }
    }

    override func draw(_ dirty: NSRect) {
        color.setFill()
        for box in boxes where box.intersects(dirty) { box.fill() }
    }
}
#else
extension CodeView {
    /// 这里只有一个光标。
    func hold(_ now: Carets) {
        pick(NSRange(now.all[now.main].range))
        editor.noteCaret()
    }
}
#endif
