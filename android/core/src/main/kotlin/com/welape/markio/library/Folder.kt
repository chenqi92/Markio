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
internal class Folder(private val tree: Tree, private val spare: Spare? = null) {
    /** 一次要整个读进内存，再大的读了会把应用撑垮。 */
    private val most = Web.roomy()

    data class Item(
        val path: String,
        val size: Long,
        /** 没变就不用重读。空的是不知道变没变。 */
        val stamp: String,
        val modified: Instant,
        val isAway: Boolean = false,
    )

    class Listing {
        val items = ArrayList<Item>()

        /** 没列成的文件夹。里面的文件不能当成没有了。 */
        val unseen = ArrayList<String>()

        fun hides(path: String): Boolean = unseen.any { it.isEmpty() || path == it || path.startsWith("$it/") }
    }

    /** 要写的位置已经不是说好的样子。`now` 是现在在那里的内容，没有就是空的。 */
    class Changed(val now: ByteArray?) : Exception()

    private val lock = ReentrantReadWriteLock()

    /** 写的一次一个。这一篇上次换到一半断了的，先补完再说。 */
    private fun <T> writing(path: String, work: () -> T): T = lock.write {
        spare?.find(path)?.let(::mend)
        work()
    }

    /** 挪到别的线程上做。 */
    suspend fun <T> run(work: (Folder) -> T): T = away { work(this) }

    // 看

    /** 看得到就行，看不到会抛。 */
    fun peek() {
        tree.list("")
    }

    fun list(): Listing {
        if (spare != null) lock.write { spare.all().forEach(::mend) }
        return walk("")
    }

    /** `base` 底下的，路径从 `base` 算起。 */
    private fun walk(base: String): Listing {
        val out = Listing()
        val folders = arrayListOf("")
        while (folders.isNotEmpty()) {
            val folder = folders.removeAt(folders.lastIndex)
            val inside = if (base.isEmpty()) folder else if (folder.isEmpty()) base else "$base/$folder"
            val entries = try {
                tree.list(inside)
            } catch (error: Trouble) {
                // 最外面都看不到，说明整个文件夹这会儿够不着。
                if (folder.isEmpty()) throw error
                out.unseen.add(folder)
                continue
            }
            for (entry in entries) {
                val path = Paths.join(folder, entry.name)
                when {
                    entry.name.startsWith(Tree.DRAFT) -> sweep(Paths.join(inside, entry.name), entry)
                    entry.name.startsWith(".") -> continue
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

    fun read(path: String): ByteArray = calmly(path) ?: throw Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”不在了")

    /** 那里放的正是这份内容。 */
    fun holds(path: String, data: ByteArray): Boolean = try {
        calmly(path)?.contentEquals(data) == true
    } catch (_: Trouble) {
        false
    }

    /** 没法一下子换好的文件夹，正换着的时候读到的是半截，等换完再读。 */
    private fun calmly(path: String): ByteArray? {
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
                now == null -> if (half.version.isEmpty()) tree.create(half.path, half.data) else trash(half.data, half.path)
                now.contentEquals(half.data) -> Unit
                isTorn || Digest.version(now) == half.version -> tree.replace(half.path, half.data)
                else -> trash(half.data, half.path)
            }
        } catch (_: Trouble) {
            // 这会儿够不着，留着下次再来。
            return
        }
        spare?.drop(half.path)
    }

    /** `to` 已经有东西就不动。只改大小写的不算撞名。 */
    fun move(from: String, to: String): Unit = writing(from) {
        if (tree.look(to) == null) twin(to)?.let { if (it != from) throw Changed(null) }
        taking(null) { tree.move(from, to) }
    }

    /** 真的删掉。只给内容别处已经有了的用，对不上就不删。 */
    fun remove(path: String, version: String): Unit = writing(path) {
        val now = contents(path) ?: return@writing
        if (Digest.version(now) != version) throw Changed(now)
        tree.remove(path)
    }

    // 回收站

    /** 放进 `.markio/回收站/<时间>/<原来的位置>`。 */
    fun trash(path: String, version: String? = null, date: Instant = Instant.now()): Unit = writing(path) {
        val now = contents(path) ?: return@writing
        if (version != null && Digest.version(now) != version) throw Changed(now)
        taking(null) { tree.move(path, slot(path, date)) }
    }

    /** 原件还要留着的，存一份进去。 */
    fun trash(copy: ByteArray, path: String, date: Instant = Instant.now()) = lock.write { tree.create(slot(path, date), copy) }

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
    fun emptyTrash(): Unit = lock.write { names(TRASH).filter { date(it) != null }.forEach { tree.remove("$TRASH/$it") } }

    /** 同一个位置扔过几次的，没说哪一次就还最近的。原来的位置有别的了就编号。返回放回了哪里。 */
    fun restore(path: String, date: Instant? = null): String = lock.write {
        val found = trashed().firstOrNull { it.path == path && (date == null || it.date == date) } ?: throw Trouble(Trouble.Code.NotFound, "回收站里没有“$path”")
        val name = Paths.numbered(path).first { tree.look(it) == null }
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
        private val time = DateTimeFormatter.ofPattern("uuuuMMdd-HHmmss", Locale.ROOT).withZone(ZoneOffset.UTC)
    }
}

/** 挪到别的线程上等磁盘。做完的一定交回来：文件已经动了，叫停的时候也要把账记完。 */
internal suspend fun <T> away(work: () -> T): T = suspendCoroutine { done ->
    Dispatchers.IO.dispatch(EmptyCoroutineContext) { done.resumeWith(runCatching(work)) }
}
