import Foundation

/// 跟上磁盘和远端的变化。
extension Library {
    /// 看一遍磁盘，远端的再同步一次。`byHand` 是人点的；系统叫醒的不算，太大的不会因此一遍一遍地重传。
    public func refresh(_ place: Place.ID, byHand: Bool = true) async throws {
        try await survey(place)
        guard isRemote(place) else { return }
        if byHand {
            // 太大、放不下没收的，人点了就再试一次。歇着的也马上试。
            if let engine = sites[place]?.engine {
                try engine.retry()
            } else {
                try ledger(place)?.lighten()
            }
            if isBatched(place) {
                try forgetOverfull(place)
                hurry(place)
            }
        }
        try await sync(place)
    }

    /// 仓库大得放不下，要等人来点的。上次打开时就知道了的也算。
    private func isOverfull(_ place: Place.ID) throws -> Bool {
        if sites[place]?.isOverfull == true { return true }
        guard isBatched(place), let why = try ledger(place)?.fact(Engine.overfull) else { return false }
        sites[place]?.isOverfull = true
        update(place) { $0.trouble = Trouble(.tooLarge, why) }
        return true
    }

    private func forgetOverfull(_ place: Place.ID) throws {
        sites[place]?.isOverfull = false
        if try ledger(place)?.fact(Engine.overfull) != nil { try ledger(place)?.setFact(Engine.overfull, nil) }
    }

    /// 对面说过不让写、改成只收了的，再试一次。
    public func retry(_ place: Place.ID) async throws {
        try ledger(place).map(Engine.forgive)
        try await refresh(place)
    }

    private func isAsked(_ place: Place.ID) -> Bool {
        places.first { $0.id == place }?.habits.rhythm == .asked
    }

    /// 刚换到不按流量算钱的网：等着取的附件可以取了。
    func freed() {
        guard isStarted, !network.isMetered else { return }
        for place in places where place.habits.attachments == .thrifty && (sites[place.id]?.status.later ?? 0) > 0 {
            again(place.id)
        }
    }

    /// 人刚认了证书、网刚换过：不等下一次，现在就来一趟。
    func again(_ place: Place.ID) {
        guard isStarted, sites[place] != nil, !isAsked(place) else { return }
        sites[place]?.waiting?.cancel()
        sites[place]?.waiting = Task { [weak self] in
            guard !Task.isCancelled, let self else { return }
            await self.runAgain(place)
        }
    }

    private func runAgain(_ place: Place.ID) async {
        sites[place]?.waiting = nil
        try? forgetOverfull(place)
        hurry(place)
        try? await sync(place)
    }

    /// 离开了这一篇，存好以后叫。写过就传的早就在传了，攒着的这时候推。不在这里等它推完。
    public func depart(_ doc: DocID) { records.catalog.known(doc).map { sendNow($0.place) } }

    /// 应用让到后面去了，存好以后叫。和离开一篇一样，几处攒着的都推。
    public func stepBack() { places.forEach { sendNow($0.id) } }

    private func sendNow(_ place: Place.ID) {
        guard isStarted, isBatched(place), !isAsked(place), let site = sites[place], site.isDirty, !site.isStuck else { return }
        hurry(place)
        sites[place]?.waiting = Task { [weak self] in
            if !Task.isCancelled { try? await self?.sync(place) }
        }
    }

    /// 不再等停笔，下一趟就推。这一趟要是正取着对面的，手上的取完就让给下一趟。叫完要接着叫 `sync`。
    func hurry(_ place: Place.ID) {
        guard isBatched(place) else { return }
        sites[place]?.waiting?.cancel()
        sites[place]?.waiting = nil
        sites[place]?.isUrgent = true
        if sites[place]?.isDirty == true { sites[place]?.engine?.pushing.want() }
    }

    func isBatched(_ place: Place.ID) -> Bool { places.contains { $0.id == place && $0.origin.isBatched } }

    /// 确认那一批是真删了，还是要从还有的那一边补回来。
    public func answerHeld(_ place: Place.ID, reallyGone: Bool) async throws {
        let held = sites[place]?.status.held ?? []
        if held.isEmpty { return }
        let engine = try engine(place)
        if reallyGone {
            try engine.approve(held)
        } else {
            try engine.putBack(held)
            if places.first(where: { $0.id == place })?.habits.direction == .send {
                try await engine.reclaim(held)
            }
        }
        update(place) { $0.held = [] }
        try forgetOverfull(place)
        hurry(place)
        try await sync(place)
    }

