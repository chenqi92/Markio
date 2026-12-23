package com.welape.markio.library

import com.welape.markio.text.Merge
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertTrue

/** 挡不住同时写的服务器上：被没看见的人盖掉了，要补得回来，又不能来回改个没完。 */
class OverrunTest : Bench() {
    private fun rig(server: FakeServer, vararg files: Pair<String, String>) = Rig(this, server).also { it.put(*files) }

    @Test
    fun 差一个字的两段是两件事() {
        fun there(mine: String, theirs: String) = Traces.isThere("", mine, theirs)
        assertEquals(false, there("第〔1〕段", "第〔9〕段"))
        assertEquals(false, Traces.isThere("买 2 盒", "买 3 盒", "买 2 盒"))
        assertEquals(false, there("好\n好", "好"))
        assertEquals(true, there("第〔1〕段", "别的\n第〔1〕段"))
        assertEquals(false, Traces.landed("甲\n乙", "甲\n乙\n第〔1〕段", "甲\n乙\n第〔9〕段"))
    }

    @Test
    fun 挡不住同时写的服务器上两台设备不会来回改个没完() = test {
        // 名字、标记、时间各有各的缺法。
        for (server in listOf(FakeS3(FakeS3.careless), FakeS3(FakeS3.careless.copy(tellsTag = false)), FakeDAV(FakeDAV.careless))) {
            val rigs = listOf(rig(server, "一.md" to "头\n\n尾\n"), rig(server))
            for (one in rigs) one.sync()
            for ((at, one) in rigs.withIndex()) one.put("一.md" to "头\n\n第〔${at + 1}〕段\n\n尾\n")
            // 两台几乎同时写，读回来核对的那一下又断了。
            server.fail { if (it.method in setOf("GET", "HEAD") && !server.isList(it)) Fault.Lost else null }
            for (one in rigs) one.trySync()
            server.fail(null)
            var rounds = 0
            do {
                rounds += 1
                var didWork = false
                for (one in rigs) {
                    for (other in rigs) other.clock.skip(61)
                    if (one.sync().didWork) didWork = true
                }
            } while (didWork && rounds < 12)
            assertTrue(rounds < 12)
            for (one in rigs) assertEquals(server.all, one.disk.all())
            val text = server.all.getValue("一.md")
            assertTrue("第〔1〕段" in text && "第〔2〕段" in text, text)
        }
    }

    @Test
    fun 被盖掉以后别人又接着写也补得回来() = test {
        for (canMove in listOf(true, false)) {
            val server = FakeDAV(FakeDAV.careless.copy(canMove = canMove))
            val rig = rig(server, "一.md" to "标题\n")
            rig.sync()
            rig.put("一.md" to "标题\n\n第〔1〕段\n")
            rig.sync()
            // 同时写的人没看见我这一段。隔了很久又添了一段，我才再看。
            rig.clock.skip(3_600)
            server.put("标题\n\n第〔9〕段\n\n后来的\n", "一.md")
            rig.sync()
            val text = rig.disk.text("一.md").orEmpty()
            assertTrue("第〔1〕段\n" in text && "第〔9〕段\n\n后来的" in text, text)
            assertEquals(rig.disk.all(), server.all)
        }
    }

    @Test
    fun 刚写好就被没看见的人删了要传回去() = test {
        for (manner in listOf(FakeDAV.Manner(guardsDelete = false), FakeDAV.careless)) {
            val server = FakeDAV(manner)
            val rig = rig(server, "一.md" to "标题\n", "二.md" to "2", "三.md" to "3")
            rig.sync()
            rig.clock.skip(Engine.CROSSING)
            rig.sync()
            rig.put("一.md" to "标题\n\n刚写的\n")
            rig.sync()
            server.delete("一.md")
            rig.sync()
            assertEquals("标题\n\n刚写的\n", server.all["一.md"])
            assertEquals(rig.disk.all(), server.all)
            // 过一会儿看过了还在，再删就是真的删了。
            rig.clock.skip(Engine.CROSSING)
            rig.sync()
            server.delete("一.md")
            rig.sync()
            assertEquals(2, rig.disk.all().size)
        }
    }

