import Foundation

/// 让一个文件夹和远端保持一致。
///
/// 每一篇都先**并进来**再**写回去**：对面有新的，先并进本地，记下“说好的这一版”；本地和它不一样，
/// 再带着它的版本写给对面。说好的那一版因此永远是对面真有过、而且本地已经包含的，断在哪一步都只是重来。
final class Engine: Sendable {
    struct Report: Sendable {
        /// 本地内容被换过的。
        var pulled: Set<String> = []
        var clashes: [String] = []
        /// 没同步成的，和原因。
        var troubles: [String: String] = [:]
        /// 对面有、这里不碰的。不算没同步成。
        var untouched: [PlaceStatus.Untouched] = []
        /// 少了一大批，等人确认的。
        var held: [String] = []
        /// 对面不让写了，它的原话。
        var refused: String?
        /// 本地有要传的，这一趟说好了先不传。
        var isWaiting = false
        /// 登录失效、断网这些，剩下的都没做。
        var stopped: Trouble?
        /// 停下来只是因为推不过去，对面的还取得来。
        var isOnlyOut = false
        /// 这一趟动过东西。
        var didWork = false
        /// 只发的时候，对面多出来、改过、删掉的，没有跟，和原因。
        var left: [PlaceStatus.Untouched] = []
        /// 先没取的附件有几个。
        var later = 0
    }

    /// 做到第几件，一共几件。
    typealias Progress = @Sendable (_ done: Int, _ total: Int) -> Void

    /// 写完隔这么久再看还在，才算没被同时写的人盖掉。看过之前少了的都补回去，不去猜是谁删的。
    static let crossing: TimeInterval = 30
    /// 像是只传了一半的，最多等这么久。
    static let halfSent: TimeInterval = 600

    let folder: Folder
    let remote: any Remote
    let ledger: Ledger
    let device: String
    /// 只读的来源只取不传。
    private let rawWrites: Bool
    var isWriting: Bool { rawWrites && state.withLock { habits.direction != .receive } }
    var writes: Bool { isWriting }
    var isTaking: Bool { state.withLock { habits.direction != .send } }
    let now: @Sendable () -> Date
    /// 覆盖、删除之前留一份底。
    let keep: @Sendable (_ path: String, _ old: Data) -> Void
    let progress: Progress
    let rechoose: @Sendable (Habits) async throws -> Void
    let isMetered: @Sendable () -> Bool
    let journal: Journal?
    let suspects = Suspects()
    let later = Later()
    /// 同时处理几篇。
    let width: Int
    /// 两次推送至少隔这么久。
    let gap: TimeInterval
    /// 歇一会儿。测试里不真的等。
    let rest: @Sendable (TimeInterval) async throws -> Void
    /// 攒着推的才有。
    let batch: (any Batching)?
    let pushing: Pushing
    let state = NSLock()
    nonisolated(unsafe) private var looked: RemoteTraits?
    nonisolated(unsafe) var turn = 0
    nonisolated(unsafe) var full: Fullness?
    nonisolated(unsafe) var habits: Habits
    nonisolated(unsafe) var isBusy = false
    nonisolated(unsafe) var seenSendOnly: [String: (tag: String?, hash: String?)] = [:]

    var ear: (any Listening)? { remote as? any Listening }

    init(
        folder: Folder, remote: any Remote, ledger: Ledger, device: String, writes: Bool = true, width: Int = 4, gap: TimeInterval = 0, most: Int = 32 << 20,
        habits: Habits = Habits(),
        rechoose: @escaping @Sendable (Habits) async throws -> Void = { _ in },
        isMetered: @escaping @Sendable () -> Bool = { false },
        journal: Journal? = nil,
        now: @escaping @Sendable () -> Date = { .now }, rest: @escaping @Sendable (TimeInterval) async throws -> Void = { try await Task.sleep(for: .seconds($0)) },
        keep: @escaping @Sendable (String, Data) -> Void = { _, _ in }, progress: @escaping Progress = { _, _ in }
    ) {
        (self.folder, self.remote, self.ledger, self.device, batch, pushing) = (folder, remote, ledger, device, remote as? any Batching, Pushing(most))
        (self.rawWrites, self.width, self.gap, self.now, self.rest, self.keep, self.progress) = (writes, width, gap, now, rest, keep, progress)
        (self.habits, self.rechoose, self.isMetered, self.journal) = (habits, rechoose, isMetered, journal)
    }

