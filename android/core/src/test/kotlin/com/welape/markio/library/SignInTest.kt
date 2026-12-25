package com.welape.markio.library

import com.welape.markio.library.signin.DeviceCode
import com.welape.markio.library.signin.Entrance
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.Service
import com.welape.markio.library.signin.Services
import com.welape.markio.library.signin.SignIn
import com.welape.markio.library.signin.Tokens
import java.net.InetAddress
import java.net.ServerSocket
import java.util.Collections
import java.util.concurrent.atomic.AtomicInteger
import kotlin.concurrent.thread
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeout
import okhttp3.HttpUrl.Companion.toHttpUrl
import org.json.JSONObject

/** 登录、换令牌。登录的服务器是测试里的，网页上点来点去的那一半由测试来演。 */
class SignInTest : Bench() {
    /** 哪一个字都不许露出来。 */
    private val hidden = "bumenggaosubieren"

    /** 换令牌的地方。 */
    private class Clerk(private val before: suspend () -> Unit = {}, private val answer: (Map<String, String>) -> HttpReply) : Transport {
        val asked: MutableList<Pair<String, Map<String, String>>> = Collections.synchronizedList(ArrayList())

        override suspend fun send(request: HttpRequest): HttpReply {
            before()
            assertEquals(listOf("POST", "application/x-www-form-urlencoded", "application/json"), listOf(request.method, request.header("Content-Type"), request.header("Accept")))
            val form = form(request.words)
            asked += "${request.url}" to form
            return answer(form)
        }
    }

    private fun say(vararg body: Pair<String, Any?>, status: Int = 200) = HttpReply(status, mapOf("content-type" to "application/json"), JSONObject(body.toMap()).toString().toByteArray())

    private fun token(access: String, refresh: String? = null, left: Int? = 7_200) = say("access_token" to access, "refresh_token" to refresh, "expires_in" to left, "token_type" to "bearer")

    private fun the(id: String): Service = Services.find(id)!!

    // 去网页上登录

    @Test
    fun 在网页上登录() = test {
        for (id in listOf("onedrive", "dropbox", "gitlab")) {
            val service = the(id)
            val secrets = Secrets()
            var page = emptyMap<String, String>()
            val clerk = Clerk { form ->
                assertEquals(listOf("authorization_code", "授权码", "我的应用", page["redirect_uri"]), listOf(form["grant_type"], form["code"], form["client_id"], form["redirect_uri"]))
                assertEquals(page["code_challenge"], Tokens.challenge(form.getValue("code_verifier")))
                assertTrue(form.getValue("code_verifier").length in 43..128)
                token("新的", "续的")
            }
            val url = Entrance(secrets, SignIn(clerk)).start(service, " 我的应用 ")
            assertTrue(url.startsWith(service.authorize + "?"))
            page = form(url.substringAfter('?'))
            assertEquals(listOf("code", "S256", "我的应用", service.scope), listOf(page["response_type"], page["code_challenge_method"], page["client_id"], page["scope"]))
            assertEquals(service.redirect!!.replace("APP", "我的应用"), page["redirect_uri"])
            val back = page.getValue("redirect_uri")

            // 应用被系统收走了，回来的是另一个进程；别的程序也来敲门，都不能把真的那一次挤掉。
            val entrance = Entrance(secrets, SignIn(clerk))
            val state = page.getValue("state")
            for (stranger in listOf("$back?code=evil&state=guess", "$back?code=evil", "com.evil://back?code=evil&state=$state", back)) assertNull(entrance.finish(stranger), stranger)
            assertEquals(0, clerk.asked.size)
            val grant = assertNotNull(entrance.finish("$back?code=${encoded("授权码")}&state=$state"))
            assertEquals(listOf(id, "新的", "续的"), listOf(grant.serviceId, grant.inside.access, grant.inside.refresh))
            assertEquals(listOf(service.token), clerk.asked.map { it.first })
            // 验证码、记号用完就没了；登录好的那一份留着，页面没了也接得上。
            assertEquals(grant.secret, Entrance(secrets, SignIn(clerk)).done()?.secret)
            assertTrue(secrets.all.values.none { state in it })
            // 同一个地址又来一遍（从最近任务里翻出来的），不再去换。
            assertNull(entrance.finish("$back?code=${encoded("授权码")}&state=$state"))
            assertEquals(1, clerk.asked.size)
            entrance.used(grant.secret)
            assertEquals(emptyMap(), secrets.all.toMap())
        }
    }

