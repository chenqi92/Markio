package com.welape.markio.library

import com.welape.markio.text.Edits
import com.welape.markio.text.Finder
import com.welape.markio.text.Glob
import com.welape.markio.text.Query
import com.welape.markio.text.Span
import com.welape.markio.text.cases
import java.util.UUID
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.seconds
import kotlin.time.measureTime
import kotlin.time.measureTimedValue
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.channels.consumeEach
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.buffer
import kotlinx.coroutines.flow.produceIn
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.runBlocking

/** 全部取出来。 */
internal suspend fun FileLibrary.every(query: Query, scope: Scope = Scope.All, glob: String = ""): List<FileHits> = grep(query, scope, Glob(glob)).toList()

class GrepTest : Bench() {
    private suspend fun tea() = desk(
        "第2节.md" to "春茶一两\n春茶二两\n", "第10节.md" to "无\n春茶\n", "茶/绿茶.md" to "第一行\r\n喝春茶，再喝春茶。\r\n", "茶/1.yaml" to "name: 春茶\n",
        "归档/旧.md" to "春茶\n", "站点/package.json" to "{}", "站点/node_modules/b/README.md" to "春茶\n",
    )

    @Test
    fun 照树里的顺序说得出哪一行哪一个字() = test {
        val desk = tea()
        val all = desk.library.every(Query("春茶"), glob = "!归档/**")
        assertEquals(listOf("茶/1.yaml", "茶/绿茶.md", "第2节.md", "第10节.md"), all.map { it.path })
        assertEquals(listOf(FileHits.Found(Span(6, 8), 1, 7, "name: 春茶", Span(6, 8))), all[0].hits)
        assertEquals(listOf(2 to 2, 2 to 7), all[1].hits.map { it.line to it.column })
        assertEquals(listOf("喝春茶，再喝春茶。" to Span(1, 3), "喝春茶，再喝春茶。" to Span(6, 8)), all[1].hits.map { it.text to it.mark })
        assertEquals(listOf(Span(6, 8), Span(11, 13)), all[1].hits.map { it.range })
        assertEquals(desk.card("茶/绿茶.md").id, all[1].doc)
        assertNull(all[0].doc)
        assertEquals(listOf(1, 2), all[2].hits.map { it.line })
    }

    @Test
    fun 只在说好的地方找() = test {
        val desk = tea()
        suspend fun paths(scope: Scope, glob: String = "") = desk.library.every(Query("春茶"), scope, glob).map { it.path }.toSet()
        assertEquals(setOf("茶/1.yaml", "茶/绿茶.md"), paths(Scope.OfFolder("茶", desk.place)))
        assertEquals(setOf("茶/1.yaml"), paths(Scope.OfPlace(desk.place), "*.yaml"))
        // 依赖和产物平时不找，指明了在那里面才找。
        assertEquals(emptySet(), paths(Scope.OfFolder("站点", desk.place)))
        assertEquals(setOf("站点/node_modules/b/README.md"), paths(Scope.OfFolder("站点/node_modules", desk.place)))
        val away = scratch().also { it.put("外面的春茶\n", "外.md") }
        val lone = desk.library.openFile(away.file("外.md").path).card
        val green = desk.card("茶/绿茶.md")
        val open = desk.library.every(Query("春茶"), Scope.OfDocs(listOf(lone.id, green.id, lone.id, UUID.randomUUID())))
        assertEquals(listOf("外.md" to lone.id, "茶/绿茶.md" to green.id), open.map { it.path to it.doc })
        throws<Trouble> { desk.library.every(Query("茶"), Scope.OfPlace(UUID.randomUUID())) }
        assertEquals("有一个 ( 没有配上 )", throws<Finder.Failure> { desk.library.grep(Query("(", isRegex = true)) }.message)
    }

    @Test
    fun 长的一行只留前后一段() = test {
        val desk = desk("长.md" to "短\n" + "字".repeat(300) + "针" + "𠮷".repeat(100) + "\n")
        val hit = desk.library.every(Query("针")).single().hits.single()
        assertEquals("…" + "字".repeat(120) + "针" + "𠮷".repeat(60) + "…", hit.text)
        assertTrue(hit.mark == Span(121, 122) && hit.column == 301 && hit.line == 2)
        val lines = desk.library.every(Query("短\n字")).single().hits.single()
        assertTrue(lines.text == "短" && lines.mark == Span(0, 1) && lines.range == Span(0, 3))
    }

