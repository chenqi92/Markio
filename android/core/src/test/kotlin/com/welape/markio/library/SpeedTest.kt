package com.welape.markio.library

import com.welape.markio.text.Query
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertTrue
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.seconds
import kotlin.time.measureTimedValue
import kotlinx.coroutines.flow.first

/** 大文件和真磁盘。平常只跑小的看对不对，`MEASURE=1` 跑大的，把用时打出来。 */
class SpeedTest : Bench() {
    private val isReal = System.getenv("MEASURE") != null

    private inline fun <T> timed(what: String, limit: Duration, work: () -> T): T {
        val (out, used) = measureTimedValue(work)
        if (isReal) println("用时 $what：$used")
        assertTrue(!isReal || used < limit, "$what 用了 $used")
        return out
    }

    @Test
    fun 二十兆的日志打开和反复存() = test {
        val desk = desk()
        val line = "2026-12-23 11:14:02 INFO 春夏秋冬 request finished in 12 ms, status 200\n"
        val text = line.repeat((if (isReal) 20 shl 20 else 1 shl 20) / line.toByteArray().size)
        desk.folder.put(text, "a.log")
        desk.library.refresh(desk.place)
        val opened = timed("打开 20 MB", 3.seconds) { desk.library.open("a.log", desk.place) }
        assertEquals(text.length, opened.text.length)
        var version = opened.version
        for (at in 0 until 4) {
            version = timed("第 ${at + 1} 次存 20 MB", 3.seconds) { assertIs<SaveResult.Written>(desk.library.save(opened.card.id, "$text 第 $at 次\n", version)).version }
        }
        // 平常的历史一份，不是每次一份。
        assertEquals(if (isReal) 1 else 4, desk.library.history(opened.card.id).size)
        val found = timed("在 20 MB 里找", 3.seconds) { desk.library.every(Query("第 3 次")) }
        assertEquals(1, found.size)
        assertEquals(1, timed("换掉再写", 6.seconds) { desk.library.replace(found, Query("第 3 次"), "最后一次") }.count)
    }

    @Test
    fun 真磁盘上几千个文件() = test {
        val count = if (isReal) 10_000 else 250
        val (home, folder) = scratch() to scratch()
        for (at in 0 until count) folder.put("第 $at 篇\n", "${at % 50}组/${at % 250}册/第${at}篇.${if (at % 3 == 0) "txt" else "md"}")
        val library = library(home.root)
        val place = library.addFolder(folder.root.path, "资料").id
        // 不等内容，名字看完树就全了。
        timed("$count 个文件的树第一次全", 1.seconds) {
            library.start()
            while (library.tree(place).isPartial) library.events.first { it == LibraryEvent.Docs(place) }
        }
        assertEquals(count, library.tree(place).files().size)
        library.refresh(place)
        timed("$count 个文件没变再看一遍", 1.seconds) { library.refresh(place) }
        library.close()
        val again = library(home.root)
        assertEquals(50, timed("$count 个文件重开第一次给出树", 900.milliseconds) { again.tree(place) }.children().size)
    }
}
