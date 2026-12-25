import Foundation

/// 列目录：第一次把整个盘问完，以后只问变了什么。
extension OneDrive {
    private static let deltaLines = "/root/delta"
    private static let mostItems = 200_000

    private struct Outdated: Error { let next: URL? }

    func list() async throws -> RemoteListing {
        gate.withLock { missing.removeAll() }
        let atlas = currentAtlas
        let marker = atlas.marker
        let since = marker.flatMap(percentExact)
        var active = gate.withLock { () -> Walk? in
            if walk?.marker != marker { walk = nil }
            return walk
        }
        if active == nil {
            let fresh = Walk(marker: marker, isFresh: since == nil, next: try since ?? url(Self.deltaLines))
            gate.withLock { walk = fresh }
            active = fresh
        }
        for turn in 0..<3 {
            do {
                try await see(active!, atlas: atlas)
                gate.withLock { walk = nil }
                return listed(atlas)
            } catch let outdated as Outdated {
                let nextURL: URL
                if turn == 0, let suggested = outdated.next, caller.isOurs(suggested) {
                    nextURL = suggested
                } else {
                    nextURL = try url(Self.deltaLines)
                }
                let fresh = Walk(marker: atlas.marker, isFresh: true, next: nextURL)
                gate.withLock { walk = fresh }
                active = fresh
            } catch let trouble as Trouble where trouble.code == .busy || trouble.code == .offline || trouble.code == .slow {
                throw trouble
            } catch {
                gate.withLock { walk = nil }
                throw error
            }
        }
        gate.withLock { walk = nil }
        throw Trouble(.badServer, "\(Self.label) 的文件列表列到一半就作废了，下次再列")
    }

    private func listed(_ atlas: Atlas) -> RemoteListing {
        var listing = RemoteListing(isWhole: true, isCaseBlind: true)
        for (path, thing) in atlas.all {
            if thing.isFolder || Skipped.hides(path: path) { continue }
            if thing.isFile, Paths.isSound(path) {
                listing.files.append(RemoteFile(path: path, version: Self.version(of: thing)))
            } else {
                listing.unseen[path] = thing.why ?? "“\(thing.name)”这个名字放不进文件夹"
            }
        }
        return listing
    }

    private func see(_ now: Walk, atlas: Atlas) async throws {
        var isSaved = !now.isFresh || !now.asked.isEmpty
        while let next = now.next {
            let reply = try await caller.ask(HTTPRequest(method: "GET", url: next))
            if reply.status == 410 || (isSaved && (reply.status == 400 || reply.status == 404)) {
                throw Outdated(next: reply.headers["location"].flatMap(percentExact))
            }
            if reply.status != 200 {
                throw Trouble.of(Self.refusal(reply, "列目录"), "列目录")
            }
            let page = try CloudJSON.read(reply.body)
            var fresh = [Thing]()
            for item in try page.list("value") {
                guard let rawID = item.text("id") else { throw CloudJSON.broken }
                let id = own(rawID)
                if !now.seen.keys.contains(id) { now.order.append(id) }
                if item.get("deleted") == nil {
                    let parsed = try readItem(item)
                    now.seen[id] = .some(parsed)
                    fresh.append(parsed)
                } else {
                    now.seen[id] = .some(nil)
                }
            }
            if now.isFresh { forget(fresh, seen: &now.seen, away: &now.away, root: atlas.root) }
            now.asked.insert(next.absoluteString)
            if let more = page.text("@odata.nextLink") {
                guard let moreURL = percentExact(more) else { throw CloudJSON.broken }
                if now.asked.contains(moreURL.absoluteString) {
                    throw Trouble(.badServer, "服务器给的文件列表翻不完")
                }
                now.next = moreURL
            } else if let delta = page.text("@odata.deltaLink") {
                now.last = delta
                now.next = nil
            } else {
                throw CloudJSON.broken
            }
            isSaved = false
        }
        guard let lastText = now.last, let lastURL = percentExact(lastText), caller.isOurs(lastURL) else {
            throw CloudJSON.broken
        }
        let drawn = try await drawnItems(seen: now.seen, order: now.order, away: now.away, isFresh: now.isFresh, atlas: atlas)
        try atlas.settle(drawn, marker: lastText)
        let kept = Set(atlas.things.keys)
        gate.withLock {
            spelled = spelled.filter { kept.contains($0.value) }
        }
    }

    private func forget(_ fresh: [Thing], seen: inout [String: Thing?], away: inout Set<String>, root: String) {
        func isElsewhere(_ start: String) -> Bool {
            var id = start
            for _ in 0..<1_000 {
                if id == root { return false }
                guard let entry = seen[id], let folder = entry else { return false }
                guard let up = folder.up else { return true }
                id = up
            }
            return false
        }
        for thing in fresh {
            guard !thing.isFolder, let up = thing.up, isElsewhere(up) else { continue }
            seen.removeValue(forKey: thing.id)
            away.insert(up)
        }
    }

