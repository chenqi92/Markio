package com.welape.markio.library

import com.welape.markio.library.drives.AlipanRemote
import com.welape.markio.library.drives.BaiduRemote
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.SignIn
import com.welape.markio.library.signin.Tokens
import com.welape.markio.text.fieldsOf
import java.util.Locale
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.runBlocking

/** `sync/cases/pair.json` 与 `sync/cases/readonly.json` 跨端执行器。 */
internal object PairAndReadOnlyCases {
    private fun known(value: Any?, vararg names: String): Map<String, Any?> = fieldsOf(assertNotNull(value)).also { map ->
        val extra = map.keys - names.toSet()
        assertTrue(extra.isEmpty(), "不认识的字段 $extra：$map")
    }

    private fun each(value: Any?, vararg names: String): List<Map<String, Any?>> =
        (value as List<*>).map { known(it, *names) }.also { assertTrue(it.isNotEmpty()) }

    private fun Map<String, Any?>.text(name: String): String = assertNotNull(this[name] as? String, "少了 $name：$this")
    private fun Map<String, Any?>.maybe(name: String): String? = this[name] as? String
    private fun Map<String, Any?>.number(name: String): Long = (assertNotNull(this[name], "少了 $name：$this") as Number).toLong()
    private fun Map<String, Any?>.flag(name: String): Boolean = (this[name] as? Boolean) == true

    fun pair(raw: Map<String, Any?>) {
        known(raw, "about", "sas", "links", "qr")
        for (one in each(raw["sas"], "name", "spkiA", "spkiB", "na", "nb", "commit", "code")) {
            val name = one.text("name")
            val spkiA = assertNotNull(PeerSAS.fromHex(one.text("spkiA")), name)
            val spkiB = assertNotNull(PeerSAS.fromHex(one.text("spkiB")), name)
            val na = assertNotNull(PeerSAS.fromHex(one.text("na")), name)
            val nb = assertNotNull(PeerSAS.fromHex(one.text("nb")), name)
            assertEquals(one.text("commit"), PeerSAS.commit(spkiB, spkiA, nb), name)
            assertEquals(one.text("code"), PeerSAS.code(spkiA, spkiB, na, nb), name)
            val tampered = spkiA.copyOf().also { it[it.lastIndex] = (it[it.lastIndex].toInt() xor 1).toByte() }
            assertNotEquals(one.text("code"), PeerSAS.code(tampered, spkiB, na, nb), name)
        }

        for (one in each(raw["links"], "name", "url", "kind", "host", "spki", "ticket", "address", "user", "invalid")) {
            val name = one.text("name")
            val parsed = ConnectLink.parse(one.text("url"))
            if (one.flag("invalid")) {
                assertNull(parsed, name)
                continue
            }
            val link = assertNotNull(parsed, name)
            when (one.text("kind")) {
                "peer" -> {
                    assertEquals(ConnectLink.Peer(one.text("host"), one.text("spki"), one.text("ticket")), link, name)
                    assertEquals(link, ConnectLink.parse(link.urlString), name)
                }
                "webdav" -> {
                    assertEquals(ConnectLink.WebDAV(one.text("address"), one.text("user")), link, name)
                    assertEquals(link, ConnectLink.parse(link.urlString), name)
                }
                else -> error("未知 kind: ${one.text("kind")}")
            }
        }

        for (one in each(raw["qr"], "text", "version", "size", "sha256", "first", "last")) {
            val qr = QrCode.encode(one.text("text"))
            assertEquals(one.number("version").toInt(), qr.version)
            assertEquals(one.number("size").toInt(), qr.size)
            val lines = qr.lines
            assertEquals(one.text("first"), lines.first())
            assertEquals(one.text("last"), lines.last())
            val digest = Digest.hex(Digest.sha256(lines.joinToString("\n").toByteArray(Charsets.UTF_8)))
            assertEquals(one.text("sha256"), digest)
        }
    }

    fun readonly(raw: Map<String, Any?>) {
        known(raw, "about", "implicit", "baidu", "alipan")
        for (one in each(raw["implicit"], "name", "url", "redirect", "state", "at", "out", "error")) {
            val name = one.text("name")
            val url = one.text("url")
            val redirect = one.text("redirect")
            val state = one.text("state")
            val at = one.number("at")
            val wantErr = one.maybe("error")
            if (wantErr != null) {
                when (wantErr) {
                    "stranger" -> assertNull(Tokens.implicit(url, redirect, state, at, "baidu", "APP"), name)
                    "cancelled" -> {
                        val err = assertFailsWith<Trouble>(name) { Tokens.implicit(url, redirect, state, at, "baidu", "APP") }
                        assertEquals(Trouble.Code.Cancelled, err.code, name)
                    }
                    else -> error("未知错误类型：$wantErr")
                }
            } else {
                val out = known(one["out"], "access", "until")
                val grant = assertNotNull(Tokens.implicit(url, redirect, state, at, "baidu", "APP"), name)
                assertEquals(out.text("access"), grant.inside.access, name)
                assertEquals(out.number("until"), grant.inside.until, name)
                assertNull(grant.inside.refresh, name)
            }
        }

        for (one in each(raw["baidu"], "name", "path", "exchanges", "files", "read", "error")) {
            runBlocking { verifyBaidu(one) }
        }
        for (one in each(raw["alipan"], "name", "drive", "folderId", "exchanges", "files", "read", "error")) {
            runBlocking { verifyAlipan(one) }
        }
    }

