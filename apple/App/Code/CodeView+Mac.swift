#if os(macOS)
import AppKit
import MarkioText
import SwiftUI

final class FastLayoutLeveler: NSObject, NSLayoutManagerDelegate {
    var lineHeight: CGFloat = 0
    var base: CGFloat = 0
    var isReady = false

    func layoutManager(
        _ layout: NSLayoutManager, shouldSetLineFragmentRect rect: UnsafeMutablePointer<NSRect>, lineFragmentUsedRect used: UnsafeMutablePointer<NSRect>,
        baselineOffset: UnsafeMutablePointer<CGFloat>, in room: NSTextContainer, forGlyphRange glyphs: NSRange
    ) -> Bool {
        guard isReady else { return false }
        rect.pointee.size.height = lineHeight
        used.pointee.size.height = lineHeight
        baselineOffset.pointee = base
        return true
    }
}

final class CodeView: NSTextView {
    var editor: Editor!
    private(set) var style: CodeStyle!
    private var inkPalette: [Skin.Use: NSColor] = [:]
    let fastLeveler = FastLayoutLeveler()
    /// 老的那套里，文字不归视图管，要有人拿着。
    let own: NSTextStorage
    /// 正在照编辑器说的改，不用再报回去。
    var isOwn = false
    /// 屏幕上改过、还没报给编辑器的一段。
    var pending: Editor.Pending?
    /// 已经上过色的一段。
    var inked = 0..<0
    /// 有好几个光标的时候，全在这里。
    var held: Carets?
    /// 只有一个的时候，上一次动作留下的。
    var alone: Carets?
    /// 正在照 `held` 选中，不是人点的。
    var isHolding = false
    let bars = CaretBars()
    var folds = Folds()
    /// 这一篇已经收掉了；字也放掉了。
    var isRetired = false, isEmptied = false
    weak var strip: HitStrip?
    weak var gutter: Gutter?
    let marks = Marks()
    var origin: CGPoint { textContainerOrigin }

    static func make(_ editor: Editor) -> CodeFrame {
        let words = NSTextStorage(), layout = NSLayoutManager(), room = NSTextContainer(size: NSSize(width: 0, height: CGFloat.greatestFiniteMagnitude))
        layout.allowsNonContiguousLayout = true
        words.addLayoutManager(layout)
        layout.addTextContainer(room)
        let view = CodeView(words, room), frame = CodeFrame(view)
        view.prepare()
        view.begin(editor)
        return frame
    }

    private init(_ words: NSTextStorage, _ room: NSTextContainer) {
        own = words
        super.init(frame: .zero, textContainer: room)
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    private func prepare() {
        drawsBackground = false
        (isRichText, importsGraphics, allowsUndo) = (false, false, false)
        (isVerticallyResizable, isHorizontallyResizable) = (true, false)
        minSize = .zero
        maxSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: .greatestFiniteMagnitude)
        textContainerInset = NSSize(width: 10, height: 10)
        (isAutomaticQuoteSubstitutionEnabled, isAutomaticDashSubstitutionEnabled) = (false, false)
        (isAutomaticTextReplacementEnabled, isAutomaticLinkDetectionEnabled, isAutomaticDataDetectionEnabled) = (false, false, false)
        (isAutomaticSpellingCorrectionEnabled, isContinuousSpellCheckingEnabled, isGrammarCheckingEnabled) = (false, false, false)
        smartInsertDeleteEnabled = false
        writingToolsBehavior = .limited
        allowedWritingToolsResultOptions = .plainText
        setAccessibilityIdentifier("code")
        addSubview(marks)
        addSubview(bars)
        delegate = self
    }

    // MARK: 样子

    func syncLayoutDelegate() {
        guard !isEmptied else { return }
        let target: (any NSLayoutManagerDelegate)? = folds.veils.isEmpty ? fastLeveler : self
        if layoutManager?.delegate !== target {
            layoutManager?.delegate = target
        }
    }

