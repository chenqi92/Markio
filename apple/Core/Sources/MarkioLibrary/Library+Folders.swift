import Foundation
import MarkioText

/// 最外层的文件夹，也就是书架上的一本。
extension Library {
    /// 一篇在磁盘上的哪里。
    public func url(of id: DocID) throws -> URL {
        if let file = file(id) { return file.url }
        guard let row = records.catalog.row(id) else { throw Self.gone }
        return try folder(row.place).url(row.path)
    }

    public func url(ofFolder name: String, in place: Place.ID) throws -> URL { try folder(place).url(name) }

    /// 建好了、里面还什么都没有的。
    public func emptyFolders(in place: Place.ID) async -> [String] {
        (try? await folder(place).run { folder in
            folder.names(in: "").filter { name in
                guard !name.hasPrefix("."), folder.isFolder(name) else { return false }
                return folder.names(in: name).allSatisfy { $0 == ".DS_Store" }
            }
            .sorted()
        }) ?? []
    }

    /// 返回真正用的名字。
    @discardableResult
    public func makeFolder(_ name: String, in place: Place.ID) async throws -> String {
        let name = try Self.folderName(name)
        try await writable(place).run { folder in
            if folder.names(in: "").contains(where: { $0.lowercased() == name.lowercased() }) { throw Trouble(.exists, "已经有一个叫“\(name)”的了") }
            try FileManager.default.createDirectory(at: folder.root.appending(path: name, directoryHint: .isDirectory), withIntermediateDirectories: false)
        }
        hub.docsChanged(place)
        return name
    }

    /// 整个换名字。里面互相指的不用动，外面指进来的跟着改。
    public func renameFolder(_ old: String, to name: String, in place: Place.ID) async throws {
        let new = try Self.folderName(name), files = try writable(place)
        if new == old { return }
        try await surveyed(place)
        let moved: @Sendable (String) -> String? = { path in path.hasPrefix(old + "/") ? new + path.dropFirst(old.count) : nil }
        let names = records.catalog.links(in: place), inside = records.catalog.rows(in: place).values.filter { moved($0.path) != nil }
        let others = records.catalog.others(in: place)
        let paths = inside.map(\.path) + others.filter { moved($0) != nil }
        let tails = Set(paths.map(Index.tail) + inside.flatMap(\.aliases).map(Index.tail))
        let mentions = try await ask(waiting: true) { try $0.mentions(of: tails, in: place) }
        try ledger(place)?.allow(paths)
        try await files.run { [records] files in
            if new.lowercased() != old.lowercased(), files.names(in: "").contains(where: { $0.lowercased() == new.lowercased() }) { throw Trouble(.exists, "已经有一个叫“\(new)”的了") }
            try files.moveFolder(old, to: new)
            for row in inside { if let path = moved(row.path), let item = files.item(path) { records.catalog.rename(row.id, to: item) } }
        }
        records.catalog.setOthers(Set(others.map { moved($0) ?? $0 }), in: place)

        let before = Dictionary(uniqueKeysWithValues: inside.map { ($0.id, $0.path) }), linking = Set(mentions.map(\.doc))
        let failed = try await files.run { [records, hub] files in
            var failed: [String] = []
            for id in linking {
                guard let path = records.catalog.row(id)?.path else { continue }
                do {
                    if try Self.relink(id, at: before[id] ?? path, now: path, moving: old, to: new, names, place, files, records) { hub.tell(.incoming(doc: id)) }
                } catch { failed.append(Paths.stem(path)) }
            }
            return failed
        }
        for row in inside { hub.tell(.incoming(doc: row.id)) }
        wrote(in: place)
        if let first = failed.first { throw Trouble(.other, "名字改好了，但“\(first)”里的链接没改成，还指着旧名字") }
    }

    /// 连里面的附件一起进回收站，都能还原。
    public func trashFolder(_ name: String, in place: Place.ID) async throws {
        let files = try writable(place)
        let docs = records.catalog.rows(in: place).values.filter { $0.path.hasPrefix(name + "/") }
        try ledger(place)?.allow(docs.map(\.path) + records.catalog.others(in: place).filter { $0.hasPrefix(name + "/") })
        binned.formUnion(docs.map(\.id))
        do {
            try await files.run { files in
                let date = Date.now
                for item in try files.list().items where item.path.hasPrefix(name + "/") { try files.trash(item.path, date: date) }
                files.sweepFolder(name)
            }
        } catch {
            binned.subtract(docs.map(\.id))
            try? await survey(place)
            throw error
        }
        docs.forEach { records.forget($0.id) }
        records.catalog.setOthers(records.catalog.others(in: place).filter { !$0.hasPrefix(name + "/") }, in: place)
        wrote(in: place)
    }

    private static func folderName(_ name: String) throws -> String {
        let name = Paths.clean(name)
        if name.isEmpty { throw Trouble(.invalidName, "要有个名字") }
        return try Paths.check(name)
    }
}

extension Folder {
    func isFolder(_ path: String) -> Bool {
        var isFolder: ObjCBool = false
        return FileManager.default.fileExists(atPath: root.appending(path: path).path(percentEncoded: false), isDirectory: &isFolder) && isFolder.boolValue
    }

    /// 里面没有文件了才删，藏着的除外。
    func sweepFolder(_ path: String) {
        let rest = names(in: path)
        for name in rest where isFolder(Paths.join(path, name)) { sweepFolder(Paths.join(path, name)) }
        guard names(in: path).allSatisfy({ $0 == ".DS_Store" }) else { return }
        try? FileManager.default.removeItem(at: root.appending(path: path, directoryHint: .isDirectory))
    }
}
