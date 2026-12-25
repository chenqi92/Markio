package com.welape.markio.library

import com.welape.markio.library.git.GitEntry
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Services
import java.io.File
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import okhttp3.HttpUrl.Companion.toHttpUrl
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 从资料库这一层看 Git 要用的。 */
internal abstract class GitPlaceBench : GitBench() {
    protected val hidden = "xuqilingpaibunengloudao"

    /** 假服务上的那个仓库，装成是 GitLab 上的：登录换来的令牌只给它自己家。 */
    protected val lab = "https://gitlab.com/chen/notes.git"

    /** 自己不会动的，动了就是被叫的。 */
    protected val still = Pace(look = EVER, sync = EVER, settle = EVER, pause = EVER, gap = 0)

    /** 仓库在假服务上，换令牌的地方在测试里。别的主机一概不认，只记下有没有人把密码送过去。 */
    protected inner class Town(private val git: FakeGit, private val before: suspend () -> Unit = {}, private val clerk: (String) -> HttpReply = { error("没想到会来换令牌") }) : Transport {
        private val count = AtomicInteger()
        val renewed: Int get() = count.get()

        /** 找到别处去的：去了哪里，带没带密码。 */
        val strays = ConcurrentLinkedQueue<Pair<String, Boolean>>()
        private var isShut = false

        /** 和真的网络一样：资料库一关，正在路上的就断了。 */
        val closing: Transport get() = object : Transport by this, AutoCloseable {
            override fun close() {
                isShut = true
            }
        }

        override suspend fun send(request: HttpRequest): HttpReply {
            val url = "${request.url}"
            if (request.url.host == "127.0.0.1") return git.send(request)
            if (url.startsWith(lab)) return git.send(request.with(url.replace(lab, git.address).toHttpUrl()))
            if (url != Services.find("gitlab")!!.token) {
                strays += url to (request.header("Authorization") != null)
                return HttpReply(401, mapOf("www-authenticate" to "Basic realm=\"git\""))
            }
            count.incrementAndGet()
            before()
            val reply = clerk(request.words)
            if (isShut) throw FakeServer.broken()
            return reply
        }
    }

    protected fun token(access: String, refresh: String) = HttpReply(200, body = """{"access_token":"$access","refresh_token":"$refresh","expires_in":7200}""".toByteArray())

    protected fun grant(access: String, left: Long = 7_200, refresh: String = hidden) = Grant(Grant.Shape("gitlab", "我的", access, refresh, System.currentTimeMillis() / 1_000 + left)).secret

    protected class Kit(val home: Scratch, val library: FileLibrary, val place: PlaceID, val server: FakeGit, val secrets: Secrets) {
        suspend fun refresh() = library.refresh(place)
        suspend fun status() = library.status(place)
        suspend fun card(path: String) = assertNotNull(library.docs().firstOrNull { it.path == path }, "没有 $path")
        suspend fun edit(path: String, text: String) = card(path).id.let { assertIs<SaveResult.Written>(library.save(it, text, library.open(it).version)) }
        val pushes: Int get() = server.requests.count { it.isPush }

        /** 这一处的文件夹里的一个，绕过应用直接动它的时候用。 */
        fun file(path: String) = File(home.root, "Files/$place/$path")
        fun with(library: FileLibrary) = Kit(home, library, place, server, secrets)
    }

    protected suspend fun connect(server: FakeGit, over: Transport = server, pace: Pace = still, secret: String = FakeGit.TOKEN, address: String = server.address): Kit {
        val (home, secrets) = scratch() to Secrets()
        val library = library(home.root, secrets = secrets, transport = over, pace = pace)
        val place = library.addRemote("笔记", Place.Origin.Git(address), secret).id
        library.refresh(place)
        return Kit(home, library, place, server, secrets)
    }

    /** 关掉应用再打开。 */
    protected suspend fun reopen(kit: Kit, over: Transport = kit.server, pace: Pace = still): Kit {
        kit.library.close()
        return kit.with(library(kit.home.root, secrets = kit.secrets, transport = over, pace = pace))
    }

    /** 哪个文件里都找不到。 */
    protected fun nowhere(home: Scratch) {
        val files = home.root.walk().filter { it.isFile }.toList()
        assertTrue(files.isNotEmpty())
        for (file in files) assertFalse(hidden in String(file.readBytes(), Charsets.ISO_8859_1), file.path)
    }

