#if os(iOS)
import MarkioText
import SwiftUI
import UIKit

final class CodeView: UITextView {
    var editor: Editor!
    private(set) var style: CodeStyle!
    /// 老的那套里，文字不归视图管，要有人拿着。
    let own: NSTextStorage
    /// 正在照编辑器说的改，不用再报回去。
    var isOwn = false
    /// 屏幕上改过、还没报给编辑器的一段。
    var pending: Editor.Pending?
    /// 已经上过色的一段。
    var inked = 0..<0
    var held: Carets? { nil }
    var alone: Carets? { nil }
    var folds = Folds()
    /// 这一篇已经收掉了；字也放掉了。
    var isRetired = false, isEmptied = false
    private var lastPlace = 0
    private var seam = Seam()
    private var wide: CGFloat = 0
    /// 上一次排的时候停在哪里，宽窄变了要翻回来。
    private var last = Perch()
    private var isHolding = false
    /// 停稳的时候翻了多少、一共多少字。
    private var rest: (offset: CGFloat, count: Int)?
    private(set) var gutter: Gutter?
    let marks = Marks()
    var origin: CGPoint { CGPoint(x: textContainerInset.left, y: textContainerInset.top) }
    /// 上下被栏和键盘盖住多少。
    var covered = EdgeInsets() { didSet { if covered != oldValue { setNeedsLayout() } } }

    static func make(_ editor: Editor) -> CodeView {
        let words = NSTextStorage(), layout = CodeLayout(), room = NSTextContainer(size: CGSize(width: 0, height: CGFloat.greatestFiniteMagnitude))
        layout.allowsNonContiguousLayout = true
        words.addLayoutManager(layout)
        room.widthTracksTextView = true
        layout.addTextContainer(room)
        let view = CodeView(words, room)
        layout.view = view
        view.prepare()
        view.begin(editor)
        return view
    }

