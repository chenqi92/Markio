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
    /// 不等输入法了，照现在的样子算数。
    func finish()
    /// 这一篇收掉了。还在窗口里的照样画着，离开窗口再把字放掉。
    func retire()
    /// 改文字。`select` 是改完以后选中哪里，空的就不动选区。
    func rewrite(select: NSRange?, _ change: (NSTextStorage) -> Void)
    /// 只换样子，不动文字。
    func restyle(_ change: (NSTextStorage) -> Void)
    func setTyping(_ attributes: [NSAttributedString.Key: Any])
    /// 翻到这里。`atTop` 是要它正好在最上面，不然看得见就不动。
    func show(_ range: NSRange, atTop: Bool)
    /// 平滑跳到这里。
    func jump(_ range: NSRange, atTop: Bool) -> Task<Void, Never>?
    /// 让这一行停在屏幕中间偏上一点。
    func center(_ place: Int)
    /// 光标在看得见的这一片里的哪里。
    var caretBox: CGRect? { get }
    /// 从这一段的头一行到末一行，在看得见的这一片里占着哪里。
    func box(of range: Range<Int>) -> CGRect?
    /// 最上面露着的那一行从哪个字开始，停在开头就没有。
    var topPlace: Int? { get }
    /// 停在哪里，翻到那里。两面对照的时候用。
    var perch: Perch { get }
    func sit(at perch: Perch)
    /// 标出找到的几处，`now` 是停在第几处。
    func mark(_ ranges: [Range<Int>], now: Int?)
    /// 这一处亮一下。
    func flash(_ range: Range<Int>)
    func clearFlash()
    func redrawPictures()
    /// 键盘到这里来。
    func grab()
    /// 照现在的字号、看不看源码重新量一遍。
    func fit()
}

/// 编辑器要靠源码那一面做的几件事。
@MainActor
protocol CodeSurface: AnyObject {
    var selection: NSRange { get }
    var isComposing: Bool { get }
    func finish()
    func retire()
    var perch: Perch { get }
    func sit(at perch: Perch)
    func mark(_ ranges: [Range<Int>], now: Int?)
    func flash(_ range: Range<Int>)
    func clearFlash()
    func box(of range: Range<Int>) -> CGRect?
    func grab()
    /// 屏幕上改过、还没说的，现在说。
    func settle()
    /// 别处改了，照着改。`now` 是改完以后光标都在哪里，空的就跟着原来的字走。`moves` 是这几处原来分别在哪里。
    func take(_ edits: [TextEdit], carets now: [Range<Int>], _ moves: Moves)
    /// 源码这一面能有好几个光标。
    var carets: Carets { get }
    func hold(_ now: Carets)
    @discardableResult func act(_ action: CaretAction) -> Bool
    var isFirst: Bool { get }
    /// 哪几节能折，和从第几个字开始的几节折着。
    func know(_ all: [Folds.Section])
    var shutPlaces: [Int] { get set }
    func show(_ range: NSRange, atTop: Bool)
    func jump(_ range: NSRange, atTop: Bool) -> Task<Void, Never>?
    var raw: NSString { get }
    /// 这个字在第几行，从 0 数起。
    func lineNumber(at place: Int) -> Int
}

