import Foundation

/// 挪到仓库不收的地方去的，不是删了。认得出还是原来那一篇的，跟着改名；认不准的、根本推不上去的，对面原来那份留着，说出来。
extension Engine {
    static let empty = Folder.version(Data())

    /// 写明了不要的，早就在里面的、从里面挪过去的除外。
    func isIgnored(_ item: Item, _ pass: Pass) -> Bool {
        guard let batch, let local = item.local else { return false }
        return batch.ignores(local.precomposedStringWithCanonicalMapping) && !pass.moved.contains(item.path)
    }

    /// 本地新冒出来、照规矩不推的：写明不要的、在链接和别的仓库里的、要放进大文件的、太大的。
    func isStray(_ item: Item) -> Bool {
        guard let batch, item.base == nil, item.remote == nil, let local = item.local, item.hash != nil else { return false }
        let there = local.precomposedStringWithCanonicalMapping
        return item.isUnclear || batch.ignores(there) || batch.objection(there, item.size) != nil
    }

    /// 应用里挪过、还没告诉对面的。挪过去的那个又不在了（在别的软件里删的、又挪走的）就不算了：以后那个名字上的是另一篇，
    /// 原来那一篇也不再是说好了不见的，该问的照样问、该找的照样找。
    private func moves(_ pass: inout Pass) async throws -> [String: String] {
        let all = try ledger.moves(), unseen = pass.unseen
        if all.isEmpty { return [:] }
        // 看磁盘上这会儿的样子，不看这一趟列的：列完以后才挪的也记在里面。
        let lost = try await folder.run { [ledger] folder in
            let lost = try ledger.moves().filter { !Folder.Listing(unseen: unseen).hides($0.value) && folder.item($0.value) == nil }
            if !lost.isEmpty {
                try ledger.together {
                    try ledger.unmove(Array(lost.values))
                    try ledger.disallow(Array(lost.keys))
                }
            }
            return Set(lost.keys)
        }
        pass.allowed.subtract(lost)
        return all.filter { !lost.contains($0.key) }
    }

