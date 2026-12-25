import Foundation

/// 写回去：写、删都带着版本，它自己核对。
extension Dropbox {
    private static let patience = 5

    static func pathKey(_ path: String) -> String { path.precomposedStringWithCanonicalMapping }

    func objection(_ path: String, _ size: Int) -> Trouble? {
        if atlas.find(path) == nil, let problem = Self.problem(path) {
            return Trouble(.invalidName, problem)
        }
        return nil
    }

    private func same(_ path: String, _ version: RemoteVersion) throws -> Thing {
        guard let thing = atlas.find(path), thing.isFile, let cTag = thing.cTag, cTag == version.tag else {
            throw Refused.changed
        }
        return thing
    }

    func write(_ data: Data, to path: String, over old: RemoteVersion?, _ traits: RemoteTraits) async throws -> RemoteVersion {
        let doing = "存“\(path)”"
        if let old {
            _ = try same(path, old)
        } else if let near = atlas.near(path) {
            if near.path.precomposedStringWithCanonicalMapping == path.precomposedStringWithCanonicalMapping, near.thing.isFile {
                throw Refused.changed
            }
            let msg = near.thing.isFile
                ? "和对面的“\(near.thing.name)”只差大小写，\(Self.label) 放不下两个"
                : "对面的“\(near.thing.name)”已经是别的东西了，放不进去"
            throw Refused.no(Trouble(.exists, msg))
        }
        return try await writing.run {
            let needsCheck = old == nil ? !traits.guards(nil) : !traits.guardsWrites
            if needsCheck {
                let now = try await self.get(path)
                if now?.cTag != old?.tag || (now != nil && !now!.isFile) { throw Refused.changed }
            }
            let mode = old == nil ? "\"add\"" : "{\".tag\":\"update\",\"update\":\(CloudJSON.quote(old!.tag!))}"
            let commit = "{\"path\":\(CloudJSON.quote(self.full(path), isPlain: true)),\"mode\":\(mode),\"autorename\":false,\"strict_conflict\":true,\"mute\":true}"
            let currentPieces = self.gate.withLock { self.pieces }
            let reply = data.count <= currentPieces.whole
                ? try await self.carry("upload", commit, data)
                : try await self.uploadLarge(data, commit: commit, path: path, doing: doing)
            if reply.status != 200 { throw Self.refusal(reply, doing) }
            let thing = try self.readItem(CloudJSON.read(reply.body))
            if thing.name.lowercased().precomposedStringWithCanonicalMapping != Paths.name(path).lowercased().precomposedStringWithCanonicalMapping {
                throw Trouble(.badServer, "\(doing)：\(Self.label) 存成了别的名字")
            }
            self.putWithAncestors(thing, path: path)
            return ContentHash.isOne(thing.hash) && ContentHash.of(data) != thing.hash ? .unknown : Self.version(of: thing)
        }
    }

    func putWithAncestors(_ thing: Thing, path: String) {
        var up = thing.up
        var folder = Paths.folder(path)
        while let currentUp = up, currentUp != atlas.root, atlas.folderAt(folder) == nil {
            atlas.put(Thing(id: currentUp, up: Self.above(currentUp), name: Paths.name(folder), kind: .folder))
            up = Self.above(currentUp)
            folder = Paths.folder(folder)
        }
        atlas.put(thing)
    }

