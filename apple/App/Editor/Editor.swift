import MarkioLibrary
import MarkioText
import Observation
import SwiftUI
import UniformTypeIdentifiers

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
    /// 让这一行停在屏幕中间偏上一点。
    func center(_ place: Int)
    /// 光标在看得见的这一片里的哪里。
    var caretBox: CGRect? { get }
    /// 最上面露着的那一行从哪个字开始，停在开头就没有。
    var topPlace: Int? { get }
    func find(_ step: FindStep)
    /// 照现在的字号、看不看源码重新量一遍。
    func fit()
}

/// 一篇正开着的文档。文字以 `draft` 为准，屏幕上改了什么就告诉它，它说怎么涂就怎么涂。
@MainActor @Observable
final class Editor: NSObject, Unfinished {
    let model: AppModel
    let doc: DocID
    private(set) var card: DocCard
    private(set) var canUndo = false
    private(set) var canRedo = false
    /// 为什么没存进去。字先留在应用自己这里，隔一会儿再试。
    private(set) var trouble: Trouble?
    /// 在只看不改的来源里。
    var isLocked: Bool { model.place(card.place)?.isReadOnly == true }
    /// 正在写，键盘或者笔在这里。
    var isWriting = false { didSet { if isWriting != oldValue { repaint() } } }
    private(set) var headings: [Heading] = []
    /// 旁边那一栏、以前的版本，菜单和按钮都能打开。
    var showsSide = false
    var showsHistory = false
    /// 光标前面打了 `[[` 或者行首打了 `/`，列出来给人挑的，和现在停在哪一个上。
    private(set) var asking: Asking?
    private(set) var choices: [Choice] = []
    private(set) var chosen = 0
    /// 列出来的放在哪里：光标的位置。
    private(set) var spot: CGRect?
    private(set) var count = 0
    var isSource = false { didSet { if isSource != oldValue { surface?.fit() } } }
    /// 只有正在写的那一段是清楚的，它总停在屏幕中间。
    var isFocusing = false { didSet { if isFocusing != oldValue { refocus() } } }
    /// 字放大多少。
    var zoom: CGFloat = 1 { didSet { if zoom != oldValue { surface?.fit() } } }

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
    /// 从 `/` 里挑了图片、手写。
    @ObservationIgnored var add: (FormatItem.Extra) -> Void = { _ in }

    /// 磁盘上的是哪一版，它的文字是什么。别处改过时，拿它当两边的起点。
    @ObservationIgnored private var saved: (text: String, version: String)
    /// 屏幕上涂的是哪一次。
    @ObservationIgnored private var ticket = 0
    /// 长文先涂看得见的，从这里往后还没涂，空闲时一段一段补上。
    @ObservationIgnored private var bare: Int?
    @ObservationIgnored private var filling: Task<Void, Never>?
    /// 正在照 `draft` 说的改，不用再报给它。
    @ObservationIgnored private var isOwn = false
    @ObservationIgnored private var pending: Pending?
    /// 光标在放不下的表格里，那一行露着原文。
    @ObservationIgnored private var openAt = Editor.nowhere
    /// 刚打的字到哪里为止，和正在写的那个 `[[` 在哪里。
    @ObservationIgnored private var typedAt = -1
    @ObservationIgnored private var askAt: Int?
    /// 按了 esc，这一处就不再问。
    @ObservationIgnored private var quietAt: Int?
    /// 正清楚着的是哪一段。
    @ObservationIgnored private var focus: NSRange?
    @ObservationIgnored private var saving: Task<Void, Never>?
    /// 最早一处没存的改动是什么时候。一直不停笔，也不能一直不存。
    @ObservationIgnored private var unsavedSince: ContinuousClock.Instant?
    @ObservationIgnored private var writing: Task<Void, Never>?
    @ObservationIgnored private var outlining: Task<Void, Never>?
    @ObservationIgnored private var ear: UUID?
    @ObservationIgnored private var fonts = 0
    @ObservationIgnored private var redrawing: Task<Void, Never>?

