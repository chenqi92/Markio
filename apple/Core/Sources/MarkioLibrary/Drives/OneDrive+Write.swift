import Foundation

/// 一次只让一个人进来的门，等待时支持协程取消。
actor AsyncGate {
    private var isBusy = false
    private var waiters: [(id: UUID, resume: CheckedContinuation<Void, any Error>)] = []

    func run<T: Sendable>(_ work: @Sendable () async throws -> T) async throws -> T {
        try await acquire()
        defer { release() }
        return try await work()
    }

    private func acquire() async throws {
        try Task.checkCancellation()
        if !isBusy {
            isBusy = true
            return
        }
        let id = UUID()
        try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { (cont: CheckedContinuation<Void, any Error>) in
                if Task.isCancelled {
                    cont.resume(throwing: CancellationError())
                } else if !isBusy {
                    isBusy = true
                    cont.resume()
                } else {
                    waiters.append((id, cont))
                }
            }
        } onCancel: {
            Task { await self.cancel(id) }
        }
    }

    private func cancel(_ id: UUID) {
        if let index = waiters.firstIndex(where: { $0.id == id }) {
            let entry = waiters.remove(at: index)
            entry.resume.resume(throwing: CancellationError())
        }
    }

    private func release() {
        if waiters.isEmpty {
            isBusy = false
        } else {
            let next = waiters.removeFirst()
            next.resume.resume()
        }
    }
}

/// 写回去：样样带着版本，对面已经不是那一版就不收。
extension OneDrive {
    private static let patience = 5
    private static let keepQuery = "?@microsoft.graph.conflictBehavior=fail"
    private static let freshSession = "{\"item\":{\"@microsoft.graph.conflictBehavior\":\"fail\"}}"
    private static let overSession = "{\"item\":{\"@microsoft.graph.conflictBehavior\":\"replace\"}}"

    func objection(_ path: String, _ size: Int) -> Trouble? {
        let atlas = currentAtlas
        if atlas.find(path) != nil { return nil }
        let currentOrigin = gate.withLock { origin }
        let top = path.split(separator: "/", maxSplits: 1, omittingEmptySubsequences: false).first.map(String.init) ?? ""
        if let problem = OneDriveNames.problem(path, above: currentOrigin.path, isThere: !top.isEmpty && atlas.folderAt(top) != nil) {
            return Trouble(.invalidName, problem)
        }
        if gate.withLock({ strayed.contains(Self.pathKey(path)) }) {
            return Trouble(.badServer, "\(Self.label) 把“\(Paths.name(path))”存到了别处，换个名字再传")
        }
        return nil
    }

    func write(_ data: Data, to path: String, over old: RemoteVersion?, _ traits: RemoteTraits) async throws -> RemoteVersion {
        guard let old else {
            return try await create(data, path: path, isSure: traits.guards(nil))
        }
        let thing = try same(path, old)
        if data.isEmpty {
            try await remove(path, old, traits)
            do {
                return try await create(data, path: path, isSure: traits.guards(nil))
            } catch let refused as Refused {
                let trouble = refused.trouble
                throw Trouble(trouble.code, trouble.message, wait: trouble.wait)
            }
        }
        let doing = "存“\(path)”"
        var reply = try await resumed(path, data: data, over: traits.guardsWrites ? old.tag : nil, doing: doing)
        if reply == nil {
            let opened = try await guarded(thing, isSure: traits.guardsWrites, doing: doing) { tag in
                try await self.ask("POST", "\(Self.item(thing.id))/createUploadSession", body: Self.overSession, tag: tag)
            }
            if opened.status == 404 { throw Refused.changed }
            if !opened.isDone { throw Self.refusal(opened, doing) }
            reply = try await upload(try Self.lift(opened), data: data, path: path, over: old.tag, at: 0, doing: doing)
        }
        return try taken(reply!, data: data, up: thing.up, name: thing.name, path: path, doing: doing, id: thing.id)
    }

    private func same(_ path: String, _ version: RemoteVersion) throws -> Thing {
        guard let thing = currentAtlas.find(path), thing.isFile, let tag = thing.tag, tag == version.tag else {
            throw Refused.changed
        }
        return thing
    }