    private func uploadLarge(_ data: Data, commit: String, path: String, doing: String) async throws -> HTTPReply {
        let hash = ContentHash.of(data)
        let key = Self.pathKey(path)
        let half: Half? = gate.withLock {
            guard let kept = halves.removeValue(forKey: key), kept.hash == hash else { return nil }
            return kept
        }
        let pieceSize = gate.withLock { pieces.piece }
        var session = half?.session
        var at = half?.at ?? 0
        var tries = 0

        func sendSlice(_ part: Data, isLast: Bool, sessionID: String?, offset: Int) async throws -> HTTPReply {
            guard let sessionID else {
                return try await carry("upload_session/start", "{\"close\":false}", part)
            }
            let cursor = "\"cursor\":{\"session_id\":\(CloudJSON.quote(sessionID, isPlain: true)),\"offset\":\(offset)}"
            return isLast
                ? try await carry("upload_session/finish", "{\(cursor),\"commit\":\(commit)}", part)
                : try await carry("upload_session/append_v2", "{\(cursor),\"close\":false}", part)
        }

        func correctOffset(_ reply: HTTPReply) -> Int? {
            guard reply.status == 409, let error = CloudJSON.maybe(reply.body)?.get("error") else { return nil }
            let offset = error.number("correct_offset") ?? error.get("lookup_failed")?.number("correct_offset")
            guard let offset else { return nil }
            return max(0, offset)
        }

        do {
            while true {
                let size = min(pieceSize, data.count - at)
                let isLast = session != nil && (at + size == data.count)
                let slice = data.subdata(in: at..<(at + size))
                let reply: HTTPReply
                do {
                    reply = try await sendSlice(slice, isLast: isLast, sessionID: session, offset: at)
                } catch let trouble as Trouble where trouble.isAway && !isLast && tries < Self.patience {
                    try await Caller.pause(tries)
                    tries += 1
                    continue
                }
                if reply.status >= 500 {
                    if isLast || tries >= Self.patience { throw Trouble.of(Self.refusal(reply, doing), doing) }
                    try await Caller.pause(tries)
                    tries += 1
                    continue
                }
                if session != nil, let right = correctOffset(reply), right > at, right <= data.count, tries < Self.patience {
                    tries += 1
                    at = right
                    continue
                }
                if isLast, !Self.tags(reply).contains("lookup_failed") { return reply }
                if session == nil {
                    if reply.status != 200 { return reply }
                    guard let newSession = try CloudJSON.read(reply.body).text("session_id") else { throw CloudJSON.broken }
                    session = newSession
                    at = size
                    continue
                }
                if reply.status == 200 {
                    at += size
                    continue
                }
                session = nil
                if reply.status == 409 { throw Trouble(.badServer, "\(doing)：没有传完，下次再传") }
                return reply
            }
        } catch let trouble as Trouble {
            if let session {
                let saved = Half(session: session, at: at, hash: hash)
                gate.withLock { halves[key] = saved }
            }
            throw trouble
        }
    }