    @Test
    fun 不是文字的不找没下载的说一声() = test {
        val away = HashSet<String>()
        val desk = desk("a.md" to "春茶\n", "b.txt" to "春茶\n", "说明" to "春茶\n", trees = { root ->
            object : Tree by disks.open(root) {
                private val real = disks.open(root)
                private fun plain(entry: Tree.Entry) = entry.copy(isAway = entry.name in away)
                override fun list(folder: String) = real.list(folder).map(::plain)
                override fun look(path: String) = real.look(path)?.let(::plain)
            }
        })
        away.add("b.txt")
        desk.folder.put(byteArrayOf(0) + "春茶".toByteArray(), "c.bin")
        desk.folder.put("春茶", "d.png")
        desk.folder.put(byteArrayOf(0x61, 0xFF.toByte(), 0x62), "e.txt")
        desk.library.refresh(desk.place)
        val all = desk.library.every(Query("春茶"))
        assertEquals(setOf("a.md", "说明"), all.filter { it.hits.isNotEmpty() }.map { it.path }.toSet())
        assertEquals(mapOf("b.txt" to "还没下载到这台设备上", "e.txt" to "认不出是什么编码"), all.filter { it.skipped != null }.associate { it.path to it.skipped })
    }

    @Test
    fun 账号块里的不给看() = test {
        val desk = desk("a.md" to "春茶\n\n```server\npassword: 春茶\n```\n\n春茶\n")
        assertEquals(listOf(1, 7), desk.library.every(Query("春茶")).single().hits.map { it.line })
    }

    @Test
    fun 取一点找一点停下来接着找() = test {
        val desk = desk(*Array(400) { "$it.md" to "春茶 $it\n" })
        val stream = desk.library.grep(Query("春茶")).buffer(0).produceIn(this)
        for (at in 0 until 100) assertEquals("$at.md", stream.receive().path)
        // 停着的时候变了的，接着找看得到。
        desk.folder.put("没有了\n", "399.md")
        var rest = 0
        stream.consumeEach { rest++ }
        assertEquals(299, rest)
    }

    @Test
    fun 随时停得下来() = test {
        val desk = desk("a.txt" to "a".repeat(200_000))
        // 这一个找完要好几秒。
        val work = async(Dispatchers.Default) { desk.library.every(Query("(a+)+b", isRegex = true)) }
        delay(200)
        assertTrue(measureTime { work.cancelAndJoin() } < 2.seconds)
    }

    @Test
    fun 刚打开应用名单不全也找得全() = test {
        val desk = tea()
        desk.library.close()
        assertEquals(5, library(desk.home.root).every(Query("春茶")).size)
    }

    /** 约定是一万个文件 50 MB 一秒，界限放宽到三倍。平常只跑五百个。 */
    @Test
    fun 一万个文件很快找完() = runBlocking {
        val isReal = System.getenv("MEASURE") != null
        val count = if (isReal) 10_000 else 500
        val (home, folder) = scratch() to scratch()
        val line = "春夏秋冬风花雪月，山水云雨 tea and wine，书画琴棋诗歌日记周报会议项目计划总结。\n"
        val body = line.repeat(5_000 / line.toByteArray().size)
        for (at in 0 until count) folder.put("# 第 $at 篇\n" + body + if (at % 100 == 0) "Needle 针\n" else "", "${at % 50}/第${at}篇.md")
        val library = library(home.root)
        library.refresh(library.addFolder(folder.root.path, "资料").id)
        for (query in listOf(Query("needle"), Query("针", isCaseSensitive = true), Query("needle", isWholeWord = true), Query("n[e]+dle", isRegex = true), Query("茶"))) {
            val times = List(if (isReal) 5 else 1) {
                val (found, used) = measureTimedValue { library.every(query) }
                assertEquals(if (query.words == "茶") 0 else count / 100, found.size)
                used
            }.sorted()
            if (isReal) println("用时 $count 个文件找“${query.words}”：$times")
            assertTrue(times.first() < 3.seconds, "${query.words} $times")
        }
    }
}