    private init(_ words: NSTextStorage, _ room: NSTextContainer) {
        own = words
        super.init(frame: .zero, textContainer: room)
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    private func prepare() {
        backgroundColor = .clear
        alwaysBounceVertical = true
        keyboardDismissMode = .interactive
        contentInsetAdjustmentBehavior = .never
        allowsEditingTextAttributes = false
        (smartQuotesType, smartDashesType, smartInsertDeleteType) = (.no, .no, .no)
        (autocorrectionType, spellCheckingType, autocapitalizationType) = (.no, .no, .none)
        dataDetectorTypes = []
        writingToolsBehavior = .limited
        allowedWritingToolsResultOptions = .plainText
        accessibilityIdentifier = "code"
        delegate = self
        textDragDelegate = self
        let gutter = Gutter(self)
        addSubview(marks)
        addSubview(gutter)
        self.gutter = gutter
    }

    // MARK: 样子

    func restyle(_ next: CodeStyle) {
        guard next != style else { return }
        style = next
        (font, typingAttributes, tintColor) = (next.font, next.plain, next.skin.platformColor(.accent))
        if editor.code === self { dress() }
        setNeedsLayout()
    }

    func redraw() { setNeedsDisplay() }

    /// 画在字下面的那些。
    func drawBelow(_ origin: CGPoint) {
        washLine(origin, bounds.width)
        drawGuides(origin)
        drawBlanks(origin)
        drawPills(origin)
    }

    /// 哪几个字是什么颜色，从前往后排，互不重叠。
    ///
    /// 这里没有只管颜色的那一层。写进文字的属性里，那几行就要重新排，翻一下给拉回去几百个点，所以只在画的时候换颜色。
    private(set) var tints: [(range: NSRange, color: UIColor)] = []

    func paint(_ inks: [(NSRange, Skin.Use)], in range: NSRange) {
        // 后说的盖住先说的。
        var uses = [Skin.Use?](repeating: nil, count: range.length)
        for (place, use) in inks { for at in place.location - range.location..<NSMaxRange(place) - range.location { uses[at] = use } }
        tints = []
        var at = 0
        while at < uses.count {
            let start = at, use = uses[at]
            while at < uses.count, uses[at] == use { at += 1 }
            if let use { tints.append((NSRange(location: range.location + start, length: at - start), style.skin.platformColor(use))) }
        }
        own.layoutManagers[0].invalidateDisplay(forCharacterRange: range)
    }

    override func layoutSubviews() {
        let width = Gutter.room(self), insets = UIEdgeInsets(top: 10, left: width, bottom: 10, right: 12)
        if insets != textContainerInset { textContainerInset = insets }
        let outside = UIEdgeInsets(top: covered.top, left: 0, bottom: covered.bottom, right: 0)
        if contentInset != outside { (contentInset, verticalScrollIndicatorInsets) = (outside, outside) }
        super.layoutSubviews()
        gutter?.frame = CGRect(x: 0, y: contentOffset.y, width: width, height: bounds.height)
        // 宽窄变了，行折得不一样，行号和标着的地方跟着重画。
        if wide != bounds.width {
            if wide > 0, !isHolding {
                isHolding = true
                Task { goBack() }
            }
            wide = bounds.width
            gutter?.redraw()
            redraw()
            layMarks()
        }
        guard window != nil, bounds.width > 0 else { return }
        ink()
        if editor.settled(.code) { grab() }
        guard !isHolding else { return }
        // 没人翻、字也没动，露着的却变了：是上面几行这才排好，把它挤走的，拉回来。
        if let rest, rest.offset == contentOffset.y, rest.count == own.length, !isTracking, !isDecelerating, perch.place != last.place { return goBack() }
        last = perch
        rest = (contentOffset.y, own.length)
    }

    /// 翻回 `last`，它自己不变，差一点也不会越差越多。
    private func goBack() {
        isHolding = true
        sit(at: last)
        isHolding = false
        rest = (contentOffset.y, own.length)
    }

    /// 折起来的变了，露着的本来就该变。
    func unrest() { rest = nil }

    override func willMove(toWindow next: UIWindow?) {
        if next == nil, window != nil { editor.stash(.code) }
        super.willMove(toWindow: next)
    }

    override func didMoveToWindow() {
        super.didMoveToWindow()
        guard window != nil else { return empty() }
        if editor.code !== self, !isRetired { load() }
        if editor.wantsKeys, editor.isCoding {
            editor.wantsKeys = false
            grab()
        }
    }

    // MARK: 编辑器要的

    var selection: NSRange { selectedRange }
    var isComposing: Bool { markedTextRange != nil }
    func finish() { unmarkText() }
    var isFirst: Bool { isFirstResponder }

    func pick(_ range: NSRange) { selectedRange = range }
    func grab() { if isEditable { becomeFirstResponder() } }

    func tell(_ change: () -> Void) {
        inputDelegate?.textWillChange(self)
        change()
        inputDelegate?.textDidChange(self)
    }

    /// 看得见的是哪一截，从正文顶上量起。
    var sight: CGRect {
        CGRect(x: 0, y: contentOffset.y + contentInset.top - textContainerInset.top, width: bounds.width, height: max(0, bounds.height - contentInset.top - contentInset.bottom))
    }

    private var most: CGFloat { max(-contentInset.top, contentSize.height + contentInset.bottom - bounds.height) }
    var isAtEnd: Bool { most > -contentInset.top && contentOffset.y >= most - 1 }

    func scroll(toTop y: CGFloat) {
        // 翻过去才排出来，全篇的高矮一变，系统会把它拉回翻之前的地方，得再翻一次。
        for _ in 0..<3 {
            let goal = min(most, max(-contentInset.top, y + textContainerInset.top - contentInset.top))
            if abs(contentOffset.y - goal) < 1 { return }
            contentOffset.y = goal
            layoutIfNeeded()
        }
    }

    // MARK: 旁白

    override var accessibilityValue: String? {
        get { spoken ?? super.accessibilityValue }
        set { super.accessibilityValue = newValue }
    }

    override var accessibilityAttributedValue: NSAttributedString? {
        get { spoken.map(NSAttributedString.init(string:)) ?? super.accessibilityAttributedValue }
        set { super.accessibilityAttributedValue = newValue }
    }

    // MARK: 打字

    override var undoManager: UndoManager? { editor?.undoManager }

    func lock(_ isLocked: Bool) {
        guard isEditable == isLocked else { return }
        if isLocked { resignFirstResponder() }
        isEditable = !isLocked
    }

    /// 打字、贴、删、输入法、换掉建议的词，都先问这一句。
    private var admits: Bool { editor?.admits(isComposing: markedTextRange != nil) ?? true }

    /// 光标不停在换行的两个字符中间。
    private func align() { if let next = outside(&seam) { selectedRange = next } }

    override func setMarkedText(_ text: String?, selectedRange: NSRange) {
        guard admits else { return }
        align()
        super.setMarkedText(text, selectedRange: selectedRange)
    }

    override func setAttributedMarkedText(_ text: NSAttributedString?, selectedRange: NSRange) {
        guard admits else { return }
        align()
        super.setAttributedMarkedText(text, selectedRange: selectedRange)
    }

    override func replace(_ range: UITextRange, withText text: String) {
        if admits { super.replace(range, withText: text) }
    }

    override func cut(_ sender: Any?) { if admits { super.cut(sender) } }
    override func delete(_ sender: Any?) { if admits { super.delete(sender) } }

    /// 卡片开着的时候才占用 esc。
    override var keyCommands: [UIKeyCommand]? {
        guard editor?.job != nil else { return super.keyCommands }
        let esc = UIKeyCommand(input: UIKeyCommand.inputEscape, modifierFlags: [], action: #selector(dropCard))
        esc.wantsPriorityOverSystemBehavior = true
        return (super.keyCommands ?? []) + [esc]
    }

    @objc private func dropCard() { _ = editor.choose(.cancel) }

    override func deleteBackward() {
        guard admits else { return }
        align()
        grasp()
        super.deleteBackward()
    }

    override func insertText(_ text: String) {
        guard admits else { return }
        align()
        let isDone = switch text {
        case "\n": act(.enter)
        case "\t": act(.tab)
        default: Self.isSpecial(text) && act(.type(text))
        }
        if !isDone { super.insertText(text) }
    }

    override func paste(_ sender: Any?) {
        // 贴进来的照原样放，不当成按了回车、打了括号。
        if isEditable, let text = UIPasteboard.general.string { act(.paste(text)) }
    }
}

extension CodeView: UITextViewDelegate, @preconcurrency NSTextStorageDelegate, @preconcurrency NSLayoutManagerDelegate {
    func textView(_ view: UITextView, editMenuForTextIn range: NSRange, suggestedActions: [UIMenuElement]) -> UIMenu? {
        UIMenu(children: suggestedActions.prefix(1) + [editor.helpMenu].compactMap(\.self) + suggestedActions.dropFirst())
    }

    func textViewDidChange(_ view: UITextView) { wrote() }
    func textView(_ view: UITextView, writingToolsIgnoredRangesInEnclosingRange range: NSRange) -> [NSValue] { editor.secrets.map { NSValue(range: NSRange($0)) } }

    func textViewDidChangeSelection(_ view: UITextView) {
        guard !isOwn else { return }
        align()
        let next = pastVeil(selection, from: lastPlace)
        lastPlace = next.location
        if next != selection { pick(next) }
        editor.codeSelectionChanged()
        gutter?.redraw()
        redraw()
    }

    func textViewDidBeginEditing(_ view: UITextView) {
        editor.lead(.code)
        editor.isTyping = true
    }

    func textViewDidEndEditing(_ view: UITextView) {
        editor.isTyping = false
        Task { await editor.save() }
    }

    func scrollViewWillBeginDragging(_ view: UIScrollView) { editor.lead(.code) }
    func scrollViewDidScroll(_ view: UIScrollView) { if style != nil { scrolled() } }

    func textStorage(_ text: NSTextStorage, didProcessEditing actions: NSTextStorage.EditActions, range: NSRange, changeInLength delta: Int) { heard(actions, range, delta) }

    func layoutManager(
        _ layout: NSLayoutManager, shouldSetLineFragmentRect rect: UnsafeMutablePointer<CGRect>, lineFragmentUsedRect used: UnsafeMutablePointer<CGRect>,
        baselineOffset: UnsafeMutablePointer<CGFloat>, in room: NSTextContainer, forGlyphRange glyphs: NSRange
    ) -> Bool { style != nil && level(rect, used, baselineOffset) }

    func layoutManager(
        _ layout: NSLayoutManager, shouldGenerateGlyphs glyphs: UnsafePointer<CGGlyph>, properties: UnsafePointer<NSLayoutManager.GlyphProperty>,
        characterIndexes: UnsafePointer<Int>, font: UIFont, forGlyphRange range: NSRange
    ) -> Int { hide(glyphs, properties, characterIndexes, font, range) }
}

extension CodeView: UITextDragDelegate {
    /// 碰到账号块的拖不出去。
    func textDraggableView(_ view: UIView & UITextDraggable, itemsForDrag drag: any UITextDragRequest) -> [UIDragItem] {
        let start = offset(from: beginningOfDocument, to: drag.dragRange.start), end = offset(from: beginningOfDocument, to: drag.dragRange.end)
        return editor.holdsSecret(NSRange(location: start, length: end - start)) ? [] : drag.suggestedItems
    }
}

/// 当前行的底色画在字的下面。
final class CodeLayout: NSLayoutManager {
    weak var view: CodeView?

    override func drawBackground(forGlyphRange glyphs: NSRange, at origin: CGPoint) {
        nonisolated(unsafe) let layout = self
        MainActor.assumeIsolated { layout.view?.drawBelow(origin) }
        super.drawBackground(forGlyphRange: glyphs, at: origin)
    }

    /// 这会儿画的几个字是什么颜色，空的照平常。
    private var tint: UIColor?

    override func drawGlyphs(forGlyphRange glyphs: NSRange, at origin: CGPoint) {
        nonisolated(unsafe) let layout = self
        nonisolated(unsafe) var tints: [(range: NSRange, color: UIColor)] = []
        MainActor.assumeIsolated { tints = layout.view?.tints ?? [] }
        let words = characterRange(forGlyphRange: glyphs, actualGlyphRange: nil)
        var at = glyphs.location
        func draw(to end: Int, _ color: UIColor?) {
            guard end > at else { return }
            tint = color
            super.drawGlyphs(forGlyphRange: NSRange(location: at, length: end - at), at: origin)
            at = end
        }
        for (range, color) in tints[tints.cut(from: { NSMaxRange($0.range) > words.location })...] {
            let part = NSIntersectionRange(range, words)
            if part.length == 0 { break }
            let run = glyphRange(forCharacterRange: part, actualCharacterRange: nil)
            draw(to: min(run.location, NSMaxRange(glyphs)), nil)
            draw(to: min(NSMaxRange(run), NSMaxRange(glyphs)), color)
        }
        draw(to: NSMaxRange(glyphs), nil)
        tint = nil
    }

    override func showCGGlyphs(
        _ glyphs: UnsafePointer<CGGlyph>, positions: UnsafePointer<CGPoint>, count: Int, font: UIFont, textMatrix: CGAffineTransform, attributes: [NSAttributedString.Key: Any] = [:], in context: CGContext
    ) {
        if let tint { context.setFillColor(tint.cgColor) }
        super.showCGGlyphs(glyphs, positions: positions, count: count, font: font, textMatrix: textMatrix, attributes: attributes, in: context)
    }
}

final class Gutter: UIView {
    private unowned let view: CodeView
    private var digits = 0

    init(_ view: CodeView) {
        self.view = view
        super.init(frame: .zero)
        (backgroundColor, isOpaque, isAccessibilityElement, contentMode) = (.clear, false, false, .redraw)
        addGestureRecognizer(UITapGestureRecognizer(target: self, action: #selector(tap)))
    }

    let showsArrows = true
    private var shift: CGFloat { view.textContainerInset.top - view.contentOffset.y }
    @objc private func tap(_ press: UITapGestureRecognizer) { tapped(view, at: press.location(in: self), shift: shift) }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    func redraw() {
        setNeedsDisplay()
        let now = Self.digits(view)
        guard now != digits else { return }
        digits = now
        view.setNeedsLayout()
    }

    override func draw(_ rect: CGRect) { drawNumbers(view, shift: shift) }
}

struct Code: UIViewRepresentable {
    let editor: Editor
    let skin: Skin
    /// 新下载到的字体来过几次，变了要重排。
    let fonts: Int
    let covered: EdgeInsets
    let zoom: CGFloat
    let isWrapped: Bool
    let showsBlanks: Bool
    let isLocked: Bool

    private var sheet: CodeView {
        let sheet = editor.codeSheet ?? CodeView.make(editor)
        editor.codeSheet = sheet
        return sheet
    }

    func makeUIView(context: Context) -> Holder<CodeView> { Holder(sheet) }

    func updateUIView(_ holder: Holder<CodeView>, context: Context) {
        holder.put(sheet)
        let view = holder.sheet
        view.lock(isLocked)
        view.restyle(CodeStyle(skin: skin, scale: zoom, isWrapped: true, showsBlanks: showsBlanks))
        view.covered = covered
    }
}
#endif
