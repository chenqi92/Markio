package com.welape.markio.library

import com.welape.markio.library.drives.OneDrive
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.Services
import com.welape.markio.library.signin.SignIn
import java.time.Instant
import java.util.Collections
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 单位的盘：上传、下载要另外带那台 SharePoint 的令牌。 */
class OfficeKeyTest : Bench() {
    private val at = 1_800_000_000L
    private val host = "chen-my.sharepoint.com"
    private val other = "zhou-my.sharepoint.com"

    private class Clerk(var before: (suspend (Int) -> Unit)? = null) : Transport {
        private val gate = Any()
        private var good = "R1"
        val asked = ArrayList<String>()
        var refuse: (String) -> HttpReply? = { null }

        override suspend fun send(request: HttpRequest): HttpReply {
            val form = String(request.bytes, Charsets.UTF_8).split('&').filter { '=' in it }.associate {
                decodedPlace(it.substringBefore('='))!! to decodedPlace(it.substringAfter('='))!!
            }
            var refusedReply: HttpReply? = null
            val turn = synchronized(gate) {
                assertEquals(good, form["refresh_token"])
                val scope = form["scope"].orEmpty()
                asked.add(scope)
                val count = asked.size
                refuse(scope)?.let {
                    refusedReply = it
                    return@synchronized count
                }
                good = "R${count + 1}"
                count
            }
            refusedReply?.let { return it }
            before?.invoke(turn)
            val prefix = if ("sharepoint" in form["scope"].orEmpty()) "S" else "T"
            val body = "{\"access_token\":\"$prefix${turn + 1}\",\"refresh_token\":\"R${turn + 1}\",\"expires_in\":3600}"
            return HttpReply(200, mapOf("content-type" to "application/json"), body.toByteArray())
        }
    }

    private class SlowStore : SecretStore {
        val saved: MutableList<String> = Collections.synchronizedList(ArrayList())
        override fun secret(name: String): String? = saved.lastOrNull()
        override fun set(secret: String?, name: String) {
            Thread.sleep(15)
            if (secret != null) saved.add(secret)
        }
    }

    private fun make(clerk: Clerk, left: Long = 3_600L, store: SlowStore? = null): Key {
        val secret = Grant(Grant.Shape("onedrive", "APP", "T1", refresh = "R1", until = at + left)).secret
        val key = Key(secret, SignIn(clerk, now = { at }), CoroutineScope(Dispatchers.Default))
        if (store != null) key.store("place") { store.set(it, "place") }
        return key
    }

    @Test
    fun 几个一起要只换一次先存好() = test {
        val gate = CompletableDeferred<Unit>()
        val store = SlowStore()
        val clerk = Clerk { gate.await() }
        val key = make(clerk, store = store)
        val tasks = (0 until 12).map { async(Dispatchers.Default) { key.forHost(host, null) to store.saved.size } }
        delay(30)
        gate.complete(Unit)
        for (task in tasks) {
            val (token, count) = task.await()
            assertEquals("S2" to 1, token to count)
        }
        assertEquals(listOf("https://$host/.default offline_access"), clerk.asked)
        val kept = assertNotNull(Grant.of(store.saved.first())).inside
        assertEquals("T1", kept.access)
        assertEquals("R2", kept.refresh)
        assertEquals(Grant.Site(host, "S2", at + 3_600), kept.site)
        assertEquals("S2", key.forHost(host, "S1"))
        assertEquals(host, key.host)
        assertEquals(1, clerk.asked.size)
        assertEquals("T1", key.ready())
    }

    @Test
    fun 两张一起换一个接一个() = test {
        for (seed in 1..4) {
            val rng = Random(seed)
            val clerk = Clerk { delay(rng.nextLong(1, 10)) }
            val key = make(clerk, left = 100, store = SlowStore())
            val tasks = (0 until 16).map { idx ->
                async(Dispatchers.Default) {
                    delay((idx % 5).toLong())
                    if (idx % 2 == 0) key.ready() else key.forHost(host, null).orEmpty()
                }
            }
            for ((idx, task) in tasks.withIndex()) {
                assertTrue(task.await().startsWith(if (idx % 2 == 0) "T" else "S"))
            }
            assertEquals(2, clerk.asked.size)
            val inside = assertNotNull(Grant.of(key.secret)).inside
            assertEquals("R3", inside.refresh)
            assertEquals(host, inside.site?.host)
        }
    }

