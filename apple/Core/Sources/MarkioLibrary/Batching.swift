import Foundation

/// 攒着的来源：一趟里要写的先放进篮子，都过完了合成一次推过去。
extension Engine {
    /// 篮子里一样东西在账本上要做的。
    struct Staged: Sendable {
        var what: Ledger.Pushed
        /// 推之前记下打算写什么。
        var intend: @Sendable () throws -> Void
        /// 收了，说好的换成这一版。
        var agree: @Sendable () throws -> Void
        /// 没收，打算写的撤回。
        var undo: @Sendable () throws -> Void

        var path: String { what.path }
    }

    /// 攒着还没推的，一趟里几个人一起往里放。
    final class Tray: @unchecked Sendable {
        private let lock = NSLock()
        private var basket: [Staged] = []

        var count: Int { lock.withLock { basket.count } }
        func add(_ one: Staged) { lock.withLock { basket.append(one) } }
        func empty() -> [Staged] { lock.withLock { defer { basket = [] }; return basket } }
    }

    /// 推送这件事一直要记着的。同一处一次只有一趟，不会几个人一起改；资料库那边也要看、要说的几样才上锁。
    final class Pushing: @unchecked Sendable {
        /// 这么大以内的不算大：断了不用少传，也不用歇。
        static let small = 64 << 10
        /// 一次最多攒这么多字节。
        let limit: Int
        /// 上次推成是什么时候。
        var last: Date?
        /// 有的服务器收不了这么大的，有的网传不完这么大的：不成就减下去，推成了再慢慢加回来。
        private(set) var most: Int
        /// 退回来过的里面最小的有多大。
        private(set) var tooMuch = Int.max
        /// 传到一半断过，还没缓过来：字先走，附件从小的开始。
        private(set) var isShaky = false
        /// 在哪个提交上被拒了几次。同一处连着被拒，就不是碰巧撞上了。
        var refused = (at: "", times: 0)
        /// 在哪个提交上推了没有回音。看过还是老样子的，再推一次；又没有，就下次再说，别把几十 MB 传来传去。
        var unheard: String?
        private var isRecalled = false

        private let lock = NSLock()
        /// 大的什么时候再传，再断一次歇多久。
        private var rest = (until: Date.distantPast, pause: TimeInterval(60))
        /// 正在取对面的。`owes` 是自己的还有没推的。
        private var taking: (isOn: Bool, owes: Bool) = (false, false)
        /// 有刚写的等着推，这一趟别再往下取了。
        private var isWanted = false

        init(_ limit: Int) { (self.limit, most) = (limit, limit) }

        // MARK: 一次传多少

        /// 推成了这么大的一篮。
        func went(_ load: Int) {
            if load > Self.small { rested() }
            let top = min(limit, tooMuch == .max ? limit : max(1, tooMuch / 2))
            if isShaky {
                // 装得差不多满还推成了，才加一点。
                if load * 2 >= most { most = max(most, min(top, most + most / 4)) }
                if most >= top { isShaky = false }
            } else if load > 0 { most = min(max(min(top, max(most, load) * 2), min(load, limit)), limit) }
        }

        /// 这么大的一篮没传过去。
        func broke(_ load: Int) { if load > Self.small { (isShaky, most) = (true, max(Self.small, min(most, load) / 2)) } }

        /// 对面嫌这么大的一篮太大，以后一次最多 `fits`。
        func tooHeavy(_ load: Int, fits: Int? = nil) {
            tooMuch = min(tooMuch, load)
            if let fits { most = max(1, fits) }
        }

        private static let trying = "trying", fits = "fits"
        private var memo: String? { most == limit && tooMuch == .max && !isShaky ? nil : "\(most) \(tooMuch) \(isShaky ? 1 : 0)" }
        private var saved: String?

