package com.welape.markio.library

import com.welape.markio.library.drives.Browsing
import com.welape.markio.library.drives.Listening
import com.welape.markio.text.canon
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
    address: HttpUrl, user: String, password: String, private val baseTransport: Transport,
    /** 列目录时同时问几个文件夹。 */
    private val width: Int = 4,
    private val wholeEveryMs: Long = 300_000L,
    customIdentity: String? = null,
    internal val peerTemplate: Place.Origin.Peer? = null,
) : Remote, Listening, Browsing {
    internal val homeUrl: HttpUrl = address
    internal val homeString = "$address".let { if (it.endsWith("/")) it else "$it/" }
    private val home = homeString
    internal val userName = user
    override val identity = customIdentity ?: "webdav|$home|$user"
    private val login = Login(user, password, sendsBasic = address.isHttps)
    private val server = Server(address, baseTransport, login::sign)
    private val clientId = UUID.randomUUID().toString()
    internal val news = WebDavNews(this, clientId)
    @Volatile private var ledger: Ledger? = null
    @Volatile private var realm: Realm = Realm(Habits())
    @Volatile private var listenTransport: Transport? = null
    @Volatile private var hasListedOnce = false

    /** 确定有的文件夹，写新文件时不用再建。 */
    private val folders: MutableSet<String> = Collections.synchronizedSet(HashSet())

    override val isReady: Boolean get() = news.mayListen

    override fun use(ledger: Ledger) {
        this.ledger = ledger
        news.useLedger(ledger)
    }

    override fun setRealm(realm: Realm) {
        this.realm = realm
    }

    override fun setListenTransport(transport: Transport?) {
        this.listenTransport = transport
    }

    override suspend fun listen(): Pair<Boolean, Double> =
        news.listen(listenTransport).also { news.saveMarker(ledger) }

    override suspend fun folders(): List<CloudFolder> = browseFolders()

    override suspend fun makeFolder(name: String): CloudFolder = createBrowsedFolder(name)

    fun lookWhole() = news.lookWhole()

    // 请求

    fun url(path: String, isFolder: Boolean = false): HttpUrl = (home + encoded(path) + if (isFolder && path.isNotEmpty()) "/" else "").toHttpUrl()

    suspend fun send(method: String, url: HttpUrl, headers: Map<String, String> = emptyMap(), body: ByteArray? = null): HttpReply {
        val withClient = headers + ("Markio-Client" to clientId)
        val request = HttpRequest(method, url, withClient, body)
        val reply = server.send(request)
        return if (login.learn(reply)) server.send(request) else reply
    }

    internal suspend fun sendRaw(
        method: String,
        url: HttpUrl,
        headers: Map<String, String> = emptyMap(),
        body: ByteArray? = null,
        transportOverride: Transport? = null,
    ): HttpReply {
        val targetServer = if (transportOverride != null) Server(homeUrl, transportOverride, login::sign) else server
        val withClient = headers + ("Markio-Client" to clientId)
        val request = HttpRequest(method, url, withClient, body)
        val reply = targetServer.send(request)
        return if (login.learn(reply)) targetServer.send(request) else reply
    }

    private suspend fun ask(url: HttpUrl, depth: Int): HttpReply =
        send("PROPFIND", url, mapOf("Depth" to "$depth", "Content-Type" to "application/xml; charset=utf-8"), DavXML.ask)

    // 看

    /** 一层一层地问，几个文件夹同时问。如果挂着实时通知且只收到几个路径变化，只重列变过的那几夹。 */
    override suspend fun list(): RemoteListing {
        val currentRealm = realm
        val currentLedger = ledger
        val knownFolders = currentLedger?.folders()
        val hasNullSeen = knownFolders?.values?.any { it == null } == true
        val (dueWhole, stirred) = news.takeWholeDecision(wholeEveryMs)
        if (dueWhole || currentLedger == null || knownFolders == null || hasNullSeen || !news.isHearing) {
            val crawler = DavList(this, width)
            val result = crawler.run()
            currentLedger?.setFolders(crawler.seenFolders)
            news.saveMarker(currentLedger)
            hasListedOnce = true
            return result
        }
        return try {
            val out = incrementalList(currentLedger, knownFolders, stirred, currentRealm)
            news.saveMarker(currentLedger)
            hasListedOnce = true
            out
        } catch (err: Throwable) {
            news.putBackStirred(stirred)
            throw err
        }
    }

    private suspend fun incrementalList(
        ledger: Ledger,
        knownFolders: Map<String, Long?>,
        stirred: Set<String>,
        currentRealm: Realm,
    ): RemoteListing {
        // 以账本已知的远端文件快照（bases + laters）作为未变文件夹的底本
        val baseline = LinkedHashMap<String, RemoteFile>()
        for (b in ledger.bases().values) baseline[b.path] = RemoteFile(b.there, b.version)
        for (l in ledger.laters()) baseline[l.path] = RemoteFile(l.there, l.version)

        if (stirred.isEmpty()) {
            return RemoteListing(isWhole = true).also {
                it.files += baseline.values.filter { f -> !currentRealm.shuts(Paths.folder(f.path)) }
            }
        }

        // 只挑选需要实际 PROPFIND 的文件夹：如果某个路径不在已知文件夹里，它的父文件夹也在 stirred 里会被一起问到；
        // 若父文件夹问出来发现出现了新子文件夹，顺着新子文件夹往下问完。
        val nextFolders = LinkedHashMap(knownFolders)
        val queue = ArrayDeque<String>()
        val queued = HashSet<String>()
        for (candidate in stirred) {
            val norm = candidate.canon()
            if (norm.isNotEmpty() && currentRealm.shuts(norm)) continue
            if (norm in knownFolders && queued.add(norm)) queue.add(norm)
        }
        if (queue.isEmpty() && queued.add("")) queue.add("")

        // 若子文件夹的祖先也在待问之列且新出现的子夹会递归展开，仍单列各已存文件夹保证只问真正变化的夹（例如只改了 "1/深/1.md"，stirred 是 {"1/深/1.md", "1/深"}，queue 只有 ["1/深"]，只发 1 次 PROPFIND！）
        val out = RemoteListing(isWhole = true)
        val refreshedFolders = HashSet<String>()
        val deletedSubtrees = HashSet<String>()

        while (queue.isNotEmpty()) {
            val folder = queue.removeFirst()
            if (folder.isNotEmpty() && currentRealm.shuts(folder)) continue
            val level = try {
                level(folder)
            } catch (trouble: Trouble) {
                if (trouble.code == Trouble.Code.NotFound && folder.isNotEmpty()) {
                    // 这个文件夹整夹被删掉了！
                    deletedSubtrees += folder
                    nextFolders.keys.removeAll { Paths.isInside(it, folder) }
                    continue
                }
                throw trouble
            }
            refreshedFolders += folder
            nextFolders[folder] = level.seenEpochSec
            out.files += level.files
            out.unseen += level.unclear

            // 检查这一层里：1) 新冒出来的子文件夹要继续往下问；2) 原来已知但现在这一层里不见了的直接子文件夹算整夹删掉！
            val seenDirectChildren = level.folders.mapTo(HashSet()) { it.canon() }
            for (sub in level.folders) {
                val subNorm = sub.canon()
                if (!currentRealm.shuts(subNorm) && subNorm !in knownFolders && queued.add(subNorm)) {
                    queue.add(subNorm)
                }
            }
            val vanishedChildren = nextFolders.keys.filter { existing ->
                existing.isNotEmpty() && Paths.folder(existing) == folder && existing !in seenDirectChildren
            }
            for (vanished in vanishedChildren) {
                deletedSubtrees += vanished
                nextFolders.keys.removeAll { Paths.isInside(it, vanished) }
            }
        }

        // 把没重列且没被整夹删掉的文件夹里的已知文件拼回来
        for (rf in baseline.values) {
            val parent = Paths.folder(rf.path.canon())
            if (currentRealm.shuts(parent)) continue
            if (parent in refreshedFolders) continue
            if (deletedSubtrees.any { Paths.isInside(parent, it) }) continue
            out.files += rf
        }
        ledger.setFolders(nextFolders)
        return RemoteListing(isWhole = out.unseen.isEmpty()).also {
            it.files += out.files
            it.unseen += out.unseen
        }
    }

    /** 一个文件夹里看到的。 */
    class Level(val seenEpochSec: Long = Instant.now().epochSecond) {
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
        val out = Level(reply.date.epochSecond)
        for ((entry, parts) in all) {
            if (parts.size != own.size + 1 || parts.subList(0, own.size) != own) continue
            val name = parts.last()
            if (Skipped.hides(name) || '/' in name) continue
            val path = Paths.join(folder, name)
            when {
                !Paths.isSound(name) -> out.unclear[path] = "“$name”这个名字放不进文件夹"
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
        ensureFolder(Paths.folder(path))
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

    private suspend fun ensureFolder(path: String) {
        if (path.isEmpty() || path in folders) return
        ensureFolder(Paths.folder(path))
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

    override suspend fun move(from: String, to: String, version: RemoteVersion, traits: RemoteTraits): RemoteVersion {
        ensureFolder(Paths.folder(to))
        check(from, version)
        if (!traits.guardsNewMove) check(to, null)
        val reply = moving(url(from), to, isOver = false)
        if (!reply.isDone || reply.status == 207) throw reply.refusal("给“$from”换名字")
        return RemoteVersion.unknown
    }

    override suspend fun probe(isWriting: Boolean): RemoteTraits {
        level("")
        return if (isWriting) DavProbe.run(this) else RemoteTraits()
    }

    private companion object {
        fun bad(text: String) = Trouble(Trouble.Code.BadServer, text)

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
