import Foundation
import MarkioText

/// 改文件的时候顺手要记的几本账：目录、索引、历史。都在文件写好以后再记，记不上不算没写成。
struct Records: Sendable {
    let catalog: Catalog
    let index: Index
    let history: History

    /// 刚写好的一个，返回它是哪一篇、哪一版。文档进目录和索引，别的只记大小和时间，打开过的才有编号。
    @discardableResult
    func note(_ path: String, _ data: Data, in place: Place.ID, id: DocID?, _ folder: Folder) throws -> (id: DocID?, version: String) {
        guard let item = folder.item(path) else { throw Trouble(.notFound, "“\(Paths.name(path))”刚写好就不见了") }
        if let id, catalog.paper(id) != nil {
            let version = Folder.version(data)
            catalog.note(item, hash: version, of: id)
            return (id, version)
        }
        guard Paths.isDoc(path) else {
            catalog.put(item, in: place)
            return (nil, "")
        }
        let row = shelve(item, data, in: place, id: id)
        return (row.id, row.hash)
    }

    /// 当成文档记下。
    @discardableResult
    func shelve(_ item: Folder.Item, _ data: Data, in place: Place.ID, id: DocID?) -> Catalog.Row {
        let reading = Reading(data)
        let row = catalog.note(item, reading, in: place, id: id)
        try? index.put([Index.Entry(row: row, reading: reading)])
        return row
    }

    /// 盖掉之前留一份。`always` 是不管隔了多久都要留。
    func keep(_ data: Data, of id: DocID, always: Bool = false) {
        if !always, (try? history.isTooSoon(data.count, of: id)) == true { return }
        guard let text = try? TextCodec.decode(data).text else { return }
        try? history.keep(text, of: id, always: always)
    }

    /// 同步时要盖掉的。文字文件没打开过也留。
    func keep(_ data: Data, at path: String, in place: Place.ID) {
        if let row = catalog.row(at: path, in: place) { return keep(data, of: row.id) }
        if FileNode.Kind(file: Paths.name(path)) == .text { keep(data, of: catalog.paper(at: path, in: place).id) }
    }

    /// 刚挪好的一个文件，或者整个文件夹。
    func moved(_ old: String, to new: String, isFolder: Bool, in place: Place.ID, _ folder: Folder) throws {
        if isFolder { return catalog.rename(folder: old, to: new, try folder.list(new), in: place) }
        guard let item = folder.item(new) else { return }
        let id = catalog.id(at: old, in: place), isShelved = catalog.row(at: old, in: place) != nil
        catalog.rename(old, to: item, in: place)
        // 索引里记着名字，要跟着换。文字文件改名成了文档的，从这时起进书架。
        if Paths.isDoc(new), isShelved || !Paths.isDoc(old), let data = try? folder.read(new) { shelve(item, data, in: place, id: id) }
    }

    /// 刚从 `path` 拿走的一个。
    func forget(_ path: String, in place: Place.ID) {
        if let row = catalog.row(at: path, in: place) { forget([row.id]) }
        catalog.drop(path, in: place)
    }

    func forget(_ ids: [DocID]) {
        catalog.lose(ids)
        try? index.remove(ids)
    }
}
