package com.welape.markio.library

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue

/** 传到一半、没有回音：怎么断都不丢字。 */
class HalfwayTest : Bench() {
    private val torn = FakeDAV.careless.copy(canMove = false, tears = true)

    /** 头一次碰上 `isTarget` 的请求时做一件事。 */
    private fun once(isTarget: (HttpRequest) -> Boolean, work: () -> Fault?): (HttpRequest) -> Fault? {
        var isDone = false
        return {
            if (isDone || !isTarget(it)) null else {
                isDone = true
                work()
            }
        }
    }

    @Test
    fun 先传到旁边再换上去() = test {
        val server = FakeDAV()
        val rig = Rig(this@HalfwayTest, server)
        rig.put("一.md" to words(0..8))
        rig.sync()
        rig.put("一.md" to words(0..9))
        server.fail { if (it.method == "PUT") Fault.Cut else null }
        rig.trySync()
        assertEquals(words(0..8), server.all["一.md"], "断了也看不见半截的")
        server.fail(null)
        rig.sync()
        assertEquals(mapOf("一.md" to words(0..9)), server.all)
        assertEquals(server.all, rig.disk.all())
        assertEquals(1, server.leftovers.size, "只剩断的那一回留下的，名字点开头，看不见")
    }

    @Test
    fun 没收全的不写进本地() = test {
        val server = FakeDAV()
        val rig = Rig(this@HalfwayTest, server)
        var isShort = false
        val line = Transport { request ->
            val reply = server.send(request)
            if (isShort && request.method == "GET") HttpReply(reply.status, reply.headers, reply.body.copyOf(reply.body.size / 2)) else reply
        }
        server.put(words(0..8), "一.md")
        rig.sync(over = line)
        server.put(words(0..11), "一.md")
        server.put(words(20..29), "二.md")
        isShort = true
        assertEquals(setOf("一.md", "二.md"), rig.sync(over = line).troubles.keys)
        assertEquals(mapOf("一.md" to words(0..8)), rig.disk.all())
        isShort = false
        rig.sync(over = line)
        assertEquals(server.all, rig.disk.all())
    }

    @Test
    fun 下载的时候本地又写了字() = test {
        val server = FakeDAV()
        val rig = Rig(this@HalfwayTest, server)
        rig.put("一.md" to "甲\n\n乙\n\n丙\n")
        rig.sync()
        server.put("甲，对面写的\n\n乙\n\n丙\n", "一.md")
        server.fail(
            once({ it.method == "GET" }) {
                rig.put("一.md" to "甲\n\n乙\n\n丙，刚写的\n")
                null
            },
        )
        rig.sync()
        assertEquals(mapOf("一.md" to "甲，对面写的\n\n乙\n\n丙，刚写的\n"), rig.disk.all())
        assertEquals(rig.disk.all(), server.all)
    }

    @Test
    fun 别人留下的半截不当成后半篇被删了() = test {
        val server = FakeDAV(torn)
        val rig = Rig(this@HalfwayTest, server)
        val whole = words(0..8)
        val half = whole.take(whole.length / 2)
        server.put(whole, "一.md")
        rig.sync()
        // 有没有记录，都看得出来是半截。
        for (losesBooks in listOf(false, true)) {
            if (losesBooks) rig.loseBooks()
            server.put(half, "一.md")
            assertNotNull(rig.sync().troubles["一.md"])
            assertEquals(whole, rig.disk.text("一.md"))
            server.put("$whole\n后来传完的\n", "一.md")
            rig.sync()
            assertEquals("$whole\n后来传完的\n", rig.disk.text("一.md"))
            server.put(whole, "一.md")
            rig.clock.skip(Engine.CROSSING)
            rig.sync()
            rig.put("一.md" to whole)
        }
    }

