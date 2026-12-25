import Foundation
import MarkioText

/// 处理单独一篇。
extension Engine {
    private static let rarestMinutes = 15
    private static let bulky = 1 << 20

    /// 对面放不下多大的，哪一趟、什么时候说的，连着说了几趟。
    struct Fullness: Sendable {
        var size: Int
        var turn: Int
        var at: ContinuousClock.Instant
        var times: Int
        var why: Trouble

        var wait: Duration {
            times < 2 ? .zero : .seconds(60 * min(Engine.rarestMinutes, 1 << min(times - 1, 10)))
        }
    }

    private func crowded(_ size: Int) -> Trouble? {
        state.withLock {
            guard let full, size >= full.size,
                  full.turn == turn || ContinuousClock.now - full.at < full.wait
            else { return nil }
            return full.why
        }
    }

    /// 写到对面的哪里。对面不分大小写的，文件夹照它已经有的写。
    func place(of item: Item, _ local: String) -> String {
        (remote.isCaseBlind ? item.path : local).precomposedStringWithCanonicalMapping
    }

    func settle(_ item: Item, _ pass: Pass) async throws -> Outcome {
        if !isTaking { return try await hand(item, pass) }
        return switch (item.base, item.local, item.remote) {
        case let (base?, local?, remote?): try await follow(item, base, local, remote, pass)
        case let (nil, local?, remote?): try await meet(item, local, remote, pass)
        case let (nil, local?, nil): try await offer(item, local, pass)
        case let (nil, nil, remote?): try await take(item, remote, pass)
        case let (base?, local?, nil): try await goneThere(item, base, local, pass)
        case let (base?, nil, remote?): try await goneHere(item, base, remote, pass)
        case (_, nil, nil):
            try forgetting(item.path)
        }
    }

    private func forgetting(_ path: String) throws -> Outcome {
        try mark { [ledger] in try ledger.forget(path) }
        return Outcome()
    }

    /// 两边都在：先并入对面的，再写回去。
    func follow(_ item: Item, _ old: Ledger.Base, _ local: String, _ remote: RemoteFile, _ pass: Pass) async throws -> Outcome {
        var (out, base, hash) = (Outcome(), old, item.hash)
        if isTaking, !old.isAt(remote) {
            let (theirs, version) = try await fetch(item, remote, pass)
            (base, hash) = try await absorb(item, local, remote.path, theirs, version, pass, &out)
        } else if let sent = pass.sent[item.path], sent.contains(where: isOver) {
            // 过了这么久还是我写的那一版，没有被谁盖掉。
            try ledger.agree(base, text: nil, sent: sent.filter { !isOver($0) })
        } else if self.remote.isExact, let sent = pass.sent[item.path], sent.contains(where: { now().timeIntervalSince($0.at) > Self.halfSent }) {
            // 那一次推送没有回音，过了这么久对面还是老样子，不会再来了。
            try ledger.agree(base, text: nil)
        }
        guard writes, hash != base.hash else { return out }
        if pass.isHolding || isFresh(item, pass) {
            out.isWaiting = true
            return out
        }
        try await push(item, local, to: remote.path, over: base, pass)
        out.didWork = true
        return out
    }

    /// 刚写过，多半还没写完，这一趟先不传。时间写在以后的说不准，不等它。
    func isFresh(_ item: Item, _ pass: Pass) -> Bool {
        guard pass.pause > 0, let written = item.written else { return false }
        let age = now().timeIntervalSince(written)
        return age >= 0 && age < pass.pause
    }

