package com.welape.markio.library

import java.time.Instant
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue

/** 踩过的坑：是哪一版、服务器会什么。 */
class TraitsTest : Bench() {
    @Test
    fun 没有标记时十秒内的改动也看得出来() = test {
        val server = FakeDAV(FakeDAV.careless.copy(tag = null, tellsTag = false)) { Instant.ofEpochSecond(1_800_000_000) }
        val rig = Rig(this@TraitsTest, server)
        server.put("买 2 盒", "一.md")
        rig.sync()
        // 大小一样，时间只记到秒，看上去和刚才那一版一模一样。
        server.put("买 3 盒", "一.md")
        rig.sync()
        assertEquals("买 3 盒", rig.disk.text("一.md"))
    }

    @Test
    fun 写的时候都带着条件() = test {
        for (server in listOf(FakeDAV(FakeDAV.Manner(canMove = false)), FakeS3())) {
            val rig = Rig(this@TraitsTest, server)
            for (text in listOf("1", "2")) {
                rig.put("一.md" to text)
                rig.sync()
            }
            val puts = server.requests.filter { it.method == "PUT" && ".markio" !in it.place }
            assertEquals(2, puts.size)
            assertEquals("*", puts[0].header("If-None-Match"))
            assertNotNull(puts[1].header("If-Match"))
        }
    }

    @Test
    fun 列完以后被别人抢先改了不盖掉() = test {
        for (manner in listOf(FakeDAV.Manner(), FakeDAV.careless, FakeDAV.Manner(canMove = false))) {
            val server = FakeDAV(manner)
            val rig = Rig(this@TraitsTest, server)
            rig.put("一.md" to "甲\n\n乙\n\n丙\n")
            rig.sync()
            rig.clock.skip(Engine.CROSSING)
            rig.sync()
            rig.put("一.md" to "甲\n\n乙\n\n丙，我写的\n")
            // 我这边要写了，别人刚好写完。
            var isDone = false
            server.fail {
                if (it.method == "PUT" && !isDone) {
                    isDone = true
                    server.put("甲，别人写的\n\n乙\n\n丙\n", "一.md")
                }
                null
            }
            rig.sync()
            assertEquals("甲，别人写的\n\n乙\n\n丙，我写的\n", server.all["一.md"])
            assertEquals(server.all, rig.disk.all())
        }
    }

    @Test
    fun 见了条件就拒绝的不当成会() = test {
        val server = FakeDAV(FakeDAV.Manner(hatesConditions = true))
        val traits = server.remote().probe(true)
        assertTrue(!traits.guardsWrites && !traits.guardsRemoval && !traits.guardsMove)
        val rig = Rig(this@TraitsTest, server)
        for (text in listOf("1", "2")) {
            rig.put("一.md" to text)
            rig.sync()
        }
        assertEquals(mapOf("一.md" to "2"), server.all)
    }

    @Test
    fun 会什么看得准() = test {
        val whole = FakeDAV().remote().probe(true)
        assertTrue(whole.guardsWrites && whole.guardsRemoval && whole.canMove && whole.guardsMove && whole.guardsNewMove && whole.tellsTag && !whole.mayTear)
        val poor = FakeDAV(FakeDAV.careless.copy(canMove = false, honorsOverwrite = false, tellsTag = false)).remote().probe(true)
        assertEquals(RemoteTraits(mayTear = true), poor)
        assertEquals(whole, RemoteTraits.read(whole.code))
        // 地址写成完整的也认得。
        val absolute = FakeDAV(FakeDAV.Manner(isAbsolute = true))
        absolute.put("茶", "喝的/茶.md")
        assertEquals(listOf("喝的/茶.md"), absolute.remote().list().files.map { it.path })
    }

    /** 试的时候偶尔回一个 500 或者一张登录页，不能就此认定它不会，更不能认定它会。 */
    @Test
    fun 试本领时碰上临时的毛病不会记错() = test {
        val servers = listOf(FakeDAV(), FakeDAV(FakeDAV.careless), FakeS3(), FakeS3(FakeS3.careless))
        for (fault in listOf(Fault.Status(500), Fault.Status(503), Fault.Login, Fault.Lost, Fault.ReplyLost, Fault.Cut)) for (server in servers) {
            server.fail(null)
            server.forgetRequests()
            val truth = server.remote().probe(true)
            for (at in server.requests.indices) {
                var count = 0
                server.fail { if (count++ == at) fault else null }
                val traits = try {
                    server.remote().probe(true)
                } catch (_: Trouble) {
                    continue
                }
                // 桶名放在哪里两种都行得通，不算错。
                assertEquals(truth, traits.copy(isHostStyle = truth.isHostStyle), "$fault 第 $at 个请求")
            }
        }
    }

    @Test
    fun 取文件时来了登录页不当成正文() = test {
        for (server in listOf(FakeDAV(), FakeS3())) {
            val rig = Rig(this@TraitsTest, server)
            rig.put("一.md" to "原来的\n")
            rig.sync()
            server.put("别处写的\n", "一.md")
            server.fail { if (it.method == "GET" && !server.isList(it)) Fault.Login else null }
            assertNotNull(rig.sync().troubles["一.md"])
            assertEquals("原来的\n", rig.disk.text("一.md"))
            server.fail(null)
            rig.sync()
            assertEquals("别处写的\n", rig.disk.text("一.md"))
            assertEquals(rig.disk.all(), server.all)
        }
    }

    @Test
    fun 时间的新老写法都认得() {
        val time = Instant.parse("1994-11-06T08:49:37Z")
        for (text in listOf("Sun, 06 Nov 1994 08:49:37 GMT", "Sunday, 06-Nov-94 08:49:37 GMT")) assertEquals(time, HttpDate.read(text), text)
        assertEquals("Sun, 06 Nov 1994 08:49:37 GMT", HttpDate.write(time))
        for (text in listOf("", "昨天", "Sun, 32 Nov 1994 08:49:37 GMT")) assertEquals(null, HttpDate.read(text), text)
    }
}
