#if os(macOS)
import AppKit
import MarkioLibrary
import MarkioText
import SwiftUI

/// 一张纸。文字、光标、输入法、选区都是系统的，这里只把它们接到编辑器上。
final class PageView: NSTextView, EditorSurface {
    private(set) var editor: Editor!

    static func make(_ editor: Editor) -> NSScrollView {
        let view = PageView(usingTextLayoutManager: true)
        view.begin(editor)
        let scroll = OverlayScrollView()
        scroll.documentView = view
        scroll.hasVerticalScroller = true
        scroll.autohidesScrollers = true
        scroll.drawsBackground = false
        scroll.applyScrollerTint(editor.page.skin.platformColor(.ink3))
        scroll.contentView.postsBoundsChangedNotifications = true
        NotificationCenter.default.addObserver(view, selector: #selector(moved), name: NSView.boundsDidChangeNotification, object: scroll.contentView)
        NotificationCenter.default.addObserver(view, selector: #selector(lead), name: NSScrollView.willStartLiveScrollNotification, object: scroll)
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
        // 记号要照原样写进文件，引号和横线不能替人换掉。
        (isAutomaticQuoteSubstitutionEnabled, isAutomaticDashSubstitutionEnabled) = (false, false)
        (isAutomaticTextReplacementEnabled, isAutomaticLinkDetectionEnabled, isAutomaticDataDetectionEnabled) = (false, false, false)
        smartInsertDeleteEnabled = false
        writingToolsBehavior = .limited
        allowedWritingToolsResultOptions = .plainText
        setAccessibilityIdentifier("page")
        addSubview(marks)
        delegate = self
        textStorage?.delegate = editor
        textLayoutManager?.delegate = editor
        editor.surface = self
    }

    let marks = Marks()

    @objc private func moved() {
        if !isTurning { held = nil }
        needsLayout = true
        editor.scrolled(.page)
    }

    @objc private func lead() { editor.lead(.page) }

    var isAtEnd: Bool {
        guard let scroll = enclosingScrollView, frame.height > scroll.contentSize.height else { return false }
        return scroll.contentView.bounds.maxY >= frame.maxY + scroll.contentInsets.bottom - 1
    }

    // MARK: 编辑器要的

    var words: NSTextStorage { textStorage ?? NSTextStorage() }
    var selection: NSRange { selectedRange() }
    var isComposing: Bool { hasMarkedText() }
    func finish() { settleMarked() }

    /// 这一篇已经收掉了。
    private var isRetired = false

    func retire() {
        isRetired = true
        hoverPreviewTask?.cancel()
        hoverPreviewTask = nil
        hoveredGoal = nil
        if let hoverTracking { removeTrackingArea(hoverTracking) }
        hoverTracking = nil
        if window == nil { empty() }
    }

    /// 新的那套排版，视图收掉以后系统自己还绕着圈攥着字、样子和画好的每一行，一篇十来兆。先清空，再把圈拆开。
    private func empty() {
        hoverPreviewTask?.cancel()
        hoverPreviewTask = nil
        hoveredGoal = nil
        if let hoverTracking { removeTrackingArea(hoverTracking) }
        hoverTracking = nil
        for area in trackingAreas { removeTrackingArea(area) }
        NotificationCenter.default.removeObserver(self)
        delegate = nil
        textStorage?.delegate = nil
        textLayoutManager?.delegate = nil
        marks.clearFlash()
        marks.set([], now: nil, skin: editor.page.skin)
        restyle { $0.setAttributedString(NSAttributedString()) }
        guard let manager = textLayoutManager else { return }
        manager.invalidateLayout(for: manager.documentRange)
        manager.textViewportLayoutController.layoutViewport()
        manager.textContainer = nil
    }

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
        // 不是在这里打的字，系统只把那几段作废，不会自己重排，要滚一下才出来。
        if isLaying { isStale = true } else { needsLayout = true }
    }

    /// 正在排着。这时候说要重排，系统不理，记下来，排完自己补一次。
    private var isLaying = false
    private var isStale = false

    var origin: CGPoint { textContainerOrigin }

    func setTyping(_ attributes: [NSAttributedString.Key: Any]) { typingAttributes = attributes }

    var sight: Range<CGFloat> {
        guard let scroll = enclosingScrollView else { return 0..<0 }
        let seen = scroll.contentView.bounds, top = seen.minY + scroll.contentInsets.top - textContainerOrigin.y
        return top..<max(top, seen.maxY - scroll.contentInsets.bottom - textContainerOrigin.y)
    }

    /// 整张纸有多高。没排过的是估的，翻过去排好了还会变。
    var tall: CGFloat { frame.height }

    /// 把正文的这一处放到最上面，那一带马上排好。已经在那里，或者到底了翻不动，就返回假。
    func scroll(to y: CGFloat) -> Bool {
        guard let scroll = enclosingScrollView else { return false }
        // 要去别处，不用再翻回原来的地方。
        (held, isTurning) = (nil, false)
        let last = scroll.contentView.bounds.minY
        scroll.contentView.scroll(to: scroll.contentView.constrainBoundsRect(CGRect(
            origin: CGPoint(x: 0, y: y + textContainerOrigin.y - scroll.contentInsets.top), size: scroll.contentView.bounds.size
        )).origin)
        scroll.reflectScrolledClipView(scroll.contentView)
        textLayoutManager?.textViewportLayoutController.layoutViewport()
        layMarks()
        return abs(scroll.contentView.bounds.minY - last) >= 1
    }

    override var undoManager: UndoManager? { editor?.undoManager }

    override func viewWillMove(toWindow next: NSWindow?) {
        if next == nil, window != nil { editor.stash(.page) }
        super.viewWillMove(toWindow: next)
    }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        guard let window else { return isRetired ? empty() : () }
        if editor.wantsKeys, !editor.isCoding {
            editor.wantsKeys = false
            window.makeFirstResponder(self)
        }
        guard editor.isFresh else { return }
        editor.isFresh = false
        window.makeFirstResponder(self)
        setSelectedRange(NSRange(location: textStorage?.length ?? 0, length: 0))
    }