    /// 本地少了的 `gone` 里，哪些是挪到不推的地方去了。`found` 是别的新冒出来的，`follow` 是对面跟着改名，返回改成了没有。
    ///
    /// 这一趟新冒出来的才算：早就在那里的一份一样的，不能因此推上去。
    func followStrays(
        _ gone: [Item], _ items: [Item], _ found: [Item], _ pass: inout Pass,
        follow: (Item, Item, inout Pass) async throws -> Bool,
        carry: (Item, Item, inout Pass) async throws -> Bool
    ) async throws {
        let known = try ledger.strays()
        if pass.strays.isEmpty, pass.unread.isEmpty, known.isEmpty { return }
        let moves = try await self.moves(&pass)
        var waiting = Dictionary(pass.strays.map { ($0.path, $0) }) { first, _ in first }
        var unread = Dictionary(pass.unread.map { ($0.path, $0) }) { first, _ in first }

        func isOld(_ item: Item) -> Bool {
            item.isOutside && (pass.released.contains(item.path) || pass.before[item.path]?.stamp == item.stamp)
        }

        func mayBe(_ old: Item, _ item: Item) -> Bool {
            let size = old.base?.version.size ?? -1
            if size < 0 || size == item.size { return true }
            if Paths.same(Paths.name(old.path), Paths.name(item.path)) { return true }
            if let there = moves[old.path], Paths.same(there, item.path) { return true }
            return false
        }

        func canHold(_ item: Item) -> Bool {
            guard let local = item.local else { return false }
            let there = local.precomposedStringWithCanonicalMapping
            return remote.objection(there, item.size) == nil
        }

        var fresh = pass.strays.filter { known[$0.path] != $0.print && !isOld($0) }
        func leave(_ old: Item, _ there: String, _ why: String = "推不上去") {
            (waiting[there], unread[there]) = (nil, nil)
            pass.kept[old.path] = (there, why)
            pass.renamed.insert(old.path)
        }
        if writes, !gone.isEmpty, !(waiting.isEmpty && unread.isEmpty && moves.isEmpty) {
            for idx in fresh.indices {
                let item = fresh[idx]
                if item.isOutside, !item.isAway, let local = item.local, gone.contains(where: { mayBe($0, item) }) {
                    if let data = try? await folder.run({ try $0.read(local) }) {
                        let computed = Folder.version(data)
                        fresh[idx].hash = computed
                        waiting[item.path]?.hash = computed
                    }
                }
            }
            fresh.removeAll { $0.hash == nil }

            func take(_ old: Item, _ now: Item) async throws {
                waiting[now.path] = nil
                if now.hash == old.base?.hash, try await follow(old, now, &pass) { return }
                let carried = now.isOutside ? try await carry(old, now, &pass) : false
                if !carried {
                    leave(old, now.path, batch == nil ? "没传上去" : "推不上去")
                }
            }
            var left = [Item]()
            // 应用里挪的说得准，不用猜。
            for old in gone {
                guard let there = moves[old.path] else { left.append(old); continue }
                if unread[there] != nil || pass.hides(there) { leave(old, there, Self.blind); continue }
                guard let now = waiting[there], now.hash != nil else { left.append(old); continue }
                if !canHold(now), now.hash != old.base?.hash { left.append(old); continue }
                if (now.hash == old.base?.hash && !now.isUnclear) || now.isOutside {
                    try await take(old, now)
                } else if now.isUnclear {
                    left.append(old)
                } else {
                    // 挪的时候里面的链接改过了：新的照推，旧的照删，一起过去。
                    waiting[now.path] = nil
                    pass.moved.insert(now.path)
                    pass.renamed.insert(old.path)
                }
            }
            for (old, now) in Self.alike(left, fresh.filter { !$0.isUnclear && waiting[$0.path] != nil }) { try await take(old, now) }
            let new = fresh.filter { known[$0.path] == nil }
            let hashes = Dictionary(grouping: fresh) { $0.hash ?? "" }, others = Dictionary(grouping: found) { Paths.name($0.path) }, names = Dictionary(grouping: new) { Paths.name($0.path) }
            for old in left where !pass.renamed.contains(old.path) {
                let isSure = pass.allowed.contains(old.path), name = Paths.name(old.path)
                var now = moves[old.path].flatMap { waiting[$0] }
                if now == nil, let hash = old.base?.hash, hash != Self.empty { now = hashes[hash]?.first { waiting[$0.path] != nil } }
                if now == nil, try await firstLike(old, others[name] ?? [], pass) == nil {
                    now = try await firstLike(old, (names[name] ?? []).filter { waiting[$0.path] != nil }, pass)
                    if now == nil, !isSure, Paths.isDoc(old.path) { now = try await firstLike(old, new.filter { waiting[$0.path] != nil && Paths.isDoc($0.path) }, pass, isStrict: true) }
                }
                if let now { leave(old, now.path, batch == nil ? "没传上去" : "推不上去"); continue }
                if isSure { continue }
                let odd = unread.values.filter { known[$0.path] == nil }.sorted { $0.path < $1.path }
                if let now = odd.first(where: { Paths.name($0.path) == name }) ?? odd.first(where: { $0.size > 0 && $0.size == old.base?.version.size }) { leave(old, now.path, Self.blind) }
            }
        }
        if writes, !moves.isEmpty {
            let stays = Set(items.filter { $0.base != nil && $0.local != nil && $0.remote != nil }.map(\.path))
            for (old, there) in moves where stays.contains(old) || pass.bases[old] == nil {
                guard let now = waiting[there], !now.isUnclear, !now.isOutside else { continue }
                waiting[there] = nil
                pass.moved.insert(there)
            }
        }
        let seen = waiting.reduce(into: [String: String]()) { out, pair in
            let p = pair.value.print
            if !p.isEmpty { out[pair.key] = p }
        }.merging(unread.map { ($0.key, known[$0.key] ?? "") }) { first, _ in first }
        try ledger.setStrays(pass.pending.isEmpty ? seen : seen.filter { known[$0.key] != nil }, known: known)
    }

    /// 挪到了不归这台设备管的地方：新的那份写到对面同一个位置，旧的才删。以后就不管它了。
    func carry(_ old: Item, _ now: Item, _ pass: Pass) async throws -> Bool {
        guard let agreed = old.base, let file = old.remote, let local = now.local else { return false }
        let there = place(of: now, local)
        guard agreed.isAt(file), remote.objection(there, now.size) == nil else { return false }
        let data = try await folder.run { try $0.read(local) }
        let hash = now.hash ?? Folder.version(data)
        if batch != nil {
            let writtenVersion = try await remote.write(data, to: there, over: nil, pass.traits)
            try await remote.remove(file.path, file.version, pass.traits)
            let oldPath = old.path, nowPath = now.path
            pass.tray.add(Staged(
                what: .init(path: oldPath, there: there, hash: hash, version: writtenVersion),
                intend: {},
                agree: { [ledger, journal] in
                    try ledger.forget(oldPath)
                    journal?.add(.moved, oldPath, nowPath)
                },
                undo: {}
            ))
            return true
        }
        do {
            _ = try await remote.write(data, to: there, over: nil, pass.traits)
        } catch let refused as Refused {
            if case .changed = refused, mayFetch(there, size: now.size) {
                let (existing, _) = try await remote.read(there, listed: nil)
                if Folder.version(existing) != hash { return false }
            } else {
                throw refused
            }
        }
        try await remote.remove(file.path, file.version, pass.traits)
        try ledger.forget(old.path)
        journal?.add(.moved, old.path, now.path)
        return true
    }

    /// 为什么没跟过去。
    static let blind = "读不出来"

