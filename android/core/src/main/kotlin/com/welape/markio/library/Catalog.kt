package com.welape.markio.library

import com.welape.markio.text.Links
import com.welape.markio.text.byCode
import com.welape.markio.text.canon
import java.io.File
import java.nio.ByteBuffer
import java.time.Instant
import java.util.UUID
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/**
 * 有哪些文档，各自叫什么、在哪里。
 *
 * 都放在内存里，另存一份在盘上，下次打开不用重读每个文件。存不进去不算错：下次多读几个文件就补回来了。
 * 按位置查的名单，键都过了 `canon()`。
 */
internal class Catalog(file: File) : AutoCloseable {
    data class Row(
        val id: DocID,
        val place: PlaceID,
        val path: String,
        /** 文件的大小和时间，没变就不用重读。空的是内容还没下载到这台设备上。 */
        val stamp: String = "",
        val hash: String = "",
        val title: String? = null,
        val excerpt: String = "",
        val words: Int = 0,
        val aliases: List<String> = emptyList(),
        val modified: Instant = Instant.now(),
        val opened: Instant? = null,
        /** 什么时候不见的。留着这一行，回来的时候还认得是同一篇。 */
        val gone: Instant? = null,
    ) {
        /** 索引里的那一份是不是这个样子。 */
        val state: String get() = "$hash $path"
    }

    /** 在盘上看到的一篇。没下载的没有内容。 */
    class Seen(val item: Folder.Item, val reading: Reading? = null)

    /** 真的记下的一篇。`isIncoming` 是在别处改过内容。 */
    class Taken(val row: Row, val reading: Reading?, val isIncoming: Boolean)

    private data class Spot(val place: PlaceID, val name: String)

    private val db = Database.precious(file, layout = 1, schema = listOf(SCHEMA))
    private val lock = ReentrantLock()
    private var isLoaded = false
    private val rows = HashMap<DocID, Row>()
    private val paths = HashMap<PlaceID, HashMap<String, DocID>>()

    /** 不见了的，按原来的位置和内容找。 */
    private val lostPaths = HashMap<Spot, DocID>()
    private val lostHashes = HashMap<Spot, DocID>()

    /** 冲突副本，和它原来那一篇的位置。 */
    private val copies = HashMap<DocID, String>()
    private val others = HashMap<PlaceID, HashSet<String>>()
    private val names = HashMap<PlaceID, Links.Catalog>()
    private var sorted: List<DocCard>? = null

    override fun close() = db.close()

    /** 第一次用到才读，打开应用时不等它。 */
    private inline fun <T> use(work: () -> T): T = lock.withLock {
        if (!isLoaded) load()
        work()
    }

    private fun load() {
        isLoaded = true
        val all = try {
            db.rows("SELECT $COLUMNS FROM docs") { row ->
                Row(
                    row.id(0) ?: return@rows null, row.id(1) ?: return@rows null, row.text(2), row.text(3), row.text(4), row.maybe(5), row.text(6), row.int(7),
                    row.text(8).split('\n').filter { it.isNotEmpty() }, row.date(9) ?: Instant.EPOCH, row.date(10), row.date(11),
                )
            }
        } catch (_: Database.Failure) {
            return
        }
        val oldest = Instant.now().minusSeconds(PATIENCE)
        for (row in all.filterNotNull()) {
            if (row.gone != null && row.gone < oldest) passing { db.run("DELETE FROM docs WHERE id = ?", row.id) } else insert(row)
        }
    }

    // 取

    fun row(id: DocID): Row? = last(id)?.takeIf { it.gone == null }

    /** 不见了的也算，还在等它回来。 */
    fun last(id: DocID): Row? = use { rows[id] }

    fun row(path: String, place: PlaceID): Row? = use { at(path, place) }

    private fun at(path: String, place: PlaceID): Row? = paths[place]?.get(path.canon())?.let { rows[it] }

