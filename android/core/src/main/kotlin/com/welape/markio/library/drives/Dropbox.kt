package com.welape.markio.library.drives

import com.welape.markio.library.Answer
import com.welape.markio.library.CloudFolder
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
import com.welape.markio.text.canon
import java.util.Locale
import java.util.UUID
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import okhttp3.HttpUrl.Companion.toHttpUrl

/**
 * Dropbox 里的一个文件夹。
 *
 * 它按位置认东西，不分大小写，拿全小写的位置当编号。版本看 `rev`，写和删都能带着；挪地方不能，只防得住新名字被占。
 */
internal class Dropbox(
    initial: Place.Origin.Dropbox,
    key: Key,
    transport: Transport,
) : Remote, Browsing, Listening {
    val caller: Caller
    val atlas = Atlas("")
    val origin: Place.Origin.Dropbox
    private val depth: Int
    private val gate = Any()
    private val writing = Mutex()
    private var canWrite = false
    var pieces: Pair<Int, Int> = DEFAULT_SLICE to DEFAULT_LARGE
    private val halves = HashMap<String, Half>()
    private var walk: Walk? = null

    private class Half(val session: String, val at: Int, val hash: String)

    private class Walk(val marker: String?, val isFresh: Boolean, val all: HashMap<String, Thing>) {
        var next: String? = if (isFresh) null else marker
        var isGone = false
        val asked = HashSet<String>()
    }

    init {
        val trimmed = initial.path.trim('/')
        origin = Place.Origin.Dropbox(
            path = if (trimmed.isEmpty()) "" else "/$trimmed",
            account = key.account ?: initial.account,
        )
        caller = Caller(LABEL, "dropbox", key, transport, listOf("api.dropboxapi.com", "content.dropboxapi.com"))
        depth = if (trimmed.isEmpty()) 0 else trimmed.split('/').size
    }

    override val identity: String
        get() = "dropbox|${origin.account}|${origin.path.lowercase(Locale.ROOT).canon()}"

    override val settled: Place.Origin get() = origin
    override val isExact: Boolean get() = true
    override val hasOwnTags: Boolean get() = true
    override val isCaseBlind: Boolean get() = true

    override fun spell(path: String): String = atlas.spell(path)

    override fun use(ledger: Ledger, isWriting: Boolean) {
        synchronized(gate) { canWrite = isWriting }
        atlas.use(ledger)
    }

    override fun hashOf(data: ByteArray): String = ContentHash.of(data)

    // 问

    private fun full(path: String): String = "${origin.path}/$path"

    private suspend fun ask(what: String, body: String): HttpReply {
        val reply = caller.ask(
            HttpRequest("POST", (API_BASE + what).toHttpUrl(), mapOf("Content-Type" to "application/json"), body.toByteArray(Charsets.UTF_8)),
        )
        return heard(reply)
    }

    private fun heard(reply: HttpReply): HttpReply {
        if ("too_many_write_operations" in tags(reply)) throw caller.rest()
        return reply
    }

    /** 传内容的两样，参数写在头里，只能用 ASCII。 */
    private suspend fun carry(what: String, argument: String, data: ByteArray?): HttpReply {
        val headers = LinkedHashMap<String, String>()
        headers["Dropbox-API-Arg"] = argument
        if (data != null) headers["Content-Type"] = "application/octet-stream"
        val reply = caller.ask(HttpRequest("POST", (CONTENT_BASE + what).toHttpUrl(), headers, data))
        return heard(reply)
    }

    private fun readItem(item: CloudJson): Thing {
        val lower = item.text("path_lower") ?: throw CloudJson.broken()
        val name = item.text("name") ?: throw CloudJson.broken()
        val id = rest(lower)
        val isFolder = item.text(".tag") == "folder"
        val why = if (!isFolder && item.flag("is_downloadable") == false) "$LABEL 的在线文档，没有动它" else null
        return Thing(
            id = id,
            up = above(id),
            name = name,
            kind = if (isFolder) Thing.Sort.Folder else if (why == null) Thing.Sort.File else Thing.Sort.Odd,
            cTag = item.text("rev"),
            hash = item.text("content_hash"),
            size = item.long("size") ?: -1L,
            modified = item.date("server_modified"),
            why = why,
        )
    }

    /** 从来源这一层往里算的位置，拿它当编号，它自己是空的。 */
    private fun rest(lower: String): String {
        if (depth == 0) return lower.removePrefix("/")
        var idx = 0
        repeat(depth) {
            if (idx >= lower.length) return ""
            val nextSlash = lower.indexOf('/', idx + 1)
            if (nextSlash < 0) return ""
            idx = nextSlash
        }
        return if (idx + 1 <= lower.length) lower.substring(idx + 1) else ""
    }

    // 看

    override suspend fun look(path: String): RemoteVersion? =
        get(path)?.takeIf { it.isFile }?.let(::versionOf)

    private suspend fun get(path: String): Thing? {
        val reply = ask("get_metadata", "{\"path\":${CloudJson.quote(full(path))}}")
        if ("not_found" in tags(reply)) return null
        if (reply.status != 200) throw refusal(reply, "看“$path”")
        return readItem(CloudJson.read(reply.body))
    }

    override suspend fun read(path: String, listed: RemoteVersion?): Remote.Read {
        val doing = "取“$path”"
        fun short() = Trouble(Trouble.Code.BadServer, "$doing：没有收全，下次再取")
        val reply = carry("download", "{\"path\":${CloudJson.quote(full(path), isPlain = true)}}", null)
        if ("not_found" in tags(reply)) throw Refused.Changed()
        if (reply.status != 200) throw if (reply.isDone) short() else refusal(reply, doing)
        val about = reply.headers["dropbox-api-result"] ?: throw short()
        val thing = readItem(CloudJson.read(about.toByteArray(Charsets.UTF_8)))
        if ((thing.size >= 0 && thing.size != reply.body.size.toLong()) || (ContentHash.isOne(thing.hash) && ContentHash.of(reply.body) != thing.hash)) {
            throw short()
        }
        if (atlas.find(path)?.cTag != thing.cTag) putWithAncestors(thing, path)
        return Remote.Read(reply.body, versionOf(thing))
    }

    // 列目录

    override suspend fun list(): RemoteListing {
        val before = halfway().mapTo(HashSet()) { it.second.id }
        val marker = atlas.marker
        val existing = synchronized(gate) {
            if (walk?.marker != marker) walk = null
            walk
        }
        try {
            val startWalk = existing ?: Walk(marker, isFresh = marker == null, all = if (marker == null) HashMap() else HashMap(atlas.things))
            if (!see(startWalk)) {
                see(Walk(atlas.marker, isFresh = true, all = HashMap()))
            }
            synchronized(gate) { walk = null }
        } catch (trouble: Trouble) {
            if (!trouble.isAway && trouble.code != Trouble.Code.Busy) synchronized(gate) { walk = null }
            throw trouble
        } catch (error: Exception) {
            synchronized(gate) { walk = null }
            throw error
        }
        if (synchronized(gate) { canWrite }) mend(before)
        return listed()
    }

    private fun listed(): RemoteListing {
        val listing = RemoteListing(isWhole = true)
        for ((path, thing) in atlas.all) {
            aim(thing)?.let { aimName -> listing.unseen[Paths.join(Paths.folder(path), aimName)] = "对面正在给它换名字" }
            if (thing.isFolder || Skipped.hidesPath(path)) continue
            if (thing.isFile && Paths.isSound(path)) {
                listing.files.add(RemoteFile(path, versionOf(thing)))
            } else {
                listing.unseen[path] = thing.why ?: "“${thing.name}”这个名字放不进文件夹"
            }
        }
        return listing
    }

    private suspend fun see(now: Walk): Boolean {
        val doing = "列目录"
        val isResumed = synchronized(gate) {
            val resumed = (walk === now) && now.asked.isNotEmpty()
            walk = now
            resumed
        }
        var isFirst = true
        while (true) {
            val cursor = now.next
            val reply = if (cursor != null) {
                ask("list_folder/continue", "{\"cursor\":${CloudJson.quote(cursor)}}")
            } else {
                ask("list_folder", "{\"path\":${CloudJson.quote(origin.path)},\"recursive\":true,\"include_deleted\":false,\"limit\":2000}")
            }
            val replyTags = tags(reply)
            if ("reset" in replyTags) {
                if (now.isFresh && !isResumed) throw Trouble(Trouble.Code.BadServer, "$LABEL 的标记刚给就作废了")
                return false
            }
            if ("not_found" in replyTags) throw lost()
            if (now.next != null && isFirst && reply.status == 400) return false
            if (reply.status != 200) throw Engine.trouble(refusal(reply, doing))
            val page = CloudJson.read(reply.body)
            for (entry in page.list("entries")) apply(entry, now)
            val nextCursor = page.text("cursor") ?: throw CloudJson.broken()
            val hasMore = page.flag("has_more") ?: throw CloudJson.broken()
            now.next = nextCursor
            if (now.all.size > MOST_ITEMS) throw Trouble(Trouble.Code.TooLarge, "这个文件夹里的文件太多")
            if (!hasMore) {
                if (now.isGone) throw lost()
                atlas.settle(now.all.values, nextCursor)
                return true
            }
            if (!now.asked.add(nextCursor)) throw Trouble(Trouble.Code.BadServer, "服务器给的文件列表翻不完")
            isFirst = false
        }
    }

    private fun apply(entry: CloudJson, now: Walk) {
        val lower = entry.text("path_lower") ?: throw CloudJson.broken()
        val id = rest(lower)
        if (id.isEmpty()) {
            now.isGone = entry.text(".tag") == "deleted"
            if (now.isGone) now.all.clear()
            return
        }
        fun clear(thing: Thing) {
            if (!thing.isFolder) return
            val inside = thing.id + "/"
            now.all.keys.toList().forEach { if (it.startsWith(inside)) now.all.remove(it) }
        }
        when (entry.text(".tag")) {
            "deleted" -> {
                now.all.remove(id)?.let(::clear)
                return
            }
            "folder" -> Unit
            "file" -> now.all[id]?.let(::clear)
            else -> throw CloudJson.broken()
        }
        now.isGone = false
        now.all[id] = readItem(entry)
        val shown = entry.text("path_display").orEmpty().split('/')
        var up = above(id)
        var at = shown.size - 2
        while (up != atlas.root && now.all[up] == null) {
            val folderName = if (at > 0 && at < shown.size && shown[at].isNotEmpty()) shown[at] else Paths.name(up)
            now.all[up] = Thing(id = up, up = above(up), name = folderName, kind = Thing.Sort.Folder)
            up = above(up)
            at -= 1
        }
    }

    private fun halfway(): List<Pair<String, Thing>> = atlas.all.filter { aim(it.second) != null }

    private suspend fun mend(before: Set<String>) {
        for ((path, thing) in halfway()) {
            if (thing.id !in before) continue
            try {
                finishHalfway(path, thing)
            } catch (_: Refused) {
            } catch (trouble: Trouble) {
                if (trouble.isAway || trouble.code == Trouble.Code.Busy || trouble.code == Trouble.Code.BadCredentials) throw trouble
            }
        }
    }

    private suspend fun finishHalfway(path: String, thing: Thing) {
        val targetName = aim(thing) ?: return
        val goal = Paths.join(Paths.folder(path), targetName)
        val there = atlas.near(goal)
        if (there != null && there.second.isFile && ContentHash.isOne(thing.hash) && there.second.hash == thing.hash) {
            deleteFile(path, thing, isGuarded = true)
            return
        }
        val chosen = Paths.numbered(goal).first { atlas.near(it) == null }
        shift(path, chosen, thing, isSure = false)
    }

    // 写

    override fun objection(path: String, size: Long): Trouble? {
        if (atlas.find(path) == null) problem(path)?.let { return Trouble(Trouble.Code.InvalidName, it) }
        return null
    }

    private fun same(path: String, version: RemoteVersion): Thing {
        val thing = atlas.find(path)
        if (thing == null || !thing.isFile || thing.cTag == null || thing.cTag != version.tag) throw Refused.Changed()
        return thing
    }

    override suspend fun write(data: ByteArray, path: String, old: RemoteVersion?, traits: RemoteTraits): RemoteVersion {
        val doing = "存“$path”"
        if (old != null) {
            same(path, old)
        } else {
            atlas.near(path)?.let { (nearPath, nearThing) ->
                if (nearPath.canon() == path.canon() && nearThing.isFile) throw Refused.Changed()
                val msg = if (nearThing.isFile) "和对面的“${nearThing.name}”只差大小写，$LABEL 放不下两个" else "对面的“${nearThing.name}”已经是别的东西了，放不进去"
                throw Refused.No(Trouble(Trouble.Code.Exists, msg))
            }
        }
        return writing.withLock {
            val needsCheck = if (old == null) !traits.guards(null) else !traits.guardsWrites
            if (needsCheck) {
                val now = get(path)
                if (now?.cTag != old?.tag || (now != null && !now.isFile)) throw Refused.Changed()
            }
            val mode = if (old == null) "\"add\"" else "{\".tag\":\"update\",\"update\":${CloudJson.quote(old.tag!!)}}"
            val commit = "{\"path\":${CloudJson.quote(full(path), isPlain = true)},\"mode\":$mode,\"autorename\":false,\"strict_conflict\":true,\"mute\":true}"
            val (_, whole) = synchronized(gate) { pieces }
            val reply = if (data.size <= whole) carry("upload", commit, data) else uploadLarge(data, commit, path, doing)
            if (reply.status != 200) throw refusal(reply, doing)
            val thing = readItem(CloudJson.read(reply.body))
            if (thing.name.lowercase(Locale.ROOT).canon() != Paths.name(path).lowercase(Locale.ROOT).canon()) {
                throw Trouble(Trouble.Code.BadServer, "$doing：$LABEL 存成了别的名字")
            }
            putWithAncestors(thing, path)
            if (ContentHash.isOne(thing.hash) && ContentHash.of(data) != thing.hash) RemoteVersion.unknown else versionOf(thing)
        }
    }

    private fun putWithAncestors(thing: Thing, path: String) {
        var up = thing.up
        var folder = Paths.folder(path)
        while (up != null && up != atlas.root && atlas.folderAt(folder) == null) {
            atlas.put(Thing(id = up, up = above(up), name = Paths.name(folder), kind = Thing.Sort.Folder))
            up = above(up)
            folder = Paths.folder(folder)
        }
        atlas.put(thing)
    }

    private suspend fun uploadLarge(data: ByteArray, commit: String, path: String, doing: String): HttpReply {
        val hash = ContentHash.of(data)
        val key = pathKey(path)
        val half = synchronized(gate) { halves.remove(key)?.takeIf { it.hash == hash } }
        val (pieceSize, _) = synchronized(gate) { pieces }
        var session = half?.session
        var at = half?.at ?: 0
        var tries = 0

        suspend fun sendSlice(part: ByteArray, isLast: Boolean, sessionId: String?, offset: Int): HttpReply {
            if (sessionId == null) return carry("upload_session/start", "{\"close\":false}", part)
            val cursor = "\"cursor\":{\"session_id\":${CloudJson.quote(sessionId, isPlain = true)},\"offset\":$offset}"
            return if (isLast) carry("upload_session/finish", "{$cursor,\"commit\":$commit}", part)
            else carry("upload_session/append_v2", "{$cursor,\"close\":false}", part)
        }

        fun correctOffset(reply: HttpReply): Int? {
            if (reply.status != 409) return null
            val error = CloudJson.maybe(reply.body)?.get("error") ?: return null
            val offset = error.int("correct_offset") ?: error.get("lookup_failed")?.int("correct_offset") ?: return null
            return maxOf(0, offset)
        }

        try {
            while (true) {
                val size = minOf(pieceSize, data.size - at)
                val isLast = session != null && (at + size == data.size)
                val slice = data.copyOfRange(at, at + size)
                val reply = try {
                    sendSlice(slice, isLast, session, at)
                } catch (trouble: Trouble) {
                    if (!trouble.isAway || isLast || tries >= PATIENCE) throw trouble
                    Caller.pause(tries)
                    tries += 1
                    continue
                }
                if (reply.status >= 500) {
                    if (isLast || tries >= PATIENCE) throw Engine.trouble(refusal(reply, doing))
                    Caller.pause(tries)
                    tries += 1
                    continue
                }
                val right = if (session != null) correctOffset(reply) else null
                if (right != null && right > at && right <= data.size && tries < PATIENCE) {
                    tries += 1
                    at = right
                    continue
                }
                if (isLast && "lookup_failed" !in tags(reply)) return reply
                if (session == null) {
                    if (reply.status != 200) return reply
                    session = CloudJson.read(reply.body).text("session_id") ?: throw CloudJson.broken()
                    at = size
                    continue
                }
                if (reply.status == 200) {
                    at += size
                    continue
                }
                session = null
                if (reply.status == 409) throw Trouble(Trouble.Code.BadServer, "$doing：没有传完，下次再传")
                return reply
            }
        } catch (trouble: Trouble) {
            session?.let { s -> synchronized(gate) { halves[key] = Half(s, at, hash) } }
            throw trouble
        }
    }

    override suspend fun remove(path: String, version: RemoteVersion, traits: RemoteTraits) {
        val thing = same(path, version)
        deleteFile(path, thing, traits.guardsRemoval)
    }

    private suspend fun deleteFile(path: String, thing: Thing, isGuarded: Boolean) = writing.withLock {
        if (!isGuarded) {
            get(path)?.let { if (it.cTag != thing.cTag) throw Refused.Changed() }
        }
        val reply = ask("delete_v2", "{\"path\":${CloudJson.quote(full(path))},\"parent_rev\":${CloudJson.quote(thing.cTag!!)}}")
        if (!reply.isDone && "not_found" !in tags(reply)) throw refusal(reply, "删“$path”")
        if (reply.isDone && CloudJson.read(reply.body).get("metadata") == null) throw CloudJson.broken()
        atlas.drop(thing.id)
    }

    override suspend fun move(from: String, to: String, version: RemoteVersion, traits: RemoteTraits): RemoteVersion {
        val thing = same(from, version)
        atlas.near(to)?.let { (_, nearThing) -> if (nearThing.id != thing.id) throw Refused.Changed() }
        if (from.canon().lowercase(Locale.ROOT) != to.canon().lowercase(Locale.ROOT)) {
            return shift(from, to, thing, traits.guardsNewMove)
        }
        val aside = Paths.join(Paths.folder(from), ASIDE_PREFIX + Paths.name(to))
        shift(from, aside, thing, traits.guardsNewMove)
        val parked = atlas.find(aside) ?: throw CloudJson.broken()
        val now = try {
            shift(aside, to, parked, traits.guardsNewMove)
        } catch (refused: Refused) {
            throw refused.trouble
        }
        return if (now.tag != null && atlas.find(to)?.hash == thing.hash) now else RemoteVersion.unknown
    }

    private suspend fun shift(from: String, to: String, thing: Thing, isSure: Boolean): RemoteVersion = writing.withLock {
        val doing = "给“$from”换名字"
        if (!isSure && get(to) != null) throw Refused.Changed()
        val body = "{\"from_path\":${CloudJson.quote(full(from))},\"to_path\":${CloudJson.quote(full(to))},\"autorename\":false,\"allow_ownership_transfer\":false}"
        val reply = ask("move_v2", body)
        if ("not_found" in tags(reply)) throw Refused.Changed()
        if (reply.status != 200) throw refusal(reply, doing)
        val metadata = CloudJson.read(reply.body).get("metadata") ?: throw CloudJson.broken()
        val now = readItem(metadata)
        atlas.drop(thing.id)
        putWithAncestors(now, to)
        if (thing.hash != null && now.hash == thing.hash) versionOf(now) else RemoteVersion.unknown
    }

    // 等着它说变了

    override val isReady: Boolean get() = atlas.marker != null

    override suspend fun listen(): Pair<Boolean, Double> {
        val marker = atlas.marker ?: throw Trouble(Trouble.Code.Other, "还没有列过目录")
        val req = HttpRequest(
            "POST",
            (NOTIFY_BASE + "list_folder/longpoll").toHttpUrl(),
            mapOf("Content-Type" to "application/json"),
            "{\"cursor\":${CloudJson.quote(marker)},\"timeout\":60}".toByteArray(Charsets.UTF_8),
        )
        val reply = caller.bare(req)
        if (reply.status == 409) return true to 0.0
        if (reply.status != 200) throw Engine.trouble(refusal(reply, "等着对面说变了"))
        val page = CloudJson.read(reply.body)
        val changes = page.flag("changes") ?: throw CloudJson.broken()
        val backoff = (page.long("backoff") ?: 0L).toDouble().coerceIn(0.0, 3_600.0)
        return changes to backoff
    }

    // 挑文件夹

    override suspend fun folders(): List<CloudFolder> {
        val all = ArrayList<Thing>()
        var reply = ask("list_folder", "{\"path\":${CloudJson.quote(origin.path)},\"recursive\":false,\"include_deleted\":false,\"limit\":2000}")
        val asked = HashSet<String>()
        while (true) {
            if ("not_found" in tags(reply)) throw lost()
            if (reply.status != 200) throw Engine.trouble(refusal(reply, "看有哪些文件夹"))
            val page = CloudJson.read(reply.body)
            for (entry in page.list("entries")) if (entry.text(".tag") == "folder") all.add(readItem(entry))
            if (page.flag("has_more") != true) break
            val cursor = page.text("cursor")
            if (cursor == null || !asked.add(cursor)) throw Trouble(Trouble.Code.BadServer, "服务器给的文件列表翻不完")
            reply = ask("list_folder/continue", "{\"cursor\":${CloudJson.quote(cursor)}}")
        }
        return all.filter { it.id != atlas.root && !Skipped.hides(it.name) }
            .sortedBy { it.name.canon() }
            .map { folder(it.name) }
    }

    override suspend fun makeFolder(name: String): CloudFolder {
        problem(name)?.let { throw Trouble(Trouble.Code.InvalidName, it) }
        if ('/' in name) throw Trouble(Trouble.Code.InvalidName, "名字里不能有 /")
        val reply = ask("create_folder_v2", "{\"path\":${CloudJson.quote(full(name))},\"autorename\":false}")
        if ("conflict" in tags(reply)) throw Trouble(Trouble.Code.Exists, "已经有“$name”了")
        if (!reply.isDone) throw Engine.trouble(refusal(reply, "新建文件夹“$name”"))
        return folder(name)
    }

    private fun folder(name: String) =
        CloudFolder(name, Place.Origin.Dropbox(full(name), origin.account))

    // 试

    override suspend fun probe(isWriting: Boolean): RemoteTraits {
        val seen = ask("list_folder", "{\"path\":${CloudJson.quote(origin.path)},\"recursive\":false,\"include_deleted\":false,\"limit\":1}")
        if ("not_found" in tags(seen)) throw lost()
        if (seen.status != 200) throw Engine.trouble(refusal(seen, "打开这个文件夹"))
        if (!isWriting) return RemoteTraits()
        return Answer.agreed({ it.guardsWrites && it.guardsRemoval && it.guardsNewMove }) {
            val folder = OneDrive.TRIAL_PREFIX + UUID.randomUUID().toString().replace("-", "").lowercase(Locale.ROOT)
            try {
                runTrial(folder, "试着写一个文件")
            } finally {
                try {
                    ask("delete_v2", "{\"path\":${CloudJson.quote(full(folder))}}")
                } catch (_: Exception) {
                }
            }
        }
    }

    private suspend fun runTrial(folder: String, doing: String): RemoteTraits {
        val one = "1".toByteArray()
        val two = "22".toByteArray()
        fun isRefused(reply: HttpReply): Boolean = "conflict" in tags(reply)
        fun overMode(rev: String): String = "{\".tag\":\"update\",\"update\":${CloudJson.quote(rev)}}"
        suspend fun put(name: String, data: ByteArray, mode: String): HttpReply {
            val arg = "{\"path\":${CloudJson.quote(full("$folder/$name"), isPlain = true)},\"mode\":$mode,\"autorename\":false,\"strict_conflict\":true,\"mute\":true}"
            return carry("upload", arg, data)
        }
        suspend fun shiftTrial(name: String): HttpReply =
            ask("move_v2", "{\"from_path\":${CloudJson.quote(full("$folder/b.md"))},\"to_path\":${CloudJson.quote(full("$folder/$name"))},\"autorename\":false,\"allow_ownership_transfer\":false}")

        val made = put("a.md", one, "\"add\"")
        if (!made.isDone) throw Engine.trouble(refusal(made, doing))
        val old = readItem(CloudJson.read(made.body)).cTag ?: throw Answer.unreadable()
        val isKept = isRefused(put("a.md", one, "\"add\""))
        val written = put("a.md", two, overMode(old))
        if (!written.isDone) return RemoteTraits(tellsTag = true)
        val firstHeld = isRefused(put("a.md", one, overMode(old)))
        val secondHeld = if (firstHeld) isRefused(put("a.md", two, overMode(old))) else false
        val isHeld = firstHeld && secondHeld
        val stays = isRefused(ask("delete_v2", "{\"path\":${CloudJson.quote(full("$folder/a.md"))},\"parent_rev\":${CloudJson.quote(old)}}"))
        val content = carry("download", "{\"path\":${CloudJson.quote(full("$folder/a.md"), isPlain = true)}}", null)
        val isWhole = content.isDone && content.body.contentEquals(two)
        val other = put("b.md", one, "\"add\"")
        if (!other.isDone) throw Engine.trouble(refusal(other, doing))
        val isTaken = isRefused(shiftTrial("a.md"))
        val canMove = shiftTrial("c.md").isDone
        val isSure = isKept && isHeld && stays && isWhole && isTaken
        return RemoteTraits(guardsWrites = isSure, guardsRemoval = isSure, canMove = canMove, guardsNewMove = isSure, tellsTag = true)
    }

    companion object {
        const val LABEL = "Dropbox"
        const val API_BASE = "https://api.dropboxapi.com/2/files/"
        const val CONTENT_BASE = "https://content.dropboxapi.com/2/files/"
        const val NOTIFY_BASE = "https://notify.dropboxapi.com/2/files/"
        const val ASIDE_PREFIX = ".markio-case-"
        const val DEFAULT_SLICE = 8 shl 20
        const val DEFAULT_LARGE = 32 shl 20
        private const val MOST_ITEMS = 200_000
        private const val PATIENCE = 5

        fun pathKey(path: String): String = path.canon()

        fun above(id: String): String {
            val slash = id.lastIndexOf('/')
            return if (slash < 0) "" else id.substring(0, slash)
        }

        fun versionOf(thing: Thing): RemoteVersion = RemoteVersion(
            tag = thing.cTag,
            size = thing.size,
            modified = thing.modified,
            isSettled = thing.cTag != null,
            hash = if (ContentHash.isOne(thing.hash)) thing.hash else null,
        )

        private fun aim(thing: Thing): String? {
            if (!thing.isFile || !thing.name.startsWith(ASIDE_PREFIX)) return null
            return thing.name.removePrefix(ASIDE_PREFIX).takeIf { it.isNotEmpty() }
        }

        fun tags(reply: HttpReply): List<String> {
            if (reply.status != 409) return emptyList()
            val error = CloudJson.maybe(reply.body)?.get("error") ?: return emptyList()
            val all = ArrayList<String>()
            fun walk(at: Any?) {
                val dict = at as? Map<*, *> ?: return
                (dict[".tag"] as? String)?.let(all::add)
                for ((k, v) in dict) if (k != ".tag") walk(v)
            }
            walk(error.raw)
            return all
        }

        fun refusal(reply: HttpReply, doing: String): Exception {
            if (reply.status == 409) {
                val tags = tags(reply)
                return when {
                    "file_ancestor" in tags -> Refused.No(Trouble(Trouble.Code.Exists, "$doing：上面有一级在对面是文件，不是文件夹"))
                    "conflict" in tags -> if ("folder" in tags) Refused.No(Trouble(Trouble.Code.Exists, "$doing：对面已经有一个这样叫的文件夹")) else Refused.Changed()
                    tags.any { it.endsWith("insufficient_space") || it.endsWith("insufficient_quota") } ->
                        Refused.No(Trouble(Trouble.Code.Full, "$LABEL 没有空间了"))
                    "upload_traffic_limit_reached" in tags -> Refused.No(Trouble(Trouble.Code.Full, "$LABEL 这个月的上传流量用完了"))
                    "disallowed_name" in tags || "malformed_path" in tags -> Refused.No(Trouble(Trouble.Code.InvalidName, "$doing：$LABEL 不收这个名字"))
                    tags.any { it in listOf("no_write_permission", "restricted_content", "access_restricted") } ->
                        Refused.No(Trouble(Trouble.Code.NoPermission, "$doing：$LABEL 不许"))
                    "payload_too_large" in tags || "too_large" in tags -> Refused.No(Trouble(Trouble.Code.TooLarge, "$doing：文件太大，$LABEL 不收"))
                    "not_found" in tags -> Refused.No(Trouble(Trouble.Code.NotFound, "$doing：找不到"))
                    else -> Refused.No(Trouble(Trouble.Code.BadServer, "$doing：$LABEL 没收（${tags.lastOrNull() ?: "409"}）"))
                }
            }
            return reply.refusal(doing)
        }

        fun lost() = Trouble(Trouble.Code.NotFound, "$LABEL 里找不到这个文件夹了")

        fun problem(path: String): String? {
            for (name in path.split('/')) {
                if (name.isEmpty() || name.last().isWhitespace()) return "$LABEL 的名字结尾不能是空格"
                if ('\\' in name) return "$LABEL 的名字里不能有 \\"
                if (name.length > 255) return "名字太长，$LABEL 放不下"
            }
            return null
        }
    }
}
