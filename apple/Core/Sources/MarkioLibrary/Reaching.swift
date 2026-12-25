import Foundation

/// 哪些归这台设备管，改了设置以后怎么接上。不管的只是忘掉，两边的文件都不动。
extension Engine {
    /// 勾过、去掉过、写明不要的文件夹，在哪一边整夹改了名：设置跟着改。
    /// 返回跟着改了名的那几夹原来叫什么，里面说好过的还要管到底。
    func followFolders(
        _ bases: [String: Ledger.Base], _ known: [String: (stamp: String, hash: String)],
        _ local: Folder.Listing, _ there: RemoteListing
    ) async throws -> Set<String> {
        var followed = try ledger.lines(Ledger.followedFact)
        followed = followed.filter { folder in bases.keys.contains { Paths.isInside($0, folder) } }
        let isBlind = remote.isCaseBlind || folder.isCaseBlind
        let currentHabits = state.withLock { habits }
        if !Realm(currentHabits, isBlind: isBlind).isWhole {
            let byStamp = Dictionary(grouping: local.items, by: { Folder.lasting($0.stamp) })
            let byName = Dictionary(grouping: there.files) { Paths.name($0.path).precomposedStringWithCanonicalMapping }
            var done = Set<String>()
            while let (old, now) = try shift(done, bases: bases, known: known, local: local, there: there, isBlind: isBlind, byStamp: byStamp, byName: byName) {
                done.insert(old)
                let latest = state.withLock { habits }
                guard let next = Self.renamed(latest, from: old, to: now, isBlind: isBlind) else { continue }
                try await rechoose(next)
                adopt(next)
                followed.insert(old)
                try ledger.setLines(Ledger.followedFact, followed)
                let holds = Realm(next, isBlind: isBlind).holds("\(now)/_")
                journal?.add(.said, old, "改名成了“\(now)”，\(holds ? "接着同步" : "还是不同步")")
            }
        }
        try ledger.setLines(Ledger.followedFact, followed)
        return followed
    }