    // MARK: 点开了才取

    /// 把没取的附件取下来，不管是不是按流量算钱。取好了会说一声 `.arrived`。
    public func fetch(_ path: String, in place: Place.ID, progress: (@Sendable (Fetched) -> Void)? = nil) async throws {
        try await fetch([path], in: place, progress: progress)
    }

    /// 几个一起取，进度是合在一起的。
    public func fetch(_ paths: [String], in place: Place.ID, progress: (@Sendable (Fetched) -> Void)? = nil) async throws {
        guard sites[place] != nil, let about = places.first(where: { $0.id == place }) else { throw Self.unknown }
        if moving.contains(place) { throw Trouble(.other, "“\(about.name)”正在换，稍等一下") }
        let ledger = try ledger(place)
        let wanted: [Ledger.Later] = try paths.compactMap { try ledger?.later(at: $0) }
        if wanted.isEmpty { return }
        let allBytes: Int? = wanted.contains { $0.version.size < 0 } ? nil : wanted.reduce(0) { $0 + $1.version.size }
        var doneBytes = 0
        for one in wanted {
            try Task.checkCancellation()
            let bringing: Bringing
            if let existing = sites[place]?.bringing[one.path] {
                bringing = existing
            } else {
                let engine = try engine(place)
                let targetPath = one.path
                let fresh = Bringing { tell in
                    try await Arriving.$listener.withValue(tell) {
                        try await engine.bring(targetPath)
                    }
                }
                sites[place]?.bringing[one.path] = fresh
                bringing = fresh
            }
            let before = doneBytes
            let count = wanted.count
            do {
                let listener: (@Sendable (Int, Int?) -> Void)? = if let report = progress {
                    { size, whole in
                        report(Fetched(done: before + size, all: allBytes ?? (count == 1 ? whole : nil)))
                    }
                } else {
                    nil
                }
                _ = try await bringing.join(listener)
                doneBytes = before + max(0, one.version.size)
            } catch let refused as Refused {
                if await bringing.isOver, sites[place]?.bringing[one.path] === bringing {
                    sites[place]?.bringing.removeValue(forKey: one.path)
                }
                throw refused.trouble
            } catch {
                if await bringing.isOver, sites[place]?.bringing[one.path] === bringing {
                    sites[place]?.bringing.removeValue(forKey: one.path)
                }
                throw error
            }
            if await bringing.isOver, sites[place]?.bringing[one.path] === bringing {
                sites[place]?.bringing.removeValue(forKey: one.path)
            }
            hub.tell(.arrived(place: place, path: one.path))
        }
        if let progress, let whole = allBytes { progress(Fetched(done: whole, all: whole)) }
        let remaining = (try? ledger?.laters().count) ?? 0
        update(place) { $0.later = remaining }
        try await survey(place)
    }

    func isRemote(_ place: Place.ID) -> Bool { places.contains { $0.id == place && $0.origin != .folder } }

    // MARK: 看一遍

    func survey(_ place: Place.ID) async throws {
        guard let site = sites[place] else { throw Self.unknown }
        try await site.surveys.join { [weak self] in try await self?.look(place) }.value
    }

    /// 名单要全才说得准的时候用：刚打开应用，第一遍还没看完就等一等。
    func surveyed(_ place: Place.ID) async throws {
        if sites[place]?.isSurveyed != true { try await survey(place) }
    }

    private func look(_ place: Place.ID) async throws {
        if moving.contains(place) { throw CancellationError() }
        // 多数时候一眨眼就看完了，不用让界面跟着闪。
        let slow = Task { [weak self] in
            try await Task.sleep(for: .milliseconds(400))
            await self?.showIndexing(place)
        }
        defer {
            slow.cancel()
            update(place) { $0.isIndexing = false }
        }
        do {
            let incoming: [DocID]
            do { incoming = try await walk(place) } catch let trouble as Trouble where trouble.code == .notFound && sites[place]?.folder != nil {
                // 自己建的文件夹在“文件”里被改了名：重新找一遍。
                sites[place]?.folder = nil
                incoming = try await walk(place)
            }
            sites[place]?.isSurveyed = true
            if !isRemote(place) { update(place) { $0.trouble = nil } }
            for doc in incoming { hub.tell(.incoming(doc: doc)) }
        } catch let error where !(error is CancellationError) {
            let trouble = Trouble.of(error, "这个文件夹")
            update(place) { $0.trouble = trouble }
            throw trouble
        }
    }

