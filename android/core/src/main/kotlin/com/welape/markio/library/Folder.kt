package com.welape.markio.library

import com.welape.markio.text.canon
import java.text.Normalizer
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.time.format.DateTimeParseException
import java.util.Locale
import java.util.concurrent.locks.ReentrantReadWriteLock
import kotlin.concurrent.read
import kotlin.concurrent.write
import kotlin.coroutines.EmptyCoroutineContext
import kotlin.coroutines.suspendCoroutine
import kotlinx.coroutines.Dispatchers

/**
 * 一处来源里的文件：列、读、写、回收站。写之前都先核对。
 *
 * 这里的方法都会等磁盘，从协程里来的走 [run]。
 */
internal class Folder(
    private val tree: Tree,
    private val spare: Spare? = null,
    val isCaseBlind: Boolean = false,
    private val reserved: (String) -> Boolean = { false },
    /** 上次写到一半断了、别处又改过的，那一份放到哪里。不给就是回收站。 */
    private val aside: ((data: ByteArray, path: String) -> Unit)? = null,
) {
    /** 一次要整个读进内存，再大的读了会把应用撑垮。 */
    private val most = Web.roomy()

    data class Item(
        val path: String,
        val size: Long,
        /** 没变就不用重读。空的是不知道变没变。 */
        val stamp: String,
        val modified: Instant,
        val isAway: Boolean = false,
        val isLater: Boolean = false,
    )

    class Listing {
        val items = ArrayList<Item>()

        /** 看过的文件夹，空的也在里面。 */
        val folders = ArrayList<String>()

        /** 没列成的文件夹。里面的文件不能当成没有了。 */
        val unseen = ArrayList<String>()

        fun hides(path: String): Boolean = unseen.any { it.isEmpty() || path == it || path.startsWith("$it/") }

        fun isSame(other: Listing): Boolean = items == other.items && folders == other.folders && unseen == other.unseen
    }

    /** 要写的位置已经不是说好的样子。`now` 是现在在那里的内容，没有就是空的。 */
    class Changed(val now: ByteArray?) : Exception()

    private val lock = ReentrantReadWriteLock()

    /** 整个搬走了，门也关上了。 */
    private var isShut = false

    /** 写的一次一个。 */
    private fun <T> alone(work: () -> T): T = lock.write {
        if (isShut) throw Trouble(Trouble.Code.Other, "这个文件夹正在搬家，过一会儿再试")
        work()
    }

    /** 这一篇上次换到一半断了的，先补完再说。 */
    private fun <T> writing(path: String, work: () -> T): T = alone {
        spare?.find(path)?.let(::mend)
        work()
    }

    /** 搬走之前最后看一眼。说可以就关上门，后来的写都挡回去，免得写到没人再看的地方。 */
    fun shut(isReady: () -> Boolean): Boolean = alone { isReady().also { isShut = it } }

    /** 挪到别的线程上做。 */
    suspend fun <T> run(work: (Folder) -> T): T = away { work(this) }

    // 看

    /** 看得到就行，看不到会抛。 */
    fun peek() {
        tree.list("")
    }

    /** `start` 底下的全部，不写就是整个。 */
    fun list(start: String = ""): Listing {
        if (spare != null) lock.write { spare.all().forEach(::mend) }
        return walk("", start = start)
    }

    /** 全部文件，藏着的也算。整个搬走时用，有一处没看清就不能搬。 */
    fun everything(): List<Item> {
        val listing = walk("", isAll = true)
        listing.unseen.firstOrNull()?.let { throw Trouble(Trouble.Code.NoPermission, "“$it”里面看不了") }
        return listing.items
    }

    /** `base` 底下的，路径从 `base` 算起。 */
    private fun walk(base: String, isAll: Boolean = false, start: String = ""): Listing {
        val out = Listing()
        val folders = arrayListOf(start)
        while (folders.isNotEmpty()) {
            val folder = folders.removeAt(folders.lastIndex)
            val inside = if (base.isEmpty()) folder else if (folder.isEmpty()) base else "$base/$folder"
            val entries = try {
                tree.list(inside)
            } catch (error: Trouble) {
                // 最外面都看不到，说明整个文件夹这会儿够不着。
                if (folder == start) throw error
                out.unseen.add(folder)
                continue
            }
            if (folder.isNotEmpty()) out.folders.add(folder)
            for (entry in entries) {
                val path = Paths.join(folder, entry.name)
                when {
                    entry.name.startsWith(Tree.DRAFT) -> sweep(Paths.join(inside, entry.name), entry)
                    !isAll && Skipped.hides(entry.name) -> continue
                    entry.isFolder -> folders.add(path)
                    else -> out.items.add(item(path, entry))
                }
            }
        }
        return out
    }

    /** 写到一半被关掉留下的，放了一天的就清掉。 */
    private fun sweep(path: String, entry: Tree.Entry) {
        if (!entry.isFolder && entry.modified < Instant.now().minusSeconds(86_400)) runCatching { tree.remove(path) }
    }

    fun item(path: String): Item? = tree.look(path)?.let { if (it.isFolder) null else item(path, it) }

    private fun item(path: String, entry: Tree.Entry) = Item(path, entry.size, entry.stamp, entry.modified, entry.isAway)

    fun names(folder: String): List<String> = try {
        tree.list(folder).map { it.name }
    } catch (_: Trouble) {
        emptyList()
    }

    /** 这些位置里哪些已经有东西了。一个文件夹只问一遍，网盘问起来慢。 */
    fun taken(paths: Collection<String>): List<String> = paths.groupBy(Paths::folder).flatMap { (at, all) ->
        val names = names(at).mapTo(HashSet()) { it.canon() }
        all.filter { Paths.name(it).canon() in names }
    }

    /** 真的有，而且就叫这个名字，大小写也一样。只改了大小写的，在不分大小写的盘上用 [item] 分不出来，手机的共享存储就不分。 */
    fun has(path: String): Boolean {
        if (item(path) == null) return false
        var folder = ""
        for (part in path.split('/')) {
            if (names(folder).none { it.canon() == part.canon() }) return false
            folder = Paths.join(folder, part)
        }
        return true
    }

    fun isFolder(path: String): Boolean = tree.look(path)?.isFolder == true

    /** 找东西时用：刚列过，知道有多大，不再问一遍。`most` 是只要开头这么多。 */
    fun glance(path: String, most: Int? = null): ByteArray {
        if (spare != null && lock.read { spare.find(path) } != null) return read(path)
        return if (most == null) tree.read(path) else tree.glance(path, most)
    }

    fun read(path: String): ByteArray = calmly(path) ?: throw Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”不在了")

    /** 那里现在是哪一版，没有就是空的。 */
    fun version(path: String): String? = calmly(path)?.let(Digest::version)

    /** 那里放的正是这份内容。 */
    fun holds(path: String, data: ByteArray): Boolean = try {
        calmly(path)?.contentEquals(data) == true
    } catch (_: Trouble) {
        false
    }

    /** 没有就是空的。没法一下子换好的文件夹，正换着的时候读到的是半截，等换完再读。 */
    fun calmly(path: String): ByteArray? {
        if (spare == null) return contents(path)
        lock.read { if (spare.find(path) == null) return contents(path) }
        return writing(path) { contents(path) }
    }

    // 写

    /** `version` 是空的就是那里应该还没有东西。返回换下来的那一份。 */
    fun write(data: ByteArray, path: String, version: String?): ByteArray? = writing(path) {
        val now = contents(path)
        if (version == null) twin(path)?.let { throw Changed(runCatching { tree.read(it) }.getOrNull()) }
        if (version != now?.let(Digest::version)) throw Changed(now)
        put(data, path, now)
        now
    }

    /** 不管原来有没有，直接换。 */
    fun overwrite(data: ByteArray, path: String): ByteArray? = writing(path) { contents(path).also { put(data, path, it) } }

    /** 名字撞了就往后编号，返回最后用的那个。 */
    fun add(data: ByteArray, path: String): String = Paths.numbered(path).first { name ->
        if (reserved(name)) return@first false
        try {
            write(data, name, null)
            true
        } catch (_: Changed) {
            false
        }
    }

    /** 只差重音字母拼法的另一个文件。有的盘自己会认成同一个，别处要自己看。 */
    private fun twin(path: String): String? = listOf(Normalizer.Form.NFC, Normalizer.Form.NFD)
        .map { Normalizer.normalize(path, it) }
        .firstOrNull { it != path && tree.look(it) != null }

    private fun put(data: ByteArray, path: String, now: ByteArray?) {
        if (now != null && now.contentEquals(data)) return
        fun go() = if (now == null) taking(path) { tree.create(path, data) } else tree.replace(path, data)
        if (tree.isSteady || spare == null) return go()
        spare.keep(Spare.Half(path, now?.let(Digest::version).orEmpty(), data))
        try {
            go()
        } catch (error: Exception) {
            // 没写成，叫的人会知道。可能已经写了一截，先把原来的放回去；放不回去的留着，下次接着补。
            if (now == null || runCatching { tree.replace(path, now) }.isSuccess) spare.drop(path)
            throw error
        }
        spare.drop(path)
    }

    /** 上次换到一半断了的，接着写完。别处又改过的不盖，写的那份放进回收站。 */
    private fun mend(half: Spare.Half) {
        try {
            val now = contents(half.path)
            val isTorn = now != null && now.size < half.data.size && now.indices.all { now[it] == half.data[it] }
            when {
                now == null -> if (half.version.isEmpty()) tree.create(half.path, half.data) else leave(half)
                now.contentEquals(half.data) -> Unit
                isTorn || Digest.version(now) == half.version -> tree.replace(half.path, half.data)
                else -> leave(half)
            }
        } catch (_: Trouble) {
            // 这会儿够不着，留着下次再来。
            return
        }
        spare?.drop(half.path)
    }

    private fun leave(half: Spare.Half) = aside?.invoke(half.data, half.path) ?: trash(half.data, half.path)

    /** `to` 已经有东西就不动。只改大小写的不算撞名。 */
    fun move(from: String, to: String): Unit = writing(from) {
        if (tree.look(to) == null) twin(to)?.let { if (it != from) throw Changed(null) }
        taking(null) { tree.move(from, to) }
    }

    /** 建一个文件夹，上面几层没有的一起建。那里已经有东西就不动。 */
    fun makeFolder(path: String): Unit = alone {
        if (isTaken(path) || reserved(path)) throw Changed(null)
        taking(null) { tree.makeFolder(path) }
    }

    /** 整个文件夹挪过去，那里已经有东西就不动。只改大小写的不算。 */
    fun moveFolder(from: String, to: String): Unit = alone {
        if (!isFolder(from)) throw Trouble(Trouble.Code.NotFound, "“${Paths.name(from)}”不在了")
        spare?.all()?.forEach { if (it.path.startsWith("$from/")) mend(it) }
        // 那里要是有个空文件夹，正好换掉。
        if (isTaken(to, from) && !(tree.look(to)?.isFolder == true && tree.list(to).isEmpty() && tree.prune(to))) throw Changed(null)
        taking(null) { tree.move(from, to) }
    }

    /** 这个名字有没有人用了，只差大小写的也算：手机的共享存储就放不下两个。`own` 是正要挪过来的那个，它不算。 */
    private fun isTaken(path: String, own: String? = null): Boolean {
        val folder = Paths.folder(path)
        val name = Paths.name(path).canon()
        val siblings = try {
            tree.list(folder)
        } catch (error: Trouble) {
            // 上面那一层还没有，里面自然也没有。
            if (error.code != Trouble.Code.NotFound) throw error
            return false
        }
        return siblings.any { it.name.canon().equals(name, ignoreCase = true) && Paths.join(folder, it.name) != own }
    }

    /** 只差大小写的两个写法，在这块盘上是不是同一个文件夹。 */
    fun isAlias(path: String, real: String): Boolean {
        if (path == real || !path.equals(real, ignoreCase = true)) return false
        // 真有另一个就叫这个名字的，才不是同一个。
        var folder = ""
        for (part in path.split('/')) {
            if (part !in names(folder)) return true
            folder = Paths.join(folder, part)
        }
        return false
    }

    /** 真的删掉。只给内容别处已经有了的用，对不上就不删。 */
    fun remove(path: String, version: String): Unit = writing(path) {
        val now = contents(path) ?: return@writing
        if (Digest.version(now) != version) throw Changed(now)
        tree.remove(path)
    }

    /** 里面的刚被拿走。空了的文件夹一级一级往上收掉，还有东西的不动。 */
    fun tidy(path: String): Unit = alone {
        var at = path
        while (at.isNotEmpty() && drop(at)) at = Paths.folder(at)
    }

    /** 连里面的空文件夹一起收掉。 */
    fun sweep(path: String): Unit = alone {
        for (name in names(path)) if (isFolder(Paths.join(path, name))) sweep(Paths.join(path, name))
        drop(path)
    }

    /** 里面还剩下的头一个文件，藏着的也算。只剩空文件夹的没有。 */
    fun hidden(path: String): String? = walk(path, isAll = true).items.firstOrNull()?.let { Paths.name(it.path) }

    private fun drop(path: String): Boolean = try {
        val rest = tree.list(path)
        if (rest.all { !it.isFolder && Skipped.isLitter(it.name) }) {
            rest.forEach { tree.remove(Paths.join(path, it.name)) }
            tree.prune(path)
        } else {
            false
        }
    } catch (_: Trouble) {
        // 收不掉就留着，多一个空文件夹不碍事。
        false
    }

    // 回收站

    /** 放进 `.markio/回收站/<时间>/<原来的位置>`。 */
    fun trash(path: String, version: String? = null, date: Instant = Instant.now()): Unit = writing(path) {
        val now = contents(path) ?: return@writing
        if (version != null && Digest.version(now) != version) throw Changed(now)
        taking(null) { tree.move(path, slot(path, date)) }
    }

    /** 原件还要留着的，存一份进去。 */
    fun trash(copy: ByteArray, path: String, date: Instant = Instant.now()) = alone { tree.create(slot(path, date), copy) }

    private fun slot(path: String, date: Instant): String =
        generateSequence(date) { it.plusSeconds(1) }.map { "$TRASH/${time.format(it)}/$path" }.first { tree.look(it) == null }

    data class Trashed(val path: String, val date: Instant)

    /** 最近扔的在前。 */
    fun trashed(): List<Trashed> {
        val days = try {
            tree.list(TRASH).map { it.name }
        } catch (_: Trouble) {
            return emptyList()
        }
        return days.mapNotNull(::date).sortedDescending().flatMap { date ->
            walk("$TRASH/${time.format(date)}").items.map { Trashed(it.path, date) }.sortedBy { it.path }
        }
    }

    /** 扔掉的那篇里写的标题。 */
    fun trashedTitle(one: Trashed): String? = if (!Paths.isDoc(one.path)) null else try {
        Reading(tree.read("$TRASH/${time.format(one.date)}/${one.path}")).title
    } catch (_: Trouble) {
        null
    }

    /** 回收站里的全部真的删掉。 */
    fun emptyTrash(): Unit = alone { names(TRASH).filter { date(it) != null }.forEach { tree.remove("$TRASH/$it") } }

    /** 同一个位置扔过几次的，没说哪一次就还最近的。原来的位置有别的了就编号。返回放回了哪里。 */
    fun restore(path: String, date: Instant? = null): String = alone {
        val found = trashed().firstOrNull { it.path == path && (date == null || it.date == date) } ?: throw Trouble(Trouble.Code.NotFound, "回收站里没有“$path”")
        val name = Paths.numbered(path).first { !reserved(it) && tree.look(it) == null }
        taking(name) { tree.move("$TRASH/${time.format(found.date)}/$path", name) }
        name
    }

    private fun date(name: String): Instant? = try {
        LocalDateTime.parse(name, time).toInstant(ZoneOffset.UTC)
    } catch (_: DateTimeParseException) {
        null
    }

    private fun contents(path: String): ByteArray? {
        val entry = tree.look(path) ?: return null
        if (entry.isFolder) throw Trouble(Trouble.Code.Exists, "“${Paths.name(path)}”是个文件夹")
        if (entry.size > most) throw Web.tooLarge("“${Paths.name(path)}”")
        return tree.read(path)
    }

    /** 刚看过没有、放的时候又有了，是别的程序抢先了一步。 */
    private fun taking(path: String?, work: () -> Unit) = try {
        work()
    } catch (error: Trouble) {
        if (error.code != Trouble.Code.Exists) throw error
        throw Changed(path?.let { runCatching { tree.read(it) }.getOrNull() })
    }

    companion object {
        const val TRASH = ".markio/回收站"

        /** 标记里改了名也不变的那一半：大小、写的时间和文件编号。系统没给编号的是空的。 */
        fun lasting(stamp: String): String? = stamp.split('-').takeIf { it.size == 4 && it[3] != "null" }?.let { "${it[0]}-${it[1]}-${it[3]}" }

        private val time = DateTimeFormatter.ofPattern("uuuuMMdd-HHmmss", Locale.ROOT).withZone(ZoneOffset.UTC)
    }
}

/** 挪到别的线程上等磁盘。做完的一定交回来：文件已经动了，叫停的时候也要把账记完。 */
internal suspend fun <T> away(work: () -> T): T = suspendCoroutine { done ->
    Dispatchers.IO.dispatch(EmptyCoroutineContext) { done.resumeWith(runCatching(work)) }
}
