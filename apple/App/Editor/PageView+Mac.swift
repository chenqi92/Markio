#if os(macOS)
import AppKit
import MarkioLibrary
import MarkioText
import SwiftUI

/// 一张纸。文字、光标、输入法、选区都是系统的，这里只把它们接到编辑器上。
final class PageView: NSTextView, EditorSurface {
    private var editor: Editor!

    static func make(_ editor: Editor) -> NSScrollView {
        let view = PageView(usingTextLayoutManager: true)
        view.begin(editor)
        let scroll = NSScrollView()
        scroll.documentView = view
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        scroll.drawsBackground = false
        return scroll
    }

    private func begin(_ editor: Editor) {
        self.editor = editor
        drawsBackground = false
        (isRichText, importsGraphics, allowsUndo) = (false, false, false)
        (isVerticallyResizable, isHorizontallyResizable) = (true, false)
        autoresizingMask = .width
        minSize = .zero
        maxSize = NSSize(width: CGFloat.greatestFiniteMagnitude, height: .greatestFiniteMagnitude)
        textContainer?.widthTracksTextView = true
        textContainer?.lineFragmentPadding = 0
        (usesFindBar, isIncrementalSearchingEnabled) = (true, true)
        // 记号要照原样写进文件，引号和横线不能替人换掉。
        (isAutomaticQuoteSubstitutionEnabled, isAutomaticDashSubstitutionEnabled) = (false, false)
        (isAutomaticTextReplacementEnabled, isAutomaticLinkDetectionEnabled, isAutomaticDataDetectionEnabled) = (false, false, false)
        smartInsertDeleteEnabled = false
        writingToolsBehavior = .limited
        allowedWritingToolsResultOptions = .plainText
        setAccessibilityIdentifier("page")
        delegate = self
        textStorage?.delegate = editor
        textLayoutManager?.delegate = editor
        editor.surface = self
    }

    // MARK: 编辑器要的

    var words: NSTextStorage { textStorage ?? NSTextStorage() }
    var selection: NSRange { selectedRange() }
    var isComposing: Bool { hasMarkedText() }

    func rewrite(select: NSRange?, _ change: (NSTextStorage) -> Void) {
        restyle(change)
        if let select, select != selectedRange() { setSelectedRange(select) }
    }

    func restyle(_ change: (NSTextStorage) -> Void) {
        guard let content = textLayoutManager?.textContentManager else { return }
        content.performEditingTransaction {
            words.beginEditing()
            change(words)
            words.endEditing()
        }
    }

    func setTyping(_ attributes: [NSAttributedString.Key: Any]) { typingAttributes = attributes }

    var sight: Range<CGFloat> {
        guard let scroll = enclosingScrollView else { return 0..<0 }
        let seen = scroll.contentView.bounds, top = seen.minY + scroll.contentInsets.top - textContainerOrigin.y
        return top..<max(top, seen.maxY - scroll.contentInsets.bottom - textContainerOrigin.y)
    }

    /// 把正文的这一处放到最上面，那一带马上排好。已经在那里，或者到底了翻不动，就返回假。
    func scroll(to y: CGFloat) -> Bool {
        guard let scroll = enclosingScrollView else { return false }
        let last = scroll.contentView.bounds.minY
        scroll.contentView.scroll(to: scroll.contentView.constrainBoundsRect(CGRect(
            origin: CGPoint(x: 0, y: y + textContainerOrigin.y - scroll.contentInsets.top), size: scroll.contentView.bounds.size
        )).origin)
        scroll.reflectScrolledClipView(scroll.contentView)
        textLayoutManager?.textViewportLayoutController.layoutViewport()
        return abs(scroll.contentView.bounds.minY - last) >= 1
    }

