package com.welape.markio.library

import java.io.File
import java.nio.file.Files
import java.nio.file.Path
import java.time.Instant
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** 一趟里先做哪个后做哪个，什么时候停，做完收拾什么。 */
class OrderTest : Bench() {
    private fun Rig.age(path: String, date: Instant) = disk.file(path).setLastModified(date.toEpochMilli())

    /** 动了哪几个，按先后。写的时候先放到草稿里，看它最后叫什么。 */
    private fun work(server: FakeServer) =
        server.requests.filter { it.method in setOf("GET", "PUT", "DELETE") }.map { Paths.name(it.place) }.filter { !it.startsWith(".") }.distinct()

    @Test
    fun 先传附件再传文档再取附件最后才删() = test {
        val server = FakeDAV()
        val rig = Rig(this@OrderTest, server)
        val now = Instant.now()
        rig.put((1..9).associate { "$it.md" to "第 $it 篇" })
        rig.sync()
        for (path in listOf("8.md", "9.md")) if (path == "8.md") server.delete(path) else rig.disk.file(path).delete()
        server.put("半旧".toByteArray(), "对面半旧的.md", now.minusSeconds(200))
        server.put("最旧".toByteArray(), "对面最旧的.md", now.minusSeconds(9_000))
        server.put("图".toByteArray(), "附件/对面的.png", now)
        rig.put("附件/我的.png" to "图", "我最新的.md" to "新", "我旧的.md" to "旧")
        rig.age("我最新的.md", now.minusSeconds(100))
        rig.age("我旧的.md", now.minusSeconds(300))
        server.forgetRequests()
        rig.sync()
        assertEquals(listOf("我的.png", "我最新的.md", "对面半旧的.md", "我旧的.md", "对面最旧的.md", "对面的.png", "9.md"), work(server))
        assertNull(rig.disk.text("8.md"))
        assertEquals(rig.disk.all(), server.all)
    }

    @Test
    fun 取附件等太久不算断网() = test {
        val server = FakeDAV()
        val rig = Rig(this@OrderTest, server)
        for (at in 1..5) server.put("大", "大图$at.png")
        for (at in 6..9) server.put("小", "小图$at.png")
        server.fail { if (it.method == "GET" && "大图" in it.place) Fault.Silent else null }
        val report = rig.sync()
        assertNull(report.stopped)
        assertEquals((1..5).map { "大图$it.png" }.toSet(), report.troubles.keys)
        assertEquals((6..9).map { "小图$it.png" }.toSet(), rig.disk.all().keys)
        server.fail(null)
        rig.sync()
        assertEquals(server.all, rig.disk.all())
    }

    @Test
    fun 真连不上三次就停() = test {
        for ((fault, kind) in listOf(Fault.Lost to "png", Fault.Lost to "md", Fault.Silent to "md")) {
            val server = FakeDAV()
            val rig = Rig(this@OrderTest, server)
            rig.sync()
            for (at in 1..6) server.put("字 $at", "$at.$kind")
            server.fail { if (it.method == "GET") fault else null }
            val report = rig.sync()
            assertEquals(if (fault == Fault.Lost) Trouble.Code.Offline else Trouble.Code.Slow, report.stopped?.code)
            assertEquals(3, report.troubles.size, "$fault $kind")
        }
    }

    @Test
    fun 做到第几件() = test {
        val server = FakeDAV()
        val rig = Rig(this@OrderTest, server)
        for (at in 1..4) server.put("$at", "$at.md")
        rig.put("五.md" to "5", "图.png" to "6")
        rig.sync()
        assertEquals((1..6).map { it to 6 }, rig.steps)
        rig.steps.clear()
        rig.sync()
        assertEquals(emptyList(), rig.steps, "两边都一样的不算件数")
        server.put("改了", "3.md")
        rig.sync()
        assertEquals(listOf(1 to 1), rig.steps)
    }

    @Test
    fun 同步空出来的文件夹收掉() = test {
        val server = FakeDAV()
        val rig = Rig(this@OrderTest, server)
        rig.put((1..9).associate { "$it.md" to "第 $it 篇" })
        rig.put("旅行/京都/行程.md" to "一日", "旅行/京都/附件/地图.png" to "图", "读书/茶.md" to "春茶", "读书/酒.md" to "黄酒", "工作/周报.md" to "这周")
        // 用户自己建的，里面还没有东西。
        val own = listOf("空文集", "旅行/备用")
        for (path in own) rig.disk.file(path).mkdirs()
        rig.sync()
        rig.disk.put("缩略图", "旅行/京都/.DS_Store")
        rig.disk.put("缩略图", "旅行/京都/附件/Thumbs.db")
        for (path in listOf("旅行/京都/行程.md", "旅行/京都/附件/地图.png", "读书/茶.md")) server.delete(path)
        // 对面把“工作”改了名。
        server.delete("工作/周报.md")
        server.put("这周", "上班/这一年/周报.md")
        rig.sync(isApproving = true)
        assertEquals(setOf("空文集", "旅行", "旅行/备用", "读书", "上班", "上班/这一年"), folders(rig.disk.root))
        assertEquals("这周", rig.disk.text("上班/这一年/周报.md"))

        // 往上一级一级都空了，就都收掉，来源自己的那一层除外。
        server.delete("上班/这一年/周报.md")
        rig.sync()
        assertEquals(setOf("空文集", "旅行", "旅行/备用", "读书"), folders(rig.disk.root))
    }

    @Test
    fun 藏着东西的文件夹不收() = test {
        val server = FakeDAV()
        val rig = Rig(this@OrderTest, server)
        rig.put("一.md" to "1", "二.md" to "2", "仓库/说明.md" to "3", "图库/说明.md" to "4")
        rig.disk.put("[core]", "仓库/.git/config")
        rig.sync()
        Files.createSymbolicLink(rig.disk.file("图库/别处").toPath(), rig.disk.root.toPath())
        server.delete("仓库/说明.md")
        server.delete("图库/说明.md")
        rig.sync()
        assertEquals("[core]", rig.disk.text("仓库/.git/config"))
        assertTrue("图库" in folders(rig.disk.root))
        assertEquals(setOf("一.md", "二.md"), rig.disk.all().keys)
    }

    private fun folders(root: File): Set<String> =
        Files.walk(root.toPath()).use { all -> all.toList().map(Path::toFile).filter { it != root && it.isDirectory && !Files.isSymbolicLink(it.toPath()) } }
            .map { it.relativeTo(root).path }.filterNot { path -> path.split('/').any { it.startsWith(".") } }.toSet()
}