    /// 本地的写过去。先记下打算写什么，没等到回音时才说得清成没成。
    private func push(_ item: Item, _ local: String, to there: String, over base: Ledger.Base?, _ pass: Pass) async throws {
        let path = item.path
        if let no = remote.objection(there, item.size) { throw no }
        let mine = try await folder.run { try $0.read(local) }
        let hash = Folder.version(mine)
        if hash == base?.hash { return }
        try checkHeavy(path, hash, pass)
        if let why = crowded(mine.count) { throw why }
        var sent = Ledger.Sent(path: path, before: base?.hash, mine: hash, at: now())
        let undo = withdrawing(sent, pass)
        if batch != nil {
            let next = Ledger.Base(path: path, there: there, hash: hash, version: try await remote.write(mine, to: there, over: base?.version, pass.traits))
            // 原文先记进账本，不跟着篮子一起留在内存里。没推成的，这一趟完了会清掉。
            if let words = text(mine, of: path) { try mark { [ledger] in try ledger.hold(words, hash) } }
            pass.tray.add(Staged(what: .init(path: path, there: there, hash: hash, version: next.version), intend: { [ledger, sent] in try ledger.intend(sent, text: nil) }, agree: { [ledger, journal] in
                try ledger.agree(next, text: nil)
                // 到了对面，从哪里挪来的就不用再记。
                try ledger.unmove([path])
                journal?.add(.sent, path)
            }, undo: undo))
            return
        }
        try ledger.intend(sent, text: text(mine, of: path))
        let version: RemoteVersion
        do {
            version = try await remote.write(mine, to: there, over: base?.version, pass.traits)
        } catch let refused as Refused {
            try undo()
            if refused.trouble.code == .tooLarge { try ledger.setHeavy(path, hash) }
            if refused.trouble.code == .full, mine.count >= Self.bulky {
                state.withLock {
                    let currentTurn = turn
                    let nextTimes = full.map { $0.turn == currentTurn ? $0.times : $0.times + 1 } ?? 1
                    let minSize = min(mine.count, full?.size ?? .max)
                    full = Fullness(size: minSize, turn: currentTurn, at: .now, times: nextTimes, why: refused.trouble)
                }
            }
            throw refused
        }
        state.withLock {
            if let size = full?.size, mine.count >= size { full = nil }
        }
        (sent.isHeard, sent.at) = (true, now())
        // 对面挡得住同时写的，说写好就是写好了。挡不住的，过一会儿再看一眼才算。
        let isSure = pass.traits.guards(base?.version) && pass.traits.protects(version)
        let before = try ledger.sent(to: path)
        try ledger.agree(
            .init(path: path, there: there, hash: hash, version: version), text: text(mine, of: path),
            sent: isSure ? [] : before.filter(\.isHeard) + [sent])
        journal?.add(.sent, path)
    }

    /// 本地的新文件。
    func offer(_ item: Item, _ local: String, _ pass: Pass) async throws -> Outcome {
        guard writes, !isIgnored(item, pass) else { return Outcome() }
        if pass.isHolding || isFresh(item, pass) { return Outcome(isWaiting: true) }
        try await push(item, local, to: place(of: item, local), over: nil, pass)
        return Outcome(didWork: true)
    }

    /// 对面的新文件。
    private func take(_ item: Item, _ file: RemoteFile, _ pass: Pass) async throws -> Outcome {
        if isLater(item, pass) { return try putOff(file, pass) }
        try await checkRoom(file.path)
        let (theirs, version) = try await fetch(item, file, pass)
        let hash = Folder.version(theirs)
        let base = Ledger.Base(path: file.path, there: file.path, hash: hash, version: version)
        if let sent = pass.sent[file.path], sent.contains(where: { $0.mine == hash }) {
            // 是我传上去的，没等到回音，后来本地又删了或改了名。记下来，下一趟按删除处理。
            try ledger.agree(base, text: text(theirs, of: file.path))
            return Outcome(again: [file.path])
        }
        try waitForRest(file.path, nil, theirs, version, pass)
        try await land(theirs, file)
        let words = text(theirs, of: file.path)
        try mark { [ledger] in try ledger.agree(base, text: words) }
        journal?.add(.taken, file.path)
        return Outcome(pulled: [file.path], didWork: true)
    }

    /// 对面的放到本地，那里该是空的。
    private func land(_ theirs: Data, _ file: RemoteFile) async throws {
        let path = file.path
        try await writing(file) { folder in
            do { try folder.write(theirs, to: path, expect: .absent) } catch let error as Folder.Changed {
                // 不分大小写的磁盘上，`Tea.md` 和 `tea.md` 只放得下一个。
                guard folder.has(path) || folder.item(path) == nil else { throw Self.twin }
                throw error
            }
        }
    }

    /// 对面的写进本地。盘满了、没有权限的，取来多少遍都是白取，说清楚，好让后面的先别取。
    private func writing(_ file: RemoteFile, _ work: @escaping @Sendable (Folder) throws -> Void) async throws {
        do { try await folder.run(work) } catch let error where batch != nil && !(error is Folder.Changed || error is CancellationError) && (error as? Trouble) != Self.twin {
            let why = Trouble.of(error, "“\(Paths.name(file.path))”")
            if !Paths.isDoc(file.path) { later.failed(file, why, now(), most: 3_600) }
            throw Blocked(why: why)
        }
    }