    // MARK: 版面

    override func layout() {
        isLaying = true
        super.layout()
        // 键盘头一次过来，光标在的那一行换了样子，刚排好的又作废了。
        if window != nil, bounds.width > 0, editor.settled(.page) { grab() }
        // 拖一次窗口要变几十回宽窄，都回到开始拖的地方，人自己翻过才重新记。
        if isTurning, let back = held {
            sit(at: back)
            held = back
        }
        (isLaying, isTurning) = (false, false)
        if isStale {
            isStale = false
            textLayoutManager?.textViewportLayoutController.layoutViewport()
        }
        layMarks()
    }

    /// 宽窄变了以后要翻回哪里。
    private var held: Perch?
    private var isTurning = false

    override func setFrameSize(_ size: NSSize) {
        if size.width != frame.width, frame.width > 0, window != nil { (held, isTurning, needsLayout) = (held ?? perch, true, true) }
        super.setFrameSize(size)
        fit()
    }

    func fit() {
        guard bounds.width > 0, let editor else { return }
        let page = PageStyle(skin: editor.page.skin, room: bounds.width, isCompact: false, scale: editor.zoom)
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
        if isOn { (editor.isCoding, editor.isWriting) = (false, isEditable) }
        if isOn { editor.lead(.page) }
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

    /// 打字、贴、拖、删、输入法，系统改字之前都来问这一句。
    override func shouldChangeText(inRanges ranges: [NSValue], replacementStrings strings: [String]?) -> Bool {
        editor?.admits(isComposing: hasMarkedText()) ?? true && super.shouldChangeText(inRanges: ranges, replacementStrings: strings)
    }

    override func setMarkedText(_ string: Any, selectedRange: NSRange, replacementRange: NSRange) {
        guard editor.admits(isComposing: hasMarkedText()) else { return }
        super.setMarkedText(string, selectedRange: selectedRange, replacementRange: replacementRange)
    }

    override func insertText(_ string: Any, replacementRange: NSRange) {
        if !hasMarkedText(),
           (replacementRange.location == NSNotFound || replacementRange == selectedRange()),
           let str = string as? String, str.count == 1,
           editor.handlePageTyping(str) {
            return
        }
        super.insertText(string, replacementRange: replacementRange)
    }

    override func copy(_ sender: Any?) {
        let range = selectedRange()
        super.copy(sender)
        if range.length > 0, range.upperBound <= (string as NSString).length {
            let raw = (string as NSString).substring(with: range)
            Clip.board.setString(raw, forType: NSPasteboard.PasteboardType(MarkioPasteboard.rawType))
        }
    }

    override func cut(_ sender: Any?) {
        let range = selectedRange()
        let raw = (range.length > 0 && range.upperBound <= (string as NSString).length) ? (string as NSString).substring(with: range) : nil
        super.cut(sender)
        if let raw {
            Clip.board.setString(raw, forType: NSPasteboard.PasteboardType(MarkioPasteboard.rawType))
        }
    }

    override func insertNewline(_ sender: Any?) {
        if editor.choose(.accept) { return }
        if !editor.press(.enter) { super.insertNewline(sender) }
    }

    override func deleteBackward(_ sender: Any?) {
        if !hasMarkedText(), editor.handlePageBackspace() { return }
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
        guard isEditable, editor.admits() else { return }
        let board = Clip.board
        if let files = Self.files(on: board), editor.insert(files: files) { return }
        if editor.performSmartPaste(plainOnly: false) { return }
        if let image = NSImage(pasteboard: board) { editor.insert(image: image) }
    }

    override func pasteAsPlainText(_ sender: Any?) {
        guard isEditable, editor.admits() else { return }
        _ = editor.performSmartPaste(plainOnly: true)
    }

    // MARK: 拖

    private static func files(on board: NSPasteboard) -> [URL]? {
        board.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL]
    }