    func adopt(_ now: Habits) {
        state.withLock { habits = now }
    }

    func meet() throws {
        try state.withLock {
            try ledger.belong(to: remote.identity)
            try remote.use(ledger, isWriting: rawWrites && habits.direction != .receive)
        }
    }

    private static func plainly(_ trouble: Trouble) -> String {
        if trouble.code == .busy, let comma = trouble.message.firstIndex(of: "，") {
            return String(trouble.message[..<comma])
        }
        return trouble.message
    }

    /// 同步到没有事可做。连目录都列不出来才报错，单个文件的失败记在结果里。
    ///
    /// `isHolding` 是这一趟只把对面的取进来，本地的先不动对面；`pause` 是这么多秒之内刚写过的先不传，多半是别的程序正写着。攒着推的才用得上。
    func run(isHolding: Bool = false, pause: TimeInterval = 0) async throws -> Report {
        defer { state.withLock { isBusy = false } }
        do {
            let report = try await goRun(isHolding: isHolding, pause: pause)
            state.withLock { isBusy = false }
            journal?.end(why: report.stopped.map(Self.plainly), troubles: report.troubles)
            return report
        } catch is CancellationError {
            state.withLock { isBusy = false }
            journal?.close()
            throw CancellationError()
        } catch {
            state.withLock { isBusy = false }
            journal?.end(why: Self.plainly(Trouble.of(error, "同步")))
            throw error
        }
    }

    private func goRun(isHolding: Bool, pause: TimeInterval) async throws -> Report {
        try meet()
        state.withLock {
            isBusy = true
            turn += 1
        }
        pushing.begin()
        defer { pushing.begin() }
        if batch != nil { try pushing.recall(ledger) }
        let traits = try await connect()
        var report = Report(refused: try ledger.fact(Self.refusal))
        for round in 1...6 {
            report.troubles = [:]
            let again = try await pass(traits, isHolding, pause, isLast: round == 6, &report)
            if again.isEmpty || report.stopped != nil { break }
            // 正好在最后一趟知道对面不让写的，不用再等谁。
            if round == 6, report.refused == nil {
                for path in again { report.troubles[path] = "一直有人在改，先放一放" }
                // 也可能是服务器换了脾气，下次重新试一遍它会什么。
                try ledger.setTraits(nil)
            }
        }
        try ledger.sweep()
        return report
    }

    /// 那一批确实不要了，下一趟照删。
    func approve(_ paths: [String]) throws { try ledger.allow(paths) }

    /// 不是真删的：忘掉以前说好的，下一趟从还有的那一边补齐。
    func putBack(_ paths: [String]) throws {
        try ledger.together {
            try paths.forEach(ledger.forget)
            // 仓库里后来写明了不要的，人说了要，也放回去。
            if batch != nil { try ledger.want(paths) }
        }
    }

    /// 人点了再试一次：也许刚腾出地方，也许服务器肯收大的了。
    func retry() throws {
        state.withLock { full = nil }
        try ledger.lighten()
        pushing.rested()
        later.clear()
        (remote as? WebDAV)?.lookWhole()
    }

    private func connect() async throws -> RemoteTraits {
        if let ready = state.withLock({ looked }) { return ready }
        if let traits = try ledger.traits() {
            remote.recall(traits)
            return traits
        }
        let traits = try await remote.probe(writing: writes)
        // 只读时没试过写，以后能写了要重新试。Git 会什么是定好的，不用。
        if writes || batch != nil {
            try ledger.setTraits(traits)
        } else if remote.isExact {
            state.withLock { looked = traits }
        }
        return traits
    }

