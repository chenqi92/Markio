import MarkioCore
import Observation
import SwiftUI

/// 编辑器要靠文本视图做的几件事。iOS 和 macOS 各实现一份。
@MainActor
protocol EditorSurface: AnyObject {
    var words: NSTextStorage { get }
    var selection: NSRange { get }
    /// 输入法里还没定下来的字。这时候不能动文字，也不能重新涂。
    var isComposing: Bool { get }
    /// 改文字。`select` 是改完以后选中哪里，空的就不动选区。
    func rewrite(select: NSRange?, _ change: (NSTextStorage) -> Void)
    /// 只换样子，不动文字。
    func restyle(_ change: (NSTextStorage) -> Void)
    func setTyping(_ attributes: [NSAttributedString.Key: Any])
    func show(_ range: NSRange)
}

/// 一篇正开着的文档。文字以核心里的那一份为准，屏幕上改了什么就告诉它，它说怎么涂就怎么涂。
@MainActor @Observable
final class Editor: NSObject {
    let library: Library
    let draft: DocDraft
    let place: String
    private(set) var canUndo = false
    private(set) var canRedo = false
    /// 改动已经写到原件那边了。
    private(set) var isWrittenBack = true
    private(set) var path: String

    @ObservationIgnored let pictures: Pictures
    @ObservationIgnored let undoManager = CoreUndo()
    @ObservationIgnored private(set) var page: PageStyle
    @ObservationIgnored weak var surface: (any EditorSurface)? { didSet { load() } }
    /// 点了链接。
    @ObservationIgnored var follow: (Goal) -> Void = { _ in }
    /// 点了一张手写，要接着写。
    @ObservationIgnored var write: (String) -> Void = { _ in }

    @ObservationIgnored private let brush: DraftBrush
    @ObservationIgnored private var revision: UInt64 = 0
    /// 屏幕上涂的是哪一次。
    @ObservationIgnored private var ticket: UInt64 = 0
    /// 正在照核心说的改，不用再报给它。
    @ObservationIgnored private var isOwn = false
    @ObservationIgnored private var pending: Pending?
    /// 光标在放不下的表格里，那一行露着原文。
    @ObservationIgnored private var openRow: Int?
    @ObservationIgnored private var saving: Task<Void, Never>?
    @ObservationIgnored private var ear: UUID?

    /// 屏幕上改过、还没告诉核心的一段：核心手里的 `old` 现在是 `new`。
    private struct Pending { var old, new: Range<Int> }

    init(library: Library, draft: DocDraft, place: String, page: PageStyle) {
        self.library = library
        self.draft = draft
        self.place = place
        self.page = page
        brush = draft.brush()
        path = draft.path()
        pictures = Pictures(core: library.core, doc: draft.id(), place: place)
        super.init()
        undoManager.isAble = { [draft] in $0 ? draft.canRedo() : draft.canUndo() }
        undoManager.go = { [weak self] in self?.step(redo: $0) }
        pictures.onArrive = { [weak self] in self?.fitPicture($0) }
        ear = library.listen(draft.id()) { [weak self] in self?.takeIn() }
        refreshState()
    }

    /// 关掉之前把最后几个字存好。
    func close() async {
        settle()
        saving?.cancel()
        await save()
        if let ear { library.unlisten(draft.id(), ear) }
        ear = nil
    }

    private var styler: Styler { Styler(page: page) { [pictures, page] in pictures.picture($0, width: page.width) } }

    // MARK: 从头摆好

    private func load() {
        guard let surface else { return }
        let fresh = draft.text()
        (revision, ticket, pending) = (fresh.revision, 0, nil)
        isOwn = true
        surface.rewrite(select: NSRange(location: 0, length: 0)) { text in
            text.replaceCharacters(in: NSRange(location: 0, length: text.length), with: fresh.text)
        }
        isOwn = false
        repaint()
    }

    /// 窗口宽窄、字号、主题变了，整篇重排。
    func use(_ page: PageStyle) {
        guard page != self.page else { return }
        self.page = page
        ticket = 0
        repaint()
    }

    func use(_ skin: Skin) {
        if skin != page.skin { use(page.with(skin)) }
    }

    // MARK: 屏幕上改了什么

    /// 系统改完文字就来说一声。连着几处合成一段。
    func heard(edited: NSRange, delta: Int) {
        guard !isOwn else { return }
        let now = edited.location..<NSMaxRange(edited), before = edited.location..<(NSMaxRange(edited) - delta)
        guard let last = pending else { return pending = Pending(old: before, new: now) }
        let start = min(last.new.lowerBound, before.lowerBound), end = max(last.new.upperBound, before.upperBound)
        pending = Pending(old: start..<last.old.upperBound + end - last.new.upperBound, new: start..<end + delta)
    }