    private func create(_ data: Data, path: String, isSure: Bool) async throws -> RemoteVersion {
        let doing = "存“\(path)”", name = Paths.name(path)
        let atlas = currentAtlas
        if let near = atlas.near(path) {
            if near.path.precomposedStringWithCanonicalMapping == path.precomposedStringWithCanonicalMapping, near.thing.isFile {
                throw Refused.changed
            }
            let msg = near.thing.isFile
                ? "和对面的“\(near.thing.name)”只差大小写，\(Self.label) 放不下两个"
                : "对面的“\(near.thing.name)”已经是别的东西了，放不进去"
            throw Refused.no(Trouble(.exists, msg))
        }
        let folder = try await enter(Paths.folder(path))
        if !isSure, try await get(Self.item(folder, name), doing) != nil { throw Refused.changed }
        let currentPiece = gate.withLock { piece }
        let reply: HTTPReply
        if data.count <= currentPiece {
            reply = try await caller.ask(HTTPRequest(
                method: "PUT",
                url: try url("\(Self.item(folder, name)):/content\(Self.keepQuery)"),
                headers: ["Content-Type": "application/octet-stream"],
                body: data
            ))
        } else if let cont = try await resumed(path, data: data, over: isSure ? folder : nil, doing: doing) {
            reply = cont
        } else {
            let opened = try await ask("POST", "\(Self.item(folder, name)):/createUploadSession", body: Self.freshSession)
            if opened.status == 404 { throw Refused.changed }
            reply = opened.isDone ? try await upload(Self.lift(opened), data: data, path: path, over: folder, at: 0, doing: doing) : opened
        }
        if reply.status == 404 { throw Refused.changed }
        return try taken(reply, data: data, up: folder, name: name, path: path, doing: doing)
    }

    private func taken(_ reply: HTTPReply, data: Data, up: String?, name: String, path: String, doing: String, id: String? = nil) throws -> RemoteVersion {
        guard reply.status == 200 || reply.status == 201 else { throw Self.refusal(reply, doing) }
        var thing = try readItem(CloudJSON.read(reply.body))
        let isPlaced = Self.isIn(thing, up) && thing.name.precomposedStringWithCanonicalMapping == name.precomposedStringWithCanonicalMapping
        guard thing.isFile, (id == nil ? isPlaced : thing.id == id) else {
            if id == nil { _ = gate.withLock { strayed.insert(Self.pathKey(path)) } }
            throw Trouble(.badServer, "\(doing)：\(Self.label) 存到别处去了")
        }
        if thing.up == nil { thing.up = up }
        let atlas = currentAtlas
        atlas.put(thing)
        if !isPlaced, !atlas.holds(thing.id) {
            throw Trouble(.other, "\(doing)：它刚被挪到别处去了，下次再传")
        }
        let isOther = thing.hash == nil
            ? (thing.size >= 0 && thing.size != data.count)
            : (QuickXor.isOne(thing.hash) && QuickXor.of(data) != thing.hash)
        return isOther ? .unknown : Self.version(of: thing)
    }

    private static func lift(_ opened: HTTPReply) throws -> URL {
        guard let text = try CloudJSON.read(opened.body).text("uploadUrl"),
              let url = percentExact(text)
        else { throw CloudJSON.broken }
        return url
    }

    private func resumed(_ path: String, data: Data, over: String?, doing: String) async throws -> HTTPReply? {
        let key = Self.pathKey(path)
        guard let half = gate.withLock({ halves.removeValue(forKey: key) }),
              let over,
              half.over == over,
              half.hash == Folder.version(data)
        else { return nil }
        do {
            guard let at = try await nextOffset(half.url, size: data.count) else { return nil }
            return try await upload(half.url, data: data, path: path, over: over, at: at, doing: doing)
        } catch let trouble as Trouble where trouble.isAway || trouble.code == .busy {
            gate.withLock { if halves[key] == nil { halves[key] = half } }
            throw trouble
        }
    }

    private func nextOffset(_ url: URL, size: Int) async throws -> Int? {
        let reply = try await caller.bare(HTTPRequest(method: "GET", url: url))
        guard reply.isDone,
              let ranges = try? CloudJSON.read(reply.body).array("nextExpectedRanges"),
              let first = ranges.first as? String,
              let startText = first.split(separator: "-").first,
              let from = Int(startText),
              from >= 0, from < size
        else { return nil }
        return from
    }