    override var undoManager: UndoManager? { editor?.undoManager }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        guard let window, editor.isFresh else { return }
        editor.isFresh = false
        window.makeFirstResponder(self)
        setSelectedRange(NSRange(location: textStorage?.length ?? 0, length: 0))
    }

    // MARK: 版面

    override func setFrameSize(_ size: NSSize) {
        super.setFrameSize(size)
        fit()
    }

    func fit() {
        guard bounds.width > 0, let editor else { return }
        let page = PageStyle(skin: editor.page.skin, room: bounds.width, isCompact: false, scale: editor.zoom, isSource: editor.isSource)
        let inset = NSSize(width: page.margin, height: page.top)
        if inset != textContainerInset { textContainerInset = inset }
        editor.use(page)
    }

    // MARK: 打字

    /// 只看不改的时候，选得了、点得了链接，写不了。
    func lock(_ isLocked: Bool) {
        guard isEditable == isLocked else { return }
        isEditable = !isLocked
        editor.isWriting = !isLocked && window?.firstResponder === self
    }

    override func becomeFirstResponder() -> Bool {
        let isOn = super.becomeFirstResponder()
        if isOn, isEditable { editor.isWriting = true }
        return isOn
    }

    override func resignFirstResponder() -> Bool {
        let isOff = super.resignFirstResponder()
        if isOff {
            editor.isWriting = false
            Task { await editor.save() }
        }
        return isOff
    }

    override func insertNewline(_ sender: Any?) {
        if editor.choose(.accept) { return }
        if !editor.press(.enter) { super.insertNewline(sender) }
    }

    override func deleteBackward(_ sender: Any?) {
        if !editor.press(.backspace) { super.deleteBackward(sender) }
    }

    override func moveUp(_ sender: Any?) {
        if !editor.choose(.up) { super.moveUp(sender) }
    }

    override func moveDown(_ sender: Any?) {
        if !editor.choose(.down) { super.moveDown(sender) }
    }

    override func cancelOperation(_ sender: Any?) {
        if !editor.choose(.cancel) { super.cancelOperation(sender) }
    }

    /// 平常 esc 是补全单词，列着东西的时候是收起来。
    override func complete(_ sender: Any?) {
        if !editor.choose(.cancel) { super.complete(sender) }
    }

    override func insertTab(_ sender: Any?) {
        if editor.choose(.accept) { return }
        if !editor.press(.tab) { super.insertTab(sender) }
    }

    override func insertBacktab(_ sender: Any?) {
        if !editor.press(.backTab) { super.insertBacktab(sender) }
    }

    @objc func undo(_ sender: Any?) { editor.undoManager.undo() }
    @objc func redo(_ sender: Any?) { editor.undoManager.redo() }

    override func validateUserInterfaceItem(_ item: any NSValidatedUserInterfaceItem) -> Bool {
        switch item.action {
        case #selector(undo(_:)): editor.undoManager.canUndo
        case #selector(redo(_:)): editor.undoManager.canRedo
        default: super.validateUserInterfaceItem(item)
        }
    }

    override func paste(_ sender: Any?) {
        guard isEditable else { return }
        let board = NSPasteboard.general
        if let files = Self.files(on: board), editor.insert(files: files) { return }
        if board.string(forType: .string) == nil, let image = NSImage(pasteboard: board) { return editor.insert(image: image) }
        pasteAsPlainText(sender)
    }

    // MARK: 拖

    private static func files(on board: NSPasteboard) -> [URL]? {
        board.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL]
    }

    /// 图片放进正文，文档交给窗口去打开。
    override func performDragOperation(_ sender: any NSDraggingInfo) -> Bool {
        guard sender.draggingSource as? NSView !== self, let files = Self.files(on: sender.draggingPasteboard), !files.isEmpty else {
            return super.performDragOperation(sender)
        }
        setSelectedRange(NSRange(location: characterIndexForInsertion(at: convert(sender.draggingLocation, from: nil)), length: 0))
        window?.makeFirstResponder(self)
        if editor.insert(files: files) { return true }
        let docs = files.filter { Library.isDoc($0) }
        Task { for url in docs { if let doc = await editor.model.open(url) { editor.model.show(doc) } } }
        return !docs.isEmpty
    }

    // MARK: 旁白

    override func accessibilityValue() -> String? { editor?.spoken ?? super.accessibilityValue() }

    override func accessibilityString(for range: NSRange) -> String? {
        guard let words = editor?.spoken as NSString?, NSMaxRange(range) <= words.length else { return super.accessibilityString(for: range) }
        return words.substring(with: range)
    }

    override func accessibilityAttributedString(for range: NSRange) -> NSAttributedString? {
        guard editor?.spoken != nil else { return super.accessibilityAttributedString(for: range) }
        return accessibilityString(for: range).map(NSAttributedString.init(string:))
    }

    // MARK: 找

    func find(_ step: FindStep) {
        let action: NSTextFinder.Action = switch step {
        case .find: .showFindInterface
        case .replace: .showReplaceInterface
        case .next: .nextMatch
        case .previous: .previousMatch
        }
        window?.makeFirstResponder(self)
        let item = NSMenuItem()
        item.tag = action.rawValue
        performTextFinderAction(item)
    }

    var caretBox: CGRect? {
        guard let window, let scroll = enclosingScrollView else { return nil }
        let box = convert(window.convertFromScreen(firstRect(forCharacterRange: NSRange(location: selectedRange().location, length: 0), actualRange: nil)), from: nil)
        let seen = scroll.contentView.bounds
        return box.offsetBy(dx: -seen.minX, dy: -seen.minY)
    }

    // MARK: 点

    private func target(_ event: NSEvent) -> PageTarget? {
        guard let manager = textLayoutManager else { return nil }
        let point = convert(event.locationInWindow, from: nil), origin = textContainerOrigin
        return editor.target(at: CGPoint(x: point.x - origin.x, y: point.y - origin.y), in: manager)
    }

    override func mouseDown(with event: NSEvent) {
        switch target(event) {
        case let .box(place): editor.check(at: place)
        // 点链接是把光标放进去改它，按着 ⌘ 才是打开。
        case let .link(goal) where event.modifierFlags.contains(.command): editor.follow(goal)
        case let .ink(target): editor.write(target)
        default: super.mouseDown(with: event)
        }
    }

    override func menu(for event: NSEvent) -> NSMenu? {
        let menu = super.menu(for: event)
        if case let .link(goal) = target(event) {
            let open = NSMenuItem(title: "打开链接", action: #selector(openGoal), keyEquivalent: "")
            open.representedObject = goal
            menu?.insertItem(open, at: 0)
        }
        return menu
    }

    @objc private func openGoal(_ item: NSMenuItem) {
        if let goal = item.representedObject as? Goal { editor.follow(goal) }
    }
}

