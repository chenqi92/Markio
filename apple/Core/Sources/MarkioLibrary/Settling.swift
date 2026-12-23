import Foundation
import MarkioText

/// 处理单独一篇。
extension Engine {
    func settle(_ item: Item, _ pass: Pass) async throws -> Outcome {
        switch (item.base, item.local, item.remote) {
        case let (base?, local?, remote?): try await follow(item, base, local, remote, pass)
        case let (nil, local?, remote?): try await meet(item, local, remote, pass)
        case let (nil, local?, nil): try await offer(item.path, local, pass)
        case let (nil, nil, remote?): try await take(remote, pass)
        case let (base?, local?, nil): try await goneThere(item, base, local, pass)
        case let (base?, nil, remote?): try await goneHere(item, base, remote, pass)
        case (_, nil, nil):
            try forgetting(item.path)
        }
    }

    private func forgetting(_ path: String) throws -> Outcome {
        try ledger.forget(path)
        return Outcome()
    }

    /// 两边都在：先并入对面的，再写回去。
    private func follow(_ item: Item, _ old: Ledger.Base, _ local: String, _ remote: RemoteFile, _ pass: Pass) async throws -> Outcome {
        var (out, base, hash) = (Outcome(), old, item.hash)
        if !old.version.same(as: remote.version) || !old.version.isSettled || old.there != remote.path {
            let (theirs, version) = try await self.remote.read(remote.path, listed: remote.version)
            (base, hash) = try await absorb(item, local, remote.path, theirs, version, pass, &out)
        } else if let sent = pass.sent[item.path], sent.contains(where: isOver) {
            // 过了这么久还是我写的那一版，没有被谁盖掉。
            try ledger.agree(base, text: nil, sent: sent.filter { !isOver($0) })
        }
        guard writes, hash != base.hash else { return out }
        try await push(item.path, local, to: remote.path, over: base, pass)
        out.didWork = true
        return out
    }

    /// 本地的写过去。先记下打算写什么，没等到回音时才说得清成没成。
    private func push(_ path: String, _ local: String, to there: String, over base: Ledger.Base?, _ pass: Pass) async throws {
        let mine = try await folder.run { try $0.read(local) }
        let hash = Folder.version(mine)
        if hash == base?.hash { return }
        var sent = Ledger.Sent(path: path, before: base?.hash, mine: hash, at: now())
        try ledger.intend(sent, text: text(mine, of: path))
        let version: RemoteVersion
        do {
            version = try await remote.write(mine, to: there, over: base?.version, pass.traits)
        } catch let refused as Refused {
            try ledger.withdraw(sent)
            throw refused
        }
        (sent.isHeard, sent.at) = (true, now())
        // 对面挡得住同时写的，说写好就是写好了。挡不住的，过一会儿再看一眼才算。
        let isSure = pass.traits.guards(base?.version) && pass.traits.protects(version)
        let before = try ledger.sent(to: path)
        try ledger.agree(
            .init(path: path, there: there, hash: hash, version: version), text: text(mine, of: path),
            sent: isSure ? [] : before.filter(\.isHeard) + [sent])
    }

    /// 本地的新文件。
    private func offer(_ path: String, _ local: String, _ pass: Pass) async throws -> Outcome {
        guard writes else { return Outcome() }
        try await push(path, local, to: local.precomposedStringWithCanonicalMapping, over: nil, pass)
        return Outcome(didWork: true)
    }

    /// 对面的新文件。
    private func take(_ file: RemoteFile, _ pass: Pass) async throws -> Outcome {
        let (theirs, version) = try await remote.read(file.path, listed: file.version)
        let hash = Folder.version(theirs)
        let base = Ledger.Base(path: file.path, there: file.path, hash: hash, version: version)
        if let sent = pass.sent[file.path], sent.contains(where: { $0.mine == hash }) {
            // 是我传上去的，没等到回音，后来本地又删了或改了名。记下来，下一趟按删除处理。
            try ledger.agree(base, text: text(theirs, of: file.path))
            return Outcome(again: [file.path])
        }
        try waitForRest(file.path, nil, theirs, version, pass)
        try await land(theirs, file.path)
        try ledger.agree(base, text: text(theirs, of: file.path))
        return Outcome(pulled: [file.path], didWork: true)
    }

    /// 对面的放到本地，那里该是空的。
    private func land(_ theirs: Data, _ path: String) async throws {
        try await folder.run { folder in
            do { try folder.write(theirs, to: path, expect: .absent) } catch let error as Folder.Changed {
                // 不分大小写的磁盘上，`Tea.md` 和 `tea.md` 只放得下一个。
                guard folder.has(path) || folder.item(path) == nil else {
                    throw Trouble(.exists, "和另一个文件只差大小写，这台设备上放不下")
                }
                throw error
            }
        }
    }

    /// 两边各有一个同名的，没有说好过。
    private func meet(_ item: Item, _ local: String, _ file: RemoteFile, _ pass: Pass) async throws -> Outcome {
        var out = Outcome()
        let (theirs, version) = try await remote.read(file.path, listed: file.version)
        _ = try await absorb(item, local, file.path, theirs, version, pass, &out)
        // 登记好了，合出来的下一趟再写过去。
        if out.didWork { out.again = [item.path] }
        return out
    }

