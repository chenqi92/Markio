import Foundation
import MarkioText

/// 文件树，和文档以外的文字文件。
extension Library {
    /// 一处来源的全部文件。
    ///
    /// 刚打开应用时先给上次记得的（`isPartial`），看完磁盘会说一声 `.docs`，再来要一份就全了。以后哪里变了也说一声。
    public func tree(of place: Place.ID) async throws -> FileTree {
        guard sites[place] != nil else { throw Self.unknown }
        // 几万个文件要摆一会儿，不占着资料库。
        let tree = await withCheckedContinuation { done in
            DispatchQueue.global(qos: .userInitiated).async { [catalog = records.catalog] in done.resume(returning: catalog.tree(in: place)) }
        }
        // 没人在看磁盘的话，去看一遍。
        if tree.isPartial, !isStarted { Task { try? await survey(place) } }
        return tree
    }

    /// 一个文件的编号。同一个文件每次都一样，改了名也还是它。
    public func id(of path: String, in place: Place.ID) async throws -> DocID {
        let path = try Paths.check(path)
        if let known = records.catalog.id(at: path, in: place) { return known }
        if file(place) == nil, ((try? ledger(place)?.later(at: path)) ?? nil) != nil {
            return records.catalog.paper(at: path, in: place).id
        }
        return try await folder(place).run { [records] folder in
            guard let item = folder.item(path) else { throw Trouble(.notFound, "“\(Paths.name(path))”不在了") }
            // 刚冒出来、还没读到的文档。代码工程里的依赖不进书架，当文字文件看。
            guard Paths.isDoc(path), records.catalog.node(at: path, in: place)?.isAside != true else { return records.catalog.paper(at: path, in: place).id }
            return records.shelve(item, try folder.read(path), in: place, id: nil).id
        }
    }

    /// 打开来源里的任何一个文字文件，文档也行。以后读、存、改名、以前的版本都用它的编号，和文档一样。
    ///
    /// 不是文字的、认不出编码的报 `unreadable`，后一种可以给个 `encoding` 再试。
    public func open(path: String, in place: Place.ID, as encoding: TextCodec.Encoding? = nil) async throws -> OpenedDoc {
        let id = try await id(of: path, in: place)
        guard let encoding else { return try await open(id) }
        let opened = try await reopen(id, as: encoding)
        visit(opened.card)
        return opened
    }

    func card(_ paper: Catalog.Paper) -> DocCard {
        let node = records.catalog.node(at: paper.path, in: paper.place)
        let original = Self.clashOriginal(of: paper.path).flatMap { records.catalog.isMissing($0, in: paper.place) ? nil : records.catalog.paper(at: $0, in: paper.place).id }
        return DocCard(
            id: paper.id, place: paper.place, path: paper.path, name: FileNode(paper.path).name, excerpt: "", modified: node?.modified ?? .now, original: original)
    }
}
