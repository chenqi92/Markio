import Foundation
import MarkioText

/// 改文件的时候顺手要记的几本账：目录、索引、历史。都在文件写好以后再记，记不上不算没写成。
struct Records: Sendable {
    let catalog: Catalog
    let index: Index
    let history: History

    /// 刚写好的一篇。
    @discardableResult
    func note(_ path: String, _ data: Data, in place: Place.ID, id: DocID?, _ folder: Folder) throws -> Catalog.Row {
        guard let item = folder.item(path) else { throw Trouble(.notFound, "“\(Paths.name(path))”刚写好就不见了") }
        let reading = Reading(data)
        let row = catalog.note(item, reading, in: place, id: id)
        try? index.put([Index.Entry(row: row, reading: reading)])
        return row
    }

    /// 盖掉之前留一份。
    func keep(_ data: Data, of id: DocID) {
        guard let text = try? TextCodec.decode(data).text else { return }
        try? history.keep(text, of: id)
    }

    func keep(_ data: Data, at path: String, in place: Place.ID) {
        if let row = catalog.row(at: path, in: place) { keep(data, of: row.id) }
    }

    func forget(_ id: DocID) {
        catalog.lose([id])
        try? index.remove([id])
    }
}
