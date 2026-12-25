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
    private val ledger: Ledger? = null,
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
            catalog.look(place)
            it.list().also { list ->
                addLaters(list)
                states = states()
            }
        }

        // 一看完名字就说一声，树先出来，内容慢慢读。
        val settled = away { catalog.settle(listing, place) }
        val aside = settled.aside
        if (settled.isNew) changed()
        val docs = LinkedHashMap<String, Folder.Item>()
        // 两个名字只差重音字母拼法的，只认前一个。
        for (item in listing.items) if (Paths.isDoc(item.path) && item.path !in aside) docs.putIfAbsent(item.path.canon(), item)

        val lost = known.filter { (key, row) -> key !in docs && !listing.hides(row.path) }.values
        // 文件还在、只是不归书架管了的，也算不在了。
        val gone = if (lost.isEmpty()) emptyList() else folder.run { folder -> lost.filter { it.path in aside || Skipped.hidesPath(it.path) || !folder.has(it.path) } }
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
        return incoming + papers(listing)
    }

    /** 打开过的文字文件里，内容在别处变过的。 */
    private suspend fun papers(listing: Folder.Listing): List<DocID> {
        val known = catalog.papers(place).filter { it.hash.isNotEmpty() }.associateBy { it.path }
        if (known.isEmpty()) return emptyList()
        val work = listing.items.filter { item -> known[item.path]?.let { !item.isAway && (item.stamp.isEmpty() || it.stamp != item.stamp) } ?: false }
        if (work.isEmpty()) return emptyList()
        return folder.run { folder ->
            work.mapNotNull { item ->
                val paper = known.getValue(item.path)
                val hash = try {
                    Digest.version(folder.read(item.path))
                } catch (_: Trouble) {
                    return@mapNotNull null
                }
                // 看的这会儿应用自己又存过，那不算别处改的。
                if (catalog.paper(paper.id) != paper) return@mapNotNull null
                catalog.note(item, hash, paper.id)
                paper.id.takeIf { hash != paper.hash }
            }
        }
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
        if (item.isAway || item.isLater) return Catalog.Seen(item)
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

    private fun addLaters(listing: Folder.Listing) {
        val laters = runCatching { ledger?.laters() }.getOrNull().orEmpty()
        if (laters.isEmpty()) return
        val here = listing.items.mapTo(HashSet()) { it.path.canon() }
        val folders = listing.folders.mapTo(HashSet()) { it.canon() }
        for (one in laters) {
            if (one.path.canon() in here) continue
            var f = Paths.folder(one.path)
            while (f.isNotEmpty() && folders.add(f.canon())) {
                listing.folders.add(f)
                f = Paths.folder(f)
            }
            listing.items.add(
                Folder.Item(
                    path = one.path,
                    size = maxOf(0L, one.version.size),
                    stamp = "",
                    modified = one.version.modified ?: java.time.Instant.EPOCH,
                    isLater = true,
                ),
            )
        }
    }

    private companion object {
        const val BATCH = 32
        val WIDTH = (Runtime.getRuntime().availableProcessors() - 1).coerceIn(2, 6)
    }
}
