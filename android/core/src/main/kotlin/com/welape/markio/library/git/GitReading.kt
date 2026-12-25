package com.welape.markio.library.git

import com.welape.markio.library.Paths
import com.welape.markio.library.RemoteFile
import com.welape.markio.library.Trouble
import com.welape.markio.library.Web
import kotlinx.coroutines.CompletableDeferred

/** 取文件：要取的先说好，几个、几百个合在一次请求里。取来的一批放在磁盘上，用一个读一个。 */
internal class GitReading(private val line: GitLine) {
    /** 合在一起要的几个。头一个来取的去要，别的等它。 */
    private class Batch(val ids: List<String>, val helping: Helping?) {
        val done = CompletableDeferred<Unit>()
        var isGoing = false
    }

    /**
     * 一次要几个合适。目录里没写大小，先照平常的估，以后照真取来的算。断过的就少要一点：一批里断一个就全白取了，慢的网上永远取不完。
     *
     * `each` 是一个大概多大，`most` 是一次大概要多少字节。
     */
    private class Helping(private var each: Long, private var most: Long) {
        private var isShaky = false

        val count: Int get() = (most / each).coerceIn(1, MOST_FILES).toInt()

        fun went(count: Int, size: Long) {
            each = maxOf(1, size / count)
            most = minOf(MOST_BYTES, if (isShaky) most + most / 8 else most * 2)
        }

        fun broke(count: Int) {
            isShaky = true
            most = maxOf(1, count / 2) * each
        }

        private companion object {
            const val MOST_FILES = 200L
            const val MOST_BYTES = 16L shl 20
        }
    }

    /** 取来的一包，里面还有几个没人拿走、几个正在读。都完了就关上。 */
    private class Shelf(val pack: GitPack, var left: Int) {
        var readers = 0
    }

    /** 文字和别的分开要：字先到，图慢慢来，图断了也不连累字。 */
    private val docs = Helping(16L shl 10, 16L shl 20)
    private val others = Helping(1L shl 20, 4L shl 20)

    /** 接下来要取的，一样的内容只算一次，和它们排在第几个。 */
    private var wanted: List<Pair<String, Helping>> = emptyList()
    private val places = HashMap<String, Int>()
    private val batches = HashMap<String, Batch>()

    /** 同样的内容可能有几个文件都要，都拿走了才扔。 */
    private val uses = HashMap<String, Int>()

    /** 已经取来、还没人拿走的。 */
    private val spare = HashMap<String, Shelf>()

    /** 单独要也要不到的。 */
    private val failed = HashMap<String, Trouble>()

    /** 取来才知道太大、这台设备拿不住的。同一个编号内容不会变，记下来不再取。 */
    val huge = HashSet<String>()

    /** 有新认出来的，还没记下。 */
    @Volatile var hasNews = false

    /** 从头来一趟，上一趟剩下的都不要了。 */
    @Synchronized
    fun clear() {
        spare.values.toSet().forEach { it.pack.close() }
        spare.clear()
        failed.clear()
        plan(emptyList())
    }

    private fun plan(files: List<Pair<String, Helping>>) {
        wanted = files
        places.clear()
        batches.clear()
        uses.clear()
    }

    /** 接下来要取哪些、照什么先后。 */
    @Synchronized
    fun expect(files: List<RemoteFile>) {
        val all = ArrayList<Pair<String, Helping>>()
        plan(all)
        for (file in files) {
            val id = file.version.tag?.takeIf { it !in huge } ?: continue
            uses[id] = (uses[id] ?: 0) + 1
            if (places.putIfAbsent(id, all.size) == null) all += id to if (Paths.isDoc(file.path)) docs else others
        }
    }

    /** 跟着目录一起来的文件，这一趟留着用。 */
    @Synchronized
    fun keep(pack: GitPack) {
        val shelf = Shelf(pack, pack.blobs.size)
        for (id in pack.blobs) spare[id] = shelf
        if (shelf.left == 0) pack.close()
    }

