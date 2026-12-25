package com.welape.markio.library.git

import com.welape.markio.library.Paths
import com.welape.markio.library.Refused
import com.welape.markio.library.RemoteVersion
import com.welape.markio.library.Trouble

/** 这一趟要写回去的，先都放在这里。文件一放进来就压好，手上不留着。 */
internal class GitBasket {
    /** `id` 空的是拿掉。`size` 是要传的有多大，抄来的、改名的是零，内容对面已经有了。 */
    private class Staged(val id: String?, val mode: String, val size: Long = 0)

    /** 压好的在哪里。 */
    private class Piece(val at: Long, val size: Long)

    private val all = LinkedHashMap<String, Staged>()
    private val pieces = HashMap<String, Piece>()
    private var spool = Spool()

    /** 攒了多少字节，照没压过的算。 */
    @get:Synchronized
    var load = 0L
        private set

    @Synchronized
    fun weight(full: String): Long = all[full]?.size ?: 0

    @Synchronized
    fun clear() {
        if (all.isEmpty()) return
        all.clear()
        pieces.clear()
        spool.close()
        spool = Spool()
        load = 0
    }

    /** 这一趟改到现在，这个位置上是什么。 */
    private fun at(sight: GitSight, full: String): Pair<String, String>? {
        val staged = all[full] ?: return sight.find(full)?.let { it.id to it.mode }
        return staged.id?.let { it to staged.mode }
    }

    /** 新名字上放不放得下。放不下的说清楚，不让它连累整个提交。 */
    private fun checkRoom(sight: GitSight, full: String) {
        fun taken(path: String) = Refused.No(Trouble(Trouble.Code.Exists, "对面的“${Paths.name(path)}”已经是别的东西了，放不进去"))
        at(sight, full)?.let { (_, mode) -> throw if (mode.startsWith("100")) Refused.Changed() else taken(full) }
        for (folder in generateSequence(Paths.folder(full)) { Paths.folder(it) }.takeWhile { it.isNotEmpty() }) {
            val mode = at(sight, folder)?.second ?: continue
            if (mode.trimStart('0') != GitEntry.FOLDER) throw taken(folder)
        }
    }

    /** 要动的那一份，还得是说好的那一版。 */
    private fun same(sight: GitSight, full: String, version: RemoteVersion): Pair<String, String> = at(sight, full)?.takeIf { it.first == version.tag } ?: throw Refused.Changed()

    /** `data` 空的是对面已经有这份内容。 */
    @Synchronized
    fun put(sight: GitSight, full: String, old: RemoteVersion?, id: String, data: ByteArray?) {
        val mode = if (old == null) GitEntry.PLAIN.also { checkRoom(sight, full) } else same(sight, full, old).second
        if (data != null && id !in pieces) {
            val start = spool.size
            Packing.squeeze("blob", data) { bytes, count -> spool.write(bytes, 0, count) }
            pieces[id] = Piece(start, spool.size - start)
        }
        val size = data?.size?.toLong() ?: 0
        all[full] = Staged(id, mode, size)
        load += size
    }

    @Synchronized
    fun remove(sight: GitSight, full: String, version: RemoteVersion) {
        all[full] = Staged(null, same(sight, full, version).second)
    }

    @Synchronized
    fun move(sight: GitSight, old: String, fresh: String, version: RemoteVersion) {
        val (id, mode) = same(sight, old, version)
        checkRoom(sight, fresh)
        all[old] = Staged(null, mode)
        all[fresh] = Staged(id, mode)
    }

    @Synchronized
    fun changes(): Map<String, GitSight.Change> = all.mapValues { GitSight.Change(it.value.id, it.value.mode) }

    /** 内容装进要推的那一包。后来又不要的不装。 */
    @Synchronized
    fun pack(cargo: Packing) {
        val wanted = all.values.mapNotNullTo(HashSet()) { it.id }
        for ((id, piece) in pieces) if (id in wanted) cargo.add(spool, piece.at, piece.size)
    }
}
