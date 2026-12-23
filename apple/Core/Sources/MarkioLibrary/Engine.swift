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
        /// 少了一大批，等人确认的。
        var held: [String] = []
        /// 登录失效、断网这些，剩下的都没做。
        var stopped: Trouble?
        /// 这一趟动过东西。
        var didWork = false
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
    let writes: Bool
    let now: @Sendable () -> Date
    /// 覆盖、删除之前留一份底。
    let keep: @Sendable (_ path: String, _ old: Data) -> Void
    let progress: Progress
    let suspects = Suspects()
    /// 同时处理几篇。
    let width: Int

    init(
        folder: Folder, remote: any Remote, ledger: Ledger, device: String, writes: Bool = true, width: Int = 4,
        now: @escaping @Sendable () -> Date = { .now },
        keep: @escaping @Sendable (String, Data) -> Void = { _, _ in }, progress: @escaping Progress = { _, _ in }
    ) {
        (self.folder, self.remote, self.ledger, self.device) = (folder, remote, ledger, device)
        (self.writes, self.width, self.now, self.keep, self.progress) = (writes, width, now, keep, progress)
    }

    /// 同步到没有事可做。连目录都列不出来才报错，单个文件的失败记在结果里。
    func run() async throws -> Report {
        try ledger.belong(to: remote.identity)
        let traits = try await connect()
        var report = Report()
        for round in 1...6 {
            report.troubles = [:]
            let again = try await pass(traits, &report)
            if again.isEmpty || report.stopped != nil { break }
            if round == 6 {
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
    func putBack(_ paths: [String]) throws { try paths.forEach(ledger.forget) }

    private func connect() async throws -> RemoteTraits {
        if let traits = try ledger.traits() {
            remote.recall(traits)
            return traits
        }
        let traits = try await remote.probe(writing: writes)
        // 只读时没试过写，以后能写了要重新试。
        if writes { try ledger.setTraits(traits) }
        return traits
    }

    // MARK: 一趟

    private func pass(_ traits: RemoteTraits, _ report: inout Report) async throws -> Set<String> {
        let local = try await folder.run { try $0.list() }
        let there = try await remote.list()
        let hashes = try await hash(local)
        var pass = Pass(traits: traits, sent: try ledger.sent(), leaving: try ledger.leaving(), hashes: hashes)
        var items = pair(try ledger.bases(), local, there, &pass, &report)
        var again = try await followRenames(&items, &pass)
        report.held = try holdBack(items, pass)
        pass.held = Set(report.held)
        if !again.isEmpty { report.didWork = true }

        let stages = Dictionary(grouping: items) { stage($0) }
        var count = Count(total: items.count { !isSettled($0, pass) })
        for stage in Stage.allCases where report.stopped == nil {
            try await work((stages[stage] ?? []).sorted { Self.isNewer($0, $1) }, stage, pass, &count, &report, &again)
        }
        return again
    }

    /// 附件先传出去，再传引用它们的文档，别处看到时图已经在了。取进来的反过来，先看得到字，图和大文件慢慢来。最后才删。
    private enum Stage: CaseIterable { case sending, docs, taking, removing }

    private func stage(_ item: Item) -> Stage {
        if item.isRemoval { return .removing }
        if Paths.isDoc(item.path) { return .docs }
        return item.remote != nil && (item.local == nil || item.hash == item.base?.hash) ? .taking : .sending
    }

    /// 自己写的先传，对面的从最近改过的取起。
    private static func isNewer(_ a: Item, _ b: Item) -> Bool {
        let date = { (item: Item) in item.remote.map { $0.version.modified?.timeIntervalSinceReferenceDate ?? 0 } ?? .infinity }
        return date(a) == date(b) ? a.path < b.path : date(a) > date(b)
    }

    /// 两边都还是说好的样子，什么都不用做。
    private func isSettled(_ item: Item, _ pass: Pass) -> Bool {
        guard let base = item.base, item.local != nil, let remote = item.remote else { return false }
        return item.hash == base.hash && base.version.same(as: remote.version) && base.version.isSettled && base.there == remote.path && pass.sent[item.path] == nil
    }

    private struct Count { var done = 0, total: Int }

    private func work(
        _ items: [Item], _ stage: Stage, _ pass: Pass, _ count: inout Count, _ report: inout Report, _ again: inout Set<String>
    ) async throws {
        var offline = 0
        try await withThrowingTaskGroup(of: Outcome.self) { group in
            var rest = items[...], running = 0
            while true {
                while running < width, report.stopped == nil, !Task.isCancelled, let item = rest.popFirst() {
                    running += 1
                    group.addTask { [self] in
                        var out: Outcome
                        do { out = try await settle(item, pass) } catch { out = Outcome(failed: item.path, failure: error) }
                        out.wasSettled = isSettled(item, pass)
                        return out
                    }
                }
                guard running > 0, let done = try await group.next() else { break }
                running -= 1
                if !done.wasSettled {
                    count.done += 1
                    progress(count.done, count.total)
                }
                switch done.failure {
                case nil:
                    offline = 0
                    report.pulled.formUnion(done.pulled)
                    report.clashes += done.clashes
                    again.formUnion(done.again)
                    if done.didWork { report.didWork = true }
                case let error? where error is CancellationError: throw error
                // 列完目录以后又有人动过，再看一趟就好。
                case is Folder.Changed, Refused.changed?: again.insert(done.failed)
                case let error?:
                    let path = done.failed
                    let trouble = (error as? Refused)?.trouble ?? Trouble.of(error, "“\(Paths.name(path))”")
                    report.troubles[path] = trouble.message
                    // 一个大文件取太久，不等于网断了。
                    offline += trouble.code == .offline || trouble.code == .slow && stage != .taking ? 1 : 0
                    // 连着几次连不上，继续下去只会更糟。
                    if trouble.code == .badCredentials || offline >= 3 { report.stopped = trouble }
                }
            }
        }
        try Task.checkCancellation()
    }

    private typealias Hashed = (path: String, stamp: String, hash: String)

    private func hash(_ local: Folder.Listing) async throws -> [String: String] {
        let known = try ledger.hashes()
        let (old, new) = try await folder.run { [now] in Self.hash(local, known, $0, now()) }
        try ledger.setHashes(new, gone: known.keys.filter { old[$0] == nil })
        return old
    }

    /// 本地每个文件的内容。大小、时间和编号都没变的用上次算好的，新算的另外给出来。
    private static func hash(
        _ local: Folder.Listing, _ known: [String: (stamp: String, hash: String)], _ folder: Folder, _ now: Date
    ) -> ([String: String], [Hashed]) {
        var (out, new) = ([String: String](), [Hashed]())
        for item in local.items where !item.isAway {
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
    static func unsent(_ folder: Folder, _ ledger: Ledger) throws -> Int {
        let bases = try ledger.bases(), here = try hash(folder.list(), ledger.hashes(), folder, .now).0
        return here.count { bases[$0.key]?.hash != $0.value }
    }

    /// 把说好的、本地、对面三份名单里同一篇放到一起。有一边没看清楚的不管。
    private func pair(
        _ bases: [String: Ledger.Base], _ local: Folder.Listing, _ there: RemoteListing, _ pass: inout Pass, _ report: inout Report
    ) -> [Item] {
        var items = [String: Item]()
        for (path, base) in bases { items[path] = Item(path: path, base: base) }
        let aliases = aliases(local, Set(bases.keys).union(there.files.map(\.path)))
        for item in local.items.sorted(by: { $0.path.utf8.lexicographicallyPrecedes($1.path.utf8) }) {
            let path = aliases[item.path] ?? item.path
            if items[path]?.local != nil {
                report.troubles[path] = "这台设备上有两个名字看起来一样的文件，只同步了一个"
                continue
            }
            items[path, default: Item(path: path)].local = item.path
            items[path]?.hash = pass.hashes[item.path]
            // 没下载的、读不出来的，内容不知道，先不动它。
            if pass.hashes[item.path] == nil { items[path]?.isUnclear = true }
        }
        let known = Set(bases.values.map { Array($0.there.utf8) })
        // 两个名字只差拼法时，以前同步过的那个优先。
        for file in there.files.sorted(by: { known.contains(Array($0.path.utf8)) && !known.contains(Array($1.path.utf8)) }) {
            if items[file.path]?.remote != nil {
                report.troubles[file.path] = "对面有两个名字看起来一样的文件，只同步了一个"
                continue
            }
            items[file.path, default: Item(path: file.path)].remote = file
        }
        for path in items.keys {
            guard var item = items[path] else { continue }
            if item.local == nil, local.hides(path) { item.isUnclear = true }
            if item.remote == nil, let why = there.why(path) {
                item.isUnclear = true
                if item.local != nil, item.hash != item.base?.hash { report.troubles[path] = why }
            }
            // 是我删掉的，不是别人：本地又有了就是新的，不能跟着再删一遍、改一遍。
            if pass.leaving.contains(path), item.local != nil || item.remote == nil { item.base = nil }
            items[path] = item
        }
        for (path, _) in pass.sent where items[path] == nil {
            // 两边都没有，也没说好过：那一次没写成，或者写完又删了。
            if there.why(path) == nil, !local.hides(path) { try? ledger.forget(path) }
        }
        return items.values.filter { !$0.isUnclear }.sorted { $0.path < $1.path }
    }

    /// 磁盘不分大小写时，对面的 `笔记/Tea/a.md` 和 `笔记/tea/b.md` 会落进同一个文件夹，列出来的和对面写的就差着大小写。
    /// 按对面的认，不然两台电脑会轮流把对方的文件夹改名，没完没了。文件自己的名字改了大小写，还算改名。
    private func aliases(_ local: Folder.Listing, _ known: Set<String>) -> [String: String] {
        guard folder.isCaseBlind else { return [:] }
        let key = { (path: String) in Paths.join(Paths.folder(path).uppercased(), Paths.name(path)) }
        let here = Set(local.items.map(\.path))
        let lost = Dictionary(known.subtracting(here).filter { $0.contains("/") }.map { (key($0), $0) }) { min($0, $1) }
        return Dictionary(uniqueKeysWithValues: here.subtracting(known).filter { $0.contains("/") }.compactMap { path in lost[key(path)].map { (path, $0) } })
    }

    /// 一下子少了一大批，或者全没了：先不删，等人确认。
    private func holdBack(_ items: [Item], _ pass: Pass) throws -> [String] {
        let allowed = try ledger.allowed()
        let known = items.filter { $0.base != nil && ($0.local != nil || $0.remote != nil) }
        var out = [String]()
        for missing in [known.filter { $0.local != nil && $0.remote == nil }, writes ? known.filter { $0.local == nil && $0.remote != nil } : []] {
            let paths = missing.map(\.path).filter { !allowed.contains($0) && !pass.renamed.contains($0) }
            if !paths.isEmpty, paths.count == known.count || paths.count >= 5 && paths.count * 10 > known.count { out += paths }
        }
        return out.sorted()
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

        var isRemoval: Bool { base != nil && (local == nil || remote == nil) }
    }

    /// 一趟里大家共用的。
    struct Pass: Sendable {
        var traits: RemoteTraits
        var sent: [String: [Ledger.Sent]]
        /// 上次去删、没等到回音的。
        var leaving: Set<String>
        /// 本地每个文件的内容。
        var hashes: [String: String]
        var held: Set<String> = []
        /// 换了名字的，旧名字不算丢了。
        var renamed: Set<String> = []
    }

    struct Outcome: Sendable {
        var pulled: [String] = []
        var clashes: [String] = []
        /// 还要再来一趟的。
        var again: [String] = []
        var didWork = false
        var wasSettled = false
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