    suspend fun blob(id: String): ByteArray {
        while (true) {
            var mine: Batch? = null
            var ready: Shelf? = null
            var batch: Batch? = null
            synchronized(this) {
                ready = spare[id]?.also { it.readers++ }
                if (ready == null) {
                    if (id in huge) throw heavy()
                    failed[id]?.let { throw it }
                    batch = (batches[id] ?: gather(id)).also { if (!it.isGoing) mine = it }
                    mine?.isGoing = true
                }
            }
            ready?.let { return take(id, it) }
            val going = mine ?: batch!!.done.await().let { null } ?: continue
            try {
                bring(going)
                going.done.complete(Unit)
            } catch (error: Throwable) {
                going.done.completeExceptionally(error)
                throw error
            }
        }
    }

    /** 拿走一份。最后一个要它的拿走以后就不留了。 */
    private fun take(id: String, shelf: Shelf): ByteArray {
        try {
            return shelf.pack.read(id)?.data ?: throw Trouble(Trouble.Code.BadServer, "服务器没有给要的文件")
        } catch (trouble: Trouble) {
            if (trouble.code == Trouble.Code.TooLarge) synchronized(this) { avoid(id) }
            throw trouble
        } finally {
            synchronized(this) {
                shelf.readers -= 1
                val left = (uses[id] ?: 1) - 1
                uses[id] = left
                if (left <= 0 && spare.remove(id) != null) {
                    // 拿走以后又有人要的，重新去取。
                    batches.remove(id)
                    shelf.left -= 1
                }
                if (shelf.left <= 0 && shelf.readers == 0) shelf.pack.close()
            }
        }
    }

    private fun avoid(id: String) {
        huge += id
        hasNews = true
    }

    private fun heavy() = Web.tooLarge("对面的文件")

    /** 连着排在它后面、同一类的，凑够一份一起要。用到才凑，前面取得顺不顺就用得上了。 */
    private fun gather(id: String): Batch {
        val ids = arrayListOf(id)
        // 没说好要的（仓库里的两份规矩），单独要，也不拿它的大小去估别的。
        val at = places[id] ?: return together(ids, null)
        val helping = wanted[at].second
        fun isFree(other: Pair<String, Helping>) = other.second === helping && other.first !in batches && other.first !in spare && (uses[other.first] ?: 0) > 0
        // 几个一起来取的时候，排在后面的可能先到一步：紧挨着的前几个也捎上，不让它们各跑一趟。
        for (before in at - 1 downTo maxOf(0, at - 8)) if (ids.size < helping.count && isFree(wanted[before])) ids.add(0, wanted[before].first) else break
        for (next in at + 1 until wanted.size) {
            if (ids.size >= helping.count || wanted[next].second !== helping) break
            if (isFree(wanted[next])) ids += wanted[next].first
        }
        return together(ids, helping)
    }

    private fun together(ids: List<String>, helping: Helping?): Batch = Batch(ids, helping).also { batch -> for (id in ids) batches[id] = batch }

    private suspend fun bring(batch: Batch) {
        val ids = batch.ids
        val pack = try {
            line.fetch(GitWire.askFetch(line.home!!.talents, ids, isWhole = false))
        } catch (trouble: Trouble) {
            return synchronized(this) {
                val isSplit = trouble.code == Trouble.Code.TooLarge || GitWire.isSaid(trouble)
                if (isSplit && ids.size == 1) {
                    failed[ids[0]] = trouble
                } else if (isSplit) {
                    // 太大了，或者里面有一个对面没有：拆开来要，不让一个连累一批。用到哪一半才取哪一半。
                    if (trouble.code == Trouble.Code.TooLarge) batch.helping?.broke(ids.size)
                    together(ids.take(ids.size / 2), batch.helping)
                    together(ids.drop(ids.size / 2), batch.helping)
                } else {
                    if (trouble.isAway || trouble.code == Trouble.Code.BadServer) batch.helping?.broke(ids.size)
                    throw trouble
                }
            }
        }
        synchronized(this) {
            val found = pack.blobs
            val shelf = Shelf(pack, 0)
            for (id in ids) {
                if (id in found) {
                    spare[id] = shelf
                    shelf.left += 1
                } else if (pack.hasHuge) {
                    avoid(id)
                } else {
                    failed[id] = Trouble(Trouble.Code.BadServer, "服务器没有给要的文件")
                }
            }
            batch.helping?.went(ids.size, pack.weight)
            if (shelf.left == 0) pack.close()
        }
    }
}