    /// 图片放进正文，文档交给窗口去打开。
    override func performDragOperation(_ sender: any NSDraggingInfo) -> Bool {
        guard editor.admits() else { return false }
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

    override func accessibilitySelectedText() -> String? {
        guard let words = editor?.spoken as NSString?, NSMaxRange(selectedRange()) <= words.length else { return super.accessibilitySelectedText() }
        return words.substring(with: selectedRange())
    }

    override func accessibilityRTF(for range: NSRange) -> Data? { editor?.spoken == nil ? super.accessibilityRTF(for: range) : nil }

    /// 碰到账号块的，拖不到别的应用里去。自己这里面挪不管。
    override func draggingSession(_ session: NSDraggingSession, sourceOperationMaskFor context: NSDraggingContext) -> NSDragOperation {
        context == .outsideApplication && editor.holdsSecret(selectedRange()) ? [] : super.draggingSession(session, sourceOperationMaskFor: context)
    }

    func grab() { window?.makeFirstResponder(self) }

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

    override func scrollWheel(with event: NSEvent) {
        editor?.lead(.page)
        super.scrollWheel(with: event)
    }

    override func mouseDown(with event: NSEvent) {
        switch target(event) {
        case let .box(place): editor.check(at: place)
        // 点链接是把光标放进去改它，按着 ⌘ 才是打开。
        case let .link(goal) where event.modifierFlags.contains(.command): editor.follow(goal)
        case let .ink(target): editor.write(target)
        case let .later(target): editor.fetchPicture(target)
        case let .picture(target): editor.openPicture(target)
        default: super.mouseDown(with: event)
        }
    }

    private var hoverTracking: NSTrackingArea?
    private var hoverPreviewTask: Task<Void, Never>?
    private var hoveredGoal: Goal?
    private var lastHoveredLineStart = -1

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let hoverTracking { removeTrackingArea(hoverTracking) }
        hoverTracking = nil
        guard !isRetired else { return }
        let area = NSTrackingArea(rect: .zero, options: [.mouseMoved, .mouseEnteredAndExited, .activeInKeyWindow, .inVisibleRect], owner: self, userInfo: nil)
        addTrackingArea(area)
        hoverTracking = area
    }

