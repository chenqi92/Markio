#if os(macOS)
import AppKit
#endif
import Foundation
import MarkioLibrary
import Network
import Observation

/// 几个窗口共用的数据。动静从资料库来，这里只负责重新取一遍，不自己记账。
@MainActor @Observable
final class Store {
    let home: URL
    let library: Library
    /// 接的是哪个模型。
    let mind: Mind
    /// 意思相近的也找得到。
    let near: Near
    /// 订阅源与最近条目，独立于笔记存放。
    let feedStore: FeedStore
    var hasFeedSubscriptions = false
    var feedTurn = 0
    /// 分享扩展与本机浏览器扩展放进来的剪藏收件箱。
    let clipInbox: ClipInboxQueue
    #if os(macOS)
    /// 本机别的软件来查笔记的口子。
    let hall: Hall
    @ObservationIgnored private var clipServer: ClipLoopbackServer?
    private(set) var isClipServerRunning = false
    private(set) var clipServerPort = 0
    private(set) var pendingClipPair: PendingClipPairSession?
    private(set) var pairedClipExtensions: [PairedClipExtension] = []
    #endif
    private(set) var places: [Place] = []
    private(set) var status: [Place.ID: PlaceStatus] = [:]
    /// 连着自建 Markio 服务端的 WebDAV 来源及其站点状态（普通 WebDAV 不在表里，静默隐藏“公开”与“问题”）。
    private(set) var serverSites: [Place.ID: ServerSiteInfo] = [:]
    var totalWaitingQuestions: Int { serverSites.values.reduce(0) { $0 + $1.waiting } }
    /// 所有来源的文档，最近改的在前。
    private(set) var docs: [DocCard] = []
    /// 按编号找得到。
    private(set) var cards: [DocID: DocCard] = [:]
    private(set) var books: [Book] = []
    private(set) var tags: [TagCount] = []
    /// 没存进去的几篇。
    private(set) var rescues: [Rescue] = []
    private(set) var isLoaded = false
    /// 上次开着的已经放回来了。
    @ObservationIgnored var isRestored = false
    /// 等着窗口开好了再做的事。
    private(set) var waiting: [@MainActor (AppModel) async -> Void] = []
    /// 开着的窗口，几个都在。
    @ObservationIgnored let windows = NSHashTable<AppModel>.weakObjects()
    /// 每个窗口里的助手。窗口关了还没存好的，也还在。
    @ObservationIgnored let talks = NSHashTable<Talk>.weakObjects()
    /// 由哪个窗口来记开着什么。
    @ObservationIgnored weak var keeper: AppModel?
    @ObservationIgnored private var raised = 0

    /// 这个主窗口开好了，或者到前面来了。
    func raise(_ window: AppModel) {
        raised += 1
        window.rank = raised
        windows.add(window)
    }

    /// 这个窗口关了：正往外发的都停下。主窗口还要记下最后的样子，以后不再交给它做事，也不由它来记。
    func lower(_ window: AppModel) {
        window.talk.shut()
        for case let one as Editor in unfinished.allObjects where one.model === window { one.job?.close() }
        let isMain = window.rank > 0
        window.rank = 0
        Task {
            await window.talk.note()
            guard isMain else { return }
            await window.note()
            window.isRestored = false
            if keeper === window { keeper = nil }
        }
    }

    /// 交给前面那个窗口做。一个都没开着，就先记下，返回假是要人去开一个。
    func hand(_ work: @escaping @MainActor (AppModel) async -> Void) -> Bool {
        guard let front = windows.allObjects.filter({ $0.rank > 0 }).max(by: { $0.rank < $1.rank }) else {
            waiting.append(work)
            return false
        }
        front.comeUp()
        Task { await work(front) }
        return true
    }

    func takeWaiting(_ model: AppModel) async {
        while !waiting.isEmpty { await waiting.removeFirst()(model) }
    }
    /// 后台没做成的事。
    var trouble: String?

