package com.welape.markio.library.drives

import com.welape.markio.library.Ledger
import com.welape.markio.library.Paths
import com.welape.markio.text.canon
import java.time.Instant
import java.util.Locale

/**
 * 网盘上的一样东西。
 *
 * `id` 是对面给的编号，一直不变；Dropbox 按位置认，用的是全小写的位置。
 * `up` 是在哪个文件夹里，要同步的那个文件夹自己没有。
 */
internal data class Thing(
    val id: String,
    val up: String?,
    val name: String,
    val kind: Sort,
    /** 连名字、位置在内的一版，会自己长。 */
    val eTag: String? = null,
    /** 只跟内容的一版。Dropbox 的 `rev` 也放在这里。 */
    val cTag: String? = null,
    val hash: String? = null,
    val size: Long = -1,
    val modified: Instant? = null,
    /** 不碰它的原因。 */
    val why: String? = null,
) {
    enum class Sort(val code: Int) {
        Folder(0), File(1), Odd(2);

        companion object {
            fun of(code: Int): Sort = entries.firstOrNull { it.code == code } ?: Odd
        }
    }

    val isFolder: Boolean get() = kind == Sort.Folder
    val isFile: Boolean get() = kind == Sort.File

    /** 带条件写的时候用哪一个：只跟内容的那个稳一些。 */
    val tag: String? get() = cTag ?: eTag
}

/** 对面那个文件夹里现在有什么，照编号记着。和“问到了哪里”的标记一起存在账本里，下次只问变了什么；记到一半断了，还是上次的样子和上次的标记。 */
internal class Atlas(val root: String) {
    private val gate = Any()
    private var ledger: Ledger? = null
    private var saved: Map<String, Thing> = emptyMap()
    private var items = HashMap<String, Thing>()
    private var paths = HashMap<String, String>()
    private var exact = HashMap<String, Thing>()
    private var blind = HashMap<String, Thing>()
    private var shared = HashSet<String>()
    private var currentMarker: String? = null

    val marker: String? get() = synchronized(gate) { currentMarker }

    fun use(ledger: Ledger) {
        synchronized(gate) {
            if (this.ledger === ledger) return
            this.ledger = ledger
            currentMarker = ledger.fact(Ledger.MARKER_FACT)
            saved = if (currentMarker == null) emptyMap() else ledger.things()
            reset(saved)
        }
    }

    /** 换成整整齐齐的一份新样子，和标记一起记下。 */
    fun settle(all: Iterable<Thing>, marker: String) = synchronized(gate) {
        val now = LinkedHashMap<String, Thing>()
        for (thing in all) now[thing.id] = thing
        val changed = now.values.filter { saved[it.id] != it }
        val gone = saved.keys.filter { it !in now }
        ledger?.let {
            if (changed.isNotEmpty() || gone.isNotEmpty() || marker != currentMarker) {
                it.setThings(changed, gone, marker)
            }
        }
        saved = now
        currentMarker = marker
        reset(now)
    }

    /** 现在这份样子，照编号。 */
    val things: Map<String, Thing> get() = synchronized(gate) { HashMap(items) }

    private fun reset(all: Map<String, Thing>) {
        items = HashMap(all)
        paths = HashMap(all.size)
        exact = HashMap(all.size)
        blind = HashMap(all.size)
        shared = HashSet()
        for (thing in all.values) note(thing)
    }

    private fun note(thing: Thing) {
        if (thing.id == root) return
        val path = pathOf(thing.id) ?: return
        val norm = composed(path)
        if (exact[norm] == null) exact[norm] = thing
        val blindKey = key(path)
        if (blind[blindKey] == null) blind[blindKey] = thing else shared.add(blindKey)
    }

    /** 把一个文件从它原来的位置上拿下来。那个名字不止它一个用的办不到，要从头排。 */
    private fun lift(id: String): Boolean {
        val path = paths.remove(id) ?: return true
        val blindKey = key(path)
        if (blindKey in shared) return false
        exact.remove(composed(path))
        blind.remove(blindKey)
        return true
    }

