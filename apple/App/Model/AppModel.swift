import Foundation
import MarkioLibrary
import MarkioText
import Observation
#if os(macOS)
import AppKit
#endif

/// 一个窗口看着什么、开着哪一篇。数据是几个窗口共用的，都从 `store` 来。
@MainActor @Observable
final class AppModel {
    /// 侧栏里选中的一项，手机上是当前这一页。
    enum Section: Hashable {
        case shelf, all, todos, search, bin
        case book(Book.ID), place(Place.ID), tag(String)
    }

    /// 打开哪一篇的哪里。写明是哪一篇，正让开的那一篇就不会抢先收走。
    struct Goal: Equatable {
        var doc: DocID, spot: Spot
    }

    enum Spot: Equatable {
        case words(Range<Int>), heading(String)
    }

    let store: Store
    /// 刚才没做成的事，说一句就好。
    var trouble: String?
    var section: Section? = .shelf {
        didSet {
            switch section {
            case .shelf, .all, .todos, .search:
                // 再点一下底栏的“文件”，回到最外面一层。
                if section == .all { inside = nil }
                root = section ?? .shelf
            default: break
            }
        }
    }
    /// 文集、标签这些是从哪一页走进去的，退出来还回到那里。
    private(set) var root = Section.shelf
    /// 手机上在“文件”里走到了哪一层。
    var inside: Inside?
    enum Inside: Hashable { case folder(Where), all }
    /// 正打开的一篇。电脑和平板上，空的就是停在书架这一边。
    var doc: DocID? {
        didSet {
            guard doc != oldValue else { return }
            showsPhoneOutline = false
            turned(oldValue, doc)
            hurry()
            if let doc, isDesk { tabs.use(doc) }
            // 手机上没有标签，看完离开就是关掉，下次点进来还在原处。
            if !isDesk, let oldValue, let card = known(oldValue) {
                keepView(oldValue)
                tabs.leave(card)
            }
            touched()
        }
    }
    /// 从哪一篇换到哪一篇。由拿着编辑器的那一层给，不等界面来说。
    @ObservationIgnored var turned: (_ old: DocID?, _ new: DocID?) -> Void = { _, _ in }
    /// 只有一篇的窗口：没有侧栏、标签和书架。
    let isAlone: Bool
    /// 开着的标签。手机上没有，一次只看一篇。
    let tabs = Tabs()
    let side = SideState()
    var isDesk = false
    /// 第几个到前面来的，大的在前。没开着的、只有一篇的是零。
    @ObservationIgnored var rank = 0
    /// 把这个窗口拿到最前面来，由窗口自己给。
    @ObservationIgnored var comeUp: () -> Void = {}
    #if os(macOS)
    /// 摸得到这个窗口的一小块。
    @ObservationIgnored weak var grip: NSView?
    #endif
    /// 这个窗口叫什么，重开以后还是它，助手停在哪里照着放。由窗口自己给。
    @ObservationIgnored var mark = UUID().uuidString
    /// 上次开着的放回来过了，从这以后才记。
    @ObservationIgnored var isRestored = false
    /// 正在树里、搜索里一个一个点着看，光标留在那边。
    @ObservationIgnored var isBrowsing = false
    /// 打开过的、不在书架里的：文字文件，和单独打开的。
    @ObservationIgnored private var papers: [DocID: DocCard] = [:]
    private var trail = Trail()
    /// 正要去的那一个。读得慢的回来时已经又点了别的，就不算了。
    @ObservationIgnored private var heading: AnyHashable?
    /// 正开着的那一篇，光标在哪里。
    @ObservationIgnored var here: () -> Int = { 0 }
    /// 打开以后翻到哪里：搜索、反向链接、指到某一节的链接点进来用。
    var goal: Goal?
    /// 要起名字的新文集，放在哪个来源里。
    var naming: Place.ID?
    /// 正要改名的、正要删掉的文集。
    var renaming: Book?
    var trashing: Book?
    /// 要删掉的文件，里面有装着东西的文件夹，等一句准话。
    var throwing: [Where] = []
    /// 正在挑移动到哪里。
    var moving: [Where] = []
    /// 正给哪个标题换说法。
    var retitling: RetitleAsk?
    /// 正要带走哪几篇。
    var handing: HandoffAsk?
    /// 打开以后顺手翻出以前的版本。
    var historyOf: DocID?
    #if os(iOS)
    /// 正用系统的预览看着的文件。
    var previewing: URL?
    #endif
    /// 开着快速打开那个框。
    var quick: QuickOpen.Ask?
    @ObservationIgnored var noting: Task<Void, Never>?
    /// 这个窗口里开着的那一篇。别的窗口也许开着同一篇，不是这一个。由拿着编辑器的那一层给。
    @ObservationIgnored var editing: (DocID) -> Editor? = { _ in nil }
    /// 正开着的那一篇停在哪里、用哪种看法，由拿着编辑器的那一层给。
    @ObservationIgnored var stance: (DocID) -> Editor.Stance? = { _ in nil }
    /// 要关的这几个标签里有没存的字，等人说存不存。
    var closing: Set<DocID> = []
    /// 正在挑要打开的文件。
    var isPicking = false
    #if os(iOS)
    /// 正要另存的，挑好放在哪里就写。
    var copying: Copying?
    #endif
    /// 开着设置那一页，以及从具体入口跳过去时优先展开的分类。
    var isSetting = false
    var preferredSettingsTab: SettingsCategory?
    /// 宽屏下大纲跟窗口走，换篇不合上。
    var showsOutline = UserDefaults.standard.bool(forKey: "showsOutline") {
        didSet {
            UserDefaults.standard.set(showsOutline, forKey: "showsOutline")
            if showsOutline, isDesk { talk.close() }
        }
    }
    /// 手机上大纲是半屏弹层，换篇时收起。
    var showsPhoneOutline = false
    /// 正在添加、修、断开哪个来源。
    var placing: PlaceTask?
    /// 正在盘点哪一处来源的附件。
    var attachmentsPlace: Place?
    /// 资料库字数与每月统计弹层。
    var showsLibraryStats = false
    /// 随手记弹层（iOS / 快捷入口）。
    var showsQuickNoteSheet = false
    /// 导入向导弹层与刚导完一批的底部“撤销”条。
    var showsImportSheet = false
    var lastImportUndo: ImportUndoTicket?
    /// 网页剪藏弹层（空字串表示空白输入，非空表示带入待确认网址）。
    var webClipInitialUrl: String?
    /// 订阅阅读弹层（窄屏或命令直接唤起）。
    var showsFeedsSheet = false
    /// 公众号与多平台发布预览弹层。
    var publishingDoc: DocID?
    /// 静态网站文件夹导出披露弹层。
    var siteExportScope: SiteExportScope?
    /// 笔记关系图弹层（这一篇附近 1-3 层，或全库关系图）。
    var graphScope: GraphScope?
    /// 自建服务端 `/api/v1/*` 单篇公开、整本公开与访客问题弹层。
    var serverNotePublishDoc: DocID?
    var serverBookPublishTarget: ServerBookPublishTarget?
    var serverQuestionsPlace: Place.ID?

