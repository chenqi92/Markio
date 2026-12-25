package com.welape.markio.library

import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import org.json.JSONArray
import org.json.JSONObject
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
class CloudFaultTest : Bench() {
    private fun stir(device: Rig): Map<String, String> {
        device.put("新.md" to "新的一篇\n", "0.md" to "写在前面\n\n" + words(0 until 6))
        device.disk.file("1.md").delete()
        device.disk.move("2.md", "二.md")
        return mapOf(
            "新.md" to "新的一篇\n",
            "0.md" to "写在前面\n\n" + words(0 until 6),
            "二.md" to words(20 until 26),
            "3.md" to words(30 until 36),
            "4.md" to words(40 until 46),
        )
    }

    private suspend fun everyStep(isOne: Boolean, fault: Fault) {
        var broken = 0
        while (true) {
            val (server, one, two) = fiveCloud(isOne)
            val want = stir(one)
            val target = broken
            val asked = AtomicInteger(0)
            server.fail { if (asked.getAndIncrement() == target) fault else null }
            one.trySync()
            server.fail(null)
            val isOver = asked.get() <= broken
            assertEquals(want, one.disk.all())
            repeat(3) { one.trySync() }
            one.fine()
            two.fine()
            sameCloud(server, one, two)
            assertEquals(want, server.all)
            assertFalse(one.sync().didWork, "第 $broken 个请求断了以后停不下来")
            if (isOver) return
            broken += 1
        }
    }

    @Test
    fun 哪一步丢了回音都只算一次() = test {
        for (isOne in listOf(true, false)) everyStep(isOne, Fault.ReplyLost)
    }

    @Test
    fun 哪一步没送到都再来一次() = test {
        for (isOne in listOf(true, false)) everyStep(isOne, Fault.Lost)
    }

    @Test
    fun 哪一步回了登录页都不当真() = test {
        for (isOne in listOf(true, false)) everyStep(isOne, Fault.Login)
    }

    @Test
    fun 哪一步服务器出错都再来一次() = test {
        for (isOne in listOf(true, false)) everyStep(isOne, Fault.Status(500))
    }

    @Test
    fun 没等到回音又都接着写() = test {
        for (isOne in listOf(true, false)) for (isWritten in listOf(true, false)) {
            val (server, one, two) = fiveCloud(isOne)
            one.put("0.md" to "改过了\n\n" + one.disk.text("0.md").orEmpty(), "新.md" to "新的一篇\n")
            var isOut = false
            server.fail { ask ->
                if (isOut) Fault.Lost
                else if (!FakeCloud.isWrite(ask)) null
                else {
                    isOut = true
                    if (isWritten) Fault.ReplyLost else Fault.Lost
                }
            }
            assertTrue(one.sync().troubles.isNotEmpty())
            one.put("0.md" to one.disk.text("0.md").orEmpty() + "\n书房接着写的\n")
            server.fail(null)
            two.fine()
            two.put("0.md" to "手机写在最前面\n\n" + two.disk.text("0.md").orEmpty())
            two.fine()
            repeat(2) {
                one.fine()
                two.fine()
            }
            sameCloud(server, one, two)
            assertEquals(6, server.all.size)
            val merged = server.all["0.md"].orEmpty()
            for (said in listOf("手机写在最前面", "改过了", words(0 until 6), "书房接着写的")) {
                assertEquals(2, merged.split(said).size)
            }
        }
    }

    @Test
    fun 传的前一刻别人先动了() = test {
        for (isOne in listOf(true, false)) for (how in 0..5) {
            val (server, one, two) = fiveCloud(isOne)
            val theirs = "别人写在最前面\n\n" + words(0 until 6)
            when (how) {
                0, 1 -> one.put("0.md" to words(0 until 6) + "书房加的\n")
                2 -> one.put("新.md" to "书房的\n")
                3 -> one.disk.file("0.md").delete()
                else -> one.disk.move("0.md", "新.md")
            }
            val first = once()
            server.fail { ask ->
                if (server.isList(ask) || FakeCloud.isRead(ask) || ask.method == "GET" || !first()) return@fail null
                when (how) {
                    1 -> server.delete("0.md")
                    2, 4 -> server.put("别人的\n", "新.md")
                    else -> server.put(theirs, "0.md")
                }
                null
            }
            one.sync()
            server.fail(null)
            repeat(2) {
                one.fine()
                two.fine()
            }
            sameCloud(server, one, two)
            val combined = server.all.values.joinToString("")
            when (how) {
                0 -> assertEquals(theirs + "书房加的\n", server.all["0.md"])
                1 -> assertEquals(words(0 until 6) + "书房加的\n", server.all["0.md"])
                2 -> assertTrue("书房的\n" in combined && "别人的\n" in combined)
                3 -> assertEquals(theirs, server.all["0.md"])
                4 -> assertTrue(words(0 until 6) in combined && "别人的\n" in combined)
                else -> assertTrue("别人写在最前面" in combined)
            }
        }
    }

    @Test
    fun 标记自己长了不当成别人改过() = test {
        for (how in 0..2) for (isMute in listOf(false, true)) {
            val server = cloud(isOne = true, isWork = true, isMute = isMute)
            val one = Rig(this@CloudFaultTest, server)
            val two = Rig(this@CloudFaultTest, server, name = "手机")
            for (at in 0 until 5) server.put(words(at * 10 until at * 10 + 6), "$at.md")
            one.fine()
            two.fine()
            when (how) {
                0 -> one.put("0.md" to "改过了\n")
                1 -> one.disk.file("0.md").delete()
                else -> one.disk.move("0.md", "新.md")
            }
            val first = once()
            server.forgetRequests()
            server.fail { ask ->
                if (ask.header("if-match") != null && first()) server.bump()
                null
            }
            one.fine()
            assertTrue(server.requests.count(FakeCloud::isRead) <= if (isMute) 5 else 0)
            repeat(2) {
                one.fine()
                two.fine()
            }
            if (!isMute) assertEquals(if (how == 0) 1 else 0, server.requests.count(FakeCloud::isRead))
            assertFalse(first())
            sameCloud(server, one, two)
            assertEquals(if (how == 1) 4 else 5, server.all.size)
            assertFalse(server.all.keys.any { '（' in it })
        }
    }