    override func mouseMoved(with event: NSEvent) {
        super.mouseMoved(with: event)
        let localPoint = convert(event.locationInWindow, from: nil)
        if !editor.isLocked, editor.isDoc, editor.mode == .page,
           localPoint.y >= 0, localPoint.y <= bounds.height {
            let probe = CGPoint(x: max(textContainerOrigin.x + 4, min(localPoint.x, bounds.width - textContainerOrigin.x - 4)), y: localPoint.y)
            let charIdx = characterIndexForInsertion(at: probe)
            let ns = string as NSString
            let clamped = min(max(0, charIdx), ns.length)
            let lineStart = ns.lineRange(for: NSRange(location: clamped, length: 0)).location
            if lineStart != lastHoveredLineStart {
                lastHoveredLineStart = lineStart
                editor.hoveredBlockCharIndex = lineStart
            }
        }
        if case let .link(goal) = target(event), !goal.isExternal {
            guard hoveredGoal != goal else { return }
            hoveredGoal = goal
            hoverPreviewTask?.cancel()
            let localInScroll: CGPoint = if let scroll = enclosingScrollView {
                scroll.contentView.convert(event.locationInWindow, from: nil)
                    .applying(.init(translationX: -scroll.contentView.bounds.minX, y: -scroll.contentView.bounds.minY))
            } else {
                localPoint
            }
            hoverPreviewTask = Task { [weak self] in
                try? await Task.sleep(for: .milliseconds(400))
                guard !Task.isCancelled, let self, let preview = await self.editor.loadLinkPreview(goal: goal) else { return }
                self.editor.hoveredWikiPreview = (preview.title, preview.body, goal, localInScroll)
            }
        } else if hoveredGoal != nil {
            hoveredGoal = nil
            hoverPreviewTask?.cancel()
            if editor.hoveredWikiPreview != nil { editor.hoveredWikiPreview = nil }
        }
    }

    override func mouseExited(with event: NSEvent) {
        super.mouseExited(with: event)
        hoveredGoal = nil
        lastHoveredLineStart = -1
        hoverPreviewTask?.cancel()
        if editor?.hoveredWikiPreview != nil { editor.hoveredWikiPreview = nil }
        if editor?.hoveredBlockCharIndex != nil { editor.hoveredBlockCharIndex = nil }
    }