    func restyle(_ next: CodeStyle) {
        guard next != style else { return }
        style = next
        inkPalette.removeAll(keepingCapacity: true)
        (fastLeveler.lineHeight, fastLeveler.base, fastLeveler.isReady) = (next.lineHeight, next.base, true)
        syncLayoutDelegate()
        (font, typingAttributes, insertionPointColor) = (next.font, next.plain, next.skin.platformColor(.accent))
        selectedTextAttributes = [.backgroundColor: next.skin.platformColor(.sel)]
        wrap()
        if editor.code === self { dress() }
        if held != nil { showCarets() }
    }

    /// 折行时跟着窗口的宽，不折行时要多宽有多宽。
    private func wrap() {
        guard let room = textContainer, let scroll = enclosingScrollView else { return }
        let isWrapped = style.isWrapped
        (room.widthTracksTextView, isHorizontallyResizable, autoresizingMask) = (isWrapped, !isWrapped, isWrapped ? .width : [])
        if !isWrapped { room.size.width = 1_000_000 } else { setFrameSize(NSSize(width: scroll.contentSize.width, height: frame.height)) }
        scroll.hasHorizontalScroller = !isWrapped
    }

    func redraw() { needsDisplay = true }

    private func inkColor(_ use: Skin.Use) -> NSColor {
        if let cached = inkPalette[use] { return cached }
        let created = style.skin.platformColor(use)
        inkPalette[use] = created
        return created
    }

    func paint(_ inks: [(NSRange, Skin.Use)], in range: NSRange) {
        guard let lm = layoutManager, range.length > 0 else { return }
        var isSortedDisjoint = true
        var prevEnd = range.location
        for (place, _) in inks {
            if place.location < prevEnd || NSMaxRange(place) > NSMaxRange(range) {
                isSortedDisjoint = false
                break
            }
            prevEnd = NSMaxRange(place)
        }
        guard isSortedDisjoint else {
            lm.removeTemporaryAttribute(.foregroundColor, forCharacterRange: range)
            for (place, use) in inks {
                lm.addTemporaryAttribute(.foregroundColor, value: inkColor(use), forCharacterRange: place)
            }
            return
        }
        func applySegment(_ seg: NSRange, _ color: NSColor?) {
            guard seg.length > 0 else { return }
            var at = seg.location
            let end = NSMaxRange(seg)
            var eff = NSRange()
            while at < end {
                let cur = lm.temporaryAttribute(.foregroundColor, atCharacterIndex: at, effectiveRange: &eff) as? NSColor
                let stepEnd = min(end, max(at + 1, NSMaxRange(eff)))
                if cur !== color && cur != color {
                    let sub = NSRange(location: at, length: stepEnd - at)
                    if let color {
                        lm.addTemporaryAttribute(.foregroundColor, value: color, forCharacterRange: sub)
                    } else {
                        lm.removeTemporaryAttribute(.foregroundColor, forCharacterRange: sub)
                    }
                }
                at = stepEnd
            }
        }
        var cursor = range.location
        for (place, use) in inks {
            if place.location > cursor {
                applySegment(NSRange(location: cursor, length: place.location - cursor), nil)
            }
            applySegment(place, inkColor(use))
            cursor = NSMaxRange(place)
        }
        if cursor < NSMaxRange(range) {
            applySegment(NSRange(location: cursor, length: NSMaxRange(range) - cursor), nil)
        }
    }

    override func drawBackground(in rect: NSRect) {
        super.drawBackground(in: rect)
        washLine(textContainerOrigin, bounds.width)
        washPicked()
        drawGuides(textContainerOrigin)
        drawBlanks(textContainerOrigin)
        drawPills(textContainerOrigin)
    }

    /// 拼写、联想都关着，系统每打一个字还是要把这一整行连颜色抄五六遍。一行十万个字的时候，全慢在这里。
    @objc(annotatedSubstringForProposedRange:actualRange:)
    func annotatedSubstring(forProposedRange range: NSRange, actualRange: NSRangePointer?) -> NSAttributedString? { nil }

