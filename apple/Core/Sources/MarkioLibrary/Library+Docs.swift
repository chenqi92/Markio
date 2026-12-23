import Foundation
import MarkioText

/// 文档和附件。每一步都先动文件，再记账。
extension Library {
    // MARK: 文档

    /// 最近改的在前。
    public func docs(in place: Place.ID? = nil) async throws -> [DocCard] { records.catalog.cards(in: place) }

    public func card(_ id: DocID) async throws -> DocCard {
        if let file = file(id) { return try open(file).card }
        guard let card = records.catalog.card(id) else { throw Self.gone }
        return card
    }

    static let gone = Trouble(.notFound, "这一篇不在了，可能在别处被删掉或挪走了")

    /// 名字撞了自动加编号。`folder` 不在就建。
    public func create(in place: Place.ID, folder: String, name: String, text: String) async throws -> DocCard {
        if let file = file(place) {
            // 旁边写不了东西，合不上的另一份留在以前的版本里。
            records.keep(Data(text.utf8), of: place)
            return file.card(text)
        }
        let files = try writable(place)
        let name = Paths.clean(name)
        let goal = try Paths.check(Paths.join(folder, (name.isEmpty ? Paths.unnamed : name) + ".md"))
        let id = try await files.run { [records] files in
            let data = Data(text.utf8)
            return try records.note(files.add(data, at: goal), data, in: place, id: nil, files).id
        }
        binned.remove(id)
        wrote(in: place)
        return try await card(id)
    }

    public func open(_ id: DocID) async throws -> OpenedDoc {
        var opened = try await fetch(id)
        opened.rescue = rescued[id]
        return opened
    }

    private func fetch(_ id: DocID) async throws -> OpenedDoc {
        if let file = file(id) { return try open(file) }
        guard let row = records.catalog.last(id) else { throw Self.gone }
        do {
            return try await open(row)
        } catch let trouble as Trouble where trouble.code == .notFound {
            // 也许刚在别处改了名，也许整个文件夹改了名。
            let root = folder(of: row.place)
            try await survey(row.place)
            guard let now = records.catalog.row(id), now.path != row.path || folder(of: row.place) != root else { throw Self.gone }
            return try await open(now)
        }
    }

    private func open(_ row: Catalog.Row) async throws -> OpenedDoc {
        let (text, version) = try await folder(row.place).run { [records, hub] folder in
            let data = try folder.read(row.path), version = Folder.version(data)
            let text = try Self.text(data, row.path)
            if version != row.hash {
                try records.note(row.path, data, in: row.place, id: row.id, folder)
                hub.docsChanged(row.place)
                // 别的窗口也许正开着它。
                if !row.hash.isEmpty { hub.tell(.incoming(doc: row.id)) }
            }
            return (text, version)
        }
        records.catalog.open(row.id)
        return OpenedDoc(card: try await card(row.id), text: text, version: version)
    }

    static func text(_ data: Data, _ path: String) throws -> String {
        do {
            return try TextCodec.decode(data).text
        } catch {
            let why = error == .binary ? "不是文字文件" : "认不出是什么编码，硬打开会写坏"
            throw Trouble(.unreadable, "“\(Paths.name(path))”\(why)")
        }
    }

    /// `version` 是打开或上次存完时的那一版，磁盘上已经不是它就不写。
    public func save(_ id: DocID, text: String, from version: String) async throws -> SaveResult {
        let result = try await put(id, text, over: version)
        if case .written = result { forgetRescue(id) }
        return result
    }