    func remove(_ path: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws {
        let thing = try same(path, version)
        try await deleteFile(path, thing: thing, isGuarded: traits.guardsRemoval)
    }

    func deleteFile(_ path: String, thing: Thing, isGuarded: Bool) async throws {
        try await writing.run {
            if !isGuarded {
                if let now = try await self.get(path), now.cTag != thing.cTag { throw Refused.changed }
            }
            let reply = try await self.ask("delete_v2", "{\"path\":\(CloudJSON.quote(self.full(path))),\"parent_rev\":\(CloudJSON.quote(thing.cTag!))}")
            if !reply.isDone, !Self.tags(reply).contains("not_found") {
                throw Self.refusal(reply, "删“\(path)”")
            }
            if reply.isDone, try CloudJSON.read(reply.body).get("metadata") == nil {
                throw CloudJSON.broken
            }
            self.atlas.drop(thing.id)
        }
    }

    @discardableResult
    func move(_ from: String, to: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws -> RemoteVersion {
        let thing = try same(from, version)
        if let near = atlas.near(to), near.thing.id != thing.id { throw Refused.changed }
        let fromNorm = from.precomposedStringWithCanonicalMapping.lowercased()
        let toNorm = to.precomposedStringWithCanonicalMapping.lowercased()
        if fromNorm != toNorm {
            return try await shift(from: from, to: to, thing: thing, isSure: traits.guardsNewMove)
        }
        let aside = Paths.join(Paths.folder(from), Self.asidePrefix + Paths.name(to))
        _ = try await shift(from: from, to: aside, thing: thing, isSure: traits.guardsNewMove)
        guard let parked = atlas.find(aside) else { throw CloudJSON.broken }
        let now: RemoteVersion
        do {
            now = try await shift(from: aside, to: to, thing: parked, isSure: traits.guardsNewMove)
        } catch let refused as Refused {
            let trouble = refused.trouble
            throw Trouble(trouble.code, trouble.message, wait: trouble.wait)
        }
        return now.tag != nil && atlas.find(to)?.hash == thing.hash ? now : .unknown
    }

    func shift(from: String, to: String, thing: Thing, isSure: Bool) async throws -> RemoteVersion {
        try await writing.run {
            let doing = "给“\(from)”换名字"
            if !isSure, try await self.get(to) != nil { throw Refused.changed }
            let body = "{\"from_path\":\(CloudJSON.quote(self.full(from))),\"to_path\":\(CloudJSON.quote(self.full(to))),\"autorename\":false,\"allow_ownership_transfer\":false}"
            let reply = try await self.ask("move_v2", body)
            if Self.tags(reply).contains("not_found") { throw Refused.changed }
            if reply.status != 200 { throw Self.refusal(reply, doing) }
            guard let metadata = try CloudJSON.read(reply.body).get("metadata") else { throw CloudJSON.broken }
            let now = try self.readItem(metadata)
            self.atlas.drop(thing.id)
            self.putWithAncestors(now, path: to)
            return thing.hash != nil && now.hash == thing.hash ? Self.version(of: now) : .unknown
        }
    }

    // MARK: 试

    func probe(writing: Bool) async throws -> RemoteTraits {
        let seen = try await ask("list_folder", "{\"path\":\(CloudJSON.quote(origin.path)),\"recursive\":false,\"include_deleted\":false,\"limit\":1}")
        if Self.tags(seen).contains("not_found") { throw Self.lost() }
        if seen.status != 200 { throw Trouble.of(Self.refusal(seen, "打开这个文件夹"), "打开这个文件夹") }
        if !writing { return RemoteTraits() }
        return try await Answer.agreed(where: { $0.guardsWrites && $0.guardsRemoval && $0.guardsNewMove }) {
            let folder = OneDrive.trialPrefix + UUID().uuidString.replacing("-", with: "").lowercased()
            let cleanup = {
                _ = try? await self.ask("delete_v2", "{\"path\":\(CloudJSON.quote(self.full(folder)))}")
            }
            do {
                let traits = try await self.runTrial(folder, doing: "试着写一个文件")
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
        func isRefused(_ reply: HTTPReply) -> Bool { Self.tags(reply).contains("conflict") }
        func overMode(_ rev: String) -> String { "{\".tag\":\"update\",\"update\":\(CloudJSON.quote(rev))}" }
        func put(_ name: String, _ data: Data, _ mode: String) async throws -> HTTPReply {
            let arg = "{\"path\":\(CloudJSON.quote(full("\(folder)/\(name)"), isPlain: true)),\"mode\":\(mode),\"autorename\":false,\"strict_conflict\":true,\"mute\":true}"
            return try await carry("upload", arg, data)
        }
        func shiftTrial(_ name: String) async throws -> HTTPReply {
            try await ask("move_v2", "{\"from_path\":\(CloudJSON.quote(full("\(folder)/b.md"))),\"to_path\":\(CloudJSON.quote(full("\(folder)/\(name)"))),\"autorename\":false,\"allow_ownership_transfer\":false}")
        }

        let made = try await put("a.md", one, "\"add\"")
        if !made.isDone { throw Trouble.of(Self.refusal(made, doing), doing) }
        guard let old = try readItem(CloudJSON.read(made.body)).cTag else { throw Answer.unreadable }
        let isKept = isRefused(try await put("a.md", one, "\"add\""))
        let written = try await put("a.md", two, overMode(old))
        if !written.isDone { return RemoteTraits(tellsTag: true) }
        let firstHeld = isRefused(try await put("a.md", one, overMode(old)))
        let secondHeld = firstHeld ? isRefused(try await put("a.md", two, overMode(old))) : false
        let isHeld = firstHeld && secondHeld
        let stays = isRefused(try await ask("delete_v2", "{\"path\":\(CloudJSON.quote(full("\(folder)/a.md"))),\"parent_rev\":\(CloudJSON.quote(old))}"))
        let content = try await carry("download", "{\"path\":\(CloudJSON.quote(full("\(folder)/a.md"), isPlain: true))}", nil)
        let isWhole = content.isDone && content.body == two
        let other = try await put("b.md", one, "\"add\"")
        if !other.isDone { throw Trouble.of(Self.refusal(other, doing), doing) }
        let isTaken = isRefused(try await shiftTrial("a.md"))
        let canMove = (try await shiftTrial("c.md")).isDone
        let isSure = isKept && isHeld && stays && isWhole && isTaken
        return RemoteTraits(guardsWrites: isSure, guardsRemoval: isSure, canMove: canMove, guardsNewMove: isSure, tellsTag: true)
    }
}
