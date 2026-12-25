package com.welape.markio

import com.welape.markio.library.*
import com.welape.markio.library.git.GitRepo
import com.welape.markio.library.signin.DeviceCode
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Service
import com.welape.markio.model.Memory
import com.welape.markio.model.Shade
import com.welape.markio.text.Glob
import com.welape.markio.text.Heading
import com.welape.markio.text.Query
import com.welape.markio.text.Span
import com.welape.markio.text.TextCodec
import java.io.OutputStream
import java.time.Instant
import java.util.UUID
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.emptyFlow

/** 放在内存里的资料库，一开始只有一处来源。界面的测试用它，不碰磁盘。 */
open class MemoryLibrary : Library {
    class File(val card: DocCard, var text: String, var version: Int = 1)

    override val events = MutableSharedFlow<LibraryEvent>(extraBufferCapacity = 16)
    val places = arrayListOf(Place(UUID(0, 1), "随手记", Place.Origin.Own))
    val place get() = places[0]
    val statuses = HashMap<PlaceID, PlaceStatus>()

    /** 有话就是存不进去，话是原因。 */
    var refusal: String? = null

    /** 底稿，和连底稿都留不下的时候。 */
    val asides = LinkedHashMap<DocID, Rescue>()
    var hasNoRoom = false

    /** 叫过资料库做什么，按先后。 */
    val calls = ArrayList<String>()
    var unsent = 0
    var overlap = Overlap(1, 1)
    val files = LinkedHashMap<DocID, File>()
    val bytes = HashMap<String, ByteArray>()

    fun put(path: String, text: String, place: PlaceID = places[0].id): File {
        val name = path.substringAfterLast('/').removeSuffix(".md")
        val card = DocCard(UUID(1, files.size.toLong()), place, path, name, "", Instant.now())
        return File(card, text).also { files[card.id] = it }
    }

    /** 别的设备改了这一篇。 */
    fun change(id: DocID, text: String) {
        val file = files.getValue(id)
        file.text = text
        file.version++
        events.tryEmit(LibraryEvent.Incoming(id))
    }

    /** 有一处来源变了样子。 */
    fun say(place: PlaceID, status: PlaceStatus) {
        statuses[place] = status
        events.tryEmit(LibraryEvent.Status(place))
    }

    private fun change(id: PlaceID, how: (Place) -> Place) { places.replaceAll { if (it.id == id) how(it) else it } }

    override suspend fun places() = places.toList()
    override suspend fun status(place: PlaceID) = statuses[place] ?: PlaceStatus()
    override suspend fun addOwn(name: String) = place
    override suspend fun addFolder(tree: String, name: String) = Place(UUID(0, places.size + 1L), name, Place.Origin.Folder(tree)).also(places::add)
    override suspend fun addRemote(name: String, origin: Place.Origin, secret: String) = Place(UUID(0, places.size + 1L), name, origin).also(places::add)
    override suspend fun reconnect(place: PlaceID, origin: Place.Origin, secret: String, isSamePlace: Boolean) { calls += "重连 $secret"; change(place) { it.copy(origin = origin) }; statuses.remove(place) }
    override suspend fun likeness(place: PlaceID, origin: Place.Origin, secret: String) = Likeness(true, 1, 1, 1)
    override suspend fun setHabits(place: PlaceID, habits: Habits) = change(place) { it.copy(habits = habits) }
    override suspend fun knownFolders(place: PlaceID) = emptyList<FolderChoice>()
    override suspend fun fetch(paths: List<String>, place: PlaceID, progress: (Fetched) -> Unit) = Unit
    override suspend fun reclaim(prefix: String, place: PlaceID) = 0
    override suspend fun trust(certificate: ServerCertificate, host: String, port: Int) = Unit
    override suspend fun trustedCertificate(place: PlaceID): ServerCertificate? = null
    override suspend fun untrustCertificate(place: PlaceID) = Unit
    override suspend fun syncLog(place: PlaceID, most: Int, before: Long?) = emptyList<SyncPass>()
    override suspend fun syncSteps(place: PlaceID, pass: SyncPass) = emptyList<SyncStep>()
    override suspend fun syncLogText(place: PlaceID) = ""
    override suspend fun overlap(place: PlaceID, tree: String) = overlap
    override suspend fun relocate(place: PlaceID, tree: String) { calls += "换到 $tree"; change(place) { it.copy(origin = Place.Origin.Folder(tree)) } }
    override suspend fun rehome(place: PlaceID, tree: String) { calls += "搬到 $tree"; change(place) { it.copy(origin = Place.Origin.Folder(tree)) } }
    override suspend fun rename(place: PlaceID, name: String) = change(place) { it.copy(name = name) }
    override suspend fun setReadOnly(place: PlaceID, isReadOnly: Boolean) = change(place) { it.copy(isReadOnly = isReadOnly) }
    override suspend fun remove(place: PlaceID) { places.removeAll { it.id == place }; files.values.removeAll { it.card.place == place } }
    override suspend fun refresh(place: PlaceID) { calls += "同步" }
    override suspend fun unsent(place: PlaceID) = unsent
    override suspend fun answerHeld(place: PlaceID, isGone: Boolean) = Unit
    override suspend fun retry(place: PlaceID) { calls += "再试" }
    override suspend fun signIn(service: Service, app: String, redirect: String?) = "${service.authorize}?redirect_uri=$redirect".also { calls += "登录 ${service.id}" }
    override suspend fun signedIn(address: String): Grant? { calls += "回来 $address"; return null }
    override suspend fun askCode(service: Service, app: String): DeviceCode = throw Trouble(Trouble.Code.Other, "没有做")
    override suspend fun signIn(code: DeviceCode): Grant = throw Trouble(Trouble.Code.Other, "没有做")
    override suspend fun waitingCode(): DeviceCode? = null
    override suspend fun freshGrant(): Grant? = null
    override suspend fun forgetSignIn() { calls += "不登了" }
    override suspend fun survey(origin: Place.Origin.Git, secret: String) = GitRepo(origin, listOf("main"), emptyList())
    override suspend fun folders(origin: Place.Origin, secret: String) = emptyList<CloudFolder>()
    override suspend fun makeFolder(name: String, origin: Place.Origin, secret: String) = CloudFolder(name, origin)
    override suspend fun folders(origin: Place.Origin, place: PlaceID) = emptyList<CloudFolder>()
    override suspend fun makeFolder(name: String, origin: Place.Origin, place: PlaceID) = CloudFolder(name, origin)
    override suspend fun docs() = files.values.map { it.card }
    override suspend fun create(place: PlaceID, folder: String, name: String, text: String) = put(if (folder.isEmpty()) "$name.md" else "$folder/$name.md", text, place).card
    override suspend fun open(id: DocID, isQuiet: Boolean) = files.getValue(id).let { OpenedDoc(it.card, it.text, "${it.version}", asides[id], Coding(newline = if ("\r\n" in it.text) TextCodec.Newline.CRLF else TextCodec.Newline.LF)) }
    override suspend fun isWritable(id: DocID) = !places.first { it.id == files.getValue(id).card.place }.isReadOnly