    // MARK: 编辑器要的

    var selection: NSRange { selectedRange() }
    var isComposing: Bool { hasMarkedText() }
    func finish() { settleMarked() }
    var isFirst: Bool { window?.firstResponder === self }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        if window == nil { empty() }
        guard let window, editor.wantsKeys, editor.isCoding else { return }
        editor.wantsKeys = false
        window.makeFirstResponder(self)
    }

    func pick(_ range: NSRange) { setSelectedRange(range) }
    func grab() { window?.makeFirstResponder(self) }
    func tell(_ change: () -> Void) { change() }

    /// 看得见的是哪一截，从正文顶上量起。
    var sight: CGRect {
        guard let scroll = enclosingScrollView else { return .zero }
        let seen = scroll.contentView.bounds, top = scroll.contentInsets.top, bottom = scroll.contentInsets.bottom
        return CGRect(x: 0, y: seen.minY + top - textContainerOrigin.y, width: bounds.width, height: max(0, seen.height - top - bottom))
    }

    var isAtEnd: Bool {
        guard let scroll = enclosingScrollView, frame.height > scroll.contentSize.height else { return false }
        return scroll.contentView.bounds.maxY >= frame.maxY + scroll.contentInsets.bottom - 1
    }

    func scroll(toTop y: CGFloat) {
        guard let scroll = enclosingScrollView else { return }
        let seen = scroll.contentView.bounds, goal = CGPoint(x: seen.minX, y: y + textContainerOrigin.y - scroll.contentInsets.top)
        scroll.contentView.scroll(to: scroll.contentView.constrainBoundsRect(CGRect(origin: goal, size: seen.size)).origin)
        scroll.reflectScrolledClipView(scroll.contentView)
    }

    @objc func lead() { editor.lead(.code) }

    override func viewWillMove(toWindow next: NSWindow?) {
        if next == nil, window != nil { editor.stash(.code) }
        super.viewWillMove(toWindow: next)
    }

    // MARK: 旁白

    override func accessibilityValue() -> String? { spoken ?? super.accessibilityValue() }

    override func accessibilityString(for range: NSRange) -> String? {
        guard let words = spoken as NSString?, NSMaxRange(range) <= words.length else { return super.accessibilityString(for: range) }
        return words.substring(with: range)
    }

    override func accessibilityAttributedString(for range: NSRange) -> NSAttributedString? {
        guard spoken != nil else { return super.accessibilityAttributedString(for: range) }
        return accessibilityString(for: range).map(NSAttributedString.init(string:))
    }

    override func accessibilitySelectedText() -> String? {
        guard let words = spoken as NSString?, NSMaxRange(selectedRange()) <= words.length else { return super.accessibilitySelectedText() }
        return words.substring(with: selectedRange())
    }

    override func accessibilityRTF(for range: NSRange) -> Data? { spoken == nil ? super.accessibilityRTF(for: range) : nil }

    /// 碰到账号块的，拖不到别的应用里去。自己这里面挪不管。
    override func draggingSession(_ session: NSDraggingSession, sourceOperationMaskFor context: NSDraggingContext) -> NSDragOperation {
        context == .outsideApplication && editor.holdsSecret(selectedRange()) ? [] : super.draggingSession(session, sourceOperationMaskFor: context)
    }

    // MARK: 打字

    override var undoManager: UndoManager? { editor?.undoManager }
    @objc func undo(_ sender: Any?) { editor.undoManager.undo() }
    @objc func redo(_ sender: Any?) { editor.undoManager.redo() }

    override func validateUserInterfaceItem(_ item: any NSValidatedUserInterfaceItem) -> Bool {
        switch item.action {
        case #selector(undo(_:)): editor.undoManager.canUndo
        case #selector(redo(_:)): editor.undoManager.canRedo
        default: super.validateUserInterfaceItem(item)
        }
    }

    override func becomeFirstResponder() -> Bool {
        let isOn = super.becomeFirstResponder()
        if isOn { editor.lead(.code) }
        redraw()
        return isOn
    }

    override func resignFirstResponder() -> Bool {
        let isOff = super.resignFirstResponder()
        if isOff { Task { await editor.save() } }
        redraw()
        return isOff
    }
}

