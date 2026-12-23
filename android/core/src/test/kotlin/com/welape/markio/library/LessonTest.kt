package com.welape.markio.library

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** 踩过的坑：看不清楚的，不能当成没有了。 */
class LessonTest : Bench() {
    private val six = (0..5).associate { "$it.md" to "第 $it 篇" }

    @Test
    fun 列表不完整时谁也不删() = test {
        val faults = listOf(Fault.Login, Fault.HalfList, Fault.EmptyList, Fault.Status(500), Fault.Status(200), Fault.Status(204), Fault.ReplyLost, Fault.Lost)
        for (fault in faults) for (server in listOf(FakeDAV(), FakeS3())) {
            val rig = Rig(this@LessonTest, server)
            rig.put(six)
            rig.sync()
            assertEquals(six, server.all)
            rig.put("新的.md" to "刚写的")
            server.fail { if (server.isList(it)) fault else null }
            val report = rig.trySync()
            // 说是空的，也只能停下来问人。
            if (fault == Fault.EmptyList) assertEquals(6, report?.held?.size) else assertNull(report, "$fault")
            assertEquals(7, rig.disk.all().size)
            assertTrue(server.all.size >= 6)
            server.fail(null)
            rig.sync()
            assertEquals(7, rig.disk.all().size)
            assertEquals(rig.disk.all(), server.all)
        }
    }

    @Test
    fun 列表断在哪里都看得出来() = test {
        val server = FakeDAV()
        for ((path, text) in six) server.put(text, path)
        val whole = server.send(HttpRequest("PROPFIND", FakeDAV.ADDRESS, mapOf("Depth" to "1", "Authorization" to FakeDAV.basic("小陈", "密码")))).body
        assertEquals(7, DavXML.read(whole)?.size)
        for (cut in whole.indices) assertNull(DavXML.read(whole.copyOf(cut)), "断在 $cut")
    }

    @Test
    fun S3的列表断在哪里都看得出来() = test {
        val server = FakeS3()
        for ((path, text) in six) server.put(text, path)
        // 有的服务器不说一共几个，那样只能靠看有没有收尾。
        fun cut(size: Int) = server.remote {
            val reply = server.send(it)
            val body = String(reply.body).replace(Regex("<KeyCount>\\d+</KeyCount>"), "").toByteArray()
            HttpReply(reply.status, reply.headers, body.copyOf(minOf(size, body.size)))
        }
        assertEquals(6, cut(Int.MAX_VALUE).list().files.size)
        var size = 0
        while (true) {
            val seen = try {
                cut(size).list()
            } catch (_: Trouble) {
                size += 1
                continue
            }
            assertEquals(6, seen.files.size, "断在 $size")
            break
        }
    }

    @Test
    fun 有一个文件夹列不出来不当成里面没了() = test {
        val server = FakeDAV()
        val rig = Rig(this@LessonTest, server)
        rig.put("甲/一.md" to "1", "乙/二.md" to "2", "丙.md" to "3")
        rig.sync()
        server.fail { if (server.isList(it) && "甲" in it.place) Fault.Status(500) else null }
        rig.put("乙/二.md" to "2 改")
        assertEquals(emptyList(), rig.sync().held)
        assertEquals(3, rig.disk.all().size)
        assertEquals("2 改", server.all["乙/二.md"], "别的文件夹照常同步")
    }

    @Test
    fun 换了服务器或桶就从头认识() = test {
        val rig = Rig(this@LessonTest, FakeS3())
        rig.put(six)
        rig.sync()
        // 同样的地址，换一个空的桶名字下面。
        val other = FakeS3(prefix = "另一处")
        other.put("对面原有的", "6.md")
        other.put("第 0 篇", "0.md")
        rig.sync(other.remote())
        assertEquals(7, rig.disk.all().size)
        assertEquals(rig.disk.all(), other.all)
        assertEquals(six, rig.server.all, "原来那边一个字没动")
    }

    @Test
    fun 少一两个照删少一大批先问() = test {
        val server = FakeDAV()
        val rig = Rig(this@LessonTest, server)
        rig.put((0..39).associate { "$it.md" to "第 $it 篇" })
        rig.sync()
        for (at in 0..3) server.delete("$at.md")
        assertEquals(emptyList(), rig.sync().held)
        assertEquals(36, rig.disk.all().size)
        for (at in 4..8) server.delete("$at.md")
        assertEquals(5, rig.sync(isApproving = true).held.size)
        assertEquals(36, rig.disk.all().size)
        assertEquals(emptyList(), rig.sync().held)
        assertEquals(31, rig.disk.all().size)
        // 反过来，本地少了一大批，对面也先不删。
        for (at in 9..14) rig.disk.file("$at.md").delete()
        server.forgetRequests()
        assertEquals(6, rig.sync().held.size)
        assertEquals(31, server.all.size)
        assertTrue(server.requests.none { it.method == "DELETE" })
    }