    override suspend fun save(id: DocID, text: String, version: String, coding: Coding?): SaveResult {
        val file = files.getValue(id)
        calls += "存 $text"
        if (!isWritable(id)) throw Trouble(Trouble.Code.ReadOnly, "“${file.card.name}”在只看不改的来源里")
        refusal?.let { throw Trouble(Trouble.Code.Other, it) }
        if (version != "${file.version}") return SaveResult.ChangedOnDisk(file.text, "${file.version}")
        file.text = text
        file.version++
        return SaveResult.Written("${file.version}")
    }

    override suspend fun rescue(one: Rescue) {
        if (hasNoRoom) throw Trouble(Trouble.Code.Other, "这台设备上也没存下来，先别关掉这一篇")
        asides[one.id] = one
        events.tryEmit(LibraryEvent.Docs(one.place))
    }

    override suspend fun rescues() = asides.values.reversed()
    override suspend fun forgetRescue(id: DocID) { asides.remove(id)?.let { events.tryEmit(LibraryEvent.Docs(it.place)) } }
    override suspend fun resume(one: Rescue) = open(if (one.id in files) one.id else rebuild(one, null).id)
    override suspend fun rebuild(one: Rescue, place: PlaceID?) = put(one.path, one.text, place ?: places[0].id).card.also { asides.remove(one.id) }
    override suspend fun setAside(id: DocID, text: String) = put(files.getValue(id).card.path.removeSuffix(".md") + "（冲突）.md", text).card
    override suspend fun move(id: DocID, path: String) = 0
    override suspend fun trash(id: DocID) { files.remove(id) }
    override suspend fun tidy(id: DocID) = Unit
    override suspend fun binned() = emptyList<Binned>()
    override suspend fun restore(one: Binned) = Unit
    override suspend fun emptyBin() = Unit
    override suspend fun history(id: DocID) = emptyList<OldVersion>()
    override suspend fun settle(copy: DocID, keepCopy: Boolean) = Unit
    override suspend fun attach(data: ByteArray, name: String, folder: String, place: PlaceID) = "$folder/$name".also { bytes[it] = data }
    override suspend fun write(data: ByteArray, path: String, place: PlaceID) { bytes[path] = data }
    override suspend fun read(path: String, place: PlaceID) = bytes[path] ?: throw Trouble(Trouble.Code.NotFound, "找不到“$path”")
    override suspend fun locate(target: String, from: DocID) = target.takeIf { it in bytes }
    override suspend fun follow(target: String, from: DocID) = docs().filter { it.name == target }
    override suspend fun search(query: String, limit: Int, place: PlaceID?) = files.values.filter { query in it.text && (place == null || it.card.place == place) }.map {
        val at = it.text.indexOf(query)
        Found(it.card, it.text.lines().first { line -> query in line }, emptyList(), Span(at, at + query.length))
    }
    override suspend fun backlinks(id: DocID) = emptyList<Found>()
    override suspend fun tags() = files.values.flatMap { file -> TAG.findAll(file.text).map { it.groupValues[1] } }.groupBy { it }.map { TagCount(it.key, it.value.size) }
    override suspend fun docs(tag: String) = files.values.filter { file -> TAG.findAll(file.text).any { it.groupValues[1] == tag } }.map { it.card }
    override suspend fun todos(limit: Int) = files.values.flatMap { file -> TODO.findAll(file.text).map { Todo(file.card, it.groupValues[1], it.range.first + 3) } }.take(limit)
    override fun start() = Unit
    override fun pause() { calls += "停" }
    override fun wake() { calls += "醒" }
    override suspend fun depart(id: DocID) { calls += "离开 ${files[id]?.card?.path}" }
    override suspend fun flush() { calls += "传" }
    override suspend fun stop() = Unit
    override suspend fun lookAgain() { calls += "看" }