    // MARK: 一趟

    private func pass(_ traits: RemoteTraits, _ isHolding: Bool, _ pause: TimeInterval, isLast: Bool, _ report: inout Report) async throws -> Set<String> {
        let local = try await folder.run { try $0.list() }
        let there = try await remote.list(), pending = try await recount()
        let bases = try respelled(ledger.bases(), local, there)
        let known = try ledger.hashes()
        let aliases = aliases(local, bases, there)
        let followed = try await followFolders(bases, known, local, there)
        let currentHabits = state.withLock { habits }
        let reach = Realm(currentHabits, isBlind: remote.isCaseBlind || folder.isCaseBlind)
        let holds: @Sendable (String) -> Bool = { path in
            reach.holds(path) || (!followed.isEmpty && bases[path] != nil && followed.contains { Paths.isInside(path, $0) })
        }
        let managedItems = reach.isWhole ? local.items : local.items.filter { holds(aliases[$0.path] ?? $0.path) }
        let hashes = try await hash(managedItems, known: known, isPeek: !reach.isWhole)
        var pass = Pass(traits: traits, sent: try ledger.sent(), leaving: try ledger.leaving(), heavy: try ledger.heavy(), hashes: hashes)
        pass.before = known
        pass.holds = holds
        let localFolders = Set(local.folders.map { $0.precomposedStringWithCanonicalMapping })
        pass.isHere = { localFolders.contains($0.precomposedStringWithCanonicalMapping) }
        (pass.isHolding, pass.pause, pass.allowed, pass.pending) = (isHolding || report.refused != nil, pause, try ledger.allowed(), pending)
        report.isWaiting = false
        report.untouched = (batch != nil || there.isWhole)
            ? there.unseen.filter { reach.holds($0.key) }.map { .init(path: $0.key, why: $0.value) }.sorted { $0.path < $1.path }
            : []
        let items = try pair(bases, local, there, aliases: aliases, &pass, &report)
        try remember(there, reach)
        defer {
            try? ledger.settle()
            journal?.flush()
        }
        let again = try await go(items, &pass, isLast, &report)
        try tell(pass, &report)
        return again
    }

    /// 推过、没听到回音的那几次，到底推成了没有。对面的历史说得准，照着字去猜说不准：别处接着同一句写过的，会写成两句。
    ///
    /// 推成了的，从那一版接着算。返回还说不准的那几次里有哪几篇：也许还在路上，别急着忘掉。
    private func recount() async throws -> Set<String> {
        guard let batch else { return [] }
        let pushes = try ledger.pushes()
        guard let first = pushes.first else { return [] }
        if batch.head == first.since {
            // 对面还是老样子。过了这么久的，不会再来了。
            let left = pushes.filter { now().timeIntervalSince($0.at) <= Self.halfSent }
            if left.isEmpty { try ledger.unpush() }
            return Set(left.flatMap { $0.files.map(\.path) })
        }
        let there = try await batch.landed(Set(pushes.map(\.id)), since: first.since) ?? []
        try ledger.together {
            for push in pushes where there.contains(push.id) { try push.files.forEach(ledger.landed) }
            try ledger.unpush()
        }
        return []
    }

