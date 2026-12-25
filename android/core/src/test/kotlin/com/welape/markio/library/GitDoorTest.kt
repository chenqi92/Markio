package com.welape.markio.library

import java.util.Collections
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertIs
import kotlin.test.assertTrue
import okhttp3.HttpUrl.Companion.toHttpUrl
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 不认 `.git` 这个尾巴的服务器。 */
internal fun tailless(git: FakeGit) = Transport { ask ->
    if ("/notes.git/" in "${ask.url}") HttpReply(404) else git.send(ask.with("${ask.url}".replace("/notes/", "/notes.git/").toHttpUrl()))
}

/** 地址和门：换个写法还是那个仓库，令牌只从加密的门进去。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitDoorTest : GitBench() {
    /** 真正用的地址不带尾巴，仓库还是那个仓库：记录不能因为这个一遍遍作废。 */
    @Test
    fun 不认尾巴的服务器也一直是同一个仓库() = test {
        val server = git()
        val over = tailless(server)
        val remote = server.remote(over)
        val before = remote.identity
        remote.probe(isWriting = true)
        assertEquals(before, remote.identity)
        assertEquals(before, remote.settled!!.remote(typed(FakeGit.TOKEN, over), over)!!.identity)

        val device = rig(server)
        for (at in 0 until 5) device.put("$at.md" to lines(at * 10, at * 10 + 6))
        fine(device.sync(over = over))
        for (turn in 0 until 2) {
            // 对面加一句，这边改一句、删一篇。
            server.commit("0.md" to "别处加的 $turn\n\n${server.all["0.md"]}")
            device.put("0.md" to device.disk.text("0.md") + "\n书房加的 $turn\n")
            device.disk.file("${turn + 1}.md").delete()
            repeat(2) { fine(device.sync(over = over)) }
        }
        assertEquals(setOf("0.md", "3.md", "4.md"), server.all.keys)
        assertEquals("别处加的 1\n\n别处加的 0\n\n${lines(0, 6)}\n书房加的 0\n\n书房加的 1\n", server.all["0.md"])
        same(server, device)
    }

    /** 不加密的门让转到加密的，加密的那边才问密码。 */
    private inner class Upgrading(private val git: FakeGit) : Transport {
        val seen: MutableList<Pair<String, Boolean>> = Collections.synchronizedList(ArrayList())
        var broken: (HttpRequest) -> Int? = { null }

        override suspend fun send(request: HttpRequest): HttpReply {
            assertEquals("git.example.com", request.url.host)
            val hasKey = request.header("Authorization") != null
            seen += request.url.scheme to hasKey
            if (!request.url.isHttps) return HttpReply(301, mapOf("location" to "${request.url}".replace("http://", "https://")))
            broken(request)?.let { return HttpReply(it) }
            if (!hasKey) return HttpReply(401, mapOf("www-authenticate" to "Basic realm=\"git\""))
            return git.send(request.with("${request.url}".replace("https://git.example.com", git.address.removeSuffix("/notes.git")).toHttpUrl()))
        }
    }

    /** 转到加密的以后再也不退回去：令牌一次都不能明着送。 */
    @Test
    fun 转到加密的以后令牌不再走不加密的() = test {
        val server = git { it.copy(address = "http://git.example.com/notes.git") }
        server.commit("一.md" to "春茶")
        val over = Upgrading(server)
        val device = rig(server)
        fine(device.sync(over = over))
        // 再打开的时候服务器坏了一下，要重新打招呼。
        val first = once()
        over.broken = { if (it.isRefs && first()) 502 else null }
        device.put("二.md" to "黄酒")
        fine(device.sync(over = over))
        assertFalse(first())
        assertFalse("http" to true in over.seen)
        assertEquals("黄酒", server.all["二.md"])

        // 还没连上的，名单里直接记加密的那个地址。
        val remote = server.remote(over)
        repeat(3) { remote.probe(isWriting = true) }
        assertEquals("https://git.example.com/notes.git", assertIs<Place.Origin.Git>(remote.settled).address)
        assertFalse("http" to true in over.seen)
    }

    /** 公开的仓库搬到了别的主机：照样看得到，以后直接去那边，密码一次都不带。 */
    @Test
    fun 公开的仓库搬到别处照样看得到() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        val (old, there) = "https://git.example.com/chen/notes.git" to "https://other.example.com/notes.git"
        val seen = Collections.synchronizedList(ArrayList<Pair<String, Boolean>>())
        val over = Transport { ask ->
            seen += ask.url.host to (ask.header("Authorization") != null)
            if ("${ask.url}".startsWith(old)) return@Transport HttpReply(302, mapOf("location" to "${ask.url}".replace(old, there)))
            // 假的那边都要密码，这里替它放行，装成公开的。
            server.send(ask.with("${ask.url}".replace(there, server.address).toHttpUrl(), ask.headers + ("Authorization" to FakeDAV.basic("chen", FakeGit.TOKEN))))
        }
        val device = rig(server)
        val origin = Place.Origin.Git(old, "main")
        repeat(2) { turn ->
            seen.clear()
            fine(device.sync(origin.remote(typed("秘密的令牌", over), over)))
            assertEquals("春茶", device.disk.text("一.md"))
            assertFalse("other.example.com" to true in seen)
            // 头一次才去问搬到了哪里。
            assertEquals(turn == 0, seen.any { it.first == "git.example.com" })
        }
    }

    /** 不加密的服务器自己要了密码才给，给之前先说得清是它要的。 */
    @Test
    fun 不加密的自己要过才给() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        val seen = ArrayList<Boolean>()
        val over = Meddler(server, { seen += it.header("Authorization") != null })
        val device = rig(server)
        fine(device.sync(over = over))
        assertEquals(listOf(false) + List(seen.size - 1) { true }, seen)
        // 记下来了，下次不用先碰一次壁。
        seen.clear()
        fine(device.sync(over = over))
        assertEquals(listOf(true), seen)
        assertTrue(device.disk.all().isNotEmpty())
    }
}