    private func walk(_ place: Place.ID) async throws -> [DocID] {
        try await Survey(
            place: place, folder: folder(place), catalog: records.catalog,
            index: records.index, ledger: try? ledger(place)
        ) { [hub] in hub.docsChanged(place) }.run()
    }

    /// 轮到它说的时候可能已经看完了，那就别说了。
    private func showIndexing(_ place: Place.ID) {
        if !Task.isCancelled { update(place) { $0.isIndexing = true } }
    }

    // MARK: 同步

    func sync(_ place: Place.ID) async throws {
        while true {
            guard let site = sites[place] else { throw Self.unknown }
            // 半路让给了后面那一趟的，接着等那一趟。
            do { return try await site.syncs.join { [weak self] in try await self?.exchange(place) }.value } catch is Yielded {}
        }
    }

    private func exchange(_ place: Place.ID) async throws {
        if moving.contains(place) { throw CancellationError() }
        // 再试也一样，还每次都要拉几百 MB。
        if try isOverfull(place) { return }
        let wasDirty = sites[place]?.isDirty == true
        // 正写着的先不推，只把对面的取进来。攒着的来源才这样。
        let isPatient = isBatched(place) && sites[place]?.isUrgent != true
        let isHolding = isPatient && sites[place]?.lastWrite.map { ContinuousClock.now - $0 < pace.pause } == true
        sites[place]?.isUrgent = false
        sites[place]?.isDirty = false
        sites[place]?.isSending = wasDirty
        update(place) { $0.isSyncing = true }
        defer {
            sites[place]?.isSending = false
            update(place) { ($0.isSyncing, $0.work) = (false, nil) }
        }
        do {
            let report = try await engine(place).run(isHolding: isHolding, pause: isPatient ? pace.pause.seconds : 0)
            if report.didWork || !report.pulled.isEmpty || !report.clashes.isEmpty { try await survey(place) }
            // 先放着没传的，还算没传。
            if isBatched(place), report.isWaiting, report.refused == nil { sites[place]?.isDirty = true }
            // 不让写的、先放着的，还有几个没传出去要说得出来，不能说已经同步了。
            let left = report.refused == nil && !owes(place) ? 0 : await unsent(place)
            // 只是删了几篇的，数出来是零，也还是没传完。
            let unsent = report.refused == nil && owes(place) ? max(left, 1) : left
            update(place) { status in
                (status.held, status.refused, status.untouched, status.trouble) = (report.held, report.refused, report.untouched, report.stopped ?? Self.trouble(report))
                (status.certificate, status.unfollowed, status.later) = (report.stopped?.certificate, report.left, report.later)
                if report.stopped == nil {
                    (status.lastSynced, status.unsent, status.until, status.left) = (.now, unsent, nil, nil)
                }
            }
            if let stopped = report.stopped { throw stopped }
            sites[place]?.ticking?.cancel()
            sites[place]?.ticking = nil
            try? sites[place]?.ledger?.setFact("synced", String(Date.now.timeIntervalSinceReferenceDate))
            recheck(place)
        } catch let error where !(error is CancellationError) {
            let trouble = Trouble.of(error, "同步")
            let until = trouble.wait.map { Date.now.addingTimeInterval($0) }
            if wasDirty { sites[place]?.isDirty = true }
            if isBatched(place), trouble.code == .tooLarge {
                sites[place]?.isOverfull = true
                try? sites[place]?.ledger?.setFact(Engine.overfull, trouble.message)
            }
            let unsent = await unsent(place)
            update(place) {
                ($0.trouble, $0.unsent, $0.until, $0.certificate) = (trouble, unsent, until, trouble.certificate)
                if until == nil { $0.left = nil }
            }
            if let wait = trouble.wait {
                tick(place)
                resume(place, after: wait)
            }
            throw trouble
        } catch {
            // 半路停下的，写过的也许还没传。
            if wasDirty, isBatched(place) { sites[place]?.isDirty = true }
            throw error
        }
    }

