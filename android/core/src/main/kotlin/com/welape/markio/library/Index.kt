package com.welape.markio.library

import com.welape.markio.text.Links
import com.welape.markio.text.lowered
import java.io.File
import java.text.Normalizer
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/** 搜索、反向链接、标签、待办。全部能从原件重新算出来，坏了就扔掉重来，不影响读写。 */
internal class Index(private val file: File) : AutoCloseable {
    /** 要放进来的一篇。 */
    class Entry(val row: Catalog.Row, val reading: Reading)

    /** 写的时候也能查：各用各的连接。 */
    private class Ends(file: File) {
        val writing = Database.disposable(file, LAYOUT, SCHEMA)
        val reading = Database.disposable(file, LAYOUT, SCHEMA)

        fun close() {
            writing.close()
            reading.close()
        }
    }

    private val lock = ReentrantLock()
    private var ends: Ends? = null
    private var resets = 0
    private var isEmptied = false

    override fun close() = lock.withLock {
        ends?.close()
        ends = null
    }

    /** 刚才扔掉重来过，要把文档都再读一遍。问过一次就算知道了。 */
    fun takeEmptied(): Boolean = lock.withLock { isEmptied.also { isEmptied = false } }

    private fun open(): Ends = lock.withLock { ends ?: Ends(file).also { ends = it } }

    private fun <T> use(isWriting: Boolean, work: (Database) -> T): T {
        val used = open()
        try {
            return work(if (isWriting) used.writing else used.reading)
        } catch (failure: Database.Failure) {
            if (failure.isPassing) throw failure
            lock.withLock {
                // 别的线程可能已经换过了。
                if (ends !== used || resets >= 5) return@withLock
                used.close()
                Database.delete(file)
                ends = null
                isEmptied = true
                resets += 1
            }
            return open().let { work(if (isWriting) it.writing else it.reading) }
        }
    }

    /** 查的时候用。 */
    fun <T> read(work: (IndexReader) -> T): T = use(isWriting = false) { work(IndexReader(it)) }

    // 放进去

    /** 这一处各篇的样子，和目录里对不上的就要重新读。 */
    fun states(place: PlaceID): Map<DocID, String> = use(isWriting = false) { db ->
        db.rows("SELECT doc, state FROM docs WHERE place = ?", place) { row -> row.id(0)?.let { it to row.text(1) } }.filterNotNull().toMap()
    }

    fun put(entries: List<Entry>) {
        if (entries.isEmpty()) return
        use(isWriting = true) { db -> db.transaction { for (entry in entries) put(entry, db) } }
    }

    private fun put(entry: Entry, db: Database) {
        val row = entry.row
        val reading = entry.reading
        val old = remove(row.id, db)
        val names = folded(listOf(row.title.orEmpty(), Paths.stem(row.path)) + row.aliases).filter { it.isNotEmpty() }.joinToString(WALL)
        db.run("INSERT INTO docs (key, doc, place, state, names) VALUES (?, ?, ?, ?, ?)", old, row.id, row.place, row.state, names)
        val key = old ?: db.lastID
        db.run("INSERT INTO words (rowid, names, body) VALUES (?, ?, ?)", key, names, folded(reading.blocks.map { it.text }).joinToString(WALL))
        reading.blocks.forEachIndexed { seq, it ->
            db.run("INSERT INTO blocks VALUES (?, ?, ?, ?, ?, ?, ?, ?)", key, seq, it.kind.code, it.range.start, it.range.end, it.text, reading.clean[seq], reading.leads[seq])
        }
        for (link in reading.links) {
            db.run("INSERT INTO links VALUES (?, ?, ?, ?, ?, ?)", key, tail(link.target), link.target, link.label, link.range.start, link.range.end)
        }
        for (tag in reading.tags) {
            // `工作/周报` 也算 `工作`。
            val parts = tag.split('/').filter { it.isNotEmpty() }
            for (count in 1..parts.size) {
                val name = parts.take(count).joinToString("/")
                db.run("INSERT OR IGNORE INTO tags VALUES (?, ?, ?)", key, tagKey(name), name)
            }
        }
        for (todo in reading.todos) db.run("INSERT INTO todos VALUES (?, ?, ?)", key, todo.mark, todo.text)
    }

    fun remove(ids: Collection<DocID>) {
        if (ids.isEmpty()) return
        use(isWriting = true) { db -> db.transaction { for (id in ids) remove(id, db) } }
    }

    fun remove(place: PlaceID) = remove(states(place).keys)

    private fun remove(id: DocID, db: Database): Long? {
        val (key, names) = db.rows("SELECT key, names FROM docs WHERE doc = ?", id) { it.long(0) to it.text(1) }.firstOrNull() ?: return null
        val texts = db.rows("SELECT text FROM blocks WHERE doc = ? ORDER BY seq", key) { it.text(0) }
        db.run("INSERT INTO words (words, rowid, names, body) VALUES ('delete', ?, ?, ?)", key, names, folded(texts).joinToString(WALL))
        db.run("DELETE FROM docs WHERE key = ?", key)
        for (table in listOf("blocks", "links", "tags", "todos")) db.run("DELETE FROM $table WHERE doc = ?", key)
        return key
    }

    companion object {
        private const val LAYOUT = 3

        /** 隔开几段的记号，免得上一段的末尾和下一段的开头连成一个词。 */
        private const val WALL = " ¶ "

        private fun folded(texts: List<String>): List<String> = texts.map { Fold(it).words }

        /** 链接和文档都按最后一段名字对，再细看到底指的是谁。 */
        fun tail(target: String): String = Links.key(if (Paths.isDoc(target)) Paths.stem(target) else Paths.name(target))

        fun tagKey(name: String): String = Normalizer.normalize(name, Normalizer.Form.NFKC).lowered()

        /** 全文索引不另存一份原文，删的时候要交回当初写进去的字，所以 `docs.names` 和 `blocks.text` 要留着。`blocks.clean` 是能发出去的样子，和 `text` 一样的空着。 */
        private val SCHEMA = listOf(
            "CREATE TABLE docs (key INTEGER PRIMARY KEY, doc TEXT UNIQUE, place TEXT, state TEXT, names TEXT)",
            "CREATE INDEX docs_place ON docs (place)",
            "CREATE TABLE blocks (doc INTEGER, seq INTEGER, kind TEXT, start INTEGER, end INTEGER, text TEXT, clean TEXT, lead INTEGER)",
            "CREATE INDEX blocks_doc ON blocks (doc, seq)",
            "CREATE TABLE links (doc INTEGER, tail TEXT, target TEXT, label TEXT, start INTEGER, end INTEGER)",
            "CREATE INDEX links_doc ON links (doc)",
            "CREATE INDEX links_tail ON links (tail)",
            "CREATE TABLE tags (doc INTEGER, key TEXT, name TEXT, PRIMARY KEY (doc, key)) WITHOUT ROWID",
            "CREATE INDEX tags_key ON tags (key)",
            "CREATE TABLE todos (doc INTEGER, mark INTEGER, text TEXT)",
            "CREATE INDEX todos_doc ON todos (doc)",
            "CREATE VIRTUAL TABLE words USING fts5(names, body, content = '', tokenize = 'ascii', prefix = '1')",
        )
    }
}