    /** 在不在来源里面。 */
    fun holds(id: String): Boolean = synchronized(gate) { items[id] != null && pathOf(id) != null }

    private fun pathOf(id: String): String? {
        if (id == root) return ""
        paths[id]?.let { return it }
        val chain = ArrayList<Thing>()
        val seen = HashSet<String>()
        var start: String? = null
        var at = id
        while (true) {
            if (at == root) start = ""
            else paths[at]?.let { start = it }
            if (start != null) break
            if (!seen.add(at)) return null
            val thing = items[at] ?: return null
            val up = thing.up ?: return null
            chain.add(thing)
            at = up
        }
        var path = start!!
        for (thing in chain.asReversed()) {
            path = Paths.join(path, thing.name)
            paths[thing.id] = path
        }
        return path
    }

    /** 里面的每一样，和它的位置。 */
    val all: List<Pair<String, Thing>>
        get() = synchronized(gate) {
            items.values.mapNotNull { thing ->
                if (thing.id == root) null else pathOf(thing.id)?.let { it to thing }
            }
        }

    /** 就叫这个名字的。 */
    fun find(path: String): Thing? = synchronized(gate) { exact[composed(path)] }

    /** 名字只差大小写、只差重音拼法的也算，和它真正的位置。 */
    fun near(path: String): Pair<String, Thing>? = synchronized(gate) {
        val thing = exact[composed(path)] ?: blind[key(path)] ?: return null
        val real = pathOf(thing.id) ?: return null
        real to thing
    }

    /** 这个位置上的文件夹，空的是最外面。 */
    fun folderAt(path: String): String? {
        if (path.isEmpty()) return root
        return synchronized(gate) {
            blind[key(path)]?.takeIf { it.isFolder }?.id
        }
    }

    /** 文件夹那一段照对面的大小写写，对面没有的那几级原样留着。 */
    fun spell(path: String): String = synchronized(gate) {
        val norm = composed(path)
        var folder = Paths.folder(norm)
        while (folder.isNotEmpty()) {
            val thing = blind[key(folder)]
            if (thing != null && thing.isFolder) {
                val real = pathOf(thing.id)
                if (real != null) return real + norm.substring(folder.length)
            }
            folder = Paths.folder(folder)
        }
        path
    }

    /** 自己刚写好的，不等下次问就先记上。记进账本要等下次问完：在那以前断了，从旧标记问起，它也会出来。 */
    fun put(thing: Thing) {
        synchronized(gate) {
            val old = items[thing.id]
            val isMoved = old != null && (old.up != thing.up || old.name != thing.name)
            items[thing.id] = thing
            if (isMoved && !(old.isFile && thing.isFile && lift(thing.id))) {
                reset(items)
                return
            }
            val path = pathOf(thing.id) ?: return
            val norm = composed(path)
            val blindKey = key(path)
            blind[blindKey]?.let { if (it.id != thing.id) shared.add(blindKey) }
            exact[norm] = thing
            blind[blindKey] = thing
        }
    }

    /** 拿掉一样，文件夹连里面的一起。 */
    fun drop(id: String) {
        synchronized(gate) {
            val thing = items.remove(id) ?: return
            if (thing.isFile && lift(id)) return
            val current = HashMap(items)
            fun hasWay(start: String): Boolean {
                var at = start
                val seen = HashSet<String>()
                while (at != root) {
                    if (!seen.add(at)) return false
                    val item = current[at] ?: return false
                    at = item.up ?: return false
                }
                return true
            }
            reset(current.filterKeys(::hasWay))
        }
    }

    private companion object {
        fun composed(path: String): String = path.canon()
        fun key(path: String): String = composed(path).uppercase(Locale.ROOT)
    }
}