    @Test
    fun 每次的记号和验证码都不一样() {
        val seen = HashSet<String>()
        repeat(3) {
            val page = form(Entrance(Secrets(), SignIn(nowhere)).start(the("onedrive"), "a").substringAfter('?'))
            assertTrue(seen.add(page.getValue("state")) && seen.add(page.getValue("code_challenge")))
        }
    }

    /** 点了不同意，这一次就到此为止；别人随便叫一声的不算。 */
    @Test
    fun 网页上点了不同意() = test {
        for ((error, code, words) in listOf(
            Triple("access_denied", Trouble.Code.Cancelled, "没有同意登录"), Triple("invalid_scope", Trouble.Code.BadCredentials, "要重新登录（invalid_scope）"), Triple("%3Cscript%3E", Trouble.Code.BadCredentials, "要重新登录"),
        )) {
            val secrets = Secrets()
            val entrance = Entrance(secrets, SignIn(nowhere))
            val page = form(entrance.start(the("gitlab"), "a").substringAfter('?'))
            assertNull(entrance.finish("${page["redirect_uri"]}?error=$error"))
            val trouble = reason { entrance.finish("${page["redirect_uri"]}?error=$error&error_description=$hidden&state=${page["state"]}") }
            assertEquals(code to words, trouble.code to trouble.message)
            assertEquals(emptyMap(), secrets.all.toMap())
        }
    }

    /** 一个小时还没回来的不等了；又点了一次登录的，上一次的不认。 */
    @Test
    fun 太晚回来的不认() = test {
        var now = 1_000L
        val clerk = Clerk { token("新的") }
        val entrance = Entrance(Secrets(), SignIn(clerk, now = { now }))
        fun back(url: String) = form(url.substringAfter('?')).let { "${it["redirect_uri"]}?code=a&state=${it["state"]}" }
        val old = back(entrance.start(the("gitlab"), "a"))
        val fresh = back(entrance.start(the("gitlab"), "a"))
        assertNull(entrance.finish(old))
        now += 3_600
        assertNull(entrance.finish(fresh))
        assertEquals(0, clerk.asked.size)
        assertNotNull(entrance.finish(back(entrance.start(the("gitlab"), "a"))))
    }

    /** 从浏览器切回来的那一下网络常常还没醒：断了的再试，等了很久的不再试。 */
    @Test
    fun 切回来的时候网还没醒() = test {
        for ((fault, times) in listOf(Trouble.Code.Offline to 3, Trouble.Code.Slow to 1)) {
            var turns = 0
            val secrets = Secrets()
            val clerk = Clerk { if (++turns < 3) throw Trouble(fault, "断网") else token("新的") }
            val entrance = Entrance(secrets, SignIn(clerk, rest = {}))
            val page = form(entrance.start(the("gitlab"), "a").substringAfter('?'))
            val back = "${page["redirect_uri"]}?code=a&state=${page["state"]}"
            if (times == 3) assertEquals("新的", entrance.finish(back)?.inside?.access) else assertEquals(fault, reason { entrance.finish(back) }.code)
            assertEquals(times, turns)
        }
    }

    /** 头一次回来网还没醒，正等着再试，人又点了一次登录：头一次没成，不能把第二次的也抹掉。成了也一样。 */
    @Test
    fun 又点了一次登录头一次的不能把它抹掉() = test {
        for (isLate in listOf(false, true)) {
            val (resting, gate) = CompletableDeferred<Unit>() to CompletableDeferred<Unit>()
            var isOut = true
            val secrets = Secrets()
            val clerk = Clerk { form -> if (isOut) throw Trouble(Trouble.Code.Offline, "断网") else token("换来的 ${form["code"]}") }
            val entrance = Entrance(secrets, SignIn(clerk, rest = {
                resting.complete(Unit)
                gate.await()
            }))
            fun back(url: String, code: String) = form(url.substringAfter('?')).let { "${it["redirect_uri"]}?code=$code&state=${it["state"]}" }
            val one = back(entrance.start(the("gitlab"), "a"), "one")
            val first = async(start = CoroutineStart.UNDISPATCHED) { runCatching { entrance.finish(one) } }
            resting.await()
            val two = back(entrance.start(the("gitlab"), "a"), "two")
            if (isLate) isOut = false
            gate.complete(Unit)
            if (isLate) assertEquals("换来的 one", first.await().getOrThrow()?.inside?.access) else assertEquals(Trouble.Code.Offline, (first.await().exceptionOrNull() as Trouble).code)
            isOut = false
            assertEquals("换来的 two", entrance.finish(two)?.inside?.access)
            assertEquals("换来的 two", entrance.done()?.inside?.access)
            assertEquals(1, secrets.all.size)
        }
    }