    @Test
    fun 我传到一半被别人接着改过也不丢后半篇() = test {
        val server = FakeDAV(torn)
        val rig = Rig(this@HalfwayTest, server)
        rig.put("一.md" to words(0..8))
        rig.sync()
        rig.clock.skip(Engine.CROSSING)
        rig.sync()
        rig.put("一.md" to "新的开头\n" + words(0..8))
        server.fail { if (it.method == "PUT") Fault.Cut else null }
        rig.trySync()
        server.fail(null)
        val half = assertNotNull(server.all["一.md"])
        assertTrue(half.startsWith("新的开头") && "〔8〕" !in half)
        server.put("$half\n别人加的\n", "一.md")
        rig.clock.skip(3_600)
        rig.sync()
        val all = server.all.getValue("一.md")
        for (at in 0..8) assertTrue("第〔$at〕段" in all)
        assertTrue("别人加的" in all)
        assertEquals(rig.disk.all(), server.all)
    }

    @Test
    fun 传了没回音不丢也不重() = test {
        for (fault in listOf(Fault.ReplyLost, Fault.Lost)) for (kind in 0..2) {
            val server = listOf(FakeDAV(), FakeDAV(FakeDAV.careless.copy(canMove = false)), FakeS3())[kind]
            val rig = Rig(this@HalfwayTest, server)
            rig.put("一.md" to words(0..2))
            rig.sync()
            rig.put("一.md" to words(0..3))
            server.fail(once({ it.method in setOf("PUT", "MOVE") }) { fault })
            rig.trySync()
            server.fail(null)
            rig.put("一.md" to words(0..4))
            rig.sync()
            assertEquals(mapOf("一.md" to words(0..4)), server.all)
            assertEquals(server.all, rig.disk.all())
        }
    }

    @Test
    fun 没回音以后对面有一段很像的不当成是我写的() = test {
        val server = FakeDAV(FakeDAV.careless.copy(canMove = false))
        val rig = Rig(this@HalfwayTest, server)
        rig.put("一.md" to "标题\n")
        rig.sync()
        rig.put("一.md" to "标题\n\n第〔1〕段\n")
        server.fail { if (it.method == "PUT") Fault.Lost else null }
        rig.trySync()
        server.fail(null)
        server.put("标题\n\n第〔9〕段\n", "一.md")
        rig.clock.skip(100)
        repeat(3) { rig.sync() }
        val whole = rig.disk.all().values.joinToString("")
        assertTrue("第〔1〕段" in whole && "第〔9〕段" in whole)
        assertEquals(rig.disk.all(), server.all)
    }

    @Test
    fun 删了没回音那个名字又被别人用了() = test {
        val server = FakeDAV()
        val rig = Rig(this@HalfwayTest, server)
        rig.put("旧名.md" to words(0..3), "别的.md" to "2")
        rig.sync()
        // 改了名又改了字，对面只能一删一增；删的那一下没有回音。
        rig.folder.trash("旧名.md")
        server.fail { if (it.method == "DELETE") Fault.ReplyLost else null }
        rig.trySync()
        server.fail(null)
        assertEquals(mapOf("别的.md" to "2"), server.all)
        server.put("后来的人写的", "旧名.md")
        rig.put("新名.md" to words(0..3))
        rig.sync()
        assertEquals(mapOf("别的.md" to "2", "旧名.md" to "后来的人写的", "新名.md" to words(0..3)), rig.disk.all())
        assertEquals(rig.disk.all(), server.all)
    }

    @Test
    fun 删了没回音又还原回来的不再删一遍() = test {
        val server = FakeDAV()
        val rig = Rig(this@HalfwayTest, server)
        rig.put("一.md" to "1", "二.md" to "2")
        rig.sync()
        rig.folder.trash("一.md")
        server.fail { if (it.method == "DELETE") Fault.ReplyLost else null }
        rig.trySync()
        server.fail(null)
        rig.folder.restore("一.md")
        rig.sync()
        assertEquals(mapOf("一.md" to "1", "二.md" to "2"), rig.disk.all())
        assertEquals(rig.disk.all(), server.all)
    }
}
