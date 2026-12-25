package com.welape.markio.library

import com.welape.markio.text.byCode
import com.welape.markio.text.canon
import java.util.Locale
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/**
 * Markio 自己的服务端（`服务端接口.md` 第 7 节 `/api/v1/changes`）：
 * 前台挂着长轮询等变化，一有变化只重列变过的那几夹；另外每 5 分钟全扫一遍兜底。
 * 普通 WebDAV（回 404/405/501 或不是 JSON）只问一次就退回按固定间隔轮询，绝不反复打扰。
 */
internal class WebDavNews(
    private val dav: WebDAV,
    val clientId: String,
) {
    @Volatile var isDeaf = false
        private set

    @Volatile var isHearing = false
        private set

    @Volatile private var marker: String? = null
    private val stirredLock = Any()
    private val stirred = HashSet<String>()
    @Volatile private var forceWhole = true
    @Volatile private var lastWholeNano = 0L

    /** WebDAV 地址是不是落在 `/dav` 或 `/dav/...` 下，若是才能推算出 `/api/v1/changes` 根路径和相对前缀。 */
    private val endpoint: Pair<HttpUrl, String>? = run {
        val raw = dav.homeUrl
        val segments = raw.pathSegments.filter { it.isNotEmpty() }
        val davIdx = segments.indexOfFirst { it.equals("dav", ignoreCase = true) }
        if (davIdx < 0) {
            null
        } else {
            val basePath = segments.take(davIdx).joinToString("/")
            val subFolder = segments.drop(davIdx + 1).joinToString("/")
            val root = "${raw.scheme}://${if (':' in raw.host && !raw.host.startsWith("[")) "[${raw.host}]" else raw.host}${if (raw.port == HttpUrl.defaultPort(raw.scheme)) "" else ":${raw.port}"}/"
            val changesUrl = (root + (if (basePath.isEmpty()) "" else "$basePath/") + "api/v1/changes").toHttpUrlOrNull()
            changesUrl?.let { it to subFolder }
        }
    }

    val mayListen: Boolean get() = endpoint != null && !isDeaf

    fun useLedger(ledger: Ledger) {
        if (marker == null) marker = ledger.fact(NEWS_FACT)
    }

    fun saveMarker(ledger: Ledger?) {
        val m = marker ?: return
        try {
            ledger?.setFact(NEWS_FACT, m)
        } catch (_: Throwable) {
        }
    }

    fun lookWhole() {
        forceWhole = true
    }

    fun takeWholeDecision(wholeEveryMs: Long = 300_000L): Pair<Boolean, Set<String>> {
        val nowNano = System.nanoTime()
        val dueWhole = forceWhole || lastWholeNano == 0L || (nowNano - lastWholeNano) >= wholeEveryMs * 1_000_000L
        val picked = synchronized(stirredLock) {
            val copy = HashSet(stirred)
            stirred.clear()
            copy
        }
        if (dueWhole) {
            forceWhole = false
            lastWholeNano = nowNano
            return true to emptySet()
        }
        return false to picked
    }

    fun putBackStirred(paths: Set<String>) {
        if (paths.isEmpty()) return
        synchronized(stirredLock) { stirred.addAll(paths) }
    }

    /** 挂着等对面说变了。返回 `(有没有别人改过属于这一处的路径, 下次再问前歇几秒)`。 */
    suspend fun listen(listenTransport: Transport?): Pair<Boolean, Double> {
        val (baseUrl, subPrefix) = endpoint ?: run {
            isDeaf = true
            return false to 60.0
        }
        val queryUrl = baseUrl.newBuilder().apply {
            val cur = marker
            if (!cur.isNullOrEmpty()) {
                addQueryParameter("since", cur)
                addQueryParameter("wait", "50")
            }
        }.build()

        val reply = try {
            dav.sendRaw("GET", queryUrl, transportOverride = listenTransport)
        } catch (err: Throwable) {
            isHearing = false
            throw err
        }
        if (reply.status in setOf(404, 405, 501)) {
            isDeaf = true
            isHearing = false
            return false to 60.0
        }
        if (reply.status == 401 || reply.status == 403) {
            isHearing = false
            throw reply.refusal("听服务器消息")
        }
        if (!reply.isDone) {
            isHearing = false
            return false to 5.0
        }
        val ct = reply.headers["content-type"].orEmpty()
        if ("html" in ct.lowercase(Locale.ROOT)) {
            isDeaf = true
            isHearing = false
            return false to 60.0
        }
        val parsed = Json.read(String(reply.body, Charsets.UTF_8)) as? Map<*, *> ?: run {
            isDeaf = true
            isHearing = false
            return false to 60.0
        }

        // 标准格式（`服务端接口.md` 第 7 节：`{"mark","all","paths"}`）
        val officialMark = parsed["mark"] as? String
        if (officialMark != null) {
            val allFlag = parsed["all"] as? Boolean ?: false
            val rawPaths = parsed["paths"] as? List<*> ?: emptyList<Any?>()
            val wasEmpty = marker == null
            val prevLife = marker?.substringBefore('-')
            val nowLife = officialMark.substringBefore('-')
            marker = officialMark
            isHearing = true
            if (wasEmpty) return false to 0.0
            if (allFlag || prevLife != nowLife) {
                lookWhole()
                return true to 0.0
            }
            var relevant = false
            val pickedFolders = ArrayList<String>()
            for (raw in rawPaths) {
                val rawPath = (raw as? String)?.trim('/')?.canon() ?: continue
                val localRel = relativeToSubFolder(rawPath, subPrefix) ?: continue
                relevant = true
                pickedFolders += localRel
            }
            if (relevant) {
                synchronized(stirredLock) {
                    for (p in pickedFolders) {
                        stirred += p
                        stirred += Paths.folder(p)
                    }
                }
            }
            return relevant to 0.0
        }

        val nowMarker = parsed["now"] as? String ?: run {
            isDeaf = true
            isHearing = false
            return false to 60.0
        }
        val full = parsed["full"] as? Boolean ?: false
        val changes = parsed["changes"] as? List<*> ?: emptyList<Any?>()

        val wasEmpty = marker == null
        val prevLife = marker?.substringBefore(':')
        val nowLife = nowMarker.substringBefore(':')
        marker = nowMarker
        isHearing = true

        // 第一次问（没带 since）只拿游标 `now`，不算有新变化（刚连上那趟已经全扫过）。
        if (wasEmpty) return false to 0.0

        // 服务端重启换了进程代号，或者游标落后太多（`full: true`）：全扫一趟！
        if (full || prevLife != nowLife) {
            lookWhole()
            return true to 0.0
        }

        var relevant = false
        val pickedFolders = ArrayList<String>()
        for (raw in changes) {
            val entry = raw as? Map<*, *> ?: continue
            val by = (entry["by"] as? String).orEmpty()
            if (by == clientId) continue // 自己刚写上去的回声，不用重列！
            val rawPath = (entry["path"] as? String)?.trim('/')?.canon() ?: continue
            val localRel = relativeToSubFolder(rawPath, subPrefix) ?: continue
            relevant = true
            pickedFolders += localRel
        }
        if (relevant) {
            synchronized(stirredLock) {
                for (p in pickedFolders) {
                    // 文件或文件夹都可能：把它自己和它父文件夹都放进待重列集合。
                    stirred += p
                    stirred += Paths.folder(p)
                }
            }
        }
        return relevant to 0.0
    }

    private fun relativeToSubFolder(rawPath: String, subPrefix: String): String? {
        if (subPrefix.isEmpty()) return rawPath
        val prefix = subPrefix.trim('/').canon()
        return when {
            rawPath == prefix -> ""
            rawPath.startsWith("$prefix/") -> rawPath.substring(prefix.length + 1)
            else -> null
        }
    }

    companion object {
        const val NEWS_FACT = "news_marker"
    }
}

// MARK: - WebDAV 文件夹浏览与新建

internal suspend fun WebDAV.browseFolders(): List<CloudFolder> {
    val level = level("")
    val base = homeString
    val peer = peerTemplate
    return level.folders.sortedWith(byCode).map { name ->
        val childName = Paths.name(name)
        val childAddress = base + encoded(childName) + "/"
        val nextOrigin = if (peer != null) peer.copy(address = childAddress) else Place.Origin.WebDAV(childAddress, userName)
        CloudFolder(childName, nextOrigin)
    }
}

internal suspend fun WebDAV.createBrowsedFolder(rawName: String): CloudFolder {
    val clean = Paths.clean(rawName).ifEmpty { throw Trouble(Trouble.Code.InvalidName, "要有个名字") }
    Paths.check(clean)
    val existing = level("").folders.map { Paths.name(it) }
    if (existing.any { it.equals(clean, ignoreCase = false) }) {
        throw Trouble(Trouble.Code.Exists, "已经有一个叫“$clean”的了")
    }
    val reply = send("MKCOL", url(clean, isFolder = true))
    if (reply.status == 405 || reply.status == 409 && level("").folders.any { Paths.name(it) == clean }) {
        throw Trouble(Trouble.Code.Exists, "已经有一个叫“$clean”的了")
    }
    if (!reply.isDone) throw reply.refusal("新建文件夹“$clean”")
    val childAddress = homeString + encoded(clean) + "/"
    val peer = peerTemplate
    val nextOrigin = if (peer != null) peer.copy(address = childAddress) else Place.Origin.WebDAV(childAddress, userName)
    return CloudFolder(clean, nextOrigin)
}
