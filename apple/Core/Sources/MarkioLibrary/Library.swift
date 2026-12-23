import Foundation
import MarkioText

/// 全部来源的文档。原件永远是文件夹里的 Markdown，这里的目录和索引都能从文件重新算出来。
public actor Library {
    /// 隔多久看一眼。
    struct Pace: Sendable {
        /// 系统会说文件夹变了，偶尔漏掉一次也能补上。不会说的平台全靠自己看。
        var look: Duration = {
            #if canImport(Darwin)
            .seconds(30)
            #else
            .seconds(3)
            #endif
        }()
        var sync: Duration = .seconds(60)
        /// 写完以后歇一会儿再同步，接着写就接着等。
        var settle: Duration = .seconds(2)
        /// 挡不住同时写的服务器，写完隔这么久回头核实一次。
        var recheck: Duration = .seconds(Engine.crossing + 1)
    }

    /// 一处来源正在用的东西。
    struct Site {
        var folder: Folder?
        var ledger: Ledger?
        var engine: Engine?
        var status = PlaceStatus()
        /// 打开应用以后看过一遍了，名单是全的。
        var isSurveyed = false
        let surveys = Turns<Void>()
        let syncs = Turns<Void>()
        var minding: [Task<Void, Never>] = []
        var waiting: Task<Void, Never>?
        var recheck: Task<Void, Never>?
        #if canImport(Darwin)
        var watch: FolderWatch?
        #endif
    }

    let home: URL
    let files: URL
    let device: String
    let secrets: any SecretStore
    let transport: any Transport
    let records: Records
    let pace: Pace
    nonisolated let hub = Hub()
    var roster: Roster
    var sites: [Place.ID: Site] = [:]
    var isStarted = false
    /// 这次打开以后扔进回收站的。编辑器收尾时可能还有几个字要存。
    var binned: Set<DocID> = []
    /// 直接打开的几个文件，不属于哪个来源。
    var loose: [DocID: Loose] = [:]

    /// `home` 放目录、索引、历史、同步记录和远端来源在本机的那一份。
    /// `files` 是用户看得见的地方，应用自己建的来源各占一个文件夹；不给就放在 `home` 里。
    ///
    /// 两处都可以整个挪走再打开：里面只记相对的位置。
    public init(home: URL, files: URL? = nil, device: String, secrets: any SecretStore) throws {
        try self.init(home: home, files: files, device: device, secrets: secrets, transport: Web())
    }

    init(home: URL, files: URL? = nil, device: String, secrets: any SecretStore, transport: any Transport, pace: Pace = Pace()) throws {
        (self.home, self.device, self.secrets, self.transport, self.pace) = (home, device, secrets, transport, pace)
        self.files = files ?? Roster.copies(home)
        roster = try Roster.load(home, self.files)
        records = Records(
            catalog: try Catalog(home.appending(path: "catalog.sqlite")), index: Index(home.appending(path: "index.sqlite")),
            history: try History(home.appending(path: "history.sqlite")))
        for entry in roster.entries { sites[entry.place.id] = Site() }
    }

    deinit { (transport as? Web)?.close() }

    /// 发生了什么，界面据此重新取。可以有好几个人听。
    public nonisolated func events() -> AsyncStream<LibraryEvent> { hub.listen() }

    // MARK: 来源

    public var places: [Place] { roster.entries.map(\.place) }

    public func status(of place: Place.ID) -> PlaceStatus { sites[place]?.status ?? PlaceStatus() }

    /// 应用自己管的文件夹，建在 `files` 下面，就叫这个名字，撞了加编号。
    public func addOwn(name: String) async throws -> Place {
        let name = try label(name), folder = Paths.clean(name)
        let old = roster.left.first { $0.place.name == name && !$0.isPicked && $0.place.origin == .folder }
        return try join(old ?? Roster.Entry(place: Place(name: name, origin: .folder), name: folder.isEmpty ? "资料" : folder))
    }

    /// 用户选的文件夹。记下书签，下次打开还能用。
    public func addFolder(_ url: URL, name: String?) async throws -> Place {
        let new = Self.parts(url)
        for place in places {
            guard let there = folder(of: place.id).map(Self.parts), there.starts(with: new) || new.starts(with: there) else { continue }
            throw Trouble(.exists, there == new ? "已经加过了，就是“\(place.name)”" : "和“\(place.name)”是套在一起的两个文件夹，同一篇会出现两次")
        }
        let old = roster.left.first { entry in
            var (entry, isStale) = (entry, false)
            return entry.isPicked && (try? entry.folder(home, files, isStale: &isStale)).map { Self.parts($0.root) } == new
        }
        let place = Place(id: old?.place.id ?? UUID(), name: try label(name ?? url.lastPathComponent), origin: .folder)
        let entry = try Roster.Entry(place: place, picked: url)
        var isStale = false, probe = entry
        // 看得到才加进来。
        _ = try await probe.folder(home, files, isStale: &isStale).run { folder in
            do { _ = try FileManager.default.contentsOfDirectory(atPath: folder.root.path(percentEncoded: false)) } catch { throw Trouble.of(error, "这个文件夹") }
        }
        return try join(entry)
    }

    /// 先连上试一遍（能列、能写、认得版本），不行就说清楚哪里不行。
    public func addRemote(name: String, origin: Place.Origin, secret: String) async throws -> Place {
        guard let remote = origin.remote(secret: secret, transport: transport) else { throw Trouble(.badServer, "没有填服务器地址") }
        // 名单是明文存的，密码只能进钥匙串。
        if let address = origin.server, address.user() != nil || address.password() != nil { throw Trouble(.badServer, "账号和密码不要写在地址里，请单独填") }
        let same = { [transport] (entry: Roster.Entry) in entry.place.origin.remote(secret: "", transport: transport)?.identity == remote.identity }
        let name = try label(name)
        let traits: RemoteTraits
        do { traits = try await remote.probe(writing: true) } catch let refused as Refused { throw refused.trouble }
        // 试的这会儿也可能又点了一次。
        if let there = roster.entries.first(where: same) { throw Trouble(.exists, "已经连着了，就是“\(there.place.name)”") }
        let old = roster.left.first(where: same)
        let place = Place(id: old?.place.id ?? UUID(), name: name, origin: origin)
        try secrets.set(secret, for: Self.secretName(place.id))
        let ledger = try Ledger(ledgerURL(place.id))
        try ledger.belong(to: remote.identity)
        try ledger.setTraits(traits)
        ledger.close()
        return try join(Roster.Entry(place: place))
    }

    public func rename(place: Place.ID, to name: String) async throws {
        let name = try label(name)
        try change(place) { $0.name = name }
        hub.docsChanged(place)
    }

    public func setReadOnly(_ readOnly: Bool, place: Place.ID) async throws {
        try change(place) { $0.isReadOnly = readOnly }
        // 能不能写是连接时定下的，换了要重新连。
        sites[place]?.engine = nil
        hub.docsChanged(place)
        if !readOnly { syncSoon(place) }
    }

    /// 只断开，原件和本地文件都不删。
    public func remove(place: Place.ID) async throws {
        guard let at = roster.entries.firstIndex(where: { $0.place.id == place }) else { return }
        var next = roster
        next.left.append(next.entries.remove(at: at))
        try next.save(home)
        roster = next
        let site = sites.removeValue(forKey: place)
        if let site { await rest(site) }
        // 停的这会儿又连回来了，就别把它的东西清掉。
        guard sites[place] == nil else { return }
        try? secrets.set(nil, for: Self.secretName(place))
        site?.ledger?.close()
        records.catalog.close(place)
        try? records.index.remove(place: place)
        hub.tell(.docs(place: place))
    }

    public func folder(of place: Place.ID) -> URL? { try? folder(place).root }

    // MARK: 跟上外面的变化

    /// 开始看着文件夹、定时同步。
    public func start() {
        if isStarted { return }
        isStarted = true
        for place in places { mind(place.id) }
    }

    public func stop() async {
        isStarted = false
        let all = sites
        for id in all.keys {
            sites[id]?.minding = []
            sites[id]?.waiting = nil
            sites[id]?.recheck = nil
            #if canImport(Darwin)
            sites[id]?.watch = nil
            #endif
        }
        for site in all.values { await rest(site) }
    }

    // MARK: 里面

    private func label(_ name: String) throws -> String {
        let name = name.trimmingCharacters(in: .whitespacesAndNewlines)
        if name.isEmpty { throw Trouble(.invalidName, "要有个名字") }
        return name
    }

    static func parts(_ url: URL) -> [String] { url.standardizedFileURL.resolvingSymlinksInPath().pathComponents.filter { $0 != "/" } }

    static func secretName(_ place: Place.ID) -> String { "place-\(place.uuidString)" }

    func ledgerURL(_ place: Place.ID) -> URL { home.appending(path: "sync/\(place.uuidString).sqlite") }

    private func join(_ entry: Roster.Entry) throws -> Place {
        var next = roster
        next.left.removeAll { $0.place.id == entry.place.id }
        next.entries.append(entry)
        try next.save(home)
        roster = next
        sites[entry.place.id] = Site()
        _ = try folder(entry.place.id)
        if isStarted { mind(entry.place.id) }
        return entry.place
    }

    private func change(_ place: Place.ID, _ work: (inout Place) -> Void) throws {
        guard let at = roster.entries.firstIndex(where: { $0.place.id == place }) else { throw Self.unknown }
        var next = roster
        work(&next.entries[at].place)
        try next.save(home)
        roster = next
    }

    static let unknown = Trouble(.notFound, "这个来源已经断开了")

    func folder(_ place: Place.ID) throws -> Folder {
        if let ready = sites[place]?.folder { return ready }
        guard sites[place] != nil, let at = roster.entries.firstIndex(where: { $0.place.id == place }) else { throw Self.unknown }
        var isStale = false
        let folder = try roster.entries[at].folder(home, files, isStale: &isStale)
        if isStale { try? roster.save(home) }
        sites[place]?.folder = folder
        return folder
    }

    /// 要往里写的时候用。
    func writable(_ place: Place.ID) throws -> Folder {
        guard let about = places.first(where: { $0.id == place }) else { throw Self.unknown }
        if about.isReadOnly { throw Trouble(.readOnly, "“\(about.name)”设成了只看不改") }
        return try folder(place)
    }

    func update(_ place: Place.ID, _ work: (inout PlaceStatus) -> Void) {
        guard var status = sites[place]?.status else { return }
        work(&status)
        guard status != sites[place]?.status else { return }
        sites[place]?.status = status
        hub.tell(.status(place: place))
    }

    private func rest(_ site: Site) async {
        let tasks = site.minding + [site.waiting, site.recheck].compactMap(\.self)
        tasks.forEach { $0.cancel() }
        #if canImport(Darwin)
        site.watch?.stop()
        #endif
        await site.syncs.stop()
        await site.surveys.stop()
        for task in tasks { await task.value }
    }
}