    override func menu(for event: NSEvent) -> NSMenu? {
        let hit = target(event)
        let localPoint = convert(event.locationInWindow, from: nil)
        let charIdx = characterIndexForInsertion(at: localPoint)
        if selectedRange().length == 0 {
            setSelectedRange(NSRange(location: min(charIdx, (string as NSString).length), length: 0))
        }
        let hasSelection = selectedRange().length > 0
        let menu = NSMenu()
        menu.autoenablesItems = false

        func item(_ title: String, action: Selector, key: String = "", mask: NSEvent.ModifierFlags = [.command], represented: Any? = nil, enabled: Bool = true) -> NSMenuItem {
            let m = NSMenuItem(title: title, action: action, keyEquivalent: key)
            if !key.isEmpty { m.keyEquivalentModifierMask = mask }
            m.target = self
            m.representedObject = represented
            m.isEnabled = enabled
            return m
        }

        // 1) 光标所在对象的专属上下文操作（链接 / 图片 / 表格 / 代码块 / 标题）
        if case let .link(goal) = hit {
            let linkObj = editor.linkNode(at: charIdx)
            menu.addItem(item("打开链接", action: #selector(openGoal), represented: goal))
            menu.addItem(item("拷贝地址", action: #selector(copyGoalAddress), represented: goal.target))
            if !editor.isLocked, let linkObj {
                menu.addItem(item("改链接…", action: #selector(editLinkItem(_:)), represented: linkObj))
                menu.addItem(item("去掉链接", action: #selector(unlinkItem(_:)), represented: linkObj))
            }
            menu.addItem(.separator())
        } else if case let .later(picTarget) = hit {
            insertPictureMenuItems(for: picTarget, isLater: true, into: menu)
        } else if case let .picture(picTarget) = hit {
            insertPictureMenuItems(for: picTarget, isLater: false, into: menu)
        }

        if !editor.isLocked, editor.currentTableLocation() != nil {
            let tableMenu = NSMenu(title: "表格")
            let addItems: [(String, Selector)] = [
                ("上面加一行", #selector(tableRowAbove)),
                ("下面加一行", #selector(tableRowBelow)),
                ("左边加一列", #selector(tableColLeft)),
                ("右边加一列", #selector(tableColRight)),
                ("左对齐", #selector(tableAlignLeft)),
                ("居中", #selector(tableAlignCenter)),
                ("右对齐", #selector(tableAlignRight)),
                ("删掉这一行", #selector(tableRemoveRow)),
                ("删掉这一列", #selector(tableRemoveCol)),
            ]
            for (title, sel) in addItems {
                tableMenu.addItem(item(title, action: sel))
            }
            let holder = NSMenuItem(title: "表格", action: nil, keyEquivalent: "")
            holder.submenu = tableMenu
            menu.addItem(holder)
            menu.addItem(.separator())
        }

        let analyzedBlocks = editor.isDoc ? analyze(editor.draft.text) : nil
        if let cb = analyzedBlocks?.blocks.first(where: { $0.kind == .code && charIdx >= $0.range.lowerBound && charIdx <= $0.range.upperBound }) {
            menu.addItem(item("拷贝代码块", action: #selector(ctxCopyCodeBlock(_:)), represented: cb.range.lowerBound))
            if !editor.isLocked {
                let langMenu = NSMenu(title: "代码语言")
                for lang in ["swift", "kotlin", "csharp", "go", "python", "javascript", "typescript", "bash", "json", "sql", "html", "css", "markdown", ""] {
                    langMenu.addItem(item(lang.isEmpty ? "纯文本" : lang, action: #selector(ctxChangeCodeLang(_:)), represented: (cb.range.lowerBound, lang)))
                }
                let holder = NSMenuItem(title: "代码语言", action: nil, keyEquivalent: "")
                holder.submenu = langMenu
                menu.addItem(holder)
                menu.addItem(item("删除整块代码", action: #selector(ctxDeleteBlock(_:)), represented: cb.range.lowerBound))
            }
            menu.addItem(.separator())
        }

        if !editor.isLocked, !editor.card.isLoose,
           let headings = analyzedBlocks?.headings,
           let hIdx = headings.firstIndex(where: { charIdx >= $0.range.lowerBound && charIdx <= $0.range.upperBound }) {
            menu.addItem(item("改标题，链接跟着改…", action: #selector(ctxRetitleHeading(_:)), represented: hIdx))
            menu.addItem(.separator())
        }

        // 2) AI 助手选区与续写入口
        if let help = editor.helpMenu {
            menu.addItem(help)
            menu.addItem(.separator())
        }

        // 3) 剪贴板与多格式复制
        if !editor.isLocked {
            menu.addItem(item("剪切", action: #selector(cut(_:)), key: "x", enabled: hasSelection))
        }
        menu.addItem(item("拷贝", action: #selector(copy(_:)), key: "c", enabled: hasSelection))
        if editor.isDoc {
            let copyAsMenu = NSMenu(title: "拷成")
            for fmt in CopyFormat.allCases {
                copyAsMenu.addItem(item(fmt.menuTitle, action: #selector(ctxCopyAsFormat(_:)), represented: fmt))
            }
            let copyAsHolder = NSMenuItem(title: "拷成", action: nil, keyEquivalent: "")
            copyAsHolder.submenu = copyAsMenu
            menu.addItem(copyAsHolder)
        }
        if !editor.isLocked {
            menu.addItem(item("粘贴", action: #selector(paste(_:)), key: "v"))
            menu.addItem(item("只贴纯文字", action: #selector(pasteAsPlainText(_:)), key: "v", mask: [.command, .shift]))
        }
        menu.addItem(item("全选", action: #selector(selectAll(_:)), key: "a"))

        // 4) Typora 式就地排版、段落转换、块插入与块级移动
        if !editor.isLocked, editor.isDoc {
            menu.addItem(.separator())

            let styleMenu = NSMenu(title: "样式")
            for fmt in FormatItem.words {
                styleMenu.addItem(item(fmt.name, action: #selector(ctxApplyFormatItem(_:)), represented: fmt))
            }
            styleMenu.addItem(.separator())
            styleMenu.addItem(item("中英文之间加空格", action: #selector(ctxApplyCjkSpacing)))
            let styleHolder = NSMenuItem(title: "样式", action: nil, keyEquivalent: "")
            styleHolder.submenu = styleMenu
            menu.addItem(styleHolder)

            let paraMenu = NSMenu(title: "段落")
            for conv in Editor.BlockConversion.allCases {
                paraMenu.addItem(item(conv.rawValue, action: #selector(ctxConvertBlock(_:)), represented: (charIdx, conv)))
            }
            let paraHolder = NSMenuItem(title: "段落", action: nil, keyEquivalent: "")
            paraHolder.submenu = paraMenu
            menu.addItem(paraHolder)

            let insertMenu = NSMenu(title: "插入")
            insertMenu.addItem(item("表格…", action: #selector(ctxShowTableGrid)))
            insertMenu.addItem(item("图片…", action: #selector(ctxPickPicture)))
            insertMenu.addItem(.separator())
            for ins in FormatItem.inserts where ins.name != "表格" {
                insertMenu.addItem(item(ins.name, action: #selector(ctxApplyFormatItem(_:)), represented: ins))
            }
            let insertHolder = NSMenuItem(title: "插入", action: nil, keyEquivalent: "")
            insertHolder.submenu = insertMenu
            menu.addItem(insertHolder)

            let blockMenu = NSMenu(title: "这一段")
            blockMenu.addItem(item("上移一段", action: #selector(ctxMoveBlockUp(_:)), represented: charIdx))
            blockMenu.addItem(item("下移一段", action: #selector(ctxMoveBlockDown(_:)), represented: charIdx))
            blockMenu.addItem(item("再来一份", action: #selector(ctxDuplicateBlock(_:)), represented: charIdx))
            blockMenu.addItem(item("拷贝段落双链", action: #selector(ctxCopyBlockLink(_:)), represented: charIdx))
            blockMenu.addItem(.separator())
            blockMenu.addItem(item("删除整段", action: #selector(ctxDeleteBlock(_:)), represented: charIdx))
            let blockHolder = NSMenuItem(title: "这一段", action: nil, keyEquivalent: "")
            blockHolder.submenu = blockMenu
            menu.addItem(blockHolder)
        }

        // 5) 篇级快捷动作（查找 / 大纲 / 公开与发布）
        menu.addItem(.separator())
        menu.addItem(item("查找…", action: #selector(ctxOpenFind), key: "f"))
        if editor.isDoc {
            menu.addItem(item("大纲和链接", action: #selector(ctxToggleOutline)))
            if !editor.card.isLoose, editor.model.serverSite(for: editor.card.place) != nil {
                menu.addItem(item("公开到网站…", action: #selector(ctxPublishToServer)))
            }
            menu.addItem(item("发布预览…", action: #selector(ctxOpenPublishPreview)))
        }
        return menu
    }

    private func insertPictureMenuItems(for picTarget: String, isLater: Bool, into menu: NSMenu?) {
        var idx = 0
        if RemoteImageGate.isRemote(picTarget) {
            if isLater {
                let loadOnce = NSMenuItem(title: "加载这张图", action: #selector(loadRemotePictureOnce(_:)), keyEquivalent: "")
                loadOnce.target = self
                loadOnce.representedObject = picTarget
                menu?.insertItem(loadOnce, at: idx); idx += 1
            }
            if !RemoteImageGate.isAllowed(picTarget) {
                let allowSite = NSMenuItem(title: "这个网站都加载", action: #selector(allowRemotePictureSite(_:)), keyEquivalent: "")
                allowSite.target = self
                allowSite.representedObject = picTarget
                menu?.insertItem(allowSite, at: idx); idx += 1
            }
        } else {
            let saveItem = NSMenuItem(title: "另存一份…", action: #selector(savePictureAs(_:)), keyEquivalent: "")
            saveItem.target = self
            saveItem.representedObject = picTarget
            menu?.insertItem(saveItem, at: idx); idx += 1

            if !editor.isLocked {
                let replaceItem = NSMenuItem(title: "换一张…", action: #selector(replacePictureWithNew(_:)), keyEquivalent: "")
                replaceItem.target = self
                replaceItem.representedObject = picTarget
                menu?.insertItem(replaceItem, at: idx); idx += 1
            }

            let revealItem = NSMenuItem(title: "在访达中显示", action: #selector(revealPictureFile(_:)), keyEquivalent: "")
            revealItem.target = self
            revealItem.representedObject = picTarget
            menu?.insertItem(revealItem, at: idx); idx += 1
        }

        if !editor.isLocked {
            let widthMenu = NSMenu(title: "图片宽度")
            for (title, w) in [("小（240）", 240 as Int?), ("中（360）", 360), ("宽（520）", 520), ("原始宽度", nil)] {
                let wi = NSMenuItem(title: title, action: #selector(changePicWidth(_:)), keyEquivalent: "")
                wi.target = self
                wi.representedObject = (picTarget, w)
                widthMenu.addItem(wi)
            }
            let widthHolder = NSMenuItem(title: "图片宽度", action: nil, keyEquivalent: "")
            widthHolder.submenu = widthMenu
            menu?.insertItem(widthHolder, at: idx); idx += 1
        }
        menu?.insertItem(.separator(), at: idx)
    }

    @objc private func openGoal(_ item: NSMenuItem) {
        if let goal = item.representedObject as? Goal { editor.follow(goal) }
    }

    @objc private func copyGoalAddress(_ item: NSMenuItem) {
        if let s = item.representedObject as? String { Clipboard.put(s) }
    }

    @objc private func editLinkItem(_ item: NSMenuItem) {
        if let link = item.representedObject as? MarkioText.Link { editor.editingLink = link }
    }

    @objc private func unlinkItem(_ item: NSMenuItem) {
        if let link = item.representedObject as? MarkioText.Link { editor.removeLinkShell(link) }
    }

    @objc private func loadRemotePictureOnce(_ item: NSMenuItem) {
        if let t = item.representedObject as? String { editor.fetchPicture(t) }
    }

    @objc private func allowRemotePictureSite(_ item: NSMenuItem) {
        if let t = item.representedObject as? String { editor.pictures.allowRemoteDomain(of: t) }
    }

    @objc private func savePictureAs(_ item: NSMenuItem) {
        if let t = item.representedObject as? String { editor.savePictureCopy(target: t) }
    }

    @objc private func replacePictureWithNew(_ item: NSMenuItem) {
        if let t = item.representedObject as? String { editor.replacePictureFile(target: t) }
    }

    @objc private func revealPictureFile(_ item: NSMenuItem) {
        if let t = item.representedObject as? String { editor.revealPictureInFinder(target: t) }
    }

    @objc private func changePicWidth(_ item: NSMenuItem) {
        if let pair = item.representedObject as? (String, Int?) {
            editor.setPictureWidth(target: pair.0, width: pair.1)
        }
    }

    @objc private func tableRowAbove() { _ = editor.applyTable(.insertRow(.above)) }
    @objc private func tableRowBelow() { _ = editor.applyTable(.insertRow(.below)) }
    @objc private func tableColLeft() { _ = editor.applyTable(.insertColumn(.left)) }
    @objc private func tableColRight() { _ = editor.applyTable(.insertColumn(.right)) }
    @objc private func tableAlignLeft() { _ = editor.applyTable(.align(.left)) }
    @objc private func tableAlignCenter() { _ = editor.applyTable(.align(.center)) }
    @objc private func tableAlignRight() { _ = editor.applyTable(.align(.right)) }
    @objc private func tableRemoveRow() { _ = editor.applyTable(.removeRow) }
    @objc private func tableRemoveCol() { _ = editor.applyTable(.removeColumn) }

    @objc private func ctxApplyFormatItem(_ item: NSMenuItem) {
        if let fmt = item.representedObject as? FormatItem { editor.tap(fmt) }
    }

    @objc private func ctxApplyCjkSpacing() { editor.applyCjkSpacing() }
    @objc private func ctxShowTableGrid() { editor.showsTableGrid = true }
    @objc private func ctxPickPicture() { editor.add(.picture) }
    @objc private func ctxOpenFind() { editor.finding.take(.find) }
    @objc private func ctxToggleOutline() { editor.model.toggleOutline(isNarrow: false) }
    @objc private func ctxPublishToServer() { editor.model.serverNotePublishDoc = editor.doc }
    @objc private func ctxOpenPublishPreview() { editor.model.publishingDoc = editor.doc }

    @objc private func ctxCopyAsFormat(_ item: NSMenuItem) {
        if let fmt = item.representedObject as? CopyFormat {
            Task { await ShareAndSystemExport.copy(editor, as: fmt) }
        }
    }

    @objc private func ctxConvertBlock(_ item: NSMenuItem) {
        if let (offset, conv) = item.representedObject as? (Int, Editor.BlockConversion) {
            editor.convertParagraphBlock(at: offset, to: conv)
        }
    }

    @objc private func ctxMoveBlockUp(_ item: NSMenuItem) {
        if let offset = item.representedObject as? Int { editor.moveParagraphBlock(at: offset, up: true) }
    }

    @objc private func ctxMoveBlockDown(_ item: NSMenuItem) {
        if let offset = item.representedObject as? Int { editor.moveParagraphBlock(at: offset, up: false) }
    }

    @objc private func ctxDuplicateBlock(_ item: NSMenuItem) {
        if let offset = item.representedObject as? Int { editor.duplicateParagraphBlock(at: offset) }
    }

    @objc private func ctxCopyBlockLink(_ item: NSMenuItem) {
        if let offset = item.representedObject as? Int { editor.copyBlockLink(at: offset) }
    }

    @objc private func ctxDeleteBlock(_ item: NSMenuItem) {
        if let offset = item.representedObject as? Int { editor.deleteParagraphBlock(at: offset) }
    }

    @objc private func ctxCopyCodeBlock(_ item: NSMenuItem) {
        if let offset = item.representedObject as? Int { editor.copyCodeBlock(at: offset) }
    }

    @objc private func ctxChangeCodeLang(_ item: NSMenuItem) {
        if let (offset, lang) = item.representedObject as? (Int, String) {
            editor.changeCodeBlockLanguage(at: offset, to: lang)
        }
    }

    @objc private func ctxRetitleHeading(_ item: NSMenuItem) {
        if let idx = item.representedObject as? Int {
            editor.model.retitle(editor, at: idx)
        }
    }
}

extension NSTextView {
    /// 拼音还没选定的，照打出来的字母留下。
    func settleMarked() {
        guard hasMarkedText() else { return }
        insertText((string as NSString).substring(with: markedRange()), replacementRange: NSRange(location: NSNotFound, length: 0))
        inputContext?.discardMarkedText()
    }
}

extension PageView: NSTextViewDelegate {
    func textDidChange(_ notification: Notification) { editor.textChanged() }
    func textViewDidChangeSelection(_ notification: Notification) { editor.selectionChanged() }
    func undoManager(for view: NSTextView) -> UndoManager? { editor.undoManager }
    func textView(_ view: NSTextView, writingToolsIgnoredRangesInEnclosingRange range: NSRange) -> [NSValue] { editor.secrets.map { NSValue(range: NSRange($0)) } }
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

    private var sheet: NSScrollView {
        let sheet = editor.sheet ?? PageView.make(editor)
        editor.sheet = sheet
        return sheet
    }

    func makeNSView(context: Context) -> Holder<NSScrollView> { Holder(sheet) }

    func updateNSView(_ holder: Holder<NSScrollView>, context: Context) {
        holder.put(sheet)
        let scroll = holder.sheet
        (scroll as? OverlayScrollView)?.applyScrollerTint(skin.platformColor(.ink3))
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
