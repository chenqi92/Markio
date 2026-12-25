import Foundation

/// 取文件：要取的先说好，几个、几百个合在一次请求里。取来的留在磁盘上，用到哪一个读哪一个。
final class GitHaul: @unchecked Sendable {
    /// 合在一起要的几个。头一个来取的去要，别的等它。这两样都在锁里动。
    private final class Batch: @unchecked Sendable {
        let ids: [String]
        let helping: Helping
        var work: Task<Void, any Error>?
        init(_ ids: [String], _ helping: Helping) { (self.ids, self.helping) = (ids, helping) }
    }

    /// 一次要几个合适。目录里没写大小，先照平常的估，以后照真取来的算。
    ///
    /// 断过的就少要一点：一批里断一个就全白取了，慢的网上永远取不完。
    private final class Helping: @unchecked Sendable {
        /// 一次最多要几个，最多要多少字节。
        private static let mostFiles = 200, mostBytes = 16 << 20
        private var each: Int, most: Int
        private var isShaky = false

        init(each: Int, most: Int) { (self.each, self.most) = (each, most) }

        var count: Int { min(max(most / each, 1), Self.mostFiles) }

        func went(_ count: Int, _ size: Int) {
            each = max(1, size / count)
            most = min(Self.mostBytes, isShaky ? most + most / 8 : most * 2)
        }

        func broke(_ count: Int) { (isShaky, most) = (true, max(1, count / 2) * each) }
    }

    private let lock = NSLock()
    /// 文字和别的分开要：字先到，图慢慢来，图断了也不连累字。
    private let docs = Helping(each: 16 << 10, most: 16 << 20), others = Helping(each: 1 << 20, most: 4 << 20)
    /// 接下来要取的，一样的内容只算一次，和它们排在第几个。
    private var wanted: [(id: String, helping: Helping)] = []
    private var places: [String: Int] = [:]
    private var batches: [String: Batch] = [:]
    /// 同样的内容可能有几个文件都要，都拿走了才扔。
    private var uses: [String: Int] = [:]
    /// 已经取来、还没人拿走的，各在哪一包里。
    private var spare: [String: GitPack] = [:]
    /// 单独要也要不到的。
    private var failed: [String: Trouble] = [:]

    func clear() { lock.withLock { (wanted, places, batches, uses, spare, failed) = ([], [:], [:], [:], [:], [:]) } }

    /// 跟着目录一起来的文件。
    func keep(_ pack: GitPack) {
        let own = pack.kinds.filter { $0.value == .blob }
        if !own.isEmpty { lock.withLock { for id in own.keys { spare[id] = pack } } }
    }

    func expect(_ files: [RemoteFile]) {
        lock.withLock {
            (wanted, places, batches, uses) = ([], [:], [:], [:])
            for file in files {
                guard let id = file.version.tag else { continue }
                uses[id, default: 0] += 1
                if places[id] != nil { continue }
                places[id] = wanted.count
                wanted.append((id, Paths.isDoc(file.path) ? docs : others))
            }
        }
    }

    /// `bring` 是去对面要这几个。
    func blob(_ id: String, _ bring: @escaping @Sendable ([String]) async throws -> GitPack) async throws -> Data {
        while true {
            let (ready, work) = try lock.withLock { () -> (GitPack?, Task<Void, any Error>?) in
                if let ready = taken(id) { return (ready, nil) }
                if let trouble = failed[id] { throw trouble }
                let batch = batches[id] ?? gather(id)
                let work = batch.work ?? Task { try await self.work(batch.ids, batch.helping, bring) }
                batch.work = work
                return (nil, work)
            }
            if let ready {
                guard let data = try ready.data(id) else { throw Trouble(.badServer, "服务器没有给要的文件") }
                return data
            }
            guard let work else { continue }
            try await withTaskCancellationHandler { try await work.value } onCancel: { work.cancel() }
        }
    }

    /// 拿走一份。最后一个要它的拿走以后就不留了，再有人要就重新去取。
    private func taken(_ id: String) -> GitPack? {
        guard let pack = spare[id] else { return nil }
        let left = (uses[id] ?? 1) - 1
        uses[id] = left
        if left <= 0 { (spare[id], batches[id], uses[id]) = (nil, nil, nil) }
        return pack
    }

    /// 连着排在它后面、同一类的，凑够一份一起要。用到才凑，前面取得顺不顺就用得上了。
    private func gather(_ id: String) -> Batch {
        guard let at = places[id] else { return together([id], others) }
        let helping = wanted[at].helping
        var ids = [id]
        for next in wanted[(at + 1)...] {
            if ids.count >= helping.count || next.helping !== helping { break }
            if batches[next.id] == nil, spare[next.id] == nil { ids.append(next.id) }
        }
        return together(ids, helping)
    }

    @discardableResult
    private func together(_ ids: [String], _ helping: Helping) -> Batch {
        let batch = Batch(ids, helping)
        for id in ids { batches[id] = batch }
        return batch
    }

    private func work(_ ids: [String], _ helping: Helping, _ bring: @Sendable ([String]) async throws -> GitPack) async throws {
        do {
            let pack = try await bring(ids)
            lock.withLock {
                var size = 0
                for id in ids {
                    if pack.kind(of: id) == .blob {
                        spare[id] = pack
                        size += pack.size(of: id) ?? 0
                    } else { failed[id] = Trouble(.badServer, "服务器没有给要的文件") }
                }
                helping.went(ids.count, size)
            }
        } catch let trouble as Trouble {
            let isSplit = lock.withLock {
                if trouble.code == .tooLarge || GitWire.isSaid(trouble) {
                    if ids.count == 1 { failed[ids[0]] = trouble } else {
                        // 太大了，或者里面有一个对面没有：拆开来要，不让一个连累一批。用到哪一半才取哪一半。
                        if trouble.code == .tooLarge { helping.broke(ids.count) }
                        together(Array(ids.prefix(ids.count / 2)), helping)
                        together(Array(ids.dropFirst(ids.count / 2)), helping)
                    }
                    return true
                }
                if trouble.isAway || trouble.code == .badServer { helping.broke(ids.count) }
                return false
            }
            if !isSplit { throw trouble }
        }
    }
}

extension GitRemote {
    func expect(_ files: [RemoteFile]) { haul.expect(files) }

    func blob(_ id: String) async throws -> Data {
        try await haul.blob(id) { [self] ids in
            guard let talents = home?.talents else { throw Trouble(.badServer, "还没有连上") }
            return try await fetch(GitWire.askFetch(talents, ids, isWhole: false))
        }
    }

    func read(_ path: String, listed: RemoteVersion?) async throws -> (Data, RemoteVersion) {
        guard let id = listed?.tag ?? sight.find(full(path))?.id else { throw Refused.changed }
        let data = try await blob(id)
        guard GitPointer.size(data) == nil else {
            lock.withLock { if pointers.insert(id).inserted { hasPointers = true } }
            // 再列一遍，它就归到“说不清的”里去了。
            throw Refused.changed
        }
        return (data, RemoteVersion(tag: id, size: data.count, isSettled: true))
    }
}