        /// 上次试出来的，重新打开也记得。传着大的应用就没了的，也算没传过去：每次只开一小会儿的手机上，不然后面写的永远到不了。
        func recall(_ ledger: Ledger) throws {
            if isRecalled { return }
            isRecalled = true
            saved = try ledger.fact(Self.fits)
            let parts = saved?.split(separator: " ").compactMap { Int($0) } ?? []
            if parts.count == 3 { (most, tooMuch, isShaky) = (min(max(1, parts[0]), limit), max(1, parts[1]), parts[2] == 1) }
            if let load = try ledger.fact(Self.trying).flatMap({ Int($0) }) {
                broke(load)
                try note(ledger)
            }
        }

        /// 要传这么大的一篮了。
        func start(_ load: Int, _ ledger: Ledger) throws { if load > Self.small { try ledger.setFact(Self.trying, String(load)) } }

        /// 有了结果，成没成都记下。
        func note(_ ledger: Ledger) throws {
            if try ledger.fact(Self.trying) != nil { try ledger.setFact(Self.trying, nil) }
            if memo != saved {
                try ledger.setFact(Self.fits, memo)
                saved = memo
            }
        }

        static func forget(_ ledger: Ledger) throws { for name in [trying, fits] where try ledger.fact(name) != nil { try ledger.setFact(name, nil) } }

        // MARK: 歇一会儿

        /// 大的又没传过去，歇久一点再传。字照样走。
        func tire(_ load: Int, _ now: Date) {
            if load > Self.small { lock.withLock { rest = (now.addingTimeInterval(rest.pause), min(rest.pause * 2, 3_600)) } }
        }

        func rested() { lock.withLock { rest = (.distantPast, 60) } }

        /// 钟往回拨过的，也最多歇这么久。
        func isResting(_ now: Date) -> Bool {
            let left = lock.withLock { rest.until }.timeIntervalSince(now)
            return left > 0 && left <= 3_600
        }

        // MARK: 让一让

        /// 新的一趟、做完了一趟，前面说过的都不算了。
        func begin() { lock.withLock { (taking, isWanted) = ((false, false), false) } }
        func take(owes: Bool) { lock.withLock { taking = (true, owes) } }
        var isTaking: Bool { lock.withLock { taking.isOn } }
        /// 自己的都推过了，手上只剩对面的。
        var isClear: Bool { lock.withLock { taking.isOn && !taking.owes } }
        func want() { lock.withLock { isWanted = true } }
        var isAsked: Bool { lock.withLock { isWanted && taking.isOn } }
    }

    /// 取不下来的、取来写不进这台设备的附件：同一份内容隔一阵再取，一次比一次久。盘满着的时候，不能一分钟把几十 MB 取一遍。
    final class Later: @unchecked Sendable {
        private let lock = NSLock()
        private var all: [String: (tag: String?, until: Date, pause: TimeInterval, why: Trouble)] = [:]

        /// 还没到时候的，说出上次是为什么。
        func why(_ file: RemoteFile, _ now: Date) -> Trouble? {
            lock.withLock {
                guard let one = all[file.path], one.tag == file.version.tag else { return nil }
                let left = one.until.timeIntervalSince(now)
                // 这一次没有去连，不能又算一次连不上。
                return left > 0 && left <= one.pause ? Trouble(.other, one.why.message) : nil
            }
        }

        func failed(_ file: RemoteFile, _ why: Trouble, _ now: Date, most: TimeInterval) {
            lock.withLock {
                let old = all[file.path], pause = old?.tag == file.version.tag ? min((old?.pause ?? 0) * 2, most) : 60
                all[file.path] = (file.version.tag, now.addingTimeInterval(pause), pause, why)
            }
        }

        func clear() { lock.withLock { all = [:] } }
    }

    /// 取来了，写不进这台设备。
    struct Blocked: Error { var why: Trouble }

    /// 对面不让写的那句话记在账本里，重新连上、人点了再试才去掉。
    static let refusal = "refused"
    private static let tooHeavy = "文件太大，服务器不收"

