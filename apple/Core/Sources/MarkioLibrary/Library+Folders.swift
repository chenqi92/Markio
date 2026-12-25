import Foundation
import MarkioText

/// 文件夹，和它们在磁盘上的哪里。最外层的就是书架上的一本。
extension Library {
    /// 一篇在磁盘上的哪里。
    public func url(of id: DocID) throws -> URL {
        if let file = file(id) { return file.url }
        guard let known = records.catalog.known(id), !known.isGone else { throw Self.gone }
        return try folder(known.place).url(known.path)
    }

    public func url(ofFolder name: String, in place: Place.ID) throws -> URL { try folder(place).url(name) }

    /// 建好了、里面还什么都没有的。
    public func emptyFolders(in place: Place.ID) async -> [String] {
        (try? await folder(place).run { folder in
            folder.names(in: "").filter { name in
                !Skipped.hides(name) && folder.isFolder(name) && folder.names(in: name).allSatisfy(Skipped.isLitter)
            }
            .sorted()
        }) ?? []
    }

    /// 最外层建一个。返回真正用的名字。
    @discardableResult
    public func makeFolder(_ name: String, in place: Place.ID) async throws -> String { try await makeFolder(path: Self.folderName(name), in: place) }

    /// 哪一层都行，上面几层没有的一起建。返回真正用的位置。
    @discardableResult
    public func makeFolder(path: String, in place: Place.ID) async throws -> String {
        let path = try Self.folderPath(path)
        try await writable(place).run { [records] folder in
            do { try folder.makeFolder(path) } catch is Folder.Changed { throw Trouble(.exists, "已经有一个叫“\(Paths.name(path))”的了") }
            records.catalog.put(folder: path, in: place)
        }
        hub.docsChanged(place)
        return path
    }

    /// 不管在第几层，连里面的附件一起进回收站，都能还原。
    public func trashFolder(_ path: String, in place: Place.ID) async throws {
        _ = try writable(place)
        let path = try Paths.check(path)
        if let laters = try ledger(place)?.laters(in: path), !laters.isEmpty {
            try await fetch(laters.map(\.path), in: place)
        }
        try await surveyed(place)
        let inside = records.catalog.files(under: path, in: place), known = inside.compactMap { records.catalog.id(at: $0, in: place) }
        binned.formUnion(known)
        let rest: [String]
        do {
            rest = try await discard(inside, in: place) { [records] files in
                let date = Date.now
                for item in try files.list(path).items { try files.trash(item.path, date: date) }
                files.sweep(folder: path)
                records.forget(known.filter { records.catalog.row($0) != nil })
                records.catalog.drop(path, in: place)
                let rest = files.isFolder(path) ? files.names(in: path) : []
                if !rest.isEmpty { records.catalog.put(folder: path, in: place) }
                return rest
            }
        } catch {
            binned.subtract(known)
            try? await survey(place)
            throw error
        }
        wrote(in: place)
        // 看不见的不替人删，也不能装作删干净了。
        if let first = rest.first { throw Trouble(.other, "看得见的都进了回收站，“\(Paths.name(path))”里还有藏着的文件（\(first)），文件夹留着了") }
    }
}