    @Test
    fun 总共就一篇没了也要问() = test {
        val rig = Rig(this@LessonTest, FakeDAV())
        rig.put("一.md" to "1")
        rig.sync()
        rig.server.delete("一.md")
        assertEquals(listOf("一.md"), rig.sync().held)
        assertEquals(1, rig.disk.all().size)
    }

    // 一个坏的不耽误别的

    @Test
    fun 一个传不上去别的照传() = test {
        val server = FakeDAV()
        val rig = Rig(this@LessonTest, server)
        server.fail { if (it.method in setOf("PUT", "MOVE") && encoded("3.md") in "${it.header("Destination")}${it.url}") Fault.Status(413) else null }
        rig.put(six)
        val report = rig.sync()
        assertEquals(setOf("3.md"), report.troubles.keys)
        assertNull(report.stopped)
        assertEquals(5, server.all.size)
    }

    @Test
    fun 断在半路下次接着来() = test {
        val server = FakeDAV()
        val rig = Rig(this@LessonTest, server)
        rig.put((0..19).associate { "$it.md" to "第 $it 篇" })
        rig.trySync(Kill(server, 60))
        val half = server.all.size
        assertTrue(half in 1..19, "$half")
        server.forgetRequests()
        rig.sync()
        assertEquals(20, server.all.size)
        // 已经传好的不再传。
        assertEquals(20 - half, server.requests.count { it.method == "PUT" })
    }

    @Test
    fun 两边本来就一样的直接登记() = test {
        val server = FakeDAV()
        val rig = Rig(this@LessonTest, server)
        for ((path, text) in six) server.put(text, path)
        rig.put(six)
        val report = rig.sync()
        assertTrue(report.pulled.isEmpty() && report.clashes.isEmpty() && report.troubles.isEmpty())
        assertTrue(server.requests.none { it.method == "PUT" && Tree.DRAFT !in it.place })
        assertEquals(listOf(six, six), listOf(server.all, rig.disk.all()))
    }

    // 名字

    @Test
    fun 各种名字和空文件都来回得了() = test {
        val names = listOf("a & b.md", "c#d.md", "100%.md", "100%25.md", "空 格/中 文.md", "e+f?.md", "Caf\u00e9.md", "ｱ;=@:,'()[]~.md", "空的.md")
        val files = names.associateWith { if (it == "空的.md") "" else "这是$it" }
        for (server in listOf(FakeDAV(), FakeS3())) {
            val first = Rig(this@LessonTest, server)
            val second = Rig(this@LessonTest, server)
            first.put(files)
            first.sync()
            assertEquals(files, server.all)
            assertEquals(emptyMap(), second.sync().troubles)
            assertEquals(files, second.disk.all())
            // 改和删也认得同一个名字。
            second.put(names.associateWith { "改过" })
            second.sync()
            first.sync()
            assertEquals(names.associateWith { "改过" }, first.disk.all())
        }
    }

    @Test
    fun 拆开写的重音字母和合着写的是同一篇() = test {
        val server = FakeDAV()
        val rig = Rig(this@LessonTest, server)
        server.put("对面的\n", "Cafe\u0301.md")
        rig.put("Caf\u00e9.md" to "对面的\n")
        rig.sync()
        assertEquals(listOf(1, 1), listOf(rig.disk.all().size, server.all.size))
        rig.put("Caf\u00e9.md" to "对面的\n\n改过\n")
        rig.sync()
        assertEquals(mapOf("Cafe\u0301.md" to "对面的\n\n改过\n"), server.all)
        // 对面删了，这边跟着删；这边删了，对面也一样。
        server.put("别的", "别的.md")
        rig.sync()
        rig.folder.trash("Caf\u00e9.md")
        rig.sync()
        assertEquals(setOf("别的.md"), server.all.keys)
    }

    // 合不上

    @Test
    fun 合不上两份都留而且原来位置放对面的() = test {
        val server = FakeDAV()
        val first = Rig(this@LessonTest, server)
        val second = Rig(this@LessonTest, server)
        first.put("图.bin" to "一\u0000")
        first.sync()
        second.sync()
        first.put("图.bin" to "二\u0000")
        second.put("图.bin" to "三\u0000")
        first.sync()
        val copy = second.sync().clashes.single()
        assertEquals("图.bin", Paths.clashOriginal(copy))
        assertEquals(mapOf("图.bin" to "二\u0000", copy to "三\u0000"), second.disk.all())
        first.sync()
        assertEquals(second.disk.all(), first.disk.all())
        assertTrue("三\u0000" in second.kept, "换下来之前留过底")
        assertNotNull(server.all[copy])
    }
}