    func serverSite(for place: Place.ID) -> ServerSiteInfo? { store.serverSites[place] }
    var firstServerPlace: Place.ID? { places.first(where: { store.serverSites[$0.id] != nil })?.id }

    func toggleOutline(isNarrow: Bool) {
        if isNarrow {
            showsPhoneOutline.toggle()
        } else {
            showsOutline.toggle()
        }
    }
    /// 刚新建的那一篇，打开就能写，不用再点一下。
    @ObservationIgnored var fresh: DocID?

    init(_ store: Store, doc: DocID? = nil) { (self.store, self.doc, isAlone) = (store, doc, doc != nil) }

    var library: Library { store.library }
    var places: [Place] { store.places }
    var status: [Place.ID: PlaceStatus] { store.status }
    var docs: [DocCard] { store.docs }
    var books: [Book] { store.books }
    var tags: [TagCount] { store.tags }
    /// 这个窗口里和它说的话。
    @ObservationIgnored private(set) lazy var talk = Talk(self)
    var isLoaded: Bool { store.isLoaded }

    func refresh() async throws { try await store.refresh() }

    /// 做一件事，没做成就告诉用户，不吞掉。
    @discardableResult
    func attempt<T>(_ work: () async throws -> T) async -> T? {
        do {
            return try await work()
        } catch is CancellationError {
        } catch {
            trouble = error.localizedDescription
        }
        return nil
    }

