import Foundation

/// 跟上磁盘和远端的变化。
extension Library {
    /// 看一遍磁盘，远端的再同步一次。
    public func refresh(_ place: Place.ID) async throws {
        try await survey(place)
        if isRemote(place) { try await sync(place) }
    }

    /// 确认那一批是真删了，还是要从还有的那一边补回来。
    public func answerHeld(_ place: Place.ID, reallyGone: Bool) async throws {
        let held = sites[place]?.status.held ?? []
        if held.isEmpty { return }
        let engine = try engine(place)
        try reallyGone ? engine.approve(held) : engine.putBack(held)
        update(place) { $0.held = [] }
        try await sync(place)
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
        try await Survey(place: place, folder: folder(place), catalog: records.catalog, index: records.index) { [hub] in hub.docsChanged(place) }.run()
    }

    /// 轮到它说的时候可能已经看完了，那就别说了。
    private func showIndexing(_ place: Place.ID) {
        if !Task.isCancelled { update(place) { $0.isIndexing = true } }
    }

    // MARK: 同步

    func sync(_ place: Place.ID) async throws {
        guard let site = sites[place] else { throw Self.unknown }
        try await site.syncs.join { [weak self] in try await self?.exchange(place) }.value
    }

    private func exchange(_ place: Place.ID) async throws {
        if moving.contains(place) { throw CancellationError() }
        let wasDirty = sites[place]?.isDirty == true
        sites[place]?.isDirty = false
        sites[place]?.isSending = wasDirty
        update(place) { $0.isSyncing = true }
        defer {
            sites[place]?.isSending = false
            update(place) { ($0.isSyncing, $0.work) = (false, nil) }
        }
        do {
            let report = try await engine(place).run()
            if report.didWork || !report.pulled.isEmpty || !report.clashes.isEmpty { try await survey(place) }
            update(place) { status in
                (status.held, status.trouble) = (report.held, report.stopped ?? Self.trouble(report))
                if report.stopped == nil { (status.lastSynced, status.unsent) = (.now, 0) }
            }
            if let stopped = report.stopped { throw stopped }
            try? sites[place]?.ledger?.setFact("synced", String(Date.now.timeIntervalSinceReferenceDate))
            recheck(place)
        } catch let error where !(error is CancellationError) {
            let trouble = (error as? Refused)?.trouble ?? Trouble.of(error, "同步")
            if wasDirty { sites[place]?.isDirty = true }
            let unsent = await unsent(place)
            update(place) { ($0.trouble, $0.unsent) = (trouble, unsent) }
            throw trouble
        }
    }

    /// 一两个文件的事，说出是哪个。
    private static func trouble(_ report: Engine.Report) -> Trouble? {
        guard let (path, why) = report.troubles.min(by: { $0.key < $1.key }) else { return nil }
        let more = report.troubles.count > 1 ? "等 \(report.troubles.count) 个文件" : ""
        return Trouble(.other, "“\(Paths.name(path))”\(more)没同步成：\(why)")
    }

    /// 这台设备上写过、还没传出去的有几个。
    public func unsent(_ place: Place.ID) async -> Int {
        guard places.contains(where: { $0.id == place && !$0.isReadOnly }), let ledger = try? ledger(place), let folder = try? folder(place) else { return 0 }
        return (try? await folder.run { try Engine.unsent($0, ledger) }) ?? 0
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

    private func engine(_ place: Place.ID) throws -> Engine {
        if let ready = sites[place]?.engine { return ready }
        guard let about = places.first(where: { $0.id == place }), let ledger = try ledger(place) else { throw Self.unknown }
        guard let secret = try secrets.secret(for: Self.secretName(place)) else {
            throw Trouble(.badCredentials, "这台设备上没有“\(about.name)”的密码")
        }
        guard let remote = about.origin.remote(secret: secret, transport: transport) else { throw Self.unknown }
        let engine = Engine(
            folder: try folder(place), remote: remote, ledger: ledger, device: device, writes: !about.isReadOnly,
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
        if isRemote(place) {
            _ = try? ledger(place)
            let sync = Task { [weak self, pace] in
                var pause = pace.sync
                while !Task.isCancelled, let isDone = await self?.isDone({ try await $0.sync(place) }) {
                    // 连不上就越等越久，别一直敲门。
                    pause = isDone ? pace.sync : min(pause * 2, pace.sync * 15)
                    try? await Task.sleep(for: pause)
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
        guard isStarted, sites[place]?.recheck == nil, (try? sites[place]?.ledger?.isWaiting()) == true else { return }
        sites[place]?.recheck = Task { [weak self, pace] in
            try? await Task.sleep(for: pace.recheck)
            if !Task.isCancelled { await self?.lookAgain(place) }
        }
    }

    private func lookAgain(_ place: Place.ID) async {
        sites[place]?.recheck = nil
        try? await sync(place)
    }

    /// 应用里刚写过，过一会儿同步出去。
    func syncSoon(_ place: Place.ID) {
        guard isRemote(place) else { return }
        sites[place]?.isDirty = true
        guard isStarted else { return }
        sites[place]?.waiting?.cancel()
        sites[place]?.waiting = Task { [weak self, pace] in
            try? await Task.sleep(for: pace.settle)
            if !Task.isCancelled { try? await self?.sync(place) }
        }
    }
}
