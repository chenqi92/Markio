package com.welape.markio.library

import com.welape.markio.text.Links
import java.io.File
import java.nio.file.Files
import java.time.Instant
import java.util.UUID
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

class Node4LibraryTest : Bench() {
    @Test
    fun 目录库升级覆盖旧库与断在中间与升级两次() {
        val dir = Files.createTempDirectory("markio-n4-").toFile()
        try {
            val docId = UUID.randomUUID()
            val placeId = UUID.randomUUID()

            // 1. 旧第 1 版 catalog.sqlite：只有旧的 12 列
            val v1File = File(dir, "v1/catalog.sqlite")
            Database.precious(
                v1File,
                layout = 1,
                schema = listOf(
                    "CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, " +
                        "words INTEGER, aliases TEXT, modified INTEGER, opened INTEGER, gone INTEGER)",
                ),
            ).use { legacy ->
                legacy.run(
                    "INSERT INTO docs VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                    docId, placeId, "茶/龙井.md", "12-100", "h1", "龙井茶", "春茶明前", 42, "西湖龙井",
                    Instant.ofEpochSecond(1000), Instant.ofEpochSecond(1200), null,
                )
            }

            // 用新版 Catalog 打开旧库 -> 自动升级到第 2 版，旧数据一字不丢
            Catalog(v1File).use { upgraded ->
                val card = assertNotNull(upgraded.card(docId))
                assertEquals("龙井茶", card.name)
                assertEquals(42, card.words)
                assertNull(card.order)
                assertFalse(card.isPinned)
                assertNull(card.color)
            }

            // 2. 升级两次：已升到第 2 版的库再次打开（且显式再跑一次 migrate）无错且数据完整
            Database.precious(v1File, layout = Catalog.CURRENT_LAYOUT, schema = listOf(Catalog.SCHEMA), migrate = Catalog::migrate).use { db ->
                Catalog.migrate(db, 2)
            }
            Catalog(v1File).use { reopened ->
                val card = assertNotNull(reopened.card(docId))
                assertEquals("龙井茶", card.name)
                assertEquals("茶/龙井.md", card.path)
            }

            // 3. 断在升级中间：`docs` 已经加上了前两列（`sort_order`、`pinned`），但 `user_version` 仍停留在 1
            val halfFile = File(dir, "half/catalog.sqlite")
            Database.precious(
                halfFile,
                layout = 1,
                schema = listOf(
                    "CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, " +
                        "words INTEGER, aliases TEXT, modified INTEGER, opened INTEGER, gone INTEGER, " +
                        "sort_order INTEGER, pinned INTEGER NOT NULL DEFAULT 0)",
                ),
            ).use { partial ->
                partial.run(
                    "INSERT INTO docs VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                    docId, placeId, "茶/岩茶.md", "20-200", "h2", "岩茶", "武夷水仙", 88, "",
                    Instant.ofEpochSecond(2000), null, null, 30, 1,
                )
            }
            Catalog(halfFile).use { recovered ->
                val card = assertNotNull(recovered.card(docId))
                assertEquals("岩茶", card.name)
                assertEquals(30, card.order)
                assertTrue(card.isPinned)
                assertNull(card.color)
            }
        } finally {
            dir.deleteRecursively()
        }
    }

    @Test
    fun 章节号排序与置顶与隔10最小重排() {
        val place = UUID.randomUUID()
        fun makeCard(name: String, path: String, order: Int? = null, pinned: Boolean = false) =
            DocCard(UUID.randomUUID(), place, path, name, "", Instant.now(), order = order, isPinned = pinned)

        val c1 = makeCard("第二章 水", "书/第二章 水.md")
        val c2 = makeCard("第十章 火", "书/第十章 火.md")
        val c3 = makeCard("第九章 木", "书/第九章 木.md")
        val pin = makeCard("序言", "书/序言.md", pinned = true)

        val byName = ChapterOrder.sort(listOf(c2, c1, c3, pin), BookSortMode.Name)
        assertEquals(listOf("序言", "第二章 水", "第九章 木", "第十章 火"), byName.map { it.name })

        val a = makeCard("甲", "甲.md", order = 10)
        val b = makeCard("乙", "乙.md", order = 20)
        val c = makeCard("丙", "丙.md", order = 30)
        val updates = ChapterOrder.minimalOrderUpdates(listOf(a, b, c), c.id, 1)
        assertEquals(listOf(c.id to 15), updates)
    }