    fun rows(place: PlaceID): Map<String, Row> = use { paths[place].orEmpty().mapValues { rows.getValue(it.value) } }

    fun card(id: DocID): DocCard? = use { row(id)?.let(::card) }

    /** 最近改的在前。 */
    fun cards(): List<DocCard> = use {
        sorted ?: paths.values.flatMap { it.values }.map { card(rows.getValue(it)) }
            .sortedWith(compareByDescending<DocCard> { it.modified }.thenBy(byCode) { it.path })
            .also { sorted = it }
    }

    private fun card(row: Row) = DocCard(
        row.id, row.place, row.path, row.title ?: Paths.stem(row.path), row.excerpt, row.modified, row.opened, row.words,
        copies[row.id]?.let { paths[row.place]?.get(it) },
    )

    /** 找链接用的名单：文档、附件和别名都在里面。拿去只查不改。 */
    fun links(place: PlaceID): Links.Catalog = use {
        names.getOrPut(place) {
            val docs = paths[place].orEmpty().values.map { rows.getValue(it) }
            val out = Links.Catalog(docs.map { it.path } + others[place].orEmpty())
            for (doc in docs) for (alias in doc.aliases) out.addAlias(alias, doc.path)
            out
        }
    }

    // 记

    /**
     * 看过一遍磁盘以后记下来。`known` 是看之前的样子：这期间又变过的不动，那是更新的。
     *
     * `missing` 是没看到的那些，按内容分好，内容一样的就是它改了名。
     */
    fun record(seen: List<Seen>, place: PlaceID, known: Map<String, Row>, missing: Map<String, MutableList<Row>>): List<Taken> = use {
        val out = ArrayList<Taken>()
        for (one in seen) {
            val hash = one.reading?.hash.orEmpty()
            val now = at(one.item.path, place)
            val before = known[one.item.path.canon()]
            if (now?.stamp != before?.stamp || now?.id != before?.id) continue
            var old = now
            if (old == null && one.item.size > 0) {
                val match = missing[hash]?.removeLastOrNull()
                // 这期间在应用里动过的，已经不是没看到的那一篇了。
                old = match?.let { rows[it.id] }?.takeIf { it.gone == null && it.path == match.path && it.stamp == match.stamp }
            }
            val row = put(one, place, old)
            out.add(Taken(row, one.reading, now != null && now.hash.isNotEmpty() && hash.isNotEmpty() && now.hash != hash))
        }
        store(out.map { it.row })
        out
    }

    /** 应用自己刚写好的一篇。 */
    fun note(item: Folder.Item, reading: Reading, place: PlaceID, id: DocID? = null): Row = use {
        put(Seen(item, reading), place, id?.let { rows[it] } ?: at(item.path, place)).also { store(listOf(it)) }
    }

    fun rename(id: DocID, item: Folder.Item): Unit = use {
        val row = rows[id]?.copy(path = item.path, stamp = item.stamp, gone = null) ?: return
        insert(row)
        store(listOf(row))
    }

    /** 不在了。`known` 给了的，这期间又变过的不算。 */
    fun lose(ids: Collection<DocID>, known: Map<DocID, Row> = emptyMap()) = use {
        val lost = ids.mapNotNull { id ->
            val row = rows[id]?.takeIf { it.gone == null } ?: return@mapNotNull null
            val before = known[id]
            if (before != null && (before.path != row.path || before.stamp != row.stamp)) null else row.copy(gone = Instant.now())
        }
        lost.forEach(::insert)
        store(lost)
    }

    fun open(id: DocID, date: Instant = Instant.now()): Unit = use {
        val row = row(id)?.copy(opened = date) ?: return
        rows[id] = row
        sorted = null
        store(listOf(row))
    }

    /** 文档以外的文件。只在内存里，看一遍磁盘就有了。 */
    fun setOthers(paths: HashSet<String>, place: PlaceID) {
        use {
            if (others[place] == paths) return
            others[place] = paths
            names.remove(place)
        }
    }