    @Test
    fun 看得太早不算核实过() = test {
        val server = FakeDAV(FakeDAV.careless)
        val rig = rig(server, "一.md" to "标题\n")
        rig.sync()
        rig.clock.skip(Engine.CROSSING)
        rig.sync()
        rig.put("一.md" to "标题\n\n第〔1〕段\n")
        // 刚写完就看，还在；可是同时写的那个人慢，这时候才盖上来。
        repeat(2) { rig.sync() }
        server.put("标题\n\n第〔9〕段\n", "一.md")
        rig.sync()
        val text = server.all.getValue("一.md")
        assertTrue("第〔1〕段" in text && "第〔9〕段" in text, text)
        assertEquals(rig.disk.all(), server.all)
    }

    @Test
    fun 核实过的别处删了就是删了() = test {
        val server = FakeDAV(FakeDAV.careless)
        val rig = rig(server, "一.md" to "标题\n")
        rig.sync()
        rig.put("一.md" to "标题\n\n第〔1〕段\n")
        rig.sync()
        rig.clock.skip(Engine.CROSSING)
        rig.sync()
        server.put("标题\n\n改成别的\n", "一.md")
        rig.sync()
        assertEquals(mapOf("一.md" to "标题\n\n改成别的\n"), rig.disk.all())
        assertEquals(rig.disk.all(), server.all)
    }

    @Test
    fun 没核实就被接着往下写的不会多出一行() = test {
        val server = FakeDAV(FakeDAV.careless)
        val rig = rig(server, "一.md" to "我今天去了\n")
        rig.sync()
        server.put("我今天去了公园\n", "一.md")
        rig.sync()
        assertEquals(mapOf("一.md" to "我今天去了公园\n"), rig.disk.all())
        assertEquals(rig.disk.all(), server.all)
        assertEquals(mapOf("第〔1〕段" to 1), Traces.missing("", "第〔1〕段", "第〔9〕段"))
        assertTrue(Traces.missing("我今天去了公园", "我今天去了公园\n我今天去了", "我今天去了公园").isNotEmpty(), "原来就有的不算")
    }

    @Test
    fun 几千行都不一样也算得动() = test {
        val (mine, theirs) = listOf("我写的", "对面的").map { who -> (0 until 3_000).joinToString("\n") { "${who}第 $it 行" } }
        assertEquals(3_000, Traces.missing("", mine, theirs).size)
        val both = assertIs<Merge.Result.Merged>(Traces.merge(Traces.Start.Overrun(null), null, mine, theirs))
        assertEquals(6_000, both.text.split('\n').count { it.isNotEmpty() })
    }

    @Test
    fun 补回去的时候只添不减() {
        fun fill(before: String, mine: String, theirs: String) =
            assertIs<Merge.Result.Merged>(Traces.merge(Traces.Start.Overrun("旧"), before, mine, theirs)).text
        // 我把甲改成了乙，对面还是甲：说不准是没看见还是又改了回去，两个都留。
        assertEquals("头\n第〔1〕段\n第〔2〕段\n尾", fill("头\n第〔1〕段\n尾", "头\n第〔2〕段\n尾", "头\n第〔1〕段\n尾"))
        // 接着写的，原来那半句不用再留一遍。
        assertEquals("头\n今天下雨\n尾\n又", fill("头\n今天\n尾", "头\n今天下雨\n尾", "头\n今天\n尾\n又"))
        // 对面已经有的不再添一遍，我删掉的也不再删。
        assertEquals("头\n删掉的\n尾\n别的\n我的一\n我的二", fill("头\n删掉的\n尾", "头\n尾\n我的一\n我的二", "头\n删掉的\n尾\n别的\n我的一"))
    }
}
