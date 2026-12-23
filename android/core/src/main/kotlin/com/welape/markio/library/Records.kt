package com.welape.markio.library

/** 改文件的时候顺手要记的几本账：目录、索引、历史。都在文件写好以后再记，记不上不算没写成。 */
internal class Records(val catalog: Catalog, val index: Index, val history: History) : AutoCloseable {
    /** 刚写好的一篇。 */
    fun note(path: String, data: ByteArray, place: PlaceID, id: DocID?, folder: Folder): Catalog.Row {
        val item = folder.item(path) ?: throw Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”刚写好就不见了")
        val reading = Reading(data)
        val row = catalog.note(item, reading, place, id)
        passing { index.put(listOf(Index.Entry(row, reading))) }
        return row
    }

    /** 盖掉之前留一份。 */
    fun keep(data: ByteArray, id: DocID) {
        val text = decoded(data)?.text ?: return
        passing { history.keep(text, id) }
    }

    fun keep(data: ByteArray, path: String, place: PlaceID) {
        catalog.row(path, place)?.let { keep(data, it.id) }
    }

    fun forget(id: DocID) {
        catalog.lose(listOf(id))
        passing { index.remove(listOf(id)) }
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
