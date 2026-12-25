package com.welape.markio.library.drives

import com.welape.markio.library.Answer
import com.welape.markio.library.CloudFolder
import com.welape.markio.library.Digest
import com.welape.markio.library.Engine
import com.welape.markio.library.HttpReply
import com.welape.markio.library.HttpRequest
import com.welape.markio.library.Ledger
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
import com.welape.markio.library.signin.Services
import com.welape.markio.text.canon
import java.util.Locale
import java.util.UUID
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import okhttp3.HttpUrl

/**
 * OneDrive 里的一个文件夹，走 Microsoft Graph。个人的、公司的一样用。
 *
 * 东西都按编号认，位置自己拼。版本看 `cTag`：`eTag` 没人动也会自己变。公司的盘列目录时不给 `cTag`，那时先用 `eTag`，
 * 它变了而内容看着没变的再单独问一次。
 */
internal class OneDrive(
    initial: Place.Origin.OneDrive,
    key: Key,
    transport: Transport,
) : Remote, Browsing {
    private val home: String
    val caller: Caller
    private val gate = Any()
    private var atlas: Atlas
    private var ledger: Ledger? = null
    private var origin: Place.Origin.OneDrive = initial
    private var spelled = HashMap<String, String>()
    private val missing = HashSet<String>()
    private val strayed = HashSet<String>()
    private val halves = HashMap<String, Half>()
    private var walk: Walk? = null
    private var tellsInside = true
    private var tellsAlone = true
    var piece: Int = DEFAULT_SLICE
    var mostAsked: Int = 200
    private val making = Mutex()

    private class Half(val url: HttpUrl, val hash: String, val over: String?)

    private class Walk(val marker: String?, val isFresh: Boolean, var next: HttpUrl?) {
        var last: String? = null
        val seen = LinkedHashMap<String, Thing?>()
        val order = ArrayList<String>()
        val away = HashSet<String>()
        val asked = HashSet<String>()
    }

    private class Outdated(val next: HttpUrl?) : Exception()

    init {
        val host = if (initial.isChina) "microsoftgraph.chinacloudapi.cn" else "graph.microsoft.com"
        home = "https://$host/v1.0/me/drive"
        caller = Caller(LABEL, if (initial.isChina) Services.china.id else "onedrive", key, transport, listOf(host)).also {
            it.family = if (initial.isChina) ".sharepoint.cn" else ".sharepoint.com"
            it.homeFinder = { homeHost() }
        }
        atlas = Atlas(own(initial.id))
    }

    /** 个人的盘，同一个编号在不同的回应里大小写可能不一样、开头可能少一个零。按头一次看到的写。 */
    private fun own(id: String): String {
        val key = id.trimStart('0').uppercase(Locale.ROOT)
        return synchronized(gate) { spelled.getOrPut(key) { id } }
    }

    override val identity: String
        get() = synchronized(gate) { "onedrive|${if (origin.isChina) "cn" else ""}|${origin.id}" }

    override val settled: Place.Origin get() = synchronized(gate) { origin }
    override val isExact: Boolean get() = true
    override val hasOwnTags: Boolean get() = true
    override val isCaseBlind: Boolean get() = true

    val currentAtlas: Atlas get() = synchronized(gate) { atlas }

    override fun spell(path: String): String = currentAtlas.spell(path)

    override fun use(ledger: Ledger, isWriting: Boolean) {
        val target = synchronized(gate) {
            if (this.ledger === ledger) null else {
                this.ledger = ledger
                atlas
            }
        } ?: return
        target.use(ledger)
        for (id in target.things.keys) own(id)
    }

    override fun hashOf(data: ByteArray): String = QuickXor.of(data)

    // 问

    private fun url(rest: String): HttpUrl = percentExact(home + rest) ?: throw CloudJson.broken()

    private suspend fun ask(method: String, rest: String, body: String? = null, tag: String? = null): HttpReply {
        val headers = LinkedHashMap<String, String>()
        if (body != null) headers["Content-Type"] = "application/json"
        if (tag != null) headers["If-Match"] = tag
        return caller.ask(HttpRequest(method, url(rest), headers, body?.toByteArray(Charsets.UTF_8)))
    }

    private suspend fun homeHost(): String? {
        val reply = ask("GET", "?\$select=webUrl")
        if (reply.status != 200) return null
        val webUrl = CloudJson.maybe(reply.body)?.text("webUrl") ?: return null
        val parsed = percentExact(webUrl) ?: return null
        return if (parsed.isHttps) parsed.host else null
    }

    private suspend fun get(rest: String, doing: String): Thing? {
        val reply = ask("GET", rest)
        if (reply.status == 404) return null
        if (reply.status != 200) throw refusal(reply, doing)
        return readItem(CloudJson.read(reply.body))
    }

    private fun readItem(item: CloudJson): Thing {
        val rawId = item.text("id") ?: throw CloudJson.broken()
        val id = own(rawId)
        val isRoot = item.get("root") != null
        val up = if (!isRoot) item.get("parentReference")?.text("id")?.let(::own) else null
        val name = item.text("name") ?: if (isRoot) "" else throw CloudJson.broken()
        val why = when {
            item.get("remoteItem") != null -> "别人共享进来的快捷方式，没有动它"
            item.get("package") != null -> "OneNote 笔记本这类，没有动它"
            item.get("malware") != null -> "$LABEL 说它有病毒，没有动它"
            item.get("folder") == null && item.get("file") == null -> "$LABEL 没说清楚这是什么，没有动它"
            else -> null
        }
        val kind = if (why != null) Thing.Sort.Odd else if (item.get("folder") != null) Thing.Sort.Folder else Thing.Sort.File
        return Thing(
            id = id,
            up = up,
            name = name,
            kind = kind,
            eTag = item.text("eTag"),
            cTag = if (kind == Thing.Sort.File) item.text("cTag") else null,
            hash = item.get("file")?.get("hashes")?.text("quickXorHash"),
            size = if (kind == Thing.Sort.File) item.long("size") ?: -1L else -1L,
            modified = item.date("lastModifiedDateTime"),
            why = why,
        )
    }

    // 看

    override suspend fun look(path: String): RemoteVersion? =
        locate(path)?.takeIf { it.isFile }?.let(::versionOf)

    private suspend fun locate(path: String): Thing? {
        val folder = Paths.folder(path)
        val folderKey = pathKey(folder)
        if (synchronized(gate) { folderKey in missing }) return null
        val up = currentAtlas.folderAt(folder) ?: locate(folder)?.takeIf { it.isFolder }?.id
        if (up == null) {
            synchronized(gate) { missing.add(folderKey) }
            return null
        }
        return get(itemPath(up, Paths.name(path)), "看“$path”")
    }

    override suspend fun read(path: String, listed: RemoteVersion?): Remote.Read {
        val doing = "取“$path”"
        val thing = currentAtlas.find(path)?.takeIf { it.isFile } ?: throw Refused.Changed()
        fun short() = Trouble(Trouble.Code.BadServer, "$doing：没有收全，下次再取")
        fun fits(it: Thing, data: ByteArray): Boolean =
            (it.size < 0 || it.size == data.size.toLong()) && (!QuickXor.isOne(it.hash) || QuickXor.of(data) == it.hash)
        suspend fun fetchOnce(): Pair<ByteArray, Boolean> {
            val reply = caller.fetch(HttpRequest("GET", url("${itemPath(thing.id)}/content")))
            if (reply.status == 404) throw Refused.Changed()
            if (reply.status != 200) throw if (reply.isDone) short() else refusal(reply, doing)
            val ext = Paths.ext(path).lowercase(Locale.ROOT)
            val isWeb = reply.headers["content-type"]?.lowercase(Locale.ROOT)?.startsWith("text/html") == true && ext != "html" && ext != "htm"
            val promised = reply.headers["content-length"]?.toLongOrNull()
            if (promised != null && promised != reply.body.size.toLong()) throw short()
            return reply.body to isWeb
        }

        val (data, isPage) = fetchOnce()
        if (fits(thing, data)) return Remote.Read(data, versionOf(thing))
        val now = get(itemPath(thing.id), doing)
        if (now == null || !isIn(now, thing.up) || now.name != thing.name) throw Refused.Changed()
        val updated = now.copy(up = thing.up)
        currentAtlas.put(updated)
        if (now.tag != thing.tag) {
            if (!fits(now, data)) throw Refused.Changed()
            return Remote.Read(data, versionOf(now))
        }
        if (isPage || (Paths.isDoc(path) && thing.size >= 0 && data.size.toLong() != thing.size)) throw short()
        val (again, _) = fetchOnce()
        if (!again.contentEquals(data)) throw short()
        return Remote.Read(data, versionOf(thing))
    }

    // 列目录

    override suspend fun list(): RemoteListing {
        synchronized(gate) { missing.clear() }
        val atlas = currentAtlas
        val marker = atlas.marker
        val since = marker?.let(::percentExact)
        var active = synchronized(gate) {
            if (walk?.marker != marker) walk = null
            walk
        }
        if (active == null) {
            val fresh = Walk(marker, isFresh = since == null, next = since ?: url(DELTA_LINES))
            synchronized(gate) { walk = fresh }
            active = fresh
        }
        for (turn in 0 until 3) {
            try {
                see(active!!, atlas)
                synchronized(gate) { walk = null }
                return listed(atlas)
            } catch (outdated: Outdated) {
                val nextUrl = if (turn == 0 && outdated.next != null && caller.isOurs(outdated.next)) outdated.next else url(DELTA_LINES)
                val fresh = Walk(atlas.marker, isFresh = true, next = nextUrl)
                synchronized(gate) { walk = fresh }
                active = fresh
            } catch (trouble: Trouble) {
                if (trouble.code != Trouble.Code.Busy && trouble.code != Trouble.Code.Offline && trouble.code != Trouble.Code.Slow) {
                    synchronized(gate) { walk = null }
                }
                throw trouble
            } catch (error: Exception) {
                synchronized(gate) { walk = null }
                throw error
            }
        }
        synchronized(gate) { walk = null }
        throw Trouble(Trouble.Code.BadServer, "$LABEL 的文件列表列到一半就作废了，下次再列")
    }

    private fun listed(atlas: Atlas): RemoteListing {
        val listing = RemoteListing(isWhole = true)
        for ((path, thing) in atlas.all) {
            if (thing.isFolder || Skipped.hidesPath(path)) continue
            if (thing.isFile && Paths.isSound(path)) {
                listing.files.add(RemoteFile(path, versionOf(thing)))
            } else {
                listing.unseen[path] = thing.why ?: "“${thing.name}”这个名字放不进文件夹"
            }
        }
        return listing
    }

    private suspend fun see(now: Walk, atlas: Atlas) {
        var isSaved = !now.isFresh || now.asked.isNotEmpty()
        while (true) {
            val next = now.next ?: break
            val reply = caller.ask(HttpRequest("GET", next))
            if (reply.status == 410 || (isSaved && (reply.status == 400 || reply.status == 404))) {
                throw Outdated(reply.headers["location"]?.let(::percentExact))
            }
            if (reply.status != 200) throw Engine.trouble(refusal(reply, "列目录"))
            val page = CloudJson.read(reply.body)
            val fresh = ArrayList<Thing>()
            for (item in page.list("value")) {
                val rawId = item.text("id") ?: throw CloudJson.broken()
                val id = own(rawId)
                if (id !in now.seen) now.order.add(id)
                if (item.get("deleted") == null) {
                    val parsed = readItem(item)
                    now.seen[id] = parsed
                    fresh.add(parsed)
                } else {
                    now.seen[id] = null
                }
            }
            if (now.isFresh) forget(fresh, now.seen, now.away, atlas.root)
            now.asked.add(next.toString())
            val more = page.text("@odata.nextLink")
            val delta = page.text("@odata.deltaLink")
            if (more != null) {
                val moreUrl = percentExact(more) ?: throw CloudJson.broken()
                if (moreUrl.toString() in now.asked) throw Trouble(Trouble.Code.BadServer, "服务器给的文件列表翻不完")
                now.next = moreUrl
            } else if (delta != null) {
                now.last = delta
                now.next = null
            } else {
                throw CloudJson.broken()
            }
            isSaved = false
        }
        val lastText = now.last ?: throw CloudJson.broken()
        val lastUrl = percentExact(lastText) ?: throw CloudJson.broken()
        if (!caller.isOurs(lastUrl)) throw CloudJson.broken()
        val drawn = drawnItems(now.seen, now.order, now.away, now.isFresh, atlas)
        atlas.settle(drawn, lastText)
        val kept = atlas.things.keys
        synchronized(gate) { spelled.entries.removeIf { it.value !in kept } }
    }

    private fun forget(fresh: List<Thing>, seen: MutableMap<String, Thing?>, away: MutableSet<String>, root: String) {
        fun isElsewhere(start: String): Boolean {
            var id = start
            repeat(1_000) {
                if (id == root) return false
                val folder = seen[id] ?: return false
                id = folder.up ?: return true
            }
            return false
        }
        for (thing in fresh) {
            val up = thing.up
            if (!thing.isFolder && up != null && isElsewhere(up)) {
                seen.remove(thing.id)
                away.add(up)
            }
        }
    }

    private suspend fun drawnItems(
        seen: Map<String, Thing?>,
        order: List<String>,
        away: Set<String>,
        isFresh: Boolean,
        atlas: Atlas,
    ): List<Thing> {
        val old = atlas.things
        val world = if (isFresh) HashMap() else HashMap(old)
        for ((id, entry) in seen) {
            if (entry != null) {
                world[id] = if (entry.up == null && old[id]?.up != null) entry.copy(up = old[id]?.up) else entry
            } else {
                world.remove(id)
            }
        }
        val rootItem = world[atlas.root]?.takeIf { it.isFolder } ?: throw lost()
        world[rootItem.id] = rootItem.copy(up = null)

        val inside = HashMap<String, Boolean>().apply { put(rootItem.id, true) }
        fun checkInside(id: String): Boolean {
            inside[id]?.let { return it }
            inside[id] = false
            val thing = world[id] ?: return false
            val up = thing.up ?: return false
            val above = world[up]?.takeIf { it.isFolder } ?: return false
            return checkInside(above.id).also { inside[id] = it }
        }

        val all = LinkedHashMap<String, Thing>()
        for (thing in world.values) if (checkInside(thing.id)) all[thing.id] = thing

        val queue = ArrayList(all.values.filter { it.isFolder && (if (isFresh) it.id in away else old[it.id] == null) }.map { it.id })
        var head = 0
        while (head < queue.size) {
            val folderId = queue[head++]
            for (thing in children(folderId, "列目录").orEmpty()) {
                if (thing.id in seen || thing.id in all) continue
                all[thing.id] = thing
                if (thing.isFolder) queue.add(thing.id)
            }
        }
        if (all.size > MOST_ITEMS) throw Trouble(Trouble.Code.TooLarge, "这个文件夹里的文件太多")
        for (id in seen.keys) {
            val thing = all[id]
            val before = old[id]
            if (thing != null && thing.isFile && thing.cTag == null && before?.cTag != null && before.eTag == thing.eTag) {
                all[id] = thing.copy(cTag = before.cTag)
            }
        }
        tellMissingCTags(all, old, order)
        return all.values.toList()
    }

    private suspend fun tellMissingCTags(all: MutableMap<String, Thing>, old: Map<String, Thing>, seen: List<String>) {
        var left = synchronized(gate) { mostAsked }
        val folderOrder = ArrayList<String>()
        val groups = LinkedHashMap<String, ArrayList<Thing>>()
        for (id in seen) {
            val thing = all[id] ?: continue
            val up = thing.up ?: continue
            if (!thing.isFile || thing.cTag != null) continue
            groups.getOrPut(up) { folderOrder.add(up); ArrayList() }.add(thing)
        }
        fun note(told: Thing) {
            val cTag = told.cTag ?: return
            val current = all[told.id] ?: return
            if (current.cTag == null && current.eTag == told.eTag) {
                all[told.id] = current.copy(cTag = cTag)
            }
        }
        for (folderId in folderOrder) {
            val items = groups[folderId].orEmpty()
            val isFew = items.size <= 2
            try {
                if (!isFew && synchronized(gate) { tellsInside } && left > 0) {
                    left -= 1
                    val inside = children(folderId, "列目录").orEmpty().filter { it.isFile }
                    val gives = inside.isEmpty() || inside.any { it.cTag != null }
                    synchronized(gate) { tellsInside = gives }
                    inside.forEach(::note)
                }
                if ((isFew || !synchronized(gate) { tellsInside }) && synchronized(gate) { tellsAlone }) {
                    val candidates = items.filter { thing ->
                        if (isFew) true
                        else {
                            val before = old[thing.id]
                            before?.hash != null && before.hash == thing.hash && before.size == thing.size
                        }
                    }
                    for (thing in candidates) {
                        if (!synchronized(gate) { tellsAlone } || left <= 0) break
                        left -= 1
                        val told = get(itemPath(thing.id), "列目录")?.takeIf { it.isFile } ?: continue
                        synchronized(gate) { tellsAlone = told.cTag != null }
                        note(told)
                    }
                }
            } catch (_: Refused) {
            } catch (trouble: Trouble) {
                if (trouble.isAway || trouble.code == Trouble.Code.Busy || trouble.code == Trouble.Code.BadCredentials) throw trouble
            }
            if (left <= 0) return
        }
    }

    private suspend fun children(id: String, doing: String): List<Thing>? {
        val all = ArrayList<Thing>()
        val asked = HashSet<String>()
        var next = url("${itemPath(id)}/children?\$top=200")
        while (true) {
            if (!asked.add(next.toString())) throw Trouble(Trouble.Code.BadServer, "服务器给的文件列表翻不完")
            val reply = caller.ask(HttpRequest("GET", next))
            if (reply.status == 404) return null
            if (reply.status != 200) throw Engine.trouble(refusal(reply, doing))
            val page = CloudJson.read(reply.body)
            for (item in page.list("value")) all.add(readItem(item))
            val more = page.text("@odata.nextLink") ?: return all
            next = percentExact(more) ?: throw CloudJson.broken()
        }
    }

    // 写

    override fun objection(path: String, size: Long): Trouble? {
        val atlas = currentAtlas
        if (atlas.find(path) != null) return null
        val currentOrigin = synchronized(gate) { origin }
        val top = path.substringBefore('/')
        OneDriveNames.problem(path, above = currentOrigin.path, isThere = top.isNotEmpty() && atlas.folderAt(top) != null)?.let {
            return Trouble(Trouble.Code.InvalidName, it)
        }
        if (synchronized(gate) { pathKey(path) in strayed }) {
            return Trouble(Trouble.Code.BadServer, "$LABEL 把“${Paths.name(path)}”存到了别处，换个名字再传")
        }
        return null
    }

    override suspend fun write(data: ByteArray, path: String, old: RemoteVersion?, traits: RemoteTraits): RemoteVersion {
        if (old == null) return create(data, path, traits.guards(null))
        val thing = same(path, old)
        if (data.isEmpty()) {
            remove(path, old, traits)
            return try {
                create(data, path, traits.guards(null))
            } catch (refused: Refused) {
                throw refused.trouble
            }
        }
        val doing = "存“$path”"
        var reply = resumed(path, data, if (traits.guardsWrites) old.tag else null, doing)
        if (reply == null) {
            val opened = guarded(thing, traits.guardsWrites, doing) { tag ->
                ask("POST", "${itemPath(thing.id)}/createUploadSession", body = OVER_SESSION, tag = tag)
            }
            if (opened.status == 404) throw Refused.Changed()
            if (!opened.isDone) throw refusal(opened, doing)
            reply = upload(lift(opened), data, path, old.tag, 0, doing)
        }
        return taken(reply, data, thing.up, thing.name, path, doing, thing.id)
    }

    private fun same(path: String, version: RemoteVersion): Thing {
        val thing = currentAtlas.find(path)
        if (thing == null || !thing.isFile || thing.tag == null || thing.tag != version.tag) throw Refused.Changed()
        return thing
    }

    private suspend fun create(data: ByteArray, path: String, isSure: Boolean): RemoteVersion {
        val doing = "存“$path”"
        val name = Paths.name(path)
        val atlas = currentAtlas
        atlas.near(path)?.let { (nearPath, nearThing) ->
            if (nearPath.canon() == path.canon() && nearThing.isFile) throw Refused.Changed()
            val msg = if (nearThing.isFile) "和对面的“${nearThing.name}”只差大小写，$LABEL 放不下两个" else "对面的“${nearThing.name}”已经是别的东西了，放不进去"
            throw Refused.No(Trouble(Trouble.Code.Exists, msg))
        }
        val folder = enter(Paths.folder(path))
        if (!isSure && get(itemPath(folder, name), doing) != null) throw Refused.Changed()
        val currentPiece = synchronized(gate) { piece }
        val reply = when {
            data.size <= currentPiece -> caller.ask(
                HttpRequest("PUT", url("${itemPath(folder, name)}:/content$KEEP_QUERY"), mapOf("Content-Type" to "application/octet-stream"), data),
            )
            else -> resumed(path, data, if (isSure) folder else null, doing) ?: run {
                val opened = ask("POST", "${itemPath(folder, name)}:/createUploadSession", body = FRESH_SESSION)
                if (opened.status == 404) throw Refused.Changed()
                if (opened.isDone) upload(lift(opened), data, path, folder, 0, doing) else opened
            }
        }
        if (reply.status == 404) throw Refused.Changed()
        return taken(reply, data, folder, name, path, doing)
    }

    private fun taken(reply: HttpReply, data: ByteArray, up: String?, name: String, path: String, doing: String, id: String? = null): RemoteVersion {
        if (reply.status != 200 && reply.status != 201) throw refusal(reply, doing)
        var thing = readItem(CloudJson.read(reply.body))
        val isPlaced = isIn(thing, up) && thing.name.canon() == name.canon()
        if (!thing.isFile || (if (id == null) !isPlaced else thing.id != id)) {
            if (id == null) synchronized(gate) { strayed.add(pathKey(path)) }
            throw Trouble(Trouble.Code.BadServer, "$doing：$LABEL 存到别处去了")
        }
        if (thing.up == null) thing = thing.copy(up = up)
        val atlas = currentAtlas
        atlas.put(thing)
        if (!isPlaced && !atlas.holds(thing.id)) throw Trouble(Trouble.Code.Other, "$doing：它刚被挪到别处去了，下次再传")
        val isOther = if (thing.hash == null) thing.size >= 0 && thing.size != data.size.toLong() else QuickXor.isOne(thing.hash) && QuickXor.of(data) != thing.hash
        return if (isOther) RemoteVersion.unknown else versionOf(thing)
    }

    private suspend fun resumed(path: String, data: ByteArray, over: String?, doing: String): HttpReply? {
        val key = pathKey(path)
        val half = synchronized(gate) { halves.remove(key) } ?: return null
        if (over == null || half.over != over || half.hash != Digest.version(data)) return null
        return try {
            val at = nextOffset(half.url, data.size) ?: return null
            upload(half.url, data, path, over, at, doing)
        } catch (trouble: Trouble) {
            if (trouble.isAway || trouble.code == Trouble.Code.Busy) {
                synchronized(gate) { halves.putIfAbsent(key, half) }
            }
            throw trouble
        }
    }

    private suspend fun nextOffset(url: HttpUrl, size: Int): Int? {
        val reply = caller.bare(HttpRequest("GET", url))
        if (!reply.isDone) return null
        val first = try {
            CloudJson.read(reply.body).array("nextExpectedRanges").firstOrNull() as? String
        } catch (_: Trouble) {
            null
        } ?: return null
        val from = first.substringBefore('-').toIntOrNull() ?: return null
        return from.takeIf { it in 0 until size }
    }

    private suspend fun sendSlice(url: HttpUrl, part: ByteArray, at: Int, all: Int): HttpReply = caller.bare(
        HttpRequest(
            "PUT",
            url,
            mapOf("Content-Range" to "bytes $at-${at + part.size - 1}/$all", "Content-Type" to "application/octet-stream"),
            part,
        ),
    )

    private suspend fun upload(url: HttpUrl, data: ByteArray, path: String, over: String?, start: Int, doing: String): HttpReply {
        var at = start
        var tries = 0
        var isGone = false
        val currentPiece = synchronized(gate) { piece }
        fun unfinished(): Trouble {
            isGone = true
            return Trouble(Trouble.Code.BadServer, "$doing：没有传完，下次再传")
        }
        try {
            while (true) {
                val size = minOf(currentPiece, data.size - at)
                val isLast = at + size == data.size
                var reply: HttpReply? = null
                var why: Trouble? = null
                try {
                    val slice = if (size == data.size) data else data.copyOfRange(at, at + size)
                    val got = sendSlice(url, slice, at, data.size)
                    reply = got
                    if (got.status >= 500 && got.status != 507) why = Engine.trouble(refusal(got, doing))
                } catch (trouble: Trouble) {
                    if (!trouble.isAway) throw trouble
                    why = trouble
                }
                if (why != null) {
                    if (isLast || tries >= PATIENCE) throw why
                    Caller.pause(tries)
                    tries += 1
                    at = nextOffset(url, data.size) ?: throw unfinished()
                    continue
                }
                val got = reply!!
                if (got.status == 202 && !isLast) {
                    at += size
                    continue
                }
                if (got.status == 416 && tries < PATIENCE) {
                    tries += 1
                    val next = nextOffset(url, data.size)
                    if (next != null && next != at) {
                        at = next
                        continue
                    }
                }
                if (got.status == 401 || got.status == 404) throw unfinished()
                if (got.isDone && got.status == 202) throw CloudJson.broken()
                return got
            }
        } catch (trouble: Trouble) {
            if (data.size > currentPiece && !isGone) {
                synchronized(gate) { halves[pathKey(path)] = Half(url, Digest.version(data), over) }
            }
            throw trouble
        }
    }

    private suspend fun guarded(
        thing: Thing,
        isSure: Boolean,
        doing: String,
        isWhole: Boolean = false,
        work: suspend (String?) -> HttpReply,
    ): HttpReply {
        fun pick(one: Thing): String? = if (isWhole) one.eTag ?: one.cTag else one.tag
        suspend fun nowTag(): String? {
            val now = get(itemPath(thing.id), doing)
            if (isStill(thing, now)) return pick(now!!)
            if (now != null) currentAtlas.put(if (now.up == null) now.copy(up = thing.up) else now)
            throw Refused.Changed()
        }
        var tag = if (isSure) pick(thing) else nowTag()
        var reply = work(tag)
        if (reply.status != 412) return reply
        tag = nowTag()
        reply = work(tag)
        if (reply.status != 412) return reply
        if (isWhole && isSure && thing.cTag != null && thing.cTag != tag) {
            nowTag()
            reply = work(thing.cTag)
            if (reply.status != 412) return reply
        }
        if (isSure) throw Refused.Changed()
        if (nowTag() != tag) throw Refused.Changed()
        return work(null)
    }

    override suspend fun remove(path: String, version: RemoteVersion, traits: RemoteTraits) {
        val thing = same(path, version)
        val doing = "删“$path”"
        val atlas = currentAtlas
        if (!traits.guardsRemoval && get(itemPath(thing.id), doing) == null) {
            atlas.drop(thing.id)
            return
        }
        val reply = guarded(thing, traits.guardsRemoval, doing, isWhole = true) { tag ->
            ask("DELETE", itemPath(thing.id), tag = tag)
        }
        if (!reply.isDone && reply.status != 404) throw refusal(reply, doing)
        if (reply.isDone && reply.body.isNotEmpty()) throw CloudJson.broken()
        atlas.drop(thing.id)
    }

    override suspend fun move(from: String, to: String, version: RemoteVersion, traits: RemoteTraits): RemoteVersion {
        val thing = same(from, version)
        val doing = "给“$from”换名字"
        val atlas = currentAtlas
        atlas.near(to)?.let { (_, nearThing) -> if (nearThing.id != thing.id) throw Refused.Changed() }
        val folder = enter(Paths.folder(to))
        val name = Paths.name(to)
        val body = "{\"parentReference\":{\"id\":${CloudJson.quote(folder)}},\"name\":${CloudJson.quote(name)}}"
        if (!traits.guardsNewMove) {
            get(itemPath(folder, name), doing)?.let { if (it.id != thing.id) throw Refused.Changed() }
        }
        val reply = guarded(thing, traits.guardsWrites, doing, isWhole = true) { tag ->
            ask("PATCH", itemPath(thing.id) + KEEP_QUERY, body = body, tag = tag)
        }
        if (reply.status == 404) throw Refused.Changed()
        if (!reply.isDone) throw refusal(reply, doing)
        var now = readItem(CloudJson.read(reply.body))
        if (now.id != thing.id || !isIn(now, folder) || now.name.canon() != name.canon()) {
            throw Trouble(Trouble.Code.BadServer, "$doing：$LABEL 换成了别的名字")
        }
        now = now.copy(up = folder, cTag = now.cTag ?: thing.cTag)
        atlas.put(now)
        return if (thing.cTag != null && now.cTag == thing.cTag) versionOf(now) else RemoteVersion.unknown
    }

    private suspend fun enter(path: String): String {
        currentAtlas.folderAt(path)?.let { return it }
        return making.withLock { makeFolderChain(path) }
    }

    private suspend fun makeFolderChain(folder: String): String {
        val atlas = currentAtlas
        atlas.folderAt(folder)?.let { return it }
        fun taken(p: String) = Refused.No(Trouble(Trouble.Code.Exists, "对面的“${Paths.name(p)}”已经是别的东西了，放不进去"))
        if (atlas.near(folder) != null) throw taken(folder)
        val up = makeFolderChain(Paths.folder(folder))
        val name = Paths.name(folder)
        val doing = "新建文件夹“$folder”"
        val reply = ask("POST", "${itemPath(up)}/children", body = folderBody(name))
        if (reply.status == 404) throw Refused.Changed()
        if (reply.status == 409) {
            val there = get(itemPath(up, name), doing) ?: throw Refused.Changed()
            if (!there.isFolder) throw taken(folder)
            return there.id
        }
        if (!reply.isDone) throw refusal(reply, doing)
        var made = readItem(CloudJson.read(reply.body))
        if (!made.isFolder || !isIn(made, up) || made.name.canon() != name.canon()) {
            throw Trouble(Trouble.Code.BadServer, "$doing：$LABEL 建到别处去了")
        }
        made = made.copy(up = up)
        atlas.put(made)
        return made.id
    }

    // 挑文件夹

    override suspend fun folders(): List<CloudFolder> {
        val current = synchronized(gate) { origin }
        val all = children(current.id.ifEmpty { "root" }, "看有哪些文件夹") ?: throw lost()
        return all.filter { it.isFolder && !Skipped.hides(it.name) }
            .sortedBy { it.name.canon() }
            .map { folder(it, current) }
    }

    override suspend fun makeFolder(name: String): CloudFolder {
        val current = synchronized(gate) { origin }
        val problem = OneDriveNames.problem(name, above = current.path)
        if ('/' in name || problem != null) throw Trouble(Trouble.Code.InvalidName, problem ?: "名字里不能有 /")
        val target = current.id.ifEmpty { "root" }
        val reply = ask("POST", "${itemPath(target)}/children", body = folderBody(name))
        if (reply.status == 404) throw lost()
        if (reply.status == 409) throw Trouble(Trouble.Code.Exists, "已经有“$name”了")
        if (!reply.isDone) throw Engine.trouble(refusal(reply, "新建文件夹“$name”"))
        return folder(readItem(CloudJson.read(reply.body)), current)
    }

    private fun folder(thing: Thing, base: Place.Origin.OneDrive) =
        CloudFolder(thing.name, Place.Origin.OneDrive(thing.id, Paths.join(base.path, thing.name), base.isChina))

    // 试

    override suspend fun probe(isWriting: Boolean): RemoteTraits {
        val current = synchronized(gate) { origin }
        val place = get(if (current.id.isEmpty()) "/root" else itemPath(current.id), "打开这个文件夹")
        if (place == null || !place.isFolder) throw lost()
        if (current.id.isEmpty()) {
            val newAtlas = Atlas(place.id)
            val savedLedger = synchronized(gate) {
                origin = origin.copy(id = place.id)
                atlas = newAtlas
                ledger
            }
            savedLedger?.let(newAtlas::use)
        }
        if (!isWriting) return RemoteTraits()
        val rootId = synchronized(gate) { origin.id }
        return Answer.agreed({ it.guardsWrites && it.guardsRemoval && it.guardsNewMove }) {
            val doing = "试着写一个文件"
            val folderName = TRIAL_PREFIX + UUID.randomUUID().toString().replace("-", "").lowercase(Locale.ROOT)
            val reply = ask("POST", "${itemPath(rootId)}/children", body = folderBody(folderName))
            if (!reply.isDone) throw Engine.trouble(refusal(reply, doing))
            val trialFolder = readItem(CloudJson.read(reply.body)).id
            try {
                runTrial(trialFolder, doing)
            } finally {
                try {
                    ask("DELETE", itemPath(trialFolder))
                } catch (_: Exception) {
                }
            }
        }
    }

    private suspend fun runTrial(folder: String, doing: String): RemoteTraits {
        val one = "1".toByteArray()
        val two = "22".toByteArray()
        suspend fun putNew(name: String, keep: Boolean = true): HttpReply = caller.ask(
            HttpRequest(
                "PUT",
                url("${itemPath(folder, name)}:/content${if (keep) KEEP_QUERY else ""}"),
                mapOf("Content-Type" to "application/octet-stream"),
                if (keep) one else one + two,
            ),
        )
        suspend fun openSession(thing: Thing, tag: String): HttpReply =
            ask("POST", "${itemPath(thing.id)}/createUploadSession", body = OVER_SESSION, tag = tag)
        suspend fun rename(thing: Thing, name: String): HttpReply =
            ask("PATCH", itemPath(thing.id) + KEEP_QUERY, body = "{\"parentReference\":{\"id\":${CloudJson.quote(folder)}},\"name\":${CloudJson.quote(name)}}")

        val made = putNew("a.md")
        if (made.status != 201) throw Engine.trouble(refusal(made, doing))
        val first = readItem(CloudJson.read(made.body))
        val firstTag = first.tag
        if (!isIn(first, folder) || first.name != "a.md" || firstTag == null) throw Answer.unreadable()
        val isKept = putNew("a.md").status == 409
        var early = openSession(first, firstTag)
        if (early.status == 412) {
            get(itemPath(first.id), doing)?.tag?.let { early = openSession(first, it) }
        }
        if (!early.isDone) return RemoteTraits(tellsTag = true)
        val written = putNew("a.md", keep = false)
        if (!written.isDone) throw Engine.trouble(refusal(written, doing))
        val between = readItem(CloudJson.read(written.body))
        val isLate = Answer.of(sendSlice(lift(early), one, 0, one.size)) == Answer.REFUSED
        val tag = if (isLate && between.tag != null) between.tag!! else get(itemPath(first.id), doing)?.tag ?: throw Answer.unreadable()
        val opened = openSession(first, tag)
        if (!opened.isDone) return RemoteTraits(tellsTag = true)
        val put = sendSlice(lift(opened), two, 0, two.size)
        if (put.status == 409 || put.status == 412) throw Trouble(Trouble.Code.BadServer, "$LABEL 不让换掉已经有的文件（${put.status}）")
        if (put.status != 200 && put.status != 201) throw Engine.trouble(refusal(put, doing))
        val second = readItem(CloudJson.read(put.body))
        val isHeld = isLate && second.tag != firstTag && openSession(first, firstTag).status == 412
        val stays = ask("DELETE", itemPath(first.id), tag = firstTag).status == 412
        val content = caller.fetch(HttpRequest("GET", url("${itemPath(first.id)}/content")))
        val isWhole = content.isDone && content.body.contentEquals(two)
        val other = putNew("b.md")
        if (!other.isDone) throw Engine.trouble(refusal(other, doing))
        val third = readItem(CloudJson.read(other.body))
        val isTaken = rename(third, "a.md").status == 409
        val canMove = rename(third, "c.md").isDone
        val isSure = isKept && isHeld && stays && isWhole && isTaken
        return RemoteTraits(guardsWrites = isSure, guardsRemoval = isSure, canMove = canMove, guardsNewMove = isSure, tellsTag = true)
    }

    companion object {
        const val LABEL = "OneDrive"
        const val TRIAL_PREFIX = ".markio-probe-"
        const val DEFAULT_SLICE = 32 * 320 * 1024
        private const val DELTA_LINES = "/root/delta"
        private const val MOST_ITEMS = 200_000
        private const val PATIENCE = 5
        private const val KEEP_QUERY = "?@microsoft.graph.conflictBehavior=fail"
        private const val FRESH_SESSION = "{\"item\":{\"@microsoft.graph.conflictBehavior\":\"fail\"}}"
        private const val OVER_SESSION = "{\"item\":{\"@microsoft.graph.conflictBehavior\":\"replace\"}}"

        fun pathKey(path: String): String = path.canon()

        /** 编号里可能有叹号，那是能原样写的。 */
        fun itemPath(id: String): String = "/items/" + percentEncodeAll(id).replace("%21", "!")

        /** 一个文件夹里叫这个名字的。 */
        fun itemPath(folder: String, name: String): String = "${itemPath(folder)}:/${percentEncodeAll(name)}"

        fun folderBody(name: String): String =
            "{\"name\":${CloudJson.quote(name)},\"folder\":{},\"@microsoft.graph.conflictBehavior\":\"fail\"}"

        fun lost() = Trouble(Trouble.Code.NotFound, "$LABEL 里找不到这个文件夹了")

        fun isIn(thing: Thing, up: String?): Boolean = thing.up == null || thing.up == up

        fun versionOf(thing: Thing): RemoteVersion {
            val tag = thing.tag ?: return RemoteVersion(size = thing.size, modified = thing.modified)
            val trustedHash = if (!Paths.isDoc(thing.name) && QuickXor.isOne(thing.hash)) thing.hash else null
            return RemoteVersion(tag = tag, size = thing.size, modified = thing.modified, isSettled = true, hash = trustedHash)
        }

        private fun lift(opened: HttpReply): HttpUrl =
            CloudJson.read(opened.body).text("uploadUrl")?.let(::percentExact) ?: throw CloudJson.broken()

        private fun isStill(thing: Thing, now: Thing?): Boolean {
            if (now == null || !now.isFile || !isIn(now, thing.up) || now.name != thing.name) return false
            if (thing.cTag != null && now.cTag != null) return thing.cTag == now.cTag
            if (thing.eTag != null && now.eTag != null && thing.eTag == now.eTag) return true
            return !Paths.isDoc(thing.name) && QuickXor.isOne(thing.hash) && thing.hash == now.hash && thing.size == now.size
        }

        fun refusal(reply: HttpReply, doing: String): Exception {
            val code = CloudJson.maybe(reply.body)?.get("error")?.text("code")
            if (reply.status == 409 || reply.status == 412) return Refused.Changed()
            return when {
                code == "quotaLimitReached" || code == "insufficientStorage" ->
                    Refused.No(Trouble(Trouble.Code.Full, "$LABEL 没有空间了"))
                (code == "resourceLocked" || code == "notAllowed") && (reply.status == 403 || reply.status == 423) ->
                    Refused.No(Trouble(Trouble.Code.Other, "$doing：正被别的程序占着，过一会儿再试"))
                reply.status == 400 ->
                    Refused.No(Trouble(Trouble.Code.InvalidName, "$doing：$LABEL 不收（${code ?: "400"}）"))
                else -> reply.refusal(doing)
            }
        }
    }
}