    /// 攒着推的，写过还没推。
    private func owes(_ place: Place.ID) -> Bool { isBatched(place) && sites[place]?.isDirty == true }

    /// 一两个文件的事，说出是哪个。
    private static func trouble(_ report: Engine.Report) -> Trouble? {
        if let words = report.refused { return Trouble(.noPermission, "服务器不让写，改成只收了" + (words.isEmpty ? "" : "：\(words)")) }
        guard let (path, why) = report.troubles.min(by: { $0.key < $1.key }) else { return nil }
        let more = report.troubles.count > 1 ? "等 \(report.troubles.count) 个文件" : ""
        return Trouble(.other, "“\(Paths.name(path))”\(more)没同步成：\(why)")
    }

    /// 这台设备上写过、还没传出去的有几个。
    public func unsent(_ place: Place.ID) async -> Int {
        guard let about = places.first(where: { $0.id == place && !$0.isReadOnly }),
              about.habits.direction != .receive,
              let ledger = try? ledger(place), let folder = try? folder(place)
        else { return 0 }
        let habits = about.habits
        return (try? await folder.run { try Engine.unsent($0, ledger, habits: habits) }) ?? 0
    }

    private func show(_ done: Int, _ total: Int, _ place: Place.ID) {
        update(place) { if $0.isSyncing, $0.work?.total != total || ($0.work?.done ?? 0) < done { $0.work = .init(done: done, total: total) } }
    }

    func ledger(_ place: Place.ID) throws -> Ledger? {
        guard isRemote(place) else { return nil }
        if let ready = sites[place]?.ledger { return ready }
        let ledger = try Ledger(ledgerURL(place))
        sites[place]?.ledger = ledger
        if let last = try ledger.fact("synced").flatMap(Double.init) { update(place) { $0.lastSynced = Date(timeIntervalSinceReferenceDate: last) } }
        return ledger
    }

    private func journal(of place: Place.ID, _ about: Place, _ ledger: Ledger, _ key: Key) -> Journal {
        if let ready = sites[place]?.journal { return ready }
        let origin = about.origin
        let created = Journal(ledger, hidden: {
            var secrets = [String]()
            switch origin {
            case let .webdav(_, user) where !user.isEmpty: secrets.append(user)
            case let .s3(_, _, _, _, keyID) where !keyID.isEmpty: secrets.append(keyID)
            case let .git(git) where !git.user.isEmpty: secrets.append(git.user)
            default: break
            }
            let raw = key.secret
            if !raw.isEmpty { secrets.append(raw) }
            if let grant = Grant(secret: raw) {
                secrets.append(grant.inside.access)
                if let r = grant.inside.refresh { secrets.append(r) }
                if let s = grant.inside.site?.access { secrets.append(s) }
            }
            return secrets
        })
        sites[place]?.journal = created
        return created
    }

    private func engine(_ place: Place.ID) throws -> Engine {
        if let ready = sites[place]?.engine { return ready }
        guard let about = places.first(where: { $0.id == place }), let ledger = try ledger(place) else { throw Self.unknown }
        let key: Key
        if case .peer = about.origin {
            key = try self.key(of: place) ?? self.key(for: "")
        } else {
            guard let stored = try self.key(of: place) else { throw Trouble(.badCredentials, "这台设备上没有“\(about.name)”的密码") }
            key = stored
        }
        let wire = wires.wire(for: place, origin: about.origin)
        guard let remote = try about.origin.remote(secret: key.secret, transport: wire, key: key) else { throw Self.unknown }
        let journal = journal(of: place, about, ledger, key)
        let engine = Engine(
            folder: try folder(place), remote: remote, ledger: ledger, device: device, writes: !about.isReadOnly, gap: pace.gap.seconds,
            habits: about.habits,
            rechoose: { [weak self] next in await self?.rechoose(next, for: place) },
            isMetered: { [network] in network.isMetered },
            journal: journal,
            keep: { [records] path, old in records.keep(old, at: path, in: place) },
            progress: { [weak self] done, total in
                // 几千件的时候，一件说一次也太吵。
                guard total >= 10, done % max(1, total / 50) == 0 || done == total else { return }
                Task { await self?.show(done, total, place) }
            })
        sites[place]?.engine = engine
        return engine
    }