    private func shift(
        _ done: Set<String>,
        bases: [String: Ledger.Base],
        known: [String: (stamp: String, hash: String)],
        local: Folder.Listing,
        there: RemoteListing,
        isBlind: Bool,
        byStamp: [String: [Folder.Item]],
        byName: [String: [RemoteFile]]
    ) throws -> (old: String, now: String)? {
        let currentHabits = state.withLock { habits }
        let reach = Realm(currentHabits, isBlind: isBlind)
        let strays = try ledger.strays()
        let shadows = try ledger.shadows()

        func spelled(_ path: String) -> String {
            isBlind ? Self.blind(path) : path.precomposedStringWithCanonicalMapping
        }

        var rootCandidates = [String]()
        var seenRoots = Set<String>()
        for mark in currentHabits.folders.marks where !mark.folder.isEmpty {
            let f = mark.folder.precomposedStringWithCanonicalMapping
            if !done.contains(f), seenRoots.insert(f).inserted { rootCandidates.append(f) }
        }
        let extraFolders = Set((Array(strays.keys) + Array(shadows.keys)).map { Paths.folder($0) })
        for folder in extraFolders {
            if let root = reach.root("\(folder)/_"), !done.contains(root), seenRoots.insert(root).inserted {
                rootCandidates.append(root)
            }
        }
        if rootCandidates.isEmpty { return nil }

        let here = Set(local.folders.map(spelled))
        var beyond = Set<String>()
        for own in Set(there.files.map { Paths.folder($0.path) }) {
            var folder = spelled(own)
            while !folder.isEmpty, beyond.insert(folder).inserted {
                folder = Paths.folder(folder)
            }
        }
        let wanted = Set(rootCandidates.map(spelled))

        func sorted<T>(_ all: [(path: String, about: T)]) -> [String: [(path: String, about: T)]] {
            var out = [String: [(path: String, about: T)]]()
            for one in all {
                var folder = spelled(Paths.folder(one.path))
                while !folder.isEmpty {
                    if wanted.contains(folder) { out[folder, default: []].append(one) }
                    folder = Paths.folder(folder)
                }
            }
            return out
        }

        let stampPairs: [(String, String)] = known.map { ($0.key, Folder.lasting($0.value.stamp)) }
            + strays.compactMap { $0.value.hasPrefix("=") ? ($0.key, Folder.lasting(String($0.value.dropFirst()))) : nil }
        let stamps = sorted(stampPairs)

        let tagPairs: [(String, (String?, Int))] = bases.values.map { ($0.there, ($0.version.tag, $0.version.size)) }
            + shadows.map { ($0.key, $0.value) }
        let tags = sorted(tagPairs)

        let rememberedFolders = try ledger.folders()
        let orderedRoots = rootCandidates.sorted { a, b in
            a.count != b.count ? a.count < b.count : Paths.precedes(a, b)
        }
        for root in orderedRoots {
            let sRoot = spelled(root)
            if !here.contains(sRoot), !local.hides(root), let were = stamps[sRoot],
               let now = voted(
                   root: root, were: were, isBlind: isBlind,
                   find: { _, stamp in (byStamp[stamp] ?? []).map(\.path) },
                   isOld: { folder in known.keys.contains { Paths.isInside($0, folder) } || strays.keys.contains { Paths.isInside($0, folder) } }
               ) {
                return (root, now)
            }
            if !beyond.contains(sRoot), there.why(root) == nil, let folders = rememberedFolders, let had = tags[sRoot],
               let moved = voted(
                   root: root, were: had, isBlind: isBlind,
                   find: { path, about in
                       let candidates = byName[Paths.name(path).precomposedStringWithCanonicalMapping] ?? []
                       return candidates.filter { file in
                           (about.0 != nil && file.version.tag == about.0)
                               || (about.1 < 0 ? !remote.hasOwnTags : file.version.size == about.1)
                       }.map(\.path)
                   },
                   isOld: { folder in folders.keys.contains { Paths.isInside($0, folder) } }
               ) {
                return (root, moved)
            }
        }
        return nil
    }

    private func voted<T>(
        root: String,
        were: [(path: String, about: T)],
        isBlind: Bool,
        find: (String, T) -> [String],
        isOld: (String) -> Bool
    ) -> String? {
        func spelled(_ path: String) -> String {
            isBlind ? Self.blind(path) : path.precomposedStringWithCanonicalMapping
        }
        var seen = Set<String>()
        let unique = were.filter { seen.insert($0.path.precomposedStringWithCanonicalMapping).inserted }
            .sorted { $0.path < $1.path }
        let some = Array(unique.prefix(50))
        if some.isEmpty { return nil }
        let rootNorm = root.precomposedStringWithCanonicalMapping
        var votes = [String: Int]()
        for (path, about) in some {
            let norm = path.precomposedStringWithCanonicalMapping
            guard norm.hasPrefix(rootNorm) else { continue }
            let rest = String(norm.dropFirst(rootNorm.count))
            for found in find(norm, about) {
                let fNorm = found.precomposedStringWithCanonicalMapping
                if fNorm.count > rest.count, fNorm.hasSuffix(rest) {
                    let prefix = String(fNorm.dropLast(rest.count))
                    votes[prefix, default: 0] += 1
                }
            }
        }
        let ranked = votes.sorted { a, b in
            a.value != b.value ? a.value > b.value : a.key.count < b.key.count
        }
        for (folder, count) in ranked where count * 2 >= some.count && spelled(folder) != spelled(rootNorm) && !isOld(folder) {
            return folder
        }
        return nil
    }

    /// 一个文件夹改了名以后，勾过、去掉过的还是它。没有要改的是空的。
    static func renamed(_ habits: Habits, from old: String, to now: String, isBlind: Bool) -> Habits? {
        let reach = Realm(habits, isBlind: isBlind)
        var next = habits
        next.folders = habits.folders.moved(from: old, to: now, isBlind: isBlind)
        if let root = reach.root("\(old)/_"), Paths.same(root, old), Realm(next, isBlind: isBlind).holds("\(now)/_") {
            let trimmed = next.ignored.trimmingCharacters(in: CharacterSet(charactersIn: "\n"))
            next.ignored = (trimmed.isEmpty ? "" : trimmed + "\n") + Ignoring.only(now) + "\n"
        }
        return next == habits ? nil : next
    }

