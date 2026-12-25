import Foundation

/// 认出改名：少了一个、多了一个，内容一样，而且都只有一个候选。
///
/// 认不出也不会丢，只是当成一删一增；认出来了，别的设备同时改的字才能并到新名字上。
extension Engine {
    /// 返回动过的，它们这一趟不再处理。
    func followRenames(_ items: inout [Item], _ pass: inout Pass, _ report: inout Report) async throws -> Set<String> {
        // 放进篮子的、先放着的，这一趟也不再处理，但是不用为它们再来一趟。
        var again = Set<String>(), settled = Set<String>(), isWaiting = false
        func follow(
            _ old: Item, _ new: Item, _ pass: inout Pass, isSame: Bool = true,
            how: ((inout Pass) async throws -> Bool)? = nil
        ) async throws -> Bool {
            pass.renamed.insert(old.path)
            pass.shifts.append((old.path, new.path))
            guard writes else { return false }
            if pass.isHolding || isFresh(new, pass) {
                isWaiting = true
                settled.formUnion([old.path, new.path])
                return true
            }
            let staged = pass.tray.count
            do {
                let done = if let how { try await how(&pass) } else { try await renameThere(old, new, isSame: isSame, &pass) }
                guard done else { return false }
            } catch is Postponed {
                settled.formUnion([old.path, new.path])
                return true
            } catch let error where error is Refused || (error as? Trouble).map({ $0.code != .badCredentials && $0.code != .untrusted }) == true {
                // 对面不分大小写，只改大小写的没改成：不能照一删一增做，删了旧的、新的又没传上去，对面就一份都没有了。
                settled.formUnion([old.path, new.path])
                if case .changed? = error as? Refused {
                    again.insert(new.path)
                } else {
                    report.troubles[new.path] = Trouble.of(error, "“\(Paths.name(new.path))”").message
                }
                if let trouble = error as? Trouble, trouble.code == .busy { report.stopped = trouble }
                return true
            }
            if pass.tray.count > staged { settled.formUnion([old.path, new.path]) } else { again.formUnion([old.path, new.path]) }
            return true
        }
        let strays = Set(pass.strays.map(\.path))
        let gone = items.filter { $0.base != nil && $0.local == nil && $0.remote != nil }
        let found = items.filter { $0.base == nil && $0.local != nil && $0.remote == nil && !strays.contains($0.path) }
        for (old, new) in matches(gone, found, { $0.hash }) {
            if report.stopped != nil { break }
            _ = try await follow(old, new, &pass)
        }
        if report.stopped == nil {
            try await followStrays(
                gone.filter { !pass.renamed.contains($0.path) }, items, found, &pass,
                follow: { try await follow($0, $1, &$2) },
                carry: { old, now, passRef in
                    var carried = false
                    _ = try await follow(old, now, &passRef) { innerPass in
                        carried = try await self.carry(old, now, innerPass)
                        return carried
                    }
                    return carried
                }
            )
            if batch != nil {
                settled.formUnion(try await makeRoom(gone.filter { !settled.contains($0.path) && !again.contains($0.path) }, found, pass))
            }
        }
        for (old, new) in twins(gone, found, pass) {
            if report.stopped != nil { break }
            _ = try await follow(old, new, &pass, isSame: false)
        }
        if report.stopped == nil {
            try await moveLaters(&items, &pass, &report, &again)
        }
        if isWaiting { report.isWaiting = true }
        if pass.tray.count > 0 { report.didWork = true }
        if report.stopped != nil {
            items.removeAll { again.contains($0.path) || settled.contains($0.path) }
            return again
        }

        let lost = isTaking ? items.filter { $0.base != nil && $0.local != nil && $0.remote == nil } : []
        var fresh = lost.isEmpty ? [] : items.filter { $0.base == nil && $0.local == nil && $0.remote != nil }
        if !lost.isEmpty, !pass.beyond.isEmpty { fresh.append(contentsOf: pass.beyond) }
        let hashes = try await recognize(lost, fresh, &settled)
        try Task.checkCancellation()
        for (old, new) in matches(lost, fresh.filter { hashes[$0.path] != nil }, { hashes[$0.path] }) {
            if new.isOutside, (old.hash != old.base?.hash || !(pass.sent[old.path] ?? []).isEmpty) { continue }
            pass.renamed.insert(old.path)
            if try await renameHere(old, new, isSame: true, pass) { again.formUnion([old.path, new.path]) }
        }
        for (old, new) in twins(lost, fresh.filter { !$0.isOutside }, pass) {
            pass.renamed.insert(old.path)
            if try await renameHere(old, new, isSame: false, pass) { again.formUnion([old.path, new.path]) }
        }
        items.removeAll { again.contains($0.path) || settled.contains($0.path) }
        return again
    }