    // 库模式的那些，界面上还没有用到。

    private fun file(path: String, place: PlaceID) = files.values.firstOrNull { it.card.path == path && it.card.place == place } ?: throw Trouble(Trouble.Code.NotFound, "找不到“$path”")
    override suspend fun open(path: String, place: PlaceID, encoding: TextCodec.Encoding?) = open(id(path, place), false)
    override suspend fun card(id: DocID) = files[id]?.card
    override suspend fun openFile(address: String): OpenedDoc = throw Trouble(Trouble.Code.NotFound, "找不到“$address”")
    override suspend fun reopen(id: DocID, encoding: TextCodec.Encoding) = open(id, true)
    override suspend fun id(path: String, place: PlaceID) = file(path, place).card.id
    override suspend fun tree(place: PlaceID): FileTree = throw Trouble(Trouble.Code.Other, "没有做")
    override suspend fun move(path: String, goal: String, place: PlaceID) = Moved(goal, 0)
    override suspend fun trash(path: String, place: PlaceID) = trash(id(path, place))
    override suspend fun duplicate(path: String, place: PlaceID) = put(path, file(path, place).text, place).card.path
    override suspend fun makeFolder(path: String, place: PlaceID) = path
    override suspend fun moveFolder(path: String, goal: String, place: PlaceID) = goal
    override suspend fun trashFolder(path: String, place: PlaceID) = Unit
    override suspend fun stars() = emptyList<Star>()
    override suspend fun setStar(path: String, place: PlaceID, isOn: Boolean) = Unit
    override suspend fun recents() = emptyList<Recent>()
    override suspend fun forgetRecent(id: DocID?) = Unit
    override suspend fun lastSession(): Session? = null
    override suspend fun remember(now: Session) = Unit
    override suspend fun grep(query: Query, scope: Scope, glob: Glob) = emptyFlow<FileHits>()
    override suspend fun replace(files: List<FileHits>, query: Query, words: String, goesOn: () -> Boolean): ReplaceReport = throw Trouble(Trouble.Code.Other, "没有做")
    override suspend fun undo(report: ReplaceReport) = report
    override suspend fun answers(question: String, scope: Scope, most: Int) = Answers.none
    override suspend fun editions() = emptyMap<DocID, String>()
    override suspend fun passages(docs: Collection<DocID>) = emptyList<Answered>()
    override suspend fun carryOut(changes: List<Proposal>): ReplaceReport = throw Trouble(Trouble.Code.Other, "没有做")
    override suspend fun renameTag(old: String, new: String): ReplaceReport = throw Trouble(Trouble.Code.Other, "没有做")
    override suspend fun retitling(id: DocID, heading: Int, name: String): Retitling = throw Trouble(Trouble.Code.Other, "没有做")
    override suspend fun retitling(id: DocID, was: List<Heading>): Retitling = throw Trouble(Trouble.Code.Other, "没有做")
    override suspend fun retitle(plan: Retitling, leaving: Set<String>): ReplaceReport = throw Trouble(Trouble.Code.Other, "没有做")
    override suspend fun outgoing(docs: List<DocID>, withLinked: Boolean): Outgoing = throw Trouble(Trouble.Code.Other, "没有做")
    override suspend fun handOff(plan: Outgoing, tree: String, name: String, leaving: Set<String>, progress: (Int, Int) -> Unit) = name
    override suspend fun handOff(plan: Outgoing, out: OutputStream, name: String, leaving: Set<String>, progress: (Int, Int) -> Unit) = name

    private companion object {
        val TAG = Regex("#([\\p{L}]+)")
        val TODO = Regex("(?m)^- \\[ ] (.*)$")
    }
}

class PlainMemory : Memory {
    override var skin = "native"
    override var shade = Shade.Light
    override var bookColors = emptyMap<String, Int>()
    override var order = FileTree.Order.NAME
    override var showsExtras = false
    override var followsDoc = true
    override var view = ""
    override var zoom = 1f
    override var isWrapped = true
    override var showsBlanks = false
    override var savesItself = true
    override var isFocusing = false
    override var showsOutline = false
}