    private class ScriptTransport(private val steps: List<Map<String, Any?>>) : Transport {
        private var index = 0
        val isExhausted: Boolean get() = synchronized(this) { index == steps.size }

        override suspend fun send(request: HttpRequest): HttpReply {
            val step = synchronized(this) {
                check(index < steps.size) { "多发了请求：${request.method} ${request.url}" }
                steps[index++]
            }
            assertEquals(step.text("method"), request.method)
            assertEquals(step.text("url"), request.url.toString())
            step.maybe("userAgent")?.let { ua ->
                val got = request.headers["User-Agent"] ?: request.headers["user-agent"]
                assertEquals(ua, got)
            }
            step.maybe("auth")?.let { auth ->
                val got = request.headers["Authorization"] ?: request.headers["authorization"]
                assertEquals(auth, got)
            }
            if (step.flag("noAuth")) {
                assertFalse(request.headers.keys.any { it.equals("authorization", ignoreCase = true) })
                assertFalse("access_token=" in request.url.toString())
            }
            val headers = LinkedHashMap<String, String>()
            (step["headers"] as? Map<*, *>)?.forEach { (k, v) ->
                if (k is String && v is String) headers[k.lowercase(Locale.ROOT)] = v
            }
            val status = step.number("status").toInt()
            val body = step.text("body").toByteArray(Charsets.UTF_8)
            return HttpReply(status, headers, body)
        }
    }

    private suspend fun verifyBaidu(one: Map<String, Any?>) {
        val name = one.text("name")
        val steps = each(one["exchanges"], "method", "url", "status", "headers", "body", "userAgent", "auth", "noAuth")
        val script = ScriptTransport(steps)
        val grant = Grant(Grant.Shape(service = "baidu", app = "APP", access = "T1"))
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Unconfined)
        val remote = BaiduRemote(Place.Origin.Baidu(path = one.text("path"), account = "1001"), Key(grant.secret, SignIn(script), scope), script)

        val wantErr = one.maybe("error")
        if (wantErr != null) {
            val err = assertFailsWith<Trouble>(name) { remote.list() }
            assertEquals(wantErr.lowercase(Locale.ROOT), err.code.name.lowercase(Locale.ROOT), name)
            assertTrue(script.isExhausted, name)
            return
        }

        val listing = remote.list()
        assertTrue(listing.isWhole, name)
        val expectedFiles = each(one["files"], "path", "size", "tag")
        assertEquals(expectedFiles.size, listing.files.size, name)
        for ((got, want) in listing.files.zip(expectedFiles)) {
            assertEquals(want.text("path"), got.path, name)
            assertEquals(want.number("size"), got.version.size, name)
            assertEquals(want.text("tag"), got.version.tag, name)
        }
        assertTrue(script.isExhausted, name)

        if (one["read"] != null) {
            val readPart = known(one["read"], "path", "tag", "exchanges", "text")
            val readSteps = each(readPart["exchanges"], "method", "url", "status", "headers", "body", "userAgent", "auth", "noAuth")
            val readScript = ScriptTransport(readSteps)
            val readRemote = BaiduRemote(
                Place.Origin.Baidu(path = one.text("path"), account = "1001"),
                Key(grant.secret, SignIn(readScript), scope),
                readScript,
            )
            val (data, _) = readRemote.read(readPart.text("path"), RemoteVersion(tag = readPart.text("tag"), isSettled = true))
            assertEquals(readPart.text("text"), String(data, Charsets.UTF_8), name)
            assertTrue(readScript.isExhausted, name)
        }