    private func drawnItems(seen: [String: Thing?], order: [String], away: Set<String>, isFresh: Bool, atlas: Atlas) async throws -> [Thing] {
        let old = atlas.things
        var world = isFresh ? [String: Thing]() : old
        for (id, entry) in seen {
            if let thing = entry {
                var item = thing
                if item.up == nil, let prevUp = old[id]?.up { item.up = prevUp }
                world[id] = item
            } else {
                world.removeValue(forKey: id)
            }
        }
        guard var rootItem = world[atlas.root], rootItem.isFolder else { throw Self.lost() }
        rootItem.up = nil
        world[rootItem.id] = rootItem

        var inside: [String: Bool] = [rootItem.id: true]
        func checkInside(_ id: String) -> Bool {
            if let known = inside[id] { return known }
            inside[id] = false
            guard let thing = world[id], let up = thing.up, let above = world[up], above.isFolder else { return false }
            let ok = checkInside(up)
            inside[id] = ok
            return ok
        }

        var all = [String: Thing]()
        for thing in world.values where checkInside(thing.id) { all[thing.id] = thing }

        var queue = all.values.filter { thing in
            thing.isFolder && (isFresh ? away.contains(thing.id) : old[thing.id] == nil)
        }.map(\.id)
        var head = 0
        while head < queue.count {
            let folderID = queue[head]
            head += 1
            for thing in try await children(folderID, "列目录") ?? [] {
                if seen.keys.contains(thing.id) || all[thing.id] != nil { continue }
                all[thing.id] = thing
                if thing.isFolder { queue.append(thing.id) }
            }
        }
        if all.count > Self.mostItems { throw Trouble(.tooLarge, "这个文件夹里的文件太多") }
        for id in seen.keys {
            if var thing = all[id], thing.isFile, thing.cTag == nil,
               let before = old[id], let tag = before.cTag, before.eTag == thing.eTag {
                thing.cTag = tag
                all[id] = thing
            }
        }
        try await tellMissingCTags(&all, old: old, seen: order)
        return Array(all.values)
    }

    private func tellMissingCTags(_ all: inout [String: Thing], old: [String: Thing], seen: [String]) async throws {
        var left = gate.withLock { mostAsked }
        // 按出现顺序分组，保证和用例里的请求先后一致。
        var folderOrder = [String]()
        var groups = [String: [Thing]]()
        for id in seen {
            guard let thing = all[id], thing.isFile, thing.cTag == nil, let up = thing.up else { continue }
            if groups[up] == nil { folderOrder.append(up) }
            groups[up, default: []].append(thing)
        }
        func note(_ told: Thing) {
            if let cTag = told.cTag, var current = all[told.id], current.cTag == nil, current.eTag == told.eTag {
                current.cTag = cTag
                all[told.id] = current
            }
        }
        for folderID in folderOrder {
            let items = groups[folderID] ?? []
            let isFew = items.count <= 2
            do {
                if !isFew, gate.withLock({ tellsInside }), left > 0 {
                    left -= 1
                    let inside = (try await children(folderID, "列目录") ?? []).filter(\.isFile)
                    let gives = inside.isEmpty || inside.contains { $0.cTag != nil }
                    gate.withLock { tellsInside = gives }
                    inside.forEach(note)
                }
                if (isFew || !gate.withLock({ tellsInside })), gate.withLock({ tellsAlone }) {
                    let candidates = items.filter { thing in
                        if isFew { return true }
                        guard let before = old[thing.id], before.hash != nil else { return false }
                        return before.hash == thing.hash && before.size == thing.size
                    }
                    for thing in candidates {
                        guard gate.withLock({ tellsAlone }), left > 0 else { break }
                        left -= 1
                        guard let told = try await get(Self.item(thing.id), "列目录"), told.isFile else { continue }
                        gate.withLock { tellsAlone = told.cTag != nil }
                        note(told)
                    }
                }
            } catch is Refused {
                // 只是想少取几遍才多问的，这一夹不让看，不能连目录都算没列成。
            } catch let trouble as Trouble where !trouble.isAway && trouble.code != .busy && trouble.code != .badCredentials {
            }
            if left <= 0 { return }
        }
    }

    func children(_ id: String, _ doing: String) async throws -> [Thing]? {
        var all = [Thing]()
        var asked = Set<String>()
        var next = try url("\(Self.item(id))/children?$top=200")
        while true {
            guard asked.insert(next.absoluteString).inserted else {
                throw Trouble(.badServer, "服务器给的文件列表翻不完")
            }
            let reply = try await caller.ask(HTTPRequest(method: "GET", url: next))
            if reply.status == 404 { return nil }
            if reply.status != 200 { throw Trouble.of(Self.refusal(reply, doing), doing) }
            let page = try CloudJSON.read(reply.body)
            for item in try page.list("value") { all.append(try readItem(item)) }
            guard let more = page.text("@odata.nextLink") else { return all }
            guard let moreURL = percentExact(more) else { throw CloudJSON.broken }
            next = moreURL
        }
    }
}