    private func go(_ all: [Item], _ pass: inout Pass, _ isLast: Bool, _ report: inout Report) async throws -> Set<String> {
        var items = all
        var again = try await followRenames(&items, &pass, &report)
        try turn(&items, &pass)
        try ledger.settle()
        // 仓库里写明了不要的，新的不传。早就在里面的、从里面挪过去的照常。
        if batch != nil { items.removeAll { [pass] in $0.base == nil && $0.remote == nil && isIgnored($0, pass) } }
        await findTwins(items, &pass)
        report.held = try holdBack(items, pass)
        pass.held = Set(report.held)
        if !again.isEmpty { report.didWork = true }

        var stages = Dictionary(grouping: items) { stage($0) }.mapValues { $0.sorted { Self.isNewer($0, $1) } }, order = Stage.allCases
        // 传到一半老是断：字先走、单独走，附件从小的开始，一个传不完的不能挡着后面的。
        let isShaky = pushing.isShaky
        if isShaky {
            order = [.docs, .leaving, .sending, .reading, .taking, .removing]
            stages[.sending]?.sort { (Self.weight($0), $0.path) < (Self.weight($1), $1.path) }
        }
        // 大的刚断过，歇一会儿再传：不能每次停笔都把几十 MB 传一遍。
        let resting = pushing.isResting(now()) ? (stages[.sending] ?? []).filter { Self.weight($0) > Pushing.small } : []
        if !resting.isEmpty { stages[.sending]?.removeAll { Self.weight($0) > Pushing.small } }
        defer { if !resting.isEmpty { report.isWaiting = true } }
        if let batch { batch.expect(await wanted(order.flatMap { stages[$0] ?? [] }, pass)) }

        var count = Count(total: items.count { !isSettled($0, pass) }), stuck: Trouble?
        // 只是推不过去的，不耽误对面的进来：记下原因，后面的照取。返回要不要接着做。
        func goesOn() -> Bool {
            guard let why = report.stopped, report.isOnlyOut else { return false }
            (stuck, report.stopped) = (why, nil)
            return true
        }
        for stage in order where report.stopped == nil && (stuck == nil || !stage.isOut) {
            let own = stages[stage] ?? []
            let isTurning = batch != nil && (stage == .reading && [.reading, .taking].contains { stages[$0]?.contains { !isSettled($0, pass) } == true } || isShaky && stage == .sending && !own.isEmpty)
            if isTurning, stuck == nil {
                // 自己写的先走，不等对面的：慢的网上可能要很久，断了还会把它拖住。反正还要再来一趟的，下一趟再一起推、再取。
                if !again.isEmpty, !isLast { return again }
                if try await !submit(pass, &report, &again) {
                    if !goesOn() { return again }
                    if stage.isOut { continue }
                }
            }
            // 没有要取的就没有推过，不能说自己的都推完了。
            if stage == .reading, isTurning { pushing.take(owes: stuck != nil || report.isWaiting) }
            if stage == (batch != nil ? .leaving : .removing) {
                let clashing = (stages[.taking] ?? []).filter { $0.local != nil && $0.hash != $0.base?.hash }
                try await keepUnsent(own, items, &again, report, &pass, late: resting + clashing + (isShaky ? stages[.sending] ?? [] : []))
                pass.isPausing = pass.pause > 0 && report.isWaiting
            }
            // 推不上去的，剩下的重看一趟再说。
            try ledger.settle()
            journal?.flush()
            if try await !work(own, stage, pass, &count, &report, &again), !goesOn() { return again }
            // 有刚写的等着推，剩下的下一趟接着取。
            if pushing.isAsked { break }
        }
        if let stuck {
            report.stopped = report.stopped ?? stuck
            return again
        }
        // 反正还要再来一趟的，到时候一起推，少一个提交。
        if report.stopped == nil, again.isEmpty || isLast { _ = try await submit(pass, &report, &again) }
        return again
    }

    /// 附件先传出去，再传引用它们的文档，别处看到时图已经在了。取进来的反过来，先看得到字，图和大文件慢慢来。最后才删。
    ///
    /// 攒着推的，要推的都在前面：`leaving` 是从对面删的，和新的在同一个提交里；`reading` 是只取不推的文档。别的来源没有这两样。
    private enum Stage: CaseIterable {
        case sending, docs, leaving, reading, taking, removing
        /// 是往对面写的。只有攒着推的才分得这样清。
        var isOut: Bool { self == .sending || self == .docs || self == .leaving }
    }

    private func stage(_ item: Item) -> Stage {
        let isOwn = item.remote == nil || item.local != nil && item.hash != item.base?.hash
        if item.isRemoval, batch == nil || item.local == nil || item.hash == item.base?.hash { return batch != nil && item.local == nil && item.remote != nil ? .leaving : .removing }
        if Paths.isDoc(item.path) { return batch == nil || isOwn ? .docs : .reading }
        // 两边都改过的附件，要先取来才知道怎么合，别挡着字。
        if batch != nil, item.local != nil, let file = item.remote, item.base?.isAt(file) != true { return .taking }
        return isOwn ? .sending : .taking
    }

