package com.welape.markio.library

import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Services
import java.util.Base64
import java.util.Collections
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.withTimeout
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 登录换来的令牌：只换一次、换了就存、只给它自己家。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitAccountTest : GitPlaceBench() {
    private fun Secrets.only(): Map.Entry<String, String> = all.entries.single()

    /** 密钥库里换成这一份。 */
    private fun Kit.plant(secret: String) {
        secrets.all[secrets.only().key] = secret
    }

    /** 从头走一遍：去网页登录、回来、看看仓库、连上。中间应用被系统收走过一次。 */
    @Test
    fun 登录看仓库连上一路接得上() = test {
        val server = git()
        server.commit("日记/一.md" to "春茶")
        val town = Town(server) { body ->
            assertContains(body, "grant_type=authorization_code")
            token(FakeGit.TOKEN, hidden)
        }
        val (home, secrets) = scratch() to Secrets()
        val service = Services.find("gitlab")!!
        var library = library(home.root, secrets = secrets, transport = town, pace = still)
        val page = library.signIn(service, "我的")
        library.close()
        library = library(home.root, secrets = secrets, transport = town, pace = still)
        val state = page.substringAfter("state=").substringBefore('&')
        assertNull(library.signedIn("com.welape.markio://gitlab?code=a&state=别人"))
        val grant = assertNotNull(library.signedIn("com.welape.markio://gitlab?code=a&state=$state"))
        assertEquals(grant.secret, library.freshGrant()?.secret)
        assertEquals(listOf("日记"), library.survey(Place.Origin.Git(lab), grant.secret).folders)
        val place = library.addRemote("笔记", Place.Origin.Git(lab), grant.secret).id
        library.refresh(place)
        assertEquals(listOf("日记/一.md"), library.docs().map { it.path })
        // 用上了，归那一处存着。
        assertNull(library.freshGrant())
        assertContains(secrets.only().value, hidden)
        assertContains(secrets.only().key, "$place")
        library.close()
        nowhere(home)
    }

    /** 令牌被收回了：换一次，先存好再用。 */
    @Test
    fun 不认了换一次接着做() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        val town = Town(server) { body ->
            assertContains(body, "refresh_token=$hidden")
            token(FakeGit.TOKEN, hidden + "2")
        }
        var kit = connect(server, town, address = lab)
        kit.library.stop()
        kit.plant(grant("作废了的"))
        // 新令牌第一次用出去的时候，密钥库里已经是它了。
        val saved = Collections.synchronizedList(ArrayList<Boolean>())
        server.fail {
            if (String(Base64.getDecoder().decode(it.header("Authorization").orEmpty().removePrefix("Basic "))).endsWith(":${FakeGit.TOKEN}")) saved += hidden + "2" in kit.secrets.only().value
            null
        }
        kit = reopen(kit, town)
        kit.library.create(kit.place, "", "二", "黄酒")
        kit.refresh()
        assertEquals(1 to "黄酒", town.renewed to server.all["二.md"])
        assertTrue(saved.isNotEmpty() && saved.all { it })
        kit.refresh()
        assertEquals(1, town.renewed)
        kit.library.close()
        nowhere(kit.home)
    }

    /** 续期令牌也不认了：说要重新登录，不再敲门，文件都在；登录好了接着同步。 */
    @Test
    fun 换不了就要重新登录() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        val town = Town(server) { HttpReply(400, body = """{"error":"invalid_grant","error_description":"$hidden"}""".toByteArray()) }
        var kit = connect(server, town, address = lab)
        kit.library.reconnect(kit.place, kit.library.places().single().origin, "")
        assertEquals("要重新登录（invalid_grant）", reason { kit.library.reconnect(kit.place, Place.Origin.Git(lab), grant("作废了的")) }.message)
        // 没连成的不改原来的。
        kit.refresh()

        kit.library.stop()
        kit.plant(grant("作废了的"))
        kit = reopen(kit, town)
        kit.library.create(kit.place, "", "二", "黄酒")
        val trouble = reason { kit.refresh() }
        assertEquals(Trouble.Code.BadCredentials to "要重新登录（invalid_grant）", trouble.code to trouble.message)
        assertFalse(hidden in "$trouble${kit.status().trouble}")
        assertEquals(2, kit.library.docs().size)
        server.forgetRequests()
        kit.library.flush()
        assertEquals(0, server.requests.size)
        kit.library.reconnect(kit.place, Place.Origin.Git(lab), FakeGit.TOKEN)
        kit.refresh()
        assertEquals("黄酒", server.all["二.md"])
        assertNull(kit.status().trouble)
        kit.library.remove(kit.place)
        assertEquals(emptyMap(), kit.secrets.all.toMap())
    }

    /** 换了地址、密码空着：登录来的令牌只给原来那一家，不送到别人那里去。 */
    @Test
    fun 换了地方不把令牌带过去() = test {
        for (elsewhere in listOf("https://git.example.com/chen/notes.git", "http://git.example.com/chen/notes.git", "https://github.com/chen/notes.git")) {
            val server = git()
            server.commit("一.md" to "春茶")
            val town = Town(server)
            val kit = connect(server, town, secret = grant(FakeGit.TOKEN), address = lab)
            for (work in listOf<suspend () -> Unit>(
                { kit.library.reconnect(kit.place, Place.Origin.Git(elsewhere), "") },
                // 直接拿着它去连别处、看别处也一样。
                { kit.library.addRemote("别处", Place.Origin.Git(elsewhere), grant(FakeGit.TOKEN)) }, { kit.library.survey(Place.Origin.Git(elsewhere), grant(FakeGit.TOKEN)) },
            )) reason(work).let { assertEquals(Trouble.Code.BadCredentials to "换了地方，要重新登录", it.code to it.message) }
            assertTrue(town.strays.none { it.second }, "${town.strays}")
            assertEquals(0, town.renewed)
            // 原来那一处还好好的。
            kit.library.create(kit.place, "", "二", "黄酒")
            kit.refresh()
            assertEquals("黄酒", server.all["二.md"])
        }
    }

    /** 自己填的密码照旧跟着走，但是换到不加密的地方，要那边自己要过才给。 */
    @Test
    fun 自己填的换了地方跟着走() = test {
        val server = git()
        val town = Town(server)
        val kit = connect(server, town)
        reason { kit.library.reconnect(kit.place, Place.Origin.Git("http://git.example.com/chen/notes.git"), "") }
        assertEquals(listOf(false, true), town.strays.map { it.second }.take(2))
    }

    /** 自己家的地址写成不加密的，也只走加密的门。 */
    @Test
    fun 自己家写成不加密的也走加密的() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        val town = Town(server)
        val kit = connect(server, town, secret = grant(FakeGit.TOKEN), address = lab.replace("https", "http"))
        assertEquals(lab, assertIs<Place.Origin.Git>(kit.library.places().single().origin).address)
        assertEquals(0, town.strays.size)
        assertEquals(1, kit.library.docs().size)
    }

    /** 先看看仓库、再连上，手里是同一份登录：看的时候就换过令牌的，连的时候要用新的那一份。 */
    @Test
    fun 看仓库的时候换过的令牌接着用() = test {
        val server = git()
        val used = HashSet<String>()
        server.commit("日记/一.md" to "春茶")
        // 一份续期令牌只认一次。
        val town = Town(server) { body ->
            if (used.add(body.substringAfter("refresh_token=").substringBefore('&'))) token(FakeGit.TOKEN, hidden + "2") else HttpReply(400, body = """{"error":"invalid_grant"}""".toByteArray())
        }
        val (home, secrets) = scratch() to Secrets()
        val library = library(home.root, secrets = secrets, transport = town, pace = still)
        val secret = grant("快到期的", left = 100)
        assertEquals(listOf("日记"), library.survey(Place.Origin.Git(lab), secret).folders)
        library.survey(Place.Origin.Git(lab, "main"), secret)
        val place = library.addRemote("笔记", Place.Origin.Git(lab), secret).id
        library.refresh(place)
        assertEquals(1, town.renewed)
        assertContains(secrets.only().value, hidden + "2")
        // 换一次密码，拿来的还是登录时的那一份。
        library.reconnect(place, Place.Origin.Git(lab), secret)
        library.refresh(place)
        assertEquals(1, town.renewed)
        assertContains(secrets.only().value, hidden + "2")
    }

    /** 登录好了还没连上、看仓库的时候换了令牌，应用又被收走：找回来的是新的那一份。 */
    @Test
    fun 还没连上就换过的也存得下() = test {
        val server = git()
        server.commit("日记/一.md" to "春茶")
        val town = Town(server) { body -> if ("authorization_code" in body) HttpReply(200, body = """{"access_token":"快到期的","refresh_token":"$hidden","expires_in":100}""".toByteArray()) else token(FakeGit.TOKEN, hidden + "2") }
        val (home, secrets) = scratch() to Secrets()
        var library = library(home.root, secrets = secrets, transport = town, pace = still)
        val state = library.signIn(Services.find("gitlab")!!, "我的").substringAfter("state=").substringBefore('&')
        val grant = assertNotNull(library.signedIn("com.welape.markio://gitlab?code=a&state=$state"))
        library.survey(Place.Origin.Git(lab), grant.secret)
        library.close()
        library = library(home.root, secrets = secrets, transport = town, pace = still)
        val fresh = assertNotNull(library.freshGrant())
        assertEquals(hidden + "2", fresh.inside.refresh)
        library.addRemote("笔记", Place.Origin.Git(lab), fresh.secret)
        assertEquals(2, town.renewed)
        assertEquals(1, secrets.all.size)
    }

    /** 两处来源用的是同一次登录：换一次，两边存的都是新的。 */
    @Test
    fun 两处用同一次登录只换一次() = test {
        val server = git()
        server.commit("日记/一.md" to "春茶", "读书/二.md" to "黄酒")
        val town = Town(server) { token(FakeGit.TOKEN, hidden + "2") }
        val (home, secrets) = scratch() to Secrets()
        val library = library(home.root, secrets = secrets, transport = town, pace = still)
        val secret = grant("快到期的", left = 100)
        val places = listOf("日记", "读书").map { library.addRemote(it, Place.Origin.Git(lab, path = it), secret).id }
        for (place in places) library.refresh(place)
        assertEquals(1, town.renewed)
        assertEquals(2, secrets.all.size)
        for (one in secrets.all.values) assertContains(one, hidden + "2")
        // 断开一处，另一处照常。
        library.remove(places[0])
        library.refresh(places[1])
        assertEquals(1, secrets.all.size)
    }

    /** 正换着令牌的时候关掉应用：旧的已经作废，新的要等它存好才走。 */
    @Test
    fun 换令牌的时候关掉应用新的也存得下() = test {
        val server = git()
        server.commit("一.md" to "春茶")
        var kit = connect(server, Town(server), address = lab)
        kit.library.close()
        kit.plant(grant("作废了的"))
        val gate = CompletableDeferred<Unit>()
        val town = Town(server, { gate.await() }) { token(FakeGit.TOKEN, hidden + "2") }
        kit = kit.with(library(kit.home.root, secrets = kit.secrets, transport = town.closing, pace = still))
        val going = async(Dispatchers.Default) { runCatching { kit.refresh() } }
        until { town.renewed == 1 }
        val closing = async(Dispatchers.Default) { kit.library.close() }
        delay(200)
        gate.complete(Unit)
        going.await()
        closing.await()
        assertContains(kit.secrets.only().value, hidden + "2")

        val later = Town(server)
        kit = kit.with(library(kit.home.root, secrets = kit.secrets, transport = later, pace = still))
        kit.library.create(kit.place, "", "二", "黄酒")
        kit.refresh()
        assertEquals("黄酒" to 0, server.all["二.md"] to later.renewed)
    }

    /** 换令牌的地方一直没有回音，关应用也不能一直等。 */
    @Test
    fun 换令牌没有回音也关得掉() = test {
        val server = git()
        var kit = connect(server, Town(server), address = lab)
        kit.library.close()
        kit.plant(grant("作废了的"))
        val gate = CompletableDeferred<Unit>()
        val town = Town(server, { gate.await() }) { throw FakeServer.broken() }
        kit = kit.with(library(kit.home.root, secrets = kit.secrets, transport = town, pace = still))
        val going = async(Dispatchers.Default) { runCatching { kit.refresh() } }
        until { town.renewed == 1 }
        withTimeout(8_000) { kit.library.stop() }
        assertTrue(going.await().isFailure)
        gate.complete(Unit)
        assertEquals("作废了的", Grant.of(kit.secrets.only().value)?.inside?.access)
    }
}