    // MARK: 取

    func card(_ id: DocID) -> DocCard? { store.cards[id] }

    /// 合不上的另一份，原来那篇叫什么。
    func clashName(_ copy: DocCard) -> String { copy.original.flatMap(card)?.name ?? copy.name }
    func place(_ id: Place.ID) -> Place? { places.first { $0.id == id } }
    func book(_ id: Book.ID) -> Book? { books.first { $0.id == id } }

    /// 两份合不上，等人来选的。
    var clashes: [DocCard] { docs.filter { $0.original != nil && isWritable($0.place) } }
    /// 等多久都不会自己好的来源。
    var broken: [Place] { places.filter { status[$0.id]?.needsYou() == true } }

    /// 哪个来源、出了什么事，一句话。话里已经有名字的不再说一遍。
    func complaint(of place: Place) -> String {
        let why = status[place.id]?.trouble?.message ?? ""
        return why.contains("“\(place.name)”") ? why : "\(place.name)：\(why)"
    }

    func docs(in section: Section) -> [DocCard] {
        switch section {
        case let .book(id): docs.filter { Book.id(of: $0) == id }
        case let .place(id): docs.filter { $0.place == id }
        // 标签的要去索引里问。
        case .tag: []
        default: docs
        }
    }

    func title(of section: Section) -> String {
        switch section {
        case let .book(id): book(id)?.name ?? ""
        case let .place(id): place(id)?.name ?? ""
        case let .tag(name): "#" + name
        case .shelf: "书架"
        case .all: "文档"
        case .todos: "待办"
        case .search: "搜索"
        case .bin: "回收站"
        }
    }

    /// 几个来源看着不一样时，才值得说一篇在哪里。
    var showsPlaces: Bool { Set(places.map(\.symbol)).count > 1 }

    // MARK: 做

    private static let nowhere = "没有能写的来源，先添加一个文件夹"

    /// 在这一栏里新建放到哪里。只看不改的没有地方放。
    func room(in section: Section?) -> (place: Place.ID, folder: String)? {
        switch section {
        case let .book(id): book(id).flatMap { isWritable($0.place) ? ($0.place, $0.folder) : nil }
        case let .place(id): isWritable(id) ? (id, "") : nil
        default: writable.first.map { ($0.id, "") }
        }
    }

    /// 新的放到正看着的地方：停在哪个文集、哪个来源里，就在那里；不然是树里停着的那个文件夹。都不能写，才放到头一个能写的来源。
    var room: Where? {
        let isInside = switch section {
        case .book, .place: doc == nil || !isDesk
        default: false
        }
        if isInside, let own = room(in: section) { return Where(place: own.place, path: own.folder) }
        if !isDesk, section == .all, case let .folder(own) = inside, isWritable(own.place) { return own }
        if isDesk, let own = side.tree.room, isWritable(own.place), own.path.isEmpty || node(own)?.kind == .folder { return own }
        return writable.first.map { Where(place: $0.id, path: "") }
    }

    /// 在正看着的地方新建一篇。
    func newDoc() async {
        guard let room else { return trouble = Self.nowhere }
        await create(in: room.place, folder: room.path, name: "未命名", text: "")
    }

    /// 今天的日记，有就打开，没有就新建（支持设置里的文件夹、文件名格式和模板）。
    func today() async {
        await openDailyNote(for: Templates.Moment.from(.now).day)
    }

    /// 这里的日历上是哪一天。
    static func day(_ date: Date, _ zone: TimeZone = .current) -> String { date.formatted(Date.ISO8601FormatStyle(timeZone: zone).year().month().day().dateSeparator(.dash)) }

    /// 新建一篇，不打开它。
    func add(in place: Place.ID, folder: String, name: String, text: String) async -> DocCard? {
        let card = await attempt { try await library.create(in: place, folder: folder, name: name, text: text) }
        await attempt { try await refresh() }
        return card
    }