/** OneDrive 不收的名字。本地就叫这个的不替人改名，说清楚为什么。 */
internal object OneDriveNames {
    private const val UNUSABLE = "\"*:<>?/\\|"
    private const val LONGEST = 400
    private val RESERVED: Set<String> = buildSet {
        addAll(listOf(".LOCK", "CON", "PRN", "AUX", "NUL", "_VTI_", "DESKTOP.INI"))
        for (port in listOf("COM", "LPT")) for (digit in 0..9) add("$port$digit")
    }

    fun problem(path: String, above: String = "", isThere: Boolean = false): String? {
        val segments = path.split('/')
        val top = segments.firstOrNull().orEmpty()
        if (above.isEmpty() && !isThere && top.equals("forms", ignoreCase = true)) {
            return "“$top”是 OneDrive 留着自己用的名字"
        }
        for (name in segments) {
            name.firstOrNull { it in UNUSABLE }?.let { bad -> return "OneDrive 的名字里不能有 $bad" }
            if (name.isEmpty() || name.first() == ' ' || name.last() == ' ') {
                return "OneDrive 的名字开头结尾不能是空格"
            }
            if (name.uppercase(Locale.ROOT) in RESERVED || name.startsWith("~$") || name.contains("_vti_", ignoreCase = true)) {
                return "“$name”是 OneDrive 留着自己用的名字"
            }
            if (name.length > 255) return "名字太长，OneDrive 放不下"
        }
        val total = (if (above.isEmpty()) 0 else above.length + 1) + path.length
        return if (total > LONGEST) "连文件夹一共超过 $LONGEST 个字，OneDrive 放不下" else null
    }
}
