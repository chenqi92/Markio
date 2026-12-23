import MarkioLibrary
import MarkioText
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
    /// 翻到这里。`atTop` 是要它正好在最上面，不然看得见就不动。
    func show(_ range: NSRange, atTop: Bool)
}

/// 一篇正开着的文档。文字以 `draft` 为准，屏幕上改了什么就告诉它，它说怎么涂就怎么涂。
@MainActor @Observable
final class Editor: NSObject {
    let model: AppModel
    let doc: DocID
    private(set) var card: DocCard
    private(set) var canUndo = false
    private(set) var canRedo = false
    /// 改动已经存进文件了。
    private(set) var isSaved = true
    /// 正在写，键盘或者笔在这里。
    var isWriting = false { didSet { if isWriting != oldValue { repaint() } } }
    private(set) var headings: [Heading] = []
    /// 光标前面打了 `[[`，后面跟着写了什么。
    private(set) var linking: String?
    private(set) var count = 0

    @ObservationIgnored let draft: Draft
    @ObservationIgnored let pictures: Pictures
    @ObservationIgnored let undoManager = DraftUndo()
    @ObservationIgnored private(set) var page: PageStyle
    @ObservationIgnored weak var surface: (any EditorSurface)? { didSet { load() } }
    #if os(iOS)
    /// 正开着的那张纸。界面换了一层，把它原样搬过去。
    @ObservationIgnored var sheet: PageView?
    #endif
    /// 刚新建的，纸一铺好就把光标放到最后。
    @ObservationIgnored var isFresh: Bool
    /// 点了链接。
    @ObservationIgnored var follow: (Goal) -> Void = { _ in }
    /// 点了一张手写，要接着写。
    @ObservationIgnored var write: (String) -> Void = { _ in }

    /// 磁盘上的是哪一版，它的文字是什么。别处改过时，拿它当两边的起点。
    @ObservationIgnored private var saved: (text: String, version: String)
    /// 屏幕上涂的是哪一次。
    @ObservationIgnored private var ticket = 0
    /// 正在照 `draft` 说的改，不用再报给它。
    @ObservationIgnored private var isOwn = false
    @ObservationIgnored private var pending: Pending?
    /// 光标在放不下的表格里，那一行露着原文。
    @ObservationIgnored private var openAt = Editor.nowhere
    /// 刚打的字到哪里为止，和正在写的那个 `[[` 在哪里。
    @ObservationIgnored private var typedAt = -1
    @ObservationIgnored private var linkAt: Int?
    @ObservationIgnored private var saving: Task<Void, Never>?
    @ObservationIgnored private var writing: Task<Void, Never>?
    @ObservationIgnored private var outlining: Task<Void, Never>?
    @ObservationIgnored private var ear: UUID?
    @ObservationIgnored private var fonts = 0

    /// 屏幕上改过、还没告诉 `draft` 的一段：它手里的 `old` 现在是 `new`。
    private struct Pending { var old, new: Range<Int> }

    init(model: AppModel, opened: OpenedDoc, page: PageStyle) {
        self.model = model
        self.page = page
        (doc, card) = (opened.card.id, opened.card)
        draft = Draft(opened.text)
        saved = (opened.text, opened.version)
        pictures = Pictures(library: model.library, card: opened.card)
        isFresh = model.fresh == opened.card.id
        model.fresh = nil
        super.init()
        undoManager.isAble = { [draft] in $0 ? draft.canRedo : draft.canUndo }
        undoManager.go = { [weak self] in self?.step(redo: $0) }
        pictures.onArrive = { [weak self] in self?.fitPicture($0) }
        ear = model.listen(doc) { [weak self] in Task { await self?.catchUp() } }
        refreshState()
    }

    /// 关掉之前把最后几个字存好。
    func close() async {
        saving?.cancel()
        await save()
        if saved.text == draft.text { await model.tidy(doc) }
        if let ear { model.unlisten(doc, ear) }
        ear = nil
        #if os(iOS)
        sheet = nil
        #endif
    }