    /// 屏幕上改过、还没告诉 `draft` 的一段：它手里的 `old` 现在是 `new`。
    private struct Pending { var old, new: Range<Int> }

    init(model: AppModel, opened: OpenedDoc, page: PageStyle) {
        self.model = model
        self.page = page
        (doc, card) = (opened.card.id, opened.card)
        // 上次没存进去的，接着它写。
        let last = opened.rescue
        draft = Draft(last?.text ?? opened.text)
        saved = (last?.base ?? opened.text, last?.version ?? opened.version)
        pictures = Pictures(library: model.library, card: opened.card)
        isFresh = model.fresh == opened.card.id
        model.fresh = nil
        super.init()
        undoManager.isAble = { [weak self] in
            guard let self, !isLocked else { return false }
            return $0 ? draft.canRedo : draft.canUndo
        }
        undoManager.go = { [weak self] in self?.step(redo: $0) }
        pictures.onArrive = { [weak self] in self?.fitPicture($0) }
        ear = model.store.listen(doc) { [weak self] in Task { await self?.catchUp() } }
        model.store.join(self)
        refreshState()
        if last != nil { Task { await resume(opened) } }
    }

    /// 没存进去的这段时间，磁盘上也许变过，先合到一起再存。
    private func resume(_ opened: OpenedDoc) async {
        if opened.version != saved.version { try? await takeIn(opened.text, opened.version) }
        await save()
    }

    /// 关掉之前把最后几个字存好。
    func close() async {
        await save()
        saving?.cancel()
        filling?.cancel()
        if saved.text == draft.text { await model.tidy(doc) }
        if let ear { model.store.unlisten(doc, ear) }
        ear = nil
        #if os(iOS)
        sheet = nil
        #endif
    }

