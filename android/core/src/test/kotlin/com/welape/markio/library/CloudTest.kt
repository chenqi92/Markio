package com.welape.markio.library

import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
class CloudTest : Bench() {
    @Test
    fun 传上去再取下来一个字不差() = test {
        for (isOne in listOf(true, false)) {
            val server = cloud(isOne)
            val one = Rig(this@CloudTest, server)
            val two = Rig(this@CloudTest, server, name = "手机")
            one.put(
                "茶.md" to "春茶\n",
                "读书/a & b # 100% c.md" to "带怪字的\n",
                "读书/深/𠮷.md" to "四个字节的\n",
                "空的.md" to "",
            )
            one.disk.put(noise(70_000), "图/草图.bin")
            one.fine()
            two.fine()
            sameCloud(server, one, two)
            assertContentEquals(noise(70_000), two.disk.file("图/草图.bin").readBytes())
            assertEquals(5, server.all.size)

            two.put("茶.md" to "春茶一两\n", "空的.md" to "不空了\n")
            two.disk.file("读书/深/𠮷.md").delete()
            two.fine()
            one.fine()
            sameCloud(server, one, two)
            assertEquals("春茶一两\n", one.disk.text("茶.md"))
            assertEquals("不空了\n", one.disk.text("空的.md"))
            assertEquals(4, server.all.size)

            one.put("茶.md" to "")
            one.fine()
            two.fine()
            assertEquals("", two.disk.text("茶.md"))
            sameCloud(server, one, two)
        }
    }

    @Test
    fun 两边本来就一样的附件不用取() = test {
        for (isOne in listOf(true, false)) {
            val server = cloud(isOne)
            val one = Rig(this@CloudTest, server)
            val two = Rig(this@CloudTest, server, name = "手机")
            two.fine()
            for (at in 0 until 8) {
                val pic = noise(4_000, (at + 1).toLong())
                one.disk.put(pic, "图/$at.png")
                two.disk.put(pic, "图/$at.png")
            }
            one.put("茶.md" to "春茶\n")
            two.put("茶.md" to "春茶\n")
            one.fine()
            server.forgetRequests()
            two.fine()
            assertEquals(if (isOne) 1 else 0, server.requests.count(FakeCloud::isRead))
            assertEquals(0, server.requests.count(FakeCloud::isWrite))
            sameCloud(server, one, two)
        }
    }

    @Test
    fun 改名认得出来不用再传一遍() = test {
        for (isOne in listOf(true, false)) {
            val (server, one, two) = fiveCloud(isOne)
            one.disk.put(noise(5_000), "图.png")
            one.fine()
            two.fine()
            server.forgetRequests()

            one.disk.move("0.md", "读书/岩茶.md")
            one.disk.move("图.png", "读书/图.png")
            two.put("0.md" to (two.disk.text("0.md").orEmpty() + "手机上加的\n"))
            one.fine()
            assertEquals(2, server.requests.count(FakeCloud::isMove))
            assertEquals(0, server.requests.count(FakeCloud::isWrite))
            assertEquals(0, server.requests.count(FakeCloud::isRemoval))

            server.forgetRequests()
            two.fine()
            assertEquals(0, server.requests.count(FakeCloud::isRead))
            assertEquals(words(0 until 6) + "手机上加的\n", two.disk.text("读书/岩茶.md"))
            assertTrue(two.folder.trashed().isEmpty())
            one.fine()
            sameCloud(server, one, two)
            assertEquals(6, server.all.size)
        }
    }

    @Test
    fun 对面给一夹改名里面的跟着走() = test {
        for (isOne in listOf(true, false)) for (isDeep in listOf(false, true)) {
            val server = cloud(isOne)
            val one = Rig(this@CloudTest, server)
            for (at in 0 until 8) one.disk.put(words(at * 10 until at * 10 + 6), "旧/里面/$at.md")
            one.disk.put("不动的\n", "别的.md")
            one.fine()

            one.disk.put(one.disk.text("旧/里面/3.md").orEmpty() + "还没传的\n", "旧/里面/3.md")
            server.move("旧", if (isDeep) "归档/新" else "新")
            server.forgetRequests()
            one.fine()
            assertTrue(one.folder.trashed().isEmpty())
            sameCloud(server, one)
            assertEquals(9, server.all.size)
            assertEquals(words(30 until 36) + "还没传的\n", server.all["${if (isDeep) "归档/" else ""}新/里面/3.md"])
        }
    }

    @Test
    fun 整夹挪进来挪出去() = test {
        val server = cloud(isOne = true)
        val one = Rig(this@CloudTest, server)
        one.put("茶.md" to "春茶\n")
        one.fine()
        for (at in 0 until 6) server.putOutside("旅行", "$at.md", "第 $at 天\n")
        one.fine()
        assertEquals(1, one.disk.all().size)

        server.move("旅行", "旅行", fromOutside = server.other)
        one.fine()
        sameCloud(server, one)
        assertEquals(7, one.disk.all().size)

        server.move("旅行", "旅行", outside = server.other)
        val report = one.sync(isApproving = true)
        assertEquals(6, report.held.size)
        assertEquals(7, one.disk.all().size)
        one.fine()
        sameCloud(server, one)
        assertEquals(6, one.folder.trashed().size)
    }

    @Test
    fun 删了进回收站空了的文件夹也不留() = test {
        for (isOne in listOf(true, false)) {
            val (server, one, two) = fiveCloud(isOne)
            one.put("深/里/一.md" to "一\n")
            one.fine()
            two.fine()
            one.disk.file("深/里/一.md").delete()
            one.fine()
            assertEquals(1, server.requests.count(FakeCloud::isRemoval))
            two.fine()
            assertEquals(listOf("深/里/一.md"), two.folder.trashed().map { it.path })
            assertFalse(two.disk.file("深").exists())
            sameCloud(server, one, two)
        }
    }

    @Test
    fun 对面整夹删了改过的留下来() = test {
        for (isOne in listOf(true, false)) {
            val (server, one, _) = fiveCloud(isOne)
            one.put("深/一.md" to "一\n", "深/二.md" to "二\n")
            one.fine()
            one.fine()
            one.put("深/二.md" to "二，改过了\n")
            server.delete("深")
            one.fine()
            assertEquals(listOf("深/一.md"), one.folder.trashed().map { it.path })
            sameCloud(server, one)
            assertEquals("二，改过了\n", server.all["深/二.md"])

            one.fine()
            server.delete("深")
            one.sync(isApproving = true)
            one.fine()
            server.put("三\n", "深/三.md")
            server.forgetRequests()
            one.fine()
            sameCloud(server, one)
            assertEquals(6, server.all.size)
            assertEquals(1, server.requests.count(FakeCloud::isRead))
        }
    }

    @Test
    fun 资料库挑文件夹新建与连接() = test {
        for (isOne in listOf(true, false)) {
            val server = cloud(isOne)
            val lib = library(scratch().root, transport = server)
            val root: Place.Origin = if (isOne) Place.Origin.OneDrive() else Place.Origin.Dropbox()
            val topFolders = lib.folders(root, server.secret)
            assertTrue("笔记" in topFolders.map { it.name })

            val created = lib.makeFolder(" 新资料 ", root, server.secret)
            assertEquals("新资料", created.name)
            val place = lib.addRemote("云端", created.origin, server.secret)
            lib.create(place.id, "", "首篇", "你好\n")
            lib.refresh(place.id)
            assertNull(lib.status(place.id).trouble)

            val inside = lib.makeFolder("子夹", place.origin, place.id)
            val listedInside = lib.folders(place.origin, place.id)
            assertTrue(inside in listedInside)
        }
    }
}