    private func put(_ id: DocID, _ text: String, over version: String) async throws -> SaveResult {
        if let file = file(id) { return try save(file, text: text, from: version) }
        guard var row = records.catalog.last(id) else { throw Self.gone }
        var folder = try writable(row.place)
        if binned.contains(id) {
            // 刚被扔掉，手上还有几个字没存：跟着放进回收站。
            let data = Data(text.utf8)
            try await folder.run { [row] in try $0.trash(copy: data, of: row.path) }
            return .written(version: Folder.version(data))
        }
        var result = try await write(text, over: version, row, folder)
        if result == nil {
            // 文件不见了。看看是不是改了名，真没了就照原来的位置重新写一份，字不能丢。
            try await survey(row.place)
            row = records.catalog.last(id) ?? row
            folder = try writable(row.place)
            result = row.gone == nil ? try await write(text, over: version, row, folder) : nil
        }
        let done: SaveResult
        if let result { done = result } else {
            done = try await folder.run { [records, row] folder in
                let data = Data(text.utf8)
                try records.note(folder.add(data, at: row.path), data, in: row.place, id: id, folder)
                return .written(version: Folder.version(data))
            }
        }
        if case .written = done { wrote(in: row.place) }
        return done
    }

    /// 文件不见了时返回空的。
    private func write(_ text: String, over version: String, _ row: Catalog.Row, _ folder: Folder) async throws -> SaveResult? {
        try await folder.run { [records] folder in
            guard folder.item(row.path) != nil else { return nil }
            let old = try folder.read(row.path)
            func changed(_ now: Data) throws -> SaveResult { .changedOnDisk(text: try Self.text(now, row.path), version: Folder.version(now)) }
            if Folder.version(old) != version { return try changed(old) }
            // 原来是什么编码还写成什么编码。有字写不进去的，改用 UTF-8。
            let coding = (try? TextCodec.decode(old))?.encoding ?? .utf8
            let data = (try? TextCodec.encode(text, as: coding)) ?? Data(text.utf8)
            if data == old { return .written(version: version) }
            records.keep(old, of: row.id)
            do {
                try folder.write(data, to: row.path, expect: .version(version))
            } catch let error as Folder.Changed {
                return try error.now.map(changed)
            }
            try records.note(row.path, data, in: row.place, id: row.id, folder)
            return .written(version: Folder.version(data))
        }
    }

    /// 改名或挪地方，别处指过来的链接一起改。返回改了几篇。
    public func move(_ id: DocID, to path: String) async throws -> Int {
        guard let place = records.catalog.row(id)?.place else { throw Self.gone }
        let folder = try writable(place)
        // 名单不全，会把有歧义的链接当成没有歧义。
        try await surveyed(place)
        guard let row = records.catalog.row(id) else { throw Self.gone }
        let goal = try Self.goal(path, from: row.path)
        if goal.utf8.elementsEqual(row.path.utf8) { return 0 }

        let names = records.catalog.links(in: place)
        // 新名字也要查：原来指着别的同名文档的，可能会被它抢过来。
        let tails = Set([row.path, goal].map(Index.tail) + row.aliases.map(Index.tail))
        let others = Set(try await ask(waiting: true) { try $0.mentions(of: tails, in: place) }.map(\.doc)).subtracting([id])
        // 应用里改的名，旧名字不见了不用再问。
        try ledger(place)?.allow([row.path])
        try await folder.run { [records] folder in
            do { try folder.move(row.path, to: goal) } catch is Folder.Changed {
                throw Trouble(.exists, "已经有一篇叫“\(Paths.stem(goal))”的了")
            }
            if let item = folder.item(goal) { records.catalog.rename(id, to: item) }
        }

        let paths = Dictionary(uniqueKeysWithValues: others.compactMap { id in records.catalog.row(id).map { (id, $0.path) } })
        let (count, failed) = try await folder.run { [records, hub] folder in
            // 自己写的相对路径也要跟着变。它的名字变了，索引总要重新记。
            _ = try? Self.relink(id, at: row.path, now: goal, moving: row.path, to: goal, names, place, folder, records)
            if let data = try? folder.read(goal) { _ = try? records.note(goal, data, in: place, id: id, folder) }
            var (count, failed) = (0, [String]())
            for (other, path) in paths.sorted(by: { $0.value < $1.value }) {
                do {
                    guard try Self.relink(other, at: path, now: path, moving: row.path, to: goal, names, place, folder, records) else { continue }
                    count += 1
                    // 也许正在哪个窗口里开着。
                    hub.tell(.incoming(doc: other))
                } catch { failed.append(Paths.stem(path)) }
            }
            return (count, failed)
        }
        hub.tell(.incoming(doc: id))
        wrote(in: place)
        if let first = failed.first {
            throw Trouble(.other, "名字改好了，但“\(first)”\(failed.count > 1 ? "等 \(failed.count) 篇" : "")里的链接没改成，还指着旧名字")
        }
        return count
    }