    /** 送出去以后断了的，说不清对面收了没有。没收的再试就成了；浏览器开着的那一会儿，留着的连接常常已经死了。 */
    @Test
    fun 送出去才断的也再试一次() = test {
        val asked = AtomicInteger()
        val door = ServerSocket(0, 50, InetAddress.getByName("127.0.0.1"))
        closeLater { door.close() }
        thread(isDaemon = true) {
            while (true) runCatching { door.accept() }.getOrNull()?.use { one ->
                val input = one.getInputStream().bufferedReader()
                val size = generateSequence { input.readLine() }.takeWhile { it.isNotEmpty() }.toList().first { it.startsWith("Content-Length:", ignoreCase = true) }.substringAfter(':').trim().toInt()
                val body = CharArray(size).also { input.read(it) }
                assertContains(String(body), "code=a")
                if (asked.incrementAndGet() == 1) return@use
                val reply = token("新的").body
                one.getOutputStream().write("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: ${reply.size}\r\nConnection: close\r\n\r\n".toByteArray() + reply)
            } ?: return@thread
        }
        val web = Web(timeout = 5).also { closeLater { it.close() } }
        val over = Transport { ask -> web.send(ask.with("http://127.0.0.1:${door.localPort}/token".toHttpUrl())) }
        val entrance = Entrance(Secrets(), SignIn(over, rest = {}))
        val page = form(entrance.start(the("gitlab"), "a").substringAfter('?'))
        assertEquals("新的", entrance.finish("${page["redirect_uri"]}?code=a&state=${page["state"]}")?.inside?.access)
        assertEquals(2, asked.get())
    }

    @Test
    fun 没有应用编号的不去打扰() = test {
        for (app in listOf("", "  ")) {
            assertEquals("还没有填 OneDrive 的应用编号", reason { Entrance(Secrets(), SignIn(nowhere)).start(the("onedrive"), app) }.message)
            assertContains(reason { SignIn(nowhere).code(the("github"), app) }.message, "GitHub")
        }
        // 只会一种登录的，不能走另一种。
        assertContains(reason { Entrance(Secrets(), SignIn(nowhere)).start(the("github"), "a") }.message, "不能在网页上登录")
        assertContains(reason { SignIn(nowhere).code(the("gitlab"), "a") }.message, "不能这样登录")
    }

    // 设备码

    @Test
    fun 填几位字登录() = test {
        var now = 0L
        val pauses = ArrayList<Long>()
        var turns = 0
        val clerk = Clerk { form ->
            if ("device_code" !in form) say("device_code" to hidden, "user_code" to "WDJB-MJHT", "verification_uri" to "https://github.com/login/device", "expires_in" to 900, "interval" to 5)
            else when (++turns) {
                1 -> say("error" to "authorization_pending")
                2 -> say("error" to "slow_down", "interval" to 10)
                3 -> throw Trouble(Trouble.Code.Offline, "断网")
                4 -> HttpReply(502)
                5 -> say("error" to "authorization_pending", status = 400)
                else -> token("新的", null, null)
            }
        }
        val secrets = Secrets()
        val sign = SignIn(clerk, now = { now }, rest = {
            pauses += it
            now += it / 1_000
        })
        val code = Entrance(secrets, sign).code(the("github"), "我的")
        assertEquals(listOf("WDJB-MJHT", "https://github.com/login/device", "WDJB-MJHT"), listOf(code.words, code.page, "$code"))
        // 应用被收走过，那几位字还找得回来，接着等。
        val entrance = Entrance(secrets, sign)
        val again = assertNotNull(entrance.waiting())
        assertEquals(listOf(code.words, code.page, code.until), listOf(again.words, again.page, again.until))
        val grant = entrance.wait(again)
        assertEquals(listOf("新的", null, null), listOf(grant.inside.access, grant.inside.refresh, grant.inside.until))
        assertEquals(listOf(5L, 5, 10, 10, 10, 10).map { it * 1_000 }, pauses)
        assertEquals(listOf(the("github").device) + List(6) { the("github").token }, clerk.asked.map { it.first })
        assertNull(entrance.waiting())
        assertEquals(grant.secret, entrance.done()?.secret)
        entrance.forget()
        assertEquals(emptyMap(), secrets.all.toMap())
    }

