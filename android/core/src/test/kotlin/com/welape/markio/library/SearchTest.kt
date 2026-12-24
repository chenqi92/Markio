package com.welape.markio.library

import com.welape.markio.text.Span
import java.io.RandomAccessFile
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertTrue

class SearchTest : Bench() {
    private suspend fun Desk.found(query: String): List<String> = library.search(query).map { it.card.path }

    private fun shown(hit: Found): List<String> = hit.marks.map { hit.snippet.substring(it.start, it.end) }

    @Test
    fun 一个字两个字大小写全角都找得到() = test {
        val desk = desk("甲.md" to "说说中文检索。Swift 写的，2026 年的 café，第3章 한국어", "乙.md" to "别的 bookmark 2025")
        val queries = listOf(
            "中", "文", "索", "中文", "检索", "文检索", "中文检索", "Swift", "swift", "SWIFT", "ｓｗｉｆｔ", "sw", "2026", "２０２６", "cafe", "Café", "第3章", "한국",
        )
        for (query in queries) {
            val hits = desk.library.search(query)
            assertEquals(listOf("甲.md"), hits.map { it.card.path }, query)
            val marked = hits.flatMap(::shown)
            assertTrue(marked.isNotEmpty() && marked.all { Fold(it).isSame(Fold(query)) }, "$query 标出来的是 $marked")
        }
    }

    @Test
    fun 连着的两段不算一个词() = test {
        val desk = desk("甲.md" to "天气好热\n\n水开了", "乙.md" to "热水")
        assertEquals(listOf("乙.md"), desk.found("热水"))
        assertEquals(emptyList(), desk.found("水热"))
    }

    @Test
    fun 几个词都要有而且可以隔得很远() = test {
        val desk = desk("甲.md" to "春天喝茶\n\n一段\n\n又一段\n\n冬天喝酒", "乙.md" to "春天喝茶", "丙.md" to "冬天喝酒")
        assertEquals(emptyList(), desk.found("春茶 冬酒"))
        assertEquals(listOf("甲.md"), desk.found("春天  酒"))
        assertEquals(desk.found("喝 茶"), desk.found("　喝　茶"))
        for (query in listOf("", " ", "“”", "\"", "* OR", "names:")) desk.found(query)
    }

    @Test
    fun 名字对得上的排在前面() = test {
        val desk = desk(
            "正文里很多.md" to "茶叶很好，茶叶很香。\n\n".repeat(60), "茶叶.md" to "没有提到", "有标题.md" to "# 说茶叶\n\n正文", "有别名.md" to "---\naliases: [茶叶笔记]\n---\n正文",
        )
        val paths = desk.found("茶叶")
        assertTrue(paths.size == 4 && paths.last() == "正文里很多.md", "$paths")
        val only = desk.library.search("茶叶").first { it.card.path == "茶叶.md" }
        assertTrue(only.range == null && only.marks.isEmpty())
    }

    @Test
    fun 命中的位置对得上原文() = test {
        val text = "# 标题\n\n😀 前面有表情。\n\n- 买**茶叶**一斤\n"
        val hit = desk("甲.md" to text).library.search("茶叶一").first()
        assertEquals("茶叶一", shown(hit).first())
        assertTrue("**茶叶**一斤" in assertNotNull(hit.range).let { text.substring(it.start, it.end) })
    }

    @Test
    fun 长段落只截命中的前后() = test {
        val hit = desk("甲.md" to "一二三四五😀".repeat(200) + "目标" + "六七八九十".repeat(200)).library.search("目标").first()
        assertTrue(hit.snippet.length < 200)
        assertEquals(listOf("目标"), shown(hit))
        assertFalse(hit.snippet.trim('…').let { it.first().isLowSurrogate() || it.last().isHighSurrogate() })
    }

    @Test
    fun 账号块搜不到也不在摘要里() = test {
        val secret = "```server\nname: 家里的机器\nhost: nas.example\nuser: chen\npassword: qiaokeli2026\n```"
        val desk = desk("机器.md" to "# 机器\n\n$secret\n\n别的话\n")
        for (word in listOf("qiaokeli2026", "nas", "chen", "家里")) assertEquals(emptyList(), desk.found(word), word)
        assertEquals(listOf("机器.md"), desk.found("别的话"))
        assertEquals("别的话", desk.card("机器.md").excerpt)
        // 索引和目录的文件里也没有。
        for (name in listOf("index.sqlite", "index.sqlite-wal", "catalog.sqlite", "catalog.sqlite-wal")) {
            val file = desk.home.file(name)
            if (file.exists()) assertFalse("qiaokeli" in String(file.readBytes(), Charsets.ISO_8859_1), name)
        }
    }

    @Test
    fun 改了删了马上跟着变() = test {
        val desk = desk("甲.md" to "春茶")
        desk.edit("甲.md", "秋茶")
        assertEquals(emptyList(), desk.found("春"))
        assertEquals(listOf("甲.md"), desk.found("秋"))
        desk.library.trash(desk.card("甲.md").id)
        assertEquals(emptyList(), desk.found("秋"))
        desk.library.restore("甲.md", desk.place)
        assertEquals(listOf("甲.md"), desk.found("秋"))
        desk.folder.put("冬茶", "甲.md")
        desk.library.refresh(desk.place)
        assertEquals(listOf("甲.md"), desk.found("冬"))
    }