    fun addOther(path: String, place: PlaceID) {
        use {
            if (!others.getOrPut(place) { HashSet() }.add(path)) return
            // 给出去的那一份可能正有人在查，不能动它。
            names[place]?.let { names[place] = it.copy().apply { add(path) } }
        }
    }

    /** 断开了一处。行还留着，再连上时认得。 */
    fun close(place: PlaceID) = use {
        lose(paths[place].orEmpty().values.toList())
        paths.remove(place)
        others.remove(place)
        names.remove(place)
    }

    // 里面

    private fun put(seen: Seen, place: PlaceID, old: Row?): Row {
        val item = seen.item
        val base = old ?: found(item, seen.reading?.hash.orEmpty(), place) ?: Row(fresh(item.path, place), place, item.path)
        var row = base.copy(path = item.path, gone = null, modified = if (item.isAway && old != null) base.modified else item.modified)
        seen.reading?.let {
            row = row.copy(stamp = item.stamp, hash = it.hash, title = it.title, excerpt = it.excerpt, words = it.words, aliases = it.aliases)
        }
        insert(row)
        return row
    }

    /** 以前在这里待过的。先看位置，再看内容。 */
    private fun found(item: Folder.Item, hash: String, place: PlaceID): Row? {
        val id = lostPaths[Spot(place, item.path.canon())] ?: if (item.size > 0) lostHashes[Spot(place, hash)] else null
        return id?.let { rows[it] }
    }

    /** 从位置算出来：目录万一没了，重新建的还是同一个，历史也还对得上。 */
    private fun fresh(path: String, place: PlaceID): DocID {
        val bytes = ByteBuffer.wrap(Digest.sha256("$place ${path.canon()}".toByteArray()))
        val id = UUID(bytes.getLong(), bytes.getLong())
        return if (id in rows) UUID.randomUUID() else id
    }

    /** 放进内存里的几份名单。 */
    private fun insert(row: Row) {
        val old = rows[row.id]
        if (old != null) {
            paths[old.place]?.remove(old.path.canon(), old.id)
            lostPaths.remove(Spot(old.place, old.path.canon()), old.id)
            lostHashes.remove(Spot(old.place, old.hash), old.id)
        }
        rows[row.id] = row
        sorted = null
        if (row.gone != null) {
            lostPaths[Spot(row.place, row.path.canon())] = row.id
            if (row.hash.isNotEmpty()) lostHashes[Spot(row.place, row.hash)] = row.id
        } else {
            // 这个位置上原来记着别的一篇，它已经被盖掉了。
            paths[row.place]?.get(row.path.canon())?.let { if (it != row.id) lose(listOf(it)) }
            paths.getOrPut(row.place) { HashMap() }[row.path.canon()] = row.id
        }
        val original = Paths.clashOriginal(row.path)
        if (original == null) copies.remove(row.id) else copies[row.id] = original.canon()
        if (old?.path != row.path || old.aliases != row.aliases || old.gone != row.gone) names.remove(row.place)
    }

    private fun store(changed: List<Row>) {
        if (changed.isEmpty()) return
        passing {
            db.transaction {
                for (row in changed) {
                    db.run(
                        "INSERT OR REPLACE INTO docs ($COLUMNS) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)", row.id, row.place, row.path, row.stamp,
                        row.hash, row.title, row.excerpt, row.words, row.aliases.joinToString("\n"), row.modified, row.opened, row.gone,
                    )
                }
            }
        }
    }

    private companion object {
        /** 不见了这么久就不再等它回来。 */
        const val PATIENCE = 90 * 86_400L
        const val COLUMNS = "id, place, path, stamp, hash, title, excerpt, words, aliases, modified, opened, gone"
        const val SCHEMA = "CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, " +
            "words INTEGER, aliases TEXT, modified INTEGER, opened INTEGER, gone INTEGER)"
    }
}