    @Test
    fun 那一台的换不来不连累接口的() = test {
        val clerk = Clerk()
        clerk.refuse = { scope ->
            if ("sharepoint" in scope) HttpReply(400, body = "{\"error\":\"invalid_grant\",\"suberror\":\"consent_required\"}".toByteArray()) else null
        }
        val key = make(clerk, left = 100)
        val bad = reason { key.forHost(host, null) }
        assertEquals("T3", key.ready())
        assertEquals(Trouble.Code.BadCredentials to "这个单位账号要先允许 Markio 写 SharePoint", bad.code to bad.message)
        assertNull(key.host)
        clerk.refuse = { null }
        assertEquals("S4", key.forHost(host, null))
        assertEquals("S5", key.forHost(other, null))
        assertEquals(other, key.host)
    }

    @Test
    fun 印出来看不见且状态倒计时准确() {
        val shape = Grant.Shape("onedrive", "APP", "T1", refresh = "R1", site = Grant.Site(host, "S1"))
        val grant = Grant(shape)
        val key = Key(grant.secret, SignIn(Clerk()), CoroutineScope(Dispatchers.Default))
        assertFalse(DriveCases.containsSecretToken("$grant ${grant.inside} ${shape.site} $key"))
        assertNull(Grant.of("{\"service\":\"onedrive\",\"app\":\"APP\",\"access\":\"T1\"}")?.inside?.site)
        assertEquals(shape, Grant.of(grant.secret)?.inside)
        assertEquals(Services.china, Services.find("onedrive-cn"))
        assertTrue("chinacloudapi.cn" in Services.china.scope)

        val base = Instant.ofEpochSecond(1_800_000_000)
        val status = PlaceStatus(
            trouble = "OneDrive 让歇一会儿，过 9 秒再试",
            kind = Trouble.Code.Busy,
            until = base.plusMillis(6_200),
        )
        assertEquals(7, status.seconds(base))
        assertEquals("过 7 秒再试", status.why(base))
        assertEquals(0, status.seconds(base.plusSeconds(7)))
        assertEquals("正要再试", status.why(base.plusSeconds(7)))
        assertFalse(status.needsYou(base))
        assertTrue(status.copy(lastSynced = base.minusSeconds(90_000)).needsYou(base))
    }
}

@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
class OfficeCloudTest : Bench() {
    private fun office(more: String = "&content=host") =
        cloud(isOne = true, isWork = true, more = "host=${FakeCloud.HOST}$more")

    @Test
    fun 上传下载都要令牌照样同步() = test {
        for (more in listOf("&content=host", "&content=graph", "&content=direct", "")) {
            val server = office(more)
            val one = Rig(this@OfficeCloudTest, server)
            val two = Rig(this@OfficeCloudTest, server, name = "手机")
            one.put((0 until 5).associate { "$it.md" to words(it * 10 until it * 10 + 6) })
            val slice = 320 * 1024
            val sound = noise(2 * slice + 1_000)
            one.disk.put(sound, "录音.m4a")
            val r1 = server.remote(server) as OneDrive
            r1.piece = slice
            one.fine(r1)
            two.fine()
            sameCloud(server, one, two)
            assertContentEquals(sound, server.files["录音.m4a"])
            assertContentEquals(sound, two.disk.file("录音.m4a").readBytes())
            two.put("0.md" to "改过了\n")
            two.fine()
            one.fine()
            sameCloud(server, one, two)
            assertEquals("改过了\n", one.disk.text("0.md"))
            assertEquals(6, server.all.size)
        }
    }