/// 看排好的、看源码，还是两边对照着看。
enum ViewMode: String, Codable, CaseIterable { case code, both, page }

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
    /// 上次问过以后的那些标题，正文里改了说法就和它比。
    @ObservationIgnored var titles: [Heading]?
    @ObservationIgnored var askingTitles: Task<Void, Never>?
    /// 标题改过了，等存好、等光标离开那一行再问。
    @ObservationIgnored var waitsForTitles = false
    /// 正问着要不要让链接跟着改。
    var offer: RetitleAsk?
    /// 光标在第几节。
    var section: Int? {
        guard let place = caret.place else { return nil }
        return headings.lastIndex { $0.range.lowerBound <= place }
    }
    /// 以前的版本、导出与看大图弹层。
    var showsHistory = false
    var isExporting = false
    /// 点开看大图的图片目标。
    var viewingPicture: String?
    /// 就地编辑链接弹层、表格行列选择器与插入查询构造器。
    var editingLink: MarkioText.Link?
    var showsTableGrid = false
    var showsQueryBuilder = false
    /// 桌面上双链悬停 0.4 秒后露出的小预览卡片，以及鼠标悬停段落的字符起点与向下滚动收起态。
    var hoveredWikiPreview: (title: String, body: String, goal: Goal, spot: CGPoint)?
    var hoveredBlockCharIndex: Int?
    var isScrolledDown = false
    var wantsAddProperty = false
    @ObservationIgnored private var targetHeadingsCache: (target: String, headings: [String])?
    /// 光标前面打了 `[[` 或者行首打了 `/`，列出来给人挑的，和现在停在哪一个上。
    private(set) var asking: Asking?
    private(set) var choices: [Choice] = []
    private(set) var chosen = 0
    /// 列出来的放在哪里：光标的位置。
    private(set) var spot: CGRect?
    /// 正替人做着的一件事，和它说的那一段在哪里。
    var job: JobRun? { didSet { placeJob() } }
    private(set) var jobSpot: CGRect?
    private(set) var count = 0
    private(set) var mode = ViewMode.page
    /// 有字还没写进文件。
    private(set) var isWaiting = false
    /// 文件是什么编码、怎么换行。
    private(set) var coding: Coding
    private(set) var caret = Caret()
    /// 正在后台算的一件大事，能停。
    var working: Task<Void, Never>?
    /// 光标在源码那一面。
    var isCoding = false
    /// 源码那一面开着键盘。
    var isTyping = false
    /// 只有正在写的那一段是清楚的，它总停在屏幕中间。
    var isFocusing = false { didSet { if isFocusing != oldValue { refocus() } } }
    /// 字放大多少。
    var zoom: CGFloat = 1 { didSet { if zoom != oldValue { surface?.fit() } } }

    /// 刚打开时有多少字节。
    @ObservationIgnored private let size: Int
    /// 超过这么大的不解析，只当一串字。
    private static let mostPage = 5 << 20

    @ObservationIgnored let draft: Draft
    @ObservationIgnored let pictures: Pictures
    @ObservationIgnored private(set) lazy var finding = Finding(self)
    @ObservationIgnored let undoManager = DraftUndo()
    @ObservationIgnored private(set) var page: PageStyle
    @ObservationIgnored weak var surface: (any EditorSurface)? { didSet { load() } }
    @ObservationIgnored weak var code: (any CodeSurface)? { didSet { if code != nil { refreshState() } } }
    /// 对照的时候，另一面跟着哪一面翻。
    @ObservationIgnored private var leader = Side.page
    @ObservationIgnored private var isAligning = false
    /// 换一种看法之前停在哪里、选着什么，新的一面摆好了照着放。
    @ObservationIgnored private var kept: Kept?

    private struct Kept {
        var perch: Perch
        var select: NSRange
        var isWriting: Bool
        /// 哪一面还没摆好。
        var waiting: Set<Side>

        /// 没摆好的时候字变了，要停的地方跟着挪。
        mutating func follow(_ moves: Moves) {
            select = moves.range(select)
            perch.place = moves.place(perch.place)
        }
    }
    /// 正开着的那张纸和源码那一面。界面换了一层，把它们原样搬过去。
    #if os(iOS)
    @ObservationIgnored var sheet: PageView?
    @ObservationIgnored var codeSheet: CodeView?
    func dropKeys() { for view in [sheet, codeSheet] as [UIView?] { view?.endEditing(true) } }
    var holdsKeys: Bool { isWriting || isTyping }
    #else
    @ObservationIgnored var sheet: NSScrollView?
    @ObservationIgnored var codeSheet: CodeFrame?
    func dropKeys() { (codeSheet?.window ?? sheet?.window)?.makeFirstResponder(nil) }
    var holdsKeys: Bool { code?.isFirst ?? false || (sheet?.documentView).map { $0.window?.firstResponder === $0 } ?? false }
    #endif
    /// 上了屏就把键盘接过来。
    @ObservationIgnored var wantsKeys = false
    /// 刚新建的，纸一铺好就把光标放到最后。
    @ObservationIgnored var isFresh: Bool
    /// 点了链接。
    @ObservationIgnored var follow: (Goal) -> Void = { _ in }
    /// 点了一张手写，要接着写。
    @ObservationIgnored var write: (String) -> Void = { _ in }
    /// 从 `/` 里挑了图片、手写。
    @ObservationIgnored var add: (FormatItem.Extra) -> Void = { _ in }

    /// 磁盘上的是哪一版，它的文字是什么。别处改过时，拿它当两边的起点。
    @ObservationIgnored private(set) var saved: (text: String, version: String)
    /// 屏幕上涂的是哪一次。
    @ObservationIgnored private var ticket = 0
    /// 长文先涂看得见的，从这里往后还没涂，空闲时一段一段补上。
    @ObservationIgnored private var bare: Int?
    @ObservationIgnored private var filling: Task<Void, Never>?
    /// 正在照 `draft` 说的改，不用再报给它。
    @ObservationIgnored private var isOwn = false
    @ObservationIgnored var pending: Pending?
    /// 光标在放不下的表格里，那一行露着原文。
    @ObservationIgnored private var openAt = Editor.nowhere
    /// 刚打的字到哪里为止，和正在写的那个 `[[` 在哪里。
    @ObservationIgnored private var typedAt = -1
    @ObservationIgnored private var askAt: Int?
    /// 按了 esc，这一处就不再问。
    @ObservationIgnored private var quietAt: Int?
    /// 上回在哪一份文字里找的账号块，找到了哪几段。
    @ObservationIgnored var found: (text: String, ranges: [Range<Int>]) = ("", [])
    /// 正清楚着的是哪一段。
    @ObservationIgnored private var focus: NSRange?
    @ObservationIgnored private var saving: Task<Void, Never>?
    /// 最早一处没存的改动是什么时候。一直不停笔，也不能一直不存。
    @ObservationIgnored private var unsavedSince: ContinuousClock.Instant?
    @ObservationIgnored private var writing: Task<Void, Never>?
    /// 应用自己那里留着一份底稿。
    @ObservationIgnored private var hasRescue: Bool
    /// 别处改过，还没并进来。
    @ObservationIgnored private var isBehind = false
    @ObservationIgnored private var catching: Task<Void, Never>?
    @ObservationIgnored private var outlining: Task<Void, Never>?
    @ObservationIgnored private var ear: UUID?
    @ObservationIgnored private var fonts = 0
    @ObservationIgnored private var redrawing: Task<Void, Never>?
    @ObservationIgnored private var jumping: Task<Void, Never>?

    /// 屏幕上改过、还没告诉 `draft` 的一段：它手里的 `old` 现在是 `new`。
    struct Pending { var old, new: Range<Int> }

    init(model: AppModel, opened: OpenedDoc, page: PageStyle) {
        self.model = model
        self.page = page
        (doc, card) = (opened.card.id, opened.card)
        // 上次没存进去的，接着它写。
        let last = opened.rescue
        let text = last?.text ?? opened.text, isDoc = FileNode.Kind.of(opened.card.file) == .doc
        size = text.utf8.count
        draft = Draft(text, isPlain: !isDoc || size > Self.mostPage, language: Self.tongue(opened.card.file))
        saved = (last?.base ?? opened.text, last?.version ?? opened.version)
        hasRescue = last != nil
        coding = opened.coding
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
        pictures.onFadeTick = { [weak self] in self?.surface?.redrawPictures() }
        if !draft.isPlain, size <= 256 << 10 {
            headings = analyze(text).headings
            count = text.count { !$0.isWhitespace }
        }
        ear = model.store.listen(doc) { [weak self] in self?.catchUp() }
        model.store.join(self)
        refreshState()
        isWaiting = last != nil
        if last != nil { Task { await resume(opened) } }
    }

    /// 没存进去的这段时间，磁盘上也许变过，先合到一起再存。
    private func resume(_ opened: OpenedDoc) async {
        await alone { [self] in if opened.version != saved.version { _ = try? await takeIn(opened.text, opened.version) } }
        await save()
    }

    /// 关掉之前把最后几个字存好。
    func close() async {
        cancelJump()
        await save()
        saving?.cancel()
        filling?.cancel()
        for task in [catching, outlining, counting, redrawing, wanted, working, askingTitles] { task?.cancel() }
        finding.stop()
        job?.close()
        if saved.text == draft.text { await model.tidy(doc) }
        if let ear { model.store.unlisten(doc, ear) }
        ear = nil
        // 先和两面断开，再让它们各自收场。它们也许还在窗口里，接着画的还是原来那些字。
        let views = (surface, code)
        (surface, code, sheet, codeSheet) = (nil, nil, nil, nil)
        views.0?.retire()
        views.1?.retire()
        // 这几样是界面给的，界面又拿着这一篇，不放手谁都收不掉。再打开是新的一个，界面会重新给。
        follow = { _ in }
        write = { _ in }
        add = { _ in }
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
        if !isOwn { pending.hear(edited, delta) }
    }

    func textChanged() {
        cancelJump()
        settle()
        repaint()
        if isFocusing, let place = surface?.selection.location { surface?.center(place) }
        scheduleSave()
    }

    func selectionChanged() {
        guard !isOwn else { return }
        if kept?.waiting.contains(.page) == true, let sel = surface?.selection {
            kept?.select = sel
        }
        noteCaret()
        guard pending != nil else { return repaint() }
        // 输入法取消了，文字变了却没有再来说一声。等系统把手头的事做完再收。
        Task { if pending != nil { textChanged() } }
    }

    func codeSelectionChanged() {
        guard !isOwn else { return }
        if kept?.waiting.contains(.code) == true, let sel = code?.selection {
            kept?.select = sel
        }
        noteCaret()
    }

    /// 改了名、挪了位置。
    func follow(_ card: DocCard) { if card.path != self.card.path || card.name != self.card.name { self.card = card } }

    /// 源码那一面改了一处。
    func wrote(_ range: Range<Int>, _ text: String) {
        cancelJump()
        draft.edit(range, with: text)
        let edit = TextEdit(range: range, text: text)
        apply(TextChange(edits: [edit]), from: code)
        scheduleSave()
    }

    // MARK: 光标在哪里

    /// 第几行第几个字，从 1 数起；选中了多少字。
    struct Caret: Equatable { var line = 1, column = 1, picked = 0, count = 1, place: Int? }

    @ObservationIgnored private var counting: Task<Void, Never>?

    /// 连着动的时候只数最后一次。
    func noteCaret() {
        guard counting == nil else { return }
        counting = Task {
            try? await Task.sleep(for: .milliseconds(40))
            counting = nil
            guard let select = selection else { return }
            let words = (isCoding ? code?.raw : nil) ?? surface.map { $0.words.mutableString } ?? draft.text as NSString
            let end = min(NSMaxRange(select), words.length), start = words.lineRange(for: NSRange(location: end, length: 0)).location
            let line = (isCoding ? code?.lineNumber(at: end) : nil) ?? draft.lines.line(at: min(pending.known(end), draft.lines.length))
            let picked = carets.reduce(0) { $0 + Self.length(words, $1.clamped(to: 0..<words.length)) }
            let now = Caret(line: line + 1, column: Self.length(words, start..<end) + 1, picked: picked, count: carets.count, place: end)
            if now != caret { caret = now }
            if waitsForTitles { watchTitles() }
            model.touched()
        }
    }

    /// 有几个字，不算换行。太长的不一个个认，免得选中整篇要等。
    private static func length(_ words: NSString, _ range: Range<Int>) -> Int {
        range.count > 100_000 ? range.count : words.substring(with: NSRange(range)).count { !$0.isNewline }
    }

    /// 跳到第几行第几个字，都从 1 数起。过了头就停在末尾。
    func go(line: Int, column: Int = 1) {
        let lines = draft.lines, range = lines.range(of: min(max(line, 1), lines.count) - 1)
        let text = String(decoding: draft.units[range], as: UTF16.self).prefix { !$0.isNewline }
        let place = line > lines.count ? lines.length : range.lowerBound + text.prefix(max(0, column - 1)).utf16.count
        model.leaving()
        reveal(place..<place)
        grab()
    }

    // MARK: 两面

    /// 能用哪几种看法。不是文档的只有源码。
    var modes: [ViewMode] { isDoc && !draft.isPlain ? ViewMode.allCases : [.code] }
    /// 是 Markdown，不是别的文字文件。
    var isDoc: Bool { FileNode.Kind.of(card.file) == .doc }

    func turn(to next: ViewMode) {
        guard next != mode, modes.contains(next) else { return }
        finish()
        keepPlace()
        isCoding = next == .code || next == .both && isCoding
        leader = isCoding ? .code : .page
        mode = next
    }

    /// 停在哪里、选着什么、是不是正写着，先记下。
    private func keepPlace() {
        #if os(macOS)
        let isWriting = true
        #else
        let isWriting = isWriting || isTyping
        #endif
        // 上一次还没摆好又换了，照上一次记下的来。
        if kept?.waiting.contains(mine) == true { return kept!.waiting = [.code, .page] }
        let perch = isCoding ? code?.perch ?? surface?.perch : surface?.perch ?? code?.perch
        kept = Kept(perch: perch ?? Perch(), select: selection ?? NSRange(location: 0, length: 0), isWriting: isWriting, waiting: [.code, .page])
    }

    /// 正在写的是哪一面。
    private var mine: Side { isCoding ? .code : .page }

    /// 这一面要离开屏幕了：换了标签，或者整层界面换掉重来。
    func stash(_ side: Side) {
        finish()
        if side == mine { keepPlace() }
    }

    /// 输入法里没定下来的，照现在的样子算数。换一面、换一篇、整篇换掉之前都要先收，不然两面的字对不上。
    func finish() {
        guard isComposing else { return settle() }
        surface?.finish()
        code?.finish()
        textChanged()
    }

    /// 现在停在哪里、用哪种看法，重开时照着放回来。
    var stance: Stance {
        let folded = folding ?? code?.shutPlaces ?? []
        if let kept, kept.waiting.contains(mine) { return Stance(mode: mode, top: kept.perch.place, select: kept.select, folded: folded) }
        let perch = isCoding ? code?.perch ?? surface?.perch : surface?.perch ?? code?.perch
        return Stance(mode: mode, top: perch?.place ?? 0, select: selection ?? NSRange(location: 0, length: 0), folded: folded)
    }

    struct Stance {
        var mode: ViewMode, top: Int, select: NSRange, folded: [Int]
    }

    /// 上次关掉应用时停在这里。
    func restore(_ mode: ViewMode, _ perch: Perch, _ select: NSRange) {
        let count = draft.text.utf16.count, at = min(select.location, count)
        // 这一篇用不了的看法，换成用得了的。太大的先看源码，想看排好的自己换。
        let mode = !modes.contains(mode) || mode != .code && size > Self.mostPage / 5 * 2 ? .code : mode
        (self.mode, isCoding) = (mode, mode != .page)
        leader = isCoding ? .code : .page
        // 电脑上打开就是要写；手机和平板上除了刚新建的，多半是来看的，键盘冒出来要占掉半屏。
        #if os(macOS)
        let isWriting = true
        #else
        let isWriting = isFresh
        #endif
        kept = Kept(perch: Perch(place: min(perch.place, count), part: perch.part, isEnd: perch.isEnd), select: NSRange(location: at, length: min(select.length, count - at)), isWriting: isWriting, waiting: [.code, .page])
    }

    /// 上次折着的几节，数好哪里能折了再照着折。
    @ObservationIgnored var folding: [Int]?

    /// 新的一面有了大小，能翻了。返回真就是要它接着写。
    func settled(_ side: Side) -> Bool {
        defer { isFirst = false }
        #if os(macOS)
        // 头一次打开，除了正在树里一个个点着看的，都是要写。
        guard kept != nil else { return isFirst && !model.isBrowsing && side == mine }
        #endif
        guard var kept, kept.waiting.remove(side) != nil else { return false }
        let isMine = side == mine
        self.kept = kept.waiting.isEmpty || mode != .both ? nil : kept
        switch side {
        case .code:
            code?.take([], carets: [Range(kept.select)!], Moves([]))
            code?.sit(at: kept.perch)
        case .page:
            fill(to: kept.perch.place + Self.sight)
            surface?.rewrite(select: kept.select) { _ in }
            surface?.sit(at: kept.perch)
        }
        noteCaret()
        if isMine, let goal {
            self.goal = nil
            reveal(goal.range, atTop: goal.atTop, smooth: goal.smooth, flashRange: goal.flash)
        }
        return isMine && kept.isWriting && !model.isBrowsing
    }

    /// 还没摆好就要翻到哪里。先照离开时的样子放回去，再翻过去，不然会被盖掉。
    @ObservationIgnored private var goal: (range: Range<Int>, atTop: Bool, smooth: Bool, flash: Range<Int>?)?

    @ObservationIgnored private var isFirst = true

    /// 人在这一面翻、写，另一面跟着它。
    func lead(_ side: Side) {
        cancelJump()
        leader = side
        if side == .code { isCoding = true }
    }

    func scrolled(_ side: Side) {
        if side == leader { align() }
        placeJob()
        if side == .page {
            let down = (surface?.topPlace ?? 0) > 0
            if down != isScrolledDown { isScrolledDown = down }
            if hoveredBlockCharIndex != nil { hoveredBlockCharIndex = nil }
        }
    }

    /// 对照的时候源码在左边，排版那一面往右让了多少。
    private var inset: CGFloat { mode == .both && codeSheet?.window != nil ? codeSheet?.frame.width ?? 0 : 0 }

    /// 那一段在哪里，卡片跟着它。整篇的就跟着光标。
    func placeJob() {
        guard let job else { return jobSpot = nil }
        let place = job.job.on == .selection ? job.range : (selection.map { NSMaxRange($0)..<NSMaxRange($0) } ?? job.range.upperBound..<job.range.upperBound)
        let now = isCoding ? code?.box(of: place) : surface?.box(of: place)?.offsetBy(dx: inset, dy: 0)
        if let now, now != jobSpot { jobSpot = now }
    }

    func align() {
        guard mode == .both, !isAligning, let surface, let code else { return }
        isAligning = true
        defer { isAligning = false }
        switch leader {
        case .code:
            let perch = code.perch
            fill(to: perch.place + Self.sight)
            surface.sit(at: perch)
        case .page: code.sit(at: surface.perch)
        }
    }

    /// 把攒着的改动告诉 `draft`。输入法还没定下来就先等着。
    func settle() {
        code?.settle()
        guard let surface, let change = pending, !surface.isComposing else { return }
        pending = nil
        let text = (surface.words.string as NSString).substring(with: NSRange(change.new))
        draft.edit(change.old, with: text)
        typedAt = change.new.upperBound
        openAt = moved(openAt, change.old, change.new.count)
        shift(change.old, change.new.count)
        let edit = TextEdit(range: change.old, text: text)
        let moves = Moves([edit])
        kept?.follow(moves)
        if let last = goal {
            goal = (moves.range(last.range), last.atTop, last.smooth, last.flash.map(moves.range))
        }
        code?.take([edit], carets: [], moves)
        finding.edited(moves)
        job?.follow(moves)
    }

    // MARK: 让屏幕改什么

    /// 回车、退格、加粗这一类。返回假就照系统平常的来。`place` 说的是别处而不是光标那里。`isOwed` 是换走之前就答应了的。
    @discardableResult
    func press(_ key: TextKey, at place: NSRange? = nil, isOwed: Bool = false) -> Bool {
        cancelJump()
        settle()
        guard !isLocked, isOwed || admits(isComposing: isComposing), !isComposing, pending == nil, let select = place ?? selection, var change = draft.press(key, select: Range(select)!) else { return false }
        if place != nil { change.select = nil }
        apply(change)
        scheduleSave()
        return true
    }

    /// 几千处一起改的，并成一大段换一次，比一处处挪快得多。
    private func merged(_ edits: [TextEdit]) -> [TextEdit] {
        guard edits.count > 2000, let last = edits.first, let first = edits.last else { return edits }
        let end = last.range.upperBound + edits.reduce(0) { $0 + $1.text.utf16.count - $1.range.count }
        return [TextEdit(range: first.range.lowerBound..<last.range.upperBound, text: String(decoding: draft.units[first.range.lowerBound..<end], as: UTF16.self))]
    }

    private func step(redo: Bool) {
        settle()
        guard !isLocked, !isComposing, admits(), let change = redo ? draft.redo() : draft.undo() else { return }
        apply(change)
        if let range = change.select { bring(range) }
        scheduleSave()
    }

    /// 别处算好的一处或几处改动，算一步撤销。
    func change(_ change: TextChange) {
        settle()
        guard !isLocked, !isComposing, !change.edits.isEmpty else { return }
        draft.edit(change, from: carets)
        apply(change)
        scheduleSave()
    }

    func words(in range: NSRange) -> String {
        let text = draft.text as NSString
        return NSMaxRange(range) <= text.length ? text.substring(with: range) : ""
    }

    func mark(_ ranges: [Range<Int>], now: Int?) {
        surface?.mark(ranges, now: now)
        code?.mark(ranges, now: now)
    }

    func grab() { if isCoding, let code { code.grab() } else { surface?.grab() } }

    /// 放回旧版本。
    func replace(with text: String) {
        finish()
        guard !isLocked, let change = draft.replace(with: text) else { return }
        apply(change)
        scheduleSave()
    }

    /// 光标在哪里，看是哪一面在写。还没摆好时照记下的那一份算。
    var selection: NSRange? {
        if let kept, kept.waiting.contains(mine) { return kept.select }
        return isCoding ? code?.selection ?? surface?.selection : surface?.selection ?? code?.selection
    }
    var isComposing: Bool { surface?.isComposing == true || code?.isComposing == true }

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
                    ?? tagged(words, line..<end)
                    ?? datedTask(words, line..<end)
            }
        }
        askAt = end == typedAt || found?.at == askAt ? found?.at : nil
        if askAt != quietAt { quietAt = nil }
        let now = askAt == nil || quietAt != nil ? nil : found
        if now != asking {
            (asking, chosen) = (now, 0)
            choices = now.map(list) ?? []
        }
        if !choices.isEmpty { spot = surface.caretBox?.offsetBy(dx: inset, dy: 0) }
    }

    /// 一行的开头打的 `/`，中文输入法里也可能是 `、`。
    private func commanded(_ words: NSString, _ before: Range<Int>) -> Asking? {
        let text = words.substring(with: NSRange(before)), lead = text.prefix { " \t>-*+0123456789.[]".contains($0) }
        let rest = text.dropFirst(lead.count)
        guard rest.first == "/" || rest.first == "、", rest.count <= 12, !rest.dropFirst().contains(where: { $0.isWhitespace || $0 == "/" }) else { return nil }
        return Asking(kind: .command, at: before.lowerBound + lead.utf16.count, words: String(rest.dropFirst()))
    }

    /// 正打着的 `#标签`（避免拦截 `# ` 标题写法；库里已有标签时才补全）。
    private func tagged(_ words: NSString, _ before: Range<Int>) -> Asking? {
        guard !model.tags.isEmpty, !before.isEmpty else { return nil }
        let lineText = words.substring(with: NSRange(before))
        guard let hashIdx = lineText.lastIndex(of: "#") else { return nil }
        if hashIdx > lineText.startIndex {
            let prev = lineText[lineText.index(before: hashIdx)]
            guard prev == " " || prev == "\t" else { return nil }
        }
        let after = String(lineText[lineText.index(after: hashIdx)...])
        // 行首裸 `#` 可能是准备打 `# 标题`，至少打了一个标签字符（或前面有空格）才补全。
        if hashIdx == lineText.startIndex, after.isEmpty { return nil }
        guard after.count <= 24, !after.contains(where: { $0.isWhitespace || "#[]()".contains($0) }) else { return nil }
        let utf16Offset = lineText[..<hashIdx].utf16.count
        return Asking(kind: .tag, at: before.lowerBound + utf16Offset, words: after)
    }

    /// 待办行里正打着的 `@日子`（如 `- [ ] 交周报 @明`）。
    private func datedTask(_ words: NSString, _ before: Range<Int>) -> Asking? {
        guard !before.isEmpty else { return nil }
        let lineText = words.substring(with: NSRange(before))
        let trimmedLead = lineText.drop { $0 == " " || $0 == "\t" }
        let isTaskLine = trimmedLead.hasPrefix("- [ ] ") || trimmedLead.hasPrefix("* [ ] ") || trimmedLead.hasPrefix("+ [ ] ")
        guard isTaskLine, let atIdx = lineText.lastIndex(of: "@"), atIdx > lineText.startIndex else { return nil }
        let prev = lineText[lineText.index(before: atIdx)]
        guard prev == " " || prev == "\t" else { return nil }
        let after = String(lineText[lineText.index(after: atIdx)...])
        guard after.count <= 16, !after.contains(where: \.isWhitespace) else { return nil }
        let utf16Offset = lineText[..<atIdx].utf16.count
        return Asking(kind: .date, at: before.lowerBound + utf16Offset, words: after)
    }

    private func list(_ asking: Asking) -> [Choice] {
        switch asking.kind {
        case .link:
            // 别的来源里的连不过去，不列。
            let cards = Array(near.lazy.filter { [doc] in $0.id != doc && $0.original == nil && (asking.words.isEmpty || $0.name.localizedStandardContains(asking.words) || $0.stem.localizedStandardContains(asking.words)) }.prefix(12))
            let twins = Dictionary(cards.map { ($0.name, 1) }, uniquingKeysWith: +)
            var out = cards.map { card in
                Choice(name: card.name, symbol: "doc.text", note: twins[card.name]! > 1 ? card.folder.isEmpty ? model.place(card.place)?.name ?? "/" : card.folder : "") { [weak self] in self?.link(to: card) }
            }
            // 支持 `[[#小节` 与 `[[文档#小节` 补全（不破坏名字本身带 `#` 的文档）。
            if let hashPos = asking.words.firstIndex(of: "#") {
                let docPart = String(asking.words[..<hashPos])
                let secQuery = String(asking.words[asking.words.index(after: hashPos)...])
                if docPart.isEmpty {
                    let matched = headings.map(\.text).filter { secQuery.isEmpty || $0.localizedStandardContains(secQuery) }.prefix(10)
                    out += matched.map { h in
                        Choice(name: "#" + h, symbol: "number") { [weak self] in self?.completeBracketLink("#\(h)") }
                    }
                } else if let targetCard = near.first(where: { $0.stem == docPart || $0.name == docPart || $0.path == docPart + ".md" }) {
                    if targetHeadingsCache?.target == targetCard.path, let cached = targetHeadingsCache?.headings {
                        let matched = cached.filter { secQuery.isEmpty || $0.localizedStandardContains(secQuery) }.prefix(10)
                        let linkDoc = target(of: targetCard) ?? docPart
                        out += matched.map { h in
                            Choice(name: "\(targetCard.name)#\(h)", symbol: "number") { [weak self] in self?.completeBracketLink("\(linkDoc)#\(h)") }
                        }
                    } else {
                        preloadHeadings(for: targetCard)
                    }
                }
            }
            return out
        case .tag:
            let q = asking.words
            let matched = model.tags.filter { q.isEmpty || $0.name.localizedStandardContains(q) }.prefix(12)
            return matched.map { tag in
                Choice(name: "#" + tag.name, symbol: "number", note: "\(tag.count)") { [weak self] in
                    self?.replaceAskingToken(with: "#" + tag.name)
                }
            }
        case .date:
            let now = Templates.Moment.from(.now)
            let seeds = asking.words.isEmpty ? ["今天", "明天", "后天", "下周一", "下周五"] : [asking.words] + ["今天", "明天", "后天", "下周一", "下周二", "下周三", "下周四", "下周五", "下周六", "下周日"].filter { $0.hasPrefix(asking.words) && $0 != asking.words }
            var seen = Set<String>()
            var items: [Choice] = []
            for word in seeds {
                guard let resolvedToken = TaskDates.complete(word, now: now), seen.insert(word + resolvedToken).inserted else { continue }
                let note = String(resolvedToken.dropFirst())
                items.append(Choice(name: word, symbol: "calendar", note: note) { [weak self] in
                    self?.replaceAskingToken(with: resolvedToken)
                })
            }
            return items
        case .command:
            let found = FormatItem.commands.filter { $0.matches(asking.words) }
            // 说得正好的排在前面。
            return (found.filter { $0.isExactly(asking.words) } + found.filter { !$0.isExactly(asking.words) }).map { item in Choice(name: item.name, symbol: item.symbol) { [weak self] in self?.put(item) } } + helps(asking)
        }
    }

    private func preloadHeadings(for targetCard: DocCard) {
        let wantedPath = targetCard.path
        Task {
            guard let opened = try? await model.library.open(targetCard.id, quietly: true) else { return }
            let hs = analyze(opened.text).headings.map(\.text)
            targetHeadingsCache = (wantedPath, hs)
            if let cur = asking, cur.kind == .link {
                choices = list(cur)
            }
        }
    }

    private func completeBracketLink(_ inner: String) {
        guard let surface, let asking else { return }
        let end = surface.selection.location, start = asking.at + 2
        let rest = (surface.words.string as NSString).substring(from: end).hasPrefix("]]") ? 2 : 0
        let text = inner + "]]", caret = start + text.utf16.count
        apply(TextChange(edits: [TextEdit(range: start..<end + rest, text: text)], select: caret..<caret), isFresh: true)
        scheduleSave()
    }

    private func replaceAskingToken(with replacement: String) {
        guard let surface, let asking else { return }
        let end = surface.selection.location
        let caret = asking.at + replacement.utf16.count
        apply(TextChange(edits: [TextEdit(range: asking.at..<end, text: replacement)], select: caret..<caret), isFresh: true)
        scheduleSave()
    }

    /// 列着东西的时候，上下键、回车、esc 归它用。
    func choose(_ step: ChoiceStep) -> Bool {
        guard !choices.isEmpty else {
            guard step == .cancel, let job else { return false }
            job.dismiss()
            return true
        }
        switch step {
        case .up: chosen = (chosen + choices.count - 1) % choices.count
        case .down: chosen = (chosen + 1) % choices.count
        case .accept: choose(choices[min(chosen, choices.count - 1)])
        case .cancel: (quietAt, asking, choices) = (askAt, nil, [])
        }
        return true
    }

    func choose(_ choice: Choice) {
        guard surface?.isComposing == false, admits() else { return }
        choice.act()
        if !choices.isEmpty { (asking, choices) = (nil, []) }
    }

    /// 和这一篇在同一处的。
    private var near: [DocCard] { model.docs.filter { [place = card.place] in $0.place == place } }

    /// 名字够说清楚是哪一篇的就写名字，同名的写上在哪里。名字里有链接自己要用的字，怎么写都读不回来的，就是空的。
    private func target(of goal: DocCard) -> String? {
        let files = Links.Catalog(near.map(\.path)), path = goal.path.hasSuffix(".md") ? String(goal.path.dropLast(3)) : goal.path
        return [goal.stem, path, "/" + path].first { name in
            guard let link = analyze("[[\(name)]]").links.first, link.target == name, link.anchor == nil else { return false }
            return Links.resolve(name, from: card.path, in: files) == [goal.path]
        }
    }

    /// 把正打着的 `[[…` 换成连到这一篇的链接。
    private func link(to card: DocCard) {
        guard let surface, let asking else { return }
        let end = surface.selection.location, name = target(of: card), start = name == nil ? asking.at : asking.at + 2
        let rest = (surface.words.string as NSString).substring(from: end).hasPrefix("]]") ? 2 : 0
        // 双链写不了的，写成普通的链接，一样点得过去。
        let text = name.map { $0 + "]]" } ?? String(Links.picture(card.path, from: self.card.path, label: card.name).dropFirst()), caret = start + text.utf16.count
        apply(TextChange(edits: [TextEdit(range: start..<end + rest, text: text)], select: caret..<caret), isFresh: true)
        scheduleSave()
    }

    /// 打的 `/…` 去掉，换成挑中的。
    private func put(_ item: FormatItem) {
        if dropCommand() { use(item) }
    }

    private func dropCommand() -> Bool {
        guard let surface, let asking else { return false }
        apply(TextChange(edits: [TextEdit(range: asking.at..<surface.selection.location, text: "")], select: asking.at..<asking.at), isFresh: true)
        return true
    }

    /// 能替人做的几件事，排在后面。这一行没有字的，说这一段的那几样就不列。
    private func helps(_ asking: Asking) -> [Choice] {
        let words = draft.text as NSString, line = words.substring(with: words.lineRange(for: NSRange(location: min(asking.at, words.length), length: 0)))
        let isBare = line.trimmingCharacters(in: .whitespacesAndNewlines).dropFirst() == asking.words
        return jobs.filter { $0.matches(asking.words) && !(isBare && $0.on == .selection) }.map { job in
            Choice(name: job.name, symbol: job.symbol) { [weak self] in if self?.dropCommand() == true { self?.start(job) } }
        }
    }

    /// 格式条上点的。行首正打着 `/…`，就当是从里面挑了这一样。
    func tap(_ item: FormatItem) {
        guard asking?.kind == .command, !choices.isEmpty else { return use(item) }
        put(item)
        (asking, choices) = (nil, [])
    }

    func use(_ item: FormatItem) {
        if let extra = item.extra {
            switch extra {
            case .underline: toggleUnderlineTag()
            case .queryBuilder: showsQueryBuilder = true
            case .picture, .ink: add(extra)
            }
        } else {
            press(item.key)
        }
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
        case let .words(range):
            reveal(range, smooth: true, flashRange: range)
        case let .heading(anchor): reveal(heading: anchor)
        }
    }

    func reveal(_ heading: Heading) {
        reveal(heading.range.lowerBound..<heading.range.lowerBound, atTop: true, smooth: true, flashRange: heading.range)
    }

    func cancelJump() {
        jumping?.cancel()
        jumping = nil
        surface?.clearFlash()
        code?.clearFlash()
    }

    /// 跳到的那一处亮一下。刚打开的要等排好了才知道在哪里。
    private func flash(_ range: Range<Int>, afterGlide glide: Task<Void, Never>? = nil) {
        guard range.lowerBound <= draft.units.count else { return }
        jumping?.cancel()
        jumping = Task {
            if let glide {
                await glide.value
                if Task.isCancelled { return }
            } else {
                try? await Task.sleep(for: .milliseconds(40))
                if Task.isCancelled { return }
            }
            if mode != .code { surface?.flash(range) }
            if mode != .page { code?.flash(range) }
        }
    }

    /// 翻到刚放进去的这一处亮一下，光标不动。
    func glance(at range: Range<Int>) {
        bring(range)
        flash(range)
    }

    /// 翻到这一处，光标也过去。
    func reveal(_ range: Range<Int>, atTop: Bool = false, smooth: Bool = false, flashRange: Range<Int>? = nil) {
        // 别处算好的位置，可能是改之前的。
        let range = range.clamped(to: 0..<draft.units.count)
        let targetFlash = flashRange?.clamped(to: 0..<draft.units.count)
        if let kept, kept.waiting.contains(mine) {
            goal = (range, atTop, smooth, targetFlash)
        }
        var glide: Task<Void, Never>?
        if let code {
            code.take([], carets: [range], Moves([]))
            if smooth, isCoding {
                glide = code.jump(NSRange(range), atTop: atTop)
            } else {
                code.show(NSRange(range), atTop: atTop)
            }
        }
        guard let surface, range.upperBound <= surface.words.length else {
            if let targetFlash { flash(targetFlash, afterGlide: glide) }
            return
        }
        surface.rewrite(select: NSRange(location: range.lowerBound, length: 0)) { _ in }
        repaint()
        if smooth, !isCoding {
            fill(to: range.upperBound + Self.sight)
            glide = surface.jump(NSRange(range), atTop: atTop)
            if isCoding { code?.show(NSRange(range), atTop: atTop) }
        } else {
            bring(range, atTop: atTop)
        }
        if let targetFlash {
            flash(targetFlash, afterGlide: glide)
        }
    }

    /// 翻过去之前，到那里为止的样子先涂好，不然翻到了又会挪开。
    private func bring(_ range: Range<Int>, atTop: Bool = false) {
        fill(to: range.upperBound + Self.sight)
        surface?.show(NSRange(range), atTop: atTop)
        if isCoding { code?.show(NSRange(range), atTop: atTop) }
    }

    /// `isFresh` 的还没告诉过 `draft`。`from` 那一面已经是改过的样子了。
    func apply(_ change: TextChange, isFresh: Bool = false, from source: (any CodeSurface)? = nil) {
        if isFresh { for edit in change.edits { draft.edit(edit.range, with: edit.text) } }
        let edits = merged(change.edits), moves = Moves(change.edits)
        kept?.follow(moves)
        if let next = change.select { kept?.select = NSRange(next) }
        if let last = goal {
            goal = (moves.range(last.range), last.atTop, last.smooth, last.flash.map(moves.range))
        }
        if source == nil { code?.take(edits, carets: isCoding ? change.carets : [], moves) }
        finding.edited(moves)
        job?.follow(moves)
        guard let surface else { return refreshState() }
        // 没说选中哪里，光标就跟着原来的字走。
        let select = change.select.map { NSRange($0) } ?? moves.range(surface.selection)
        isOwn = true
        // 从后往前排的，挨个改过去位置不会错。
        surface.rewrite(select: select) { text in
            for edit in edits { text.replaceCharacters(in: NSRange(edit.range), with: edit.text) }
        }
        isOwn = false
        if let select = change.select, select.isEmpty { typedAt = select.lowerBound }
        if openAt != Self.nowhere { openAt = moves.range(openAt) }
        for edit in edits { shift(edit.range, edit.text.utf16.count) }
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
    func paragraph(at place: Int) -> NSRange {
        let words = (surface?.words.string ?? draft.text) as NSString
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
        return hidden.isEmpty ? nil : Self.masked(text.string, hidden)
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

    func fetchPicture(_ target: String) {
        pictures.toggleFetch(target, in: model)
    }

    func openPicture(_ target: String) {
        Motion.run(Motion.quick) {
            viewingPicture = target
        }
    }

    /// 图改过了，重新取一遍。
    func refreshPictures() {
        pictures.forget()
        ticket = 0
        repaint()
    }

    /// 附件放在这一篇旁边的“附件”里，引用照相对路径写，换别的软件打开也看得到。
    func insert(image: PlatformImage) {
        guard !isLocked, admits(), let (name, bytes) = image.file else { return }
        Task { await model.attempt { try await attach(bytes, name: name, folder: "附件") } }
    }

    /// 从别处拖进来、拷过来的图片文件，名字和原来的一样。返回里面有没有图。
    @discardableResult
    func insert(files: [URL]) -> Bool {
        let pictures = files.filter { UTType(filenameExtension: $0.pathExtension)?.conforms(to: .image) == true }
        guard !pictures.isEmpty, !isLocked, admits() else { return false }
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
        while isComposing { try? await Task.sleep(for: .milliseconds(500)) }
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
        // 正选着字就等一等，不然文件放好了，正文里却没有它。
        while isComposing { try await Task.sleep(for: .milliseconds(200)) }
        press(.insert(block: Links.picture(path, from: card.path)), isOwed: true)
        return path
    }

    // MARK: 存

    /// 停笔一小会儿就存，一直不停笔也最多隔五秒。
    func scheduleSave() {
        refreshState()
        if !isWaiting {
            isWaiting = true
            model.tabs.keep(doc)
        }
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

    /// 自己就会写进文件。关了的话要按 ⌘S 才写，平时只留底稿。
    static var savesItself: Bool { UserDefaults.standard.object(forKey: "savesItself") as? Bool ?? true }

    /// 停笔了、切走了、要关窗口了。
    func save() async { Self.savesItself ? await saveNow() : await keepAside() }

    /// 不要没存的那些字，回到文件里的样子。
    func discard() async {
        finish()
        if let change = draft.replace(with: saved.text) { apply(change) }
        await saveNow()
    }

    /// 存、重读、并进别处的，一次只做一样，不然你一版我一版对不上。
    private func alone(_ work: @escaping () async -> Void) async {
        while let writing { await writing.value }
        // 做完由它自己把 `writing` 清掉。留给等着的人清，别的等着的人先醒来，看到的还是这一次，就在原地打转了。
        let one = Task {
            await work()
            writing = nil
        }
        writing = one
        await one.value
    }

    /// 存的时候又写了字就接着再存。
    func saveNow() async {
        await alone { [self] in
            settle()
            unsavedSince = nil
            if draft.text != saved.text { await write() }
        }
        await calm()
    }

    // MARK: 编码

    /// 换进来的几行，换行照这一篇的。混着的就照给的样子。
    func even(_ words: String) -> String { coding.newline == .crlf ? fitted(words) : words }

    /// 从外面贴进来的，换行照这一篇的来。
    func fitted(_ words: String) -> String { Coding(.utf8, coding.newline == .crlf ? .crlf : .lf).unify(words) }

    /// 改存成别的编码、别的换行，马上写进文件。存不下的字说清楚是哪一个，文件不动。
    func recode(_ new: Coding) async {
        guard new != coding, !isLocked else { return }
        finish()
        await alone { [self] in
            await model.attempt {
                while true {
                    let text = draft.text
                    switch try await model.library.save(doc, text: text, from: saved.version, coding: new) {
                    case let .written(version):
                        (coding, saved, trouble, hasRescue) = (new, (text, version), nil, false)
                        return model.store.wrote(doc, by: ear)
                    case let .changedOnDisk(theirs, version):
                        guard try await takeIn(theirs, version) else { throw Trouble(.other, "“\(card.name)”刚在别处改过，等它合好了再改一次") }
                    }
                }
            }
        }
        await rest()
    }

    /// 认错了编码，照人说的重新读。读不通就还是原来的样子。
    func reread(as encoding: TextCodec.Encoding) async {
        finish()
        // 重读会把没存进去的盖掉，得先存好。
        for _ in 0..<5 {
            if Self.savesItself { await saveNow() }
            guard draft.text == saved.text else { break }
            await alone { [self] in
                await model.attempt {
                    let fresh = try await model.library.reopen(doc, as: encoding)
                    // 读的时候又写了字，这一份就不算。
                    settle()
                    guard !isComposing, draft.text == saved.text else { return }
                    (coding, saved) = (fresh.coding, (fresh.text, fresh.version))
                    if let change = draft.replace(with: fresh.text) { apply(change) }
                }
            }
            if draft.text == saved.text { return await calm() }
        }
        if trouble == nil { model.trouble = "“\(card.name)”还有没存的字，存好了再换编码" }
        await rest()
    }

    private func write() async {
        do {
            while draft.text != saved.text {
                let text = draft.text
                switch try await model.library.save(doc, text: text, from: saved.version, coding: coding) {
                case let .written(version):
                    (saved, hasRescue) = ((text, version), false)
                    model.store.wrote(doc, by: ear)
                case let .changedOnDisk(theirs, version):
                    guard try await takeIn(theirs, version) else { return scheduleSave() }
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
            hasRescue = true
            if !isKnown { model.trouble = why.message }
        } catch { model.trouble = "\(why.message)。\(Self.lost(error))" }
        save(after: .seconds(30))
    }

    private static func lost(_ error: any Error) -> String { "这台设备上也留不下，先把字拷贝出来：\(error.localizedDescription)" }

    private var rescue: Rescue { Rescue(card, text: draft.text, base: saved.text, version: saved.version) }

    /// 不写进文件，只在应用自己这里留一份。
    func keepAside() async {
        settle()
        guard draft.text != saved.text else { return await calm() }
        do {
            try await model.library.rescue(rescue)
            hasRescue = true
        } catch { model.trouble = "“\(card.name)”还没存。\(Self.lost(error))" }
    }

    /// 存好了，或者改回了原样，留着的那份就不要了。还有没存的就接着等。
    private func calm() async {
        isWaiting = draft.text != saved.text
        if !isWaiting {
            (trouble, unsavedSince) = (nil, nil)
            if hasRescue {
                hasRescue = false
                await model.library.forgetRescue(doc)
            }
        }
        refreshState()
    }

    /// 别的事做完了：没有要存的就算了，有就接着存。
    private func rest() async { draft.text == saved.text ? await calm() : scheduleSave() }

    /// 存不进去的字已经另存了一份，这一篇回到磁盘上的样子。
    func letGo() async {
        finish()
        if let change = draft.replace(with: saved.text) { apply(change) }
        await save()
    }

    /// 别处改过这一篇，并进来。输入法还没定下来，就等它定下来。
    private func catchUp() {
        isBehind = true
        guard catching == nil else { return }
        catching = Task {
            defer { catching = nil }
            while isBehind, !Task.isCancelled {
                isBehind = false
                pictures.forget()
                await alone { [self] in
                    await model.attempt {
                        let fresh = try await model.library.open(doc)
                        if fresh.version != saved.version, try await !takeIn(fresh.text, fresh.version) { return isBehind = true }
                        (card, coding) = (fresh.card, fresh.coding)
                    }
                }
                while isComposing, !Task.isCancelled { try? await Task.sleep(for: .milliseconds(200)) }
                await rest()
            }
        }
    }

    /// 两边改的合成一份。合不到一起，我写的留在这里，别处的另存一份，两份都在。输入法里的字还没定下来就不动，返回假。
    private func takeIn(_ theirs: String, _ version: String) async throws -> Bool {
        while true {
            settle()
            if isComposing { return false }
            let mine = draft.text, base = saved.text
            // 几十兆的合起来要一会儿，不在这里等。
            let result = mine == base ? .merged(theirs) : await Task.detached { Merge.text(base: base, mine: mine, theirs: theirs) }.value
            settle()
            if isComposing { return false }
            // 合的时候又写了字，重来。
            guard draft.text == mine else { continue }
            if case let .merged(text) = result {
                saved = (theirs, version)
                // 别处改的标题，链接由那边跟着改，这里不问。
                titles = nil
                if let change = draft.replace(with: text) { apply(change) }
            } else {
                let name = Library.clashName(for: card.path, device: DeviceName.current)
                _ = try await model.library.create(in: card.place, folder: card.folder, name: name, text: theirs)
                saved = (theirs, version)
            }
            return true
        }
    }

    func refreshState() {
        (canUndo, canRedo) = (draft.canUndo, draft.canRedo)
        outlining?.cancel()
        outlining = Task {
            // 大文件停久一点再数，不和打字抢。
            try? await Task.sleep(for: .milliseconds(size > 1 << 20 ? 1500 : 300))
            guard !Task.isCancelled else { return }
            if let code {
                let (units, lines, language) = (draft.units, draft.lines, tongue)
                let work = Task.detached { try Folds.Section.all(in: units, lines: lines, language: language) }
                let folds = try? await withTaskCancellationHandler { try await work.value } onCancel: { work.cancel() }
                guard !Task.isCancelled else { return }
                if let folds, lines == draft.lines { code.know(folds) }
                if let places = folding, !places.isEmpty { code.shutPlaces = places }
                folding = nil
            }
            let text = draft.text, isPlain = draft.isPlain
            let (headings, count) = await Task.detached { (isPlain ? [] : analyze(text).headings, text.count { !$0.isWhitespace }) }.value
            guard !Task.isCancelled else { return }
            (self.headings, self.count) = (headings, count)
            watchTitles()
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
        let pictureTarget = look.picture?.target
        return LineFragment(
            element,
            look: look,
            page: page,
            sight: pictureTarget.flatMap { pictures.sight($0) },
            pictureAlpha: { [pictures] in pictureTarget.map { pictures.alpha($0) } ?? 1 }
        )
    }
}

extension Editor.Pending? {
    /// 编辑器手里的位置，在屏幕上是哪里；反过来也要能算。
    func shown(_ place: Int) -> Int {
        guard let change = self, place >= change.old.upperBound else { return place }
        return place + change.new.count - change.old.count
    }

    func known(_ place: Int) -> Int {
        guard let change = self, place > change.new.lowerBound else { return place }
        return place >= change.new.upperBound ? place - change.new.count + change.old.count : min(place, change.old.upperBound)
    }

    /// 连着几处合成一段。
    mutating func hear(_ edited: NSRange, _ delta: Int) {
        let now = edited.location..<NSMaxRange(edited), before = edited.location..<(NSMaxRange(edited) - delta)
        guard let last = self else { return self = Editor.Pending(old: before, new: now) }
        let start = min(last.new.lowerBound, before.lowerBound), end = max(last.new.upperBound, before.upperBound)
        self = Editor.Pending(old: start..<last.old.upperBound + end - last.new.upperBound, new: start..<end + delta)
    }
}

extension PageStyle: @MainActor Equatable {
    static func == (a: PageStyle, b: PageStyle) -> Bool {
        a.skin == b.skin && a.size == b.size && a.width == b.width && a.margin == b.margin && a.isCompact == b.isCompact
    }
}
