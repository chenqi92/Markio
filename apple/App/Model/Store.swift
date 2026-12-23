import Foundation
import MarkioLibrary
import Network
import Observation

/// 几个窗口共用的数据。动静从资料库来，这里只负责重新取一遍，不自己记账。
@MainActor @Observable
final class Store {
    let library: Library
    private(set) var places: [Place] = []
    private(set) var status: [Place.ID: PlaceStatus] = [:]
    /// 所有来源的文档，最近改的在前。
    private(set) var docs: [DocCard] = []
    private(set) var books: [Book] = []
    private(set) var tags: [TagCount] = []
    /// 直接打开过的文件，最近的在前。
    private(set) var recentFiles: [RecentFile] = []
    /// 没存进去的几篇。
    private(set) var rescues: [Rescue] = []
    private(set) var isLoaded = false
    /// 后台没做成的事。
    var trouble: String?

    /// 正拖着的那一篇。能不能放下，要在松手之前就看得出来。
    @ObservationIgnored var dragging: DocCard?
    /// 开着的编辑器和手写。
    @ObservationIgnored let unfinished = NSHashTable<AnyObject>.weakObjects()
    /// 应用在后台。
    @ObservationIgnored var isAway = false
    @ObservationIgnored private var online: Task<Void, Never>?
    /// 正开着的编辑器各自关心自己那一篇。
    @ObservationIgnored private var listeners: [DocID: [UUID: () -> Void]] = [:]
    @ObservationIgnored private var hearing: Task<Void, Never>?

    init(home: URL, files: URL, device: String) throws {
        library = try Library(home: home, files: files, device: device, secrets: Keychain())
        let events = library.events()
        hearing = Task { [weak self] in
            for await event in events { await self?.hear(event) }
        }
        online = Task { [library] in
            var last: NWPath?
            // 网断了又通、换了一个网，不等下一趟，马上接着传。
            for await path in NWPathMonitor() {
                if last != nil, path != last, path.status == .satisfied { await library.wake() }
                last = path
            }
        }
    }

    /// 文档放在“文稿”里，在“文件”App 里也看得见；目录、历史这些放在后面。
    static func open() throws -> Store {
        #if DEBUG
        // 界面测试带着准备好的资料来。
        if let home = ProcessInfo.processInfo.environment["MARKIO_HOME"].map({ URL(filePath: $0, directoryHint: .isDirectory) }) {
            return try Store(home: home.appending(path: "home"), files: home.appending(path: "files"), device: DeviceName.current)
        }
        #endif
        return try Store(home: .applicationSupportDirectory.appending(path: "Markio"), files: .documentsDirectory, device: DeviceName.current)
    }

    /// 第一次打开也有地方可写，不用先连什么。几个窗口一起来，只做一遍。
    func begin() async {
        if let beginning { return await beginning.value }
        let work = Task {
            do {
                if await library.places.isEmpty {
                    let own = try await library.addOwn(name: "随手记")
                    try await Welcome.write(to: library, in: own.id)
                }
                try await refresh()
            } catch { trouble = error.localizedDescription }
            isLoaded = true
            await library.start()
        }
        beginning = work
        await work.value
    }

    @ObservationIgnored private var beginning: Task<Void, Never>?

    func refresh() async throws {
        // 取齐了一起换上，不让界面看见一半新一半旧。
        let places = await library.places
        var status: [Place.ID: PlaceStatus] = [:], empty: [(place: Place.ID, folder: String)] = []
        for place in places {
            status[place.id] = await library.status(of: place.id)
            for folder in await library.emptyFolders(in: place.id) { empty.append((place.id, folder)) }
        }
        let (docs, tags) = try await (library.docs(), library.tags()), (files, rescues) = await (library.recentFiles, library.rescues)
        (self.places, self.status, self.docs, self.tags, recentFiles, self.rescues) = (places, status, docs, tags, files, rescues)
        books = Book.sort(docs, places: places, empty: empty)
    }

    func forgetRecent() async {
        await library.forgetRecentFiles()
        do { try await refresh() } catch { trouble = error.localizedDescription }
    }

    private func hear(_ event: LibraryEvent) async {
        switch event {
        case let .status(place): status[place] = await library.status(of: place)
        case let .incoming(doc): listeners[doc]?.values.forEach { $0() }
        case .docs: do { try await refresh() } catch is CancellationError {} catch { trouble = error.localizedDescription }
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

    /// 一个窗口存好了，开着同一篇的别的窗口跟上。
    func wrote(_ doc: DocID, by own: UUID?) { listeners[doc]?.forEach { if $0.key != own { $0.value() } } }
}