    /// 自己写的先传，对面的从最近改过的取起。
    private static func isNewer(_ a: Item, _ b: Item) -> Bool {
        let date = { (item: Item) in item.remote.map { $0.version.modified?.timeIntervalSinceReferenceDate ?? 0 } ?? .infinity }
        return date(a) == date(b) ? a.path < b.path : date(a) > date(b)
    }

    /// 两边都还是说好的样子，什么都不用做。
    private func isSettled(_ item: Item, _ pass: Pass) -> Bool {
        if item.base == nil, item.local == nil { return !isTaking || isLater(item, pass) }
        if !isTaking, item.remote == nil { return item.base != nil && item.hash == item.base?.hash }
        guard let base = item.base, item.local != nil, let remote = item.remote else { return false }
        return (!isTaking || (base.isAt(remote) && pass.sent[item.path] == nil)) && (!isWriting || item.hash == base.hash)
    }

    private struct Count { var done = 0, total: Int }

    /// 返回要不要接着做后面的。
    private func work(
        _ items: [Item], _ stage: Stage, _ pass: Pass, _ count: inout Count, _ report: inout Report, _ again: inout Set<String>
    ) async throws -> Bool {
        var offline = 0, rest = items[...]
        while true {
            try await some(&rest, stage, pass, &offline, &count, &report, &again)
            // 攒满了，手上的都收好尾才停下来，先推一次。
            if report.stopped != nil || pushing.isAsked || rest.isEmpty && !isFull(0, 0) { return true }
            guard try await submit(pass, &report, &again) else { return false }
        }
    }

    private func some(
        _ rest: inout ArraySlice<Item>, _ stage: Stage, _ pass: Pass, _ offline: inout Int, _ count: inout Count, _ report: inout Report, _ again: inout Set<String>
    ) async throws {
        try await withThrowingTaskGroup(of: Outcome.self) { group in
            var (running, going, blocked) = (0, 0, 0)
            while true {
                while running < width, report.stopped == nil, !pushing.isAsked, !Task.isCancelled, let item = rest.first, !isFull(going, Self.weight(item)) {
                    rest.removeFirst()
                    (running, going) = (running + 1, going + Self.weight(item))
                    group.addTask { [self] in
                        var out: Outcome
                        do { out = try await settle(item, pass) } catch { out = Outcome(failed: item.path, failure: error) }
                        (out.wasSettled, out.weight) = (isSettled(item, pass), Self.weight(item))
                        return out
                    }
                }
                guard running > 0, let done = try await group.next() else { break }
                (running, going) = (running - 1, going - done.weight)
                if !done.wasSettled {
                    count.done += 1
                    progress(count.done, count.total)
                }
                switch done.failure {
                case nil:
                    (offline, blocked) = (0, 0)
                    report.pulled.formUnion(done.pulled)
                    report.clashes += done.clashes
                    again.formUnion(done.again)
                    if done.didWork { report.didWork = true }
                    if done.isWaiting { report.isWaiting = true }
                case let error? where error is CancellationError: throw error
                case is Postponed: break
                case let error as Blocked:
                    report.troubles[done.failed] = error.why.message
                    blocked += 1
                    // 连着几次都写不进这台设备，再取也是白取。自己的字还要接着推。
                    if blocked >= 3, !stage.isOut { report.stopped = error.why }
                // 列完目录以后又有人动过，再看一趟就好。
                case is Folder.Changed, Refused.changed?: again.insert(done.failed)
                case let error?:
                    let path = done.failed
                    let trouble = Trouble.of(error, "“\(Paths.name(path))”")
                    report.troubles[path] = trouble.message
                    // 对面让整处都歇一会儿，接着问只会歇得更久。
                    if trouble.code == .busy { report.stopped = trouble }
                    // 一个大文件取太久，不等于网断了。
                    offline += trouble.code == .offline || trouble.code == .slow && stage != .taking ? 1 : 0
                    // 连着几次连不上，继续下去只会更糟。
                    if trouble.code == .badCredentials || trouble.code == .untrusted || offline >= 3 { report.stopped = report.stopped ?? trouble }
                }
            }
        }
        try Task.checkCancellation()
    }