    /// 再试一次能不能写。
    static func forgive(_ ledger: Ledger) throws {
        try ledger.setFact(refusal, nil)
        try ledger.setFact(overfull, nil)
        try Pushing.forget(ledger)
        try ledger.lighten()
    }

    /// 仓库大得这台设备放不下，那句话也记着：重新打开、系统叫醒都不再拉一遍，等人来点。
    static let overfull = "overfull"

    /// 离下一次能推还要多久。钟往回拨过的，也最多等说好的这么久。
    private var wait: TimeInterval { pushing.last.map { min(gap, max(0, $0.timeIntervalSince(now()) + gap)) } ?? 0 }

    /// 撤回这一次打算写的。上一次没有回音的也写过这一份，就留着：这一次没收，不等于那一次没写成。
    func withdrawing(_ sent: Ledger.Sent, _ pass: Pass) -> @Sendable () throws -> Void {
        let isOld = pass.sent[sent.path]?.contains { !$0.isHeard && $0.mine == sent.mine && $0.before == sent.before } == true
        return { [ledger] in if !isOld { try ledger.withdraw(sent) } }
    }

    /// 记一笔。攒着推的不用一篇等一次落盘：每一份内容都有编号，断电少了几笔也只是重看一遍。应用被杀掉的一笔都不少，
    /// 所以要取来一篇就记一篇，不能攒在手上：记晚了，人接着改过的就没有原来的可比，一句会写成两句。
    func mark(isLoose: Bool = false, _ work: () throws -> Void) throws {
        if batch == nil, !isLoose, !remote.isExact { try work() } else { try ledger.lightly(work) }
    }

    // MARK: 取

    /// 对面那一版的内容。本地、账本里正好有一样的，就不用去取。
    func fetch(_ item: Item, _ file: RemoteFile, _ pass: Pass) async throws -> (Data, RemoteVersion) {
        if let same = await ready(item, file, pass) {
            let isVerified = if batch != nil || item.base == nil {
                true
            } else {
                (try await remote.look(file.path))?.same(as: file.version) == true
            }
            if isVerified {
                var version = file.version
                version.size = same.count
                return (same, version)
            }
        }
        if !mayFetch(file.path, size: file.version.size) { throw Postponed() }
        guard batch != nil, !Paths.isDoc(file.path) else { return try await remote.read(file.path, listed: file.version) }
        if let why = later.why(file, now()) { throw why }
        do { return try await remote.read(file.path, listed: file.version) } catch let trouble as Trouble {
            // 大的老是断在半路，也不能一分钟从头取一遍。
            later.failed(file, trouble, now(), most: 900)
            throw trouble
        }
    }

    func ready(_ item: Item, _ file: RemoteFile, _ pass: Pass) async -> Data? {
        if let batch, let tag = file.version.tag {
            // 本地没动过的就是说好的那一版，对面既然不是它，不用再算。
            var places = [String]()
            if let local = item.local, item.hash != nil, item.hash != item.base?.hash { places.append(local) }
            if let twin = pass.twins[tag] { places.append(twin) }
            for one in pass.sent[item.path] ?? [] { if let mine = (try? ledger.text(one.mine)) ?? nil, batch.tag(of: mine) == tag { return mine } }
            for place in places { if let data = try? await folder.run({ try $0.read(place) }), batch.tag(of: data) == tag { return data } }
            return nil
        }
        guard let wanted = file.version.hash else { return nil }
        let size = file.version.size
        func matches(_ data: Data) -> Bool { (size < 0 || data.count == size) && remote.hash(of: data) == wanted }
        if let local = item.local, item.hash != nil, item.hash != item.base?.hash,
           let data = try? await folder.run({ try $0.read(local) }), matches(data) {
            return data
        }
        for one in pass.sent[item.path] ?? [] {
            if let mine = (try? ledger.text(one.mine)) ?? nil, matches(mine) { return mine }
        }
        if let twin = pass.twins[wanted],
           let data = try? await folder.run({ try $0.read(twin) }), matches(data) {
            return data
        }
        return nil
    }

