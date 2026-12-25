package com.welape.markio.library

import java.io.File
import java.time.Instant
import java.util.UUID
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.delay
import kotlinx.coroutines.withTimeoutOrNull

/** 同步记录、脱敏导出、保留上限，以及 `/api/v1/changes` 长轮询增量重列。 */
class SyncLogAndNewsTest : Bench() {
    private fun readLog(device: Rig): List<Pair<SyncPass, List<SyncStep>>> {
        var result: List<Pair<SyncPass, List<SyncStep>>> = emptyList()
        device.books { ledger ->
            result = ledger.passes(MOST_PASSES).map { it to ledger.steps(it.id) }
        }
        return result
    }

    @Test
    fun 做了什么都记下来且空趟不写() = test {
        val server = FakeDAV()
        val one = Rig(this@SyncLogAndNewsTest, server)
        val two = Rig(this@SyncLogAndNewsTest, server, name = "手机")
        two.put(
            "茶/一.md" to words(10 until 15),
            "茶/二.md" to words(20 until 25),
            "工作/会议.md" to words(30 until 35),
            "工作/旧/存.md" to words(40 until 45),
        )
        two.sync()
        one.sync()

        val initial = readLog(one)
        assertEquals(4, initial.last().first.taken)
        assertEquals(null, initial.last().first.why)
        val countBefore = initial.size
        repeat(3) { one.sync() }
        assertEquals(countBefore, readLog(one).size)

        one.put("茶/一.md" to words(10 until 15) + "\n书房写的")
        one.disk.file("工作/会议.md").delete()
        two.disk.file("茶/二.md").delete()
        two.disk.move("工作/旧/存.md", "工作/存.md")
        two.sync()
        two.sync()
        one.sync()
        one.sync()

        val recent = readLog(one).dropLast(countBefore).flatMap { it.second }
        assertTrue(SyncStep(StepKind.Sent, "茶/一.md") in recent)
        assertTrue(SyncStep(StepKind.Trashed, "茶/二.md") in recent)
        assertTrue(SyncStep(StepKind.Removed, "工作/会议.md") in recent)
        assertTrue(SyncStep(StepKind.Moved, "工作/旧/存.md", "工作/存.md") in recent)
    }

