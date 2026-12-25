import Foundation
import MarkioText

/// 文档和附件。每一步都先动文件，再记账。
extension Library {
    // MARK: 文档

    /// 最近改的在前。
    public func docs(in place: Place.ID? = nil) async throws -> [DocCard] { records.catalog.cards(in: place) }

    public func card(_ id: DocID) async throws -> DocCard {
        if let file = file(id) { return try open(file) { data, path throws(Trouble) in try Coding.read(data, hint: nil, path) }.card }
        if let paper = records.catalog.paper(id) { return card(paper) }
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
        guard let id else { throw Self.gone }
        binned.remove(id)
        wrote(in: place)
        return try await card(id)
    }

    /// `quietly` 是不算“最近打开过”，换掉正开着的那一份时用。
    public func open(_ id: DocID, quietly: Bool = false) async throws -> OpenedDoc {
        let hint = codings[id]
        var opened = try await fetch(id) { data, path throws(Trouble) in try Coding.read(data, hint: hint, path) }
        opened.rescue = rescued[id]
        if !quietly { visit(opened.card) }
        return opened
    }

    /// 用别的编码重新读。这次打开应用期间都照它读。
    public func reopen(_ id: DocID, as encoding: TextCodec.Encoding) async throws -> OpenedDoc {
        var opened = try await fetch(id) { data, path throws(Trouble) in try Coding.read(data, as: encoding, path) }
        opened.rescue = rescued[id]
        codings[id] = encoding
        return opened
    }

    typealias Decoder = @Sendable (Data, String) throws(Trouble) -> (text: String, coding: Coding)

    private func fetch(_ id: DocID, _ decode: @escaping Decoder) async throws -> OpenedDoc {
        if let file = file(id) { return try open(file, decode) }
        guard let known = records.catalog.known(id) else { throw Self.gone }
        do {
            return try await open(known, decode)
        } catch let trouble as Trouble where trouble.code == .notFound {
            // 也许刚在别处改了名，也许整个文件夹改了名。
            let root = folder(of: known.place)
            try await survey(known.place)
            guard let now = records.catalog.known(id), !now.isGone, now.path != known.path || folder(of: known.place) != root else { throw Self.gone }
            return try await open(now, decode)
        }
    }

    /// 附件还没取下来的，说清楚：不是没了，点一下就能取。
    func checkHere(_ path: String, in place: Place.ID) throws {
        if try ledger(place)?.later(at: path) != nil {
            throw Trouble(.away, "“\(Paths.name(path))”还没取到这台设备上")
        }
    }

    private func open(_ known: Catalog.Known, _ decode: @escaping Decoder) async throws -> OpenedDoc {
        try checkHere(known.path, in: known.place)
        let (text, coding, version) = try await folder(known.place).run { [records, hub] folder in
            try Self.checkSize(folder.item(known.path)?.size ?? 0)
            let data = try folder.read(known.path), version = Folder.version(data)
            let (text, coding) = try decode(data, known.path)
            if version != known.hash {
                try records.note(known.path, data, in: known.place, id: known.id, folder)
                // 别的窗口也许正开着它。
                if !known.hash.isEmpty { hub.tell(.incoming(doc: known.id)) }
                if Paths.isDoc(known.path) { hub.docsChanged(known.place) }
            }
            return (text, coding, version)
        }
        return OpenedDoc(card: try await card(known.id), text: text, version: version, coding: coding)
    }

    static func checkSize(_ size: Int) throws {
        if size > History.most { throw Trouble(.tooLarge, "这个文件太大，用别的软件打开") }
    }

    /// `version` 是打开或上次存完时的那一版，磁盘上已经不是它就不写。
    ///
    /// `coding` 平常不用给，原来是什么编码还是什么编码；人选了别的才给，换行也照它统一。有字存不进去就报 `unencodable`。
    public func save(_ id: DocID, text: String, from version: String, coding: Coding? = nil) async throws -> SaveResult {
        let result = try await put(id, Saving(text: text, version: version, coding: coding, reading: codings[id]))
        if case .written = result {
            if let coding { codings[id] = coding.encoding }
            forgetRescue(id)
        }
        return result
    }

    /// 要存的一份。
    struct Saving: Sendable {
        var text: String
        /// 从哪一版改来的。
        var version: String
        var coding: Coding?
        /// 人指定过照什么编码读。
        var reading: TextCodec.Encoding?
        /// 盖掉的那份不管多大、隔了多久都要留。
        var always = false

        /// 原来那份已经没有了的时候写成什么。
        func fresh() throws -> Data { try coding?.data(text) ?? Data(text.utf8) }

        /// 原来是什么编码还写成什么编码。没有指定、又有字写不进去的，改用 UTF-8。
        func data(over old: Data, _ path: String) throws -> Data {
            if let coding { return try coding.data(text) }
            guard let encoding = try? Coding.read(old, hint: reading, path).coding.encoding, let data = try? TextCodec.encode(text, as: encoding) else { return Data(text.utf8) }
            return data
        }
    }

    private func put(_ id: DocID, _ job: Saving) async throws -> SaveResult {
        if let file = file(id) { return try save(file, job) }
        guard var known = records.catalog.known(id) else { throw Self.gone }
        var folder = try writable(known.place)
        if binned.contains(id) {
            // 刚被扔掉，手上还有几个字没存：跟着放进回收站。
            return try await folder.run { [known] folder in
                let fresh = try job.fresh()
                try folder.trash(copy: fresh, of: known.path)
                return .written(version: Folder.version(fresh))
            }
        }
        var result = try await write(job, known, folder)
        if result == nil {
            // 文件不见了。看看是不是改了名，真没了就照原来的位置重新写一份，字不能丢。
            try await survey(known.place)
            known = records.catalog.known(id) ?? known
            folder = try writable(known.place)
            result = known.isGone ? nil : try await write(job, known, folder)
        }
        let done: SaveResult
        if let result { done = result } else {
            done = try await folder.run { [records, known] folder in
                let fresh = try job.fresh(), path = try folder.add(fresh, at: known.path)
                try records.note(path, fresh, in: known.place, id: id, folder)
                return .written(version: Folder.version(fresh))
            }
        }
        if case .written = done { wrote(in: known.place) }
        return done
    }