    private var styler: Styler { Styler(page: page) { [pictures, page] in pictures.picture($0, width: page.width) } }

    // MARK: 从头摆好

    private func load() {
        guard let surface else { return }
        (ticket, pending) = (0, nil)
        isOwn = true
        surface.rewrite(select: NSRange(location: 0, length: 0)) { text in
            text.replaceCharacters(in: NSRange(location: 0, length: text.length), with: draft.text)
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

    func use(_ skin: Skin, fonts: Int) {
        guard skin != page.skin || fonts != self.fonts else { return }
        self.fonts = fonts
        page = page.with(skin)
        ticket = 0
        repaint()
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

    /// 把攒着的改动告诉 `draft`。输入法还没定下来就先等着。
    private func settle() {
        guard let surface, let change = pending, !surface.isComposing else { return }
        pending = nil
        let text = (surface.words.string as NSString).substring(with: NSRange(change.new))
        draft.edit(change.old, with: text)
        typedAt = change.new.upperBound
        openAt = moved(openAt, change.old, change.new.count)
    }

    // MARK: 让屏幕改什么

    /// 回车、退格、加粗这一类。返回假就照系统平常的来。`place` 说的是别处而不是光标那里。
    @discardableResult
    func press(_ key: TextKey, at place: NSRange? = nil) -> Bool {
        settle()
        guard let surface, !surface.isComposing, pending == nil else { return false }
        guard var change = draft.press(key, select: Range(place ?? surface.selection)!) else { return false }
        if place != nil { change.select = nil }
        apply(change)
        scheduleSave()
        return true
    }

    private func step(redo: Bool) {
        settle()
        guard surface?.isComposing == false, let change = redo ? draft.redo() : draft.undo() else { return }
        apply(change)
        if let range = change.select { surface?.show(NSRange(range), atTop: false) }
        scheduleSave()
    }

    /// 放回旧版本。
    func replace(with text: String) {
        settle()
        guard let change = draft.replace(with: text) else { return }
        apply(change)
        scheduleSave()
    }

    /// 把正打着的 `[[…` 换成连到这一篇的链接。
    func link(to card: DocCard) {
        guard let surface, let linking, !surface.isComposing else { return }
        let end = surface.selection.location, start = end - linking.utf16.count
        let rest = (surface.words.string as NSString).substring(from: end).hasPrefix("]]") ? 2 : 0
        let file = card.path.split(separator: "/").last.map(String.init) ?? card.path
        let text = (file.hasSuffix(".md") ? String(file.dropLast(3)) : file) + "]]"
        apply(TextChange(edits: [TextEdit(range: start..<end + rest, text: text)], select: start + text.utf16.count..<start + text.utf16.count), isFresh: true)
        scheduleSave()
    }

    /// 刚打的字才问要连哪一篇；光标路过写好的链接、在代码里写 `[[`，都不问。
    private func noteLinking() {
        guard let surface else { return }
        let words = surface.words.string as NSString, end = surface.selection.location
        var open: Int?
        if surface.selection.length == 0, isWriting {
            let line = words.lineRange(for: NSRange(location: end, length: 0)).location
            let isPlain = switch look(at: line)?.block {
            case .code, .credential, .front: false
            default: true
            }
            if isPlain { open = opened(words, line..<end) }
        }
        linkAt = end == typedAt || open == linkAt ? open : nil
        let now = linkAt.map { words.substring(with: NSRange(location: $0 + 2, length: end - $0 - 2)) }
        if now != linking { linking = now }
    }

    /// 光标前面还没收尾的 `[[` 在哪里。
    private func opened(_ words: NSString, _ before: Range<Int>) -> Int? {
        let at = words.range(of: "[[", options: .backwards, range: NSRange(before)).location
        guard at != NSNotFound, before.upperBound - at <= 42 else { return nil }
        let stop = words.rangeOfCharacter(from: CharacterSet(charactersIn: "]|"), range: NSRange(location: at + 2, length: before.upperBound - at - 2))
        return stop.location == NSNotFound ? at : nil
    }

    func reveal(heading anchor: String?) {
        guard let anchor, let at = Links.heading(anchor, in: headings) else { return }
        reveal(headings[at])
    }

    func reveal(_ heading: Heading) { reveal(heading.range.lowerBound..<heading.range.lowerBound, atTop: true) }

    /// 翻到这一处，光标也过去。
    func reveal(_ range: Range<Int>, atTop: Bool = false) {
        guard let surface, range.upperBound <= surface.words.length else { return }
        surface.rewrite(select: NSRange(location: range.lowerBound, length: 0)) { _ in }
        repaint()
        surface.show(NSRange(range), atTop: atTop)
    }

    /// `isFresh` 的还没告诉过 `draft`。
    private func apply(_ change: TextChange, isFresh: Bool = false) {
        guard let surface else { return }
        if isFresh { for edit in change.edits { draft.edit(edit.range, with: edit.text) } }
        // 从后往前排的，挨个改过去位置不会错。没说选中哪里，光标就跟着原来的字走。
        let select = change.select.map { NSRange($0) } ?? change.edits.reduce(surface.selection) { $0.following($1) }
        isOwn = true
        surface.rewrite(select: select) { text in
            for edit in change.edits { text.replaceCharacters(in: NSRange(edit.range), with: edit.text) }
        }
        isOwn = false
        if let select = change.select, select.isEmpty { typedAt = select.lowerBound }
        openAt = change.edits.reduce(openAt) { moved($0, $1.range, $1.text.utf16.count) }
        repaint()
        refreshState()
    }

    /// 不在写的时候，光标哪里都不在。
    private static let nowhere = NSRange(location: NSNotFound, length: 0)

    /// 这一处原来的字，`range` 换成 `count` 个字以后到了哪里。
    private func moved(_ old: NSRange, _ range: Range<Int>, _ count: Int) -> NSRange {
        guard old != Self.nowhere else { return old }
        let move = { (place: Int) in place >= range.upperBound ? place + count - range.count : min(place, range.lowerBound + count) }
        let start = move(old.location)
        return NSRange(location: start, length: move(NSMaxRange(old)) - start)
    }

    /// 光标两头各在哪一行，放不下的表格里这两行露着原文。
    private func openRows(_ caret: NSRange) -> Set<Int> {
        guard let words = surface?.words.string as NSString?, caret != Self.nowhere else { return [] }
        return Set([caret.location, NSMaxRange(caret)].map { words.lineRange(for: NSRange(location: min($0, words.length), length: 0)).location })
    }

    // MARK: 涂

    private func repaint() {
        guard let surface, !surface.isComposing, pending == nil else { return }
        let select = surface.selection
        // 只看不写的时候，记号全收着，哪一行都不用露出原文。
        let caret = isWriting ? select : Self.nowhere
        let paint = draft.paint(since: ticket, select: isWriting ? Range(select) : nil)
        let isWhole = ticket == 0
        ticket = paint.ticket
        let last = openRows(openAt), now = openRows(caret)
        surface.restyle { text in
            if isWhole { text.setAttributes(plain, range: NSRange(location: 0, length: text.length)) }
            styler.lay(paint.lines, into: text, caret: caret)
            if last != now {
                for place in last.union(now) { styler.reopen(tableAt: place, in: text, caret: caret) }
            }
        }
        openAt = caret
        surface.setTyping(typing(at: select.location))
        noteLinking()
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

    /// 图改过了，重新取一遍。
    func refreshPictures() {
        pictures.forget()
        ticket = 0
        repaint()
    }

    /// 附件放在这一篇旁边的“附件”里，引用照相对路径写，换别的软件打开也看得到。
    func insert(image: PlatformImage) {
        guard let (name, bytes) = image.file else { return }
        Task { await model.attempt { try await attach(bytes, name: name, folder: "附件") } }
    }

    /// 手写里认出来的字写进引用它的说明里，搜索就找得到。`last` 是上回认出来的。
    func describe(_ path: String, as words: String, was last: String) async {
        while surface?.isComposing == true { try? await Task.sleep(for: .milliseconds(500)) }
        settle()
        guard let text = Links.describe(path, in: draft.text, at: card.path, as: words, was: last), let change = draft.replace(with: text) else { return }
        apply(change)
        await save()
    }

    /// 先把文件放好，再在光标那里写上一行。返回放在了哪里。
    @discardableResult
    func attach(_ bytes: Data, name: String, folder: String) async throws -> String {
        let folder = card.folder.isEmpty ? folder : card.folder + "/" + folder
        let path = try await model.library.attach(bytes, name: name, folder: folder, in: card.place)
        press(.insert(block: Links.picture(path, from: card.path)))
        return path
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

    /// 一次只存一份，存的时候又写了字就接着再存。
    func save() async {
        settle()
        while let writing { await writing.value }
        guard draft.text != saved.text else { return refreshState() }
        // 存完由它自己把 `writing` 清掉。留给等着的人清，别的等着的人先醒来，看到的还是这一次，就在原地打转了。
        let work = Task {
            await write()
            writing = nil
        }
        writing = work
        await work.value
        refreshState()
    }

    private func write() async {
        await model.attempt {
            while draft.text != saved.text {
                let text = draft.text
                switch try await model.library.save(doc, text: text, from: saved.version) {
                case let .written(version): saved = (text, version)
                case let .changedOnDisk(theirs, version):
                    guard surface?.isComposing != true else { return scheduleSave() }
                    try await takeIn(theirs, version)
                }
            }
        }
    }

    /// 别处改过这一篇，并进来。输入法还没定下来，就等存的时候再说。
    private func catchUp() async {
        settle()
        pictures.forget()
        while let writing { await writing.value }
        guard surface?.isComposing != true, pending == nil else { return }
        await model.attempt {
            let fresh = try await model.library.open(doc)
            card = fresh.card
            if fresh.version != saved.version { try await takeIn(fresh.text, fresh.version) }
        }
        scheduleSave()
    }

    /// 两边改的合成一份。合不到一起，我写的留在这里，别处的另存一份，两份都在。
    private func takeIn(_ theirs: String, _ version: String) async throws {
        settle()
        if case let .merged(text) = Merge.text(base: saved.text, mine: draft.text, theirs: theirs) {
            saved = (theirs, version)
            if let change = draft.replace(with: text) { apply(change) }
        } else {
            let name = Library.clashName(for: card.path, device: DeviceName.current)
            _ = try await model.library.create(in: card.place, folder: card.folder, name: name, text: theirs)
            saved = (theirs, version)
        }
    }

    func refreshState() {
        (canUndo, canRedo) = (draft.canUndo, draft.canRedo)
        isSaved = draft.text == saved.text
        outlining?.cancel()
        outlining = Task {
            try? await Task.sleep(for: .milliseconds(300))
            guard !Task.isCancelled else { return }
            let text = draft.text
            let (headings, count) = await Task.detached { (analyze(text).headings, text.count { !$0.isWhitespace }) }.value
            guard !Task.isCancelled else { return }
            (self.headings, self.count) = (headings, count)
        }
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
    /// 前面的字多了少了，选区跟着挪；选中的字被换掉了，就停在换过的后面。
    func following(_ edit: TextEdit) -> NSRange {
        let (start, end) = (edit.range.lowerBound, edit.range.upperBound), grown = edit.text.utf16.count - (end - start)
        let move = { (place: Int) in place <= start ? place : place >= end ? place + grown : start + edit.text.utf16.count }
        let (from, to) = (move(location), move(NSMaxRange(self)))
        return NSRange(location: from, length: to - from)
    }
}

extension PageStyle: @MainActor Equatable {
    static func == (a: PageStyle, b: PageStyle) -> Bool {
        a.skin == b.skin && a.size == b.size && a.width == b.width && a.margin == b.margin && a.isCompact == b.isCompact
    }
}