    @Test
    fun 换一次以后直接带() = test {
        val server = office("&content=host&rotate=1")
        val one = Rig(this@OfficeCloudTest, server)
        for (at in 0 until 4) server.put("第 $at 篇\n", "$at.md")
        val store = Secrets()
        store.set(server.secret, "place")
        val scope = CoroutineScope(Dispatchers.Default)
        val key = Key(server.secret, SignIn(server), scope)
        key.store("place") { store.set(it, "place") }
        val remote = server.origin.remote(key, server)!!
        Ledger(scratch().file("同步.sqlite")).use { ledger ->
            val engine = Engine(one.folder, remote, ledger, "书房", now = { one.clock.now })
            fine(engine.run())
            fun swaps() = server.requests.count { it.url.encodedPath.endsWith("/token") }
            fun homes() = server.requests.count { it.url.encodedQuery == "\$select=webUrl" }
            assertEquals(1 to 1, swaps() to homes())

            server.forgetRequests()
            for (at in 0 until 4) one.disk.put("改过 $at\n", "$at.md")
            fine(engine.run())
            assertEquals(0 to 0, swaps() to homes())
            for (req in server.requests.filter { it.url.host == FakeCloud.HOST }) {
                assertTrue(req.header("authorization").orEmpty().startsWith("Bearer S"))
            }

            server.forgetRequests()
            one.disk.put("又改了\n", "0.md")
            val saved = assertNotNull(store.secret("place"))
            val againRemote = server.origin.remote(Key(saved, SignIn(server), scope), server)!!
            val again = Engine(one.folder, againRemote, ledger, "书房", now = { one.clock.now })
            fine(again.run())
            assertEquals(0, swaps())
            sameCloud(server, one)
        }
    }

    @Test
    fun 没同意的说清楚两边都不动() = test {
        val server = office("")
        val one = Rig(this@OfficeCloudTest, server)
        server.put(words(0 until 6), "0.md")
        one.fine()
        one.put("0.md" to "改过了\n")
        val barred = Meddler(server) { ask, reply ->
            if (!ask.url.encodedPath.endsWith("/token")) reply
            else HttpReply(400, body = "{\"error\":\"invalid_grant\",\"suberror\":\"consent_required\",\"error_description\":\"AADSTS65001 R1\"}".toByteArray())
        }
        repeat(2) {
            server.forgetRequests()
            val report = one.sync(over = barred)
            assertEquals(Trouble.Code.BadCredentials to "这个单位账号要先允许 Markio 写 SharePoint", report.stopped?.code to report.stopped?.message)
            for (why in report.troubles.values) assertFalse(DriveCases.containsSecretToken(why))
            assertEquals("改过了\n", one.disk.text("0.md"))
            assertEquals(words(0 until 6), server.all["0.md"])
            assertEquals(1, server.requests.count { it.url.encodedPath.endsWith("/token") })
        }
        one.fine()
        sameCloud(server, one)
        assertEquals("改过了\n", server.all["0.md"])
    }

    @Test
    fun 换来的也不认只换一次() = test {
        val server = office("")
        val one = Rig(this@OfficeCloudTest, server)
        for (at in 0 until 5) server.put("第 $at 篇\n", "$at.md")
        one.fine()
        for (at in 0 until 5) one.disk.put("改过 $at\n", "$at.md")
        server.forgetRequests()
        server.fail { ask -> if (ask.header("authorization").orEmpty().startsWith("Bearer S")) Fault.Status(401) else null }
        val report = one.sync()
        assertEquals(Trouble.Code.BadCredentials to "这个单位账号要先允许 Markio 写 SharePoint", report.stopped?.code to report.stopped?.message)
        assertEquals(1, server.requests.count { it.url.encodedPath.endsWith("/token") })
        server.fail(null)
        one.fine()
        sameCloud(server, one)
        assertEquals("改过 4\n", server.all["4.md"])
    }

    @Test
    fun 没同意的连的时候就说与续期作废叫重登() = test {
        val refusedServer = office("&refuse=1")
        val t1 = reason { refusedServer.remote(refusedServer).probe(isWriting = true) }
        assertEquals(Trouble.Code.BadCredentials to "这个单位账号要先允许 Markio 写 SharePoint", t1.code to t1.message)
        assertTrue(refusedServer.leftovers.isEmpty() && refusedServer.wrong.isEmpty())

        val rotated = office("&rotate=1")
        val badSecret = Grant(Grant.Shape("onedrive", "APP", "T1", refresh = "R9")).secret
        val badKey = Key(badSecret, SignIn(rotated), CoroutineScope(Dispatchers.Default))
        val t2 = reason { rotated.origin.remote(badKey, rotated)!!.probe(isWriting = true) }
        assertEquals(Trouble.Code.BadCredentials to "要重新登录（invalid_grant）", t2.code to t2.message)
    }
}