extension PageView: NSTextViewDelegate {
    func textDidChange(_ notification: Notification) { editor.textChanged() }
    func textViewDidChangeSelection(_ notification: Notification) { editor.selectionChanged() }
    func undoManager(for view: NSTextView) -> UndoManager? { editor.undoManager }
}

struct Page: NSViewRepresentable {
    let editor: Editor
    let skin: Skin
    /// 新下载到的字体来过几次，变了要重排。
    let fonts: Int
    let covered: EdgeInsets
    let zoom: CGFloat
    let isFocusing: Bool
    let isLocked: Bool

    func makeNSView(context: Context) -> NSScrollView { PageView.make(editor) }

    func updateNSView(_ scroll: NSScrollView, context: Context) {
        editor.use(skin, fonts: fonts)
        (editor.zoom, editor.isFocusing) = (zoom, isFocusing)
        // 专注的时候，最后一行也要能停在中间。
        let insets = NSEdgeInsets(top: covered.top, left: 0, bottom: covered.bottom + (isFocusing ? scroll.bounds.height * 0.5 : 0), right: 0)
        if !NSEdgeInsetsEqual(scroll.contentInsets, insets) { (scroll.automaticallyAdjustsContentInsets, scroll.contentInsets) = (false, insets) }
        guard let view = scroll.documentView as? PageView else { return }
        view.lock(isLocked)
        view.insertionPointColor = skin.platformColor(.accent)
        view.fit()
    }
}
#endif
