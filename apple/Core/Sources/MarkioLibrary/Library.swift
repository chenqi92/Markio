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
        /// 刚叫醒过，这么久之内不再叫。
        var doze: Duration = .seconds(10)
        /// 攒着推的，停笔这么久才推。
        var pause: Duration = .seconds(30)
        /// 两次推送至少隔这么久。
        var gap: Duration = .seconds(15)
        /// 挂着等的，挂了这么久才说变了，是真的有人在改。
        var steady: Duration = .seconds(10)
        /// 对面会说哪里变了的，隔这么久还是要全看一遍。
        var whole: Duration = .seconds(300)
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
        /// 对面让歇一会儿，到点了再试的那一次。
        var resume: Task<Void, Never>?
        /// 挂着等对面说变了的那一条。
        var listening: Task<Void, Never>?
        /// 挂得好好的，对面一变就会说，不用隔一会儿就自己去看。
        var isHearing = false
        /// 一秒一秒地数还要歇多久的。
        var ticking: Task<Void, Never>?
        /// 它自己说过歇一会儿再挂的，到什么时候。
        var listenAgain: ContinuousClock.Instant?
        var journal: Journal?
        /// 正单独取着的附件，几个地方一起要的是同一次。
        var bringing: [String: Bringing] = [:]
        /// 应用里写过、还没传出去。
        var isDirty = false
        /// 写过的正在传。传完之前也不能当成没事了。
        var isSending = false
        /// 递给对面的凭据。令牌会换，同一次登录只能有这一个在换。
        var key: Key?
        /// 自建服务端 `/api/v1/*` 客户端与 ETag 条件缓存。
        var serverApi: ServerApiClient?
        /// 应用里上次写是什么时候。
        var lastWrite: ContinuousClock.Instant?
        /// 不等停笔了，下一趟就推：离开了那一篇、切到了后台、点了“现在同步”。
        var isUrgent = false
        /// 仓库大得这台设备放不下。再试也一样，还每次都要拉几百 MB，等人来点。
        var isOverfull = false
        /// 密码不对、证书不认，在等人来。
        var isLockedOut: Bool { status.trouble?.code == .badCredentials || status.trouble?.code == .untrusted }
        /// 攒着推的，自己不用再试了，等人来。
        var isStuck: Bool { isOverfull || isLockedOut }
        /// 有写过的还没传出去。正传着的也算，自己的都推过了、手上只剩对面的不算。
        var owes: Bool { isDirty || isSending && engine?.pushing.isClear != true }
        #if canImport(Darwin)
        var watch: FolderWatch?
        #endif
    }

    let home: URL
    let files: URL
    let device: String
    let secrets: any SecretStore
    let vouched: Vouched
    let wires: Wires
    let network: any NetworkMeter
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
    /// 没存进去、先留在应用自己这里的。
    var rescued: [DocID: Rescue]
    /// 写它们的那条队。
    let rescuing = DispatchQueue(label: "drafts")
    /// 人指定过照什么编码读的，存过一次就不用再记。
    var codings: [DocID: TextCodec.Encoding] = [:]
    var marks: Marks
    /// 等着写的标签和侧栏。
    var session: (last: Session, writing: Task<Void, Never>?)?
    /// 上次把等着的都叫起来是什么时候。
    var woken: ContinuousClock.Instant?
    /// 应用在后台，文件夹先不看着了。
    var isAway = false
    /// 有窗口看得见。都看不见以后不再挂着等。
    var isFront = true
    /// 正在换地方的，这会儿不同步也不看。
    var moving: Set<Place.ID> = []
    /// 登录换来的，照拿来时的样子找正用着的那一个。
    var keys: [String: Key] = [:]
    #if canImport(Network) && canImport(Security)
    var peerServers: [Place.ID: PeerServer] = [:]
    #endif

    /// `home` 放目录、索引、历史、同步记录和远端来源在本机的那一份。
    /// `files` 是用户看得见的地方，应用自己建的来源各占一个文件夹；不给就放在 `home` 里。
    ///
    /// 两处都可以整个挪走再打开：里面只记相对的位置。
    public init(home: URL, files: URL? = nil, device: String, secrets: any SecretStore, network: (any NetworkMeter)? = nil) throws {
        try self.init(home: home, files: files, device: device, secrets: secrets, transport: nil, pace: Pace(), network: network)
    }

    init(
        home: URL, files: URL? = nil, device: String, secrets: any SecretStore,
        transport: (any Transport)? = nil, pace: Pace = Pace(), network: (any NetworkMeter)? = nil
    ) throws {
        let vouched = Vouched(home)
        let net = network ?? PlainNetwork()
        (self.home, self.device, self.secrets, self.vouched, self.wires, self.network, self.pace) =
            (home, device, secrets, vouched, Wires(only: transport, vouched: vouched, home: home), net, pace)
        self.files = files ?? Roster.copies(home)
        roster = try Roster.load(home, self.files)
        records = Records(
            catalog: try Catalog(home.appending(path: "catalog.sqlite")), index: Index(home.appending(path: "index.sqlite")),
            history: try History(home.appending(path: "history.sqlite")))
        rescued = Rescue.load(home)
        marks = Marks.load(home)
        for entry in roster.entries { sites[entry.place.id] = Site() }
        net.observe { [weak self] in
            Task { await self?.freed() }
        }
    }

    deinit { wires.closeAll() }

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
        try checkApart(new)
        let old = roster.left.first { entry in
            var (entry, isStale) = (entry, false)
            return entry.isPicked && (try? entry.folder(home, files, isStale: &isStale)).map { Self.parts($0.root) } == new
        }
        let place = Place(id: old?.place.id ?? UUID(), name: try label(name ?? url.lastPathComponent), origin: .folder)
        let entry = try Roster.Entry(place: place, picked: url)
        // 看得到才加进来。
        _ = try await look(entry) { _ in true }
        return try join(entry)
    }

    /// 和别的来源不能是同一个文件夹，也不能套着。
    private func checkApart(_ new: [String], but own: Place.ID? = nil) throws {
        for place in places where place.id != own {
            guard let there = folder(of: place.id).map(Self.parts), there.starts(with: new) || new.starts(with: there) else { continue }
            throw Trouble(.exists, there == new ? "已经加过了，就是“\(place.name)”" : "和“\(place.name)”是套在一起的两个文件夹，同一篇会出现两次")
        }
    }

    /// 这个文件夹打得开才往下做。
    private func look<T: Sendable>(_ entry: Roster.Entry, _ work: @escaping @Sendable (Folder) throws -> T) async throws -> T {
        var isStale = false, probe = entry
        return try await probe.folder(home, files, isStale: &isStale).run { folder in
            do { _ = try FileManager.default.contentsOfDirectory(atPath: folder.root.path(percentEncoded: false)) } catch { throw Trouble.of(error, "这个文件夹") }
            return try work(folder)
        }
    }

    /// 要是换到这个文件夹，原来的文档里有几篇找得到。
    public func overlap(_ place: Place.ID, with url: URL) async throws -> (found: Int, known: Int) {
        guard let about = places.first(where: { $0.id == place }) else { throw Self.unknown }
        let paths = Array(records.catalog.rows(in: place).keys)
        let found = try await look(Roster.Entry(place: about, picked: url)) { folder in paths.count { folder.item($0) != nil } }
        return (found, paths.count)
    }

    /// 文件夹挪了地方、权限没了，重新指给它。还是原来那一处，以前的版本都还在。
    public func relocate(_ place: Place.ID, to url: URL) async throws {
        guard let about = places.first(where: { $0.id == place }), about.origin == .folder else { throw Self.unknown }
        try checkApart(Self.parts(url), but: place)
        let entry = try Roster.Entry(place: about, picked: url)
        _ = try await look(entry) { _ in true }
        try await rearrange(place) { _ in
            guard let at = roster.entries.firstIndex(where: { $0.place.id == place }) else { throw Self.unknown }
            var next = roster
            next.entries[at] = entry
            // 看文件夹的这会儿也许改过名字。
            next.entries[at].place = roster.entries[at].place
            try next.save(home)
            roster = next
        }
    }

    /// 先连上试一遍（能列、能写、认得版本），不行就说清楚哪里不行。`secret` 是人填的密码、令牌，或者登录换来的 `Grant.secret`。
    public func addRemote(name: String, origin: Place.Origin, secret: String, habits: Habits? = nil) async throws -> Place {
        let name = try label(name)
        let key = key(for: secret)
        let wire = wires.make(origin)
        defer { if !wires.holds(wire) { wires.close(wire) } }
        let remote = try self.remote(origin, key, over: wire)
        share(key, secret)
        let resolvedOrigin = remote.settled ?? origin
        let alwaysRO = resolvedOrigin.isAlwaysReadOnly
        let traits: RemoteTraits
        do { traits = try await remote.probe(writing: !alwaysRO && habits?.direction != .receive) } catch let refused as Refused { throw refused.trouble }
        // 试的这会儿也可能又点了一次。
        try checkFree(remote)
        let old = roster.left.first { identity($0.place.origin) == remote.identity }
        // 以前说过不同步的，断开再连上也不能一下子都传出去。
        var kept = habits ?? old?.place.habits ?? Habits()
        if alwaysRO { kept.direction = .receive }
        let place = Place(id: old?.place.id ?? UUID(), name: name, origin: resolvedOrigin, isReadOnly: alwaysRO, habits: kept)
        // 看的时候也许换过令牌了，存的是现在这一份。
        try key.keep(in: secrets, Self.secretName(place.id))
        let ledger = try Ledger(ledgerURL(place.id))
        try ledger.belong(to: remote.identity)
        let savedTraits: RemoteTraits? = (kept.direction == .receive && !origin.isBatched) ? nil : traits
        try ledger.setTraits(savedTraits)
        try Engine.forgive(ledger)
        ledger.close()
        wires.adopt(wire, for: place.id)
        let made = try join(Roster.Entry(place: place))
        sites[made.id]?.key = key
        return made
    }

    private func identity(_ origin: Place.Origin) -> String? { (try? origin.remote(secret: "", transport: wires.plain))?.identity }

    private func checkFree(_ remote: any Remote, but own: Place.ID? = nil) throws {
        if let there = places.first(where: { $0.id != own && identity($0.origin) == remote.identity }) { throw Trouble(.exists, "已经连着了，就是“\(there.name)”") }
    }

    func remote(_ origin: Place.Origin, _ key: Key, over wire: any Transport) throws -> any Remote {
        // 登录换来的只给发它的那一家，不能当成 WebDAV、S3 的密码送出去。
        if key.isGrant, !origin.takesGrant { throw Tokens.elsewhere }
        guard let remote = try origin.remote(secret: key.secret, transport: wire, key: key) else { throw Trouble(.badServer, "没有填服务器地址") }
        // 名单是明文存的，密码只能进钥匙串。仓库的地址里写着的，自己会拿掉。
        if !origin.takesGrant, let address = origin.server, address.user() != nil || address.password() != nil { throw Trouble(.badServer, "账号和密码不要写在地址里，请单独填") }
        return remote
    }

    /// 换到这个地址的话，是不是还是原来那一处。只是看看，什么都不动。
    public func compare(_ place: Place.ID, with origin: Place.Origin, secret: String?) async throws -> Likeness {
        guard let about = places.first(where: { $0.id == place }), about.origin != .folder else { throw Self.unknown }
        if (secret ?? "").isEmpty, !origin.isLike(about.origin) { throw Tokens.elsewhere }
        let trimmedSecret = (secret ?? "").isEmpty ? nil : secret
        let fallbackKey: Key? = if case .peer = origin { key(for: "") } else { nil }
        guard let key = try trimmedSecret.map(key) ?? key(of: place) ?? fallbackKey else { throw Trouble(.badCredentials, "要填密码") }
        guard let ledger = try ledger(place) else { throw Self.unknown }
        return try await briefly(origin, key) { remote in
            do { _ = try await remote.probe(writing: false) } catch let refused as Refused { throw refused.trouble }
            if try remote.identity == ledger.identity() {
                return Likeness(isSame: true, found: 0, known: 0, equal: 0)
            }
            let there = try await remote.list()
            var files = [String: RemoteFile]()
            for file in there.files where files[file.path.precomposedStringWithCanonicalMapping] == nil {
                files[file.path.precomposedStringWithCanonicalMapping] = file
            }
            let bases = try ledger.bases()
            let found = bases.values.count { files[$0.path.precomposedStringWithCanonicalMapping] != nil }
            let equal = bases.values.count { old in
                files[old.path.precomposedStringWithCanonicalMapping].map { old.isAt($0) } == true
            }
            return Likeness(isSame: !bases.isEmpty && equal * 10 >= bases.count * 9, found: found, known: bases.count, equal: equal)
        }
    }

    /// 改地址、换密码。`secret` 空着就用原来的。先连上试一遍，不行就还是老样子。
    public func reconnect(_ place: Place.ID, origin: Place.Origin, secret: String?) async throws {
        guard let about = places.first(where: { $0.id == place }), about.origin != .folder else { throw Self.unknown }
        let trimmedSecret = (secret ?? "").isEmpty ? nil : secret
        if trimmedSecret == nil, !origin.isLike(about.origin) { throw Tokens.elsewhere }
        // 没换密码的接着用正用着的那一个：令牌同时只能有一个人在换。换成另一种来源的，原来的密码不跟过去。
        guard let key = try trimmedSecret.map(key) ?? key(of: place) else { throw Trouble(.badCredentials, "要填密码") }
        let wire = wires.make(origin)
        defer { if !wires.holds(wire) { wires.close(wire) } }
        let remote = try self.remote(origin, key, over: wire)
        try checkFree(remote, but: place)
        let isWriting = !about.isReadOnly && about.habits.direction != .receive
        let traits: RemoteTraits
        do { traits = try await remote.probe(writing: isWriting) } catch let refused as Refused { throw refused.trouble }
        // 连上了才知道是哪条分支，试的这会儿也可能又点了一次。
        try checkFree(remote, but: place)
        let oldIdentity = try ledger(place)?.identity()
        let there: RemoteListing? = if remote.identity == oldIdentity {
            nil
        } else {
            switch origin {
            case .onedrive, .dropbox: RemoteListing()
            default: try await remote.list()
            }
        }
        let herePaths: Set<String> = if there != nil {
            Set(try await folder(place).run { try $0.list().items.map(\.path) })
        } else {
            []
        }
        let oldDoor = Vouched.door(of: about.origin)
        try await rearrange(place) { site in
            if site.key !== key { site.key?.leave(Self.secretName(place)) }
            try key.keep(in: secrets, Self.secretName(place))
            site.key = key
            try change(place) { $0.origin = remote.settled ?? origin }
            let ledger = try ledger(place)
            if let there {
                try ledger?.rebase(to: remote.identity, there: there, here: herePaths)
            }
            if isWriting { try ledger?.setTraits(traits) }
            try ledger.map(Engine.forgive)
            site.ledger = ledger
            wires.adopt(wire, for: place)
            unvouch(oldDoor)
            if origin.isBatched { (site.isDirty, site.isUrgent) = (true, true) } else { site.isDirty = true }
        }
    }

    /// 手上的停稳了再换，换的时候不许别人开始，不然新旧两边会同时动同一批文件。换好了接着看、接着同步，不在这里等它做完。
    private func rearrange(_ place: Place.ID, keeps: Bool = false, _ work: (inout Site) throws -> Void) async throws {
        while keeps, moving.contains(place) {
            try await Task.sleep(for: .milliseconds(10))
        }
        guard let site = sites[place], moving.insert(place).inserted else { throw Self.unknown }
        release(place)
        defer {
            moving.remove(place)
            if isStarted { mind(place) }
        }
        await site.syncs.stop()
        await site.surveys.stop()
        for bringing in site.bringing.values { await bringing.stop() }
        guard var now = sites[place] else { throw Self.unknown }
        try work(&now)
        now.engine = nil
        now.bringing = [:]
        if !keeps {
            (now.folder, now.isSurveyed, now.isOverfull, now.journal) = (nil, false, false, nil)
            (now.status.trouble, now.status.refused, now.status.until, now.status.left, now.status.certificate) = (nil, nil, nil, nil, nil)
        }
        sites[place] = now
        hub.docsChanged(place)
    }

    public func rename(place: Place.ID, to name: String) async throws {
        let name = try label(name)
        try change(place) { $0.name = name }
        hub.docsChanged(place)
    }

    public func setReadOnly(_ readOnly: Bool, place: Place.ID) async throws {
        guard let about = places.first(where: { $0.id == place }) else { throw Self.unknown }
        if !readOnly, about.origin.isAlwaysReadOnly {
            throw Trouble(.readOnly, "这种网盘没有防覆盖的接口，只收不发")
        }
        if about.isReadOnly == readOnly { return }
        if isRemote(place) {
            try await rearrange(place, keeps: true) { _ in
                try change(place) { $0.isReadOnly = readOnly }
            }
        } else {
            try change(place) { $0.isReadOnly = readOnly }
            sites[place]?.engine = nil
        }
        hub.docsChanged(place)
        if !readOnly { syncSoon(place) }
    }

    // MARK: 每处来源自己的设置、证书与同步记录

    /// 改这台设备上怎么同步。正传着的先停稳再换，两边的文件都不动。
    public func setHabits(_ habits: Habits, for place: Place.ID) async throws {
        guard let about = places.first(where: { $0.id == place }) else { throw Self.unknown }
        guard isRemote(place) else { throw Trouble(.other, "“\(about.name)”不是连着服务器的") }
        if about.origin.isAlwaysReadOnly, habits.direction != .receive {
            throw Trouble(.readOnly, "这种网盘没有防覆盖的接口，只收不发")
        }
        if habits == about.habits, !moving.contains(place) { return }
        let isBlind = isCaseBlind(place)
        try await rearrange(place, keeps: true) { site in
            try change(place) { $0.habits = habits }
            try ledger(place)?.setLines(Ledger.followedFact, [])
            let reach = Realm(habits, isBlind: isBlind)
            site.status.held = site.status.held.filter { reach.holds($0) }
            site.status.isSyncing = false
            site.status.work = nil
            site.isDirty = true
        }
        hub.tell(.status(place: place))
        hub.docsChanged(place)
    }

    func rechoose(_ next: Habits, for place: Place.ID) {
        try? change(place) { $0.habits = next }
        sites[place]?.engine?.adopt(next)
    }

    func isCaseBlind(_ place: Place.ID) -> Bool {
        let folderBlind = (try? folder(place).isCaseBlind) ?? false
        if folderBlind { return true }
        guard let origin = places.first(where: { $0.id == place })?.origin else { return false }
        return switch origin {
        case .onedrive, .dropbox: true
        default: false
        }
    }

    /// 勾文件夹的那一页：两边一共有哪些文件夹，各自勾没勾、在不在。
    public func folderChoices(for place: Place.ID) async throws -> FolderChoices {
        guard let about = places.first(where: { $0.id == place }) else { throw Self.unknown }
        try await surveyed(place)
        let there = try ledger(place)?.folders()
        let tree = try await self.tree(of: place)
        return FolderChoices.of(about.habits.folders, tree, there)
    }

    /// 就认这一张证书。换过的要在那一处来源里认，不能在连别处的时候顺手点过去。
    public func trust(_ question: CertificateQuestion, for place: Place.ID? = nil) async throws {
        if let id = place {
            guard sites[id] != nil else { throw Self.unknown }
            guard let asked = sites[id]?.status.certificate, asked == question else {
                throw Trouble(.other, "服务器的证书又变了，再看一眼")
            }
            vouched.accept(question)
            update(id) {
                $0.certificate = nil
                $0.trouble = nil
            }
            again(id)
            return
        }
        if question.isChanged, places.contains(where: { Self.isBehind($0.origin, door: (question.host, question.port)) }) {
            throw Trouble(.other, "\(question.address) 换了证书，要到连着它的那一处来源里认")
        }
        vouched.accept(question)
    }

    private static func isBehind(_ origin: Place.Origin, door: (host: String, port: Int)) -> Bool {
        guard let own = Vouched.door(of: origin), own.port == door.port else { return false }
        if own.host.caseInsensitiveCompare(door.host) == .orderedSame { return true }
        if case .s3 = origin, door.host.lowercased().hasSuffix(".\(own.host.lowercased())") { return true }
        return false
    }

    private func unvouch(_ door: (host: String, port: Int)?) {
        guard let gone = door else { return }
        if !places.contains(where: { Self.isBehind($0.origin, door: gone) }) {
            vouched.forget(host: gone.host, port: gone.port)
        }
    }

    /// 同步记录，新的在前。什么都没做的不在里面，留三十天、最多两千趟。
    public func syncLog(for place: Place.ID, most: Int = 100, before: Int? = nil) throws -> [SyncPass] {
        guard sites[place] != nil else { throw Self.unknown }
        return try ledger(place)?.passes(most: most, before: before) ?? []
    }

    /// 那一趟里的一个个文件。
    public func syncLog(for place: Place.ID, in pass: SyncPass) throws -> [SyncStep] {
        guard sites[place] != nil else { throw Self.unknown }
        return try ledger(place)?.steps(in: pass.id) ?? []
    }

    /// 整份记录写成文字，给人存成文件。没有正文、账号和令牌。
    public func syncLogText(for place: Place.ID) async throws -> String {
        guard let about = places.first(where: { $0.id == place }) else { throw Self.unknown }
        guard let ledger = try ledger(place) else { return "" }
        return try SyncText.of(name: about.name, ledger: ledger)
    }

    /// 只断开，原件和本地文件都不删。
    public func remove(place: Place.ID) async throws {
        guard let at = roster.entries.firstIndex(where: { $0.place.id == place }) else { return }
        #if canImport(Network) && canImport(Security)
        peerServers.removeValue(forKey: place)?.stop()
        #endif
        let oldDoor = Vouched.door(of: roster.entries[at].place.origin)
        var next = roster
        next.left.append(next.entries.remove(at: at))
        try next.save(home)
        roster = next
        let site = sites.removeValue(forKey: place)
        if let site { await rest(site) }
        unvouch(oldDoor)
        // 停的这会儿又连回来了，就别把它的东西清掉。
        guard sites[place] == nil else { return }
        wires.drop(place)
        site?.key?.leave(Self.secretName(place))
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
        writeSession()
        let all = sites
        for id in all.keys {
            sites[id]?.minding = []
            sites[id]?.waiting = nil
            sites[id]?.recheck = nil
            sites[id]?.resume = nil
            sites[id]?.listening = nil
            sites[id]?.ticking = nil
            sites[id]?.isHearing = false
            #if canImport(Darwin)
            sites[id]?.watch = nil
            #endif
        }
        #if canImport(Network) && canImport(Security)
        let runningPeers = Array(peerServers.values)
        peerServers.removeAll()
        for server in runningPeers { server.stop() }
        #endif
        for site in all.values { await rest(site) }
    }

    /// 有窗口看得见，就挂着等对面说变了；都看不见了就不挂，隔一会儿看一次的照旧。
    public func front(_ isFront: Bool) {
        self.isFront = isFront
        for place in places {
            if isFront { hark(place.id) } else { deafen(place.id) }
        }
    }

    /// 应用到后台去了：放开文件夹，别的应用要动同一个文件时不用等我们。手上的同步照样做完。
    public func pause() {
        isAway = true
        writeSession()
        for place in sites.keys { release(place) }
    }

    /// 回到前台了、网又通了：不管等到了哪里，马上看一遍，同步一次。
    public func wake() {
        let now = ContinuousClock.now
        guard isStarted, isAway || woken.map({ now - $0 >= pace.doze }) ?? true else { return }
        (woken, isAway) = (now, false)
        for place in places {
            release(place.id)
            mind(place.id)
        }
    }

    /// 写过还没传的，现在就传；正换着令牌的，等新的存好。最多等 `limit` 这么久，没传完的下次接着来。
    public func flush(within limit: Duration) async {
        let dirty = places.filter { place in
            place.habits.rhythm != .asked && sites[place.id].map { $0.owes && !(place.origin.isBatched && $0.isStuck) } == true
        }.map(\.id)
        // 旧的令牌已经作废，新的没存好就走了，下次就要重新登录。
        let keys = sites.values.compactMap(\.key)
        if dirty.isEmpty, keys.isEmpty { return }
        for place in dirty {
            hurry(place)
            // 正取着对面的图，先停下，把写的推过去：等图取完，应用早被收走了。已经到了的都记下了。
            if isBatched(place), sites[place]?.engine?.pushing.isTaking == true { sites[place]?.syncs.yield() }
        }
        await Self.first {
            await withTaskGroup(of: Void.self) { group in
                for place in dirty { group.addTask { await self.deliver(place) } }
                for key in keys { group.addTask { await key.settled(within: .seconds(5)) } }
            }
        } or: {
            try? await Task.sleep(for: limit)
        }
    }

    /// 把写过的传过去。攒着推的，自己的推完就算，不等对面的图取完：退出应用的人还在等。
    private func deliver(_ place: Place.ID) async {
        guard isBatched(place) else {
            try? await sync(place)
            return
        }
        await Self.first {
            try? await self.sync(place)
        } or: {
            while !Task.isCancelled, await self.isOwing(place) { try? await Task.sleep(for: .milliseconds(50)) }
        }
    }

    private func isOwing(_ place: Place.ID) -> Bool { sites[place]?.owes == true }

    /// 两件里先完一件就算完。`one` 是正事，没完的接着做；`other` 只是陪着等的，用完就停。
    private static func first(_ one: @escaping @Sendable () async -> Void, or other: @escaping @Sendable () async -> Void) async {
        let (done, over) = AsyncStream.makeStream(of: Never.self)
        Task {
            await one()
            over.finish()
        }
        let waiting = Task {
            await other()
            over.finish()
        }
        for await _ in done {}
        waiting.cancel()
    }

    /// 应用里写过、还没传出去的来源有没有。
    public var isDirty: Bool { sites.values.contains(where: \.owes) }

    // MARK: 里面

    /// 不再隔一会儿看一眼，也不听文件夹的动静。
    private func release(_ place: Place.ID) {
        sites[place]?.minding.forEach { $0.cancel() }
        sites[place]?.minding = []
        deafen(place)
        sites[place]?.resume?.cancel()
        sites[place]?.resume = nil
        sites[place]?.ticking?.cancel()
        sites[place]?.ticking = nil
        #if canImport(Darwin)
        sites[place]?.watch?.stop()
        sites[place]?.watch = nil
        #endif
    }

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
        if let ledger = try? ledger(place) {
            folder.reserved = { [weak ledger] path in
                ((try? ledger?.later(at: path)) ?? nil) != nil
            }
        }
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
        let tasks = site.minding + [site.waiting, site.recheck, site.resume, site.listening, site.ticking].compactMap(\.self)
        tasks.forEach { $0.cancel() }
        #if canImport(Darwin)
        site.watch?.stop()
        #endif
        for bringing in site.bringing.values { await bringing.stop() }
        await site.syncs.stop()
        await site.surveys.stop()
        for task in tasks { await task.value }
        // 正换着令牌的，等新的存好：旧的已经作废，丢了就要重新登录。没有回音的不一直等。
        await site.key?.settled(within: .seconds(5))
    }
}