    func create(in place: Place.ID, folder: String, name: String, text: String) async {
        guard let card = await add(in: place, folder: folder, name: name, text: text) else { return }
        fresh = card.id
        show(card.id)
    }

    /// 写完离开了。没收拾成也不要紧，还是原来的样子。
    func tidy(_ id: DocID) async { try? await library.tidy(id) }

    /// 去某一页，正开着的那一篇让开。
    func go(to section: Section) {
        heading = nil
        if doc != nil { trail.leave(step) }
        (self.section, doc) = (section, nil)
    }

    /// `isPassing` 是只看一眼，再点另一篇就换掉它。
    func show(_ id: DocID, at spot: Spot? = nil, isPassing: Bool = false) {
        heading = id
        if known(id) != nil { return land(id, spot, isPassing) }
        // 不在书架里的文字文件、单独打开的，先问清楚叫什么、在哪里。
        Task { await head(for: id, spot, isPassing) { id } }
    }

    /// 要读一下才知道是哪一篇的。读的时候又点了别的，后点的算数。
    func head(for goal: some Hashable, _ spot: Spot?, _ isPassing: Bool, _ find: () async throws -> DocID) async {
        heading = goal
        guard let id = await attempt(find) else { return }
        // 不在书架里的先认识一下，标签上要写名字。
        if known(id) == nil {
            guard let card = await attempt({ try await self.find(id) }) else { return }
            remember(card)
        }
        if heading == AnyHashable(goal) { land(id, spot, isPassing) }
    }

    /// 退一步：卡片开着就先收卡片，正写着的先停下，写出来的字还摆着。没有卡片了，才退出这一篇。
    func stepBack() {
        guard !isDesk, let run = doc.flatMap(editing)?.job else { return doc = nil }
        if run.isRunning { run.stop() } else { run.dismiss() }
    }

    private func land(_ id: DocID, _ spot: Spot?, _ isPassing: Bool) {
        if doc != id || spot != nil { trail.leave(step) }
        isBrowsing = isPassing
        if isDesk { addTab(id, isPassing: isPassing) }
        (goal, doc) = (spot.map { Goal(doc: id, spot: $0) }, id)
    }

    func show(_ id: DocID, at words: Range<Int>?, isPassing: Bool = false) { show(id, at: words.map(Spot.words), isPassing: isPassing) }

    /// 打开它，顺手翻出以前的版本。
    func showHistory(_ own: Where) async {
        guard let id = await attempt({ try await library.id(of: own.path, in: own.place) }) else { return }
        historyOf = id
        show(id)
    }

    // MARK: 标签

    /// 书架里的，和打开过的不在书架里的。
    func known(_ id: DocID) -> DocCard? { card(id) ?? papers[id] }

    private func addTab(_ id: DocID, isPassing: Bool = false) {
        guard let card = known(id) else { return }
        // 只看一眼的要让开了，记下它停在哪里。
        if isPassing, tabs[id] == nil, let old = tabs.list.first(where: \.isPassing) { keepView(old.id) }
        tabs.open(card, after: doc, isPassing: isPassing)
    }

    /// 记下这一篇现在停在哪里、用哪种看法，再打开时还在原处。
    func keepView(_ id: DocID) {
        guard let stance = stance(id), let card = known(id) else { return }
        tabs.views[id] = Session.Tab(
            doc: id, place: place(card.place) == nil ? nil : card.place, path: card.path, view: stance.mode.saved, select: [Range(stance.select) ?? 0..<0], top: stance.top, folded: stance.folded)
    }

    func remember(_ card: DocCard) { papers[card.id] = card }

