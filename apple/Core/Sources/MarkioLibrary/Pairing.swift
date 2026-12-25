import Foundation

/// 把同一篇在各处的样子放到一起。
extension Engine {
    /// 把说好的、本地、对面三份名单里同一篇放到一起。有一边没看清楚的不管。
    func pair(
        _ bases: [String: Ledger.Base], _ local: Folder.Listing, _ there: RemoteListing, _ pass: inout Pass, _ report: inout Report
    ) -> [Item] {
        var items = [String: Item]()
        pass.bases = bases
        for (path, base) in bases { items[path] = Item(path: path, base: base) }
        let aliases = aliases(local, bases, there)
        for item in local.items.sorted(by: { $0.path.utf8.lexicographicallyPrecedes($1.path.utf8) }) {
            let path = aliases[item.path] ?? item.path
            if items[path]?.local != nil {
                report.troubles[path] = "这台设备上有两个名字看起来一样的文件，只同步了一个"
                continue
            }
            var own = items[path] ?? Item(path: path)
            (own.local, own.hash, own.size, own.written) = (item.path, pass.hashes[item.path], item.size, item.modified)
            items[path] = own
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
            if pass.leaving.contains(path), item.local != nil || item.remote == nil {
                if let base = item.base, let file = item.remote, base.isAt(file) {
                    // 对面还是说好的那一版：那一次没删成。人又放回来的照它接着比，不然一句会写成两句。
                    try? ledger.stay(path)
                    pass.leaving.remove(path)
                } else {
                    // 是我删掉的，不是别人：本地又有了就是新的，不能跟着再删一遍、改一遍。
                    item.base = nil
                }
            }
            items[path] = item
        }
        for (path, _) in pass.sent where items[path] == nil && !pass.pending.contains(path) {
            // 两边都没有，也没说好过：那一次没写成，或者写完又删了。
            if there.why(path) == nil, !local.hides(path) { try? ledger.forget(path) }
        }
        pass.unsure = Set(items.values.filter { $0.base != nil && $0.isUnclear }.map(\.path))
        pass.unseen = local.unseen
        pass.unread = items.values.filter { $0.base == nil && $0.remote == nil && $0.local != nil && ($0.hash == nil || batch == nil && $0.isUnclear) }.sorted { $0.path < $1.path }
        if batch != nil {
            pass.strays = items.values.filter(isStray).sorted { $0.path < $1.path }
        }
        return items.values.filter { !$0.isUnclear }.sorted { $0.path < $1.path }
    }

    /// 不看大小写的时候是哪一个。
    static func blind(_ path: String) -> String { path.precomposedStringWithCanonicalMapping.uppercased() }

    /// 磁盘不分大小写时，对面的 `笔记/Tea/a.md` 和 `笔记/tea/b.md` 会落进同一个文件夹，列出来的和对面写的就差着大小写。
    /// 按对面的认，不然两台电脑会轮流把对方的文件夹改名，没完没了。文件自己的名字改了大小写，还算改名。
    /// 对面也不分大小写的，这边的名字全照它的写：`Notes/新.md` 传上去会落进它的 `notes` 里；各写了一篇只差大小写的，就是同一篇。
    private func aliases(_ local: Folder.Listing, _ bases: [String: Ledger.Base], _ there: RemoteListing) -> [String: String] {
        guard folder.isCaseBlind || remote.isCaseBlind else { return [:] }
        let key = { (path: String) in Paths.join(Paths.folder(path).uppercased(), Paths.name(path)).precomposedStringWithCanonicalMapping }
        let here = Set(local.items.map(\.path))
        let all = Set(bases.keys).union(there.files.map(\.path))
        let lost = Dictionary(all.subtracting(here).filter { $0.contains("/") }.map { (key($0), $0) }) { min($0, $1) }
        let strangers = remote.isCaseBlind
            ? Dictionary(there.files.map(\.path).filter { !here.contains($0) && bases[$0] == nil }.map { (Self.blind($0), $0) }) { min($0, $1) }
            : [:]
        var out = [String: String]()
        for path in here where !all.contains(path) {
            let known = (path.contains("/") ? lost[key(path)] : nil) ?? strangers[Self.blind(path)] ?? remote.spell(path)
            if known != path { out[path] = known }
        }
        return out
    }

    /// 对面改了大小写：说好的那些还是原来的，跟着它写，不能当成少了一篇、多了一篇。
    func respelled(_ bases: [String: Ledger.Base], _ local: Folder.Listing, _ there: RemoteListing) throws -> [String: Ledger.Base] {
        guard remote.isCaseBlind else { return bases }
        var bases = bases
        let changed = bases.values.map { (old: $0, now: remote.spell($0.path)) }
            .filter { $0.now != $0.old.path && bases[$0.now] == nil }
        if !changed.isEmpty {
            try ledger.respell(changed.map { ($0.old.path, $0.now, remote.spell($0.old.there)) })
            bases = try ledger.bases()
        }
        // 文件自己的名字两边都已经是新的，只有账本还没跟上：上次改名没等到回音，或者别的设备接着改完了。
        let far = Set(there.files.map(\.path))
        let late = bases.values.filter { !far.contains($0.path) }
        if late.isEmpty { return bases }
        let here = Set(local.items.map { remote.spell($0.path) })
        let both = Dictionary(grouping: far.filter { here.contains($0) && bases[$0] == nil }, by: Self.blind)
        let found = late.filter { !here.contains($0.path) }.compactMap { old -> (old: String, now: String, there: String)? in
            guard let now = both[Self.blind(old.path)]?.first else { return nil }
            return (old.path, now, now)
        }
        if found.isEmpty { return bases }
        try ledger.respell(found)
        return try ledger.bases()
    }

    /// 问了还没答的，一行一个。
    private static let asked = "held"

    /// 一下子少了一大批，或者全没了：先不删，等人确认。
    ///
    /// 一直问到人答了为止：全没了以后，中间改过一篇、别人补回来一篇，少的看着不多了，也不算答过。
    func holdBack(_ items: [Item], _ pass: Pass) throws -> [String] {
        let allowed = pass.allowed, asked = try ledger.fact(Self.asked)
        // 问着的时候对面给文件夹改了大小写，问的还是那几篇。
        let mark = { [remote] (path: String) in remote.isCaseBlind ? Self.blind(path) : path }
        let open = Set(asked?.split(separator: "\n").map { mark(String($0)) } ?? [])
        let known = items.filter { $0.base != nil && ($0.local != nil || $0.remote != nil) }
        var out = [String]()
        for missing in [known.filter { $0.local != nil && $0.remote == nil }, writes ? known.filter { $0.local == nil && $0.remote != nil } : []] {
            let paths = missing.map(\.path).filter { !allowed.contains($0) && !pass.renamed.contains($0) }
            let isMany = !paths.isEmpty && (paths.count == known.count && pass.renamed.isEmpty || paths.count >= 5 && paths.count * 10 > known.count)
            out += isMany ? paths : paths.filter { open.contains(mark($0)) }
        }
        // 这一趟没看清楚的，不算答过，也不算放回来了。
        out += pass.unsure.filter { open.contains(mark($0)) && !allowed.contains($0) }
        out.sort()
        let asking = out.isEmpty ? nil : out.joined(separator: "\n")
        if asking != asked { try ledger.setFact(Self.asked, asking) }
        return out
    }
}
