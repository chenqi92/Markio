package com.welape.markio.library

import com.welape.markio.library.drives.CloudJson
import com.welape.markio.library.drives.percentEncodeAll
import com.welape.markio.library.drives.percentExact
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.Services
import com.welape.markio.library.signin.SignIn
import com.welape.markio.text.canon
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest.BodyPublishers
import java.net.http.HttpResponse.BodyHandlers
import java.util.Locale
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import org.json.JSONArray
import org.json.JSONObject

/** 假的 OneDrive、Dropbox（`sync/fake`）。只把说好的那几个网址接到本地假服务上面，回来的地址换回去：Core 里用的一直是真的网址，一个请求都不会出去。 */
internal class FakeCloud(
    val isOne: Boolean,
    isWork: Boolean = false,
    isMute: Boolean = false,
    isBusy: Boolean = false,
    more: String = "",
) : FakeServer(), AutoCloseable {
    private val isOffice = "host=" in more
    private val home: String
    private val web = Web(timeout = 60)
    private val rawClient = HttpClient.newHttpClient()
    private val gate = Any()
    private val texts = HashMap<String, String>()
    private val recordedWrong = ArrayList<String>()
    var clerk: ((String) -> HttpReply)? = null
    var token = "T1"
    var folder = ""
        private set
    var other = ""
        private set

    init {
        val query = "kind=${if (isOne) "onedrive" else "dropbox"}${if (isWork) "&work=1" else ""}${if (isMute) "&mute=1" else ""}${if (isBusy) "&busy=1" else ""}${if (more.isEmpty()) "" else "&$more"}"
        val made = JSONObject(FakeHost.post("${FakeHost.at}/new?$query"))
        home = made.getString("at")
        if (isOne) {
            folder = makeFolder("", "笔记", isInside = false)
            other = makeFolder("", "别的", isInside = false)
            raw("PUT", "/v1.0/me/drive/items/$other:/${percentEncodeAll("无关.md")}:/content", "无关".toByteArray())
        } else {
            rawJson("POST", "/2/files/create_folder_v2", mapOf("path" to "/笔记"))
            rawJson("POST", "/2/files/create_folder_v2", mapOf("path" to "/笔记本"))
            load("/笔记本/无关.md", "无关".toByteArray())
        }
    }

    override fun close() = web.close()

    val origin: Place.Origin
        get() = if (isOne) Place.Origin.OneDrive(folder, "笔记") else Place.Origin.Dropbox("/笔记", "小陈")

    val serviceId: String get() = if (isOne) "onedrive" else "dropbox"

    val secret: String
        get() = Grant(Grant.Shape(serviceId, "APP", "T1", refresh = "R1", account = if (isOne) null else "小陈")).secret

    val wrong: List<String>
        get() = synchronized(gate) {
            try {
                val arr = JSONArray(String(call("GET", "$home/leaks"), Charsets.UTF_8))
                for (i in 0 until arr.length()) recordedWrong.add(arr.getString(i))
            } catch (_: Exception) {
            }
            recordedWrong.toList()
        }

    override fun remote(over: Transport): Remote =
        origin.remote(Key(secret, SignIn(over), CoroutineScope(Dispatchers.Default)), over)!!

    override fun isList(request: HttpRequest): Boolean =
        if (isOne) request.url.encodedPath.endsWith("/root/delta")
        else "/list_folder" in request.url.encodedPath && request.url.host.startsWith("api")

    override suspend fun send(request: HttpRequest): HttpReply = when (val fault = note(request)) {
        null -> pass(request)
        Fault.Lost, Fault.Cut -> throw broken()
        Fault.Silent -> throw silent()
        Fault.ReplyLost -> {
            pass(request)
            throw broken()
        }
        Fault.Login -> login
        Fault.HalfList -> pass(request).let { HttpReply(it.status, it.headers, it.body.copyOf(it.body.size / 2)) }
        Fault.EmptyList -> empty(request)
        is Fault.Status -> HttpReply(fault.code)
        is Fault.Slow -> HttpReply(fault.code, mapOf("retry-after" to "${fault.seconds}"))
    }

    private fun empty(request: HttpRequest): HttpReply {
        val body = if (isOne) {
            val link = if (!request.url.encodedQuery.isNullOrEmpty()) request.url.toString() else "${request.url}?token=0"
            "{\"value\":[],\"@odata.deltaLink\":${CloudJson.quote(link)}}"
        } else {
            val cursor = request.body?.let { CloudJson.maybe(it)?.text("cursor") } ?: "0|1|/笔记"
            "{\"entries\":[],\"cursor\":${CloudJson.quote(cursor)},\"has_more\":false}"
        }
        return HttpReply(200, body = body.toByteArray(Charsets.UTF_8))
    }

    private suspend fun pass(request: HttpRequest): HttpReply {
        val hostPrefix = "${request.url.scheme}://${request.url.host}"
        val auth = request.header("authorization")
        val isToken = request.url.toString() == Services.find(serviceId)?.token
        val path = request.url.encodedPath
        if (!isToken && "/oauth2/" in path && path.endsWith("/token")) {
            synchronized(gate) { recordedWrong.add("续期令牌送错了地方：${request.url}") }
            return HttpReply(404)
        }
        if (isToken && !isOffice) {
            val handler = synchronized(gate) { clerk } ?: error("没想到会来换令牌")
            return handler(String(request.bytes, Charsets.UTF_8))
        }
        val door = doors[hostPrefix] ?: error("去了没说好的地方：${request.url}")
        val headers = LinkedHashMap(request.headers)
        val expectedToken = synchronized(gate) { token }
        if (!isOffice && auth != null) {
            headers.keys.toList().forEach { if (it.equals("authorization", ignoreCase = true)) headers.remove(it) }
            headers["Authorization"] = if (auth == "Bearer $expectedToken") "Bearer T1" else "Bearer 不认"
        }
        val tail = request.url.toString().substring(hostPrefix.length)
        val forwarded = request.with(url = percentExact(home + door + tail)!!, headers = headers)
        return back(web.send(forwarded))
    }

    private fun back(reply: HttpReply): HttpReply {
        if (!isOne) return reply
        fun real(text: String): String = text
            .replace("$home/up/", "$LIFT/up/")
            .replace("$home/down/", "$FETCH/down/")
            .replace("$home/site/", "$SITE/")
            .replace(home, GRAPH)
        val headers = LinkedHashMap<String, String>()
        for ((k, v) in reply.headers) headers[k.lowercase(Locale.ROOT)] = real(v)
        if (headers["content-type"]?.lowercase(Locale.ROOT)?.startsWith("application/json") != true) {
            return HttpReply(reply.status, headers, reply.body)
        }
        headers.remove("content-length")
        val replaced = real(String(reply.body, Charsets.UTF_8))
        return HttpReply(reply.status, headers, replaced.toByteArray(Charsets.UTF_8))
    }

    // 绕过 Core，当成别的程序、别的人

    private fun call(method: String, urlText: String, body: ByteArray? = null, headers: Map<String, String> = emptyMap(), isMissingFine: Boolean = false): ByteArray {
        val builder = java.net.http.HttpRequest.newBuilder(URI(urlText))
            .header("Authorization", "Bearer T1")
        for ((k, v) in headers) builder.header(k, v)
        if (method == "GET" || method == "DELETE") {
            builder.method(method, BodyPublishers.noBody())
        } else {
            builder.method(method, BodyPublishers.ofByteArray(body ?: ByteArray(0)))
        }
        val reply = rawClient.send(builder.build(), BodyHandlers.ofByteArray())
        if (reply.statusCode() in 200..299) return reply.body()
        if (isMissingFine) return ByteArray(0)
        error("$method $urlText -> ${reply.statusCode()} ${String(reply.body(), Charsets.UTF_8)}")
    }

    private fun raw(method: String, path: String, body: ByteArray? = null): CloudJson? {
        val data = call(method, home + path, body)
        return if (data.isEmpty()) null else CloudJson.read(data)
    }

    private fun rawJson(method: String, path: String, obj: Map<String, Any?>): CloudJson? {
        val body = JSONObject(obj).toString().toByteArray(Charsets.UTF_8)
        val data = call(method, home + path, body, mapOf("Content-Type" to "application/json"))
        return if (data.isEmpty()) null else CloudJson.read(data)
    }

    private fun load(path: String, body: ByteArray, mode: String = "overwrite") {
        call(
            "POST",
            "$home/2/files/upload",
            body,
            mapOf(
                "Content-Type" to "application/octet-stream",
                "Dropbox-API-Arg" to "{\"path\":${CloudJson.quote(path, isPlain = true)},\"mode\":\"$mode\"}",
            ),
        )
    }

    private fun item(path: String, root: String? = null): CloudJson? {
        var currentId = root ?: folder
        var last: CloudJson? = null
        val parts = if (path.isEmpty()) emptyList() else path.split('/').filter { it.isNotEmpty() }
        if (parts.isEmpty()) {
            val data = call("GET", "$home/v1.0/me/drive/items/$currentId", isMissingFine = true)
            return if (data.isEmpty()) null else CloudJson.maybe(data)
        }
        for (name in parts) {
            val data = call("GET", "$home/v1.0/me/drive/items/$currentId:/${percentEncodeAll(name)}", isMissingFine = true)
            val node = if (data.isEmpty()) null else CloudJson.maybe(data)
            val id = node?.text("id") ?: return null
            currentId = id
            last = node
        }
        return last
    }

    fun makeBook(name: String): String =
        rawJson("POST", "/v1.0/me/drive/test/package", mapOf("name" to name, "parentReference" to mapOf("id" to folder)))!!.text("id")!!

    fun idOf(path: String): String = item(path)!!.text("id")!!

    fun makeFolder(parentPath: String, name: String, isInside: Boolean = true): String {
        val up = if (isInside) enter(parentPath) else "root!1"
        return rawJson("POST", "/v1.0/me/drive/items/$up/children", mapOf("name" to name, "folder" to emptyMap<String, Any>()))!!.text("id")!!
    }

    private fun enter(path: String): String =
        if (path.isEmpty()) folder else item(path)?.text("id") ?: makeFolder(Paths.folder(path), Paths.name(path))

    override fun put(text: String, path: String) = put(text.toByteArray(Charsets.UTF_8), path)

    fun put(data: ByteArray, path: String) {
        if (isOne) {
            raw("PUT", "/v1.0/me/drive/items/${enter(Paths.folder(path))}:/${percentEncodeAll(Paths.name(path))}:/content", data)
        } else {
            load("/笔记/$path", data)
        }
    }

    override fun delete(path: String) {
        if (!isOne) {
            rawJson("POST", "/2/files/delete_v2", mapOf("path" to if (path.isEmpty()) "/笔记" else "/笔记/$path"))
        } else {
            val target = if (path.isEmpty()) folder else idOf(path)
            call("DELETE", "$home/v1.0/me/drive/items/$target")
        }
    }

    fun move(from: String, to: String, fromOutside: String? = null, outside: String? = null) {
        if (!isOne) {
            rawJson("POST", "/2/files/move_v2", mapOf("from_path" to "/笔记/$from", "to_path" to "/笔记/$to"))
            return
        }
        val id = item(from, root = fromOutside)!!.text("id")!!
        val parent = outside ?: enter(Paths.folder(to))
        rawJson("PATCH", "/v1.0/me/drive/items/$id", mapOf("name" to Paths.name(to), "parentReference" to mapOf("id" to parent)))
    }

    fun putOutside(subFolder: String, name: String, text: String): String {
        val id = item(subFolder, root = other)?.text("id")
            ?: rawJson("POST", "/v1.0/me/drive/items/$other/children", mapOf("name" to subFolder, "folder" to emptyMap<String, Any>()))!!.text("id")!!
        raw("PUT", "/v1.0/me/drive/items/$id:/${percentEncodeAll(name)}:/content", text.toByteArray(Charsets.UTF_8))
        return id
    }

    fun lag(times: Int) {
        call("POST", "$home/lag?times=$times")
    }

    fun bump() {
        call("POST", "$home/v1.0/me/drive/test/bump")
    }

    private fun inside(id: String): List<CloudJson> {
        val all = ArrayList<CloudJson>()
        var next: String? = "$home/v1.0/me/drive/items/$id/children"
        while (next != null) {
            val page = CloudJson.read(call("GET", next))
            all.addAll(page.list("value"))
            next = page.text("@odata.nextLink")
        }
        return all
    }

    private fun listed(kind: String): List<CloudJson> {
        val found = LinkedHashMap<String, CloudJson>()
        var page = rawJson("POST", "/2/files/list_folder", mapOf("path" to "/笔记", "recursive" to true))!!
        while (true) {
            for (entry in page.list("entries")) {
                if (entry.text(".tag") == kind) found[entry.text("path_lower")!!] = entry
            }
            if (page.flag("has_more") != true) return found.values.toList()
            page = rawJson("POST", "/2/files/list_folder/continue", mapOf("cursor" to page.text("cursor")!!))!!
        }
    }

    private fun everything(): List<Triple<String, String, () -> ByteArray>> {
        val out = ArrayList<Triple<String, String, () -> ByteArray>>()
        if (isOne) {
            val queue = ArrayList<Pair<String, String>>().apply { add(folder to "") }
            var head = 0
            while (head < queue.size) {
                val (curId, curPath) = queue[head++]
                for (one in inside(curId)) {
                    val id = one.text("id")!!
                    val path = Paths.join(curPath, one.text("name")!!)
                    if (one.get("folder") != null || one.get("package") != null) {
                        queue.add(id to path)
                    } else if (one.get("file") != null) {
                        val tag = "$id ${one.text("cTag") ?: one.text("eTag").orEmpty()}"
                        out.add(Triple(path, tag) { call("GET", "$home/v1.0/me/drive/test/data/$id") })
                    }
                }
            }
            return out
        }
        for (one in listed("file")) {
            val full = one.text("path_display")!!
            val rel = full.substring("/笔记/".length)
            val rev = one.text("rev").orEmpty()
            out.add(
                Triple(rel, rev) {
                    call("POST", "$home/2/files/download", headers = mapOf("Dropbox-API-Arg" to "{\"path\":${CloudJson.quote(full, isPlain = true)}}"))
                },
            )
        }
        return out
    }

    override val all: Map<String, String>
        get() {
            val out = LinkedHashMap<String, String>()
            for ((path, tag, read) in everything()) {
                if (Skipped.hidesPath(path)) continue
                val norm = path.canon()
                if (norm in out) {
                    out[norm] = "两个名字看起来一样"
                } else {
                    out[norm] = synchronized(gate) { texts.getOrPut(tag) { String(read(), Charsets.UTF_8) } }
                }
            }
            return out
        }

    val files: Map<String, ByteArray>
        get() = everything().filter { !Skipped.hidesPath(it.first) }.associate { it.first.canon() to it.third() }

    val leftovers: List<String>
        get() = everything().map { it.first }.filter { Skipped.hidesPath(it) }

    companion object {
        const val HOST = "chen-my.sharepoint.com"
        private const val GRAPH = "https://graph.microsoft.com"
        private const val LIFT = "https://up.example"
        private const val FETCH = "https://down.example"
        private const val SITE = "https://$HOST"
        private const val OFFICE = "https://login.microsoftonline.com"

        private val doors = mapOf(
            GRAPH to "",
            LIFT to "",
            FETCH to "",
            OFFICE to "",
            SITE to "/site",
            "https://api.dropboxapi.com" to "/api",
            "https://content.dropboxapi.com" to "/content",
            "https://notify.dropboxapi.com" to "/notify",
        )

        fun isRead(request: HttpRequest): Boolean {
            val path = request.url.encodedPath
            return path.startsWith("/down/") || "/test/content/" in path || path.endsWith("/files/download")
        }

        fun isWrite(request: HttpRequest): Boolean {
            val path = request.url.encodedPath
            return request.method == "PUT" || path.endsWith("/files/upload") || "/upload_session/" in path
        }

        fun isRemoval(request: HttpRequest): Boolean =
            request.method == "DELETE" || request.url.encodedPath.endsWith("/files/delete_v2")

        fun isMove(request: HttpRequest): Boolean =
            request.method == "PATCH" || request.url.encodedPath.endsWith("/files/move_v2")
    }
}

