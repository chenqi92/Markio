package com.welape.markio.library

import com.welape.markio.text.cases
import java.time.Instant
import java.util.UUID
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

class HistoryTest : Bench() {
    private val start = Instant.parse("2026-12-22T00:00:00Z")

    private fun history() = History(scratch().file("history.sqlite")).also { closeLater { it.close() } }

    private fun ages(history: History, doc: UUID, now: Instant) = history.versions(doc).map { now.epochSecond - it.date.epochSecond }

    @Test
    fun 越久的留得越稀() {
        val history = history()
        val doc = UUID.randomUUID()
        // 每二十秒存一次，写两个钟头。
        val times = (0..360).map { start.plusSeconds(it * 20L) }
        for ((at, time) in times.withIndex()) history.keep("第 $at 次", doc, time)
        val ages = ages(history, doc, times.last())
        assertEquals((0L until 120 step 20).toList(), ages.filter { it < 120 })
        assertTrue(ages.count { it in 120 until 3600 } in 57..60, "$ages")
        assertTrue(ages.count { it >= 3600 } in 6..8, "$ages")
        // 三个月以后再写一次，早的都清掉，只剩这一份。
        val later = start.plusSeconds(100L * 86_400)
        history.keep("最后", doc, later)
        assertEquals(listOf("最后"), history.versions(doc).map { it.text })
    }

    @Test
    fun 同一段时间里留最长的() {
        val history = history()
        val doc = UUID.randomUUID()
        val base = start.plusSeconds(60)
        for ((at, text) in listOf("写了很长很长的一段", "误删", "误删以后又写").withIndex()) history.keep(text, doc, base.plusSeconds(at * 5L))
        history.keep("后来", doc, base.plusSeconds(600))
        assertEquals(listOf("后来", "写了很长很长的一段"), history.versions(doc).map { it.text })
    }

    @Test
    fun 一样的空的太大的不留() {
        val history = history()
        val doc = UUID.randomUUID()
        for (text in listOf("茶", "茶", "", "a".repeat(History.MOST + 1))) history.keep(text, doc, start)
        assertEquals(listOf("茶"), history.versions(doc).map { it.text })
    }

    /** `dialect/history.json`：每一份是 [多少秒的时候, 多少 KB]。 */
    @Test
    fun 几端一样的用例() {
        for (item in cases("history.json", setOf("now", "versions", "kept"))) {
            val all = (item["versions"] as List<*>).mapIndexed { index, one -> (one as List<*>).map { (it as Double).toLong() }.let { (at, size) -> History.Kept(at * 1000, size shl 10, index.toLong()) } }
            val kept = History.thin(all, (item["now"] as Double).toLong() * 1000).map { it.at / 1000.0 }.sorted()
            assertEquals(item["kept"], kept, item.name)
        }
    }

    @Test
    fun 大文件反复存涨不起来() {
        val history = history()
        val doc = UUID.randomUUID()
        // 3 MB 的，每分钟存一次，存了半小时。
        for (at in 0 until 30) history.keep("茶".repeat(1 shl 20) + at, doc, start.plusSeconds(at * 60L))
        assertEquals(3, history.versions(doc).size)
        // 一次改了很多的，不管隔了多久都留。
        history.keep("酒".repeat(1 shl 20), doc, start.plusSeconds(1_795), isAlways = true)
        assertEquals('酒', history.versions(doc).first().text[0])
        // 小的照旧，两分钟内每次都留。
        val small = UUID.randomUUID()
        for (at in 0 until 5) history.keep("茶 $at", small, start.plusSeconds(at.toLong()))
        assertEquals(5, history.versions(small).size)
    }
}