    @Test
    fun 说太快了整处都歇() = test {
        for (isOne in listOf(true, false)) for (how in listOf("list 429", "read 429", "write 429", "remove 429", "move 429", "list 503")) {
            val (step, statusText) = how.split(' ')
            val status = statusText.toInt()
            val (server, one, two) = fiveCloud(isOne)
            for (at in 0 until 5) two.disk.put("手机写的 $at\n", "手机$at.md")
            two.fine()
            val want = stir(one)
            fun matches(ask: HttpRequest): Boolean = when (step) {
                "list" -> server.isList(ask)
                "read" -> FakeCloud.isRead(ask)
                "write" -> FakeCloud.isWrite(ask)
                "remove" -> FakeCloud.isRemoval(ask)
                else -> FakeCloud.isMove(ask)
            }
            var now = 1.0
            val remote = server.remote(server)
            DriveCases.pace(remote) { now }
            server.forgetRequests()
            server.fail { ask -> if (matches(ask)) Fault.Slow(7, status) else null }

            val caught = if (step == "list") reason { one.sync(remote) } else one.sync(remote).stopped
            assertEquals(Trouble.Code.Busy, caught?.code)
            assertEquals(7.0, caught?.wait)
            assertEquals("${if (isOne) "OneDrive" else "Dropbox"} 让歇一会儿，过 7 秒再试", caught?.message)
            assertEquals(1, server.requests.count(::matches))

            server.fail(null)
            server.forgetRequests()
            now += 5.0
            val stillBusy = reason { one.sync(remote) }
            assertEquals(2.0, stillBusy.wait)
            assertTrue(server.requests.isEmpty())

            now += 2.1
            repeat(2) { one.fine(remote) }
            two.fine()
            sameCloud(server, one, two)
            assertEquals(want.size + 5, server.all.size)
        }
    }

    @Test
    fun 标记作废了从头列() = test {
        for (isOne in listOf(true, false)) for (times in 1..2) {
            val (server, one, _) = fiveCloud(isOne)
            one.fine()
            server.delete("0.md")
            server.put("别人的\n", "别的.md")
            one.put("1.md" to words(10 until 16) + "书房加的\n")
            one.books { ledger ->
                ledger.setFact(
                    Ledger.MARKER_FACT,
                    if (isOne) "https://graph.microsoft.com/v1.0/me/drive/root/delta?token=999999" else "999999|1|/笔记",
                )
            }
            var left = times - 1
            val line = Meddler(server) { ask, reply ->
                if (!server.isList(ask) || reply.status != 200 || !isOne) return@Meddler reply
                if ("token=p" in ask.url.encodedQuery.orEmpty() && left-- > 0) {
                    return@Meddler HttpReply(410, body = "{\"error\":{\"code\":\"resyncChangesUploadDifferences\"}}".toByteArray())
                }
                val page = JSONObject(String(reply.body, Charsets.UTF_8))
                val arr = page.optJSONArray("value") ?: return@Meddler reply
                val filtered = JSONArray()
                for (i in 0 until arr.length()) {
                    val obj = arr.getJSONObject(i)
                    if (!obj.has("deleted")) filtered.put(obj)
                }
                page.put("value", filtered)
                HttpReply(reply.status, reply.headers, page.toString().toByteArray(Charsets.UTF_8))
            }
            one.fine(over = line)
            sameCloud(server, one)
            assertEquals(listOf("0.md"), one.folder.trashed().map { it.path })
            assertEquals(5, server.all.size)
            assertEquals(words(10 until 16) + "书房加的\n", server.all["1.md"])
        }
    }

    @Test
    fun 令牌过期换一次再问() = test {
        for (isOne in listOf(true, false)) for (isGood in listOf(true, false)) {
            val (server, one, two) = fiveCloud(isOne)
            val want = stir(one)
            server.token = "T2"
            val asked = ArrayList<String>()
            server.clerk = { form ->
                asked.add(form)
                val body = "{\"access_token\":\"${if (isGood) "T2" else "T3"}\",\"refresh_token\":\"R2\",\"expires_in\":3600}"
                HttpReply(200, mapOf("content-type" to "application/json"), body.toByteArray())
            }
            if (isGood) {
                one.fine()
                assertEquals(1, asked.size)
                assertTrue("refresh_token=R1" in asked[0])
                server.token = "T1"
                two.fine()
                sameCloud(server, one, two)
                assertEquals(want, server.all)
            } else {
                val err = reason { one.sync() }
                assertEquals(Trouble.Code.BadCredentials, err.code)
                assertEquals(1, asked.size)
                assertEquals(want, one.disk.all())
                assertEquals(5, server.all.size)
            }
        }
    }

    @Test
    fun 要同步的那个文件夹没了() = test {
        for (isOne in listOf(true, false)) {
            val (server, one, _) = fiveCloud(isOne)
            val here = one.disk.all() + ("0.md" to "改过了\n")
            one.put("0.md" to "改过了\n")
            server.delete("")
            repeat(2) {
                val err = reason { one.sync() }
                assertEquals(Trouble.Code.NotFound to "${if (isOne) "OneDrive" else "Dropbox"} 里找不到这个文件夹了", err.code to err.message)
                assertEquals(here, one.disk.all())
            }
        }
    }
}
