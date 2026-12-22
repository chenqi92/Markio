#if os(iOS)
import MarkioText
import SwiftUI
import UIKit
import UniformTypeIdentifiers

/// 一张纸。文字、光标、输入法、选区、放大镜都是系统的，这里只把它们接到编辑器上。
final class PageView: UITextView, EditorSurface {
    private var editor: Editor!
    private lazy var tap = UITapGestureRecognizer(target: self, action: #selector(tapped))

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
    func show(_ range: NSRange) { scrollRangeToVisible(range) }

    override var undoManager: UndoManager? { editor?.undoManager }

    // MARK: 版面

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
        fit()
        super.layoutSubviews()
    }

    private func fit() {
        guard bounds.width > 0, let editor else { return }
        let room = bounds.width - safeAreaInsets.left - safeAreaInsets.right
        let scale = UIFontMetrics.default.scaledValue(for: 100, compatibleWith: traitCollection) / 100
        let page = PageStyle(skin: editor.page.skin, room: room, isCompact: traitCollection.horizontalSizeClass == .compact, scale: scale)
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
        if text == "\n", editor.press(.enter) { return }
        if text == "\t", editor.press(.tab) { return }
        super.insertText(text)
    }

    override func deleteBackward() {
        if !editor.press(.backspace) { super.deleteBackward() }
    }

    override var keyCommands: [UIKeyCommand]? {
        let indent = UIKeyCommand(input: "\t", modifierFlags: [], action: #selector(indent))
        let outdent = UIKeyCommand(input: "\t", modifierFlags: .shift, action: #selector(outdent))
        for command in [indent, outdent] { command.wantsPriorityOverSystemBehavior = true }
        return (super.keyCommands ?? []) + [indent, outdent]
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
        case let .box(place): editor.check(at: place)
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
}

struct Page: UIViewRepresentable {
    let editor: Editor
    let skin: Skin
    /// 新下载到的字体来过几次，变了要重排。
    let fonts: Int
    let covered: EdgeInsets

    func makeUIView(context: Context) -> PageView { PageView.make(editor) }

    func updateUIView(_ view: PageView, context: Context) {
        editor.use(skin, fonts: fonts)
        view.tintColor = skin.platformColor(.accent)
        view.cover(top: covered.top, bottom: covered.bottom)
        view.setNeedsLayout()
    }
}
#endif