    /// 接下来要从对面取的，照要取的先后。
    func wanted(_ items: [Item], _ pass: Pass) async -> [RemoteFile] {
        guard isTaking else { return [] }
        var out = [RemoteFile]()
        for item in items {
            guard let file = item.remote, item.base?.isAt(file) != true, !pass.held.contains(item.path),
                  !isLater(item, pass), mayFetch(file.path, size: file.version.size),
                  later.why(file, now()) == nil, file.version.tag.map({ pass.twins[$0] == nil }) ?? true
            else { continue }
            if item.local == nil, (try? await checkRoom(file.path)) == nil { continue }
            if await ready(item, file, pass) == nil { out.append(file) }
        }
        return out
    }

    static let twin = Trouble(.exists, "和另一个文件只差大小写，这台设备上放不下")

    /// 这台设备上放不放得下这个名字。放不下的别每一趟都白取一遍。
    func checkRoom(_ path: String) async throws {
        guard folder.isCaseBlind else { return }
        if try await folder.run({ $0.item(path) != nil && !$0.has(path) }) { throw Self.twin }
    }

    /// 对面和本地都是说好的那一版的，内容就在手边：对面抄了一份、挪了一夹，不用再取。
    func findTwins(_ items: [Item], _ pass: inout Pass) async {
        if batch != nil {
            for item in items { if let base = item.base, let tag = base.version.tag, let local = item.local, item.hash == base.hash, pass.twins[tag] == nil { pass.twins[tag] = local } }
            return
        }
        let sizes = Set(items.compactMap { $0.base == nil && $0.local == nil && $0.remote?.version.hash != nil ? $0.remote?.version.size : nil })
        if sizes.isEmpty { return }
        for item in items {
            guard let base = item.base, let local = item.local, item.hash == base.hash, sizes.contains(item.size) else { continue }
            let hash: String? = if let file = item.remote, base.isAt(file) {
                file.version.hash
            } else if let data = try? await folder.run({ try $0.read(local) }) {
                remote.hash(of: data)
            } else {
                nil
            }
            if let hash, pass.twins[hash] == nil { pass.twins[hash] = local }
        }
    }

    // MARK: 推

    static func weight(_ item: Item) -> Int { item.local == nil || item.hash == item.base?.hash ? 0 : item.size }

    /// 再放一个就超了的，先不放：太大的单独推，不连累别的。`going` 是正在往篮子里放的。
    func isFull(_ going: Int, _ more: Int) -> Bool {
        guard let batch else { return false }
        let load = batch.load + going
        return load >= pushing.most || load > 0 && load + more > pushing.most
    }