    @Test
    fun 填几位字没登成() = test {
        for ((error, code) in listOf(
            "access_denied" to Trouble.Code.Cancelled, "expired_token" to Trouble.Code.Slow, "pending_forever" to Trouble.Code.BadCredentials, "authorization_pending" to Trouble.Code.Slow,
        )) {
            var now = 0L
            val sign = SignIn(Clerk { say("error" to error, "error_description" to hidden) }, now = { now }, rest = { now += it / 1_000 })
            val trouble = reason { sign.wait(DeviceCode("A-B", "https://github.com/login/device", 900, "github", "a", hidden, 5)) }
            assertEquals(code, trouble.code, error)
            assertFalse(hidden in "$trouble")
        }
        // 要在浏览器里打开的，只认加密的网页。
        val clerk = Clerk { say("device_code" to "a", "user_code" to "b", "verification_uri" to "javascript:alert(1)") }
        assertEquals(Trouble.Code.BadServer, reason { SignIn(clerk).code(the("github"), "a") }.code)
    }

    /** 正好在给令牌的那一下人不等了：几位字已经用掉，令牌要留下，不能还说“接着等”。 */
    @Test
    fun 正给令牌的时候不等了也留得住() = test {
        for (isBack in listOf(false, true)) {
            val (asked, gate) = CompletableDeferred<Unit>() to CompletableDeferred<Unit>()
            var isSpent = false
            val clerk = Clerk { form ->
                if ("device_code" !in form) say("device_code" to hidden, "user_code" to "WDJB-MJHT", "verification_uri" to "https://github.com/login/device", "expires_in" to 900, "interval" to 5)
                else if (isSpent) say("error" to "incorrect_device_code") else token("新的", null, null).also { isSpent = true }
            }
            val slow = Transport { ask -> clerk.send(ask).also { if (isSpent && asked.complete(Unit)) gate.await() } }
            val secrets = Secrets()
            val entrance = Entrance(secrets, SignIn(slow, rest = {}))
            val code = entrance.code(the("github"), "我的")
            val waiting = launch(Dispatchers.Default) { entrance.wait(code) }
            asked.await()
            waiting.cancel()
            // 页面马上又开了，接着等的是同一次。
            val again = if (isBack) async(Dispatchers.Default) { entrance.wait(assertNotNull(entrance.waiting())) } else null
            delay(50)
            gate.complete(Unit)
            waiting.join()
            assertEquals("新的", again?.await()?.inside?.access ?: entrance.done()?.inside?.access)
            assertEquals("新的", entrance.done()?.inside?.access)
            assertNull(entrance.waiting())
            assertEquals(2, clerk.asked.size)
        }
    }

    /** 歇着等下一次问的时候不等了，马上就停，那几位字还接着用。 */
    @Test
    fun 歇着的时候不等了马上停() = test {
        val clerk = Clerk { form ->
            if ("device_code" !in form) say("device_code" to hidden, "user_code" to "WDJB-MJHT", "verification_uri" to "https://github.com/login/device", "expires_in" to 900, "interval" to 5) else token("新的", null, null)
        }
        val resting = CompletableDeferred<Unit>()
        val entrance = Entrance(Secrets(), SignIn(clerk, rest = {
            resting.complete(Unit)
            awaitCancellation()
        }))
        val waiting = launch(Dispatchers.Default) { entrance.wait(entrance.code(the("github"), "我的")) }
        resting.await()
        withTimeout(1_000) { waiting.cancelAndJoin() }
        assertEquals("WDJB-MJHT", entrance.waiting()?.words)
        assertEquals(1, clerk.asked.size)
    }