    func textChanged() {
        settle()
        repaint()
        scheduleSave()
    }

    func selectionChanged() {
        guard !isOwn else { return }
        guard pending != nil else { return repaint() }
        // 输入法取消了，文字变了却没有再来说一声。等系统把手头的事做完再收。
        Task { if pending != nil { textChanged() } }
    }

    /// 把攒着的改动告诉核心。输入法还没定下来就先等着。
    private func settle() {
        guard let surface, let change = pending, !surface.isComposing else { return }
        pending = nil
        let text = (surface.words.string as NSString).substring(with: NSRange(change.new))
        do {
            revision = try draft.edit(
                revision: revision, start: UInt32(change.old.lowerBound), end: UInt32(change.old.upperBound), text: text
            )
        } catch {
            // 对不上了：别的窗口也开着这一篇。照核心里的重来。
            load()
        }
    }

    // MARK: 核心让改什么

    /// 回车、退格、加粗这一类。返回假就照系统平常的来。`place` 说的是别处而不是光标那里。
    @discardableResult
    func press(_ key: DraftKey, at place: NSRange? = nil) -> Bool {
        settle()
        guard let surface, !surface.isComposing, pending == nil else { return false }
        let select = TextSpan(place ?? surface.selection)
        guard var change = try? draft.press(revision: revision, key: key, select: select) else { return false }
        if place != nil { change.select = nil }
        apply(change)
        scheduleSave()
        return true
    }

    private func step(redo: Bool) {
        settle()
        guard surface?.isComposing == false, let change = redo ? draft.redo() : draft.undo() else { return }
        apply(change)
        if let range = change.select.map(NSRange.init) { surface?.show(range) }
        scheduleSave()
    }

    /// 别处改过这一篇，并进来。输入法还没定下来就等定下来再说。
    private func takeIn() {
        settle()
        guard surface?.isComposing == false, pending == nil else { return }
        pictures.forget()
        if let change = draft.takeIn() { apply(change) }
        refreshState()
    }

    /// 放回旧版本。
    func replace(with text: String) {
        settle()
        guard let change = draft.replace(text: text) else { return }
        apply(change)
        scheduleSave()
    }

    private func apply(_ change: DraftChange) {
        guard let surface else { return }
        // 从后往前排的，挨个改过去位置不会错。没说选中哪里，光标就跟着原来的字走。
        let select = change.select.map(NSRange.init) ?? change.edits.reduce(surface.selection) { $0.following($1) }
        isOwn = true
        surface.rewrite(select: select) { text in
            for edit in change.edits { text.replaceCharacters(in: NSRange(Int(edit.start)..<Int(edit.end)), with: edit.text) }
        }
        isOwn = false
        revision = change.revision
        repaint()
        refreshState()
    }

    // MARK: 涂

    private func repaint() {
        guard let surface, !surface.isComposing, pending == nil else { return }
        let select = surface.selection
        let paint = brush.paint(applied: ticket, select: TextSpan(select))
        guard paint.revision == revision else { return }
        let isWhole = ticket == 0
        ticket = paint.ticket
        let row = (surface.words.string as NSString).lineRange(for: NSRange(location: min(select.location, surface.words.length), length: 0)).location
        surface.restyle { text in
            if isWhole { text.setAttributes(plain, range: NSRange(location: 0, length: text.length)) }
            styler.lay(paint.lines, into: text, caret: select)
            if row != openRow {
                for place in [openRow, row].compactMap(\.self) { styler.reopen(tableAt: place, in: text, caret: select) }
            }
        }
        openRow = row
        surface.setTyping(typing(at: select.location))
    }

    private var plain: [NSAttributedString.Key: Any] {
        let shape = NSMutableParagraphStyle()
        (shape.minimumLineHeight, shape.maximumLineHeight) = (page.lineHeight, page.lineHeight)
        return [
            .font: page.text(page.size), .foregroundColor: page.skin.platformColor(.ink), .paragraphStyle: shape,
            .kern: page.skin.type.tracking * page.size,
        ]
    }

    /// 接着往下打的字是什么样子：照这一行的来，不照旁边收起来的标记来。
    private func typing(at place: Int) -> [NSAttributedString.Key: Any] {
        guard let text = surface?.words, text.length > 0 else { return plain }
        let line = (text.string as NSString).lineRange(for: NSRange(location: min(place, text.length), length: 0))
        guard line.length > 0, let look = look(at: line.location) else { return plain }
        var attributes = plain
        (attributes[.font], attributes[.foregroundColor]) = (look.font, look.ink)
        attributes[.paragraphStyle] = text.attribute(.paragraphStyle, at: line.location, effectiveRange: nil)
        attributes[.look] = look
        return attributes
    }