    @Test
    fun 反向链接看真的指到谁() = test {
        val desk = desk(
            "周报.md" to "", "周报总结.md" to "", "旧/周报.md" to "", "甲.md" to "见[[周报]]", "乙.md" to "见[[周报总结]]", "旧/丙.md" to "见[[周报]]",
            "丁.md" to "见 [那篇](旧/周报.md) 和 [[旧/周报]]", "戊.md" to "周报两个字",
        )
        suspend fun links(path: String) = desk.library.backlinks(desk.card(path).id).map { it.card.path }.sorted()
        assertEquals(listOf("甲.md"), links("周报.md"))
        assertEquals(listOf("丁.md", "丁.md", "旧/丙.md").sorted(), links("旧/周报.md"))
        assertEquals(listOf("乙.md"), links("周报总结.md"))
        val hit = desk.library.backlinks(desk.card("周报总结.md").id).first()
        assertEquals(Triple("见周报总结", listOf(Span(1, 5)), Span(1, 9)), Triple(hit.snippet, hit.marks, hit.range))
    }

    @Test
    fun 标签算上一级的() = test {
        val desk = desk("甲.md" to "#工作/周报 今天", "乙.md" to "#工作 和 #Swift", "丙.md" to "#工作室 #swift", "丁.md" to "#工作/周报 #工作/会议")
        assertEquals(
            mapOf("工作" to 3, "工作/周报" to 2, "工作/会议" to 1, "工作室" to 1, "swift" to 2), desk.library.tags().associate { it.name.lowercase() to it.count },
        )
        assertEquals(setOf("甲.md", "乙.md", "丁.md"), desk.library.docs("工作").map { it.path }.toSet())
        assertEquals(setOf("乙.md", "丙.md"), desk.library.docs("#SWIFT").map { it.path }.toSet())
    }

    @Test
    fun 待办从索引里来() = test {
        val text = "😀\n\n- [ ] 买茶\n- [x] 买酒\n- [ ] 泡茶\n"
        val desk = desk("甲.md" to text)
        val todos = desk.library.todos()
        assertEquals(listOf("买茶", "泡茶"), todos.map { it.text })
        assertTrue(todos.all { text.substring(it.mark - 1, it.mark + 2) == "[ ]" })
        assertEquals(1, desk.library.todos(1).size)
    }

    @Test
    fun 待办再多也都列出来() = test {
        val desk = desk(*(1..3).map { at -> "$at.md" to (1..100).joinToString("\n") { "- [ ] 第 $at 篇第 $it 件" } }.toTypedArray())
        assertEquals(300, desk.library.todos().size)
        assertEquals(300, desk.library.todos().map { it.text }.toSet().size)
    }

    /** 以前悄悄截在两百条。正好在边上的几个数，一条不多一条不少，最后一条也做得完。 */
    @Test
    fun 待办在两百条上下都不多不少() = test {
        for (count in listOf(199, 200, 201)) {
            val desk = desk("一.md" to (0 until count - 1).joinToString("") { "- [ ] 第 $it 件\n- [x] 做过的 $it\n" }, "二.md" to "- [ ] 最后一件\n")
            val todos = desk.library.todos()
            assertEquals(count, todos.size)
            assertEquals(count, todos.map { it.card.id to it.mark }.toSet().size)
            assertEquals(count - 1, desk.library.todos(count - 1).size)
            val last = todos.last()
            val opened = desk.library.open(last.card.id)
            desk.library.save(last.card.id, opened.text.replaceRange(last.mark, last.mark + 1, "x"), opened.version)
            assertEquals(todos.dropLast(1).map { it.text }.sorted(), desk.library.todos().map { it.text }.sorted())
        }
    }

    @Test
    fun 索引坏了自己重建不影响读写() = test {
        val desk = desk("甲.md" to "春茶", "乙.md" to "黄酒")
        assertEquals(listOf("甲.md"), desk.found("春茶"))
        for (name in listOf("index.sqlite", "index.sqlite-wal")) {
            val file = desk.home.file(name)
            if (file.exists()) RandomAccessFile(file, "rw").use { it.write(ByteArray(maxOf(file.length().toInt(), 200_000)) { 0x5a }) }
        }
        desk.edit("甲.md", "秋茶")
        assertEquals("秋茶", desk.folder.text("甲.md"))
        assertEquals(2, desk.library.docs().size)
        try {
            desk.library.search("茶")
        } catch (_: Trouble) {
            // 正坏着，查不了也行。
        }
        desk.library.refresh(desk.place)
        assertEquals(listOf("甲.md"), desk.found("秋茶"))
        assertEquals(listOf("乙.md"), desk.found("黄酒"))
        assertEquals(emptyList(), desk.found("春茶"))
        // 坏着的时候关掉，下次打开也一样。
        desk.library.close()
        desk.home.put(ByteArray(200_000) { 0x5a }, "index.sqlite")
        val again = library(desk.home.root)
        again.refresh(desk.place)
        assertEquals(listOf("甲.md"), again.search("秋茶").map { it.card.path })
    }

    @Test
    fun 索引文件换成别的东西也打得开() = test {
        val home = scratch()
        val folder = scratch()
        folder.put("春茶", "甲.md")
        home.put("这不是数据库", "index.sqlite")
        val library = library(home.root)
        library.refresh(library.addFolder(folder.root.path, "资料").id)
        assertEquals(1, library.search("春").size)
    }
}