    private typealias Hashed = (path: String, stamp: String, hash: String)

    private func hash(
        _ items: [Folder.Item], known: [String: (stamp: String, hash: String)], isPeek: Bool = false
    ) async throws -> [String: String] {
        let (old, new) = try await folder.run { [now] in Self.hash(items, known, $0, now()) }
        try ledger.setHashes(new, gone: isPeek ? [] : known.keys.filter { old[$0] == nil })
        return old
    }

    /// 本地每个文件的内容。大小、时间和编号都没变的用上次算好的，新算的另外给出来。
    private static func hash(
        _ items: [Folder.Item], _ known: [String: (stamp: String, hash: String)], _ folder: Folder, _ now: Date
    ) -> ([String: String], [Hashed]) {
        var (out, new) = ([String: String](), [Hashed]())
        for item in items where !item.isAway {
            if let ready = known[item.path], ready.stamp == item.stamp {
                out[item.path] = ready.hash
                continue
            }
            // 列完以后又没了的、读不出来的，这一趟先不管。
            guard let data = try? folder.read(item.path) else { continue }
            let hash = Folder.version(data)
            out[item.path] = hash
            // 刚写的这一刻还可能再变一次而看不出来，下趟再记。
            if now.timeIntervalSince(item.modified) > 2 { new.append((item.path, item.stamp, hash)) }
        }
        return (out, new)
    }

    /// 和说好的不一样的有几个，不用问对面。
    static func unsent(_ folder: Folder, _ ledger: Ledger, habits: Habits = Habits()) throws -> Int {
        let reach = Realm(habits, isBlind: folder.isCaseBlind)
        let bases = try ledger.bases()
        let items = try folder.list().items.filter { reach.holds($0.path) }
        let here = Self.hash(items, try ledger.hashes(), folder, .now).0
        let isIgnored = try GitRemote.ignoring(ledger)
        return here.count { path, hash in bases[path].map { $0.hash != hash } ?? !isIgnored(path) }
    }
}

extension Engine {
    /// 两边都说得清的一篇。
    struct Item: Sendable {
        var path: String
        var base: Ledger.Base?
        /// 本地的名字。只有重音字母的拼法，或者文件夹的大小写，可能和 `path` 不同。
        var local: String?
        var hash: String?
        var remote: RemoteFile?
        var isUnclear = false
        var isAway = false
        /// 不归这台设备管的，只拿来认挪没挪过去。
        var isOutside = false
        var stamp = ""
        /// 本地有多少字节，什么时候写的。
        var size = 0
        var written: Date?

        var print: String { isOutside ? "=\(stamp)" : (hash ?? "") }
        var isRemoval: Bool { base != nil && (local == nil || remote == nil) }
    }

    final class LockedMap<Key: Hashable & Sendable, Value: Sendable>: @unchecked Sendable {
        private let lock = NSLock()
        private var map: [Key: Value] = [:]

        var isEmpty: Bool { lock.withLock { map.isEmpty } }
        var values: [Value] { lock.withLock { Array(map.values) } }
        var all: [Key: Value] { lock.withLock { map } }

        func get(_ key: Key) -> Value? { lock.withLock { map[key] } }
        func set(_ value: Value, for key: Key) { lock.withLock { map[key] = value } }
    }