    // MARK: 一直看着

    func mind(_ place: Place.ID) {
        if isAway { return }
        let look = Task { [weak self, pace] in
            // 资料库没了就不用看了。没看成的原因已经写在状态里。
            while !Task.isCancelled, await self?.isDone({ try await $0.survey(place) }) != nil { try? await Task.sleep(for: pace.look) }
        }
        sites[place]?.minding.append(look)
        if isRemote(place), !isAsked(place) {
            _ = try? ledger(place)
            hark(place)
            let sync = Task { [weak self, pace] in
                var pause = pace.sync
                while !Task.isCancelled, await self?.isAsked(place) == false, let isDone = await self?.isDone({ try await $0.sync(place) }) {
                    let isBusy = await self?.isBusy(place) == true
                    let isLocked = await self?.isLocked(place) == true
                    let longest = pace.sync * 15
                    pause = isDone || isBusy ? pace.sync : (isLocked ? longest : min(pause * 2, longest))
                    try? await Task.sleep(for: pause)
                    let since = ContinuousClock.now
                    while !Task.isCancelled, await self?.isHearing(place) == true, ContinuousClock.now - since + pause < pace.whole {
                        try? await Task.sleep(for: pace.sync)
                    }
                }
            }
            sites[place]?.minding.append(sync)
        }
        #if canImport(Darwin)
        guard let folder = try? folder(place) else { return }
        sites[place]?.watch = FolderWatch(folder) { [weak self] in Task { await self?.stirred(place) } }
        #endif
    }

    private func isDone(_ work: @Sendable (isolated Library) async throws -> Void) async -> Bool {
        do { try await work(self) } catch { return false }
        return true
    }

    #if canImport(Darwin)
    /// 一次改动往往连着响好几声，合用下一遍就够了。
    private func stirred(_ place: Place.ID) async { try? await survey(place) }
    #endif

    /// 刚写过去的还没把握，过一会儿再看一眼。早点看清楚，别处的改动才不会被当成是没看见我写的。
    private func recheck(_ place: Place.ID) {
        // 攒着推的挡得住同时写的，说不清的那一次平常那一趟就看得清。等着人答的，看多少遍都一样。
        guard isStarted, !isBatched(place), let site = sites[place], site.recheck == nil, let sent = try? site.ledger?.sent(), !Set(sent.keys).isSubset(of: site.status.held) else { return }
        sites[place]?.recheck = Task { [weak self, pace] in
            try? await Task.sleep(for: pace.recheck)
            if !Task.isCancelled { await self?.lookAgain(place) }
        }
    }

    private func lookAgain(_ place: Place.ID) async {
        sites[place]?.recheck = nil
        try? await sync(place)
    }

    private func isBusy(_ place: Place.ID) -> Bool { sites[place]?.status.trouble?.code == .busy }
    private func isLocked(_ place: Place.ID) -> Bool { sites[place]?.isLockedOut == true }
    private func isHearing(_ place: Place.ID) -> Bool { sites[place]?.isHearing == true }

    /// 还要歇几秒，一秒说一次，看得见的窗口才数。
    private func tick(_ place: Place.ID) {
        guard sites[place] != nil else { return }
        sites[place]?.ticking?.cancel()
        sites[place]?.ticking = Task { [weak self] in
            while !Task.isCancelled, let left = await self?.tickOnce(place) {
                if left == 0 { return }
                try? await Task.sleep(for: .seconds(1))
            }
        }
    }

    private func tickOnce(_ place: Place.ID) -> Int? {
        guard let left = sites[place]?.status.seconds() else { return nil }
        if isFront, !isAway { update(place) { $0.left = left } }
        return left
    }

    /// 歇够了接着来。
    private func resume(_ place: Place.ID, after wait: TimeInterval) {
        guard isStarted else { return }
        sites[place]?.resume?.cancel()
        sites[place]?.resume = Task { [weak self] in
            try? await Task.sleep(for: .seconds(wait + 0.05))
            if !Task.isCancelled { await self?.resumeNow(place) }
        }
    }

    private func resumeNow(_ place: Place.ID) async {
        sites[place]?.resume = nil
        try? await sync(place)
    }