class ReplaceTest : Bench() {
    @Test
    fun 换掉留旧的能撤销() = test {
        val files = mapOf("一.md" to "春茶、春茶\n", "二.txt" to "春茶\r\n", "三.md" to "黄酒\n")
        val desk = desk(*files.toList().toTypedArray())
        val told = hearing(desk.library, LibraryEvent.Incoming(desk.library.open(desk.card("一.md").id).card.id))
        val found = desk.library.every(Query("春茶"))
        val report = desk.library.replace(found, Query("春茶"), "绿茶（新）")
        assertTrue(report.count == 3 && report.skipped.isEmpty() && report.changed.map { it.path }.toSet() == setOf("一.md", "二.txt"))
        assertEquals(mapOf("一.md" to "绿茶（新）、绿茶（新）\n", "二.txt" to "绿茶（新）\r\n", "三.md" to "黄酒\n"), desk.folder.all())
        told.await()
        assertEquals(1, desk.library.search("绿茶").size)
        for (file in report.changed) assertEquals(listOf(files[file.path]), desk.library.history(file.doc).map { it.text })
        val back = desk.library.undo(report)
        assertTrue(back.count == 3 && desk.folder.all() == files)
        // 撤销也能撤销，就是重做。
        assertEquals(3, desk.library.undo(back).count)
        assertEquals("绿茶（新）\r\n", desk.folder.text("二.txt"))
    }

    @Test
    fun 正则里的组() = test {
        val desk = desk("a.txt" to "2026-12-23, 2027-01-02\n")
        val query = Query("(\\d+)-(\\d+)-(\\d+)", isRegex = true)
        val found = desk.library.every(query)
        assertEquals(listOf("23/12", "02/01"), found[0].hits.map { it.replaced(query, "$3/$2") })
        val report = desk.library.replace(found, query, "$3/$2\\t$1")
        assertEquals("23/12\t2026, 02/01\t2027\n", desk.folder.text("a.txt"))
        desk.library.undo(report)
        assertEquals("2026-12-23, 2027-01-02\n", desk.folder.text("a.txt"))
    }

    @Test
    fun 去掉的不换后来改过的跳过() = test {
        val desk = desk("a.md" to "茶 茶 茶\n", "b.md" to "茶\n", "c.md" to "茶\n", "d.md" to "茶\n")
        val found = desk.library.every(Query("茶")).toMutableList()
        found[0] = found[0].copy(hits = found[0].hits.filterIndexed { index, _ -> index != 1 })
        desk.folder.put("前面多了字 茶\n", "b.md")
        desk.folder.put("茶，后面多了字\n", "c.md")
        desk.folder.file("d.md").delete()
        val report = desk.library.replace(found, Query("茶"), "酒")
        assertTrue(report.changed.map { it.path } == listOf("a.md", "c.md") && report.count == 3)
        assertEquals(listOf("b.md" to "后来又改过", "d.md" to "不在了"), report.skipped.map { it.path to it.why })
        assertEquals(mapOf("a.md" to "酒 茶 酒\n", "b.md" to "前面多了字 茶\n", "c.md" to "酒，后面多了字\n"), desk.folder.all())
        // 撤销以前又改过的那一个不动它。
        desk.edit("c.md", "又写了\n")
        val back = desk.library.undo(report)
        assertEquals(listOf("a.md"), back.changed.map { it.path })
        assertEquals(listOf("c.md" to "后来又改过"), back.skipped.map { it.path to it.why })
        assertTrue(desk.folder.text("a.md") == "茶 茶 茶\n" && desk.folder.text("c.md") == "又写了\n")
    }