    // 换令牌

    private val at = 1_800_000_000L

    private fun grant(access: String, refresh: String?, left: Long?) = Grant(Grant.Shape("gitlab", "我的", access, refresh, left?.let { at + it })).secret

    private fun key(secret: String, clerk: Transport) = Key(secret, SignIn(clerk, now = { at }), CoroutineScope(SupervisorJob() + Dispatchers.Default))

    /** 几处一起来要，只换一次；换到的先存好，谁都拿不到还没存的。 */
    @Test
    fun 快到期的先换只有一个在换() = test {
        val gate = CompletableDeferred<Unit>()
        val clerk = Clerk({ gate.await() }) { form ->
            assertEquals(listOf("refresh_token", "续一", "我的"), listOf(form["grant_type"], form["refresh_token"], form["client_id"]))
            token("二", "续二")
        }
        val stored = Collections.synchronizedList(ArrayList<String>())
        val key = key(grant("一", "续一", 200), clerk)
        key.store(this) {
            Thread.sleep(50)
            stored += it
        }
        val all = List(20) { async(Dispatchers.Default) { key.ready() to stored.size } }
        delay(30)
        gate.complete(Unit)
        for (one in all.awaitAll()) assertEquals("二" to 1, one)
        assertEquals(1, clerk.asked.size)
        assertEquals("续二", Grant.of(stored.single())!!.inside.refresh)
        assertEquals(at + 7_200, Grant.of(key.secret)!!.inside.until)
        // 被退回来的是换之前的那一个，不用再换。
        assertEquals("二", key.again("一"))
        assertEquals(1, clerk.asked.size)
    }

    /** 几个请求一起被退回来：只换一次，都拿到新的，也只存一次。 */
    @Test
    fun 几个一起被退回来只换一次() = test {
        val gate = CompletableDeferred<Unit>()
        val clerk = Clerk({ gate.await() }) { token("二", "续二") }
        val stored = AtomicInteger()
        val key = key(grant("一", "续一", 5_000), clerk)
        key.store(this) { stored.incrementAndGet() }
        val all = List(20) { async(Dispatchers.Default) { key.again("一") } }
        delay(50)
        gate.complete(Unit)
        for (one in all.awaitAll()) assertEquals("二", one)
        assertEquals(1 to 1, clerk.asked.size to stored.get())
        // 晚到的一个，拿的还是换之前的。
        assertEquals("二", key.again("一"))
        assertEquals(1, clerk.asked.size)
    }

    /** 几个请求一起等着换，没换成：旧的还能用几分钟，谁都先用着，不是只有头一个。 */
    @Test
    fun 换不成的时候一起等的都先用旧的() = test {
        for (code in listOf(Trouble.Code.Offline, Trouble.Code.BadServer, Trouble.Code.Slow)) for (left in listOf(200L, -1L)) {
            val gate = CompletableDeferred<Unit>()
            val key = key(grant("一", "续一", left), Clerk({ gate.await() }) { throw Trouble(code, "没换成") })
            val all = List(4) { async(Dispatchers.Default, start = CoroutineStart.UNDISPATCHED) { runCatching { key.ready() } } }
            gate.complete(Unit)
            for (one in all.awaitAll()) if (left > 0) assertEquals("一", one.getOrThrow()) else assertEquals(code, (one.exceptionOrNull() as Trouble).code)
        }
    }

    @Test
    fun 对面不认了换一次() = test {
        val key = key(grant("一", "续一", 5_000), Clerk { token("二") })
        assertEquals("一", key.ready())
        assertEquals("二", key.again("一"))
        // 没给新的续期令牌，接着用原来的。
        assertEquals("续一", Grant.of(key.secret)!!.inside.refresh)
    }

