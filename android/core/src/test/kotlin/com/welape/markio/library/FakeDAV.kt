package com.welape.markio.library

import java.time.Instant
import java.util.Base64
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import kotlinx.coroutines.yield

/** 进程里的 WebDAV 服务器。脾气可以调：认不认版本条件、给不给标记、能不能换名字。 */
internal class FakeDAV(var manner: Manner = Manner(), private val now: () -> Instant = Instant::now) : FakeServer() {
    data class Manner(
        val tag: ((Int) -> String?)? = { "\"v$it\"" },
        val guardsPut: Boolean = true,
        val guardsDelete: Boolean = true,
        val guardsMove: Boolean = true,
        val canMove: Boolean = true,
        val honorsOverwrite: Boolean = true,
        /** 直接往原来的文件里写，断了就剩前半截。 */
        val tears: Boolean = false,
        val tellsTag: Boolean = true,
        /** 对着条件一律说不行。 */
        val hatesConditions: Boolean = false,
        val isAbsolute: Boolean = false,
        val prefix: String = "/dav/笔记",
    )

    private class File(val data: ByteArray, val version: Int, val modified: Instant)

    private val stored = HashMap<String, File>()
    private val folders = hashSetOf("")
    private var next = 0
    var password = "密码"

    override val all: Map<String, String>
        get() = synchronized(this) { stored.filterKeys { !Paths.name(it).startsWith(".") }.mapValues { String(it.value.data) } }

    val leftovers: List<String> get() = synchronized(this) { stored.keys.filter { Paths.name(it).startsWith(".") } }

    override fun remote(over: Transport) = remote(over, width = 1)

    fun remote(over: Transport = this, width: Int = 4, address: HttpUrl = ADDRESS) = WebDAV(address, "小陈", "密码", over, width)

    override fun isList(request: HttpRequest) = request.method == "PROPFIND"

    override fun put(text: String, path: String) = put(text.toByteArray(), path)

    fun put(data: ByteArray, path: String, modified: Instant = now()): Unit = synchronized(this) {
        next += 1
        stored[path] = File(data, next, modified)
        var folder = Paths.folder(path)
        while (folder.isNotEmpty()) {
            folders.add(folder)
            folder = Paths.folder(folder)
        }
    }

    override fun delete(path: String): Unit = synchronized(this) { stored.remove(path) }

    // 接请求

    override suspend fun send(request: HttpRequest): HttpReply {
        val fault = note(request)
        yield()
        return synchronized(this) { answer(request, fault) }
    }

    private fun answer(request: HttpRequest, fault: Fault?): HttpReply = when (fault) {
        null -> answer(request)
        Fault.Lost -> throw broken()
        Fault.Silent -> throw silent()
        Fault.Login -> login
        is Fault.Status -> HttpReply(fault.code)
        is Fault.Slow -> HttpReply(fault.code, mapOf("retry-after" to "${fault.seconds}"))
        Fault.HalfList -> answer(request).let { if (isList(request)) HttpReply(it.status, it.headers, it.body.copyOf(it.body.size * 2 / 3)) else it }
        Fault.EmptyList -> {
            val path = path(request.url)
            if (!isList(request) || request.headers["Depth"] != "1") answer(request)
            else if (path !in folders) reply(404) else list(listOf(entry(path!!, null)))
        }
        Fault.ReplyLost, Fault.Cut -> {
            if (fault == Fault.Cut && request.method == "PUT") tear(request) else answer(request)
            throw broken()
        }
    }

    private fun tear(request: HttpRequest) {
        val path = path(request.url) ?: return
        val body = request.body ?: return
        if ((manner.tears || Tree.DRAFT in path) && allows(request, path)) put(body.copyOf(body.size / 2), path)
    }

    private fun path(url: HttpUrl): String? {
        val whole = decodedPlace(url.encodedPath)?.removeSuffix("/") ?: return null
        return if (whole == manner.prefix) "" else if (whole.startsWith(manner.prefix + "/")) whole.drop(manner.prefix.length + 1) else null
    }

    private fun tag(path: String): String? = stored[path]?.let { manner.tag?.invoke(it.version) }

    private fun reply(status: Int, headers: Map<String, String?> = emptyMap(), body: ByteArray = ByteArray(0)): HttpReply {
        val all = HashMap<String, String>()
        for ((name, value) in headers) if (value != null) all[name] = value
        all["date"] = HttpDate.write(now())
        all["content-length"] = "${body.size}"
        return HttpReply(status, all, body)
    }