    private var styler: Styler {
        Styler(page: page) { [pictures, page] in pictures.picture($0, width: page.width) } diagram: { [weak self, page] source, isOpen in
            Diagrams.shared.state(source, skin: page.skin, size: page.size, isOpen: isOpen) { self?.redraw() }
        }
    }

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
        if isFocusing, let place = surface?.selection.location { surface?.center(place) }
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
        shift(change.old, change.new.count)
    }

    // MARK: 让屏幕改什么

    /// 回车、退格、加粗这一类。返回假就照系统平常的来。`place` 说的是别处而不是光标那里。
    @discardableResult
    func press(_ key: TextKey, at place: NSRange? = nil) -> Bool {
        settle()
        guard let surface, !isLocked, !surface.isComposing, pending == nil else { return false }
        guard var change = draft.press(key, select: Range(place ?? surface.selection)!) else { return false }
        if place != nil { change.select = nil }
        apply(change)
        scheduleSave()
        return true
    }

    private func step(redo: Bool) {
        settle()
        guard !isLocked, surface?.isComposing == false, let change = redo ? draft.redo() : draft.undo() else { return }
        apply(change)
        if let range = change.select { bring(range) }
        scheduleSave()
    }

    /// 放回旧版本。
    func replace(with text: String) {
        settle()
        guard !isLocked, let change = draft.replace(with: text) else { return }
        apply(change)
        scheduleSave()
    }

    // MARK: 列出来给人挑

    /// 刚打的字才问；光标路过写好的链接、在代码里写 `[[`，都不问。
    private func noteAsking() {
        guard let surface else { return }
        let words = surface.words.string as NSString, end = surface.selection.location
        var found: Asking?
        if surface.selection.length == 0, isWriting {
            let line = words.lineRange(for: NSRange(location: end, length: 0)).location
            let isPlain = switch look(at: line)?.block {
            case .code, .credential, .front: false
            default: true
            }
            if isPlain {
                found = opened(words, line..<end).map { Asking(kind: .link, at: $0, words: words.substring(with: NSRange(location: $0 + 2, length: end - $0 - 2))) }
                    ?? commanded(words, line..<end)
            }
        }
        askAt = end == typedAt || found?.at == askAt ? found?.at : nil
        if askAt != quietAt { quietAt = nil }
        let now = askAt == nil || quietAt != nil ? nil : found
        if now != asking {
            (asking, chosen) = (now, 0)
            choices = now.map(list) ?? []
        }
        if !choices.isEmpty { spot = surface.caretBox }
    }

    /// 一行的开头打的 `/`，中文输入法里也可能是 `、`。
    private func commanded(_ words: NSString, _ before: Range<Int>) -> Asking? {
        let text = words.substring(with: NSRange(before)), lead = text.prefix { " \t>-*+0123456789.[]".contains($0) }
        let rest = text.dropFirst(lead.count)
        guard rest.first == "/" || rest.first == "、", rest.count <= 12, !rest.dropFirst().contains(where: { $0.isWhitespace || $0 == "/" }) else { return nil }
        return Asking(kind: .command, at: before.lowerBound + lead.utf16.count, words: String(rest.dropFirst()))
    }

    private func list(_ asking: Asking) -> [Choice] {
        switch asking.kind {
        case .link:
            let cards = model.docs.lazy.filter { [doc] in $0.id != doc && $0.original == nil && (asking.words.isEmpty || $0.name.localizedStandardContains(asking.words)) }
            return cards.prefix(12).map { card in Choice(name: card.name, symbol: "doc.text") { [weak self] in self?.link(to: card) } }
        case .command:
            let found = FormatItem.commands.filter { $0.matches(asking.words) }
            // 说得正好的排在前面。
            return (found.filter { $0.isExactly(asking.words) } + found.filter { !$0.isExactly(asking.words) }).map { item in Choice(name: item.name, symbol: item.symbol) { [weak self] in self?.put(item) } }
        }
    }

    /// 列着东西的时候，上下键、回车、esc 归它用。
    func choose(_ step: ChoiceStep) -> Bool {
        guard !choices.isEmpty else { return false }
        switch step {
        case .up: chosen = (chosen + choices.count - 1) % choices.count
        case .down: chosen = (chosen + 1) % choices.count
        case .accept: choose(choices[min(chosen, choices.count - 1)])
        case .cancel: (quietAt, asking, choices) = (askAt, nil, [])
        }
        return true
    }

    func choose(_ choice: Choice) {
        guard surface?.isComposing == false else { return }
        choice.act()
        if !choices.isEmpty { (asking, choices) = (nil, []) }
    }

    /// 把正打着的 `[[…` 换成连到这一篇的链接。
    private func link(to card: DocCard) {
        guard let surface, let asking else { return }
        let end = surface.selection.location, start = asking.at + 2
        let rest = (surface.words.string as NSString).substring(from: end).hasPrefix("]]") ? 2 : 0
        let text = card.stem + "]]", caret = start + text.utf16.count
        apply(TextChange(edits: [TextEdit(range: start..<end + rest, text: text)], select: caret..<caret), isFresh: true)
        scheduleSave()
    }

    /// 打的 `/…` 去掉，换成挑中的。
    private func put(_ item: FormatItem) {
        guard let surface, let asking else { return }
        apply(TextChange(edits: [TextEdit(range: asking.at..<surface.selection.location, text: "")], select: asking.at..<asking.at), isFresh: true)
        use(item)
    }

    /// 格式条上点的。行首正打着 `/…`，就当是从里面挑了这一样。
    func tap(_ item: FormatItem) {
        guard asking?.kind == .command, !choices.isEmpty else { return use(item) }
        put(item)
        (asking, choices) = (nil, [])
    }

    func use(_ item: FormatItem) {
        if let extra = item.extra { add(extra) } else { press(item.key) }
    }

    /// 光标前面还没收尾的 `[[` 在哪里。
    private func opened(_ words: NSString, _ before: Range<Int>) -> Int? {
        let at = words.range(of: "[[", options: .backwards, range: NSRange(before)).location
        guard at != NSNotFound, before.upperBound - at <= 42 else { return nil }
        let stop = words.rangeOfCharacter(from: CharacterSet(charactersIn: "]|"), range: NSRange(location: at + 2, length: before.upperBound - at - 2))
        return stop.location == NSNotFound ? at : nil
    }

    func reveal(heading anchor: String?) {
        // 刚打开的时候大纲还没算出来，现算。
        let headings = analyze(draft.text).headings
        guard let anchor, let at = Links.heading(anchor, in: headings) else { return }
        reveal(headings[at])
    }

    func reveal(_ spot: AppModel.Spot) {
        switch spot {
        case let .words(range): reveal(range)
        case let .heading(anchor): reveal(heading: anchor)
        }
    }

    func reveal(_ heading: Heading) { reveal(heading.range.lowerBound..<heading.range.lowerBound, atTop: true) }

    /// 翻到这一处，光标也过去。
    func reveal(_ range: Range<Int>, atTop: Bool = false) {
        guard let surface, range.upperBound <= surface.words.length else { return }
        surface.rewrite(select: NSRange(location: range.lowerBound, length: 0)) { _ in }
        repaint()
        bring(range, atTop: atTop)
    }

    /// 翻过去之前，到那里为止的样子先涂好，不然翻到了又会挪开。
    private func bring(_ range: Range<Int>, atTop: Bool = false) {
        fill(to: range.upperBound + Self.sight)
        surface?.show(NSRange(range), atTop: atTop)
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
        for edit in change.edits { shift(edit.range, edit.text.utf16.count) }
        repaint()
        if isFocusing, isWriting, let place = change.select?.lowerBound { surface.center(place) }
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
        let isWhole = ticket == 0, count = surface.words.length
        // 看得见的、光标在的都要先涂，再往下留一屏多。
        let first = isWhole ? min(count, max(surface.topPlace ?? 0, isWriting ? NSMaxRange(select) : 0) + Self.sight) : 0
        let paint = draft.paint(since: ticket, select: isWriting ? Range(select) : nil, first: isWhole && first < count ? 0..<first : nil)
        ticket = paint.ticket
        if isWhole { bare = first < count ? first : nil }
        let last = openRows(openAt), now = openRows(caret), clear = isFocusing && isWriting ? paragraph(at: select.location) : nil
        surface.restyle { text in
            if isWhole { text.setAttributes(plain, range: NSRange(location: 0, length: text.length)) }
            styler.lay(paint.lines, into: text, caret: caret)
            if last != now {
                for place in last.union(now) { styler.reopen(tableAt: place, in: text, caret: caret) }
            }
            // 换了一段，只动这两段；刚开始专注、刚停下来，整篇都要动。
            let isTurned = (clear == nil) != (focus == nil) || isWhole
            let changed = isTurned ? [NSRange(location: 0, length: text.length)] : paint.lines.map { NSRange($0.range) } + (clear == focus ? [] : [focus, clear].compactMap(\.self))
            if isTurned || clear != nil { styler.dim(changed, focus: clear, in: text) }
        }
        (openAt, focus) = (caret, clear)
        settleFonts(paint.lines)
        surface.setTyping(typing(at: select.location))
        noteAsking()
        if bare != nil, filling == nil { filling = Task { await fillRest() } }
    }

    /// 翻开时先涂多少字。
    private static let sight = 12_000

    /// 前面多了少了几个字，没涂的那一段跟着挪。
    private func shift(_ range: Range<Int>, _ count: Int) {
        guard let at = bare else { return }
        bare = at >= range.upperBound ? at + count - range.count : min(at, range.lowerBound)
    }

    /// 从头到 `place` 都要涂好。
    private func fill(to place: Int) {
        guard let from = bare, place > from, let surface, !surface.isComposing, pending == nil else { return }
        let count = surface.words.length, end = min(place, count)
        let lines = draft.lines(in: from..<end), caret = isWriting ? surface.selection : Self.nowhere
        bare = end < count ? max(end, lines.last?.range.upperBound ?? end) : nil
        if bare == count { bare = nil }
        surface.restyle { text in
            styler.lay(lines, into: text, caret: caret)
            if let focus { styler.dim(lines.map { NSRange($0.range) }, focus: focus, in: text) }
        }
        settleFonts(lines)
    }

    /// 系统把“哪里的字体还没补齐”记成一整段。留着篇末没补的，每打一个字都要从这里往后补几千个字，所以涂完就补好。
    private func settleFonts(_ lines: [PaintLine]) {
        guard let from = lines.first?.range.lowerBound, let to = lines.map(\.range.upperBound).max(), from < to else { return }
        surface?.words.ensureAttributesAreFixed(in: NSRange(from..<to))
    }

    /// 剩下的一段一段补，每段不超过几毫秒，打字和翻动插得进来。
    private func fillRest() async {
        var step = 4000
        while let from = bare, !Task.isCancelled {
            if surface?.isComposing == false, pending == nil {
                let start = ContinuousClock.now
                fill(to: from + step)
                step = ContinuousClock.now - start > .milliseconds(8) ? max(1000, step / 2) : min(32_000, step * 2)
                await Task.yield()
            }
            try? await Task.sleep(for: .milliseconds(bare == from ? 100 : 3))
        }
        filling = nil
    }

    /// 翻得比补得快，翻到了还没涂的地方。这会儿正在排版，不能动，排完马上补到那里。
    private func want(_ place: Int) {
        guard let bare, place >= bare, wanted == nil else { return }
        wanted = Task {
            wanted = nil
            fill(to: place + Self.sight)
        }
    }

    @ObservationIgnored private var wanted: Task<Void, Never>?

    private func refocus() {
        repaint()
        if isFocusing, isWriting, let place = surface?.selection.location { surface?.center(place) }
    }

    /// 光标在的那一段：上下到空行为止，代码块整个算一段。
    private func paragraph(at place: Int) -> NSRange {
        guard let words = surface?.words.string as NSString? else { return NSRange() }
        let own = words.lineRange(for: NSRange(location: min(place, words.length), length: 0)), block = look(at: own.location)?.block
        func belongs(_ line: NSRange) -> Bool {
            if block == .code, look(at: line.location)?.block == .code { return true }
            return line.length > 0 && !words.substring(with: line).allSatisfy(\.isWhitespace)
        }
        guard belongs(own) else { return own }
        var (start, end) = (own.location, NSMaxRange(own))
        while start > 0, case let line = words.lineRange(for: NSRange(location: start - 1, length: 0)), belongs(line) { start = line.location }
        while end < words.length, case let line = words.lineRange(for: NSRange(location: end, length: 0)), belongs(line) { end = NSMaxRange(line) }
        return NSRange(location: start, length: end - start)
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

    /// 旁白念的。屏幕上遮着的账号密码也不念出来，换成一样长的点，念到第几个字还对得上。没有遮着的就是空的。
    var spoken: String? {
        fill(to: .max)
        guard let text = surface?.words else { return nil }
        var hidden: [NSRange] = []
        text.enumerateAttribute(.look, in: NSRange(location: 0, length: text.length)) { value, range, _ in
            if let look = value as? LineLook, look.block == .credential, look.isFolded { hidden.append(range) }
        }
        if hidden.isEmpty { return nil }
        let words = NSMutableString(string: text.string)
        for range in hidden { words.replaceOccurrences(of: "[^\n]", with: "•", options: .regularExpression, range: range) }
        return words as String
    }

    func goal(at place: Int) -> Goal? {
        guard let text = surface?.words, place >= 0, place < text.length else { return nil }
        return text.attribute(.goal, at: place, effectiveRange: nil) as? Goal
    }

    /// 图表画好了。几张前后脚到的，一起重排。
    private func redraw() {
        redrawing?.cancel()
        redrawing = Task {
            try? await Task.sleep(for: .milliseconds(60))
            guard !Task.isCancelled else { return }
            ticket = 0
            repaint()
        }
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
        guard !isLocked, let (name, bytes) = image.file else { return }
        Task { await model.attempt { try await attach(bytes, name: name, folder: "附件") } }
    }

    /// 从别处拖进来、拷过来的图片文件，名字和原来的一样。返回里面有没有图。
    @discardableResult
    func insert(files: [URL]) -> Bool {
        let pictures = files.filter { UTType(filenameExtension: $0.pathExtension)?.conforms(to: .image) == true }
        guard !pictures.isEmpty, !isLocked else { return false }
        Task {
            await model.attempt {
                for url in pictures {
                    let opened = url.startAccessingSecurityScopedResource()
                    defer { if opened { url.stopAccessingSecurityScopedResource() } }
                    try await attach(Data(contentsOf: url), name: url.lastPathComponent, folder: "附件")
                }
            }
        }
        return true
    }

    /// 手写里认出来的字写进引用它的说明里，搜索就找得到。`last` 是上回认出来的。
    func describe(_ path: String, as words: String, was last: String) async {
        while surface?.isComposing == true { try? await Task.sleep(for: .milliseconds(500)) }
        settle()
        guard !isLocked, let text = Links.describe(path, in: draft.text, at: card.path, as: words, was: last), let change = draft.replace(with: text) else { return }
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

    /// 停笔一小会儿就存，一直不停笔也最多隔五秒。
    private func scheduleSave() {
        refreshState()
        let now = ContinuousClock.now, since = unsavedSince ?? now
        unsavedSince = since
        save(after: min(.milliseconds(800), max(.zero, since + .seconds(5) - now)))
    }

    private func save(after wait: Duration) {
        saving?.cancel()
        saving = Task {
            try? await Task.sleep(for: wait)
            if !Task.isCancelled { await save() }
        }
    }

    /// 一次只存一份，存的时候又写了字就接着再存。
    func save() async {
        settle()
        while let writing { await writing.value }
        unsavedSince = nil
        guard draft.text != saved.text else { return await calm() }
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
        do {
            while draft.text != saved.text {
                let text = draft.text
                switch try await model.library.save(doc, text: text, from: saved.version) {
                case let .written(version):
                    saved = (text, version)
                    model.store.wrote(doc, by: ear)
                case let .changedOnDisk(theirs, version):
                    guard surface?.isComposing != true else { return scheduleSave() }
                    try await takeIn(theirs, version)
                }
            }
            trouble = nil
        } catch is CancellationError {
        } catch { await keep(error) }
    }

    /// 没存进去：先留一份在应用自己这里，再说是为什么。同一件事只说一次，标题那一排留着记号。
    private func keep(_ error: any Error) async {
        let why = error as? Trouble ?? Trouble(.other, error.localizedDescription)
        let isKnown = trouble == why
        trouble = why
        do {
            try await model.library.rescue(rescue)
            if !isKnown { model.trouble = why.message }
        } catch { model.trouble = "\(why.message)。这台设备上也留不下，先把字拷贝出来：\(error.localizedDescription)" }
        save(after: .seconds(30))
    }

    private var rescue: Rescue { Rescue(card, text: draft.text, base: saved.text, version: saved.version) }

    func keepAside() async {
        settle()
        if draft.text != saved.text { try? await model.library.rescue(rescue) }
    }

    /// 没有要存的。改回了原样，留着的那份就不要了。
    private func calm() async {
        if trouble != nil {
            trouble = nil
            await model.library.forgetRescue(doc)
        }
        refreshState()
    }

    /// 存不进去的字已经另存了一份，这一篇回到磁盘上的样子。
    func letGo() async {
        settle()
        if let change = draft.replace(with: saved.text) { apply(change) }
        await save()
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
        else {
            if bare != nil { want(manager.offset(from: manager.documentRange.location, to: place)) }
            return NSTextLayoutFragment(textElement: element, range: element.elementRange)
        }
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
        a.skin == b.skin && a.size == b.size && a.width == b.width && a.margin == b.margin && a.isCompact == b.isCompact && a.isSource == b.isSource
    }
}