    @Test
    fun 不能动的说为什么() = test {
        val desk = desk("a.md" to "茶\n", "b.txt" to "茶\n")
        desk.folder.put("茶叶你好".toByteArray(charset("GB18030")), "旧.txt")
        desk.library.refresh(desk.place)
        val found = desk.library.every(Query("茶"))
        assertEquals(3, found.size)
        val opened = desk.library.open("b.txt", desk.place)
        desk.library.rescue(Rescue(opened.card, "没存进去\n", opened.text, opened.version))
        // 老编码里放不下的字，不悄悄换编码。这里的 GB18030 什么字都有，只有半个字放不下。
        val report = desk.library.replace(found, Query("茶"), "\uD83C")
        assertEquals(listOf("a.md"), report.changed.map { it.path })
        assertEquals("还有没存进去的字", report.skipped.first { it.path == "b.txt" }.why)
        assertTrue("GB18030" in report.skipped.first { it.path == "旧.txt" }.why)
        desk.library.setReadOnly(desk.place, true)
        val locked = desk.library.undo(report)
        assertTrue(locked.changed.isEmpty() && locked.skipped.first().why == "“资料”设成了只看不改")
    }

    @Test
    fun 说停就停没改到的列出来() = test {
        val desk = desk(*Array(5) { "$it.md" to "茶\n" })
        var left = 2
        val report = desk.library.replace(desk.library.every(Query("茶")), Query("茶"), "酒") { left-- > 0 }
        assertEquals(listOf("0.md", "1.md"), report.changed.map { it.path })
        assertEquals(setOf("停下了，还没改到"), report.skipped.map { it.why }.toSet())
        assertEquals(2, desk.library.undo(report).count)
        assertEquals(setOf("茶\n"), desk.folder.all().values.toSet())
    }

    @Test
    fun 改过名以后还撤销得了() = test {
        val desk = desk("a.md" to "茶\n")
        val report = desk.library.replace(desk.library.every(Query("茶")), Query("茶"), "酒")
        desk.library.move("a.md", "b.md", desk.place)
        assertEquals(listOf("b.md"), desk.library.undo(report).changed.map { it.path })
        assertEquals("茶\n", desk.folder.text("b.md"))
    }

    @Test
    fun 直接打开的文件也能换() = test {
        val desk = desk()
        val away = scratch().also { it.put("茶\n", "外.txt") }
        val opened = desk.library.openFile(away.file("外.txt").path)
        val id = opened.card.id
        val report = desk.library.replace(desk.library.every(Query("茶"), Scope.OfDocs(listOf(id))), Query("茶"), "酒")
        assertTrue(away.text("外.txt") == "酒\n" && report.count == 1)
        assertEquals(listOf(opened.text), desk.library.history(id).map { it.text })
        desk.library.undo(report)
        assertEquals("茶\n", away.text("外.txt"))
    }

    /** `dialect/retag.json`。 */
    @Test
    fun 标签改名几端一样的用例() {
        for (item in cases("retag.json", setOf("old", "new", "text", "out", "isInvalid"))) {
            if (item["isInvalid"] == true) {
                throws<Trouble> { Retag(item.text("old"), item.text("new")) }
                continue
            }
            val text = item.text("text")
            assertEquals(item["out"] ?: text, Edits.apply(Retag(item.text("old"), item.text("new")).edits(text), text), item.name)
        }
    }

    @Test
    fun 全库改标签还能撤销() = test {
        val files = mapOf("a.md" to "#项目 #项目/甲\n", "b.md" to "---\ntags: [项目]\n---\n", "c.md" to "`#项目`\n", "d.md" to "#茶\n")
        val desk = desk(*files.toList().toTypedArray())
        val report = desk.library.renameTag("项目", "工程")
        assertTrue(report.count == 3 && report.changed.map { it.path }.toSet() == setOf("a.md", "b.md") && report.skipped.isEmpty())
        assertEquals(files + mapOf("a.md" to "#工程 #工程/甲\n", "b.md" to "---\ntags: [工程]\n---\n"), desk.folder.all())
        assertEquals(setOf("工程", "工程/甲", "茶"), desk.library.tags().map { it.name }.toSet())
        assertEquals(3, desk.library.undo(report).count)
        assertEquals(files, desk.folder.all())
        assertNotNull(throws<Trouble> { desk.library.renameTag("项目", "两 个") }.message)
    }
}