    /// 对面新冒出来的 `fresh` 里，和 `lost` 一样大的都是什么内容。能不取就不取。
    private func recognize(_ lost: [Item], _ fresh: [Item], _ settled: inout Set<String>) async throws -> [String: String] {
        var hashes = [String: String]()
        if lost.isEmpty || fresh.isEmpty { return hashes }
        // 标记一样内容就一样，不用读。
        if remote.hasOwnTags {
            let tags = Dictionary(lost.compactMap { item in item.base.flatMap { base in base.version.tag.map { ($0, base.hash) } } }) { first, _ in first }
            for item in fresh {
                if let tag = item.remote?.version.tag, let same = tags[tag] { hashes[item.path] = same }
            }
        }
        if batch != nil { return hashes }
        let bySize = Dictionary(grouping: lost) { $0.base?.version.size ?? -1 }
        var computed = [String: String?]()
        func remoteHash(of old: Item) async -> String? {
            if let cached = computed[old.path] { return cached }
            guard let base = old.base else { return nil }
            let data: Data? = if old.hash == base.hash, let local = old.local {
                try? await folder.run { try $0.read(local) }
            } else {
                (try? ledger.text(base.hash)) ?? nil
            }
            let result = data.flatMap { remote.hash(of: $0) }
            computed[old.path] = .some(result)
            return result
        }
        for item in fresh where hashes[item.path] == nil {
            guard let file = item.remote, file.version.size > 0, let sameSize = bySize[file.version.size] else { continue }
            if let wanted = file.version.hash {
                // 对面说了散列的，拿手上的来算。
                for old in sameSize {
                    if await remoteHash(of: old) == wanted {
                        hashes[item.path] = old.base?.hash
                        break
                    }
                }
                continue
            }
            if item.isOutside, !sameSize.contains(where: { Paths.same(Paths.name($0.path), Paths.name(item.path)) }) { continue }
            if !mayFetch(file.path, size: file.version.size) {
                settled.formUnion(sameSize.map(\.path) + [item.path])
                continue
            }
            // 反正是新文件，迟早要读。读不出来的留给后面去报。
            guard let (data, _) = try? await remote.read(file.path, listed: file.version) else { continue }
            hashes[item.path] = Folder.version(data)
        }
        return hashes
    }

    /// 对面不分大小写的时候，只差大小写的两个不能都在，那就是改了名，内容改过也是。
    private func twins(_ lost: [Item], _ found: [Item], _ pass: Pass) -> [(Item, Item)] {
        guard remote.isCaseBlind else { return [] }
        let now = Dictionary(grouping: found) { Self.blind($0.path) }
        return lost.filter { !pass.renamed.contains($0.path) }.compactMap { old in
            now[Self.blind(old.path)]?.first.map { (old, $0) }
        }
    }

    private func isTwin(_ old: Item, _ now: Item) -> Bool {
        remote.isCaseBlind && Self.blind(old.path) == Self.blind(now.path)
    }

    /// 一个文件换成了同名的文件夹：旧的不先拿掉，新的放不进去，两样要在同一个提交里。返回拿掉的。
    private func makeRoom(_ gone: [Item], _ found: [Item], _ pass: Pass) async throws -> Set<String> {
        guard writes, !pass.isHolding, !gone.isEmpty else { return [] }
        var out = Set<String>(), folders = Set<String>()
        for new in found {
            var folder = Paths.folder(new.path)
            while !folder.isEmpty, folders.insert(folder).inserted { folder = Paths.folder(folder) }
        }
        for old in gone where pass.kept[old.path] == nil && folders.contains(old.path) {
            let inside = found.filter { $0.path.hasPrefix(old.path + "/") }
            // 新的还推不了的，旧的先留着。
            guard !inside.isEmpty, inside.allSatisfy({ !isFresh($0, pass) && batch?.objection($0.path, $0.size) == nil }), let base = old.base, let file = old.remote, base.isAt(file) else { continue }
            do {
                _ = try await settle(old, pass)
                out.insert(old.path)
            } catch is Refused {} catch is Folder.Changed {}
        }
        return out
    }

    private func matches(_ lost: [Item], _ found: [Item], _ hash: (Item) -> String?) -> [(Item, Item)] {
        let old = Dictionary(grouping: lost) { $0.base?.hash ?? "" }, new = Dictionary(grouping: found) { hash($0) ?? "" }
        return old.compactMap { hash, items in
            // 空文件都长一样，认不出谁是谁。
            guard hash != Self.empty, items.count == 1, let match = new[hash], match.count == 1 else { return nil }
            return (items[0], match[0])
        }.sorted { $0.0.path < $1.0.path }
    }