    private func sendSlice(_ url: URL, part: Data, at: Int, all: Int) async throws -> HTTPReply {
        try await caller.bare(HTTPRequest(
            method: "PUT",
            url: url,
            headers: [
                "Content-Range": "bytes \(at)-\(at + part.count - 1)/\(all)",
                "Content-Type": "application/octet-stream",
            ],
            body: part
        ))
    }

    private func upload(_ url: URL, data: Data, path: String, over: String?, at start: Int, doing: String) async throws -> HTTPReply {
        var at = start, tries = 0, isGone = false
        let currentPiece = gate.withLock { piece }
        func unfinished() -> Trouble {
            isGone = true
            return Trouble(.badServer, "\(doing)：没有传完，下次再传")
        }
        do {
            while true {
                let size = min(currentPiece, data.count - at)
                let isLast = at + size == data.count
                var reply: HTTPReply?
                var why: Trouble?
                do {
                    let slice = size == data.count ? data : data.subdata(in: at..<(at + size))
                    let got = try await sendSlice(url, part: slice, at: at, all: data.count)
                    reply = got
                    if got.status >= 500, got.status != 507 {
                        why = Trouble.of(Self.refusal(got, doing), doing)
                    }
                } catch let trouble as Trouble where trouble.isAway {
                    why = trouble
                }
                if let why {
                    if isLast || tries >= Self.patience { throw why }
                    try await Caller.pause(tries)
                    tries += 1
                    guard let resumedAt = try await nextOffset(url, size: data.count) else { throw unfinished() }
                    at = resumedAt
                    continue
                }
                let got = reply!
                if got.status == 202, !isLast {
                    at += size
                    continue
                }
                if got.status == 416, tries < Self.patience {
                    tries += 1
                    if let next = try await nextOffset(url, size: data.count), next != at {
                        at = next
                        continue
                    }
                }
                if got.status == 401 || got.status == 404 { throw unfinished() }
                if got.isDone, got.status == 202 { throw CloudJSON.broken }
                return got
            }
        } catch let trouble as Trouble {
            if data.count > currentPiece, !isGone {
                let key = Self.pathKey(path)
                let half = Half(url: url, hash: Folder.version(data), over: over)
                gate.withLock { halves[key] = half }
            }
            throw trouble
        }
    }

    private func guarded(
        _ thing: Thing,
        isSure: Bool,
        doing: String,
        isWhole: Bool = false,
        work: (String?) async throws -> HTTPReply
    ) async throws -> HTTPReply {
        func pick(_ one: Thing) -> String? { isWhole ? (one.eTag ?? one.cTag) : one.tag }
        func nowTag() async throws -> String? {
            let now = try await get(Self.item(thing.id), doing)
            if Self.isStill(thing, now) { return pick(now!) }
            if var now {
                if now.up == nil { now.up = thing.up }
                currentAtlas.put(now)
            }
            throw Refused.changed
        }
        var tag = isSure ? pick(thing) : try await nowTag()
        var reply = try await work(tag)
        if reply.status != 412 { return reply }
        tag = try await nowTag()
        reply = try await work(tag)
        if reply.status != 412 { return reply }
        if isWhole, isSure, let steady = thing.cTag, steady != tag {
            _ = try await nowTag()
            reply = try await work(steady)
            if reply.status != 412 { return reply }
        }
        if isSure { throw Refused.changed }
        guard try await nowTag() == tag else { throw Refused.changed }
        return try await work(nil)
    }

    private static func isStill(_ thing: Thing, _ now: Thing?) -> Bool {
        guard let now, now.isFile, isIn(now, thing.up), now.name == thing.name else { return false }
        if let a = thing.cTag, let b = now.cTag { return a == b }
        if let a = thing.eTag, let b = now.eTag, a == b { return true }
        return !Paths.isDoc(thing.name) && QuickXor.isOne(thing.hash) && thing.hash == now.hash && thing.size == now.size
    }