    /// 现在叫什么、在哪里。配置、日志这些不在书架里，编号还记着，文件也许已经没了，看一眼才知道。
    func find(_ id: DocID) async throws -> DocCard {
        if let card = card(id) { return card }
        // 单独打开的也许是几十兆的日志，不为了问个名字读一遍。
        let recents: [Recent] = await library.recents, url = try await library.url(of: id)
        let loose = recents.first { $0.id == id && $0.place == nil }
        let isThere = await Task.detached {
            let opened = url.startAccessingSecurityScopedResource()
            defer { if opened { url.stopAccessingSecurityScopedResource() } }
            return FileManager.default.fileExists(atPath: url.path(percentEncoded: false))
        }.value
        guard isThere else { throw Trouble(.notFound, "“\(url.lastPathComponent)”不在了，可能在别处被删掉或挪走了") }
        guard let loose else { return try await library.card(id) }
        return DocCard(id: id, place: id, path: url.lastPathComponent, name: loose.name, excerpt: "", modified: loose.date)
    }

    /// 关掉几个。`isForgetting` 是文件要没了，不留着让人恢复。
    func closeTabs(_ ids: Set<DocID>, isForgetting: Bool = false, isSure: Bool = false) async {
        guard !ids.isEmpty else { return }
        // 关了自动保存的，先问一句。
        if !isForgetting, !isSure, !Editor.savesItself, store.editors(ids).contains(where: \.isWaiting) { return closing = ids }
        for id in ids {
            await store.saveOne(id)
            // 恢复的时候光标还在原处。
            keepView(id)
        }
        let isHere = doc.map(ids.contains) ?? false
        // 那一篇没了，替它写着的也不要了。
        if isForgetting { for id in ids { editing(id)?.job?.close() } }
        isForgetting ? tabs.forget(ids) : tabs.close(ids)
        // 回到上一个看着的，都关完了就是书架。
        if isHere { (isBrowsing, doc) = (false, tabs.used.first) }
    }

    /// 最近关掉的那一个开回来。文件已经没了的跳过去，恢复再前面的一个。
    func reopenTab() async {
        while let last = tabs.closed.last?.tab.id {
            let card = try? await find(last)
            // 问的时候又关了、又恢复了别的，从头看起。
            guard tabs.closed.last?.tab.id == last else { continue }
            if let card { remember(card) }
            tabs.reopen(as: card)
            guard card != nil else { continue }
            heading = nil
            trail.leave(step)
            (isBrowsing, doc) = (false, last)
            return
        }
    }

    /// 换到这一个标签，接着写。
    func turn(to id: DocID?) {
        heading = nil
        guard id != doc else { return }
        trail.leave(step)
        (isBrowsing, doc) = (false, id)
    }

    private var step: Trail.Step { Trail.Step(doc: doc, place: doc == nil ? 0 : here()) }
    var canGoBack: Bool { trail.canGoBack }
    var canGoAhead: Bool { trail.canGoAhead }

    /// 在同一篇里跳走之前，记下从哪里来的。
    func leaving() { trail.leave(step) }

    func travel(back: Bool) {
        // 已经没了的跳过去。
        guard let next = trail.go(back: back, from: step, isThere: { $0.doc.map { known($0) != nil } ?? true }) else { return }
        (heading, isBrowsing) = (nil, false)
        guard let id = next.doc else { return doc = nil }
        // 关掉了的重新开，还只是看一眼，不会越退标签越多。
        if isDesk { addTab(id, isPassing: tabs[id]?.isPassing ?? true) }
        (goal, doc) = (Goal(doc: id, spot: .words(next.place..<next.place)), id)
    }

    /// 改了名、挪了位置的，标签上跟着变。没了的就当不认识，后退时不再去。
    func follow() async {
        for (id, card) in papers where !card.isLoose { papers[id] = try? await find(id) }
        tabs.follow(known)
    }

    /// 在树里出现一行，就地起名。
    func startNaming(in own: Where?, isFolder: Bool) {
        guard let own = own ?? room, isWritable(own.place) else { return trouble = Self.nowhere }
        side.show(.files)
        side.tree.expose(own)
        side.tree.naming = .new(in: own, isFolder: isFolder)
    }

    /// 接着写没存进去的那一篇。原来的打不开了，就照样另写一篇，字都在。
    func resume(_ one: Rescue) async {
        if (try? await library.open(one.id)) != nil { return show(one.id) }
        guard let place = writable.first else { return trouble = Self.nowhere }
        guard let card = await attempt({ try await library.rebuild(one, in: place.id) }) else { return }
        await attempt { try await refresh() }
        show(card.id)
    }

