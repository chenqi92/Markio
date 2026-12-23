package com.welape.markio.library

import java.io.File
import java.time.Instant

/** 以前的样子。每次盖掉之前留一份，越久的留得越稀。 */
internal class History(file: File) : AutoCloseable {
    private val db = Database.precious(
        file, layout = 1,
        schema = listOf(
            "CREATE TABLE versions (id INTEGER PRIMARY KEY, doc TEXT, date INTEGER, size INTEGER, hash TEXT, text TEXT)",
            "CREATE INDEX versions_doc ON versions (doc, date)",
        ),
    )

    override fun close() = db.close()

    fun keep(text: String, doc: DocID, date: Instant = Instant.now()) {
        val bytes = text.toByteArray()
        // 空的没什么可留，太大的留不起。
        if (bytes.isEmpty() || bytes.size > MOST_TEXT) return
        val hash = Digest.version(bytes)
        db.transaction {
            val last = db.rows("SELECT hash FROM versions WHERE doc = ? ORDER BY date DESC, id DESC LIMIT 1", doc) { it.text(0) }.firstOrNull()
            if (last == hash) return@transaction
            db.run("INSERT INTO versions (doc, date, size, hash, text) VALUES (?, ?, ?, ?, ?)", doc, date, bytes.size, hash, text)
            thin(doc, date)
        }
    }

    fun versions(doc: DocID): List<OldVersion> =
        db.rows("SELECT id, date, text FROM versions WHERE doc = ? ORDER BY date DESC, id DESC", doc) { OldVersion(it.long(0), it.date(1) ?: Instant.EPOCH, it.text(2)) }

    /**
     * 两分钟内的全留，一小时内每分钟、一天内每十分钟、三个月内每天留一份，再早的不留。
     *
     * 同一段时间里留最长的：自动保存一次接一次，误删之前的那份才是想找回来的。
     */
    private fun thin(doc: DocID, now: Instant) {
        val all = db.rows("SELECT id, date FROM versions WHERE doc = ? ORDER BY size DESC, id DESC", doc) { it.long(0) to (it.date(1) ?: now) }
        val taken = HashSet<Pair<Long, Long>>()
        for ((id, date) in all) {
            // 算到毫秒：刚好两分钟的那一份，差一点点也不能算错边。
            val age = now.toEpochMilli() - date.toEpochMilli()
            val step = when {
                age < 2 * MINUTE -> continue
                age < 60 * MINUTE -> MINUTE
                age < DAY -> 10 * MINUTE
                age < 90 * DAY -> DAY
                else -> null
            }
            if (step == null || !taken.add(step to Math.floorDiv(date.toEpochMilli(), step))) db.run("DELETE FROM versions WHERE id = ?", id)
        }
    }

    companion object {
        /** 再大的不留以前的样子，也不拿来合并。 */
        const val MOST_TEXT = 4 shl 20
        private const val MINUTE = 60_000L
        private const val DAY = 1440 * MINUTE
    }
}
