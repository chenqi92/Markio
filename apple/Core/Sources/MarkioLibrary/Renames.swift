import Foundation

/// 认出改名：少了一个、多了一个，内容一样，而且都只有一个候选。
///
/// 认不出也不会丢，只是当成一删一增；认出来了，别的设备同时改的字才能并到新名字上。
extension Engine {
    /// 返回动过的，它们这一趟不再处理。
    func followRenames(_ items: inout [Item], _ pass: inout Pass) async throws -> Set<String> {
        var again = Set<String>()
        for (old, new) in matches(items.filter { $0.base != nil && $0.local == nil && $0.remote != nil }, items.filter { $0.base == nil && $0.local != nil && $0.remote == nil }, { $0.hash }) {
            pass.renamed.insert(old.path)
            if writes, try await renameThere(old, new, pass) { again.formUnion([old.path, new.path]) }
        }
        let lost = items.filter { $0.base != nil && $0.local != nil && $0.remote == nil }
        let sizes = Set(lost.compactMap { $0.base?.version.size })
        var hashes = [String: String]()
        for item in items where item.base == nil && item.local == nil {
            guard let file = item.remote, file.version.size > 0, sizes.contains(file.version.size) else { continue }
            // 反正是新文件，迟早要读。读不出来的留给后面去报。
            guard let (data, _) = try? await remote.read(file.path, listed: file.version) else { continue }
            hashes[item.path] = Folder.version(data)
        }
        try Task.checkCancellation()
        for (old, new) in matches(lost, items.filter { hashes[$0.path] != nil }, { hashes[$0.path] }) {
            pass.renamed.insert(old.path)
            if try await renameHere(old, new) { again.formUnion([old.path, new.path]) }
        }
        items.removeAll { again.contains($0.path) }
        return again
    }

    private func matches(_ lost: [Item], _ found: [Item], _ hash: (Item) -> String?) -> [(Item, Item)] {
        let empty = Folder.version(Data())
        let old = Dictionary(grouping: lost) { $0.base?.hash ?? "" }, new = Dictionary(grouping: found) { hash($0) ?? "" }
        return old.compactMap { hash, items in
            // 空文件都长一样，认不出谁是谁。
            guard hash != empty, items.count == 1, let match = new[hash], match.count == 1 else { return nil }
            return (items[0], match[0])
        }.sorted { $0.0.path < $1.0.path }
    }

    /// 本地改了名，对面跟着改。
    private func renameThere(_ old: Item, _ new: Item, _ pass: Pass) async throws -> Bool {
        guard let base = old.base, let file = old.remote, let local = new.local else { return false }
        do {
            guard base.version.same(as: file.version), base.version.isSettled else {
                // 对面又改过：先把新内容放进改了名的这一篇，下一趟名字就对得上了。
                let (theirs, version) = try await remote.read(file.path, listed: file.version)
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
    private func renameHere(_ old: Item, _ new: Item) async throws -> Bool {
        guard let base = old.base, let local = old.local, let file = new.remote else { return false }
        do {
            try await folder.run { folder in
                try folder.move(local, to: file.path)
                folder.tidy(Paths.folder(local))
            }
        } catch is Folder.Changed { return false } catch is Trouble { return false }
        try ledger.agree(.init(path: new.path, there: file.path, hash: base.hash, version: .unknown), text: nil)
        try ledger.forget(old.path)
        return true
    }
}
