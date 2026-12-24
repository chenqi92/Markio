package com.welape.markio.library

import com.welape.markio.text.Dice
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.minutes
import kotlin.time.measureTimedValue
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout

/** 文档很多的时候。平常跑四百篇，`MARKIO_DOCS=10000` 跑一万篇并把用时打出来。 */
class SizeTest : Bench() {
    private val asked = System.getenv("MARKIO_DOCS")?.toInt()
    private val count = asked ?: 400
    private val dice = Dice(7)

    private fun text(at: Int): String {
        fun line() = String(CharArray(dice.roll(20..79)) { WORDS[dice.roll(WORDS.indices)] })
        val out = StringBuilder("# 第 $at 篇 ${line().take(6)}\n\n#工作/${at % 40} 见 [[第${at / 2}篇]]\n\n")
        repeat(20) { out.append(line()).append("，word${dice.roll(0..4999)}。\n\n") }
        return "$out- [${if (at % 3 == 0) " " else "x"}] ${line()}\n"
    }

    private inline fun <T> timed(what: String, work: () -> T): Pair<T, Duration> {
        val (out, used) = measureTimedValue(work)
        if (asked != null) println("用时 $what：$used")
        return out to used
    }

    @Test
    fun 很多篇也查得快() = runBlocking {
        withTimeout(5.minutes) {
            val (home, folder) = scratch() to scratch()
            for (at in 0 until count) folder.put(text(at), "${at % 50}/第${at}篇.md")
            folder.put("独一无二的饕餮", "0/特别.md")
            val library = library(home.root)
            val place = library.addFolder(folder.root.path, "资料").id
            timed("第一遍 $count 篇") { library.refresh(place) }
            timed("再看一遍") { library.refresh(place) }
            assertEquals(count + 1, timed("列表") { library.docs() }.first.size)
            for (query in listOf("饕", "饕餮", "茶", "日记", "春 夏 秋", "word12", "第")) {
                val (hits, used) = timed("搜“$query”") { library.search(query) }
                assertTrue(hits.isNotEmpty())
                if (asked == null) assertTrue(used < 1000.milliseconds, "$query $used")
            }
            assertEquals(count, timed("标签") { library.tags() }.first.first().count)
            // 每三篇有一件没做完，一件不多一件不少，最后一件也做得完。
            val todos = timed("待办") { library.todos() }.first
            assertEquals((count + 2) / 3, todos.size)
            assertEquals(todos.size, todos.map { it.card.id }.toSet().size)
            val last = todos.last()
            val doing = timed("打开最后一件") { library.open(last.card.id) }.first
            assertEquals("[ ] ${last.text}", doing.text.substring(last.mark - 1).trimEnd())
            timed("做完最后一件") { library.save(last.card.id, doing.text.replaceRange(last.mark, last.mark + 1, "x"), doing.version) }
            assertEquals(todos.dropLast(1).map { it.card.id }.toSet(), library.todos().map { it.card.id }.toSet())
            val one = library.docs().first { it.path == "1/第1篇.md" }
            assertEquals(2, timed("反向链接") { library.backlinks(one.id) }.first.size)
            val opened = timed("打开") { library.open(one.id) }.first
            timed("存") { library.save(one.id, opened.text + "又写一句", opened.version) }
            assertEquals(2, timed("改名") { library.move(one.id, "1/改过.md") }.first)
            library.close()

            // 正在看磁盘的时候照样开得了。
            val again = library(home.root)
            timed("重新打开后的列表") { again.docs() }
            for (at in 0 until count step 2) folder.put(text(at), "${at % 50}/第${at}篇.md")
            val busy = launch { again.refresh(place) }
            delay(100)
            timed("重读一半的时候打开") { again.open(one.id) }
            timed("重读一半的时候搜") { again.search("茶") }
            busy.join()
        }
    }

    private companion object {
        const val WORDS = "春夏秋冬风花雪月山水云雨茶酒书画琴棋诗歌日记周报会议项目计划总结问题办法时间地点人物事情开始结束今天明天昨天早上晚上"
    }
}