    protected companion object {
        const val EVER = 3_600_000L
    }
}

/** 从资料库这一层看 Git：看看仓库、连上、不让写。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitPlaceTest : GitPlaceBench() {
    @Test
    fun 看看仓库连上写了传回去再打开还在() = test {
        for (format in formats) {
            val server = git(format)
            server.commit("日记/一.md" to "春茶", "读书/深/二.md" to "二", ".github/a.yml" to "a")
            server.commit("茶/一.md" to "茶", branch = "feature/茶")
            val library = library(scratch().root, transport = server)
            val seen = library.survey(Place.Origin.Git(server.address), FakeGit.TOKEN)
            assertEquals(listOf("feature/茶", "main"), seen.branches)
            assertEquals(setOf("日记", "读书", "读书/深"), seen.folders?.toSet())
            assertEquals(server.address to "main", seen.origin.address to seen.origin.branch)
            assertTrue(seen.origin.author.isNotEmpty())
            // 分支名字里有斜杠，后面还跟着文件夹。
            val other = library.survey(Place.Origin.Git(server.address, "feature", "茶/茶"), FakeGit.TOKEN)
            assertEquals("feature/茶" to "茶", other.origin.branch to other.origin.path)
            assertEquals("账号或令牌不对", reason { library.survey(Place.Origin.Git(server.address), "错的") }.message)
            assertEquals("对面没有“没有的”这条分支", reason { library.survey(Place.Origin.Git(server.address, "没有的"), FakeGit.TOKEN) }.message)
            assertEquals(emptyList(), library.places())

            var kit = connect(server)
            val place = kit.library.places().single()
            // 分支、名字、邮箱都定下来写进名单，以后对面换了默认的分支也不跟着跑。
            val origin = assertIs<Place.Origin.Git>(place.origin)
            assertEquals(listOf("main", ""), listOf(origin.branch, origin.path))
            assertTrue(origin.author.isNotEmpty() && origin.mail.endsWith("@127.0.0.1"))
            kit.edit("日记/一.md", "春茶一两")
            kit.library.create(kit.place, "日记", "二", "黄酒")
            assertEquals(2, kit.library.unsent(kit.place))
            kit.refresh()
            assertEquals(0, kit.library.unsent(kit.place))
            assertEquals("春茶一两" to "黄酒", server.all["日记/一.md"] to server.all["日记/二.md"])
            assertTrue(kit.status().let { it.trouble == null && it.refused == null && it.lastSynced != null && !it.isSyncing })
            assertEquals(Trouble.Code.Exists, reason { kit.library.addRemote("又一个", Place.Origin.Git(server.address + "/"), FakeGit.TOKEN) }.code)

            kit = reopen(kit)
            assertEquals(origin, kit.library.places().single().origin)
            server.forgetRequests()
            kit.refresh()
            assertEquals(1, server.requests.size)
        }
    }

    @Test
    fun 空仓库也连得上第一次推就有了分支() = test {
        val server = git()
        val kit = connect(server)
        assertNull(server.head())
        kit.library.create(kit.place, "", "一", "春茶")
        kit.refresh()
        assertEquals(1 to "春茶", server.count() to server.all["一.md"])
    }

    /** 真正用的地址不带 `.git`：关掉再打开还接着原来的记录，也不能再加一遍。 */
    @Test
    fun 不认尾巴的服务器关掉再开删的不会回来() = test {
        val server = git()
        server.commit((0 until 6).map { FakeGit.Item("$it.md", lines(it * 10, it * 10 + 4)) })
        val over = tailless(server)
        var kit = connect(server, over)
        assertEquals(Trouble.Code.Exists, reason { kit.library.addRemote("又一个", Place.Origin.Git(server.address), FakeGit.TOKEN) }.code)
        for (turn in 0 until 2) {
            kit.library.stop()
            kit.file("${turn + 1}.md").delete()
            kit.file("0.md").appendText("\n关着的时候写的 $turn\n")
            kit = reopen(kit, over)
            repeat(2) { kit.refresh() }
        }
        assertEquals(setOf("0.md", "3.md", "4.md", "5.md"), server.all.keys)
        assertEquals(lines(0, 4) + "\n关着的时候写的 0\n\n关着的时候写的 1\n", server.all["0.md"])
        assertEquals(4, kit.library.docs().size)
    }

    /** 对面有、这里不碰的，说得出是哪几个，不算出错。 */
    @Test
    fun 不碰的在状态里说得出来() = test {
        val server = git()
        server.commit(listOf(FakeGit.Item("一.md", "春茶"), FakeGit.Item("别名.md", "一.md", GitEntry.LINK), FakeGit.Item("子仓库", "1".repeat(40), GitEntry.MODULE)))
        val status = connect(server).status()
        assertNull(status.trouble)
        assertEquals(setOf("别名.md", "子仓库"), status.untouched.map { it.path }.toSet())
        assertContains(status.untouched.single { it.path == "别名.md" }.why, "链接")
    }

    /** 不会只给目录的服务器，看一眼就要把整个仓库拉下来：不列文件夹，照样连得上。 */
    @Test
    fun 不会只给目录的服务器不为了看一眼全取下来() = test {
        val server = git()
        server.commit("日记/一.md" to "春茶")
        server.git("config", "uploadpack.allowFilter", "false")
        val library = library(scratch().root, transport = server)
        val seen = library.survey(Place.Origin.Git(server.address), FakeGit.TOKEN)
        assertNull(seen.folders)
        assertEquals(listOf("main"), seen.branches)
        assertTrue(server.requests.none { it.isTrees })
        val place = library.addRemote("笔记", seen.origin.copy(path = "日记"), FakeGit.TOKEN).id
        library.refresh(place)
        assertEquals(listOf("一.md"), library.docs().map { it.path })
    }

    /** 看仓库的时候别的照常用。 */
    @Test
    fun 看仓库不耽误别的() = test {
        val server = git()
        server.commit("日记/一.md" to "春茶")
        val library = library(scratch().root, transport = Meddler(server, { if (it.isTrees) Thread.sleep(1_500) }))
        val looking = async { library.survey(Place.Origin.Git(server.address), FakeGit.TOKEN) }
        delay(400)
        val began = System.nanoTime()
        library.docs()
        assertTrue(System.nanoTime() - began < 500_000_000)
        assertFalse(looking.isCompleted)
        assertEquals(listOf("日记"), looking.await().folders)
    }

    /** 写在地址里的密码不进名单。 */
    @Test
    fun 地址里的密码不留() = test {
        val server = git()
        val home = scratch()
        val library = library(home.root, transport = server)
        library.addRemote("笔记", Place.Origin.Git(server.address.replace("://", "://chen:$hidden@")), FakeGit.TOKEN)
        val origin = assertIs<Place.Origin.Git>(library.places().single().origin)
        assertEquals("chen" to server.address, origin.user to origin.address)
        library.close()
        nowhere(home)
    }

    /** 换到另一个空仓库：当成头一次连，全推过去，一篇都不删。换回来也一样。 */
    @Test
    fun 换到空仓库不删本地的() = test {
        val (server, other) = git() to git("sha256")
        server.commit((0 until 20).map { FakeGit.Item("$it.md", "第 $it 篇") })
        val kit = connect(server, over = Transport { if ("${it.url}".startsWith(other.address)) other.send(it) else server.send(it) })
        kit.library.reconnect(kit.place, Place.Origin.Git(other.address), "")
        kit.refresh()
        assertEquals(emptyList(), kit.status().held)
        assertEquals(20, kit.library.docs().size)
        assertEquals(server.all, other.all)
        kit.edit("3.md", "在新的仓库里改过")
        kit.refresh()
        assertEquals("在新的仓库里改过", other.all["3.md"])
        kit.library.reconnect(kit.place, Place.Origin.Git(server.address), "")
        kit.refresh()
        assertEquals(20, kit.library.docs().count { '（' !in it.path })
        val all = server.all.values.joinToString("\n")
        assertContains(all, "在新的仓库里改过")
        assertContains(all, "第 3 篇")
        // 对面没有的分支、连不上的地址，还是老样子。
        reason { kit.library.reconnect(kit.place, Place.Origin.Git(other.address, "没有的"), "") }
        val origin = assertIs<Place.Origin.Git>(kit.library.places().single().origin)
        assertEquals("main" to server.address, origin.branch to origin.address)
    }

    // 不让写

    @Test
    fun 不让写的说出原话只收点了再试接着推() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        var kit = connect(server)
        val hook = server.forbid("这条分支受保护")
        kit.library.create(kit.place, "", "二", "黄酒")
        kit.refresh()
        val status = kit.status()
        assertEquals(Trouble.Code.NoPermission, status.kind)
        assertTrue(status.trouble!!.startsWith("服务器不让写，改成只收了："))
        assertContains(status.refused!!, "这条分支受保护")
        assertEquals(1, kit.library.unsent(kit.place))

        // 以后照收，不再去推；重新打开应用也一样。
        kit = reopen(kit)
        server.commit("三.md" to "别人写的")
        server.forgetRequests()
        kit.refresh()
        assertEquals(3, kit.library.docs().size)
        assertEquals(0, kit.pushes)
        assertContains(kit.status().refused!!, "这条分支受保护")

        // 还是不让，再说一遍；让了就推上去。
        kit.library.retry(kit.place)
        assertNotNull(kit.status().refused)
        hook.delete()
        kit.library.retry(kit.place)
        assertEquals(null to null, kit.status().let { it.refused to it.trouble })
        assertEquals("黄酒", server.all["二.md"])
    }

    @Test
    fun 人设成只看的只取不传() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        val kit = connect(server)
        kit.library.setReadOnly(kit.place, true)
        server.commit("一.md" to "秋茶")
        server.forgetRequests()
        kit.refresh()
        assertEquals("秋茶", kit.library.open(kit.card("一.md").id).text)
        assertTrue(server.requests.none { "receive-pack" in "${it.url}" })
    }

    /** 应用里把一整夹挪进不要的文件夹：里面的链接跟着改了，内容和原来不一样，也还是那几篇，一篇都不能从仓库里没了。 */
    @Test
    fun 应用里挪一夹到不要的地方仓库里还在() = test {
        for (isStarted in listOf(true, false)) {
            val server = git()
            server.commit(
                listOf(FakeGit.Item(".gitignore", "草稿/\n"), FakeGit.Item("首页.md", "[零](日记/0.md)\n")) +
                    (0 until 6).map { FakeGit.Item("日记/$it.md", "${lines(it * 10, it * 10 + 4)}\n[回首页](../首页.md) [下一篇](${(it + 1) % 6}.md)\n") },
            )
            val kit = connect(server)
            kit.library.create(kit.place, "草稿", "一直在的", "从来不推")
            kit.refresh()
            if (isStarted) kit.library.start()
            kit.library.moveFolder("日记", "草稿/深/日记", kit.place)
            kit.refresh()
            assertEquals(null to emptyList(), kit.status().let { it.trouble to it.held })
            assertEquals((0 until 6).map { "草稿/深/日记/$it.md" }.toSet() + ".gitignore" + "首页.md", server.tree().keys)
            assertContains(server.all.getValue("草稿/深/日记/0.md"), "[回首页](../../../首页.md)")
            assertContains(server.all.getValue("首页.md"), "草稿/深/日记/0.md")
            assertEquals(2, server.count())
            // 再挪一次、改一个字，照常。
            kit.library.moveFolder("草稿/深/日记", "草稿/日记", kit.place)
            kit.edit("草稿/日记/3.md", "改过了")
            kit.refresh()
            assertEquals("改过了", server.all["草稿/日记/3.md"])
            assertEquals(7, server.all.size)
            // 应用里真的删，就是删。
            kit.library.trashFolder("草稿/日记", kit.place)
            kit.refresh()
            assertEquals(setOf("首页.md"), server.all.keys)
        }
    }

    /** 没同步之前挪了好几次，从最早的那里算起；挪回来的就是没挪过。 */
    @Test
    fun 接连挪几次认得出原来那一篇() = test {
        val server = git()
        server.commit(".gitignore" to "草稿/\n", "首页.md" to "首页\n", "一.md" to "[首页](首页.md)\n", "二.md" to "[首页](首页.md)\n\n二\n")
        val kit = connect(server)
        for ((from, to) in listOf("一.md" to "读书/一.md", "读书/一.md" to "草稿/深/一.md", "二.md" to "草稿/二.md", "草稿/二.md" to "二.md")) kit.library.move(kit.card(from).id, to)
        kit.refresh()
        assertNull(kit.status().trouble)
        assertEquals(setOf(".gitignore", "二.md", "草稿/深/一.md", "首页.md"), server.tree().keys)
        assertContains(server.all.getValue("草稿/深/一.md"), "../../首页.md")
    }
}