    /// 两边各有一个同名的，没有说好过。
    private func meet(_ item: Item, _ local: String, _ file: RemoteFile, _ pass: Pass) async throws -> Outcome {
        var out = Outcome()
        let (theirs, version) = try await fetch(item, file, pass)
        let (base, hash) = try await absorb(item, local, file.path, theirs, version, pass, &out)
        // 登记好了，合出来的下一趟再写过去。本地接着改过的也别等到下次。
        if out.didWork || remote.isExact && writes && hash != base.hash { out.again = [item.path] }
        return out
    }

    /// 对面删了。本地没动过就跟着删，动过的重新传上去。
    func goneThere(_ item: Item, _ base: Ledger.Base, _ local: String, _ pass: Pass) async throws -> Outcome {
        // 刚写过去就不见了，多半是删的人没看见我写的。人看过、说了是真的删了的，就是删了。
        let isUntouched = item.hash == base.hash && (pass.sent[item.path] == nil || pass.allowed.contains(item.path))
        if !isUntouched {
            guard writes else { return Outcome() }
            // 整个都没了还在问人的、还不到推的时候，先放着，记着它原来是有的。
            if pass.held.contains(item.path) || pass.isHolding || isFresh(item, pass) { return Outcome(isWaiting: true) }
            // 等对面收下了再换：没传成就忘了的话，对面又放回来时没有原来的可比，一句会写成两句。
            if let batch, batch.ignores(local.precomposedStringWithCanonicalMapping) {
                throw Trouble(.other, "对面删了，仓库里又写明了不要，改过的只在这台设备上")
            }
            return try await offer(item, local, pass)
        }
        if pass.held.contains(item.path) { return Outcome() }
        guard try await remote.look(base.there) == nil else { throw Refused.changed }
        // 先忘掉再扔。反过来的话断在中间，后来同名的新文件会被当成是从这一篇改出来的。
        try mark { [ledger] in try ledger.forget(item.path) }
        try await folder.run { folder in
            try folder.trash(local, version: base.hash)
            folder.tidy(Paths.folder(local))
        }
        journal?.add(.trashed, item.path)
        return Outcome(pulled: [item.path], didWork: true)
    }

    /// 本地删了。对面没动过就跟着删，动过的拿回来。
    func goneHere(_ item: Item, _ base: Ledger.Base, _ file: RemoteFile, _ pass: Pass) async throws -> Outcome {
        if pass.held.contains(item.path) { return Outcome() }
        guard writes else {
            // 只读的来源是对面的样子，少了就补回来。
            try ledger.forget(item.path)
            return try await take(item, file, pass)
        }
        if pass.isHolding || pass.isPausing { return Outcome(isWaiting: true) }
        var version = file.version
        if isTaking, (!base.version.same(as: version) || !base.version.isSettled) {
            if remote.isExact { try await checkRoom(file.path) }
            let theirs: Data
            (theirs, version) = try await fetch(item, file, pass)
            let hash = Folder.version(theirs)
            guard hash == base.hash || pass.sent[item.path]?.contains(where: { $0.mine == hash }) == true else {
                try waitForRest(file.path, try ledger.text(base.hash), theirs, version, pass)
                try await land(theirs, file)
                try ledger.agree(.init(path: item.path, there: file.path, hash: hash, version: version), text: text(theirs, of: file.path))
                journal?.add(.taken, item.path)
                return Outcome(pulled: [item.path], didWork: true)
            }
        }
        // 只看大小写也一样的：改名只改了大小写时，旧名字问起来还是“在”。
        guard try await !folder.run({ $0.has(item.path) }) else { throw Refused.changed }
        if let (now, why) = pass.kept[item.path] {
            // 新的那份还没轮到，等它推了再删。
            if why.isEmpty { return Outcome(isWaiting: true) }
            if !pass.holds(now) {
                throw Trouble(.other, "挪到了“\(now)”，那里不同步，对面原来那份还留着")
            }
            let whereKept = batch == nil ? "对面" : "仓库里"
            throw Trouble(.other, "挪到了“\(now)”，那里\(why)，\(whereKept)原来那份还留着")
        }
        let old = try ledger.text(base.hash), path = item.path
        // 上次去删也没有回音的，这一次没删，不等于那一次没删成。
        let isOld = pass.leaving.contains(path)
        if batch != nil {
            try await remote.remove(file.path, version, pass.traits)
            pass.tray.add(Staged(what: .init(path: path, there: file.path), intend: { [ledger, keep] in
                if let old { keep(path, old) }
                try ledger.leave(path)
            }, agree: { [ledger, journal] in
                try ledger.forget(path)
                journal?.add(.removed, path)
            }, undo: { [ledger] in if !isOld { try ledger.stay(path) } }))
            return Outcome(didWork: true)
        }
        if let old { keep(path, old) }
        try ledger.leave(item.path)
        do { try await remote.remove(file.path, version, pass.traits) } catch let refused as Refused {
            if !isOld { try ledger.stay(item.path) }
            throw refused
        }
        try ledger.forget(item.path)
        journal?.add(.removed, item.path)
        return Outcome(didWork: true)
    }