    /// 每个来源的文件树。头一次有人要看才取，以后哪里变了跟着换。
    private(set) var trees: [Place.ID: FileTree] = [:]
    private(set) var stars: [Star] = []
    /// 最近打开的在前。
    private(set) var recents: [Recent] = []
    /// 树、收藏、最近打开换过几次。几万个文件的树比起来太慢，看它就够了。
    private(set) var turn = 0
    @ObservationIgnored private var showsTrees = false

    /// 正拖着的文件和文件夹。能不能放下，要在松手之前就看得出来。
    @ObservationIgnored var dragging: [Where] = []
    /// 开着的编辑器和手写。
    @ObservationIgnored let unfinished = NSHashTable<AnyObject>.weakObjects()
    /// 应用在后台。
    @ObservationIgnored var isAway = false
    @ObservationIgnored private var online: Task<Void, Never>?
    /// 正开着的编辑器各自关心自己那一篇。
    @ObservationIgnored private var listeners: [DocID: [UUID: () -> Void]] = [:]
    @ObservationIgnored private var hearing: Task<Void, Never>?
    @ObservationIgnored private var feedTimer: Task<Void, Never>?
    #if os(macOS)
    @ObservationIgnored private var sleeping: [any NSObjectProtocol] = []
    #endif

    init(home: URL, files: URL, device: String, secrets: any SecretStore = Keychain()) throws {
        self.home = home
        library = try Library(home: home, files: files, device: device, secrets: secrets, network: SystemNetwork())
        mind = Mind(home: home, secrets: secrets)
        near = Near(home: home, library, mind)
        feedStore = FeedStore(storageDirectory: home.appending(path: "feeds"))
        hasFeedSubscriptions = feedStore.hasSubscriptions
        let inboxQueue = ClipInboxQueue(directoryURL: home.appending(path: "clip-inbox"))
        clipInbox = inboxQueue
        #if os(macOS)
        hall = Hall(library, mind)
        let pairedURL = home.appending(path: "clip-paired.json")
        let server = ClipLoopbackServer(
            stateFileURL: pairedURL,
            onPairRequested: { [weak self] session in
                Task { @MainActor in self?.pendingClipPair = session }
            },
            onSaveClip: { [weak self] item in
                try inboxQueue.enqueue(item)
                Task { @MainActor in await self?.drainAllClipInboxes() }
                return "剪藏/\(ImportNames.sanitizeFileName(item.title.isEmpty ? "网页剪藏" : item.title)).md"
            }
        )
        clipServer = server
        pairedClipExtensions = server.pairedList
        let center = NSWorkspace.shared.notificationCenter
        sleeping = [
            center.addObserver(forName: NSWorkspace.willSleepNotification, object: nil, queue: .main) { [library] _ in
                Task { await library.front(false) }
            },
            center.addObserver(forName: NSWorkspace.didWakeNotification, object: nil, queue: .main) { [library, near] _ in
                Task {
                    await library.front(true)
                    await library.wake()
                }
                MainActor.assumeIsolated { near.wake() }
            },
        ]
        #endif
        let events = library.events()
        hearing = Task { [weak self] in
            for await event in events { await self?.hear(event) }
        }
        online = Task { [library, near] in
            var last: NWPath?
            // 网断了又通、换了一个网，不等下一趟，马上接着传。
            for await path in NWPathMonitor() {
                if last != nil, path != last, path.status == .satisfied {
                    await library.wake()
                    near.wake()
                }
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
        let work = Task { [self] in
            do {
                if await library.places.isEmpty {
                    let own = try await library.addOwn(name: "随手记")
                    try await Welcome.write(to: library, in: own.id)
                }
                try await refresh()
            } catch { trouble = error.localizedDescription }
            isLoaded = true
            await library.start()
            near.follow()
            #if os(macOS)
            await hall.resume()
            if UserDefaults.standard.bool(forKey: "clipLoopbackEnabled") {
                setClipServerEnabled(true)
            }
            #endif
            await drainAllClipInboxes()
            if feedTimer == nil {
                feedTimer = Task { [weak self] in
                    while !Task.isCancelled {
                        if let self, !self.isAway, self.feedStore.hasSubscriptions {
                            await self.refreshDueFeeds(force: false)
                        }
                        try? await Task.sleep(for: .seconds(3600))
                    }
                }
            }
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
        let (docs, tags) = try await (library.docs(), library.tags()), (recents, rescues) = await (library.recents, library.rescues)
        (self.places, self.status, self.docs, self.tags, self.recents, self.rescues) = (places, status, docs, tags, recents, rescues)
        cards = Dictionary(docs.map { ($0.id, $0) }) { first, _ in first }
        books = Book.sort(docs, places: places, empty: empty)
        if showsTrees { await loadTrees() }
        Task { await probeServerSites() }
    }

    /// 探查各 `/dav` 来源是否提供 `/api/v1/site`（404 或非 JSON 自动移出，只当普通 WebDAV 用）。
    func probeServerSites(only targetPlace: Place.ID? = nil) async {
        let currentPlaces = places
        let validIds = Set(currentPlaces.map(\.id))
        serverSites = serverSites.filter { validIds.contains($0.key) }
        for place in currentPlaces {
            if let targetPlace, place.id != targetPlace { continue }
            guard case .webdav = place.origin else {
                serverSites.removeValue(forKey: place.id)
                continue
            }
            if let info = try? await library.serverProbeSite(in: place.id) {
                serverSites[place.id] = info
            } else if (try? await library.serverProbeSite(in: place.id)) == nil {
                serverSites.removeValue(forKey: place.id)
            }
        }
    }

    /// 从现在起要看文件树了。
    func showTrees() async {
        guard !showsTrees else { return }
        showsTrees = true
        await loadTrees()
    }

    private func loadTrees() async {
        var trees: [Place.ID: FileTree] = [:]
        for place in await library.places { trees[place.id] = try? await library.tree(of: place.id) }
        (self.trees, stars, recents) = (trees, await library.stars, await library.recents)
        turn += 1
    }

    /// 打开了一个，或者收藏变了。
    func loadMarks() async {
        (stars, recents) = (await library.stars, await library.recents)
        turn += 1
    }

    func forgetRecents() async {
        await library.forgetRecents()
        await loadMarks()
    }

    private func hear(_ event: LibraryEvent) async {
        switch event {
        case let .status(place):
            let nextStatus = await library.status(of: place)
            let wasSyncing = status[place]?.isSyncing == true
            status[place] = nextStatus
            if wasSyncing && !nextStatus.isSyncing {
                Task { await probeServerSites(only: place) }
            }
        case let .incoming(doc): listeners[doc]?.values.forEach { $0() }
        case let .arrived(place, path):
            for case let editor as Editor in unfinished.allObjects where editor.card.place == place {
                editor.pictures.came(path)
            }
            if showsTrees { await loadTrees() }
        case .docs:
            near.follow()
            do { try await refresh() } catch is CancellationError {} catch { trouble = error.localizedDescription }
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

    #if os(macOS)
    func setClipServerEnabled(_ enabled: Bool) {
        guard let clipServer else { return }
        if enabled {
            if let port = try? clipServer.start() {
                isClipServerRunning = true
                clipServerPort = port
                UserDefaults.standard.set(true, forKey: "clipLoopbackEnabled")
            } else {
                isClipServerRunning = false
                clipServerPort = 0
                trouble = "本机剪藏端口（27182–27186）均被占用，未能开启"
            }
        } else {
            clipServer.stop()
            isClipServerRunning = false
            clipServerPort = 0
            pendingClipPair = nil
            UserDefaults.standard.set(false, forKey: "clipLoopbackEnabled")
        }
    }

    func approvePendingClipPair(pairId: String) {
        clipServer?.approvePairing(pairId: pairId)
        pendingClipPair = nil
        // 配对轮询在浏览器扩展取走口令后落盘，稍候同步一次已配对列表
        Task {
            for _ in 0..<10 {
                try? await Task.sleep(for: .milliseconds(600))
                pairedClipExtensions = clipServer?.pairedList ?? []
            }
        }
    }

    func dismissPendingClipPair() {
        pendingClipPair = nil
    }

    func revokeClipExtension(id: String) {
        clipServer?.revokePairedExtension(id: id)
        pairedClipExtensions = clipServer?.pairedList ?? []
    }
    #endif
}