extension CodeView: NSTextViewDelegate, @preconcurrency NSTextStorageDelegate, @preconcurrency NSLayoutManagerDelegate {
    func textView(_ view: NSTextView, menu: NSMenu, for event: NSEvent, at place: Int) -> NSMenu? {
        if let help = editor.helpMenu { menu.insertItem(help, at: 0) }
        return menu
    }

    func textDidChange(_ notification: Notification) { wrote() }

    func textViewDidChangeSelection(_ notification: Notification) {
        guard !isOwn else { return }
        letGo()
        editor.codeSelectionChanged()
        redraw()
        gutter?.redraw()
    }

    func undoManager(for view: NSTextView) -> UndoManager? { editor.undoManager }
    func textView(_ view: NSTextView, writingToolsIgnoredRangesInEnclosingRange range: NSRange) -> [NSValue] { editor.secrets.map { NSValue(range: NSRange($0)) } }

    func textStorage(_ text: NSTextStorage, didProcessEditing actions: NSTextStorageEditActions, range: NSRange, changeInLength delta: Int) { heard(actions, range, delta) }

    func layoutManager(
        _ layout: NSLayoutManager, shouldSetLineFragmentRect rect: UnsafeMutablePointer<NSRect>, lineFragmentUsedRect used: UnsafeMutablePointer<NSRect>,
        baselineOffset: UnsafeMutablePointer<CGFloat>, in room: NSTextContainer, forGlyphRange glyphs: NSRange
    ) -> Bool { style != nil && level(rect, used, baselineOffset) }

    func textView(_ view: NSTextView, willChangeSelectionFromCharacterRange last: NSRange, toCharacterRange next: NSRange) -> NSRange { pastVeil(next, from: last.location) }

    func layoutManager(
        _ layout: NSLayoutManager, shouldGenerateGlyphs glyphs: UnsafePointer<CGGlyph>, properties: UnsafePointer<NSLayoutManager.GlyphProperty>,
        characterIndexes: UnsafePointer<Int>, font: NSFont, forGlyphRange range: NSRange
    ) -> Int { hide(glyphs, properties, characterIndexes, font, range) }
}

/// 行号、正文，左右摆好。
final class CodeFrame: NSView {
    let view: CodeView
    let scroll: NSScrollView = OverlayScrollView()
    private let gutter: Gutter
    private let strip = HitStrip()
    /// 上次多宽。变了行就折得不一样，行号和标着的地方跟着重画，还要翻回 `held`。
    private var wide: CGFloat = 0
    private var held: Perch?
    private var isTurning = false