    // MARK: 并进来

    /// 把对面这一版并进本地，然后记成说好的。返回新的说好的，和本地现在的内容。
    private func absorb(
        _ item: Item, _ local: String, _ there: String, _ theirs: Data, _ version: RemoteVersion, _ pass: Pass, _ out: inout Outcome
    ) async throws -> (Ledger.Base, String?) {
        let hash = Folder.version(theirs), sent = pass.sent[item.path] ?? []
        let base = Ledger.Base(path: item.path, there: there, hash: hash, version: version)
        var local = (name: local, hash: item.hash)
        func isBack(_ one: Ledger.Sent) -> Bool {
            one.isHeard && pass.traits.protects(version) && item.base != nil && !sent.contains { $0.mine == item.base?.hash }
        }
        let isMine = hash == local.hash || hash == item.base?.hash || sent.contains { ($0.mine == hash && !isBack($0)) || isHalf($0, theirs, pass) }
        if !isMine {
            // 没有说好的那一版可比，就拿本地的比。
            let before = try item.base.flatMap { try ledger.text($0.hash) }
            try waitForRest(there, before == nil ? await folder.run { [local] in try $0.read(local.name) } : before, theirs, version, pass)
            local.hash = try await weave(item, local.name, .init(path: there, version: version), theirs, start(item, theirs, sent, pass), &out)
            out.didWork = true
        }
        let words = text(theirs, of: item.path), left = remaining(sent, version, pass)
        try mark { [ledger] in try ledger.agree(base, text: words, sent: left) }
        if !out.pulled.isEmpty { journal?.add(.taken, item.path) }
        for clash in out.clashes { journal?.add(.split, clash) }
        return (base, local.hash)
    }

    /// 断在半路的那一次，对面留下了前半截。原子替换的不会有一半：短了就是真的有人删了。
    func isHalf(_ sent: Ledger.Sent, _ theirs: Data, _ pass: Pass) -> Bool {
        guard !remote.isExact, pass.traits.mayTear, !sent.isHeard, let mine = try? ledger.text(sent.mine) else { return false }
        return mine.count > theirs.count && mine.starts(with: theirs)
    }

    /// 挡不住同时写的服务器上，还得继续盯着的那几次。
    func remaining(_ sent: [Ledger.Sent], _ version: RemoteVersion, _ pass: Pass) -> [Ledger.Sent] {
        let isGuarded = pass.traits.protects(version)
        return sent.compactMap { one in
            var one = one
            if one.isHeard { return isOver(one) ? nil : one }
            // 没有回音，也许写成了：从现在起也要防着被盖掉。
            if isGuarded { return nil }
            (one.isHeard, one.at) = (true, now())
            return one
        }
    }

    /// 写完够久了，和我同时写的早该写完了。
    private func isOver(_ sent: Ledger.Sent) -> Bool { sent.isHeard && now().timeIntervalSince(sent.at) >= Self.crossing }

    /// 合并从哪一版算起。
    private func start(_ item: Item, _ theirs: Data, _ sent: [Ledger.Sent], _ pass: Pass) throws -> Traces.Start {
        let new = words(theirs)
        func old(_ hash: String?) throws -> String? { try hash.map { try ledger.text($0).flatMap(words) } ?? "" }
        for (at, one) in sent.enumerated() where one.isHeard {
            // 看不懂的没法逐字比，宁可多留一份。
            guard let before = try old(one.before), let mine = try old(one.mine), let new else { return .overrun(one.before) }
            let missing = Traces.missing(before: before, mine: mine, theirs: new)
            let isStillWanted = try missing.keys.contains { line in
                try sent[(at + 1)...].allSatisfy { later in
                    guard let next = try old(later.mine) else { return true }
                    return next.contains(line)
                }
            }
            if isStillWanted { return .overrun(one.before) }
        }
        let unheard = sent.filter { !$0.isHeard }
        for one in unheard.reversed() {
            guard let before = try old(one.before), let mine = try old(one.mine), let new else { continue }
            // 可能只传了一半，又被别人接着改过：少掉的分不清是没传到还是被删了，要整篇都在才算写成了。
            if pass.traits.mayTear, !Traces.missing(before: "", mine: mine, theirs: new).isEmpty { continue }
            if Traces.landed(before: before, mine: mine, theirs: new) { return .agreed(one.mine) }
        }
        if !unheard.isEmpty, pass.traits.mayTear { return .unfinished(item.base?.hash) }
        return item.base.map { .agreed($0.hash) } ?? .nowhere
    }

