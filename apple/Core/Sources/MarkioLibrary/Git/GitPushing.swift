import Foundation

/// 写回去：先攒着，再做成一个提交推过去。
/// 算散列、压缩、拼包，几十 MB 要算好几秒：放到自己的一条队上，一个一个来。并发用的线程没有几个，都占着的话，打开一篇也要等。
enum Aside {
    private static let queue = DispatchQueue(label: "press", qos: .utility)

    static func run<T: Sendable>(_ work: @escaping @Sendable () throws -> T) async throws -> T {
        try await withCheckedThrowingContinuation { done in queue.async { done.resume(with: Result(catching: work)) } }
    }
}

extension GitRemote {
    /// 再大的不推：GitHub 拒收 100 MB 的，Gitee 只收 50 MB。
    static let largest = 50 << 20

    /// 篮子里的一样。
    struct Staged: Sendable {
        /// 空的是拿掉。
        var id: String?
        var mode: String
        /// 要传过去多少字节。改名的、抄来的是零，内容对面已经有了。
        var size = 0
    }

    var load: Int { lock.withLock { held } }

    func weight(_ path: String) -> Int { lock.withLock { basket[Exact(full(path))]?.size ?? 0 } }

    func drop() { lock.withLock { (basket, places, goods, held, next) = ([:], [:], nil, 0, nil) } }

    func objection(_ path: String, _ size: Int) -> Trouble? {
        if size > largest { return Trouble(.tooLarge, "超过 \(largest >> 20) MB，Git 仓库放不下") }
        return marks.isLFS(full(path)) ? Trouble(.other, "仓库里写明了这种文件要放进 Git LFS，这里还不会放") : nil
    }

    /// 这一趟改到现在，这个位置上是什么。
    private func at(_ full: String) -> (id: String, mode: String)? {
        if let staged = basket[Exact(full)] { return staged.id.map { ($0, staged.mode) } }
        return sight.find(full).map { ($0.id, $0.mode) }
    }

    /// 新名字上放不放得下。放不下的说清楚，不让它连累整个提交。
    private func checkRoom(_ full: String) throws {
        if let there = at(full) { throw there.mode.hasPrefix("100") ? Refused.changed : GitSight.taken(full) }
        var folder = Paths.folder(full)
        while !folder.isEmpty {
            if let above = at(folder), ![GitEntry.folder, "040000"].contains(above.mode) { throw GitSight.taken(folder) }
            folder = Paths.folder(folder)
        }
    }

    /// 要动的那一份，还得是说好的那一版。
    private func same(_ full: String, _ version: RemoteVersion) throws -> (id: String, mode: String) {
        guard let there = at(full), there.id == version.tag else { throw Refused.changed }
        return there
    }

    func write(_ data: Data, to path: String, over old: RemoteVersion?, _: RemoteTraits) async throws -> RemoteVersion {
        let full = full(path)
        return try await Aside.run { [self] in
            let id = tag(of: data)
            let (mode, spool) = try lock.withLock { () -> (String, Spool?) in
                var mode = GitEntry.plain
                if let old { mode = try same(full, old).mode } else { try checkRoom(full) }
                // 仓库里别处就有一样的，写上编号就行，不用再传一遍。
                if places[id] != nil || sight.hasFile(id) { return (mode, nil) }
                let spool = try goods ?? Spool()
                goods = spool
                return (mode, spool)
            }
            var staged = Staged(id: id, mode: mode)
            if let spool {
                // 往里写的只有这一条队，一次一个，不用拿着锁压。
                let start = spool.count
                try GitPacking.entry(.blob, data) { try spool.add($0) }
                staged.size = data.count
                lock.withLock { (places[id], held) = (start..<spool.count, held + data.count) }
            }
            lock.withLock { basket[Exact(full)] = staged }
            return RemoteVersion(tag: id, size: data.count, isSettled: true)
        }
    }

    func remove(_ path: String, _ version: RemoteVersion, _: RemoteTraits) async throws {
        try lock.withLock { basket[Exact(full(path))] = Staged(id: nil, mode: try same(full(path), version).mode) }
    }