    /// 写完离开时收拾一下还叫“未命名”的：一个字都没写过就不留，写了的拿开头那句当名字。
    public func tidy(_ id: DocID) async throws {
        guard let row = records.catalog.row(id), Paths.isUnnamed(row.path) else { return }
        let folder = try writable(row.place), data = try await folder.run { try $0.read(row.path) }
        let isBlank = { (text: String) in text.allSatisfy(\.isWhitespace) }
        guard let text = try? TextCodec.decode(data).text else { return }
        if isBlank(text) {
            // 写过又清空的留着，以前的字还找得回来。
            guard try await history(of: id).allSatisfy({ isBlank($0.text) }) else { return }
            try ledger(row.place)?.allow([row.path])
            try await folder.run { [records] folder in
                do { try folder.remove(row.path, version: Folder.version(data)) } catch is Folder.Changed { return }
                records.forget(id)
            }
            return wrote(in: row.place)
        }
        guard let name = Reading.opener(of: text).map(Paths.clean), !name.isEmpty else { return }
        for path in Paths.numbered(Paths.join(Paths.folder(row.path), "\(name).\(Paths.ext(row.path))")).prefix(99) {
            do {
                _ = try await move(id, to: path)
                return
            } catch let trouble as Trouble where trouble.code == .exists { continue }
        }
    }

