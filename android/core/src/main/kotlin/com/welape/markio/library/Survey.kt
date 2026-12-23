package com.welape.markio.library

import com.welape.markio.text.canon
import java.util.concurrent.atomic.AtomicInteger
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive

/** 看一遍文件夹，把目录和索引补到和磁盘一样。没变的文件只看时间，不重读。 */
internal class Survey(
    private val place: PlaceID, private val folder: Folder, private val records: Records,
    /** 有新的可以看了。第一次文件很多时，边看边出来。 */
    private val changed: () -> Unit,
) {
    private val catalog = records.catalog
    private var known: Map<String, Catalog.Row> = emptyMap()
    private var states: Map<DocID, String>? = null
    private val incoming = ArrayList<DocID>()

    /** 返回内容在别处变过的那几篇。 */
    suspend fun run(): List<DocID> {
        val listing = folder.run {
            // 先记下目录的样子再去看磁盘。这中间应用自己写过的会和它对不上，就不拿看到的去盖。
            known = catalog.rows(place)
            it.list().also { states = states() }
        }

        val docs = LinkedHashMap<String, Folder.Item>()
        val others = HashSet<String>()
        for (item in listing.items) {
            // 两个名字只差重音字母拼法的，只认前一个。
            if (Paths.isDoc(item.path)) docs.putIfAbsent(item.path.canon(), item) else others.add(item.path)
        }
        catalog.setOthers(others, place)

        val lost = known.filter { (key, row) -> key !in docs && !listing.hides(row.path) }.values
        val gone = if (lost.isEmpty()) emptyList() else folder.run { folder -> lost.filter { folder.item(it.path) == null } }
        val missing = gone.groupByTo(HashMap()) { it.hash }
        val work = docs.filter { (key, item) ->
            val row = known[key] ?: return@filter true
            !item.isAway && (item.stamp.isEmpty() || row.stamp != item.stamp || !isIndexed(row))
        }.values.sortedByDescending { it.modified }
        read(work.chunked(BATCH), missing)
        currentCoroutineContext().ensureActive()

        folder.run {
            catalog.lose(gone.map { it.id }, gone.associateBy { it.id })
            val live = catalog.rows(place).values.mapTo(HashSet()) { it.id }
            val stale = states?.keys.orEmpty().filter { it !in live }
            passing { records.index.remove(stale) }
            if (gone.isNotEmpty() || stale.isNotEmpty()) changed()
        }
        return incoming
    }

    /** 索引开不了的时候只管目录，不能每一遍都把全部文件重读一次。 */
    private fun isIndexed(row: Catalog.Row): Boolean = states?.let { it[row.id] == row.state } ?: true

    private fun states(): Map<DocID, String>? = try {
        records.index.states(place)
    } catch (_: Database.Failure) {
        null
    }

    /** 几批一起读，读完一批记一批。 */
    private suspend fun read(batches: List<List<Folder.Item>>, missing: HashMap<String, MutableList<Catalog.Row>>) = coroutineScope {
        val next = AtomicInteger()
        repeat(minOf(WIDTH, batches.size)) {
            async {
                while (true) {
                    ensureActive()
                    val batch = batches.getOrNull(next.getAndIncrement()) ?: break
                    val seen = folder.run { folder -> batch.mapNotNull { look(it, folder) } }
                    folder.run { synchronized(incoming) { take(seen, missing) } }
                }
            }
        }
    }

    private fun look(item: Folder.Item, folder: Folder): Catalog.Seen? {
        if (item.isAway) return Catalog.Seen(item)
        val reading = try {
            Reading(folder.read(item.path))
        } catch (_: Trouble) {
            // 刚被拿走的，下一遍再说。
            return null
        }
        // 系统说不清变没变的，每次都读了，没变就当没看见。
        val row = known[item.path.canon()]
        return if (item.stamp.isEmpty() && row != null && row.hash == reading.hash && isIndexed(row)) null else Catalog.Seen(item, reading)
    }

    private fun take(seen: List<Catalog.Seen>, missing: Map<String, MutableList<Catalog.Row>>) {
        val taken = catalog.record(seen, place, known, missing)
        // 索引坏了不耽误目录，下一遍会发现对不上，再补。
        passing { records.index.put(taken.mapNotNull { one -> one.reading?.let { Index.Entry(one.row, it) } }) }
        if (taken.isNotEmpty()) changed()
        taken.filter { it.isIncoming }.mapTo(incoming) { it.row.id }
    }

    private companion object {
        const val BATCH = 32
        val WIDTH = (Runtime.getRuntime().availableProcessors() - 1).coerceIn(2, 6)
    }
}