    func remove(_ path: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws {
        let thing = try same(path, version)
        let doing = "删“\(path)”"
        let atlas = currentAtlas
        if !traits.guardsRemoval, try await get(Self.item(thing.id), doing) == nil {
            atlas.drop(thing.id)
            return
        }
        let reply = try await guarded(thing, isSure: traits.guardsRemoval, doing: doing, isWhole: true) { tag in
            try await self.ask("DELETE", Self.item(thing.id), tag: tag)
        }
        if !reply.isDone, reply.status != 404 { throw Self.refusal(reply, doing) }
        if reply.isDone, !reply.body.isEmpty { throw CloudJSON.broken }
        atlas.drop(thing.id)
    }

    @discardableResult
    func move(_ from: String, to: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws -> RemoteVersion {
        let thing = try same(from, version)
        let doing = "给“\(from)”换名字"
        let atlas = currentAtlas
        if let near = atlas.near(to), near.thing.id != thing.id { throw Refused.changed }
        let folder = try await enter(Paths.folder(to))
        let name = Paths.name(to)
        let body = "{\"parentReference\":{\"id\":\(CloudJSON.quote(folder))},\"name\":\(CloudJSON.quote(name))}"
        if !traits.guardsNewMove, let there = try await get(Self.item(folder, name), doing), there.id != thing.id {
            throw Refused.changed
        }
        let reply = try await guarded(thing, isSure: traits.guardsWrites, doing: doing, isWhole: true) { tag in
            try await self.ask("PATCH", Self.item(thing.id) + Self.keepQuery, body: body, tag: tag)
        }
        if reply.status == 404 { throw Refused.changed }
        if !reply.isDone { throw Self.refusal(reply, doing) }
        var now = try readItem(CloudJSON.read(reply.body))
        guard now.id == thing.id, Self.isIn(now, folder), now.name.precomposedStringWithCanonicalMapping == name.precomposedStringWithCanonicalMapping else {
            throw Trouble(.badServer, "\(doing)：\(Self.label) 换成了别的名字")
        }
        now.up = folder
        if now.cTag == nil { now.cTag = thing.cTag }
        atlas.put(now)
        return thing.cTag != nil && now.cTag == thing.cTag ? Self.version(of: now) : .unknown
    }

    private func enter(_ path: String) async throws -> String {
        if let ready = currentAtlas.folderAt(path) { return ready }
        return try await making.run { try await self.makeFolderChain(path) }
    }

    private func makeFolderChain(_ folder: String) async throws -> String {
        let atlas = currentAtlas
        if let known = atlas.folderAt(folder) { return known }
        func taken(_ p: String) -> Refused { Refused.no(Trouble(.exists, "对面的“\(Paths.name(p))”已经是别的东西了，放不进去")) }
        if atlas.near(folder) != nil { throw taken(folder) }
        let up = try await makeFolderChain(Paths.folder(folder))
        let name = Paths.name(folder)
        let doing = "新建文件夹“\(folder)”"
        let reply = try await ask("POST", "\(Self.item(up))/children", body: Self.folderBody(name))
        if reply.status == 404 { throw Refused.changed }
        if reply.status == 409 {
            guard let there = try await get(Self.item(up, name), doing) else { throw Refused.changed }
            guard there.isFolder else { throw taken(folder) }
            return there.id
        }
        if !reply.isDone { throw Self.refusal(reply, doing) }
        var made = try readItem(CloudJSON.read(reply.body))
        guard made.isFolder, Self.isIn(made, up), made.name.precomposedStringWithCanonicalMapping == name.precomposedStringWithCanonicalMapping else {
            throw Trouble(.badServer, "\(doing)：\(Self.label) 建到别处去了")
        }
        made.up = up
        atlas.put(made)
        return made.id
    }

    // MARK: 试

    func probe(writing: Bool) async throws -> RemoteTraits {
        let current = gate.withLock { origin }
        guard let place = try await get(current.id.isEmpty ? "/root" : Self.item(current.id), "打开这个文件夹"),
              place.isFolder
        else { throw Self.lost() }
        if current.id.isEmpty {
            let newAtlas = Atlas(place.id)
            let savedLedger = gate.withLock { () -> Ledger? in
                origin.id = place.id
                atlas = newAtlas
                return ledger
            }
            if let savedLedger { try newAtlas.use(savedLedger) }
        }
        if !writing { return RemoteTraits() }
        let rootID = gate.withLock { origin.id }
        return try await Answer.agreed(where: { $0.guardsWrites && $0.guardsRemoval && $0.guardsNewMove }) {
            let doing = "试着写一个文件"
            let folderName = Self.trialPrefix + UUID().uuidString.replacing("-", with: "").lowercased()
            let reply = try await self.ask("POST", "\(Self.item(rootID))/children", body: Self.folderBody(folderName))
            if !reply.isDone { throw Trouble.of(Self.refusal(reply, doing), doing) }
            let trialFolder = try self.readItem(CloudJSON.read(reply.body)).id
            let cleanup = {
                _ = try? await self.ask("DELETE", Self.item(trialFolder))
            }
            do {
                let traits = try await self.runTrial(trialFolder, doing: doing)
                await cleanup()
                return traits
            } catch {
                await cleanup()
                throw error
            }
        }
    }

    private func runTrial(_ folder: String, doing: String) async throws -> RemoteTraits {
        let one = Data("1".utf8), two = Data("22".utf8)
        func putNew(_ name: String, keep: Bool = true) async throws -> HTTPReply {
            try await caller.ask(HTTPRequest(
                method: "PUT",
                url: try url("\(Self.item(folder, name)):/content\(keep ? Self.keepQuery : "")"),
                headers: ["Content-Type": "application/octet-stream"],
                body: keep ? one : (one + two)
            ))
        }
        func openSession(_ thing: Thing, _ tag: String) async throws -> HTTPReply {
            try await ask("POST", "\(Self.item(thing.id))/createUploadSession", body: Self.overSession, tag: tag)
        }
        func rename(_ thing: Thing, _ name: String) async throws -> HTTPReply {
            try await ask("PATCH", Self.item(thing.id) + Self.keepQuery, body: "{\"parentReference\":{\"id\":\(CloudJSON.quote(folder))},\"name\":\(CloudJSON.quote(name))}")
        }

        let made = try await putNew("a.md")
        if made.status != 201 { throw Trouble.of(Self.refusal(made, doing), doing) }
        let first = try readItem(CloudJSON.read(made.body))
        guard Self.isIn(first, folder), first.name == "a.md", let firstTag = first.tag else { throw Answer.unreadable }
        let isKept = try await putNew("a.md").status == 409
        var early = try await openSession(first, firstTag)
        if early.status == 412, let again = try await get(Self.item(first.id), doing), let againTag = again.tag {
            early = try await openSession(first, againTag)
        }
        if !early.isDone { return RemoteTraits(tellsTag: true) }
        let written = try await putNew("a.md", keep: false)
        if !written.isDone { throw Trouble.of(Self.refusal(written, doing), doing) }
        let between = try readItem(CloudJSON.read(written.body))
        let isLate = Answer(try await sendSlice(Self.lift(early), part: one, at: 0, all: one.count)) == .refused
        let tag: String
        if isLate, let bTag = between.tag {
            tag = bTag
        } else if let fetched = try await get(Self.item(first.id), doing)?.tag {
            tag = fetched
        } else {
            throw Answer.unreadable
        }
        let opened = try await openSession(first, tag)
        if !opened.isDone { return RemoteTraits(tellsTag: true) }
        let put = try await sendSlice(Self.lift(opened), part: two, at: 0, all: two.count)
        if put.status == 409 || put.status == 412 {
            throw Trouble(.badServer, "\(Self.label) 不让换掉已经有的文件（\(put.status)）")
        }
        if put.status != 200 && put.status != 201 { throw Trouble.of(Self.refusal(put, doing), doing) }
        let second = try readItem(CloudJSON.read(put.body))
        let isHeld = if isLate, second.tag != firstTag {
            (try await openSession(first, firstTag)).status == 412
        } else {
            false
        }
        let stays = (try await ask("DELETE", Self.item(first.id), tag: firstTag)).status == 412
        let content = try await caller.fetch(HTTPRequest(method: "GET", url: try url("\(Self.item(first.id))/content")))
        let isWhole = content.isDone && content.body == two
        let other = try await putNew("b.md")
        if !other.isDone { throw Trouble.of(Self.refusal(other, doing), doing) }
        let third = try readItem(CloudJSON.read(other.body))
        let isTaken = (try await rename(third, "a.md")).status == 409
        let canMove = (try await rename(third, "c.md")).isDone
        let isSure = isKept && isHeld && stays && isWhole && isTaken
        return RemoteTraits(guardsWrites: isSure, guardsRemoval: isSure, canMove: canMove, guardsNewMove: isSure, tellsTag: true)
    }
}