    /// 对面有哪些文件夹，给人勾的时候看；不管的那几夹里有什么，各记几十个。
    func remember(_ there: RemoteListing, _ reach: Realm) throws {
        var own = [String: Int]()
        for file in there.files {
            own[Paths.folder(file.path), default: 0] += 1
        }
        var folders = [String: Int?]()
        for (folder, count) in own where !folder.isEmpty {
            folders[folder] = ((folders[folder] ?? nil) ?? 0) + count
            var above = Paths.folder(folder)
            while !above.isEmpty {
                if folders[above] == nil { folders[above] = .some(0) }
                above = Paths.folder(above)
            }
        }
        if !there.closed.isEmpty {
            for path in (try ledger.folders() ?? [:]).keys {
                if there.closed.contains(where: { Paths.isInside(path, $0) }) {
                    folders[path] = .some(nil)
                }
            }
            for path in there.closed where !path.isEmpty {
                folders[path] = .some(nil)
            }
        }
        try ledger.setFolders(folders)

        var shadows = [String: (tag: String?, size: Int)]()
        if !reach.isWhole {
            var counts = [String: Int]()
            for file in there.files.sorted(by: { $0.path < $1.path }) {
                if reach.holds(file.path) { continue }
                guard let root = reach.root(file.path) else { continue }
                let count = counts[root] ?? 0
                if count >= 50 { continue }
                counts[root] = count + 1
                shadows[file.path] = (file.version.tag, file.version.size)
            }
        }
        try ledger.setShadows(known: try ledger.shadows(), now: shadows)
    }

    // MARK: 换了方向

    private static let wayFact = "way"
    private static let doubtfulFact = "doubtful"

    /// 刚开始往那边写、刚开始从那边拿的：这以前只剩一边有的，不能当成是删了，忘掉说好的，从还有的那一边补齐。认出来是改名的不算。
    func turn(_ items: inout [Item], _ pass: inout Pass) throws {
        let now = "\(isTaking ? "收" : "")\(isWriting ? "发" : "")"
        let last = try ledger.fact(Self.wayFact)
        var doubtful = try ledger.lines(Self.doubtfulFact)
        if now == last, doubtful.isEmpty { return }
        let takes = isTaking && last?.contains("收") == false
        let writesNow = isWriting && last?.contains("发") == false
        var lostIndices = [Int]()
        for idx in items.indices {
            let item = items[idx]
            if item.base == nil || (item.local == nil) == (item.remote == nil) || pass.renamed.contains(item.path) { continue }
            let hit = item.remote == nil
                ? (takes || (isTaking && doubtful.contains(item.path)))
                : (writesNow || (isWriting && doubtful.contains(item.path)))
            if hit { lostIndices.append(idx) }
        }
        let lostPaths = lostIndices.map { items[$0].path }
        try ledger.together {
            for path in lostPaths { try ledger.forget(path) }
            doubtful = (takes || writesNow) ? pass.unsure : doubtful.intersection(pass.unsure)
            try ledger.setLines(Self.doubtfulFact, doubtful)
            try ledger.setFact(Self.wayFact, now)
        }
        for idx in lostIndices {
            let path = items[idx].path
            items[idx].base = nil
            pass.sent.removeValue(forKey: path)
        }
    }

    // MARK: 只发

    /// 只发的时候，两边不一样的不动对面，记一声。
    static func leave(_ item: Item, _ pass: Pass, _ why: String) {
        let print = item.remote.map { $0.version.tag ?? "\($0.version.size)" } ?? "没了"
        pass.left.set((why: why, print: print), for: item.path)
    }