    /** 等的人不等了，换的那一趟也要做完：旧的已经作废，新的丢了就登不上了。 */
    @Test
    fun 等的人走了新的也存得下() = test {
        val gate = CompletableDeferred<Unit>()
        var stored = ""
        val key = key(grant("一", "续一", 0), Clerk({ gate.await() }) { token("二", "续二") })
        key.store(this) { stored = it }
        val waiting = launch(Dispatchers.Default, start = CoroutineStart.UNDISPATCHED) { key.ready() }
        waiting.cancelAndJoin()
        gate.complete(Unit)
        key.settled()
        assertContains(stored, "续二")
        assertEquals("二", key.ready())
    }

    /** 密钥库这会儿写不进去：新的不拿去用，也不丢，下一次先存好再给。 */
    @Test
    fun 存不进去的先不用也不丢() = test {
        val clerk = Clerk { token("二", "续二") }
        var isFull = true
        var stored = ""
        val key = key(grant("一", "续一", 200), clerk)
        key.store(this) { stored = if (isFull) throw Trouble(Trouble.Code.Other, "存不进去") else it }
        repeat(2) { assertEquals("存不进去", reason { key.ready() }.message) }
        assertEquals("存不进去", reason { key.again("一") }.message)
        isFull = false
        assertEquals("二", key.ready())
        assertContains(stored, "续二")
        assertEquals(1, clerk.asked.size)
        // 换了主人的，晚到的不再替原来那一处存。
        key.leave(this)
        key.again("二")
        assertContains(stored, "续二")
        assertEquals(2, clerk.asked.size)
    }

    @Test
    fun 换不成的时候() = test {
        // 断网，旧的还有几分钟：先用着。
        val away = Clerk { throw Trouble(Trouble.Code.Offline, "断网") }
        assertEquals("一", key(grant("一", "续一", 100), away).ready())
        // 已经过了期：如实说断网，不说要重新登录。
        assertEquals(Trouble.Code.Offline, reason { key(grant("一", "续一", -1), away).ready() }.code)
        // 续期令牌不认了。
        val gone = Clerk { say("error" to "invalid_grant", "error_description" to hidden, status = 400) }
        val trouble = reason { key(grant("一", "续一", 100), gone).ready() }
        assertEquals(Trouble.Code.BadCredentials to "要重新登录（invalid_grant）", trouble.code to trouble.message)
        // 没有续期令牌的、人自己填的，没得换。
        for (secret in listOf(grant("一", null, null), "ghp_自己填的")) key(secret, gone).let { assertNull(it.again(it.ready())) }
        assertEquals("要重新登录" to "账号或令牌不对", key(grant("一", null, null), gone).rejected().message to key("ghp_1", gone).rejected().message)
    }

    /** 不管服务器怎么回，报的错里都没有令牌、验证码、授权码。 */
    @Test
    fun 报的错里没有秘密() = test {
        for (reply in listOf(
            HttpReply(200, body = "{\"access_token\":\"$hidden".toByteArray()), HttpReply(200, body = hidden.toByteArray()), HttpReply(200), say("error" to "$hidden $hidden", "refresh_token" to hidden, status = 400),
            say("error_description" to hidden, status = 401), HttpReply(200, body = "[\"$hidden\"]".toByteArray()), HttpReply(500, body = hidden.toByteArray()),
            HttpReply(302, mapOf("location" to "https://evil.example/?code=$hidden")), HttpReply(429, body = hidden.toByteArray()), say("access_token" to "", "refresh_token" to mapOf("a" to hidden), status = 403),
        )) {
            val clerk = Clerk { reply }
            val trouble = reason { key(grant(hidden, hidden, -1), clerk).ready() }
            assertFalse(hidden in "$trouble${trouble.cause}")
            // 只问一次，不跟着跳去别处。
            assertEquals(listOf(the("gitlab").token), clerk.asked.map { it.first })
        }
        val grant = Grant.of(grant(hidden, hidden, 0))!!
        val shown = "$grant${grant.inside}${DeviceCode("A", "https://a.example", 0, "github", "a", hidden, 5)}${key(hidden, nowhere)}${Place.Origin.Git("https://a.example/b.git")}"
        assertFalse(hidden in shown, shown)
    }

    private companion object {
        fun form(text: String): Map<String, String> = text.split('&').associate { part -> decodedPlace(part.substringBefore('='))!! to decodedPlace(part.substringAfter('='))!! }
    }
}
