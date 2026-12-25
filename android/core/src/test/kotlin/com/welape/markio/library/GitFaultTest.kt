package com.welape.markio.library

import java.io.File
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 对着真的 git 出各种岔子。每一条都说清楚两边最后各剩什么。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal open class GitFaultTest : GitBench() {
    // 推的时候

    /** 推成了，回音丢了：看一眼分支头是我们的提交，当成推成了，不再推第二遍。 */
    @Test
    fun 推成了没等到回音() = test {
        val (server, one, two) = five()
        one.put("0.md" to "改过了", "新.md" to "新的")
        one.disk.file("1.md").delete()
        server.breakOnce("method" to "POST", "path" to "git-receive-pack", "lose" to true)
        fine(one)
        assertEquals(2 to 1, server.count() to server.pushes)
        one.books { assertFalse(it.isWaiting() || it.leaving().isNotEmpty()) }
        fine(two)
        same(server, one, two)
        assertEquals(5 to "改过了", server.all.size to two.disk.text("0.md"))
    }

    /** 回音只来了几个字节：同样说不清，同样看一眼就清楚。 */
    @Test
    fun 推成了回音断在半截() = test {
        for (bytes in listOf(1, 6, 20)) {
            val (server, one, two) = five()
            one.put("0.md" to "改过了")
            server.breakOnce("method" to "POST", "path" to "git-receive-pack", "cut" to bytes)
            fine(one)
            assertEquals(2, server.count())
            fine(two)
            same(server, one, two)
        }
    }

    /** 没等到回音，接着网也断了：两边都不动，记着打算写过什么。网好了认出来是自己写的，不留副本。 */
    @Test
    fun 没等到回音网也断了() = test {
        for (isWritten in listOf(true, false)) {
            val (server, one, two) = five()
            one.put("0.md" to "改过了\n\n" + one.disk.text("0.md"), "新.md" to "新的一篇\n")
            var isOut = false
            server.fail {
                if (isOut) Fault.Lost else if (!it.isPush) null else {
                    isOut = true
                    if (isWritten) Fault.ReplyLost else Fault.Lost
                }
            }
            assertEquals(Trouble.Code.Offline, one.sync().stopped?.code)
            assertEquals(if (isWritten) 2 else 1, server.count())
            // 这会儿人又接着写，另一台也在同一篇上写了。
            one.put("0.md" to one.disk.text("0.md") + "\n书房接着写的\n")
            server.fail(null)
            fine(two)
            two.put("0.md" to "手机写在最前面\n\n" + two.disk.text("0.md"))
            fine(two)
            fine(one)
            fine(two)
            fine(one)
            same(server, one, two)
            assertEquals(6, server.all.size)
            // 三处写的都在，原来的也在，没有哪一句写了两遍。
            for (said in listOf("手机写在最前面", "改过了", lines(0, 6), "书房接着写的")) assertEquals(2, server.all.getValue("0.md").split(said).size, said)
        }
    }

    /** 根本没送到：对面还是老样子，当成没写成，马上再推一次。只传过去一半的也一样。 */
    @Test
    fun 推的那一下没送到() = test {
        for (fault in listOf(Fault.Lost, Fault.Cut)) {
            val (server, one, two) = five()
            one.put("0.md" to "改过了")
            val first = once()
            server.fail { if (it.isPush && first()) fault else null }
            fine(one)
            assertEquals(2 to 2, server.count() to server.pushes)
            fine(two)
            same(server, one, two)
        }
    }

    /** 推的前一刻别人先推了：不强推，看过别人的再推，两个人写的都在。 */
    @Test
    fun 推的前一刻别人先推了() = test {
        for (isSame in listOf(true, false)) {
            val (server, one, _) = five()
            one.put("0.md" to one.disk.text("0.md") + "\n书房写的\n")
            val first = once()
            // 在打过招呼以后插进去，靠对面核对旧编号才挡得住。
            server.fail {
                if (it.isPush && first()) server.commit(if (isSame) "0.md" to "别人写的\n\n" + lines(0, 6) else "别的.md" to "别人的")
                null
            }
            fine(one)
            assertEquals(3 to 2, server.count() to server.pushes)
            same(server, one)
            assertEquals((if (isSame) "别人写的\n\n" else "") + lines(0, 6) + "\n书房写的\n", server.all["0.md"])
            assertEquals(if (isSame) 5 else 6, server.all.size)
        }
    }

    /** 受保护的分支：看两眼还是不行，就只收不发，把服务器的原话说出来。本地写的、删的都原样留着，别人的照样进来。 */
    @Test
    fun 不让写的分支改成只收() = test {
        for (hook in listOf("update", "pre-receive")) {
            val (server, one, two) = five()
            val file = server.forbid("GH006: Protected branch update failed.", hook)
            one.put("0.md" to one.disk.text("0.md") + "\n书房写的\n", "新.md" to "新的一篇")
            one.disk.file("1.md").delete()
            one.disk.move("2.md", "二.md")
            var report = one.sync()
            assertContains(report.refused!!, "hook declined")
            assertContains(report.refused!!, "GH006: Protected branch update failed.")
            assertNull(report.stopped)
            assertEquals(2 to 1, server.pushes to server.count())

            // 以后只收：别人推的进来，自己的不再去推，删的、改名的也没有被补回来。
            file.delete()
            server.commit("别人的.md" to "别人写的", "0.md" to "别人写在前面\n\n" + lines(0, 6))
            server.forgetRequests()
            report = one.sync()
            assertContains(report.refused!!, "hook declined")
            assertEquals(0, server.pushes)
            assertEquals(
                mapOf(
                    "0.md" to "别人写在前面\n\n" + lines(0, 6) + "\n书房写的\n", "二.md" to lines(20, 26), "3.md" to lines(30, 36), "4.md" to lines(40, 46), "新.md" to "新的一篇", "别人的.md" to "别人写的",
                ),
                one.disk.all(),
            )

            // 人点了再试，攒着的一次全推上去。
            one.books(Engine::forgive)
            fine(one)
            fine(two)
            same(server, one, two)
            assertEquals(3 to 6, server.count() to server.all.size)
        }
    }

    /** 正好撞上别人在写：对面说锁着，多等几次就好，不能当成不让写。 */
    @Test
    fun 分支正锁着等一等再推() = test {
        val (server, one, two) = five()
        val lock = File(server.repo, "refs/heads/main.lock").also { it.writeText("") }
        one.put("0.md" to "改过了")
        var turns = 0
        server.fail {
            if (it.isPush && ++turns == 3) lock.delete()
            null
        }
        fine(one)
        assertEquals(3 to 2, server.pushes to server.count())
        assertEquals(listOf(1_000L, 2_000L), one.rests.toList())
        fine(two)
        same(server, one, two)
    }

    /** 有权限看、没权限写：说出来，本地的都在，对面没动。 */
    @Test
    fun 令牌只能看不能写() = test {
        val (server, one, _) = five()
        val before = server.head()
        one.put("0.md" to "改过了")
        server.fail { if ("git-receive-pack" in "${it.url}") Fault.Status(403) else null }
        val report = one.sync()
        assertNull(report.refused)
        assertEquals(Trouble.Code.NoPermission, report.stopped?.code)
        assertEquals(before to "改过了", server.head() to one.disk.text("0.md"))
        server.fail(null)
        fine(one)
        assertEquals("改过了", server.all["0.md"])
    }

    // 看的时候

    /** 每一步、每一种不对的回应：两边一个字节都不动，好了以后照常同步完。0 是给一份登录页，状态还是 200。 */
    @Test
    fun 哪一步说不行两边都不动() = test {
        val steps = mapOf(
            "refs" to listOf(409, 412, 429, 500, 503, 404, 0), "fetch" to listOf(409, 412, 429, 500, 404, 0), "greet" to listOf(409, 412, 429, 500, 404, 0), "push" to listOf(409, 412, 429, 500, 503, 0),
        )
        for ((step, all) in steps) for (status in all) {
            val (server, one, two) = five()
            two.put("4.md" to "手机改的")
            fine(two)
            one.put("0.md" to "书房改的")
            one.disk.file("1.md").delete()
            val here = one.disk.all().toMutableMap()
            val there = server.head()
            server.forgetRequests()
            server.fail { ask ->
                val isIt = when (step) {
                    "refs" -> ask.isRefs
                    "fetch" -> ask.isFetch
                    "greet" -> ask.method == "GET"
                    else -> ask.isPush
                }
                if (!isIt) null else if (status == 0) Fault.Login else Fault.Status(status)
            }
            val report = one.trySync()
            val what = "$step $status"
            assertTrue(report == null || report.stopped != null || report.troubles.isNotEmpty(), what)
            assertEquals(there, server.head(), what)
            // 目录看清楚了的，对面改的那一篇可以先进来；自己的两处一样都不少。
            here["4.md"] = one.disk.text("4.md")!!
            assertEquals(here, one.disk.all(), what)
            assertNull(report?.refused, what)
            // 推不过去的说得出原因，也不会一趟里推个没完。
            if (step == "push" && status >= 500) assertEquals(Trouble.Code.BadServer to 2, report!!.stopped!!.code to server.pushes, what)
            server.fail(null)
            fine(one)
            fine(two)
            same(server, one, two)
            assertEquals(mapOf("0.md" to "书房改的", "2.md" to lines(20, 26), "3.md" to lines(30, 36), "4.md" to "手机改的"), server.all, what)
        }
    }

    /** 目录断在哪一个字节都不算列全：不删、不推，下次从上回的地方接着来。 */
    @Test
    fun 目录没列全的时候不删() = test {
        val (server, one, _) = five()
        server.commit("0.md" to null, "1.md" to null, "别的.md" to "别人的")
        val here = one.disk.all()
        for (bytes in listOf(1, 40, 90, 120)) for (skip in 0..1) {
            server.breakOnce("method" to "POST", "path" to "git-upload-pack", "cut" to bytes, "skip" to skip)
            assertNull(one.trySync())
            assertEquals(here, one.disk.all())
        }
        for (fault in listOf(Fault.HalfList, Fault.EmptyList)) {
            server.fail { if (server.isList(it)) fault else null }
            // 说自己什么都没有的，最多是问人，不会删。
            one.trySync()?.let { assertEquals(5, it.held.size) }
            assertEquals(here, one.disk.all())
        }
        server.fail(null)
        // 问过还没答的，真少了的那两篇也等人说了才删。
        assertEquals(listOf("0.md", "1.md"), one.sync(isApproving = true).held)
        one.sync()
        same(server, one)
        assertEquals(listOf("0.md", "1.md"), one.folder.trashed().map { it.path }.sorted())
    }

    /** 要文件内容的时候断了：没取到的下次再取，本地没有半截的文件。 */
    @Test
    fun 取内容的时候断了() = test {
        val (server, one, _) = five()
        server.commit((0 until 8).map { FakeGit.Item("新$it.md", lines(it, it + 40)) })
        server.breakOnce("method" to "POST", "path" to "git-upload-pack", "cut" to 700, "skip" to 2)
        one.trySync()
        for ((path, text) in one.disk.all()) assertEquals(server.all[path], text)
        fine(one)
        same(server, one)
    }

    /** 头一次取到一半，进程被系统收走了（不是断网，谁都来不及收尾）：落在磁盘上的都记着，接着改过的一句不会写成两句。 */
    @Test
    fun 头一次取到一半进程没了() = test {
        val (server, writer, _) = five()
        writer.disk.put(noise(300_000), "图.png")
        fine(writer)
        val one = rig(server, "新的")
        var books = emptyMap<String, ByteArray>()
        var landed = emptySet<String>()
        server.fail {
            // 文字先到，到要图的时候五篇都已经落下了。
            if (it.isFetch && !it.isTrees && one.disk.all().isNotEmpty() && books.isEmpty()) {
                books = one.snapshot()
                landed = one.disk.all().keys
            }
            null
        }
        fine(one)
        server.fail(null)
        assertEquals(5, landed.size)
        one.rewind(books)
        one.disk.file("图.png").delete()
        one.books { assertEquals(landed, it.bases().keys) }
        val mine = lines(0, 6).replace("第〔3〕段", "第〔3〕段，改过")
        one.put("0.md" to mine)
        fine(one)
        assertEquals(mine, server.all["0.md"])
        fine(writer)
        same(server, one, writer)
    }

    /** 对面清理过，上次那个提交已经没有了：从头要一遍目录，一样对得上。 */
    @Test
    fun 对面忘了上次那个提交() = test {
        val (server, one, two) = five()
        server.git("update-ref", "refs/heads/main", server.git("commit-tree", "main^{tree}", "-m", "历史压成一个"))
        server.git("reflog", "expire", "--expire=now", "--all")
        server.git("-c", "gc.auto=1", "gc", "--prune=now", "-q")
        one.put("0.md" to "改过了")
        fine(one)
        fine(two)
        same(server, one, two)
        assertEquals(2, server.count())
    }

    /** 账本里记着的目录缺了一棵：重新取一遍，不当成那一夹没有了，也不一直卡着。 */
    @Test
    fun 记着的目录缺了一棵就重新取() = test {
        for (isAll in listOf(true, false)) {
            val (server, one, two) = five()
            one.put("日记/一.md" to "一")
            fine(one)
            one.books { ledger -> ledger.setTrees(if (isAll) emptyMap() else ledger.trees().filterKeys { it == ledger.fact("git-root") }) }
            one.put("0.md" to "改过了")
            fine(one)
            fine(two)
            same(server, one, two)
            assertEquals(6 to "改过了", server.all.size to server.all["0.md"])
        }
    }

    // 对面被人动过

    /** 别人强推回了旧的：照对面的来，被退掉的那些字在“以前的版本”和回收站里，还没推的本地改动并进去。 */
    @Test
    fun 别人强推回了旧的() = test {
        val (server, one, two) = five()
        val old = server.head()!!
        one.put("0.md" to "推过又被人退掉的", "新.md" to "推过又被人退掉的新的一篇")
        fine(one)
        fine(two)
        server.git("update-ref", "refs/heads/main", old)
        one.put("1.md" to one.disk.text("1.md") + "\n还没推的\n")
        one.kept.clear()
        fine(one)
        assertEquals(listOf("推过又被人退掉的"), one.kept.toList())
        assertEquals(listOf("新.md"), one.folder.trashed().map { it.path })
        fine(two)
        same(server, one, two)
        assertEquals(lines(0, 6) to lines(10, 16) + "\n还没推的\n", server.all["0.md"] to server.all["1.md"])
        // 是接着旧的往下推，没有把别人退掉的又推回来。
        assertEquals(old, server.git("rev-parse", "main~1"))
    }

    private fun engine(device: Rig, server: FakeGit, ledger: Ledger) = Engine(device.folder, server.remote(), ledger, "书房")

    /** 对面被清空：一篇都不删，先问人。说不是的，从本地补回去。 */
    @Test
    fun 对面清空了先问人() = test {
        for (isGone in listOf(true, false)) {
            val (server, one, _) = five()
            val here = one.disk.all()
            server.commit(*here.keys.map { it to null }.toTypedArray())
            val held = one.sync().held
            assertEquals(5, held.size)
            assertEquals(here, one.disk.all())
            assertEquals(0, server.pushes)
            one.books { engine(one, server, it).run { if (isGone) approve(held) else putBack(held) } }
            one.sync()
            assertEquals(if (isGone) emptyMap() else here, server.all)
            same(server, one)
            assertEquals(if (isGone) 5 else 0, one.folder.trashed().size)
        }
    }

    /** 整个仓库删了重建，一个提交都没有：和清空一样先问，不会悄悄把本地的全推上去，也不会全删掉。 */
    @Test
    fun 仓库重建了一个提交都没有() = test {
        val (server, one, _) = five()
        val here = one.disk.all()
        server.git("update-ref", "-d", "refs/heads/main")
        val held = one.sync().held
        assertEquals(5, held.size)
        assertEquals(here, one.disk.all())
        assertNull(server.head())
        one.books { engine(one, server, it).putBack(held) }
        fine(one)
        assertEquals(1, server.count())
        same(server, one)
    }

    /** 只是这条分支没了，别的还在：说出来，两边都不动。 */
    @Test
    fun 这条分支没了() = test {
        val (server, one, _) = five()
        val here = one.disk.all()
        server.git("branch", "dev", "main")
        server.git("update-ref", "-d", "refs/heads/main")
        val trouble = throws<Trouble> { one.sync() }
        assertEquals(Trouble.Code.NotFound to "对面没有“main”这条分支", trouble.code to trouble.message)
        assertEquals(here, one.disk.all())
        assertEquals("", server.git("for-each-ref", "refs/heads/main"))
    }

    // 地址

    private suspend fun probe(answer: (HttpRequest) -> HttpReply): Pair<Trouble, List<HttpRequest>> {
        val seen = ArrayList<HttpRequest>()
        val line = Transport { seen += it; answer(it) }
        val remote = assertNotNull(Place.Origin.Git("https://git.example.com/chen/notes").remote(typed("秘密的令牌", line), line))
        return throws<Trouble> { remote.probe(true) } to seen
    }

    /** 搬到了别的主机、别的端口：公开的照样看得到，密码不带过去，看不到的说搬到了哪里。 */
    @Test
    fun 让转到别处的密码不给() = test {
        val tail = "/chen/notes.git/info/refs?service=git-upload-pack"
        for ((to, say) in listOf("https://other.example.com$tail" to "other.example.com", "https://git.example.com:8443$tail" to "https://git.example.com:8443", "http://git.example.com$tail" to "http://git.example.com", "/users/sign_in" to "权限")) {
            val (trouble, seen) = probe { if ("${it.url}" == "https://git.example.com$tail") HttpReply(302, mapOf("location" to to)) else HttpReply(401) }
            assertContains(trouble.message, say)
            assertFalse("秘密" in trouble.message)
            for (ask in seen) assertEquals(ask.url.host == "git.example.com" && ask.url.port == 443, ask.header("Authorization") != null, "${ask.url}")
        }
    }

    @Test
    fun 不是认得的仓库说清楚() = test {
        for ((body, say) in listOf(
            "001e# service=git-upload-pack\n000000355201a1216ae040f0437c574723a3feaf25b5201a HEAD\u0000ok\n0000" to "太旧", "<html>欢迎</html>" to "不是 Git 仓库", "" to "太旧",
            "000eversion 2\n0019object-format=sha512\n0000" to "sha512",
        )) assertContains(probe { HttpReply(200, body = body.toByteArray()) }.first.message, say)
    }

    /** 仓库改过名，还在同一台主机上：跟过去，以后直接用新的，令牌照给。 */
    @Test
    fun 同一台主机里搬了家跟过去() = test {
        val server = git()
        server.commit("一.md" to "一")
        var turned = 0
        val moved = Transport { ask ->
            if ("/old.git/" !in ask.url.encodedPath) return@Transport server.send(ask)
            turned += 1
            HttpReply(301, mapOf("location" to "${ask.url}".replace("/old.git/", "/notes.git/")))
        }
        val device = rig(server)
        val origin = Place.Origin.Git(server.address.replace("notes.git", "old.git"), "main")
        fine(device.sync(origin.remote(typed(FakeGit.TOKEN, moved), moved)))
        assertEquals("一", device.disk.text("一.md"))
        assertTrue(turned > 0)
        turned = 0
        fine(device.sync(origin.remote(typed(FakeGit.TOKEN, moved), moved)))
        assertEquals(0, turned)
    }
}

/** 编号是 SHA-256 的仓库，出各种岔子再来一遍。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitFaultSha256Test : GitFaultTest() {
    override val format = "sha256"
}