    init(_ view: CodeView) {
        self.view = view
        gutter = Gutter(view)
        super.init(frame: .zero)
        (scroll.documentView, scroll.drawsBackground) = (view, false)
        (scroll.hasVerticalScroller, scroll.autohidesScrollers) = (true, true)
        scroll.automaticallyAdjustsContentInsets = false
        view.gutter = gutter
        addSubview(scroll)
        addSubview(gutter)
        addSubview(strip)
        view.strip = strip
        scroll.contentView.postsBoundsChangedNotifications = true
        NotificationCenter.default.addObserver(self, selector: #selector(slid), name: NSView.boundsDidChangeNotification, object: scroll.contentView)
        NotificationCenter.default.addObserver(view, selector: #selector(CodeView.lead), name: NSScrollView.willStartLiveScrollNotification, object: scroll)
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    override var isFlipped: Bool { true }

    @objc private func slid() {
        // 人自己翻过了，下回变宽窄从新的地方算起。
        if !isTurning { held = nil }
        view.scrolled()
    }

    override func layout() {
        super.layout()
        isTurning = wide > 0 && wide != bounds.width && view.style.isWrapped
        if isTurning, held == nil { held = view.perch }
        let width = Gutter.room(view)
        gutter.frame = CGRect(x: 0, y: 0, width: width, height: bounds.height)
        strip.frame = CGRect(x: bounds.width - 3.5, y: scroll.contentInsets.top, width: 2.5, height: max(0, bounds.height - scroll.contentInsets.top - scroll.contentInsets.bottom))
        scroll.frame = CGRect(x: width, y: 0, width: max(0, bounds.width - width), height: bounds.height)
        if view.style.isWrapped, view.frame.width != scroll.contentSize.width { view.setFrameSize(NSSize(width: scroll.contentSize.width, height: view.frame.height)) }
        if wide != bounds.width {
            wide = bounds.width
            view.scrolled()
        }
        if isTurning, let held {
            // 折出来的行数变了，先量好有多高，不然翻不到那么下面。
            view.sizeToFit()
            view.sit(at: held)
        }
        isTurning = false
        view.ink()
        if window != nil, bounds.width > 0, view.editor.settled(.code) { view.grab() }
    }

    /// 从窗口的顶栏底下滑过去。
    func cover(_ insets: NSEdgeInsets) {
        guard !NSEdgeInsetsEqual(scroll.contentInsets, insets) else { return }
        scroll.contentInsets = insets
        needsLayout = true
        gutter.redraw()
    }
}

final class Gutter: NSView {
    private unowned let view: CodeView
    private var digits = 0

    init(_ view: CodeView) {
        self.view = view
        super.init(frame: .zero)
        clipsToBounds = true
        setAccessibilityElement(false)
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    override var isFlipped: Bool { true }

    func redraw() {
        needsDisplay = true
        let now = Self.digits(view)
        guard now != digits else { return }
        digits = now
        superview?.needsLayout = true
    }

    private var shift: CGFloat { convert(view.textContainerOrigin, from: view).y }
    override func draw(_ dirty: NSRect) { drawNumbers(view, shift: shift) }

    // MARK: 点

    private(set) var showsArrows = false { didSet { if showsArrows != oldValue { needsDisplay = true } } }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        trackingAreas.forEach(removeTrackingArea)
        addTrackingArea(NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeInKeyWindow, .inVisibleRect], owner: self))
    }

    override func mouseEntered(with event: NSEvent) { showsArrows = true }
    override func mouseExited(with event: NSEvent) { showsArrows = false }
    override func mouseDown(with event: NSEvent) { tapped(view, at: convert(event.locationInWindow, from: nil), shift: shift) }
}

struct Code: NSViewRepresentable {
    let editor: Editor
    let skin: Skin
    /// 新下载到的字体来过几次，变了要重排。
    let fonts: Int
    let covered: EdgeInsets
    let zoom: CGFloat
    let isWrapped: Bool
    let showsBlanks: Bool
    let isLocked: Bool

    private var sheet: CodeFrame {
        let sheet = editor.codeSheet ?? CodeView.make(editor)
        editor.codeSheet = sheet
        return sheet
    }

    func makeNSView(context: Context) -> Holder<CodeFrame> { Holder(sheet) }

    func updateNSView(_ holder: Holder<CodeFrame>, context: Context) {
        holder.put(sheet)
        let frame = holder.sheet
        (frame.scroll as? OverlayScrollView)?.applyScrollerTint(skin.platformColor(.ink3))
        frame.view.isEditable = !isLocked
        frame.view.restyle(CodeStyle(skin: skin, scale: zoom, isWrapped: isWrapped, showsBlanks: showsBlanks))
        frame.cover(NSEdgeInsets(top: covered.top, left: 0, bottom: covered.bottom, right: 0))
    }
}
#endif
