#if os(iOS)
import MarkioText
import SwiftUI
import UIKit
import UniformTypeIdentifiers

/// 一张纸。文字、光标、输入法、选区、放大镜都是系统的，这里只把它们接到编辑器上。
final class PageView: UITextView, EditorSurface {
    private(set) var editor: Editor!
    private lazy var tap = UITapGestureRecognizer(target: self, action: #selector(tapped))
    /// 点下去之前，光标在哪里。
    private var before = NSRange()

    static func make(_ editor: Editor) -> PageView {
        let view = PageView(usingTextLayoutManager: true)
        view.begin(editor)
        return view
    }

    private func begin(_ editor: Editor) {
        self.editor = editor
        backgroundColor = .clear
        alwaysBounceVertical = true
        keyboardDismissMode = .interactive
        contentInsetAdjustmentBehavior = .never
        textContainer.lineFragmentPadding = 0
        allowsEditingTextAttributes = false
        isFindInteractionEnabled = true
        // 记号要照原样写进文件，引号和横线不能替人换掉。
        (smartQuotesType, smartDashesType, smartInsertDeleteType) = (.no, .no, .no)
        dataDetectorTypes = []
        writingToolsBehavior = .limited
        allowedWritingToolsResultOptions = .plainText
        accessibilityIdentifier = "page"
        delegate = self
        textDropDelegate = self
        textStorage.delegate = editor
        textLayoutManager?.delegate = editor
        tap.delegate = self
        addGestureRecognizer(tap)
        editor.surface = self
    }

    // MARK: 编辑器要的

    var words: NSTextStorage { textStorage }
    var selection: NSRange { selectedRange }
    var isComposing: Bool { markedTextRange != nil }

    func rewrite(select: NSRange?, _ change: (NSTextStorage) -> Void) {
        inputDelegate?.textWillChange(self)
        restyle(change)
        inputDelegate?.textDidChange(self)
        if let select, select != selectedRange { selectedRange = select }
    }

    func restyle(_ change: (NSTextStorage) -> Void) {
        guard let content = textLayoutManager?.textContentManager else { return }
        content.performEditingTransaction {
            textStorage.beginEditing()
            change(textStorage)
            textStorage.endEditing()
        }
    }

    func setTyping(_ attributes: [NSAttributedString.Key: Any]) { typingAttributes = attributes }

    override var undoManager: UndoManager? { editor?.undoManager }

    /// 只看不改的时候，选得了、点得了链接，写不了。
    func lock(_ isLocked: Bool) {
        guard isEditable == isLocked else { return }
        if isLocked { resignFirstResponder() }
        isEditable = !isLocked
    }

    // MARK: 换地方

    /// 哪几层界面想要这张纸。
    fileprivate let desks = NSHashTable<Page.Desk>.weakObjects()
    /// 离开窗口的时候正在写。
    private var leftWriting = Date.distantPast

    override func willMove(toWindow next: UIWindow?) {
        if next !== window, isFirstResponder { leftWriting = .now }
        super.willMove(toWindow: next)
    }

    /// 开合屏幕时搬到新的一层里，键盘跟着过来。
    override func didMoveToWindow() {
        super.didMoveToWindow()
        guard window != nil, isEditable else { return }
        if editor.isFresh {
            editor.isFresh = false
            selectedRange = NSRange(location: textStorage.length, length: 0)
        } else if leftWriting.timeIntervalSinceNow <= -1 { return }
        leftWriting = .distantPast
        becomeFirstResponder()
    }

    // MARK: 版面

    /// 上一次排的时候多宽，那时最上面是哪个字。
    private var wide: CGFloat = 0
    private var topAt: Int?

    /// 看得见的是哪一截，从正文顶上量起。
    var sight: Range<CGFloat> {
        let top = contentOffset.y + contentInset.top - textContainerInset.top
        return top..<max(top, top + bounds.height - contentInset.top - contentInset.bottom)
    }

    /// 把正文的这一处放到最上面，那一带马上排好。已经在那里，或者到底了翻不动，就返回假。
    func scroll(to y: CGFloat) -> Bool {
        let last = contentOffset.y, most = max(-contentInset.top, contentSize.height + contentInset.bottom - bounds.height)
        let next = min(most, max(-contentInset.top, y + textContainerInset.top - contentInset.top))
        guard abs(next - last) >= 1 else { return false }
        contentOffset.y = next
        layoutIfNeeded()
        return true
    }

    /// 宽窄变了，行会重新折，读到哪里还停在哪里。
    private func hold(_ place: Int?) {
        guard let place else { return }
        show(NSRange(location: place, length: 0), atTop: true)
        if isFirstResponder { show(selectedRange, atTop: false) }
    }

    /// 上下被栏和键盘盖住多少。
    func cover(top: CGFloat, bottom: CGFloat) {
        guard contentInset.top != top || contentInset.bottom != bottom else { return }
        let isAtTop = contentOffset.y <= 1 - contentInset.top
        contentInset = UIEdgeInsets(top: top, left: 0, bottom: bottom, right: 0)
        verticalScrollIndicatorInsets = contentInset
        if isAtTop { contentOffset.y = -top } else if isFirstResponder { scrollRangeToVisible(selectedRange) }
    }

    /// 末尾多留一截，最后一行能翻到屏幕中间来写。不能算在边距里：系统会连边距一起露出来，短文章的标题就被推到栏底下去了。
    override var contentSize: CGSize {
        get { super.contentSize }
        set { super.contentSize = CGSize(width: newValue.width, height: newValue.height + max(96, bounds.height * 0.4)) }
    }

    override func layoutSubviews() {
        let isTurned = wide > 0 && wide != bounds.width
        fit()
        super.layoutSubviews()
        wide = bounds.width
        // 自己翻的时候会再来一次，那一次不算。
        if isTurned { Task { [topAt] in hold(topAt) } } else if window != nil { topAt = topPlace }
    }

    func fit() {
        guard bounds.width > 0, let editor else { return }
        let room = bounds.width - safeAreaInsets.left - safeAreaInsets.right
        let scale = UIFontMetrics.default.scaledValue(for: 100, compatibleWith: traitCollection) / 100
        let page = PageStyle(skin: editor.page.skin, room: room, isCompact: traitCollection.horizontalSizeClass == .compact, scale: scale * editor.zoom, isSource: editor.isSource)
        let inset = UIEdgeInsets(top: page.top, left: page.margin, bottom: 24, right: page.margin)
        if inset != textContainerInset { textContainerInset = inset }
        editor.use(page)
    }

    /// 光标照字的大小画，不照行高画：行距宽的时候不会比字高出一截。
    override func caretRect(for position: UITextPosition) -> CGRect {
        let whole = super.caretRect(for: position)
        guard let editor else { return whole }
        let at = offset(from: beginningOfDocument, to: position)
        let look = editor.look(at: at) ?? editor.look(at: at - 1)
        let height = ((look?.font.pointSize ?? editor.page.size) * 1.28).rounded()
        return CGRect(x: whole.minX, y: (whole.midY - height / 2).rounded(), width: 2, height: height)
    }

    // MARK: 打字

    override func insertText(_ text: String) {
        if text == "\n", editor.choose(.accept) || editor.press(.enter) { return }
        if text == "\t", editor.choose(.accept) || editor.press(.tab) { return }
        super.insertText(text)
    }

    override func deleteBackward() {
        if !editor.press(.backspace) { super.deleteBackward() }
    }

    override var keyCommands: [UIKeyCommand]? {
        let indent = UIKeyCommand(input: "\t", modifierFlags: [], action: #selector(indent))
        let outdent = UIKeyCommand(input: "\t", modifierFlags: .shift, action: #selector(outdent))
        var own = [indent, outdent]
        // 列着东西的时候才占用上下键和 esc。
        if editor?.choices.isEmpty == false {
            for key in [UIKeyCommand.inputUpArrow, UIKeyCommand.inputDownArrow, UIKeyCommand.inputEscape] {
                own.append(UIKeyCommand(input: key, modifierFlags: [], action: #selector(choose)))
            }
        }
        for command in own { command.wantsPriorityOverSystemBehavior = true }
        return (super.keyCommands ?? []) + own
    }

    @objc private func choose(_ command: UIKeyCommand) {
        switch command.input {
        case UIKeyCommand.inputUpArrow: _ = editor.choose(.up)
        case UIKeyCommand.inputDownArrow: _ = editor.choose(.down)
        default: _ = editor.choose(.cancel)
        }
    }

    @objc private func indent() { insertText("\t") }
    @objc private func outdent() { editor.press(.backTab) }

    override func toggleBoldface(_ sender: Any?) { editor.press(.strong) }
    override func toggleItalics(_ sender: Any?) { editor.press(.emphasis) }

    override func canPerformAction(_ action: Selector, withSender sender: Any?) -> Bool {
        switch action {
        case #selector(paste(_:)) where UIPasteboard.general.hasImages: isEditable
        case #selector(toggleBoldface(_:)), #selector(toggleItalics(_:)): isEditable
        case #selector(toggleUnderline(_:)): false
        default: super.canPerformAction(action, withSender: sender)
        }
    }

    override func paste(_ sender: Any?) {
        let board = UIPasteboard.general
        guard !board.hasStrings, let image = board.image else { return super.paste(sender) }
        editor.insert(image: image)
    }

    // MARK: 旁白

    override var accessibilityValue: String? {
        get { editor?.spoken ?? super.accessibilityValue }
        set { super.accessibilityValue = newValue }
    }

    override var accessibilityAttributedValue: NSAttributedString? {
        get { editor?.spoken.map(NSAttributedString.init(string:)) ?? super.accessibilityAttributedValue }
        set { super.accessibilityAttributedValue = newValue }
    }

    // MARK: 找

    func find(_ step: FindStep) {
        switch step {
        case .find, .replace: findInteraction?.presentFindNavigator(showingReplace: step == .replace)
        case .next: findInteraction?.findNext()
        case .previous: findInteraction?.findPrevious()
        }
    }

    var caretBox: CGRect? {
        selectedTextRange.map { caretRect(for: $0.end).offsetBy(dx: -contentOffset.x, dy: -contentOffset.y) }
    }

    // MARK: 点

    private func target(_ point: CGPoint) -> PageTarget? {
        guard let manager = textLayoutManager else { return nil }
        let at = CGPoint(x: point.x - textContainerInset.left, y: point.y - textContainerInset.top)
        switch editor.target(at: at, in: manager) {
        // 正在写的时候点链接，是要改它。
        case .link where isFirstResponder: return nil
        case let target: return target
        }
    }

    @objc private func tapped() {
        switch target(tap.location(in: self)) {
        case let .box(place):
            editor.check(at: place)
            // 接着往下写的还在原来那一行。
            Task { [before] in if isFirstResponder, selectedRange != before { selectedRange = before } }
        case let .link(goal): editor.follow(goal)
        case let .ink(target): editor.write(target)
        case nil: break
        }
    }

    override func gestureRecognizerShouldBegin(_ gesture: UIGestureRecognizer) -> Bool {
        if gesture === tap { return target(tap.location(in: self)) != nil }
        // 点方框不是要把光标放过去，更不是要选字。
        if gesture is UITapGestureRecognizer, target(gesture.location(in: self)) != nil { return false }
        return super.gestureRecognizerShouldBegin(gesture)
    }
}

extension PageView: UITextViewDelegate, UIGestureRecognizerDelegate {
    func textViewDidChange(_ view: UITextView) { editor.textChanged() }
    func textViewDidChangeSelection(_ view: UITextView) { editor.selectionChanged() }
    func textViewDidBeginEditing(_ view: UITextView) { editor.isWriting = true }
    func textViewDidEndEditing(_ view: UITextView) {
        editor.isWriting = false
        Task { await editor.save() }
    }

    func textView(_ view: UITextView, editMenuForTextIn range: NSRange, suggestedActions: [UIMenuElement]) -> UIMenu? {
        guard let goal = editor.goal(at: range.location) else { return UIMenu(children: suggestedActions) }
        let open = UIAction(title: "打开链接") { [editor] _ in editor?.follow(goal) }
        return UIMenu(children: [open] + suggestedActions)
    }

    func gestureRecognizer(_ gesture: UIGestureRecognizer, shouldRecognizeSimultaneouslyWith other: UIGestureRecognizer) -> Bool { gesture === tap }

    /// 没点在方框、链接上的，一开始就不归我们管，系统放光标不用等。
    func gestureRecognizer(_ gesture: UIGestureRecognizer, shouldReceive touch: UITouch) -> Bool {
        guard gesture === tap else { return true }
        before = selectedRange
        return target(touch.location(in: self)) != nil
    }

    /// 点在方框上的，系统挪光标、弹菜单的那几个手势都要让一让。
    func gestureRecognizer(_ gesture: UIGestureRecognizer, shouldBeRequiredToFailBy other: UIGestureRecognizer) -> Bool {
        gesture === tap && other.view === self && other !== panGestureRecognizer && !(other is UIPanGestureRecognizer)
    }
}

extension PageView: UITextDropDelegate {
    /// 拖进来的图片当附件放好，文字照系统的来。
    func textDroppableView(_ view: UIView & UITextDroppable, proposalForDrop drop: any UITextDropRequest) -> UITextDropProposal {
        guard !drop.isSameView, drop.dropSession.canLoadObjects(ofClass: UIImage.self) else { return drop.suggestedProposal }
        let proposal = UITextDropProposal(operation: .copy)
        proposal.dropPerformer = .delegate
        return proposal
    }

    func textDroppableView(_ view: UIView & UITextDroppable, willPerformDrop drop: any UITextDropRequest) {
        guard !drop.isSameView, drop.dropSession.canLoadObjects(ofClass: UIImage.self) else { return }
        let place = offset(from: beginningOfDocument, to: drop.dropPosition)
        drop.dropSession.loadObjects(ofClass: UIImage.self) { [weak self] images in
            guard let self else { return }
            becomeFirstResponder()
            selectedRange = NSRange(location: place, length: 0)
            for case let image as UIImage in images { editor.insert(image: image) }
        }
    }
}

struct Page: UIViewRepresentable {
    let editor: Editor
    let skin: Skin
    /// 新下载到的字体来过几次，变了要重排。
    let fonts: Int
    let covered: EdgeInsets
    let zoom: CGFloat
    let isFocusing: Bool
    let isLocked: Bool

    /// 界面的每一层有自己的一块地方，纸只有一张，铺在最后上屏的那一层里。
    /// 系统会多造几层却不放上屏，所以要等真的进了窗口才拿。
    final class Desk: UIView {
        let sheet: PageView
        /// 这一层的栏和键盘盖住上下多少。
        var covered = EdgeInsets() { didSet { cover() } }

        init(_ sheet: PageView) {
            self.sheet = sheet
            super.init(frame: .zero)
            sheet.desks.add(self)
        }

        @available(*, unavailable)
        required init?(coder: NSCoder) { nil }

        private func take() {
            addSubview(sheet)
            sheet.frame = bounds
            cover()
        }

        private func cover() {
            if sheet.superview === self { sheet.cover(top: covered.top, bottom: covered.bottom) }
        }

        override func didMoveToWindow() {
            super.didMoveToWindow()
            if window != nil { return take() }
            // 走的是拿着纸的那一层，还给仍在屏幕上的。
            if sheet.superview === self { sheet.desks.allObjects.first { $0.window != nil }?.take() }
        }

        override func layoutSubviews() {
            super.layoutSubviews()
            if sheet.superview === self, sheet.frame != bounds { sheet.frame = bounds }
        }
    }

    func makeUIView(context: Context) -> Desk {
        let sheet = editor.sheet ?? PageView.make(editor)
        editor.sheet = sheet
        return Desk(sheet)
    }

    func updateUIView(_ desk: Desk, context: Context) {
        editor.use(skin, fonts: fonts)
        (editor.zoom, editor.isFocusing) = (zoom, isFocusing)
        desk.covered = covered
        desk.sheet.lock(isLocked)
        desk.sheet.tintColor = skin.platformColor(.accent)
        desk.sheet.setNeedsLayout()
    }
}
#endif