    /// 对面删了。本地没动过就跟着删，动过的重新传上去。
    private func goneThere(_ item: Item, _ base: Ledger.Base, _ local: String, _ pass: Pass) async throws -> Outcome {
        // 刚写过去就不见了，多半是删的人没看见我写的。
        let isUntouched = item.hash == base.hash && pass.sent[item.path] == nil
        if !isUntouched {
            guard writes else { return Outcome() }
            try ledger.forget(item.path)
            return try await offer(item.path, local, pass)
        }
        if pass.held.contains(item.path) { return Outcome() }
        guard try await remote.look(base.there) == nil else { throw Refused.changed }
        // 先忘掉再扔。反过来的话断在中间，后来同名的新文件会被当成是从这一篇改出来的。
        try ledger.forget(item.path)
        try await folder.run { folder in
            try folder.trash(local, version: base.hash)
            folder.tidy(Paths.folder(local))
        }
        return Outcome(pulled: [item.path], didWork: true)
    }

    /// 本地删了。对面没动过就跟着删，动过的拿回来。
    private func goneHere(_ item: Item, _ base: Ledger.Base, _ file: RemoteFile, _ pass: Pass) async throws -> Outcome {
        if pass.held.contains(item.path) { return Outcome() }
        guard writes else {
            // 只读的来源是对面的样子，少了就补回来。
            try ledger.forget(item.path)
            return try await take(file, pass)
        }
        var version = file.version
        if !base.version.same(as: version) || !base.version.isSettled {
            let theirs: Data
            (theirs, version) = try await remote.read(file.path, listed: file.version)
            let hash = Folder.version(theirs)
            guard hash == base.hash || pass.sent[item.path]?.contains(where: { $0.mine == hash }) == true else {
                try waitForRest(file.path, try ledger.text(base.hash), theirs, version, pass)
                try await land(theirs, file.path)
                try ledger.agree(.init(path: item.path, there: file.path, hash: hash, version: version), text: text(theirs, of: file.path))
                return Outcome(pulled: [item.path], didWork: true)
            }
        }
        // 只看大小写也一样的：改名只改了大小写时，旧名字问起来还是“在”。
        guard try await !folder.run({ $0.has(item.path) }) else { throw Refused.changed }
        if let old = try ledger.text(base.hash) { keep(item.path, old) }
        try ledger.leave(item.path)
        do { try await remote.remove(file.path, version, pass.traits) } catch let refused as Refused {
            try ledger.stay(item.path)
            throw refused
        }
        try ledger.forget(item.path)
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
        let isMine = hash == local.hash || hash == item.base?.hash || sent.contains { $0.mine == hash || isHalf($0, theirs) }
        if !isMine {
            // 没有说好的那一版可比，就拿本地的比。
            let before = try item.base.flatMap { try ledger.text($0.hash) }
            try waitForRest(there, before == nil ? await folder.run { [local] in try $0.read(local.name) } : before, theirs, version, pass)
            local.hash = try await weave(item, local.name, theirs, start(item, theirs, sent, pass), &out)
            out.didWork = true
        }
        try ledger.agree(base, text: text(theirs, of: item.path), sent: remaining(sent, version, pass))
        return (base, local.hash)
    }

    /// 断在半路的那一次，对面留下了前半截。
    private func isHalf(_ sent: Ledger.Sent, _ theirs: Data) -> Bool {
        guard !sent.isHeard, let mine = try? ledger.text(sent.mine) else { return false }
        return mine.count > theirs.count && mine.starts(with: theirs)
    }

    /// 挡不住同时写的服务器上，还得继续盯着的那几次。
    private func remaining(_ sent: [Ledger.Sent], _ version: RemoteVersion, _ pass: Pass) -> [Ledger.Sent] {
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
        for one in sent where one.isHeard {
            // 看不懂的没法逐字比，宁可多留一份。
            guard let before = try old(one.before), let mine = try old(one.mine), let new else { return .overrun(one.before) }
            if !Traces.missing(before: before, mine: mine, theirs: new).isEmpty { return .overrun(one.before) }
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
    private func weave(_ item: Item, _ local: String, _ theirs: Data, _ start: Traces.Start, _ out: inout Outcome) async throws -> String {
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
            try await folder.run { [result] in _ = try $0.write(result, to: local, expect: .version(hash)) }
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
        guard pass.traits.mayTear || !writes, Paths.isDoc(path), Traces.looksCut(before: before, theirs: theirs) else { return }
        // 对面的钟可能快，那样永远显得刚写不久，所以也从第一次看见时算起。
        let first = suspects.first("\(path) \(Folder.version(theirs))", now())
        let written = version.modified ?? first
        if now().timeIntervalSince(first) < Self.halfSent, now().timeIntervalSince(written) < Self.halfSent {
            throw Trouble(.other, "对面那份像是只传了一半，等传完再取")
        }
    }

    // MARK: 文字

    /// 要留原文的才给。别的合不了，留着没用。
    private func text(_ data: Data, of path: String) -> Data? { Paths.isDoc(path) && data.count <= Ledger.mostText ? data : nil }

    private func words(_ data: Data) -> String? { try? TextCodec.decode(data).text }
}