    @discardableResult
    func move(_ from: String, to: String, _ version: RemoteVersion, _: RemoteTraits) async throws -> RemoteVersion {
        try lock.withLock {
            let there = try same(full(from), version)
            try checkRoom(full(to))
            basket[Exact(full(from))] = Staged(id: nil, mode: there.mode)
            basket[Exact(full(to))] = Staged(id: there.id, mode: there.mode)
            return version
        }
    }

    func submit(_ sending: (_ id: String) throws -> Void) async throws -> GitVerdict {
        let (basket, places, goods) = lock.withLock { (basket, places, goods) }
        let (root, made) = try sight.with(basket.mapValues { GitSight.Change(id: $0.id, mode: $0.mode) })
        // 改来改去又回到原样的，没有什么可推。
        if root == sight.root {
            next = sight
            return GitVerdict(isTaken: true)
        }
        guard let home else { throw Trouble(.badServer, "还没有连上") }
        var (put, new, gone) = ([String](), [String](), [String]())
        for (path, staged) in basket {
            if staged.id == nil { gone.append(path.text) } else if sight.find(path.text) != nil { put.append(path.text) } else { new.append(path.text) }
        }
        let about = whole, date = now()
        let commit = GitCommit(
            tree: root, parent: sight.commit, name: about.author, mail: about.mail, date: date, gap: TimeZone.current.secondsFromGMT(for: date),
            message: GitMessage.of(put: put, new: new, gone: gone)).bytes
        let id = sight.format.id(.commit, commit)
        next = try GitSight(sight.format, commit: id, root: root, trees: sight.trees.merging(made) { $1 }).trimmed()
        guard next != nil else { throw Trouble(.badServer, "手上的目录不全，下次再来") }

        // 先看看分支还在不在原处，省得白传一趟。
        let (refs, offered) = try GitWire.readPushing(try await greet(Self.send, home.address).body)
        guard refs[Exact(branch)] == sight.commit else { return GitVerdict(isTaken: false, isMoved: true) }
        let body = try await Aside.run { [sight, branch] in
            let body = try Spool()
            try body.add(GitWire.askPush(sight.format, branch, sight.commit, id, offered))
            let sent = Set(basket.values.compactMap(\.id)).compactMap { places[$0] }
            var pack = try GitPacking(1 + made.count + sent.count, sight.format, into: body)
            try pack.add(.commit, commit)
            for tree in made.values { try pack.add(.tree, tree) }
            if let goods {
                try goods.settle()
                for range in sent { try pack.add(range, of: goods) }
            }
            try pack.finish()
            return try body.mapped()
        }
        try sending(id)
        var verdict = try await push(body, home)
        if verdict.isTaken == nil {
            // 没等到回音，去看看分支头是不是我们的提交。看也看不到的，说不清，也不用接着试了。
            do { if try await tip() == id { return GitVerdict(isTaken: true) } } catch let trouble as Trouble { (verdict.why, verdict.isDeaf) = (trouble, true) }
            return verdict
        }
        // 说没收的也看一眼：网络层自己重发过一遍的话，第二遍会因为第一遍已经写成了被拒。
        if verdict.isTaken == false, (try? await tip()) == id { return GitVerdict(isTaken: true) }
        return verdict
    }

    /// 推过去。说不清成没成的，回应是空的那一种。
    private func push(_ body: Data, _ home: Home) async throws -> GitVerdict {
        guard let url = URL(string: "\(home.address)/\(Self.send)") else { throw Trouble(.badServer, "仓库的地址看不懂") }
        let reply: HTTPReply
        // 推送没有第 2 版，说了反而可能不认。
        let headers = ["Content-Type": "application/x-\(Self.send)-request", "Accept": "application/x-\(Self.send)-result"]
        do { reply = try await speak(HTTPRequest(method: "POST", url: url, headers: headers, body: body)) } catch let trouble as Trouble where trouble.isAway {
            return GitVerdict(why: trouble)
        }
        if reply.isDone { return GitWire.readPushed(reply.body, branch) }
        let trouble = Self.failure(reply, "推送")
        // 对面明说不收，肯定没写进去。
        if 300..<500 ~= reply.status, reply.status != 408 { throw Refused.no(trouble) }
        return GitVerdict(why: trouble)
    }

    func accept() throws {
        guard let next else { return }
        try remember(next)
        sight = next
        drop()
    }
}