    /// 文件不见了时返回空的。
    private func write(_ job: Saving, _ known: Catalog.Known, _ folder: Folder) async throws -> SaveResult? {
        try await folder.run { [records] folder in
            guard folder.item(known.path) != nil else { return nil }
            let old = try folder.read(known.path)
            func changed(_ now: Data) throws -> SaveResult { .changedOnDisk(text: try Coding.read(now, hint: job.reading, known.path).text, version: Folder.version(now)) }
            if Folder.version(old) != job.version { return try changed(old) }
            let data = try job.data(over: old, known.path)
            if data == old { return .written(version: job.version) }
            records.keep(old, of: known.id)
            do {
                try folder.write(data, to: known.path, expect: .same(old))
            } catch let error as Folder.Changed {
                return try error.now.map(changed)
            }
            return .written(version: try records.note(known.path, data, in: known.place, id: known.id, folder).version)
        }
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
            try await discard([row.path], in: row.place) { [records] folder in
                do { try folder.remove(row.path, version: Folder.version(data)) } catch is Folder.Changed { return }
                records.forget([id])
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

    // MARK: 回收站和历史

    /// 进这个来源的回收站，能还原。
    public func trash(_ id: DocID) async throws {
        guard let known = records.catalog.known(id), !known.isGone else { throw Self.gone }
        try await trash(known.path, id, in: known.place)
    }

    /// 任何一个文件都行，不只文档。
    public func trash(path: String, in place: Place.ID) async throws {
        try await trash(try Paths.check(path), records.catalog.id(at: path, in: place), in: place)
    }

    /// 应用里真的不要这几个了：不见了不用再问，那几个名字上以后写的也是另一篇。没删成的还照原来的，以后不见了要问。
    func discard<T: Sendable>(_ paths: [String], in place: Place.ID, _ work: @escaping @Sendable (Folder) throws -> T) async throws -> T {
        let ledger = try ledger(place)
        try ledger?.allow(paths)
        return try await writable(place).run { folder in
            defer {
                if let ledger {
                    let left = Set(paths.filter { folder.item($0) != nil })
                    try? ledger.disallow(Array(left))
                    try? ledger.unmove(paths.filter { !left.contains($0) })
                }
            }
            return try work(folder)
        }
    }

    private func trash(_ path: String, _ id: DocID?, in place: Place.ID) async throws {
        _ = try writable(place)
        // 没取下来的先取：回收站里要真的有它，才找得回来。取不来的就不删。
        try await fetch([path], in: place)
        if let id { binned.insert(id) }
        do {
            try await discard([path], in: place) { [records] folder in
                if id == nil, folder.item(path) == nil { throw Trouble(.notFound, "“\(Paths.name(path))”不在了") }
                try folder.trash(path)
                records.forget(path, in: place)
            }
        } catch {
            if let id { binned.remove(id) }
            throw error
        }
        wrote(in: place)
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
        let id = try await writable(place).run { [records] folder in
            let goal = try folder.restore(path, date: date)
            try? ledger?.disallow([goal])
            return try records.note(goal, Paths.isDoc(goal) ? folder.read(goal) : Data(), in: place, id: nil, folder).id ?? records.catalog.id(at: goal, in: place)
        }
        if let id { binned.remove(id) }
        wrote(in: place)
    }

    public func history(of id: DocID) async throws -> [OldVersion] {
        do { return try records.history.versions(of: id) } catch let failure as Database.Failure {
            throw Trouble(.unreadable, "以前的版本读不出来：\(failure.say)")
        }
    }

    /// 两份合不上的：留下 `keep` 的文字作原件，另一份进回收站。
    public func settle(copy: DocID, keepCopy: Bool) async throws {
        guard let row = records.catalog.row(copy) else { throw Self.gone }
        guard let first = records.catalog.card(copy)?.original, let original = records.catalog.row(first) else {
            throw Trouble(.notFound, "“\(Paths.stem(row.path))”原来的那一篇不在了")
        }
        if !keepCopy { return try await trash(copy) }
        try await discard([row.path], in: row.place) { [records] folder in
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
            records.forget([copy])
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
            try records.note(path, data, in: place, id: nil, files)
            return path
        }
        wrote(in: place)
        return path
    }

    public func write(_ data: Data, to path: String, in place: Place.ID) async throws {
        let path = try Paths.check(path)
        try checkHere(path, in: place)
        let isNew = try await writable(place).run { [records] files in
            let old = try files.overwrite(data, at: path)
            if let old { records.keep(old, at: path, in: place) }
            try records.note(path, data, in: place, id: records.catalog.id(at: path, in: place), files)
            return old == nil
        }
        // 一笔一笔地重画同一张图，列表没有变。
        if isNew || Paths.isDoc(path) { wrote(in: place) } else { syncSoon(place) }
    }

    public func read(_ path: String, in place: Place.ID) async throws -> Data {
        let path = try Paths.check(path)
        if let file = file(place) { return try Data(contentsOf: file.beside(path)) }
        try checkHere(path, in: place)
        return try await folder(place).run { try $0.read(path) }
    }

    /// 列表变了，也该同步出去了。
    func wrote(in place: Place.ID) {
        hub.docsChanged(place)
        syncSoon(place)
    }
}