    /// 本地改了名，对面跟着改。`isSame` 是挪过以后一个字没改；改过的先只换名字，内容下一趟再对。
    private func renameThere(_ old: Item, _ new: Item, isSame: Bool, _ pass: inout Pass) async throws -> Bool {
        guard let base = old.base, let file = old.remote, let local = new.local else { return false }
        let twin = isTwin(old, new)
        do {
            if isSame, (!base.version.same(as: file.version) || !base.version.isSettled) {
                if !isTaking, base.version.isSettled, file.version.isSettled, (pass.sent[old.path] ?? []).isEmpty { return false }
                // 对面又改过：先把新内容放进改了名的这一篇，下一趟名字就对得上了。
                let (theirs, version) = try await fetch(old, file, pass)
                let hash = Folder.version(theirs)
                if !isTaking, hash != base.hash { return false }
                // 原来那一篇上次已经删掉了，这是后来的人在同一个名字上新写的。
                if hash != base.hash, pass.leaving.contains(old.path) { return false }
                guard hash != base.hash, pass.sent[old.path] == nil else {
                    try ledger.agree(.init(path: old.path, there: file.path, hash: base.hash, version: hash == base.hash ? version : base.version), text: nil, sent: pass.sent[old.path] ?? [])
                    return hash == base.hash && version.isSettled
                }
                keep(new.path, try await folder.run { try $0.read(local) })
                try await folder.run { _ = try $0.write(theirs, to: local, expect: .version(base.hash)) }
                try ledger.agree(.init(path: old.path, there: file.path, hash: hash, version: version), text: Paths.isDoc(old.path) ? theirs : nil)
                return true
            }
            // 不能直接改名的，照一增一删做就好。
            let there = place(of: new, local)
            guard pass.traits.canMove, batch != nil || remote.objection(there, new.size) == nil else { return false }
            if batch != nil {
                _ = try await remote.move(file.path, to: there, file.version, pass.traits)
                let mine = Ledger.Sent(path: new.path, before: nil, mine: base.hash, at: now()), next = Ledger.Base(path: new.path, there: there, hash: base.hash, version: file.version), gone = old.path
                let newPath = new.path
                pass.tray.add(Staged(what: .init(path: new.path, there: there, hash: base.hash, version: file.version, old: gone), intend: { [ledger] in try ledger.intend(mine, text: nil) }, agree: { [ledger, journal] in
                    try ledger.agree(next, text: nil)
                    try ledger.forget(gone)
                    journal?.add(.moved, gone, newPath)
                }, undo: withdrawing(mine, pass)))
                return true
            }
            // 先记下新名字上会是哪一份：对面改成了、这边没等到回音就断了，以后又接着写的，才知道从哪里合起。
            let preSent = Ledger.Sent(path: new.path, before: nil, mine: base.hash, at: now())
            let undo = withdrawing(preSent, pass)
            try ledger.intend(preSent, text: nil)
            let moved: RemoteVersion
            do {
                moved = try await remote.move(file.path, to: there, file.version, pass.traits)
            } catch let refused as Refused {
                try undo()
                throw refused
            } catch let trouble as Trouble {
                pass.sent[new.path, default: []].append(preSent)
                throw trouble
            }
            let isSure = pass.traits.guardsNewMove && pass.traits.protects(file.version)
            let sent = Ledger.Sent(path: new.path, before: nil, mine: base.hash, at: now(), isHeard: true)
            let next = Ledger.Base(path: new.path, there: there, hash: base.hash, version: isSame || base.isAt(file) ? moved : base.version)
            let keptSent: [Ledger.Sent] = if isSame {
                isSure ? [] : [sent]
            } else {
                (pass.sent[old.path] ?? []).map { one in
                    var copy = one
                    copy.path = new.path
                    return copy
                }
            }
            try ledger.together {
                try ledger.agree(next, text: nil, sent: keptSent)
                try ledger.forget(old.path)
            }
            journal?.add(.moved, old.path, new.path)
            return true
        } catch let error as Trouble where !twin && error.code != .badCredentials && error.code != .untrusted && error.code != .busy {
            return false
        } catch is Postponed { throw Postponed() } catch is Refused where !twin { return false } catch is Folder.Changed { return true }
    }

    /// 对面改了名，本地跟着改。本地没存上去的改动跟着一起走。
    private func renameHere(_ old: Item, _ new: Item, isSame: Bool, _ pass: Pass) async throws -> Bool {
        guard let base = old.base, let local = old.local, let file = new.remote else { return false }
        do {
            try await folder.run { folder in
                try folder.move(local, to: file.path, isForced: true)
                folder.tidy(Paths.folder(local))
            }
        } catch is Folder.Changed { return false } catch is Trouble { return false }
        let version = !isSame ? base.version : (remote.isExact ? file.version : .unknown)
        let next = Ledger.Base(path: new.path, there: file.path, hash: base.hash, version: version), gone = old.path
        let keptSent: [Ledger.Sent] = isSame ? [] : (pass.sent[old.path] ?? []).map { one in
            var copy = one
            copy.path = new.path
            return copy
        }
        let isOutside = new.isOutside
        let record = { [ledger] in
            if isOutside {
                try ledger.forget(gone)
            } else {
                try ledger.agree(next, text: nil, sent: keptSent)
                try ledger.forget(gone)
            }
        }
        // 本地改过的不等：断在这里，说好的还在旧名字下面，新名字上的就没有原来的可比了。
        if old.hash != base.hash {
            try ledger.together(record)
        } else {
            try mark(record)
        }
        journal?.add(.moved, old.path, new.path)
        return true
    }
}
