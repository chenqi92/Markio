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

    enum Spot: Equatable {
        case words(Range<Int>), heading(String)
    }

    let store: Store
    /// 刚才没做成的事，说一句就好。
    var trouble: String?
    var section: Section? = .shelf {
        didSet {
            switch section {
            case .shelf, .all, .todos, .search: root = section ?? .shelf
            default: break
            }
        }
    }
    /// 文集、标签这些是从哪一页走进去的，退出来还回到那里。
    private(set) var root = Section.shelf
    /// 列表和正文并排放得下。
    @ObservationIgnored var isSplit = false
    /// 正打开的一篇。
    var doc: DocID?
    /// 打开以后翻到哪里：搜索、反向链接、指到某一节的链接点进来用。
    var spot: Spot?
    /// 要起名字的新文集，放在哪个来源里。
    var naming: Place.ID?
    /// 正要改名的、正要删掉的文集。
    var renaming: Book?
    var trashing: Book?
    /// 正在挑要打开的文件。
    var isPicking = false
    /// 开着设置那一页。
    var isSetting = false
    /// 正在添加、修、断开哪个来源。
    var placing: PlaceTask?
    /// 刚新建的那一篇，打开就能写，不用再点一下。
    @ObservationIgnored var fresh: DocID?

    /// 正在扔掉的，列表里还没来得及去掉。
    @ObservationIgnored private var going: DocID?

    init(_ store: Store, doc: DocID? = nil) { (self.store, self.doc) = (store, doc) }

    var library: Library { store.library }
    var places: [Place] { store.places }
    var status: [Place.ID: PlaceStatus] { store.status }
    var docs: [DocCard] { store.docs }
    var books: [Book] { store.books }
    var tags: [TagCount] { store.tags }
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

    func card(_ id: DocID) -> DocCard? { docs.first { $0.id == id } }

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

    /// 列表和正文并排时，选了一栏就先摆出第一篇，不留一大片空白。
    func showFirst() {
        guard doc == nil, let section else { return }
        switch section {
        case .all, .book, .place: if let first = docs(in: section).first(where: { $0.id != going }) { show(first.id) }
        default: break
        }
    }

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

    /// 在正看着的那个文集里新建一篇。
    func newDoc() async {
        guard let room = room(in: section) ?? room(in: nil) else { return trouble = Self.nowhere }
        await create(in: room.place, folder: room.folder, name: "未命名", text: "")
    }

    /// 今天的日记，有就打开，没有就新建。
    func today() async {
        guard let place = writable.first?.id else { return trouble = Self.nowhere }
        let day = Date.now.formatted(.iso8601.year().month().day().dateSeparator(.dash))
        if let card = docs.first(where: { $0.place == place && $0.path == "日记/\(day).md" }) { return show(card.id) }
        let title = Date.now.formatted(.dateTime.locale(Locale(identifier: "zh-Hans")).month().day().weekday(.wide))
        await create(in: place, folder: "日记", name: day, text: "# \(title)\n\n")
    }

    func create(in place: Place.ID, folder: String, name: String, text: String) async {
        let card = await attempt { try await library.create(in: place, folder: folder, name: name, text: text) }
        await attempt { try await refresh() }
        guard let card else { return }
        fresh = card.id
        show(card.id)
    }

    /// 写完离开了。没收拾成也不要紧，还是原来的样子。
    func tidy(_ id: DocID) async { try? await library.tidy(id) }

    /// 去某一栏。列表和正文不能并排的时候，正开着的那一篇要让开。
    func go(to section: Section) {
        self.section = section
        if !isSplit || section == .shelf { doc = nil }
    }

    func show(_ id: DocID, at spot: Spot? = nil) { (self.spot, doc) = (spot, id) }
    func show(_ id: DocID, at words: Range<Int>?) { show(id, at: words.map(Spot.words)) }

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
            if let id = await library.find(url) { return id }
            let card = try await library.open(file: url)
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

    /// 拖进来的文档抄一份放进这个文件夹，原来的不动。
    func bring(_ urls: [URL], to place: Place.ID, folder: String) async {
        await attempt {
            for url in urls where Library.isDoc(url) {
                let opened = url.startAccessingSecurityScopedResource()
                defer { if opened { url.stopAccessingSecurityScopedResource() } }
                try await library.bring(url, to: place, folder: folder)
            }
            try await refresh()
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
        if let doc, card(doc)?.place == place.id { self.doc = nil }
        switch section {
        case .place(place.id): section = .shelf
        case let .book(id) where book(id)?.place == place.id: section = .shelf
        default: break
        }
        await attempt { try await library.remove(place: place.id) }
        await attempt { try await refresh() }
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
        if let doc, card(doc).map(Book.id(of:)) == book.id { self.doc = nil }
        if section == .book(book.id) { section = .shelf }
        await attempt { try await library.trashFolder(book.folder, in: book.place) }
        await attempt { try await refresh() }
    }

    func trash(_ card: DocCard) async {
        going = card.id
        if doc == card.id { doc = nil }
        await attempt { try await library.trash(card.id) }
        await attempt { try await refresh() }
        going = nil
    }

    func move(_ card: DocCard, to path: String) async {
        await attempt { _ = try await library.move(card.id, to: path) }
        await attempt { try await refresh() }
    }

    /// 只改名，还留在原来的文件夹里。
    func rename(_ card: DocCard, to name: String) async {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !name.isEmpty else { return }
        await move(card, to: (card.folder.isEmpty ? "" : card.folder + "/") + name + ".md")
    }
}