    /// 合到一起，写进本地。合不上的，本地那份另存，原来的位置放对面的。返回本地现在的内容。
    private func weave(_ item: Item, _ local: String, _ file: RemoteFile, _ theirs: Data, _ start: Traces.Start, _ out: inout Outcome) async throws -> String {
        let mine = try await folder.run { try $0.read(local) }
        let hash = Folder.version(mine)
        var result = theirs
        if .agreed(hash) != start {
            if let both = try merged(item.path, mine, theirs, start) {
                result = both
            } else {
                out.clashes.append(try await setAside(local, mine, hash))
                out.again = [item.path]
            }
        }
        if result != mine {
            keep(item.path, mine)
            try await writing(file) { [result] in _ = try $0.write(result, to: local, expect: .version(hash)) }
            out.pulled.append(item.path)
        }
        return Folder.version(result)
    }

    private func merged(_ path: String, _ mine: Data, _ theirs: Data, _ start: Traces.Start) throws -> Data? {
        guard Paths.isDoc(path), max(mine.count, theirs.count) <= Ledger.mostText, let own = try? TextCodec.decode(mine),
              let their = try? TextCodec.decode(theirs)
        else { return nil }
        let before: String? = switch start {
        case let .agreed(hash): try ledger.text(hash).flatMap(words)
        case let .overrun(hash), let .unfinished(hash): try hash.map { try ledger.text($0).flatMap(words) } ?? ""
        case .nowhere: nil
        }
        // 起点本来该有，可是没留下原文，只能当各写各的。
        let from = before == nil ? .nowhere : start
        guard case let .merged(text) = Traces.merge(from, before: before, mine: own.text, theirs: their.text) else { return nil }
        return (try? TextCodec.encode(text, as: own.encoding)) ?? (try? TextCodec.encode(text, as: .utf8))
    }

    /// 本地这份原样存在旁边。断了重来时认出已经存过的，不存两份。
    private func setAside(_ local: String, _ mine: Data, _ hash: String) async throws -> String {
        let name = Library.clashName(for: local, device: device, date: now()), ext = Paths.ext(local)
        let goal = Paths.join(Paths.folder(local), ext.isEmpty ? name : "\(name).\(ext)")
        let original = Library.clashOriginal(of: local) ?? local
        return try await folder.run { folder in
            let ready = try folder.list().items.first { item in
                item.path != local && item.size == mine.count && Library.clashOriginal(of: item.path) == original
                    && (try? folder.read(item.path)) == mine
            }
            return try ready?.path ?? folder.add(mine, at: goal)
        }
    }

    /// 别的设备正传到一半，或者断在了半路。取了就会以为后半篇被删掉了，所以等一等。
    private func waitForRest(_ path: String, _ before: Data?, _ theirs: Data, _ version: RemoteVersion, _ pass: Pass) throws {
        guard !remote.isExact, pass.traits.mayTear || !writes, Paths.isDoc(path), Traces.looksCut(before: before, theirs: theirs) else { return }
        // 对面的钟可能快，那样永远显得刚写不久，所以也从第一次看见时算起。
        let first = suspects.first("\(path) \(Folder.version(theirs))", now())
        let written = version.modified ?? first
        if now().timeIntervalSince(first) < Self.halfSent, now().timeIntervalSince(written) < Self.halfSent {
            throw Trouble(.other, "对面那份像是只传了一半，等传完再取")
        }
    }

    // MARK: 文字

    /// 要留原文的才给。别的合不了，留着没用。
    func text(_ data: Data, of path: String) -> Data? { Paths.isDoc(path) && data.count <= Ledger.mostText ? data : nil }

    func words(_ data: Data) -> String? { try? TextCodec.decode(data).text }
}