    /// 从系统里来的一个文件或者文件夹：已经在哪个来源里的，打开那一篇；文件夹添成来源；别的就单独打开。
    func open(_ url: URL) async -> DocID? {
        await attempt {
            var isFolder: ObjCBool = false
            let opened = url.startAccessingSecurityScopedResource()
            defer { if opened { url.stopAccessingSecurityScopedResource() } }
            if FileManager.default.fileExists(atPath: url.path(percentEncoded: false), isDirectory: &isFolder), isFolder.boolValue {
                let place = try await library.addFolder(url, name: nil)
                try await refresh()
                (doc, section) = (nil, .place(place.id))
                return nil
            }
            // 在哪个来源里的就是那里的那一个，不只文档；藏着的、不算那里的，才单独打开。
            if let spot = await library.spot(of: url), let id = try? await library.id(of: spot.path, in: spot.place) { return id }
            let card = try await library.open(file: url)
            remember(card)
            try await refresh()
            return card.id
        } ?? nil
    }

    /// 单独打开的一个文件，把它所在的文件夹整个加进来。看不看得到那个文件夹，要用户自己点头。
    func adopt(_ card: DocCard) async {
        #if os(macOS)
        guard let url = await attempt({ try await library.url(of: card.id) }) else { return }
        let panel = NSOpenPanel()
        (panel.canChooseDirectories, panel.canChooseFiles, panel.directoryURL, panel.prompt) = (true, false, url.deletingLastPathComponent(), "放进书架")
        guard panel.runModal() == .OK, let folder = panel.url else { return }
        _ = await open(folder)
        if let found = await library.find(url) { show(found) }
        #else
        isPicking = true
        #endif
    }

    /// 拖进来的抄一份放进这个文件夹，原来的不动。文件夹连里面的一起抄。
    func bring(_ urls: [URL], to place: Place.ID, folder: String) async {
        // 有一个抄不了，别的照样抄。
        for url in urls {
            await attempt {
                let opened = url.startAccessingSecurityScopedResource()
                defer { if opened { url.stopAccessingSecurityScopedResource() } }
                try await copy(url, to: place, folder: folder)
            }
        }
        await attempt { try await refresh() }
    }

    private func copy(_ url: URL, to place: Place.ID, folder: String) async throws {
        let name = url.lastPathComponent
        if try url.resourceValues(forKeys: [.isDirectoryKey]).isDirectory == true {
            let own = try await library.makeFolder(path: folder.isEmpty ? name : folder + "/" + name, in: place)
            for each in try FileManager.default.contentsOfDirectory(at: url, includingPropertiesForKeys: nil, options: .skipsHiddenFiles) { try await copy(each, to: place, folder: own) }
        } else {
            // 是什么文件还是什么文件，一个字节也不换。
            _ = try await library.attach(Data(contentsOf: url), name: name, folder: folder, in: place)
        }
    }

    /// 拖过来的一篇，放进这个文集。
    func move(_ id: DocID, into book: Book) async {
        guard let card = card(id), card.place == book.place, card.folder != book.folder else { return }
        await move(card, to: book.folder.isEmpty ? card.file : book.folder + "/" + card.file)
    }

    #if os(macOS)
    func reveal(_ id: DocID) async {
        if let url = await attempt({ try await library.url(of: id) }) { NSWorkspace.shared.activateFileViewerSelecting([url]) }
    }

    func reveal(_ book: Book) async {
        if let url = await attempt({ try await library.url(ofFolder: book.folder, in: book.place) }) { NSWorkspace.shared.activateFileViewerSelecting([url]) }
    }
    #endif

    /// 照着再来一篇，放在旁边。旁边不让写，就放到能写的地方去。
    func duplicate(_ card: DocCard) async {
        guard let text = await attempt({ try await library.open(card.id).text }) else { return }
        if isWritable(card.place) { return await create(in: card.place, folder: card.folder, name: card.stem + " 副本", text: text) }
        guard let place = writable.first else { return trouble = Self.nowhere }
        await create(in: place.id, folder: "", name: card.stem, text: text)
    }

    // MARK: 来源

