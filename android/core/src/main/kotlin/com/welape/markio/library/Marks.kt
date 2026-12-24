package com.welape.markio.library

import com.welape.markio.text.Links
import com.welape.markio.text.isSameText
import java.io.File
import java.time.Instant
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

/** 收藏的一个文件或文件夹。 */
data class Star(
    val place: PlaceID,
    val path: String,
    val isFolder: Boolean,
    /** 文件有编号，在别处改了名也找得到。文件夹没有。 */
    val doc: DocID? = null,
) {
    /** 和树里显示的一样。 */
    val name: String get() = if (isFolder) Paths.name(path) else FileNode(path).name
}

/** 最近打开过的一个，来源里的和直接打开的都算。 */
data class Recent(
    val id: DocID,
    /** 直接打开的文件没有。 */
    val place: PlaceID?,
    /** 在来源里的位置，直接打开的是系统给的地址。 */
    val path: String,
    val name: String,
    val date: Instant,
)

/** 收藏和最近打开，各存一个小文件。先写在旁边再换名，写到一半断了还是上次的。只在资料库那一条线上用。 */
internal class Marks(private val home: File, private val scope: CoroutineScope) {
    /** 直接打开的 [name] 带着扩展名。 */
    data class Entry(val id: DocID, val place: PlaceID?, val path: String, val name: String, val date: Instant)

    private val tree = DiskTree(home.toPath())

    /** 等着写的，后来的盖掉先前的。落到盘上要等一会儿，不让打开一篇跟着等。 */
    private val waiting = LinkedHashMap<String, List<*>>()
    private var writing: Job? = null

    var stars: List<Star> = read(STARS).mapNotNull { one ->
        Star(one.id("place") ?: return@mapNotNull null, one["path"] as? String ?: return@mapNotNull null, one["isFolder"] == true, one.id("doc"))
    }
        private set

    /** 新的在前。 */
    var recent: List<Entry> = read(RECENTS).mapNotNull { one ->
        Entry(
            one.id("id") ?: return@mapNotNull null, one.id("place"), one["path"] as? String ?: return@mapNotNull null, one["name"] as? String ?: return@mapNotNull null,
            Instant.ofEpochMilli((one["date"] as? Double ?: return@mapNotNull null).toLong()),
        )
    }
        private set

    fun lone(id: DocID): Entry? = recent.firstOrNull { it.id == id && it.place == null }

    fun setStars(stars: List<Star>) {
        if (stars == this.stars) return
        this.stars = stars
        write(STARS, stars.map { mapOf("place" to it.place, "path" to it.path, "isFolder" to it.isFolder, "doc" to it.doc) })
    }

    fun setRecent(recent: List<Entry>) {
        if (recent == this.recent) return
        this.recent = recent
        write(RECENTS, recent.map { mapOf("id" to it.id, "place" to it.place, "path" to it.path, "name" to it.name, "date" to it.date.toEpochMilli()) })
    }

    /** 里外各记这么多，外面的不把里面的挤掉。 */
    fun visit(id: DocID, place: PlaceID?, path: String, name: String) {
        val room = intArrayOf(MOST, MOST)
        setRecent((listOf(Entry(id, place, path, name, Instant.now())) + recent.filter { it.id != id }).filter { room[if (it.place == null) 1 else 0]-- > 0 })
    }

    /** 应用里挪了一个文件或文件夹，记着的位置跟上。 */
    fun follow(old: String, new: String, place: PlaceID) {
        setStars(stars.map { if (it.place == place) it.copy(path = Links.moved(it.path, old, new)) else it })
        setRecent(recent.map { if (it.place == place) it.copy(path = Links.moved(it.path, old, new)) else it })
    }

    private fun read(name: String): List<Map<*, *>> = home.resolve(name).takeIf { it.isFile }?.let { Json.read(it.readText()) as? List<*> }.orEmpty().filterIsInstance<Map<*, *>>()

    private fun write(name: String, value: List<*>) {
        waiting[name] = value
        if (writing == null) writing = scope.launch {
            while (waiting.isNotEmpty()) {
                val next = waiting.keys.first()
                val list = waiting.remove(next)
                try {
                    away { tree.replace(next, Json.write(list).toByteArray()) }
                } catch (_: Trouble) {
                    // 记不下来就算了，下次少几条。
                }
            }
            writing = null
        }
    }

    /** 到后台去、停下来之前，等写完。 */
    suspend fun settle() {
        writing?.join()
    }

    companion object {
        const val MOST = 50
        private const val STARS = "stars.json"
        private const val RECENTS = "recents.json"
    }
}

internal fun Map<*, *>.id(key: String): DocID? = (this[key] as? String)?.let(::uuid)

/** 收藏和最近打开的，给界面看的那一面：位置都是现在的，不在了的不列。 */
internal class Marking(private val sites: Sites, private val docs: Docs) {
    private val catalog get() = sites.records.catalog

    /** 先收藏的在前。不在了的不列，回来了还在。 */
    fun stars(): List<Star> = sites.marks.stars.mapNotNull { star ->
        if (sites.find(star.place) == null) return@mapNotNull null
        val known = star.doc?.let(catalog::known)
        if (known?.isGone == true) return@mapNotNull null
        val now = if (known == null) star else star.copy(path = known.path)
        now.takeIf { !catalog.isMissing(it.path, it.place) }
    }

    suspend fun setStar(path: String, place: PlaceID, isOn: Boolean) {
        Paths.check(path)
        val isFolder = sites.folder(place).run { it.isFolder(path) }
        val star = Star(place, path, isFolder, if (isFolder) null else docs.id(path, place))
        val rest = sites.marks.stars.filter { it.place != place || !isSameText(it.path, path) && (it.doc == null || it.doc != star.doc) }
        sites.marks.setStars(if (isOn) rest + star else rest)
        sites.hub.docsChanged(place)
    }

    /** 最近打开的在前。 */
    fun recents(): List<Recent> = sites.marks.recent.mapNotNull { one ->
        if (one.place == null) return@mapNotNull Recent(one.id, null, one.path, FileNode(one.name).name, one.date)
        val known = catalog.known(one.id)
        if (sites.find(one.place) == null || known == null || known.isGone || catalog.isMissing(known.path, one.place)) return@mapNotNull null
        Recent(one.id, one.place, known.path, FileNode(known.path).name, one.date)
    }.take(Marks.MOST)

    /** 空着就是全部。 */
    fun forget(id: DocID?) = sites.marks.setRecent(if (id == null) emptyList() else sites.marks.recent.filter { it.id != id })
}