    private fun allows(request: HttpRequest, path: String): Boolean {
        val guarded = request.method == "PUT" && manner.guardsPut || request.method == "DELETE" && manner.guardsDelete
        val wanted = request.headers["If-Match"]
        val isNew = request.headers["If-None-Match"] != null
        if ((wanted != null || isNew) && manner.hatesConditions) return false
        if (wanted != null && guarded && (path !in stored || tag(path) != wanted || wanted.startsWith("W/"))) return false
        return !(isNew && guarded && path in stored)
    }

    private fun answer(request: HttpRequest): HttpReply {
        if (request.headers["Authorization"] != basic("小陈", password)) return reply(401, mapOf("www-authenticate" to "Basic realm=\"nas\""))
        val path = path(request.url) ?: return reply(404)
        return when (request.method) {
            "PROPFIND" -> propfind(path, request.headers["Depth"] ?: "1")
            "GET" -> stored[path]?.let { reply(200, mapOf("last-modified" to HttpDate.write(it.modified), "etag" to tag(path)), it.data) } ?: reply(404)
            "PUT" -> {
                if (Paths.folder(path) !in folders) return reply(409)
                if (!allows(request, path)) return reply(412)
                val isNew = path !in stored
                put(request.body ?: ByteArray(0), path)
                reply(if (isNew) 201 else 204, if (manner.tellsTag) mapOf("etag" to tag(path)) else emptyMap())
            }
            "DELETE" -> {
                if (path !in stored && path !in folders) return reply(404)
                if (!allows(request, path)) return reply(412)
                stored.keys.removeAll { it == path || it.startsWith("$path/") }
                reply(204)
            }
            "MKCOL" -> if (Paths.folder(path) !in folders) reply(409) else if (folders.add(path)) reply(201) else reply(405)
            "MOVE" -> move(path, request)
            else -> reply(405)
        }
    }

    private fun move(from: String, request: HttpRequest): HttpReply {
        if (!manner.canMove) return reply(501)
        val file = stored[from] ?: return reply(404)
        val goal = request.headers["Destination"]?.toHttpUrlOrNull()?.let(::path) ?: return reply(502)
        request.headers["If"]?.let { condition ->
            if (manner.hatesConditions || manner.guardsMove && "([${tag(goal) ?: "没有"}])" !in condition) return reply(412)
        }
        if (goal in stored && request.headers["Overwrite"] == "F" && manner.honorsOverwrite) return reply(412)
        val isNew = goal !in stored
        stored.remove(from)
        put(file.data, goal)
        return reply(if (isNew) 201 else 204)
    }

    private fun propfind(path: String, depth: String): HttpReply {
        stored[path]?.let { return list(listOf(entry(path, it))) }
        if (path !in folders) return reply(404)
        val out = arrayListOf(entry(path, null))
        if (depth == "1") {
            folders.filter { it.isNotEmpty() && Paths.folder(it) == path }.sorted().mapTo(out) { entry(it, null) }
            stored.keys.filter { Paths.folder(it) == path }.sorted().mapTo(out) { entry(it, stored[it]) }
        }
        return list(out)
    }

    private fun list(entries: List<String>): HttpReply {
        val xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<D:multistatus xmlns:D=\"DAV:\">${entries.joinToString("")}</D:multistatus>"
        return reply(207, mapOf("content-type" to "application/xml"), xml.toByteArray())
    }

    /** 没有文件的就是文件夹。 */
    private fun entry(path: String, file: File?): String {
        val href = (if (manner.isAbsolute) "https://nas.example" else "") + encoded(manner.prefix + "/" + path + if (file == null && path.isNotEmpty()) "/" else "")
        val name = "<D:href>${href.replace("&", "&amp;")}</D:href>"
        val about = if (file == null) "<D:resourcetype><D:collection/></D:resourcetype>" else {
            val tag = tag(path)?.let { "<D:getetag>${it.replace("\"", "&quot;")}</D:getetag>" }.orEmpty()
            "<D:resourcetype/><D:getcontentlength>${file.data.size}</D:getcontentlength><D:getlastmodified>${HttpDate.write(file.modified)}</D:getlastmodified>$tag"
        }
        return "<D:response>$name<D:propstat><D:prop>$about</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>"
    }

    companion object {
        val ADDRESS = "https://nas.example/dav/%E7%AC%94%E8%AE%B0/".toHttpUrl()

        fun basic(user: String, password: String) = "Basic " + Base64.getEncoder().encodeToString("$user:$password".toByteArray())

        /** 哪样版本条件都不认的。 */
        val careless = Manner(guardsPut = false, guardsDelete = false, guardsMove = false)
    }
}