    func deafen(_ place: Place.ID) {
        sites[place]?.listening?.cancel()
        sites[place]?.listening = nil
        sites[place]?.isHearing = false
    }

    /// 挂着等对面说变了，一变就同步，不用等到下一次去看。只有会这样说的来源才有。
    func hark(_ place: Place.ID) {
        guard isStarted, isFront, !isAway, !isAsked(place), sites[place]?.listening == nil,
              let origin = places.first(where: { $0.id == place })?.origin
        else { return }
        let isDropbox: Bool
        switch origin {
        case .dropbox: isDropbox = true
        case let .webdav(address, _) where WebDAV.mayListen(address): isDropbox = false
        case let .peer(peer) where WebDAV.mayListen(peer.address): isDropbox = false
        default: return
        }
        let longest = isDropbox ? pace.sync * 5 : pace.sync
        let shortest = Duration.milliseconds(500)
        sites[place]?.listening = Task { [weak self, pace] in
            var pause = Duration.zero
            if let until = await self?.listenAgain(of: place) {
                let left = until - ContinuousClock.now
                if left > .zero { try? await Task.sleep(for: left) }
            }
            while !Task.isCancelled, let self {
                let began = ContinuousClock.now
                do {
                    if await self.isDeafEar(of: place) { return }
                    guard let ear = await self.readyEar(of: place) else {
                        pause = max(pace.settle, shortest)
                        try? await Task.sleep(for: pause)
                        continue
                    }
                    let (hasChanged, rest) = try await ear.listen()
                    let active = !isDropbox ? !(await self.isDeafEar(of: place)) : true
                    await self.heard(place, rest: rest, isOn: active)
                    if !isDropbox, !active { return }
                    let isSteady = ContinuousClock.now - began > pace.steady
                    let isDone = if hasChanged { await self.isDone { try await $0.sync(place) } } else { true }
                    pause = isDone && (!hasChanged || isSteady) ? .zero : max(pause * 2, shortest)
                    pause = max(min(pause, isDone ? pace.sync : longest), .seconds(rest))
                } catch is CancellationError {
                    return
                } catch let trouble as Trouble {
                    await self.heard(place, rest: nil, isOn: false)
                    pause = trouble.wait.map { .seconds($0) } ?? min(max(pause * 2, max(pace.settle, shortest)), longest)
                } catch {
                    await self.heard(place, rest: nil, isOn: false)
                    pause = min(max(pause * 2, max(pace.settle, shortest)), longest)
                }
                try? await Task.sleep(for: pause)
            }
        }
    }

    private func isDeafEar(of place: Place.ID) -> Bool {
        (sites[place]?.engine?.ear as? WebDAV)?.isDeaf == true
    }

    private func listenAgain(of place: Place.ID) -> ContinuousClock.Instant? { sites[place]?.listenAgain }

    private func readyEar(of place: Place.ID) -> (any Listening)? {
        guard let site = sites[place], !site.isStuck, let ear = site.engine?.ear, ear.isReady else { return nil }
        return ear
    }

    private func heard(_ place: Place.ID, rest: TimeInterval?, isOn: Bool) {
        if let rest { sites[place]?.listenAgain = .now + .seconds(rest) }
        sites[place]?.isHearing = isOn
    }

    /// 应用里刚写过，过一会儿同步出去。
    func syncSoon(_ place: Place.ID) {
        guard isRemote(place) else { return }
        sites[place]?.isDirty = true
        sites[place]?.lastWrite = .now
        let isBatched = isBatched(place)
        // 要等停笔才推，这会儿就不能再说已经同步了。
        if isBatched { update(place) { $0.unsent = max($0.unsent, 1) } }
        guard isStarted, !isAsked(place), !(isBatched && sites[place]?.isStuck == true) else { return }
        sites[place]?.waiting?.cancel()
        sites[place]?.waiting = Task { [weak self, pace] in
            try? await Task.sleep(for: isBatched ? pace.pause : pace.settle)
            if !Task.isCancelled { await self?.push(place) }
        }
    }

    /// 停笔够久了。时候到了就是到了，不用再比一遍钟。
    private func push(_ place: Place.ID) async {
        if isBatched(place) {
            // 说话的就是等着的那一个，别把自己取消了。
            sites[place]?.waiting = nil
            hurry(place)
        }
        try? await sync(place)
    }
}