    /// 这一趟都看过了：没有跟的列出来，头一次见到的记进同步记录。
    func tell(_ pass: Pass, _ report: inout Report) throws {
        report.later = pass.laters.isEmpty ? 0 : try ledger.laters().count
        let allLeft = pass.left.all
        report.left = allLeft.sorted { Paths.precedes($0.key, $1.key) }.map { .init(path: $0.key, why: $0.value.why) }
        if report.stopped != nil { return }
        let known = try ledger.passed()
        for (path, entry) in allLeft.sorted(by: { Paths.precedes($0.key, $1.key) }) where known[path] != entry.print {
            journal?.add(.left, path, entry.why)
        }
        try ledger.setPassed(known: known, now: allLeft.mapValues(\.print))
    }

    /// 只发：对面多出来的、改过的、删了的，一样都不跟，也不盖。
    func hand(_ item: Item, _ pass: Pass) async throws -> Outcome {
        switch (item.base, item.local, item.remote) {
        case (_, nil, nil):
            try ledger.forget(item.path)
            return Outcome()
        case (nil, nil, _?):
            Self.leave(item, pass, "对面多出来的，没有拿")
            return Outcome()
        case let (nil, local?, nil):
            return try await offer(item, local, pass)
        case let (agreed?, local?, nil):
            if item.hash == agreed.hash, (pass.sent[item.path] ?? []).isEmpty {
                Self.leave(item, pass, "对面删了，这里的留着")
                return Outcome()
            }
            return try await goneThere(item, agreed, local, pass)
        case let (_, _, file?) where isWriting:
            if pass.held.contains(item.path) { return Outcome() }
            let (seen, isWaiting) = try await recognized(item, file, pass)
            if isWaiting { return Outcome() }
            guard let seen else {
                let why = item.base == nil ? "两边各有一份，不一样，没有动" : (item.local == nil ? "对面改过，没有跟着删" : "对面改过，没有拿也没有盖")
                Self.leave(item, pass, why)
                if item.local == nil { try ledger.forget(item.path) }
                return Outcome()
            }
            var updated = item
            updated.base = seen
            var updatedFile = file
            updatedFile.version = seen.version
            if let own = updated.local {
                return try await follow(updated, seen, own, updatedFile, pass)
            } else {
                return try await goneHere(updated, seen, updatedFile, pass)
            }
        default:
            return Outcome()
        }
    }

    /// 对面那一份是不是就是说好的，或者我自己写过去的。是就返回现在说好的，不是的、说不准的是空的。只看，不落到本地。
    private func recognized(_ item: Item, _ file: RemoteFile, _ pass: Pass) async throws -> (agreed: Ledger.Base?, isWaiting: Bool) {
        let sent = pass.sent[item.path] ?? []
        let old = item.base
        if old?.isAt(file) == true { return (old, false) }
        if let old, old.version.isSettled, old.version.tag != nil,
           file.version.isSettled, file.version.tag != nil,
           sent.isEmpty, !old.version.same(as: file.version),
           await ready(item, file, pass) == nil {
            return (nil, false)
        }
        if old == nil, sent.isEmpty, file.version.size >= 0, file.version.size != item.size {
            return (nil, false)
        }
        if let tag = file.version.tag, state.withLock({ seenSendOnly[item.path] })?.tag == tag,
           state.withLock({ seenSendOnly[item.path] })?.hash == item.hash {
            return (nil, false)
        }
        let theirs: Data
        let version: RemoteVersion
        do {
            (theirs, version) = try await fetch(item, file, pass)
        } catch is Postponed {
            return (nil, true)
        }
        let hash = Folder.version(theirs)
        if hash != item.hash, hash != old?.hash, !sent.contains(where: { $0.mine == hash || isHalf($0, theirs, pass) }) {
            state.withLock { seenSendOnly[item.path] = (file.version.tag, item.hash) }
            return (nil, false)
        }
        let agreed = Ledger.Base(path: item.path, there: file.path, hash: hash, version: version)
        try ledger.agree(agreed, text: text(theirs, of: item.path), sent: remaining(sent, version, pass))
        return (agreed, false)
    }
}