    /// 新名字按哪里都放得下的写，扩展名没写就用原来的。
    private static func goal(_ path: String, from old: String) throws -> String {
        let name = Paths.name(path), folder = Paths.folder(path)
        if name == Paths.name(old) { return try Paths.check(path) }
        let whole = Paths.isDoc(name) ? name : "\(name).\(Paths.ext(old))"
        let stem = Paths.clean(Paths.stem(whole))
        if stem.isEmpty { throw Trouble(.invalidName, "要有个名字") }
        return try Paths.check(Paths.join(folder, "\(stem).\(Paths.ext(whole))"))
    }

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
                try folder.write(next, to: now, expect: .version(Folder.version(data)))
            } catch is Folder.Changed { continue }
            try records.note(now, next, in: place, id: id, folder)
            return true
        }
        throw Trouble(.other, "“\(Paths.stem(now))”一直有人在改")
    }

    // MARK: 回收站和历史

    /// 进这个来源的回收站，能还原。
    public func trash(_ id: DocID) async throws {
        guard let row = records.catalog.row(id) else { throw Self.gone }
        let folder = try writable(row.place)
        try ledger(row.place)?.allow([row.path])
        binned.insert(id)
        do {
            try await folder.run { [records] folder in
                try folder.trash(row.path)
                records.forget(id)
            }
        } catch {
            binned.remove(id)
            throw error
        }
        wrote(in: row.place)
    }

    /// 各处的回收站里有什么，最近扔的在前。设成只看不改的来源放不回去，不列。
    public func binned() async -> [Binned] {
        var out = [Binned]()
        for place in places where !place.isReadOnly {
            // 这一处暂时打不开，别处的照样看得见。
            out += (try? await folder(place.id).run { folder in
                try folder.trashed().map { Binned(place: place.id, path: $0.path, date: $0.date, title: folder.trashedTitle($0.path, date: $0.date)) }
            }) ?? []
        }
        return out.enumerated().sorted { ($1.element.date.timeIntervalSinceReferenceDate, $0.offset) < ($0.element.date.timeIntervalSinceReferenceDate, $1.offset) }.map(\.element)
    }

    public func restore(_ one: Binned) async throws { try await restore(one.path, in: one.place, date: one.date) }

    /// 真的删掉，找不回来了。
    public func emptyBin() async throws {
        for place in places where !place.isReadOnly { try await folder(place.id).run { try $0.emptyTrash() } }
    }

    func trashed(in place: Place.ID) async throws -> [(path: String, date: Date)] { try await folder(place).run { try $0.trashed() } }

    func restore(_ path: String, in place: Place.ID, date: Date? = nil) async throws {
        let ledger = try ledger(place)
        let id = try await writable(place).run { [records] folder -> DocID? in
            let goal = try folder.restore(path, date: date)
            try? ledger?.disallow(goal)
            guard Paths.isDoc(goal) else {
                records.catalog.addOther(goal, in: place)
                return nil
            }
            return try records.note(goal, folder.read(goal), in: place, id: nil, folder).id
        }
        if let id { binned.remove(id) }
        wrote(in: place)
    }

    public func history(of id: DocID) async throws -> [OldVersion] {
        do { return try records.history.versions(of: id) } catch let failure as Database.Failure {
            throw Trouble(.unreadable, "以前的版本读不出来：\(failure.message)")
        }
    }

    /// 两份合不上的：留下 `keep` 的文字作原件，另一份进回收站。
    public func settle(copy: DocID, keepCopy: Bool) async throws {
        guard let row = records.catalog.row(copy) else { throw Self.gone }
        guard let first = records.catalog.card(copy)?.original, let original = records.catalog.row(first) else {
            throw Trouble(.notFound, "“\(Paths.stem(row.path))”原来的那一篇不在了")
        }
        if !keepCopy { return try await trash(copy) }
        let folder = try writable(row.place)
        try ledger(row.place)?.allow([row.path])
        try await folder.run { [records] folder in
            let (old, new) = (try folder.read(original.path), try folder.read(row.path))
            do {
                if old != new {
                    records.keep(old, of: original.id)
                    // 先存好要换下来的，再换上去。副本最后才删，断在哪一步两份都还在。
                    try folder.trash(copy: old, of: original.path)
                    try folder.write(new, to: original.path, expect: .version(Folder.version(old)))
                }
                try folder.remove(row.path, version: Folder.version(new))
            } catch is Folder.Changed { throw Trouble(.other, "刚刚又被改过，请再看一眼") }
            records.forget(copy)
            try records.note(original.path, new, in: row.place, id: original.id, folder)
        }
        hub.tell(.incoming(doc: original.id))
        wrote(in: row.place)
    }

    // MARK: 附件

    /// 放进去，返回在来源里的位置。名字撞了自动加编号。
    public func attach(_ data: Data, name: String, folder: String, in place: Place.ID) async throws -> String {
        if let file = file(place) { return try attach(data, name: Paths.clean(name), folder: folder, to: file) }
        let files = try writable(place)
        let name = Paths.clean(name)
        let goal = try Paths.check(Paths.join(folder, name.isEmpty ? "附件" : name))
        let path = try await files.run { [records] files in
            let path = try files.add(data, at: goal)
            if Paths.isDoc(path) { try records.note(path, data, in: place, id: nil, files) } else { records.catalog.addOther(path, in: place) }
            return path
        }
        if Paths.isDoc(path) { wrote(in: place) } else { syncSoon(place) }
        return path
    }

    public func write(_ data: Data, to path: String, in place: Place.ID) async throws {
        let path = try Paths.check(path)
        try await writable(place).run { [records] files in
            let old = try files.overwrite(data, at: path)
            guard Paths.isDoc(path) else { return records.catalog.addOther(path, in: place) }
            if let old { records.keep(old, at: path, in: place) }
            try records.note(path, data, in: place, id: nil, files)
        }
        if Paths.isDoc(path) { wrote(in: place) } else { syncSoon(place) }
    }

    public func read(_ path: String, in place: Place.ID) async throws -> Data {
        let path = try Paths.check(path)
        if let file = file(place) { return try Data(contentsOf: file.beside(path)) }
        return try await folder(place).run { try $0.read(path) }
    }

    /// 列表变了，也该同步出去了。
    func wrote(in place: Place.ID) {
        hub.docsChanged(place)
        syncSoon(place)
    }
}