    /// 内容一样的配成对。几个都一样的，挑位置最像的：一整夹挪过去，后半截的路是一样的。
    private static func alike(_ gone: [Item], _ fresh: [Item]) -> [(Item, Item)] {
        var pairs = [(Item, Item)]()
        let now = Dictionary(grouping: fresh) { $0.hash ?? "" }
        for (hash, same) in Dictionary(grouping: gone, by: { $0.base?.hash ?? "" }).sorted(by: { $0.key < $1.key }) {
            // 空文件都长一样，名字也一样才算。
            let ranked = same.flatMap { old in (now[hash] ?? []).map { (old: old, now: $0, score: tail(old.path, $0.path)) } }.filter { $0.score > 0 || hash != empty }
                .sorted { ($1.score, $0.old.path, $0.now.path) < ($0.score, $1.old.path, $1.now.path) }
            var used = Set<String>()
            for (old, one, _) in ranked where !used.contains("旧" + old.path) && !used.contains("新" + one.path) {
                used.formUnion(["旧" + old.path, "新" + one.path])
                pairs.append((old, one))
            }
        }
        return pairs
    }

    /// 从后往前数，有几层是一样的。
    private static func tail(_ one: String, _ other: String) -> Int { zip(one.split(separator: "/").reversed(), other.split(separator: "/").reversed()).prefix { $0 == $1 }.count }

    /// `isStrict` 是两边的字都看得到才算，别的线索一点都没有的时候用。
    private func firstLike(_ old: Item, _ all: [Item], _ pass: Pass, isStrict: Bool = false) async throws -> Item? {
        for one in all { if try await isLike(old, one, pass, isStrict) { return one } }
        return nil
    }

    /// 是不是就是那一篇改过的。看得到原文的，要有三分之一的话还在；看不到的，名字一样就宁可当成是。
    private func isLike(_ old: Item, _ now: Item, _ pass: Pass, _ isStrict: Bool) async throws -> Bool {
        guard let were = try await lines(of: old, pass), let are = try await lines(of: now, pass) else { return !isStrict }
        return !were.isEmpty && were.count(where: are.contains) * 3 >= were.count
    }

    /// 有哪些话：本地还在的看现在的，不在了的看说好的那一版。看不到的是空的。几百篇对几百篇的时候，不能比一次读一次。
    private func lines(of item: Item, _ pass: Pass) async throws -> Set<String>? {
        let key = "\(item.local ?? "")\n\(item.hash ?? item.base?.hash ?? "")"
        if case let .some(ready) = pass.lines.value(key) { return ready }
        let data = if let local = item.local { try? await folder.run({ try $0.read(local) }) } else { try item.base.flatMap { try ledger.text($0.hash) } }
        let all = data.flatMap(words).map { Set($0.split(whereSeparator: \.isNewline).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }) }
        pass.lines.keep(all, key)
        return all
    }

    /// 新的那一份没推上去的，原来那份先不删。`late` 是还没轮到推的，等它们推了再删。
    func keepUnsent(_ leaving: [Item], _ items: [Item], _ again: inout Set<String>, _ report: Report, _ pass: inout Pass, late: [Item]) async throws {
        // 挪过去盖掉了原来就有的一篇，也算新的那一份。
        let failed = items.filter { $0.local != nil && $0.hash != $0.base?.hash && (report.troubles[$0.path] != nil || again.contains($0.path)) }
        let stuck = failed + pass.unread + late
        let fresh = stuck.filter { $0.base == nil }
        let moves = try ledger.moves()
        if stuck.isEmpty, moves.isEmpty { return }
        let waiting = Set(late.map(\.path))
        let defaultWhy = batch == nil ? "没传上去" : "推不上去"
        var known = [(old: String, now: String)]()
        for old in leaving where old.base != nil && old.local == nil && old.remote != nil && pass.kept[old.path] == nil {
            if let there = moves[old.path], pass.hides(there) {
                pass.kept[old.path] = (there, batch == nil ? defaultWhy : Self.blind)
                continue
            }
            var now = moves[old.path].flatMap { there in stuck.first { $0.path == there } } ?? stuck.first { $0.hash == old.base?.hash && $0.hash != Self.empty }
            if now == nil { now = try await firstLike(old, fresh.filter { Paths.name($0.path) == Paths.name(old.path) }, pass) }
            if now == nil, !pass.allowed.contains(old.path), Paths.isDoc(old.path) {
                now = try await firstLike(old, fresh.filter { $0.hash != nil && Paths.isDoc($0.path) }, pass, isStrict: true)
            }
            if now == nil, !pass.allowed.contains(old.path) {
                now = fresh.first { $0.hash == nil && $0.size > 0 && $0.size == old.base?.version.size }
            }
            guard let now else { continue }
            if batch == nil, moves[old.path] == nil { known.append((old.path, now.path)) }
            // 对面不分大小写，名字只差大小写的挡着新的那一份：先删才放得进去，删完马上再来一趟。
            if batch == nil, now.base == nil, Self.blind(old.path) == Self.blind(now.path), remote.isCaseBlind || again.contains(now.path) {
                again.insert(now.path)
                continue
            }
            pass.kept[old.path] = (now.path, waiting.contains(now.path) ? "" : (batch != nil && now.hash == nil ? Self.blind : defaultWhy))
        }
        // 认出来了就记下，后来改得面目全非也还是它。
        if !known.isEmpty { try ledger.move(known) }
    }
}
