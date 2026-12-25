package com.welape.markio.library.drives

import com.welape.markio.library.CloudFolder
import com.welape.markio.library.HttpReply
import com.welape.markio.library.HttpRequest
import com.welape.markio.library.Paths
import com.welape.markio.library.Place
import com.welape.markio.library.Refused
import com.welape.markio.library.Remote
import com.welape.markio.library.RemoteFile
import com.welape.markio.library.RemoteListing
import com.welape.markio.library.RemoteTraits
import com.welape.markio.library.RemoteVersion
import com.welape.markio.library.Skipped
import com.welape.markio.library.Transport
import com.welape.markio.library.Trouble
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.Tokens
import com.welape.markio.text.byCode
import java.time.Instant
import java.util.Locale
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 百度网盘开放平台只读来源：没有可靠的条件覆盖写接口，一律只收不发。 */
internal class BaiduRemote(
    initial: Place.Origin.Baidu,
    private val key: Key,
    private val transport: Transport,
) : Remote, Browsing {
    private val gate = Any()
    private var origin = initial.copy(path = cleanFolder(initial.path))
    private val breather = Breather(LABEL)

    override val identity: String
        get() {
            val cur = synchronized(gate) { origin }
            val who = cur.account.ifEmpty { "baidu" }
            return "baidu://$who${cur.path.ifEmpty { "/" }}"
        }

    override val settled: Place.Origin
        get() = synchronized(gate) { origin }

    private suspend fun accessToken(): String {
        if (key.isGrant) {
            if (key.serviceId != "baidu") throw Tokens.elsewhere()
            return key.ready()
        }
        val plain = key.secret.trim()
        if (plain.isEmpty()) throw Tokens.expired()
        return plain
    }

    override suspend fun probe(isWriting: Boolean): RemoteTraits {
        val token = accessToken()
        val info = askJson("$BASE/rest/2.0/xpan/nas?method=uinfo", emptyList(), token)
        val uk = info.long("uk")
        if (uk != null) {
            synchronized(gate) { origin = origin.copy(account = uk.toString()) }
        } else {
            val name = info.text("baidu_name").orEmpty()
            if (name.isNotEmpty()) {
                synchronized(gate) {
                    if (origin.account.isEmpty()) origin = origin.copy(account = name)
                }
            }
        }
        val folder = synchronized(gate) { origin.path }
        if (folder.isNotEmpty()) {
            askJson(
                "$BASE/rest/2.0/xpan/file?method=list",
                listOf("dir" to folder, "start" to "0", "limit" to "1"),
                token,
            )
        }
        return RemoteTraits()
    }

    override suspend fun folders(): List<CloudFolder> {
        val token = accessToken()
        val cur = synchronized(gate) { origin }
        val dir = cur.path.ifEmpty { "/" }
        val out = ArrayList<CloudFolder>()
        var start = 0
        val limit = 1000
        while (true) {
            val page = askJson(
                "$BASE/rest/2.0/xpan/file?method=list",
                listOf("dir" to dir, "folder" to "1", "start" to "$start", "limit" to "$limit"),
                token,
            )
            val items = page.list("list")
            for (item in items) {
                if (item.long("isdir") != 1L) continue
                val itemPath = item.text("path") ?: continue
                val clean = cleanFolder(itemPath)
                val name = item.text("server_filename") ?: Paths.name(clean.trim('/'))
                if (name.isNotEmpty()) {
                    out += CloudFolder(name, Place.Origin.Baidu(path = clean, account = cur.account))
                }
            }
            if (items.size < limit) break
            start += items.size
        }
        return out.sortedWith { a, b -> byCode.compare(a.name, b.name) }
    }

    override suspend fun makeFolder(name: String): CloudFolder = throw readOnlyTrouble()

    override suspend fun list(): RemoteListing {
        val token = accessToken()
        val root = synchronized(gate) { origin.path }
        val dir = root.ifEmpty { "/" }
        val prefix = if (root.isEmpty()) "/" else "$root/"
        val out = RemoteListing(isWhole = true)
        var cursor = 0L
        val seenCursors = HashSet<Long>()
        while (true) {
            val page = askJson(
                "$BASE/rest/2.0/xpan/multimedia?method=listall",
                listOf("path" to dir, "recursion" to "1", "start" to "$cursor", "limit" to "1000"),
                token,
            )
            for (item in page.list("list")) {
                if (item.long("isdir") == 1L) continue
                val fullPath = item.text("path") ?: throw CloudJson.broken()
                val fsId = item.long("fs_id") ?: throw CloudJson.broken()
                val size = item.long("size") ?: throw CloudJson.broken()
                if (!fullPath.startsWith(prefix)) continue
                val rel = fullPath.substring(prefix.length)
                if (rel.isEmpty()) continue
                if (!Paths.isSound(rel)) {
                    out.unseen[rel] = "名字在这台设备上用不了"
                    continue
                }
                if (Skipped.hidesPath(rel)) continue
                val mtime = item.long("server_mtime") ?: 0L
                val md5 = item.text("md5").orEmpty()
                val tag = "$fsId:$md5:$mtime"
                val modified = if (mtime > 0L) Instant.ofEpochSecond(mtime) else null
                out.files += RemoteFile(rel, RemoteVersion(tag = tag, size = size, modified = modified, isSettled = true))
            }
            val hasMore = page.long("has_more") ?: 0L
            if (hasMore == 0L) break
            val next = page.long("cursor") ?: throw CloudJson.broken()
            if (!seenCursors.add(next)) throw CloudJson.broken()
            cursor = next
        }
        return out
    }

    override suspend fun read(path: String, listed: RemoteVersion?): Remote.Read {
        val token = accessToken()
        val fsId: Long = listed?.tag?.substringBefore(':')?.toLongOrNull()
            ?: findFile(path, token)?.first
            ?: throw Refused.No(Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”在对面已经没有了"))

        val metaPage = askJson(
            "$BASE/rest/2.0/xpan/multimedia?method=filemetas",
            listOf("fsids" to "[$fsId]", "dlink" to "1"),
            token,
        )
        val item = metaPage.list("list").firstOrNull()
        val dlink = item?.text("dlink").orEmpty()
        if (item == null || dlink.isEmpty()) {
            throw Refused.No(Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”在对面已经没有了"))
        }
        val size = item.long("size") ?: listed?.size ?: -1L
        val mtime = item.long("server_mtime") ?: 0L
        val md5 = item.text("md5").orEmpty()
        val version = RemoteVersion(
            tag = "$fsId:$md5:$mtime",
            size = size,
            modified = if (mtime > 0L) Instant.ofEpochSecond(mtime) else listed?.modified,
            isSettled = true,
        )
        val data = download(dlink, token)
        return Remote.Read(data, version)
    }

    override suspend fun look(path: String): RemoteVersion? {
        val token = accessToken()
        return findFile(path, token)?.second
    }

    override suspend fun write(data: ByteArray, path: String, old: RemoteVersion?, traits: RemoteTraits): RemoteVersion =
        throw Refused.No(readOnlyTrouble())

    override suspend fun remove(path: String, version: RemoteVersion, traits: RemoteTraits) =
        throw Refused.No(readOnlyTrouble())

    override suspend fun move(from: String, to: String, version: RemoteVersion, traits: RemoteTraits): RemoteVersion =
        throw Refused.No(readOnlyTrouble())

    private suspend fun findFile(path: String, token: String): Pair<Long, RemoteVersion>? {
        val root = synchronized(gate) { origin.path }
        val parentRel = Paths.folder(path)
        val dir = when {
            root.isEmpty() && parentRel.isEmpty() -> "/"
            root.isEmpty() -> "/$parentRel"
            parentRel.isEmpty() -> root
            else -> "$root/$parentRel"
        }
        val targetName = Paths.name(path)
        var start = 0
        while (true) {
            val page = askJson(
                "$BASE/rest/2.0/xpan/file?method=list",
                listOf("dir" to dir, "start" to "$start", "limit" to "1000"),
                token,
            )
            val items = page.list("list")
            for (item in items) {
                if (item.long("isdir") == 1L) continue
                val name = item.text("server_filename") ?: item.text("path")?.let(Paths::name).orEmpty()
                val fsId = item.long("fs_id")
                if (name == targetName && fsId != null) {
                    val size = item.long("size") ?: -1L
                    val mtime = item.long("server_mtime") ?: 0L
                    val md5 = item.text("md5").orEmpty()
                    return fsId to RemoteVersion(
                        tag = "$fsId:$md5:$mtime",
                        size = size,
                        modified = if (mtime > 0L) Instant.ofEpochSecond(mtime) else null,
                        isSettled = true,
                    )
                }
            }
            if (items.size < 1000) return null
            start += items.size
        }
    }

    private suspend fun askJson(endpoint: String, query: List<Pair<String, String>>, token: String): CloudJson {
        breather.check()
        val sep = if ('?' in endpoint) "&" else "?"
        val allFields = (query + ("access_token" to token)).toTypedArray()
        val url = "$endpoint$sep${Tokens.form(*allFields)}".toHttpUrlOrNull()
        if (url == null || !url.isHttps || !url.host.equals(API_HOST, ignoreCase = true)) {
            throw CloudJson.broken()
        }
        val reply = transport.send(HttpRequest("GET", url, mapOf("Accept" to "application/json", "Accept-Encoding" to "identity")))
        if (reply.status == 429 || reply.status == 503) throw breather.take(retryAfter(reply))
        if (reply.status == 401) throw Tokens.expired()
        if (!reply.isDone) throw Trouble(Trouble.Code.BadServer, "百度网盘出错了（${reply.status}）")
        val page = CloudJson.read(reply.body)
        val errno = page.long("errno") ?: 0L
        if (errno != 0L) throw mapErrno(errno)
        return page
    }

    private suspend fun download(dlink: String, token: String): ByteArray {
        breather.check()
        val sep = if ('?' in dlink) "&" else "?"
        val startUrl = percentExact("$dlink${sep}access_token=${percentEncodeAll(token)}")
        val firstHost = startUrl?.host?.lowercase(Locale.ROOT).orEmpty()
        if (startUrl == null || !startUrl.isHttps ||
            !(firstHost == "d.pcs.baidu.com" || firstHost.endsWith(".pcs.baidu.com") || firstHost.endsWith(".baidupcs.com") || firstHost == API_HOST)
        ) {
            throw Trouble(Trouble.Code.BadServer, "百度网盘给的下载地址不安全，没有跟过去")
        }
        var current: okhttp3.HttpUrl = startUrl
        for (step in 0 until 6) {
            val headers = if (step == 0) {
                mapOf("Accept-Encoding" to "identity", "User-Agent" to "pan.baidu.com")
            } else {
                mapOf("Accept-Encoding" to "identity")
            }
            val reply = transport.send(HttpRequest("GET", current, headers))
            if (reply.status == 429 || reply.status == 503) throw breather.take(retryAfter(reply))
            if (reply.status == 401 && step == 0) throw Tokens.expired()
            val loc = reply.headers["location"]
            if (reply.status in JUMPS && loc != null) {
                val next = percentExact(loc) ?: throw Trouble(Trouble.Code.BadServer, "百度网盘跳转的地址不加密，没有跟过去")
                if (!next.isHttps) {
                    throw Trouble(Trouble.Code.BadServer, "百度网盘跳转的地址不加密，没有跟过去")
                }
                current = next
                continue
            }
            if (!reply.isDone) {
                val errno = CloudJson.maybe(reply.body)?.long("errno") ?: 0L
                if (errno != 0L) throw mapErrno(errno)
                throw Trouble(Trouble.Code.BadServer, "百度网盘下载失败（${reply.status}）")
            }
            return reply.body
        }
        throw Trouble(Trouble.Code.BadServer, "百度网盘下载来回跳转太多次")
    }

    private fun mapErrno(errno: Long): Trouble = when (errno) {
        -6L, 110L, 111L -> Tokens.expired()
        31034L, 31024L -> breather.take(60.0)
        -9L, 31066L -> Trouble(Trouble.Code.NotFound, "百度网盘上找不到这个文件夹或文件")
        -7L -> Trouble(Trouble.Code.NoPermission, "百度网盘没有授权访问这个目录")
        else -> Trouble(Trouble.Code.BadServer, "百度网盘出错了（errno $errno）")
    }

    private companion object {
        const val LABEL = "百度网盘"
        const val API_HOST = "pan.baidu.com"
        const val BASE = "https://pan.baidu.com"
        val JUMPS = setOf(301, 302, 303, 307, 308)

        fun cleanFolder(raw: String): String {
            val trimmed = raw.trim().trim('/')
            return if (trimmed.isEmpty()) "" else "/$trimmed"
        }

        fun readOnlyTrouble() = Trouble(Trouble.Code.ReadOnly, "百度网盘没有防覆盖的接口，只收不发")

        fun retryAfter(reply: HttpReply): Double? =
            reply.headers["retry-after"]?.trim()?.toDoubleOrNull()?.takeIf { it.isFinite() && it > 0.0 }?.coerceAtMost(3600.0)
    }
}
