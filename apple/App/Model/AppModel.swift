import Foundation
import MarkioLibrary
import MarkioText
import Observation

/// 界面看到的全部数据。动静从资料库来，这里只负责重新取一遍，不自己记账。
@MainActor @Observable
final class AppModel {
    /// 侧栏里选中的一项，手机上是当前这一页。
    enum Section: Hashable {
        case shelf, all, todos, search, bin
        case book(Book.ID), place(Place.ID), tag(String)
    }

    let library: Library
    private(set) var places: [Place] = []
    private(set) var status: [Place.ID: PlaceStatus] = [:]
    /// 所有来源的文档，最近改的在前。
    private(set) var docs: [DocCard] = []
    private(set) var books: [Book] = []
    private(set) var tags: [TagCount] = []
    private(set) var isLoaded = false
    /// 刚才没做成的事，说一句就好。
    var trouble: String?
    var section: Section? = .shelf
    /// 正打开的一篇。
    var doc: DocID?
    /// 打开以后翻到哪里：搜索、反向链接点进来用。
    var place: Range<Int>?
    /// 刚新建的那一篇，打开就能写，不用再点一下。
    @ObservationIgnored var fresh: DocID?

    /// 正在扔掉的，列表里还没来得及去掉。
    @ObservationIgnored private var going: DocID?

    /// 正开着的编辑器各自关心自己那一篇。
    @ObservationIgnored private var listeners: [DocID: [UUID: () -> Void]] = [:]
    @ObservationIgnored private var hearing: Task<Void, Never>?

    init(home: URL, files: URL, device: String) throws {
        library = try Library(home: home, files: files, device: device, secrets: Keychain())
        let events = library.events()
        hearing = Task { [weak self] in
            for await event in events { await self?.hear(event) }
        }
    }

    /// 文档放在“文稿”里，在“文件”App 里也看得见；目录、历史这些放在后面。
    static func open() throws -> AppModel {
        #if DEBUG
        // 界面测试带着准备好的资料来。
        if let home = ProcessInfo.processInfo.environment["MARKIO_HOME"].map({ URL(filePath: $0, directoryHint: .isDirectory) }) {
            return try AppModel(home: home.appending(path: "home"), files: home.appending(path: "files"), device: DeviceName.current)
        }
        #endif
        return try AppModel(home: .applicationSupportDirectory.appending(path: "Markio"), files: .documentsDirectory, device: DeviceName.current)
    }

    /// 第一次打开也有地方可写，不用先连什么。
    func begin() async {
        await attempt {
            if await library.places.isEmpty {
                let own = try await library.addOwn(name: "随手记")
                try await Welcome.write(to: library, in: own.id)
            }
            try await refresh()
        }
        isLoaded = true
        await library.start()
    }

    func refresh() async throws {
        // 取齐了一起换上，不让界面看见一半新一半旧。
        let places = await library.places
        var status: [Place.ID: PlaceStatus] = [:]
        for place in places { status[place.id] = await library.status(of: place.id) }
        let (docs, tags) = try await (library.docs(), library.tags())
        (self.places, self.status, self.docs, self.tags) = (places, status, docs, tags)
        books = Book.sort(docs, places: places)
    }

    private func hear(_ event: LibraryEvent) async {
        switch event {
        case let .status(place): status[place] = await library.status(of: place)
        case let .incoming(doc): listeners[doc]?.values.forEach { $0() }
        case .docs: await attempt { try await refresh() }
        }
    }

    /// 这一篇在别处被改过时叫一声。
    func listen(_ doc: DocID, _ hear: @escaping () -> Void) -> UUID {
        let id = UUID()
        listeners[doc, default: [:]][id] = hear
        return id
    }

    func unlisten(_ doc: DocID, _ id: UUID) {
        listeners[doc]?[id] = nil
        if listeners[doc]?.isEmpty == true { listeners[doc] = nil }
    }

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
    var clashes: [DocCard] { docs.filter { $0.original != nil } }

    func docs(in section: Section) -> [DocCard] {
        switch section {
        case let .book(id): docs.filter { Book.id(of: $0) == id }
        case let .place(id): docs.filter { $0.place == id }
        default: docs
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

    /// 在正看着的那个文集里新建一篇。
    func newDoc() async {
        var place = places.first { !$0.isReadOnly }?.id, folder = ""
        switch section {
        case let .book(id): if let book = book(id) { (place, folder) = (book.place, book.folder) }
        case let .place(id): place = id
        default: break
        }
        guard let place else { return trouble = "没有能写的来源，先添加一个文件夹" }
        await create(in: place, folder: folder, name: "未命名", text: "")
    }

    /// 今天的日记，有就打开，没有就新建。
    func today() async {
        guard let place = places.first(where: { !$0.isReadOnly })?.id else { return }
        let day = Date.now.formatted(.iso8601.year().month().day().dateSeparator(.dash))
        if let card = docs.first(where: { $0.place == place && $0.path == "日记/\(day).md" }) { return show(card.id) }
        let title = Date.now.formatted(.dateTime.locale(Locale(identifier: "zh-Hans")).month().day().weekday(.wide))
        await create(in: place, folder: "日记", name: day, text: "# \(title)\n\n")
    }

    private func create(in place: Place.ID, folder: String, name: String, text: String) async {
        let card = await attempt { try await library.create(in: place, folder: folder, name: name, text: text) }
        await attempt { try await refresh() }
        guard let card else { return }
        fresh = card.id
        show(card.id)
    }

    /// 写完离开了。没收拾成也不要紧，还是原来的样子。
    func tidy(_ id: DocID) async { try? await library.tidy(id) }

    func goHome() { (doc, section) = (nil, .shelf) }

    func show(_ id: DocID, at range: Range<Int>? = nil) { (place, doc) = (range, id) }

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