    func look(at place: Int) -> LineLook? {
        guard let text = surface?.words, place >= 0, place < text.length else { return nil }
        return text.attribute(.look, at: place, effectiveRange: nil) as? LineLook
    }

    func goal(at place: Int) -> Goal? {
        guard let text = surface?.words, place >= 0, place < text.length else { return nil }
        return text.attribute(.goal, at: place, effectiveRange: nil) as? Goal
    }

    /// 图取来了，用到它的那几行照真正的大小重排。
    private func fitPicture(_ target: String) {
        guard let surface else { return }
        surface.restyle { text in
            text.enumerateAttribute(.look, in: NSRange(location: 0, length: text.length)) { value, range, _ in
                guard let look = value as? LineLook, look.picture?.target == target else { return }
                text.addAttribute(.look, value: styler.fit(look), range: range)
            }
        }
    }

    // MARK: 图和手写

    /// 附件放在这一篇旁边的“附件”里，引用照相对路径写，换别的软件打开也看得到。
    func insert(image: PlatformImage) {
        guard let (name, bytes) = image.file else { return }
        Task {
            await library.attempt {
                let path = try await library.core.attach(place: place, folder: beside("附件"), name: name, bytes: bytes)
                press(.insert(block: try library.core.embed(from: draft.id(), path: path)))
            }
        }
    }

    private func beside(_ folder: String) -> String {
        let parts = path.split(separator: "/").dropLast().map(String.init) + [folder]
        return parts.joined(separator: "/")
    }

    // MARK: 存

    private func scheduleSave() {
        refreshState()
        saving?.cancel()
        saving = Task {
            try? await Task.sleep(for: .milliseconds(800))
            if !Task.isCancelled { await save() }
        }
    }

    func save() async {
        settle()
        await library.attempt {
            // 磁盘上有别处来的新内容，先并进来再存。输入法还没定下来就等下一次。
            while try await draft.save() == .takeInFirst {
                guard surface?.isComposing != true else { return scheduleSave() }
                takeIn()
            }
        }
        refreshState()
    }

    func refreshState() {
        (canUndo, canRedo) = (draft.canUndo(), draft.canRedo())
        isWrittenBack = !draft.isDirty() && (try? draft.isWrittenBack()) ?? false
        path = draft.path()
    }
}

// MARK: 排版的时候系统来问

extension Editor: @preconcurrency NSTextStorageDelegate, @preconcurrency NSTextLayoutManagerDelegate {
    #if os(macOS)
    typealias EditActions = NSTextStorageEditActions
    #else
    typealias EditActions = NSTextStorage.EditActions
    #endif

    func textStorage(_ text: NSTextStorage, didProcessEditing actions: EditActions, range: NSRange, changeInLength delta: Int) {
        if actions.contains(.editedCharacters) { heard(edited: range, delta: delta) }
    }

    func textLayoutManager(
        _ manager: NSTextLayoutManager, textLayoutFragmentFor place: any NSTextLocation, in element: NSTextElement
    ) -> NSTextLayoutFragment {
        guard let words = (element as? NSTextParagraph)?.attributedString, words.length > 0,
              let look = words.attribute(.look, at: 0, effectiveRange: nil) as? LineLook
        else { return NSTextLayoutFragment(textElement: element, range: element.elementRange) }
        return LineFragment(element, look: look, page: page, sight: look.picture.flatMap { pictures.sight($0.target) })
    }
}

extension NSRange {
    init(_ span: TextSpan) { self.init(location: Int(span.start), length: Int(span.end - span.start)) }

    /// 前面的字多了少了，选区跟着挪；选中的字被换掉了，就停在换过的后面。
    func following(_ edit: TextEdit) -> NSRange {
        let (start, end) = (Int(edit.start), Int(edit.end)), grown = edit.text.utf16.count - (end - start)
        let move = { (place: Int) in place <= start ? place : place >= end ? place + grown : start + edit.text.utf16.count }
        let (from, to) = (move(location), move(NSMaxRange(self)))
        return NSRange(location: from, length: to - from)
    }
}

extension TextSpan {
    init(_ range: NSRange) { self.init(start: UInt32(range.location), end: UInt32(NSMaxRange(range))) }
}

extension PageStyle: Equatable {
    static func == (a: PageStyle, b: PageStyle) -> Bool {
        a.skin == b.skin && a.size == b.size && a.width == b.width && a.margin == b.margin && a.isCompact == b.isCompact
    }
}
