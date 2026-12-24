package com.welape.markio.library

import java.io.File
import java.time.Instant

/** 以前的样子。每次盖掉之前留一份，越久的、越大的留得越稀。 */
internal class History(file: File) : AutoCloseable {
    private val db = Database.precious(
        file, layout = 1,
        schema = listOf(
            "CREATE TABLE versions (id INTEGER PRIMARY KEY, doc TEXT, date INTEGER, size INTEGER, hash TEXT, text TEXT)",
            "CREATE INDEX versions_doc ON versions (doc, date)",
        ),
    )

    override fun close() = db.close()

    /** `isAlways` 是一次改了很多、非留不可的，不管上次是什么时候。 */
    fun keep(text: String, doc: DocID, date: Instant = Instant.now(), isAlways: Boolean = false) {
        val bytes = text.toByteArray()
        // 空的没什么可留，太大的留不起。
        if (bytes.isEmpty() || bytes.size > MOST || !isAlways && isTooSoon(bytes.size, doc, date)) return
        val hash = Digest.version(bytes)
        if (last(doc)?.hash == hash) return
        db.transaction {
            db.run("INSERT INTO versions (doc, date, size, hash, text) VALUES (?, ?, ?, ?, ?)", doc, date, bytes.size, hash, text)
            val all = db.rows("SELECT id, date, size FROM versions WHERE doc = ?", doc) { Kept((it.date(1) ?: date).toEpochMilli(), it.long(2), it.long(0)) }
            val kept = thin(all, date.toEpochMilli()).mapTo(HashSet()) { it.id }
            for (one in all) if (one.id !in kept) db.run("DELETE FROM versions WHERE id = ?", one.id)
        }
    }

    private class Last(val at: Instant, val hash: String)

    private fun last(doc: DocID): Last? =
        db.rows("SELECT date, hash FROM versions WHERE doc = ? ORDER BY date DESC, id DESC LIMIT 1", doc) { Last(it.date(0) ?: Instant.EPOCH, it.text(1)) }.firstOrNull()

    /** 大的刚留过一份，这一份不用留。先问一声，省得白读一遍。 */
    fun isTooSoon(size: Int, doc: DocID, date: Instant = Instant.now()): Boolean {
        if (size <= HEAVY) return false
        val last = last(doc) ?: return false
        return date.toEpochMilli() - last.at.toEpochMilli() in 0 until PAUSE
    }

    fun versions(doc: DocID): List<OldVersion> =
        db.rows("SELECT id, date, text FROM versions WHERE doc = ? ORDER BY date DESC, id DESC", doc) { OldVersion(it.long(0), it.date(1) ?: Instant.EPOCH, it.text(2)) }

    /** 留着的一份：什么时候的（毫秒）、多大（字节）。 */
    data class Kept(val at: Long, val size: Long, val id: Long = 0)

    companion object {
        /** 再大的不当文字打开，也就没有以前的版本。 */
        const val MOST = 100 shl 20

        /** 再大的不拿来合并，同步时也不另记一份。 */
        const val MOST_MERGED = 4 shl 20

        /** 大的隔这么久才留一份：自动保存一次接一次，每次都留的话几分钟就是几个 GB。 */
        private const val HEAVY = 2 shl 20
        private const val PAUSE = 600_000L

        /** 一篇最多占这么多。最新的那份不管多大都留。 */
        private const val BUDGET = 64L shl 20
        private const val MINUTE = 60_000L
        private const val DAY = 1440 * MINUTE

        /**
         * 两分钟内的全留，一小时内每分钟、一天内每十分钟、三个月内每天留一份，再早的不留。大的最密也是十分钟一份。
         * 加起来还是太多，就把每一段放宽几倍再挑。规则和用例在 `dialect/history.json`，几端一样。
         */
        fun thin(all: List<Kept>, now: Long): List<Kept> {
            for (looser in listOf(1L, 4L, 16L, 64L)) pick(all, now, looser).let { kept -> if (kept.sumOf { it.size } <= BUDGET) return kept }
            // 每一份都很大：从最新的往回，放得下几份是几份。
            var room = BUDGET
            return pick(all, now, 1).sortedWith(newest).withIndex().takeWhile { (at, one) ->
                room -= one.size
                at == 0 || room >= 0
            }.map { it.value }
        }

        private val newest = compareByDescending<Kept> { it.at }.thenByDescending { it.id }

        /** 同一段时间里留最长的：自动保存一次接一次，误删之前的那份才是想找回来的。最新的一份总在。 */
        private fun pick(all: List<Kept>, now: Long, looser: Long): List<Kept> {
            val last = all.minWithOrNull(newest)
            val taken = HashSet<Pair<Long, Long>>()
            return all.sortedWith(compareByDescending<Kept> { it.size }.thenByDescending { it.id }).filter { one ->
                val age = now - one.at
                if (one == last || age < 2 * MINUTE && looser == 1L) return@filter true
                if (age >= 90 * DAY) return@filter false
                val step = if (age < 60 * MINUTE) MINUTE else if (age < DAY) 10 * MINUTE else DAY
                val wide = maxOf(step, if (one.size > HEAVY) PAUSE else 0) * looser
                taken.add(Math.floorDiv(one.at, wide) to wide)
            }
        }
    }
}
