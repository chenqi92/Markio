package com.welape.markio.library.drives

import com.welape.markio.library.CloudFolder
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
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 阿里云盘开放平台只读来源：没有同名条件覆盖接口，一律只收不发。 */
internal class AlipanRemote(
    initial: Place.Origin.Alipan,
    key: Key,
    transport: Transport,
) : Remote, Browsing {
    private val gate = Any()
    private var origin = initial
    private val caller = Caller(LABEL, "alipan", key, transport, listOf(HOST))

    override val identity: String
        get() {
            val cur = synchronized(gate) { origin }
            val drive = cur.drive.ifEmpty { "default" }
            val folder = cur.id.ifEmpty { "root" }
            return "alipan://$drive/$folder"
        }

    override val settled: Place.Origin
        get() = synchronized(gate) { origin }

    private suspend fun ensureDrive(): String {
        synchronized(gate) { origin.drive.takeIf { it.isNotEmpty() } }?.let { return it }
        val info = postJson("/adrive/v1.0/user/getDriveInfo", "{}")
        val drive = (info.text("default_drive_id") ?: info.text("backup_drive_id")).orEmpty()
        if (drive.isEmpty()) throw CloudJson.broken()
        synchronized(gate) {
            origin = origin.copy(drive = drive, id = origin.id.ifEmpty { "root" })
        }
        return drive
    }

    override suspend fun probe(isWriting: Boolean): RemoteTraits {
        val drive = ensureDrive()
        val folderId = synchronized(gate) { origin.id.ifEmpty { "root" } }
        if (folderId != "root") {
            val body = "{\"drive_id\":${CloudJson.quote(drive)},\"file_id\":${CloudJson.quote(folderId)}}"
            postJson("/adrive/v1.0/openFile/get", body)
        }
        return RemoteTraits()
    }

    override suspend fun folders(): List<CloudFolder> {
        val drive = ensureDrive()
        val cur = synchronized(gate) { origin }
        val parentId = cur.id.ifEmpty { "root" }
        val out = ArrayList<CloudFolder>()
        for (item in listChildren(drive, parentId, onlyFolders = true)) {
            if (item.text("type") != "folder") continue
            val id = item.text("file_id").orEmpty()
            val name = item.text("name").orEmpty()
            if (id.isEmpty() || name.isEmpty()) continue
            val nextPath = if (cur.path.isEmpty()) "/$name" else "${cur.path}/$name"
            out += CloudFolder(name, Place.Origin.Alipan(id = id, path = nextPath, drive = drive))
        }
        return out.sortedWith { a, b -> byCode.compare(a.name, b.name) }
    }

    override suspend fun makeFolder(name: String): CloudFolder = throw readOnlyTrouble()

    override suspend fun list(): RemoteListing {
        val drive = ensureDrive()
        val rootId = synchronized(gate) { origin.id.ifEmpty { "root" } }
        val out = RemoteListing(isWhole = true)
        val queue = ArrayDeque<Pair<String, String>>()
        queue.addLast(rootId to "")
        while (queue.isNotEmpty()) {
            val (currentId, prefix) = queue.removeFirst()
            for (item in listChildren(drive, currentId, onlyFolders = false)) {
                val kind = item.text("type") ?: throw CloudJson.broken()
                val id = item.text("file_id")?.takeIf { it.isNotEmpty() } ?: throw CloudJson.broken()
                val name = item.text("name")?.takeIf { it.isNotEmpty() } ?: throw CloudJson.broken()
                val rel = if (prefix.isEmpty()) name else "$prefix/$name"
                if (!Paths.isSound(rel)) {
                    out.unseen[rel] = "名字在这台设备上用不了"
                    continue
                }
                if (Skipped.hidesPath(rel)) continue
                when (kind) {
                    "folder" -> queue.addLast(id to rel)
                    "file" -> {
                        val size = item.long("size") ?: -1L
                        val modified = item.date("updated_at")
                        val stamp = item.text("content_hash") ?: item.text("updated_at").orEmpty()
                        val tag = "$id:$stamp"
                        out.files += RemoteFile(rel, RemoteVersion(tag = tag, size = size, modified = modified, isSettled = true))
                    }
                }
            }
        }
        out.files.sortBy { it.path }
        return out
    }

    override suspend fun read(path: String, listed: RemoteVersion?): Remote.Read {
        val drive = ensureDrive()
        var version = listed ?: RemoteVersion.unknown
        val tag = listed?.tag
        val colon = tag?.indexOf(':') ?: -1
        val fileId = if (tag != null && colon > 0) {
            tag.substring(0, colon)
        } else {
            val found = resolvePath(drive, path)
                ?: throw Refused.No(Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”在对面已经没有了"))
            version = found.second
            found.first
        }

        val askBody = "{\"drive_id\":${CloudJson.quote(drive)},\"file_id\":${CloudJson.quote(fileId)}}"
        val dlInfo = postJson("/adrive/v1.0/openFile/getDownloadUrl", askBody)
        val rawUrl = dlInfo.text("url") ?: throw CloudJson.broken()
        val url = percentExact(rawUrl)
        if (url == null || !url.isHttps) throw CloudJson.broken()
        val reply = caller.bare(HttpRequest("GET", url, mapOf("Accept-Encoding" to "identity")))
        if (!reply.isDone) {
            if (reply.status == 404) {
                throw Refused.No(Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”在对面已经没有了"))
            }
            throw Trouble(Trouble.Code.BadServer, "阿里云盘下载失败（${reply.status}）")
        }
        val dlSize = dlInfo.long("size")
        if (version.size < 0L && dlSize != null) {
            version = version.copy(size = dlSize)
        }
        if (version.tag == null) {
            version = RemoteVersion(tag = "$fileId:${dlInfo.text("content_hash").orEmpty()}", size = reply.body.size.toLong(), isSettled = true)
        }
        return Remote.Read(reply.body, version)
    }

    override suspend fun look(path: String): RemoteVersion? {
        val drive = ensureDrive()
        return resolvePath(drive, path)?.second
    }

    override suspend fun write(data: ByteArray, path: String, old: RemoteVersion?, traits: RemoteTraits): RemoteVersion =
        throw Refused.No(readOnlyTrouble())

    override suspend fun remove(path: String, version: RemoteVersion, traits: RemoteTraits) =
        throw Refused.No(readOnlyTrouble())

    override suspend fun move(from: String, to: String, version: RemoteVersion, traits: RemoteTraits): RemoteVersion =
        throw Refused.No(readOnlyTrouble())

    private suspend fun resolvePath(drive: String, path: String): Pair<String, RemoteVersion>? {
        val parts = path.split('/').filter { it.isNotEmpty() }
        if (parts.isEmpty()) return null
        var currentId = synchronized(gate) { origin.id.ifEmpty { "root" } }
        for ((idx, part) in parts.withIndex()) {
            val isLast = idx == parts.lastIndex
            val items = listChildren(drive, currentId, onlyFolders = !isLast)
            val match = items.firstOrNull { it.text("name") == part && it.text("type") == (if (isLast) "file" else "folder") } ?: return null
            val id = match.text("file_id")?.takeIf { it.isNotEmpty() } ?: return null
            if (isLast) {
                val size = match.long("size") ?: -1L
                val modified = match.date("updated_at")
                val stamp = match.text("content_hash") ?: match.text("updated_at").orEmpty()
                return id to RemoteVersion(tag = "$id:$stamp", size = size, modified = modified, isSettled = true)
            }
            currentId = id
        }
        return null
    }

    private suspend fun listChildren(drive: String, parentId: String, onlyFolders: Boolean): List<CloudJson> {
        val all = ArrayList<CloudJson>()
        var marker = ""
        val seenMarkers = HashSet<String>()
        while (true) {
            val fields = ArrayList<String>(5)
            fields += "\"drive_id\":${CloudJson.quote(drive)}"
            fields += "\"parent_file_id\":${CloudJson.quote(parentId)}"
            fields += "\"limit\":100"
            if (onlyFolders) fields += "\"type\":\"folder\""
            if (marker.isNotEmpty()) fields += "\"marker\":${CloudJson.quote(marker)}"
            val page = postJson("/adrive/v1.0/openFile/list", "{${fields.joinToString(",")}}")
            all += page.list("items")
            val next = page.text("next_marker").orEmpty()
            if (next.isEmpty()) break
            if (!seenMarkers.add(next)) throw CloudJson.broken()
            marker = next
        }
        return all
    }

    private suspend fun postJson(path: String, body: String): CloudJson {
        val url = "$BASE$path".toHttpUrlOrNull() ?: throw CloudJson.broken()
        val req = HttpRequest(
            method = "POST",
            url = url,
            headers = mapOf("Accept" to "application/json", "Content-Type" to "application/json"),
            body = body.toByteArray(Charsets.UTF_8),
        )
        val reply = caller.ask(req, isFollowing = false)
        if (!reply.isDone) {
            val code = CloudJson.maybe(reply.body)?.text("code").orEmpty()
            throw when {
                reply.status == 401 || code == "AccessTokenInvalid" || code == "AccessTokenExpired" -> Tokens.expired()
                reply.status == 429 || code == "TooManyRequests" -> caller.rest()
                reply.status == 404 || code == "NotFound.File" || code == "NotFound.FileId" ->
                    Trouble(Trouble.Code.NotFound, "阿里云盘上找不到这个文件夹或文件")
                reply.status == 403 -> Trouble(Trouble.Code.NoPermission, "阿里云盘没有访问权限")
                else -> Trouble(Trouble.Code.BadServer, "阿里云盘出错了（${reply.status}）")
            }
        }
        return CloudJson.read(reply.body)
    }

    private companion object {
        const val LABEL = "阿里云盘"
        const val HOST = "openapi.alipan.com"
        const val BASE = "https://openapi.alipan.com"

        fun readOnlyTrouble() = Trouble(Trouble.Code.ReadOnly, "阿里云盘没有覆盖接口，只收不发")
    }
}
