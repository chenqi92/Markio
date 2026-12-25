import Foundation
import MarkioText

/// 改名、挪地方。引用它的链接一起改，编号和以前的版本都不变。
extension Library {
    /// 改名或挪地方，别处指过来的链接一起改。返回改了几篇。
    public func move(_ id: DocID, to path: String) async throws -> Int {
        guard let place = records.catalog.known(id)?.place else { throw Self.gone }
        _ = try writable(place)
        // 名单不全，会把有歧义的链接当成没有歧义。
        try await surveyed(place)
        guard let known = records.catalog.known(id), !known.isGone else { throw Self.gone }
        return try await shift(known.path, to: try Self.goal(path, from: known.path), isFolder: false, in: place)
    }

    /// 任何一个文件都行，不只文档。返回真正用的位置，和改了几篇里的链接。
    @discardableResult
    public func move(path: String, to goal: String, in place: Place.ID) async throws -> (path: String, links: Int) {
        let path = try Paths.check(path), goal = try Self.goal(goal, from: path)
        return (goal, try await shift(path, to: goal, isFolder: false, in: place))
    }

    /// 整个文件夹改名或挪地方，不管在第几层。里面互相指的不用动，外面指进来的、里面指出去的跟着改。返回真正用的位置。
    @discardableResult
    public func moveFolder(_ old: String, to new: String, in place: Place.ID) async throws -> String {
        let old = try Paths.check(old), new = try Self.folderPath(new), files = try writable(place)
        let isInside = { (old: String, new: String) in new.hasPrefix(old + "/") }
        if isInside(old, new) || files.isCaseBlind && isInside(old.lowercased(), new.lowercased()) {
            throw Trouble(.invalidName, "不能把“\(Paths.name(old))”放进它自己里面")
        }
        _ = try await shift(old, to: new, isFolder: true, in: place)
        return new
    }

    /// 只换名字，还在原来那一层。
    public func renameFolder(_ old: String, to name: String, in place: Place.ID) async throws {
        try await moveFolder(old, to: Paths.join(Paths.folder(old), Self.folderName(name)), in: place)
    }

    /// 再来一份，放在旁边，名字往后编号。返回放在了哪里。
    public func duplicate(path: String, in place: Place.ID) async throws -> String {
        let path = try Paths.check(path)
        _ = try writable(place)
        try await fetch([path], in: place)
        let copy = try await writable(place).run { [records] folder in
            let data = try folder.read(path), copy = try folder.add(data, at: path)
            try records.note(copy, data, in: place, id: nil, folder)
            return copy
        }
        wrote(in: place)
        return copy
    }

    // MARK: 里面

    private func moveFolderMarks(_ old: String, to now: String, in place: Place.ID) throws {
        guard let about = places.first(where: { $0.id == place }), isRemote(place) else { return }
        if let next = Engine.renamed(about.habits, from: old, to: now, isBlind: isCaseBlind(place)) {
            rechoose(next, for: place)
        }
        if let ledger = try ledger(place) {
            let laters = try ledger.laters(in: old)
            if !laters.isEmpty {
                try ledger.moveLaters(laters.map { ($0.path, Links.moved($0.path, moving: old, to: now)) })
            }
        }
    }

    private static func takenError(_ now: String, isFolder: Bool) -> Trouble {
        Trouble(.exists, "已经有一\(!isFolder && Paths.isDoc(now) ? "篇" : "个")叫“\(!isFolder && Paths.isDoc(now) ? Paths.stem(now) : Paths.name(now))”的了")
    }