    /// 篮子里的推过去。返回要不要接着做这一趟剩下的。
    func submit(_ pass: Pass, _ report: inout Report, _ again: inout Set<String>) async throws -> Bool {
        guard let batch else { return true }
        let all = pass.tray.empty()
        if all.isEmpty { return true }
        if wait > 0 { try await rest(wait) }
        let load = batch.load
        // 头一次推的是哪个提交。以前推过、没有回音的同一个，不能跟着这一次撤回。
        var fresh: String?, isSent = false
        func undo() throws {
            try ledger.together {
                for one in all { try one.undo() }
                if let fresh { try ledger.unpush(fresh) }
                try pushing.note(ledger)
            }
        }
        let verdict: GitVerdict
        do {
            verdict = try await batch.submit { id in
                try ledger.together {
                    try pushing.start(load, ledger)
                    for one in all { try one.intend() }
                    if try ledger.push(.init(id: id, since: batch.head, at: now(), files: all.map(\.what))) { fresh = id }
                }
                // 前面欠着的也都要落了盘，才能往对面写。
                try ledger.settle()
                isSent = true
            }
        } catch let refused as Refused {
            try undo()
            let goods = all.filter { $0.what.version != nil }.map { ($0, batch.weight($0.what.there)) }.filter { $0.1 > 0 }
            batch.drop()
            let trouble = refused.trouble
            if trouble.code == .tooLarge, !goods.isEmpty { return try lighter(all, goods, load, &report, &again) }
            if trouble.code == .exists {
                for one in all { report.troubles[one.path] = trouble.message }
                return true
            }
            // 整个请求都不收的（没有权限、让歇一会儿），后面的再传也是白传。没有权限写的，对面的还取得来。
            report.stopped = trouble.code == .tooLarge ? Trouble(.badServer, trouble.message) : trouble
            report.isOnlyOut = !trouble.isAway
            return false
        } catch let trouble as Trouble {
            // 还没送出去就断了的，什么都没有记过。送出去了的（正好令牌不认了），打算写的留着，下次看到对面的样子就知道了。
            batch.drop()
            if isSent { try pushing.note(ledger) }
            report.stopped = trouble
            return false
        }
        if verdict.isTaken == true {
            // 要么一起记下，要么都没记。
            if isSent {
                (pushing.last, pushing.refused, pushing.unheard) = (now(), ("", 0), nil)
                pushing.went(load)
            }
            try ledger.together {
                try batch.accept()
                for one in all { try one.agree() }
                // 改来改去又回到原样的，没有什么可推，也就没有送出去。
                if !isSent { return }
                // 分支动过了，以前没有回音的那几次再也接不上来。
                try ledger.unpush()
                try pushing.note(ledger)
            }
            return true
        }
        batch.drop()
        again.formUnion(all.map(\.path))
        let at = batch.head ?? ""
        guard verdict.isTaken == false else {
            pushing.broke(load)
            try pushing.note(ledger)
            if pushing.unheard == at || verdict.isDeaf {
                pushing.tire(load, now())
                report.stopped = verdict.why ?? Trouble(.badServer, "推过去以后服务器的回应不完整")
                report.isOnlyOut = !verdict.isDeaf
            }
            pushing.unheard = report.stopped == nil ? at : nil
            return false
        }
        try undo()
        if verdict.isMoved { return false }
        pushing.refused = (at, pushing.refused.at == at ? pushing.refused.times + 1 : 1)
        guard pushing.refused.times >= (verdict.isRace ? 5 : 2) else {
            // 可能是正好和别人撞上，那一边还没写完，等一下再看。
            try await rest(Double(pushing.refused.times))
            return false
        }
        pushing.refused = ("", 0)
        if verdict.isPolicy {
            report.refused = verdict.words
            try ledger.setFact(Self.refusal, verdict.words)
        } else {
            // 服务器自己出了岔子，好了还要接着推，不能等人来点。
            report.stopped = Trouble(.badServer, "服务器没收下：\(verdict.words)")
            report.isOnlyOut = true
        }
        return false
    }

    /// 前面挡着的代理收不了这么大的，分小一点再推。一个文件自己就太大的记下来，内容变了、人点了再试才再传，别的照推。
    private func lighter(_ all: [Staged], _ goods: [(one: Staged, size: Int)], _ load: Int, _ report: inout Report, _ again: inout Set<String>) throws -> Bool {
        if goods.count == 1 {
            let only = goods[0].one
            pushing.tooHeavy(load)
            try pushing.note(ledger)
            try ledger.setHeavy(only.path, only.what.hash)
            report.troubles[only.path] = Self.tooHeavy
            again.formUnion(all.map(\.path).filter { $0 != only.path })
            return all.count == 1
        }
        pushing.tooHeavy(load, fits: goods.count == 2 ? goods.map(\.size).min() ?? 1 : min(pushing.most, load) / 4)
        try pushing.note(ledger)
        again.formUnion(all.map(\.path))
        return false
    }

    /// 单独推也太大的，内容没变就不再传。
    func checkHeavy(_ path: String, _ hash: String, _ pass: Pass) throws {
        if pass.heavy[path] == hash { throw Trouble(.tooLarge, Self.tooHeavy) }
    }
}