    @Test
    fun 嵌入最多套三层且遇环即停() {
        val docs = mapOf(
            "甲.md" to "开头\n![[乙#一节]]",
            "乙.md" to "# 一节\n乙的话 ![[丙]]\n# 二节\n不该带进来",
            "丙.md" to "丙的话 ![[丁]]",
            "丁.md" to "第四层不展开 ![[甲]]",
            "环.md" to "自己 ![[环]]",
        )
        val catalog = Links.Catalog(docs.keys)
        val embeds = EmbedResolver.resolveEmbeds(docs.getValue("甲.md"), "甲.md", catalog) { docs[it] }
        assertEquals(1, embeds.size)
        val first = embeds.values.first()
        assertEquals("乙.md", first.path)
        assertTrue(first.body.contains("乙的话"))
        assertFalse(first.body.contains("不该带进来"))
        assertEquals(1, first.nested.size)
        assertEquals("丙.md", first.nested[0].path)
        assertEquals(1, first.nested[0].nested.size)
        assertEquals("丁.md", first.nested[0].nested[0].path)
        assertTrue(first.nested[0].nested[0].nested.isEmpty())

        val selfLoop = EmbedResolver.resolveEmbeds(docs.getValue("环.md"), "环.md", catalog) { docs[it] }
        assertTrue(selfLoop.isEmpty())
    }

    @Test
    fun 附件盘点包含嵌入与HTML与正在写的草稿() {
        val nodes = listOf(
            FileNode("记.md", FileNode.Kind.DOC),
            FileNode("附件/一.png", FileNode.Kind.PICTURE, size = 120),
            FileNode("附件/二.png", FileNode.Kind.PICTURE, size = 240),
            FileNode("附件/三.png", FileNode.Kind.PICTURE, size = 360),
            FileNode("附件/孤儿.pdf", FileNode.Kind.OTHER, size = 500),
        )
        val saved = mapOf("记.md" to "![[附件/一.png]]\n<img src=\"附件/二.png\">")
        val drafts = mapOf("记.md" to "![[附件/一.png]]\n<img src=\"附件/二.png\">\n![](附件/三.png)")
        val usages = AttachmentAudit.scan(nodes, saved, drafts)
        assertEquals(listOf("附件/孤儿.pdf"), usages.filter { it.isUnused }.map { it.path })
    }

    @Test
    fun 字数统计与公众号内联样式拷贝() {
        val stats = TextStats.of("春茶 2026，好喝！\n\n第二段 Kotlin 语言。")
        assertEquals(11, stats.words)
        assertEquals(2, stats.paragraphs)
        assertTrue(stats.punctuation >= 3)
        assertEquals(1, stats.readingMinutes)

        val wechat = CopyFormat.render(CopyFormat.WeChat, "## 春茶\n\n喝茶有益。")
        assertTrue(wechat.contains("<h2 style=\""))
        assertTrue(wechat.contains("<p style=\""))
        assertFalse(wechat.lowercase().contains("purple"))
    }

    @Test
    fun 跨来源搬移先写好核对再把原件进回收站() = test {
        val desk = desk("茶.md" to "![茶](附件/茶.png)\n正文")
        val png = byteArrayOf(0x89.toByte(), 0x50, 0x4E, 0x47, 1, 2, 3, 4)
        desk.library.write(png, "附件/茶.png", desk.place)
        val second = desk.library.addOwn("第二处")
        desk.library.refresh(desk.place)
        desk.library.refresh(second.id)

        val doc = desk.card("茶.md")
        val moved = desk.library.moveAcrossPlaces(doc.id, second.id, "文集")
        assertEquals(second.id, moved.place)
        assertEquals("文集/茶.md", moved.path)
        assertEquals(png.toList(), desk.library.read("文集/附件/茶.png", second.id).toList())
        assertNull(desk.folder.text("茶.md"))
        val binned = desk.library.binned()
        assertTrue(binned.any { it.place == desk.place && it.path == "茶.md" })
    }
}
