import Foundation

/// 列目录：第一次整夹列完，以后拿着标记只问变了什么。
extension Dropbox {
    private static let mostItems = 200_000

    func list() async throws -> RemoteListing {
        let before = Set(halfway.map { $0.thing.id })
        let marker = atlas.marker
        let existing = gate.withLock { () -> Walk? in
            if walk?.marker != marker { walk = nil }
            return walk
        }
        do {
            let startWalk = existing ?? Walk(marker: marker, isFresh: marker == nil, all: marker == nil ? [:] : atlas.things)
            if try await !see(startWalk) {
                _ = try await see(Walk(marker: atlas.marker, isFresh: true, all: [:]))
            }
            gate.withLock { walk = nil }
        } catch let trouble as Trouble where trouble.isAway || trouble.code == .busy {
            throw trouble
        } catch {
            gate.withLock { walk = nil }
            throw error
        }
        if gate.withLock({ canWrite }) { try await mend(before) }
        return listed()
    }

    private func listed() -> RemoteListing {
        var listing = RemoteListing(isWhole: true, isCaseBlind: true)
        for (path, thing) in atlas.all {
            if let aimName = Self.aim(thing) {
                listing.unseen[Paths.join(Paths.folder(path), aimName)] = "对面正在给它换名字"
            }
            if thing.isFolder || Skipped.hides(path: path) { continue }
            if thing.isFile, Paths.isSound(path) {
                listing.files.append(RemoteFile(path: path, version: Self.version(of: thing)))
            } else {
                listing.unseen[path] = thing.why ?? "“\(thing.name)”这个名字放不进文件夹"
            }
        }
        return listing
    }

    private func see(_ now: Walk) async throws -> Bool {
        let doing = "列目录"
        let isResumed = gate.withLock { () -> Bool in
            let resumed = (walk === now) && !now.asked.isEmpty
            walk = now
            return resumed
        }
        var isFirst = true
        while true {
            let reply: HTTPReply = if let cursor = now.next {
                try await ask("list_folder/continue", "{\"cursor\":\(CloudJSON.quote(cursor))}")
            } else {
                try await ask("list_folder", "{\"path\":\(CloudJSON.quote(origin.path)),\"recursive\":true,\"include_deleted\":false,\"limit\":2000}")
            }
            let tags = Self.tags(reply)
            if tags.contains("reset") {
                if now.isFresh, !isResumed { throw Trouble(.badServer, "\(Self.label) 的标记刚给就作废了") }
                return false
            }
            if tags.contains("not_found") { throw Self.lost() }
            if now.next != nil, isFirst, reply.status == 400 { return false }
            if reply.status != 200 { throw Trouble.of(Self.refusal(reply, doing), doing) }
            let page = try CloudJSON.read(reply.body)
            for entry in try page.list("entries") { try apply(entry, into: &now.all, isGone: &now.isGone) }
            guard let cursor = page.text("cursor"), let hasMore = page.flag("has_more") else {
                throw CloudJSON.broken
            }
            now.next = cursor
            if now.all.count > Self.mostItems { throw Trouble(.tooLarge, "这个文件夹里的文件太多") }
            if !hasMore {
                if now.isGone { throw Self.lost() }
                try atlas.settle(now.all.values, marker: cursor)
                return true
            }
            guard now.asked.insert(cursor).inserted else {
                throw Trouble(.badServer, "服务器给的文件列表翻不完")
            }
            isFirst = false
        }
    }

    private func apply(_ entry: CloudJSON, into all: inout [String: Thing], isGone: inout Bool) throws {
        guard let lower = entry.text("path_lower") else { throw CloudJSON.broken }
        let id = rest(lower)
        if id.isEmpty {
            isGone = entry.text(".tag") == "deleted"
            if isGone { all.removeAll() }
            return
        }
        func clear(_ thing: Thing) {
            guard thing.isFolder else { return }
            let inside = thing.id + "/"
            for key in Array(all.keys) where key.hasPrefix(inside) { all.removeValue(forKey: key) }
        }
        switch entry.text(".tag") {
        case "deleted"?:
            if let gone = all.removeValue(forKey: id) { clear(gone) }
            return
        case "folder"?:
            break
        case "file"?:
            if let old = all[id] { clear(old) }
        default:
            throw CloudJSON.broken
        }
        isGone = false
        all[id] = try readItem(entry)
        let shown = (entry.text("path_display") ?? "").split(separator: "/", omittingEmptySubsequences: false).map(String.init)
        var up = Self.above(id)
        var at = shown.count - 2
        while up != atlas.root, all[up] == nil {
            let folderName = (at > 0 && at < shown.count && !shown[at].isEmpty) ? shown[at] : Paths.name(up)
            all[up] = Thing(id: up, up: Self.above(up), name: folderName, kind: .folder)
            up = Self.above(up)
            at -= 1
        }
    }

    // MARK: 只改大小写：先挪到旁边，再挪回来

    private static func aim(_ thing: Thing) -> String? {
        guard thing.isFile, thing.name.hasPrefix(asidePrefix) else { return nil }
        let target = String(thing.name.dropFirst(asidePrefix.count))
        return target.isEmpty ? nil : target
    }

    private var halfway: [(path: String, thing: Thing)] {
        atlas.all.filter { Self.aim($0.thing) != nil }
    }

    private func mend(_ before: Set<String>) async throws {
        for (path, thing) in halfway where before.contains(thing.id) {
            do {
                try await finishHalfway(path, thing: thing)
            } catch is Refused {
            } catch let trouble as Trouble where !trouble.isAway && trouble.code != .busy && trouble.code != .badCredentials {
            }
        }
    }

    private func finishHalfway(_ path: String, thing: Thing) async throws {
        guard let targetName = Self.aim(thing) else { return }
        let goal = Paths.join(Paths.folder(path), targetName)
        if let there = atlas.near(goal), there.thing.isFile, ContentHash.isOne(thing.hash), there.thing.hash == thing.hash {
            try await deleteFile(path, thing: thing, isGuarded: true)
            return
        }
        let chosen = Paths.numbered(goal).first { atlas.near($0) == nil }!
        _ = try await shift(from: path, to: chosen, thing: thing, isSure: false)
    }
}
