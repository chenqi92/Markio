package com.welape.markio.library

import java.time.Duration
import java.time.Instant
import java.util.Collections
import java.util.UUID
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl

/**
 * WebDAV：NAS、Nextcloud、坚果云，和各种把网盘转成 WebDAV 的工具。
 *
 * 这类服务器说的和做的常常不一样，所以只信实测（见 [DavProbe]）和写完以后的核对。
 */
internal class WebDAV(
    address: HttpUrl, user: String, password: String, transport: Transport,
    /** 列目录时同时问几个文件夹。 */
    private val width: Int = 4,
) : Remote {
    private val home = "$address".let { if (it.endsWith("/")) it else "$it/" }
    override val identity = "webdav|$home|$user"
    private val login = Login(user, password, sendsBasic = address.isHttps)
    private val server = Server(address, transport, login::sign)

    /** 确定有的文件夹，写新文件时不用再建。 */
    private val folders: MutableSet<String> = Collections.synchronizedSet(HashSet())

    // 请求

    fun url(path: String, isFolder: Boolean = false): HttpUrl = (home + encoded(path) + if (isFolder && path.isNotEmpty()) "/" else "").toHttpUrl()

    suspend fun send(method: String, url: HttpUrl, headers: Map<String, String> = emptyMap(), body: ByteArray? = null): HttpReply {
        val request = HttpRequest(method, url, headers, body)
        val reply = server.send(request)
        return if (login.learn(reply)) server.send(request) else reply
    }

    private suspend fun ask(url: HttpUrl, depth: Int): HttpReply =
        send("PROPFIND", url, mapOf("Depth" to "$depth", "Content-Type" to "application/xml; charset=utf-8"), DavXML.ask)

    // 看

    /** 一层一层地问，几个文件夹同时问。哪一个没问清楚就记下哪一个，其余照常。 */
    override suspend fun list(): RemoteListing = DavList(this, width).run()

    /** 一个文件夹里看到的。 */
    class Level {
        val files = ArrayList<RemoteFile>()
        val folders = ArrayList<String>()

        /** 说不清的，和原因。 */
        val unclear = HashMap<String, String>()
    }

    suspend fun level(folder: String): Level {
        val doing = if (folder.isEmpty()) "打开这个地址" else "打开文件夹“$folder”"
        val reply = ask(url(folder, isFolder = true), depth = 1)
        // 200 多半是登录页，或者根本不是 WebDAV。
        if (reply.status != 207) throw if (reply.isDone) bad("$doing：对面不是 WebDAV，看看地址对不对") else reply.refusal(doing)
        val all = (DavXML.read(reply.body) ?: throw bad("$doing：服务器的回应不完整")).map { it to parts(it.href) }
        // 自己那一条最短。前面有代理的，路径开头可能和我们问的不一样，只看最后一级。
        val (self, own) = all.minBy { it.second.size }
        if (folder.isNotEmpty() && !isSamePlace(own.lastOrNull(), Paths.name(folder)) || !self.isFolder && all.size <= 1) {
            throw bad("$doing：服务器列出来的不是这个文件夹")
        }
        folders.add(folder)
        val out = Level()
        for ((entry, parts) in all) {
            if (parts.size != own.size + 1 || parts.subList(0, own.size) != own) continue
            val name = parts.last()
            if (name.startsWith(".") || '/' in name) continue
            val path = Paths.join(folder, name)
            when {
                !isSound(name) -> out.unclear[path] = "“$name”这个名字放不进文件夹"
                entry.status !in 200..299 -> out.unclear[path] = "服务器没说清楚（${entry.status}）"
                entry.isFolder -> out.folders.add(path)
                else -> out.files.add(RemoteFile(path, version(entry, reply.date)))
            }
        }
        return out
    }

    override suspend fun look(path: String): RemoteVersion? {
        val reply = ask(url(path), depth = 0)
        if (reply.status == 404 || reply.status == 410) return null
        if (reply.status != 207) throw if (reply.isDone) bad("服务器的回应不完整") else reply.refusal("看“$path”")
        val entry = DavXML.read(reply.body)?.first()
        if (entry?.status == 404) return null
        if (entry == null || entry.status !in 200..299) throw bad("服务器的回应不完整")
        // 那里换成了文件夹，绝不能当成文件去删。
        if (entry.isFolder) throw Refused.Changed()
        return version(entry, reply.date)
    }

    /** 读出来的内容和版本一定是同一份：标记对不上时前后各看一眼，中间没变才算。 */
    override suspend fun read(path: String, listed: RemoteVersion?): Remote.Read {
        val doing = "取“$path”"
        val reply = send("GET", url(path))
        if (reply.status != 200 && reply.status != 204) throw if (reply.isDone) bad("$doing：服务器给的不是整个文件") else reply.refusal(doing)
        val promised = if ("content-encoding" in reply.headers) null else reply.headers["content-length"]?.toLongOrNull()
        val size = reply.body.size.toLong()
        val told = version(reply.headers["etag"], size, reply.headers["last-modified"], reply.date)
        fun whole(size: Long?) {
            if (size != null && size >= 0 && size != reply.body.size.toLong()) throw bad("$doing：没有收全，下次再取")
        }
        whole(promised)
        if (listed != null && told.condition != null && told.tag == listed.tag) {
            whole(listed.size)
            return Remote.Read(reply.body, listed)
        }
        val now = look(path) ?: throw Refused.Changed()
        // 大小和目录里说的不一样：没收全，或者刚好有人在写，也可能给的是登录页。
        whole(now.size)
        val isKnown = if (told.tag != null || now.tag != null) told.tag == now.tag else told.modified != null && told.modified == now.modified
        if (!isKnown) {
            // 两处给的写法不一样，只能再取一次，内容和标记都没动才敢信。
            val again = send("GET", url(path))
            if (again.status != reply.status || !again.body.contentEquals(reply.body) || look(path)?.isSame(now) != true) throw Refused.Changed()
        }
        return Remote.Read(reply.body, now)
    }

    // 写

    override suspend fun write(data: ByteArray, path: String, old: RemoteVersion?, traits: RemoteTraits): RemoteVersion {
        val doing = "存“$path”"
        val canSwap = traits.canSwap(old)
        val isGuarded = canSwap || traits.guards(old)
        makeFolder(Paths.folder(path))
        // 紧挨着写才看，中间隔得越久越可能有人插进来。
        if (!isGuarded) check(path, old)
        if (!canSwap && (isGuarded || !traits.canMove)) {
            val condition = if (!isGuarded) emptyMap() else if (old == null) mapOf("If-None-Match" to "*") else mapOf("If-Match" to old.condition.orEmpty())
            val reply = put(data, url(path), condition)
            if (!reply.isDone) throw reply.refusal(doing)
            val told = version(reply.headers["etag"], data.size.toLong(), null, reply.date)
            return if (isGuarded && traits.tellsTag && told.tag != null && told.isSettled) told else confirm(path, data)
        }
        // 先写到旁边，再换上去：断在半路也不会留下半截。
        val draft = url(Paths.join(Paths.folder(path), Tree.DRAFT + UUID.randomUUID()))
        put(data, draft).let { if (!it.isDone) throw it.refusal(doing) }
        try {
            if (!isGuarded) check(path, old)
            val reply = moving(draft, path, isOver = old != null, tag = if (canSwap) old?.condition else null)
            if (!reply.isDone || reply.status == 207) throw reply.refusal(doing)
        } catch (refused: Refused) {
            try {
                send("DELETE", draft)
            } catch (_: Trouble) {
                // 收拾不掉的草稿，不耽误正事。
            }
            throw refused
        }
        return confirm(path, data)
    }

    suspend fun put(data: ByteArray, url: HttpUrl, headers: Map<String, String> = emptyMap()): HttpReply =
        send("PUT", url, mapOf("Content-Type" to "application/octet-stream") + headers, data)

    /** `tag` 是新名字上应该还是哪一版。 */
    suspend fun moving(from: HttpUrl, to: String, isOver: Boolean, tag: String? = null): HttpReply {
        val headers = mapOf("Destination" to "${url(to)}", "Overwrite" to if (isOver) "T" else "F")
        return send("MOVE", from, if (tag == null) headers else headers + ("If" to "<${url(to)}> ([$tag])"))
    }

    /** 对面不管版本的，写之前自己看一眼。 */
    private suspend fun check(path: String, old: RemoteVersion?) {
        if (!isSame(old, look(path))) throw Refused.Changed()
    }

    /** 写完再读一遍，确认在那里的就是我们的，并弄清楚是哪一版。 */
    private suspend fun confirm(path: String, data: ByteArray): RemoteVersion {
        val (now, version) = try {
            read(path, null)
        } catch (_: Trouble) {
            return RemoteVersion.unknown
        } catch (_: Refused) {
            return RemoteVersion.unknown
        }
        if (now.contentEquals(data)) return version
        // 对面说收好了，其实只存了前半截。
        if (now.size < data.size && now.indices.all { now[it] == data[it] }) throw bad("“$path”没有写全，下次再传")
        return RemoteVersion.unknown
    }

    private suspend fun makeFolder(path: String) {
        if (path.isEmpty() || path in folders) return
        makeFolder(Paths.folder(path))
        val reply = send("MKCOL", url(path, isFolder = true))
        // 405 是已经有了。有的服务器对已经有的文件夹也说别的，问一眼才知道。
        val isThere = reply.isDone || reply.status == 405 || ask(url(path, isFolder = true), depth = 0).status == 207
        if (!isThere) throw reply.refusal("新建文件夹“$path”")
        folders.add(path)
    }

    override suspend fun remove(path: String, version: RemoteVersion, traits: RemoteTraits) {
        val tag = if (traits.guardsRemoval) version.condition else null
        if (tag == null) {
            val now = look(path) ?: return
            if (!version.isSame(now)) throw Refused.Changed()
        }
        val reply = send("DELETE", url(path), tag?.let { mapOf("If-Match" to it) }.orEmpty())
        if (reply.status == 404 || reply.status == 410) return
        if (!reply.isDone || reply.status == 207) throw reply.refusal("删“$path”")
    }

    override suspend fun move(from: String, to: String, version: RemoteVersion, traits: RemoteTraits) {
        makeFolder(Paths.folder(to))
        check(from, version)
        if (!traits.guardsNewMove) check(to, null)
        val reply = moving(url(from), to, isOver = false)
        if (!reply.isDone || reply.status == 207) throw reply.refusal("给“$from”换名字")
    }

    override suspend fun probe(isWriting: Boolean): RemoteTraits {
        level("")
        return if (isWriting) DavProbe.run(this) else RemoteTraits()
    }

    private companion object {
        fun bad(text: String) = Trouble(Trouble.Code.BadServer, text)

        fun isSound(name: String) = try {
            Paths.check(name)
            true
        } catch (_: Trouble) {
            false
        }

        fun isSamePlace(one: String?, other: String) = one != null && com.welape.markio.text.isSameText(one, other)

        fun version(entry: DavXML.Entry, seen: Instant) = version(entry.tag, entry.size ?: -1, entry.modified, seen)

        fun version(tag: String?, size: Long, modified: String?, seen: Instant): RemoteVersion {
            val isWeak = tag?.startsWith("W/") == true
            val date = modified?.let(HttpDate::read)
            val bare = RemoteVersion(if (isWeak) tag?.drop(2) else tag, isWeak, size, date)
            val isOld = size >= 0 && date != null && Duration.between(date, seen).seconds > 10
            return bare.copy(isSettled = bare.condition != null || isOld)
        }

        /** 网址里的路径拆成一级一级的名字。`%2F` 是名字里的斜杠，要先拆再解码；没编码的 `%` 原样留着。 */
        fun parts(href: String): List<String> {
            val path = if ("://" in href) href.substringAfter("://").let { if ('/' in it) it.substring(it.indexOf('/')) else "" } else href
            return path.split('/').filter { it.isNotEmpty() }.map { decodedPlace(it) ?: it }
        }
    }
}