        val refused = assertFailsWith<Refused.No>(name) {
            remote.write("x".toByteArray(), "a.md", null, RemoteTraits())
        }
        assertEquals(Trouble.Code.ReadOnly, refused.trouble.code, name)
    }

    private suspend fun verifyAlipan(one: Map<String, Any?>) {
        val name = one.text("name")
        val steps = each(one["exchanges"], "method", "url", "status", "headers", "body", "userAgent", "auth", "noAuth")
        val script = ScriptTransport(steps)
        val grant = Grant(Grant.Shape(service = "alipan", app = "APP", access = "T1"))
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.Unconfined)
        val origin = Place.Origin.Alipan(id = one.text("folderId"), path = "/读书", drive = one.text("drive"))
        val remote = AlipanRemote(origin, Key(grant.secret, SignIn(script), scope), script)

        val wantErr = one.maybe("error")
        if (wantErr != null) {
            val err = assertFailsWith<Trouble>(name) { remote.list() }
            assertEquals(wantErr.lowercase(Locale.ROOT), err.code.name.lowercase(Locale.ROOT), name)
            assertTrue(script.isExhausted, name)
            return
        }

        val listing = remote.list()
        assertTrue(listing.isWhole, name)
        val expectedFiles = each(one["files"], "path", "size", "tag")
        assertEquals(expectedFiles.size, listing.files.size, name)
        for ((got, want) in listing.files.zip(expectedFiles)) {
            assertEquals(want.text("path"), got.path, name)
            assertEquals(want.number("size"), got.version.size, name)
            assertEquals(want.text("tag"), got.version.tag, name)
        }
        assertTrue(script.isExhausted, name)

        if (one["read"] != null) {
            val readPart = known(one["read"], "path", "tag", "exchanges", "text")
            val readSteps = each(readPart["exchanges"], "method", "url", "status", "headers", "body", "userAgent", "auth", "noAuth")
            val readScript = ScriptTransport(readSteps)
            val readRemote = AlipanRemote(origin, Key(grant.secret, SignIn(readScript), scope), readScript)
            val (data, _) = readRemote.read(readPart.text("path"), RemoteVersion(tag = readPart.text("tag"), isSettled = true))
            assertEquals(readPart.text("text"), String(data, Charsets.UTF_8), name)
            assertTrue(readScript.isExhausted, name)
        }

        val refused = assertFailsWith<Refused.No>(name) {
            remote.write("x".toByteArray(), "a.md", null, RemoteTraits())
        }
        assertEquals(Trouble.Code.ReadOnly, refused.trouble.code, name)
    }
}

class PeerAndReadOnlyTest : Bench() {
    @Test
    fun 两台设备双向TLS六位码配对后双向同步并支持移除授权() = test {
        val homeA = scratch()
        val homeB = scratch()
        val libA = FileLibrary(homeA.root.resolve("home"), homeA.root.resolve("files"), "陈的电脑", Secrets(), disks, null, Pace())
        val libB = FileLibrary(homeB.root.resolve("home"), homeB.root.resolve("files"), "陈的安卓", Secrets(), disks, null, Pace())
        try {
            val placeA = libA.addOwn("工作笔记")
            libA.create(placeA.id, "", "提纲", "# 提纲\n\n第一版\n")

            val snap0 = libA.openPeerPairing(placeA.id)
            assertTrue(snap0.isRunning && snap0.port > 0 && snap0.isAcceptingPairing)
            val hostAddr = "127.0.0.1:${snap0.port}"
            var ticket = ""
            snap0.qrLink?.let { qr ->
                val link = assertNotNull(ConnectLink.parse(qr)) as ConnectLink.Peer
                assertEquals(snap0.spki, link.spki)
                ticket = link.ticket
            }

            val pairing = libB.beginPeerPairing(hostAddr, expectedSpki = snap0.spki, ticket = ticket)
            val snap1 = libA.peerHostStatus(placeA.id)
            assertEquals(6, pairing.code.length)
            assertEquals(pairing.code, snap1.pendingCode)
            assertEquals("陈的安卓", snap1.pendingPeerName)

            val sessId = assertNotNull(snap1.pendingSession)
            libA.approvePeerPairing(placeA.id, sessId, matched = true)
            val peerOrigin = assertNotNull(libB.confirmPeerPairing(pairing, matched = true))

            val placeB = libB.addRemote("电脑工作笔记", peerOrigin, "")
            libB.refresh(placeB.id)

            val docsB = libB.docs().filter { it.place == placeB.id }
            assertEquals(1, docsB.size)
            val openedB = libB.open(docsB.single().id)
            assertTrue("第一版" in openedB.text)

            // 手机端改写并新增一篇，双向传回正本端
            libB.save(docsB.single().id, "# 提纲\n\n第一版\n安卓补充\n", openedB.version)
            libB.create(placeB.id, "子目录", "灵感", "# 灵感\n\n随时记\n")
            libB.refresh(placeB.id)
            libA.refresh(placeA.id)

            val docsA = libA.docs().filter { it.place == placeA.id }
            assertEquals(2, docsA.size)
            val outlineA = assertNotNull(docsA.firstOrNull { it.path == "提纲.md" })
            assertTrue("安卓补充" in libA.open(outlineA.id).text)
            assertTrue(docsA.any { it.path == "子目录/灵感.md" })

            // 移除配对设备后，另一端立即被拒（403 -> NoPermission）
            val snap2 = libA.peerHostStatus(placeA.id)
            val pairedSpki = assertNotNull(snap2.peers.firstOrNull()?.spki)
            libA.removePairedPeer(pairedSpki, placeA.id)
            val err = assertFailsWith<Trouble> { libB.refresh(placeB.id) }
            assertEquals(Trouble.Code.NoPermission, err.code)
        } finally {
            libB.close()
            libA.close()
        }
    }