internal fun noise(count: Int, seed: Long = 1L): ByteArray {
    var x = if (seed == 0L) 1L else seed
    return ByteArray(count) {
        x = x xor (x shl 13)
        x = x xor (x ushr 7)
        x = x xor (x shl 17)
        (x and 0xff).toByte()
    }
}

internal fun fine(report: Engine.Report) {
    assertNull(report.stopped, "同步半路停了：${report.stopped}")
    assertEquals(emptyMap(), report.troubles)
    assertEquals(emptyList(), report.held)
    assertEquals(emptyList(), report.clashes)
}

internal suspend fun Rig.fine(remote: Remote? = null, over: Transport = server) = fine(sync(remote, over))

internal fun Bench.cloud(
    isOne: Boolean,
    isWork: Boolean = false,
    isMute: Boolean = false,
    isBusy: Boolean = false,
    more: String = "",
) = FakeCloud(isOne, isWork, isMute, isBusy, more).also { closeLater { it.close() } }

internal suspend fun Bench.fiveCloud(isOne: Boolean): Triple<FakeCloud, Rig, Rig> {
    val server = cloud(isOne)
    val one = Rig(this, server)
    val two = Rig(this, server, name = "手机")
    one.put((0 until 5).associate { "$it.md" to words(it * 10 until it * 10 + 6) })
    one.fine()
    two.fine()
    server.forgetRequests()
    return Triple(server, one, two)
}

internal fun sameCloud(server: FakeCloud, vararg devices: Rig) {
    val remoteAll = server.all
    for (device in devices) {
        val localAll = device.disk.all().entries.associate { it.key.canon() to it.value }
        assertEquals(remoteAll, localAll)
    }
    assertTrue(server.wrong.isEmpty(), "令牌泄露或送错：${server.wrong}")
    assertTrue(server.leftovers.isEmpty(), "留下了临时文件：${server.leftovers}")
}