    /// 一趟里大家共用的。
    struct Pass: Sendable {
        var traits: RemoteTraits
        var sent: [String: [Ledger.Sent]]
        /// 上次去删、没等到回音的。
        var leaving: Set<String>
        /// 单独推也太大的，和当时的内容。
        var heavy: [String: String]
        /// 本地每个文件的内容。
        var hashes: [String: String]
        /// 上一趟本地有哪些。
        var before: [String: (stamp: String, hash: String)] = [:]
        /// 归不归这台设备管。跟着改名的，原来那里的还算。
        var holds: @Sendable (String) -> Bool = { _ in true }
        /// 这一夹本地还在。
        var isHere: @Sendable (String) -> Bool = { _ in true }
        /// 不归这里管的，本地的、对面的。只拿来认挪没挪过去。
        var outside: [Item] = []
        var beyond: [Item] = []
        /// 这一趟刚不归这里管的。
        var released: Set<String> = []
        /// 本地改过名的：原来在哪里，现在在哪里。
        var shifts: [(old: String, now: String)] = []
        /// 对面有、说好了先不取的，照对面的位置放。
        let laters = LockedMap<String, Ledger.Later>()
        /// 它们这会儿在对面是哪一版。
        var laterVersions: [String: RemoteVersion] = [:]
        /// 只发的时候没有跟的。
        let left = LockedMap<String, (why: String, print: String)>()
        var held: Set<String> = []
        /// 说好的那些，这一趟怎么看都不改。
        var bases: [String: Ledger.Base] = [:]
        /// 人在应用里删的、挪的，和问过以后说是真的删了的。
        var allowed: Set<String> = []
        /// 推过、没听到回音、还说不准成没成的那几次里有哪几篇。
        var pending: Set<String> = []
        /// 有说好的、这一趟没看清楚的。
        var unsure: Set<String> = []
        /// 换了名字的，旧名字不算丢了。
        var renamed: Set<String> = []

        /// 只取不传：还没到推的时候，或者对面不让写了。本地删的、改名的也都先放着。
        var isHolding = false
        /// 这么多秒之内刚写过的先放着。
        var pause: TimeInterval = 0
        /// 有刚写过的、歇着的在等，删的也跟着等：可能是同一篇挪了地方，不能旧的先没了，新的还没到。
        var isPausing = false
        /// 本地新冒出来、照规矩不推的。
        var strays: [Item] = []
        /// 本地新冒出来、这会儿读不出来的，推没推过都说不清。
        var unread: [Item] = []
        /// 本地没列成的文件夹。
        var unseen: [String] = []
        /// 照规矩不推，也还是要推的：应用里从仓库里挪过去的、人说过要放回去的。
        var moved: Set<String> = []
        /// 挪到了推不上去的地方，对面原来那份先不删：原来在哪里，现在在哪里、为什么。没写原因的，新的那份还没轮到推。
        var kept: [String: (now: String, why: String)] = [:]
        /// 本地哪一个文件正好是对面的这一份内容。
        var twins: [String: String] = [:]
        let tray = Tray()
        let lines = Lines()

        func hides(_ path: String) -> Bool { Folder.Listing(unseen: unseen).hides(path) }
    }

    /// 比过的几篇里各有哪些话，读过一次就留着。
    final class Lines: @unchecked Sendable {
        private let lock = NSLock()
        private var all: [String: Set<String>?] = [:]
        func value(_ key: String) -> Set<String>?? { lock.withLock { all[key] } }
        func keep(_ lines: Set<String>?, _ key: String) { lock.withLock { all[key] = .some(lines) } }
    }

    struct Outcome: Sendable {
        var pulled: [String] = []
        var clashes: [String] = []
        /// 还要再来一趟的。
        var again: [String] = []
        var didWork = false
        /// 有要传的，先放着。
        var isWaiting = false
        var wasSettled = false
        var weight = 0
        var failed = ""
        var failure: (any Error)?
    }

    /// 像是只传了一半的，第一次看见是什么时候。
    final class Suspects: @unchecked Sendable {
        private let lock = NSLock()
        private var seen: [String: Date] = [:]

        func first(_ name: String, _ now: Date) -> Date {
            lock.withLock {
                if let first = seen[name] { return first }
                seen[name] = now
                return now
            }
        }
    }
}
