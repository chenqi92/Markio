import Foundation

/// 认出改名：少了一个、多了一个，内容一样，而且都只有一个候选。
///
/// 认不出也不会丢，只是当成一删一增；认出来了，别的设备同时改的字才能并到新名字上。
extension Engine {
    /// 返回动过的，它们这一趟不再处理。
    func followRenames(_ items: inout [Item], _ pass: inout Pass, _ report: inout Report) async throws -> Set<String> {
        // 放进篮子的、先放着的，这一趟也不再处理，但是不用为它们再来一趟。
        var again = Set<String>(), settled = Set<String>(), isWaiting = false
        func follow(_ old: Item, _ new: Item, _ pass: inout Pass) async throws -> Bool {
            pass.renamed.insert(old.path)
            guard writes else { return false }
            if pass.isHolding || isFresh(new, pass) {
                isWaiting = true
                settled.formUnion([old.path, new.path])
                return true
            }
            let staged = pass.tray.count
            guard try await renameThere(old, new, pass) else { return false }
            if pass.tray.count > staged { settled.formUnion([old.path, new.path]) } else { again.formUnion([old.path, new.path]) }
            return true
        }
        let strays = Set(pass.strays.map(\.path))
        let gone = items.filter { $0.base != nil && $0.local == nil && $0.remote != nil }
        let found = items.filter { $0.base == nil && $0.local != nil && $0.remote == nil && !strays.contains($0.path) }
        for (old, new) in matches(gone, found, { $0.hash }) { _ = try await follow(old, new, &pass) }
        if batch != nil {
            try await followStrays(gone.filter { !pass.renamed.contains($0.path) }, items, found, &pass, follow)
            settled.formUnion(try await makeRoom(gone.filter { !settled.contains($0.path) && !again.contains($0.path) }, found, pass))
        }
        if isWaiting { report.isWaiting = true }
        if pass.tray.count > 0 { report.didWork = true }

        let lost = items.filter { $0.base != nil && $0.local != nil && $0.remote == nil }
        var hashes = [String: String]()
        if batch != nil {
            // 标记一样内容就一样，不用读。
            let known = Dictionary(lost.compactMap { item in item.base.flatMap { base in base.version.tag.map { ($0, base.hash) } } }) { first, _ in first }
            for item in items where item.base == nil && item.local == nil { hashes[item.path] = item.remote?.version.tag.flatMap { known[$0] } }
        } else {
            let sizes = Set(lost.compactMap { $0.base?.version.size })
            for item in items where item.base == nil && item.local == nil {
                guard let file = item.remote, file.version.size > 0, sizes.contains(file.version.size) else { continue }
                // 反正是新文件，迟早要读。读不出来的留给后面去报。
                guard let (data, _) = try? await remote.read(file.path, listed: file.version) else { continue }
                hashes[item.path] = Folder.version(data)
            }
        }
        try Task.checkCancellation()
        for (old, new) in matches(lost, items.filter { hashes[$0.path] != nil }, { hashes[$0.path] }) {
            pass.renamed.insert(old.path)
            if try await renameHere(old, new, pass) { again.formUnion([old.path, new.path]) }
        }
        items.removeAll { again.contains($0.path) || settled.contains($0.path) }
        return again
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

    /// 本地改了名，对面跟着改。
    private func renameThere(_ old: Item, _ new: Item, _ pass: Pass) async throws -> Bool {
        guard let base = old.base, let file = old.remote, let local = new.local else { return false }
        do {
            guard base.version.same(as: file.version), base.version.isSettled else {
                // 对面又改过：先把新内容放进改了名的这一篇，下一趟名字就对得上了。
                let (theirs, version) = try await fetch(old, file, pass)
                let hash = Folder.version(theirs)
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
            guard pass.traits.canMove else { return false }
            let there = local.precomposedStringWithCanonicalMapping
            try await remote.move(file.path, to: there, file.version, pass.traits)
            if batch != nil {
                let mine = Ledger.Sent(path: new.path, before: nil, mine: base.hash, at: now()), next = Ledger.Base(path: new.path, there: there, hash: base.hash, version: file.version), gone = old.path
                pass.tray.add(Staged(what: .init(path: new.path, there: there, hash: base.hash, version: file.version, old: gone), intend: { [ledger] in try ledger.intend(mine, text: nil) }, agree: { [ledger] in
                    try ledger.agree(next, text: nil)
                    try ledger.forget(gone)
                }, undo: withdrawing(mine, pass)))
                return true
            }
            let sent = Ledger.Sent(path: new.path, before: nil, mine: base.hash, at: now(), isHeard: true)
            // 换名字以后的版本不好问准，下一趟读出来比过再记。
            try ledger.agree(.init(path: new.path, there: there, hash: base.hash, version: .unknown), text: nil, sent: pass.traits.guardsNewMove && pass.traits.protects(file.version) ? [] : [sent])
            try ledger.forget(old.path)
            return true
        } catch let error as Trouble where error.code != .badCredentials {
            return false
        } catch is Refused { return false } catch is Folder.Changed { return true }
    }

    /// 对面改了名，本地跟着改。本地没存上去的改动跟着一起走。
    private func renameHere(_ old: Item, _ new: Item, _ pass: Pass) async throws -> Bool {
        guard let base = old.base, let local = old.local, let file = new.remote else { return false }
        do {
            try await folder.run { folder in
                try folder.move(local, to: file.path)
                folder.tidy(Paths.folder(local))
            }
        } catch is Folder.Changed { return false } catch is Trouble { return false }
        let next = Ledger.Base(path: new.path, there: file.path, hash: base.hash, version: batch == nil ? .unknown : file.version), gone = old.path
        // 马上记：断在这里的话，本地改过的那一篇就没有原来的可比了。
        try mark { [ledger] in
            try ledger.agree(next, text: nil)
            try ledger.forget(gone)
        }
        return true
    }
}