    /// 只看不改，还是能写。改成只看之前，手上写到一半的先存好。
    func setReadOnly(_ readOnly: Bool, _ place: Place.ID) async {
        if readOnly { await store.saveAll() }
        await attempt { try await library.setReadOnly(readOnly, place: place) }
        await attempt { try await refresh() }
        if !readOnly { await store.saveAll() }
    }

    /// 断开。还有字没传上去的，先问一句。
    func leave(_ place: Place, asking: Bool = true) async {
        if asking {
            await store.saveAll()
            let unsent = await library.unsent(place.id)
            if unsent > 0 { return placing = .leave(place, unsent) }
        }
        // 几个窗口都要让开，断开也许是在设置里点的。
        for window in store.windows.allObjects { await window.clear(place) }
        await attempt { try await library.remove(place: place.id) }
        await attempt { try await refresh() }
    }

    /// 这个来源要没了，正看着它的地方都让开。
    private func clear(_ place: Place) async {
        switch section {
        case .place(place.id): section = .shelf
        case let .book(id) where book(id)?.place == place.id: section = .shelf
        default: break
        }
        if case let .folder(own) = inside, own.place == place.id { inside = nil }
        if side.tree.place == place.id { side.tree.place = nil }
        switch side.sweep.reach {
        case .place(place.id): side.sweep.reach = .all
        case let .folder(own) where own.place == place.id: side.sweep.reach = .all
        default: break
        }
        await clear { $0.place == place.id }
    }

    /// 要没了的那几篇，标签收掉，正看着的让开。
    func clear(_ isGone: (Tabs.Tab) -> Bool) async {
        var gone = Set((tabs.list + tabs.closed.map(\.tab)).filter(isGone).map(\.id))
        if let doc, let card = known(doc), isGone(Tabs.Tab(card)) { gone.insert(doc) }
        await closeTabs(gone, isForgetting: true)
        papers = papers.filter { !gone.contains($0.key) && !isGone(Tabs.Tab($0.value)) }
    }

    // MARK: 文集

    /// 能写的来源。新文集要放在其中一个里。
    var writable: [Place] { places.filter { !$0.isReadOnly } }
    func isWritable(_ place: Place.ID) -> Bool { self.place(place)?.isReadOnly == false }

    /// 正看着哪个来源，新文集就放在哪里。
    func nameBook() {
        let here: Place.ID? = switch section {
        case let .place(id): id
        case let .book(id): book(id)?.place
        default: nil
        }
        guard let place = writable.first(where: { $0.id == here }) ?? writable.first else { return trouble = Self.nowhere }
        naming = place.id
    }

    func makeBook(_ name: String, in place: Place.ID) async {
        guard let folder = await attempt({ try await library.makeFolder(name, in: place) }) else { return }
        await attempt { try await refresh() }
        (doc, section) = (nil, .book("\(place)/\(folder)"))
    }

    func rename(_ book: Book, to name: String) async {
        let isHere = section == .book(book.id)
        await attempt { try await library.renameFolder(book.folder, to: name, in: book.place) }
        await attempt { try await refresh() }
        if isHere, self.book(book.id) == nil { section = books.first { $0.place == book.place && $0.folder == name }.map { .book($0.id) } ?? .shelf }
    }

    func trash(_ book: Book) async {
        for window in store.windows.allObjects {
            if window.section == .book(book.id) { window.section = .shelf }
            await window.clear { Where(place: $0.place, path: $0.path).isInside(Where(place: book.place, path: book.folder)) }
        }
        await attempt { try await library.trashFolder(book.folder, in: book.place) }
        await attempt { try await refresh() }
    }

    func trash(_ card: DocCard) async {
        for window in store.windows.allObjects { await window.clear { $0.id == card.id } }
        await attempt { try await library.trash(card.id) }
        await attempt { try await refresh() }
    }

    func move(_ card: DocCard, to path: String) async {
        await attempt { _ = try await library.move(card.id, to: path) }
        await attempt { try await refresh() }
    }

    /// 只改名，还留在原来的文件夹里。
    func rename(_ card: DocCard, to name: String) async { await rename(Where(place: card.place, path: card.path), to: name) }
}