    @Test
    fun 重复失败只记一行并脱敏导出与保留上限() = test {
        val server = FakeDAV()
        server.password = "密码密码"
        server.put("不能出现在记录里的正文\n", "茶/一.md")
        val home = scratch()
        val secrets = Secrets()
        var failing = false
        val meddler = Meddler(server, before = { ask ->
            if (failing && ask.method == "PUT") {
                throw Trouble(Trouble.Code.BadServer, "服务器说：https://小陈:密码密码@nas/ 不行，Bearer abcdefghijk，用的是 ghp_abc123 和 小陈")
            }
        })
        val lib = FileLibrary(home.root, File(home.root, "f"), "书房", secrets, disks, meddler, Pace())
        closeLater { lib.close() }
        val place = lib.addRemote("家里", Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈"), "密码密码").id
        lib.refresh(place)
        lib.create(place, "茶", "二", "也是正文\n")

        failing = true
        repeat(3) {
            try {
                lib.refresh(place)
            } catch (_: Throwable) {
            }
        }
        val passesAfterFail = lib.syncLog(place)
        assertEquals(2, passesAfterFail.size)

        failing = false
        lib.refresh(place)
        val passes = lib.syncLog(place)
        assertEquals(3, passes.size)
        assertNotNull(passes[1].until)
        assertEquals(listOf(SyncStep(StepKind.Taken, "茶/一.md")), lib.syncSteps(place, passes[2]))

        val text = lib.syncLogText(place)
        assertTrue(text.startsWith("家里 的同步记录\n"))
        assertTrue("收  茶/一.md\n" in text)
        assertFalse("正文" in text)
        for (word in listOf("密码密码", "abcdefghijk", "ghp_abc123", "@nas", "小陈")) {
            assertFalse(word in text, "泄露了 $word：$text")
        }

        // 30 天与 2000 趟上限
        val diaryDir = scratch()
        Ledger(diaryDir.file("日记.sqlite")).use { l ->
            var now = Instant.ofEpochSecond(1_800_000_000L)
            fun once(path: String) {
                val j = Journal(l, now = { now })
                j.add(StepKind.Sent, path)
                j.end(null)
            }
            once("很久以前.md")
            now = now.plusSeconds(29 * 86_400L)
            once("二十九天前.md")
            now = now.plusSeconds(2 * 86_400L)
            once("今天.md")
            assertEquals(listOf("今天.md", "二十九天前.md"), l.passes(10).map { l.steps(it.id).single().path })
            repeat(2_050) { once("$it.md") }
            assertEquals(2_000, l.passes(9_999).size)
        }
    }

    /** 模拟 `服务端接口.md` 第 7 节 `/api/v1/changes` 的假服务端。 */
    private class PostServer(val dav: FakeDAV) : Transport {
        private val lock = ReentrantLock()
        private val changes = ArrayList<Pair<String, String>>()
        private val waiters = HashMap<UUID, CompletableDeferred<Unit>>()
        var life = "k3f9"
        @Volatile var trick: (() -> HttpReply)? = null
        private val askedUrls = ArrayList<String>()
        @Volatile var hanging = 0
            private set

        val asked: List<String> get() = lock.withLock { askedUrls.toList() }
        val lists: Int get() = dav.requests.count { it.method == "PROPFIND" && it.headers["Depth"] == "1" }

        fun forget() {
            dav.forgetRequests()
            lock.withLock { askedUrls.clear() }
        }

        fun put(text: String, path: String, by: String = "别处") {
            dav.put(text, path)
            note("笔记/$path", by)
        }

        private fun note(path: String, by: String) {
            val toWake = lock.withLock {
                changes += path to by
                val list = waiters.values.toList()
                waiters.clear()
                list
            }
            toWake.forEach { it.complete(Unit) }
        }

        override suspend fun send(request: HttpRequest): HttpReply {
            if (request.url.encodedPath == "/api/v1/changes") {
                lock.withLock { askedUrls += request.url.toString() }
                trick?.let { return it() }
                val since = request.url.queryParameter("since")
                if (since == null) {
                    val cur = lock.withLock { "$life:${changes.size}" }
                    return jsonReply(mapOf("now" to cur, "full" to false, "changes" to emptyList<Any>()))
                }
                val parts = since.split(':')
                val idx = parts.getOrNull(1)?.toIntOrNull()
                if (parts.size != 2 || parts[0] != life || idx == null || idx > lock.withLock { changes.size }) {
                    val cur = lock.withLock { "$life:${changes.size}" }
                    return jsonReply(mapOf("now" to cur, "full" to true, "changes" to emptyList<Any>()))
                }
                val waitSec = request.url.queryParameter("wait")?.toLongOrNull() ?: 0L
                val immediate = lock.withLock {
                    if (idx < changes.size) {
                        changes.subList(idx, changes.size).toList() to "$life:${changes.size}"
                    } else null
                }
                if (immediate != null) {
                    return jsonReply(
                        mapOf(
                            "now" to immediate.second,
                            "full" to false,
                            "changes" to immediate.first.map { (p, b) -> mapOf("path" to p, "by" to b) },
                        ),
                    )
                }
                if (waitSec <= 0L) {
                    return jsonReply(mapOf("now" to since, "full" to false, "changes" to emptyList<Any>()))
                }
                val id = UUID.randomUUID()
                val deferred = CompletableDeferred<Unit>()
                lock.withLock {
                    waiters[id] = deferred
                    hanging += 1
                }
                try {
                    withTimeoutOrNull(waitSec * 1_000L) { deferred.await() }
                } finally {
                    lock.withLock {
                        waiters.remove(id)
                        hanging -= 1
                    }
                }
                val after = lock.withLock {
                    val slice = if (idx < changes.size) changes.subList(idx, changes.size).toList() else emptyList()
                    slice to "$life:${changes.size}"
                }
                return jsonReply(
                    mapOf(
                        "now" to after.second,
                        "full" to false,
                        "changes" to after.first.map { (p, b) -> mapOf("path" to p, "by" to b) },
                    ),
                )
            }
            val reply = dav.send(request)
            if (request.method in setOf("PUT", "DELETE", "MKCOL", "MOVE") && reply.isDone) {
                val p = request.url.encodedPath.let { decodedPlace(it) ?: it }.removePrefix("/dav/").trim('/')
                val by = request.headers["Markio-Client"].orEmpty()
                note(p, by)
            }
            return reply
        }

        private fun jsonReply(map: Map<String, Any?>): HttpReply {
            val bytes = Json.write(map).toByteArray(Charsets.UTF_8)
            return HttpReply(200, mapOf("content-type" to "application/json"), bytes)
        }
    }

    @Test
    fun 自己的服务端一有变化马上增量取来且不会回声() = test {
        val dav = FakeDAV()
        for (i in 0 until 3) {
            dav.put("外 $i\n", "$i/外.md")
            dav.put("深 $i\n", "$i/深/$i.md")
        }
        val post = PostServer(dav)
        val home = scratch()
        val pace = Pace(look = 3_600_000, sync = 3_600_000, settle = 20, doze = 0, whole = 3_600_000)
        val lib = FileLibrary(home.root, File(home.root, "f"), "书房", Secrets(), disks, post, pace)
        closeLater { lib.close() }
        val place = lib.addRemote("家里", Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈"), "密码").id
        lib.start()

        until { post.hanging == 1 && !lib.status(place).isSyncing && lib.docs().size == 6 }
        post.forget()

        post.put("别处改的\n", "1/深/1.md")
        until {
            val text = runCatching { String(lib.read("1/深/1.md", place)) }.getOrNull()
            text == "别处改的\n" && post.hanging == 1 && !lib.status(place).isSyncing
        }
        // 只重新列了变过的那一夹！
        assertEquals(1, post.lists)

        // 自己写上去的带 Markio-Client，不触发回声重列！
        lib.create(place, "2/深", "新", "书房写的\n")
        until { dav.all["2/深/新.md"] == "书房写的\n" && post.hanging == 1 && !lib.status(place).isSyncing }
        post.forget()
        delay(150)
        assertEquals(0, post.lists)
    }

    @Test
    fun 不支持长轮询的WebDAV只问一次便退回普通轮询() = test {
        val dav = FakeDAV()
        dav.put("初版\n", "1.md")
        val post = PostServer(dav)
        post.trick = { HttpReply(404) }
        val home = scratch()
        val pace = Pace(look = 3_600_000, sync = 40, settle = 10, whole = 3_600_000)
        val lib = FileLibrary(home.root, File(home.root, "f"), "书房", Secrets(), disks, post, pace)
        closeLater { lib.close() }
        val place = lib.addRemote("普通DAV", Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈"), "密码").id
        lib.start()

        until { post.asked.isNotEmpty() && lib.docs().size == 1 }
        dav.put("别处改的\n", "1.md")
        until { runCatching { String(lib.read("1.md", place)) }.getOrNull() == "别处改的\n" }
        delay(120)
        assertEquals(1, post.asked.size)
    }
}
