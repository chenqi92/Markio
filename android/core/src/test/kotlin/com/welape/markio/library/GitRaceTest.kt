package com.welape.markio.library

import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertNull
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 推没推成说不清、推之前对面又变了：说好的那一版不能记错，记错了同一句话就会出现两遍，或者别处删掉的又回来。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal open class GitRaceTest : GitBench() {
    // 对面清空了

    private suspend fun asked(device: Rig, here: Map<String, String>): List<String> {
        val report = device.sync()
        assertEquals(here, device.disk.all())
        assertEquals(emptyList(), device.folder.trashed())
        return report.held
    }

    /** 问了还没答，只因为改过一篇、别人补回一篇，就当成答了，把别的都扔掉。 */
    @Test
    fun 清空以后改过一篇也不能不问就删() = test {
        for (how in listOf("清空", "重建", "补回一篇")) {
            val (server, one, _) = five()
            if (how == "重建") server.git("update-ref", "-d", "refs/heads/main") else server.commit(*server.all.keys.map { it to null }.toTypedArray())
            one.put("0.md" to "改过了\n\n" + lines(0, 6))
            val here = one.disk.all().toMutableMap()
            assertEquals(5, asked(one, here).size)
            // 还没问清楚，改过的也先不往空仓库里推。
            assertEquals(0, server.pushes)
            if (how == "补回一篇") server.commit("1.md" to lines(10, 16))
            one.put("2.md" to "问着的时候又改了一篇\n")
            here["2.md"] = "问着的时候又改了一篇\n"
            repeat(2) { assertEquals(if (how == "补回一篇") listOf("0.md", "2.md", "3.md", "4.md") else listOf("0.md", "1.md", "2.md", "3.md", "4.md"), asked(one, here), how) }
            one.books { Engine(one.folder, server.remote(), it, "书房").putBack(one.disk.all().keys.toList()) }
            fine(one)
            assertEquals(here, server.all)
            same(server, one)
        }
    }

    /** 答了是真删的：没改过的进回收站，改过的留下来推上去。 */
    @Test
    fun 答了是真删的改过的那篇还在() = test {
        val (server, one, _) = five()
        server.commit(*server.all.keys.map { it to null }.toTypedArray())
        one.put("0.md" to "改过了")
        one.sync()
        one.sync(isApproving = true)
        fine(one)
        assertEquals(mapOf("0.md" to "改过了"), server.all)
        same(server, one)
        assertEquals(4, one.folder.trashed().size)
    }

    // 说好的那一版

    private fun edited(text: String) = text.replace("第〔3〕段", "第〔3〕段，书房改过")

    /** 对面删了、我改过，要重新传上去；还没传成，对面又放回来了：照原来说好的合，不能一句写两遍。 */
    @Test
    fun 对面删了我改过推的时候又放回来了() = test {
        for (isCutOff in listOf(true, false)) {
            val (server, one, _) = five()
            val text = lines(0, 6)
            server.commit("0.md" to null)
            one.put("0.md" to edited(text))
            val first = once()
            server.fail {
                if (!it.isGreeting || !first()) return@fail null
                // 推之前打招呼的那一下断了，或者正好在这一下之前放回来。
                if (isCutOff) return@fail Fault.Lost
                server.commit("0.md" to text)
                null
            }
            if (isCutOff) {
                assertEquals(Trouble.Code.Offline, one.sync().stopped?.code)
                server.commit("0.md" to text)
            }
            fine(one)
            assertEquals(edited(text), server.all["0.md"])
            assertEquals(5, server.all.size)
            same(server, one)
        }
    }

    /** 头一次推没有回音；第二次打招呼的时候它才到，`then` 是人这时候又做的。 */
    private fun late(server: FakeGit, vararg files: Pair<String, String?>, then: () -> Unit) {
        val first = once()
        var greetings = 0
        server.fail {
            if (it.isPush && first()) return@fail Fault.Lost
            if (!it.isGreeting || ++greetings != 2) return@fail null
            server.commit(*files)
            then()
            null
        }
    }

    /** 头一次推没有回音，其实晚了一会儿才到，把第二次挤掉了。第一次写过什么不能跟着忘掉。 */
    @Test
    fun 头一次推晚到了第二次被退回() = test {
        val (server, one, two) = five()
        val text = lines(0, 6)
        late(server, "0.md" to "$text\n今天喝了茶\n") { one.put("0.md" to "$text\n今天喝了茶，又喝了酒\n") }
        one.put("0.md" to "$text\n今天喝了茶\n")
        fine(one)
        assertEquals("$text\n今天喝了茶，又喝了酒\n", server.all["0.md"])
        fine(two)
        same(server, one, two)
    }

    @Test
    fun 头一次改名晚到了第二次被退回() = test {
        val (server, one, two) = five()
        val text = lines(20, 26)
        val fresh = text.replace("第〔23〕段", "第〔23〕段，书房改过")
        late(server, "二.md" to text, "2.md" to null) { one.put("二.md" to fresh) }
        one.disk.move("2.md", "二.md")
        fine(one)
        assertEquals(fresh, server.all["二.md"])
        fine(two)
        assertEquals(5, server.all.size)
        same(server, one, two)
    }

    /** 删的那一次晚到，人这时候又把它原样放了回来：是新放的，不能再跟着删一遍。 */
    @Test
    fun 头一次删晚到了人又放回来() = test {
        val (server, one, two) = five()
        late(server, "1.md" to null) { one.put("1.md" to lines(10, 16)) }
        one.disk.file("1.md").delete()
        fine(one)
        assertEquals(lines(10, 16), one.disk.text("1.md"))
        fine(two)
        assertEquals(lines(10, 16), server.all["1.md"])
        same(server, one, two)
    }

    /** 推没推成说不清，别处接着删了末尾：Git 不会只收一半，短了就是真的删了，不能又添回来。 */
    @Test
    fun 没推成的时候别处删了末尾不能又回来() = test {
        for ((cut, both) in listOf("头\n" to "头\n\n书房加的\n", "" to "\n书房加的\n")) {
            val (server, one, two) = five()
            one.put("茶.md" to "头\n\n尾\n")
            fine(one)
            fine(two)
            one.put("茶.md" to "头\n\n尾\n\n书房加的\n")
            var isOut = false
            server.fail {
                isOut = isOut || it.isPush
                if (isOut) Fault.Lost else null
            }
            assertEquals(Trouble.Code.Offline, one.sync().stopped?.code)
            server.fail(null)
            two.put("茶.md" to cut)
            fine(two)
            fine(one)
            fine(two)
            same(server, one, two)
            assertEquals(both, server.all["茶.md"])
            assertEquals(6, server.all.size)
        }
    }

    // 推成了，回音没听到，网一直断到下一次。离开应用的那一刻常常这样

    private fun cutOff(server: FakeGit, fault: Fault = Fault.ReplyLost) {
        var isOut = false
        server.fail {
            if (isOut) Fault.Lost else if (!it.isPush) null else {
                isOut = true
                fault
            }
        }
    }

    private suspend fun lose(server: FakeGit, device: Rig, fault: Fault = Fault.ReplyLost) {
        cutOff(server, fault)
        assertEquals(Trouble.Code.Offline, device.sync().stopped?.code)
        server.fail(null)
    }

    /** 别处接着同一句往下写：是一句，不是两句。这台又接着写的也不能乱。 */
    @Test
    fun 推成了没听到别处接着写同一句() = test {
        for (more in listOf("", "\n\n书房后来又写的\n")) {
            val (server, one, two) = five()
            val text = lines(0, 6)
            one.put("0.md" to "$text\n今天喝了")
            lose(server, one)
            fine(two)
            two.put("0.md" to "$text\n今天喝了茶")
            fine(two)
            if (more.isNotEmpty()) one.put("0.md" to "$text\n今天喝了$more")
            fine(one)
            assertEquals("$text\n今天喝了茶$more", server.all["0.md"])
            fine(two)
            same(server, one, two)
        }
    }

    /** 改了名，别处在新名字上改了一行：旧的那一行不能又回来。 */
    @Test
    fun 改名推成了没听到别处改了一行() = test {
        val (server, one, two) = five()
        one.disk.move("0.md", "零.md")
        lose(server, one)
        fine(two)
        val text = lines(0, 6).replace("第〔3〕段", "第〔3〕段，手机改过")
        two.put("零.md" to text)
        fine(two)
        fine(one)
        assertEquals(text to null, server.all["零.md"] to server.all["0.md"])
        fine(two)
        same(server, one, two)
    }

    /** 改过一篇，别处给它换了名字：只有一篇，不能旧名字上又冒出来一份。 */
    @Test
    fun 推成了没听到别处换了名字() = test {
        val (server, one, two) = five()
        val text = lines(0, 6) + "\n书房加的\n"
        one.put("0.md" to text)
        lose(server, one)
        fine(two)
        two.disk.move("0.md", "零.md")
        fine(two)
        fine(one)
        assertEquals(text to null, server.all["零.md"] to server.all["0.md"])
        fine(two)
        same(server, one, two)
    }

    /** 不是文字的合不了，更要说得准：别处换成了新的，这边没再动过，就用新的，不多出一份副本。 */
    @Test
    fun 图推成了没听到别处换了新的不留副本() = test {
        val (server, one, two) = five()
        one.put("图.bin" to "第一版\u0000")
        fine(one)
        fine(two)
        one.put("图.bin" to "第二版\u0000")
        lose(server, one)
        fine(two)
        two.put("图.bin" to "第三版\u0000")
        fine(two)
        fine(one)
        assertEquals(6 to "第三版\u0000", server.all.size to server.all["图.bin"])
        same(server, one, two)
    }

    /** 删了，别处在同一个名字上另写了一篇：留着别处的。再开的时候又断在哪一步，结果都一样。 */
    @Test
    fun 推成了没听到再来时又断在半路() = test {
        for (step in 1..6) {
            val (server, one, two) = five()
            val text = lines(0, 6)
            one.put("0.md" to "$text\n今天喝了")
            one.disk.file("1.md").delete()
            lose(server, one)
            fine(two)
            two.put("0.md" to "$text\n今天喝了茶", "1.md" to "手机上另写的一篇")
            fine(two)
            try {
                one.sync(over = Kill(server, step))
            } catch (_: Closed) {
            }
            repeat(2) { fine(one) }
            assertEquals("$text\n今天喝了茶" to "手机上另写的一篇", server.all["0.md"] to server.all["1.md"], "第 $step 步")
            fine(two)
            same(server, one, two)
        }
    }

    /** 服务器没收，回音也丢了，可是那个提交还留在它的仓库里：光问“有没有”会以为推成了，后写的就被当成别人删的。 */
    @Test
    fun 没收下却留在对面的不算推成() = test {
        val (server, one, two) = five()
        val text = lines(0, 6)
        one.put("0.md" to "$text\n书房加的\n")
        val hook = server.forbid("不行")
        lose(server, one)
        val all = server.git("cat-file", "--batch-check", "--batch-all-objects").lines().count { " commit " in it }
        assertEquals(2 to 1, all to server.count())
        hook.delete()
        fine(two)
        two.put("0.md" to "手机写的\n$text")
        fine(two)
        fine(one)
        assertEquals("手机写的\n$text\n书房加的\n", server.all["0.md"])
        fine(two)
        same(server, one, two)
    }

    // 删了没推成，又放回来

    /** 对面还是说好的那一版：放回来接着写的，照它合，一句不能写成两句。 */
    @Test
    fun 删了没推成放回来接着写() = test {
        val (server, one, two) = five()
        one.disk.file("0.md").delete()
        lose(server, one, Fault.Lost)
        one.put("0.md" to edited(lines(0, 6)))
        fine(one)
        assertEquals(edited(lines(0, 6)), server.all["0.md"])
        fine(two)
        same(server, one, two)
    }

    /** 原样放回来的，以后别处真的删了，就跟着删，不能又传上去。 */
    @Test
    fun 删了没推成又放回来以后别处再删() = test {
        val (server, one, two) = five()
        one.disk.file("0.md").delete()
        lose(server, one, Fault.Lost)
        one.put("0.md" to lines(0, 6))
        fine(one)
        fine(two)
        two.disk.file("0.md").delete()
        // 同一秒里两台做出一模一样的提交，编号也一样，那就真的分不清是谁删的了。
        two.put("4.md" to "手机改的")
        fine(two)
        fine(one)
        assertEquals(null to null, server.all["0.md"] to one.disk.text("0.md"))
        same(server, one, two)
    }

    /** 放回来同步过一趟以后，删的那一下才晚到：人是放回来了的，不能再替他删一遍。 */
    @Test
    fun 放回来以后删的才晚到() = test {
        val (server, one, two) = five()
        one.disk.file("0.md").delete()
        val late = late(server)
        assertEquals(Trouble.Code.Offline, one.sync().stopped?.code)
        server.fail(null)
        one.put("0.md" to lines(0, 6))
        fine(one)
        assertEquals(200, server.send(late()).status)
        assertNull(server.all["0.md"])
        fine(one)
        assertEquals(lines(0, 6) to lines(0, 6), one.disk.text("0.md") to server.all["0.md"])
        assertEquals(emptyList(), one.folder.trashed())
        fine(two)
        same(server, one, two)
    }

    // 服务器出岔子

    /** 服务器自己一时写不进去（盘满了、内部出错），不是不让写：这一趟算没推成，好了自己接着推，不用人来点。 */
    @Test
    fun 服务器自己出岔子不能改成只收() = test {
        val (server, one, two) = five()
        one.put("0.md" to "改过了")
        val objects = server.repo.toPath().resolve("objects")
        val mode = Files.getPosixFilePermissions(objects)
        Files.setPosixFilePermissions(objects, PosixFilePermissions.fromString("r-x------"))
        try {
            val report = one.sync()
            assertNull(report.refused)
            assertEquals(Trouble.Code.BadServer, report.stopped?.code)
            assertContains(report.stopped!!.message, "unpacker error")
            assertEquals(2 to "改过了", server.pushes to one.disk.text("0.md"))
            one.books { assertNull(it.fact(Engine.REFUSED)) }
        } finally {
            Files.setPosixFilePermissions(objects, mode)
        }
        fine(one)
        fine(two)
        same(server, one, two)
        assertEquals("改过了", server.all["0.md"])
    }

    /** 服务器让歇一会儿、不许写：整个请求都没收，后面的不再传，说得出原因，也等久一点再来。 */
    @Test
    fun 整个不收的后面的先不传() = test {
        for ((status, code) in listOf(429 to Trouble.Code.Offline, 403 to Trouble.Code.NoPermission)) {
            val (server, one, _) = five()
            for (at in 0 until 5) one.disk.put(noise(9 shl 20, at), "图/$at.png")
            server.fail { if (it.isPush) Fault.Status(status) else null }
            val report = one.sync()
            assertEquals(code to 1, report.stopped?.code to server.pushes)
            assertNull(report.refused)
        }
    }
}

/** 编号是 SHA-256 的仓库，推没推成说不清的那几种再来一遍。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitRaceSha256Test : GitRaceTest() {
    override val format = "sha256"
}