    @Test
    fun 未打开配对页拒绝配对且连续三次不一致冷却一分钟() = test {
        val homeA = scratch()
        val homeB = scratch()
        val libA = FileLibrary(homeA.root.resolve("home"), homeA.root.resolve("files"), "电脑A", Secrets(), disks, null, Pace())
        val libB = FileLibrary(homeB.root.resolve("home"), homeB.root.resolve("files"), "手机B", Secrets(), disks, null, Pace())
        try {
            val placeA = libA.addOwn("笔记")
            val running = libA.startPeerHost(placeA.id)
            val hostAddr = "127.0.0.1:${running.port}"

            val closedErr = assertFailsWith<Trouble> { libB.beginPeerPairing(hostAddr) }
            assertEquals(Trouble.Code.NoPermission, closedErr.code)

            repeat(3) {
                libA.openPeerPairing(placeA.id)
                val s = libB.beginPeerPairing(hostAddr)
                assertNull(libB.confirmPeerPairing(s, matched = false))
            }

            val cool = libA.peerHostStatus(placeA.id)
            assertTrue(cool.cooldownSeconds > 0)
            val busyErr = assertFailsWith<Trouble> { libB.beginPeerPairing(hostAddr) }
            assertEquals(Trouble.Code.Busy, busyErr.code)
        } finally {
            libB.close()
            libA.close()
        }
    }

    @Test
    fun 百度与阿里云盘来源强制只读不可改写() = test {
        val home = scratch()
        val fakeBaidu = Transport { req ->
            when {
                "method=uinfo" in req.url.toString() -> HttpReply(
                    200,
                    mapOf("content-type" to "application/json"),
                    "{\"errno\":0,\"uk\":8899,\"baidu_name\":\"chen\"}".toByteArray(),
                )
                "method=listall" in req.url.toString() -> HttpReply(
                    200,
                    mapOf("content-type" to "application/json"),
                    "{\"errno\":0,\"has_more\":0,\"list\":[{\"fs_id\":55,\"path\":\"/笔记/读我.md\",\"server_filename\":\"读我.md\",\"isdir\":0,\"size\":10,\"md5\":\"ab\",\"server_mtime\":1700000000}]}".toByteArray(),
                )
                "method=list" in req.url.toString() -> HttpReply(
                    200,
                    mapOf("content-type" to "application/json"),
                    "{\"errno\":0,\"list\":[]}".toByteArray(),
                )
                "method=filemetas" in req.url.toString() -> HttpReply(
                    200,
                    mapOf("content-type" to "application/json"),
                    "{\"errno\":0,\"list\":[{\"fs_id\":55,\"size\":10,\"md5\":\"ab\",\"server_mtime\":1700000000,\"dlink\":\"https://d.pcs.baidu.com/file/55\"}]}".toByteArray(),
                )
                req.url.host == "d.pcs.baidu.com" -> HttpReply(200, emptyMap(), "# 只读内容\n".toByteArray())
                else -> HttpReply(404, emptyMap())
            }
        }
        val secrets = Secrets()
        val lib = library(home.root, secrets = secrets, transport = fakeBaidu)
        val grant = Grant(Grant.Shape(service = "baidu", app = "APP", access = "TOK"))
        val place = lib.addRemote("百度资料", Place.Origin.Baidu(path = "/笔记"), grant.secret)
        assertTrue(place.isReadOnly)
        assertEquals(Direction.Receive, place.habits.direction)

        lib.refresh(place.id)
        val docs = lib.docs().filter { it.place == place.id }
        assertEquals(1, docs.size)
        assertFalse(lib.isWritable(docs.single().id))

        assertEquals(Trouble.Code.ReadOnly, assertFailsWith<Trouble> { lib.setReadOnly(place.id, false) }.code)
        assertEquals(Trouble.Code.ReadOnly, assertFailsWith<Trouble> { lib.setHabits(place.id, Habits(direction = Direction.Both)) }.code)
        assertEquals(Trouble.Code.ReadOnly, assertFailsWith<Trouble> { lib.create(place.id, "", "新篇", "不该写入") }.code)
    }
}
