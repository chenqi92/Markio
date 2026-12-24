package com.welape.markio.library

/** 改文件的时候顺手要记的几本账：目录、索引、历史。都在文件写好以后再记，记不上不算没写成。 */
internal class Records(val catalog: Catalog, val index: Index, val history: History) : AutoCloseable {
    /** 刚写好的一个是哪一篇、哪一版。没有编号的 [id] 是空的。 */
    class Noted(val id: DocID?, val version: String)

    /** 刚写好的一个。文档进目录和索引，别的只记大小和时间，打开过的才有编号。 */
    fun note(path: String, data: ByteArray, place: PlaceID, id: DocID?, folder: Folder): Noted {
        val item = folder.item(path) ?: throw Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”刚写好就不见了")
        if (id != null && catalog.paper(id) != null) {
            val version = Digest.version(data)
            catalog.note(item, version, id)
            return Noted(id, version)
        }
        if (!Paths.isDoc(path)) {
            catalog.put(item, place)
            return Noted(null, "")
        }
        return shelve(item, data, place, id).let { Noted(it.id, it.hash) }
    }

    /** 当成文档记下。 */
    fun shelve(item: Folder.Item, data: ByteArray, place: PlaceID, id: DocID?): Catalog.Row {
        val reading = Reading(data)
        val row = catalog.note(item, reading, place, id)
        passing { index.put(listOf(Index.Entry(row, reading))) }
        return row
    }

    /** 盖掉之前留一份。`isAlways` 是不管隔了多久都要留。 */
    fun keep(data: ByteArray, id: DocID, isAlways: Boolean = false) {
        passing {
            if (!isAlways && history.isTooSoon(data.size, id)) return
            history.keep(decoded(data)?.text ?: return, id, isAlways = isAlways)
        }
    }

    /** 同步时要盖掉的。文字文件没打开过也留。 */
    fun keep(data: ByteArray, path: String, place: PlaceID) {
        val row = catalog.row(path, place)
        if (row != null) keep(data, row.id) else if (FileNode.Kind.of(path) == FileNode.Kind.TEXT) keep(data, catalog.paper(path, place).id)
    }

    /** 刚挪好的一个文件，或者整个文件夹。 */
    fun moved(old: String, new: String, isFolder: Boolean, place: PlaceID, folder: Folder) {
        if (isFolder) return catalog.renameFolder(old, new, folder.list(new), place)
        val item = folder.item(new) ?: return
        val id = catalog.id(old, place)
        val isShelved = catalog.row(old, place) != null
        catalog.rename(old, item, place)
        // 索引里记着名字，要跟着换。文字文件改名成了文档的，从这时起进书架。
        if (Paths.isDoc(new) && (isShelved || !Paths.isDoc(old))) shelve(item, folder.read(new), place, id)
    }

    /** 刚从 `path` 拿走的一个。 */
    fun forget(path: String, place: PlaceID) {
        catalog.row(path, place)?.let { forget(listOf(it.id)) }
        catalog.drop(path, place)
    }

    fun forget(ids: List<DocID>) {
        catalog.lose(ids)
        passing { index.remove(ids) }
    }

    override fun close() {
        catalog.close()
        index.close()
        history.close()
    }
}

/** 账本这一下没记上就算了，文件已经写好了。 */
internal inline fun passing(work: () -> Unit) {
    try {
        work()
    } catch (_: Database.Failure) {
        // 下一遍看磁盘会发现对不上，再补。
    }
}