    private func shift(_ old: String, to new: String, isFolder: Bool, in place: Place.ID) async throws -> Int {
        let folder = try writable(place)
        if new.utf8.elementsEqual(old.utf8) { return 0 }
        try await surveyed(place)
        let ledger = try ledger(place)
        if try ledger?.later(at: new) != nil || (isFolder && !(try ledger?.laters(in: new) ?? []).isEmpty && !Paths.isInside(new, old)) {
            throw Self.takenError(new, isFolder: isFolder)
        }
        let laters: [Ledger.Later] = if let ledger {
            isFolder ? try ledger.laters(in: old) : (try ledger.later(at: old).map { [$0] } ?? [])
        } else {
            []
        }
        let isVirtual: Bool = if laters.isEmpty {
            false
        } else {
            try await folder.run { isFolder ? !$0.isFolder(old) : $0.item(old) == nil }
        }
        if isVirtual {
            let clash = try await folder.run {
                $0.item(new) != nil || (!isFolder && $0.isFolder(new)) || (isFolder && $0.isFolder(new) && !$0.names(in: new).isEmpty)
            }
            if clash { throw Self.takenError(new, isFolder: isFolder) }
        }
        let catalog = records.catalog, names = catalog.links(in: place)
        let files = isFolder ? catalog.files(under: old, in: place) : [old], known = files.compactMap { catalog.id(at: $0, in: place) }
        let moved = catalog.rows(in: place).values.filter { Links.moved($0.path, moving: old, to: new) != $0.path }
        // 新名字也要查：原来指着别的同名文档的，可能会被它抢过来。
        let tails = Set((files + [new] + moved.flatMap(\.aliases)).map(Index.tail))
        let mentions = Set(try await ask(waiting: true) { try $0.mentions(of: tails, in: place) }.map(\.doc))
        // 应用里改的名，旧名字不见了不用再问。
        let goals = files.map { Links.moved($0, moving: old, to: new) }
        try ledger?.allow(files)
        if isFolder {
            try moveFolderMarks(old, to: new, in: place)
        } else if !laters.isEmpty {
            try ledger?.moveLaters([(old, new)])
        }
        do {
            try await folder.run { [records] folder in
                if isVirtual {
                    records.catalog.shift(old, to: new, isFolder: isFolder, in: place)
                    return
                }
                do { try isFolder ? folder.moveFolder(old, to: new) : folder.move(old, to: new) } catch {
                    guard error is Folder.Changed else { throw error }
                    throw Self.takenError(new, isFolder: isFolder)
                }
                try? ledger?.disallow(goals)
                // 记下挪到了哪里：挪的时候改过链接，也认得出是同一篇。
                try? ledger?.move(Array(zip(files, goals)))
                try records.moved(old, to: new, isFolder: isFolder, in: place, folder)
            }
        } catch {
            try? ledger?.disallow(files)
            if isFolder {
                try? moveFolderMarks(new, to: old, in: place)
            } else if !laters.isEmpty {
                try? ledger?.moveLaters([(new, old)])
            }
            throw error
        }
        follow(old, to: new, in: place)

        // 自己写的相对路径也要跟着变。整个文件夹只换了名字的，里面到外面的走法没变。
        let before = Dictionary(uniqueKeysWithValues: moved.map { ($0.id, $0.path) })
        let own = isFolder && Paths.folder(old) == Paths.folder(new) ? [] : Set(before.keys)
        let (count, failed) = try await folder.run { [records, hub] folder in
            var (count, failed) = (0, [String]())
            for (id, path) in mentions.union(own).compactMap({ id in catalog.row(id).map { (id, $0.path) } }).sorted(by: { $0.1 < $1.1 }) {
                do {
                    guard try Self.relink(id, at: before[id] ?? path, now: path, moving: old, to: new, names, place, folder, records) else { continue }
                    // 也许正在哪个窗口里开着。
                    hub.tell(.incoming(doc: id))
                    if before[id] == nil { count += 1 }
                } catch { failed.append(Paths.stem(path)) }
            }
            return (count, failed)
        }
        for id in known { hub.tell(.incoming(doc: id)) }
        wrote(in: place)
        if let first = failed.first {
            throw Trouble(.other, "名字改好了，但“\(first)”\(failed.count > 1 ? "等 \(failed.count) 篇" : "")里的链接没改成，还指着旧名字")
        }
        return count
    }

    /// 新名字按哪里都放得下的写。文档的扩展名没写就用原来的，别的文件写什么是什么。
    private static func goal(_ path: String, from old: String) throws -> String {
        let name = Paths.name(path), folder = Paths.folder(path)
        if name == Paths.name(old) { return try Paths.check(path) }
        let whole = Paths.isDoc(name) || !Paths.isDoc(old) ? name : "\(name).\(Paths.ext(old))"
        let stem = Paths.clean(Paths.stem(whole)), ext = Paths.clean(Paths.ext(whole))
        if stem.isEmpty { throw Trouble(.invalidName, "要有个名字") }
        return try Paths.check(Paths.join(folder, ext.isEmpty ? stem : "\(stem).\(ext)"))
    }

    static func folderName(_ name: String) throws -> String {
        let name = Paths.clean(name)
        if name.isEmpty { throw Trouble(.invalidName, "要有个名字") }
        return try Paths.check(name)
    }

    /// 上面几层照写，最后一层按哪里都放得下的写。
    static func folderPath(_ path: String) throws -> String { try Paths.check(Paths.join(Paths.folder(path), folderName(Paths.name(path)))) }

    /// 改一篇里的链接。`at` 是改名以前它在哪里，`now` 是现在在哪里。写之前又被别人改过，就按新的再算一遍。
    static func relink(
        _ id: DocID, at path: String, now: String, moving old: String, to new: String, _ names: Links.Catalog, _ place: Place.ID, _ folder: Folder,
        _ records: Records
    ) throws -> Bool {
        for _ in 0..<4 {
            let data = try folder.read(now)
            guard let before = try? TextCodec.decode(data), let text = Links.retarget(before.text, at: path, moving: old, to: new, in: names) else { return false }
            let next = try TextCodec.encode(text, as: before.encoding)
            records.keep(data, of: id)
            do {
                try folder.write(next, to: now, expect: .same(data))
            } catch is Folder.Changed { continue }
            try records.note(now, next, in: place, id: id, folder)
            return true
        }
        throw Trouble(.other, "“\(Paths.stem(now))”一直有人在改")
    }
}
