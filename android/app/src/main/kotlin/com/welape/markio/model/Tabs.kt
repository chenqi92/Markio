package com.welape.markio.model

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.library.FileNode
import com.welape.markio.library.PlaceID

/** 平板上开着的几篇，排成一排标签。 */
@Stable
class Tabs {
    /** `isPassing` 只是看一眼，再点另一篇就换掉它。`isPinned` 固定在最前面。 */
    data class Tab(val id: DocID, val place: PlaceID, val path: String, val isPassing: Boolean = false, val isPinned: Boolean = false) {
        constructor(card: DocCard, isPassing: Boolean = false) : this(card.id, card.place, card.path, isPassing)

        /** 单独打开的一个文件，不在哪个来源里。 */
        val isLoose get() = place == id
        val file get() = path.substringAfterLast('/')
        val name get() = FileNode(file).name
    }

    /** 关掉的一个，和它原来排在第几。 */
    class Closed(val tab: Tab, val at: Int)

    var list by mutableStateOf(emptyList<Tab>()); private set

    /** 最近用过的在前。 */
    var used = emptyList<DocID>(); private set

    /** 关掉的，最近的在后。 */
    var closed by mutableStateOf(emptyList<Closed>()); private set

    /** 正按住 Ctrl 挨个换，先不改先后。 */
    var cycling: Int? = null; private set

    /** 关掉了哪一篇，让拿着它的编辑器收好。 */
    var onClose: (DocID) -> Unit = {}

    operator fun get(id: DocID) = list.firstOrNull { it.id == id }
    private fun index(id: DocID?) = list.indexOfFirst { it.id == id }.takeIf { it >= 0 }
    private val pinned get() = list.count { it.isPinned }

    /** 换到这一篇，没有就在 `last` 后面添一个。 */
    fun open(card: DocCard, last: DocID?, isPassing: Boolean = false) {
        use(card.id)
        if (index(card.id) != null) { if (!isPassing) keep(card.id); return }
        closed = closed.filter { it.tab.id != card.id }
        val old = if (isPassing) list.firstOrNull { it.isPassing } else null
        if (old != null) {
            list = list.map { if (it.id == old.id) Tab(card, true) else it }
            used = used - old.id
            return onClose(old.id)
        }
        val at = maxOf(index(last)?.plus(1) ?: list.size, pinned)
        list = list.take(at) + Tab(card, isPassing) + list.drop(at)
    }

    fun use(id: DocID) { if (cycling == null) used = listOf(id) + (used - id) }

    /** 开始改了、点了两下、拖动了，就不再是看一眼。 */
    fun keep(id: DocID) { if (this[id]?.isPassing == true) list = list.map { if (it.id == id) it.copy(isPassing = false) else it } }

    fun pin(id: DocID, isPinned: Boolean) {
        val tab = this[id]?.takeIf { it.isPinned != isPinned } ?: return
        val rest = list - tab
        val at = rest.count { it.isPinned }
        list = rest.take(at) + tab.copy(isPinned = isPinned, isPassing = false) + rest.drop(at)
    }

    /** 同名的几个，名字后面跟上在哪里：先说所在的文件夹，还分不清就多说一层。`rooms` 给的是从最外面到它这里经过的每一层。 */
    fun notes(rooms: (Tab) -> List<String>): Map<DocID, String> {
        val out = HashMap<DocID, String>()
        for (some in list.groupBy { it.name.lowercase() }.values) if (some.size > 1) {
            val all = some.map { it.id to rooms(it) }
            var layers = 1
            fun notes() = all.map { it.second.takeLast(layers).joinToString("/") }
            while (layers < all.maxOf { it.second.size } && notes().distinct().size < all.size) layers++
            all.zip(notes()).forEach { (one, note) -> out[one.first] = note }
        }
        return out
    }

    // region 关

    fun close(ids: Set<DocID>) {
        // 从右往左关，倒着恢复时每一个都回得到原来的位置。
        for (at in list.indices.reversed()) if (list[at].id in ids) {
            val tab = list[at]
            closed = (closed + Closed(tab, at)).takeLast(MOST)
            list = list - tab
            used = used - tab.id
            onClose(tab.id)
        }
    }

    /** 来源断开了、文件没了，不留着让人恢复。 */
    fun forget(ids: Set<DocID>) {
        close(ids)
        closed = closed.filter { it.tab.id !in ids }
    }

    /** 刚关掉的那一个，放回原处。`card` 是它现在叫什么、在哪里，空的是已经没了。 */
    fun reopen(card: DocCard?) {
        val old = closed.lastOrNull() ?: return
        closed = closed.dropLast(1)
        if (card == null) return
        // 只看一眼的只有一个，已经有了就不再添。
        val tab = Tab(card, old.tab.isPassing && list.none { it.isPassing }).copy(isPinned = old.tab.isPinned)
        if (index(tab.id) == null) {
            val at = if (tab.isPinned) minOf(old.at, pinned) else old.at.coerceIn(pinned, list.size)
            list = list.take(at) + tab + list.drop(at)
        }
        use(tab.id)
    }

    enum class Others { All, Rest, Left, Right }

    /** 相对于这一个，要关哪几个。固定着的不跟着关。 */
    fun ids(which: Others, id: DocID? = null): Set<DocID> {
        val at = if (which == Others.All) 0 else index(id) ?: return emptySet()
        val some = when (which) {
            Others.All -> list
            Others.Rest -> list.filter { it.id != id }
            Others.Left -> list.take(at)
            Others.Right -> list.drop(at + 1)
        }
        return some.filter { !it.isPinned }.mapTo(LinkedHashSet()) { it.id }
    }

    // endregion

    // region 换地方

    fun move(id: DocID, goal: Int) {
        val tab = this[id] ?: return
        val rest = list - tab
        val pinned = rest.count { it.isPinned }
        val at = if (tab.isPinned) minOf(goal, pinned) else goal.coerceIn(pinned, rest.size)
        list = rest.take(at) + tab.copy(isPassing = false) + rest.drop(at)
    }

    /** 左右隔壁，到头了绕回去。 */
    fun beside(id: DocID?, step: Int): DocID? {
        if (list.isEmpty()) return null
        val at = index(id) ?: return if (step > 0) list.first().id else list.last().id
        return list[(at + step + list.size) % list.size].id
    }

    fun cycle(step: Int, id: DocID?): DocID? {
        if (used.isEmpty()) return null
        // 停在书架上的时候，头一下回到最近看的那一篇。
        val at = cycling ?: used.indexOf(id)
        val next = (at + step + used.size) % used.size
        cycling = next
        return used[next]
    }

    /** 松开了 Ctrl。 */
    fun settle(id: DocID?) {
        if (cycling == null) return
        cycling = null
        id?.let(::use)
    }

    /** 改了名、挪了位置的跟着变，找不到的留着原来的名字。 */
    fun follow(card: (DocID) -> DocCard?) {
        val next = list.map { tab -> card(tab.id)?.let { tab.copy(place = it.place, path = it.path) } ?: tab }
        if (next != list) list = next
    }

    /** 重开应用时放回来。关掉的不知道原来在第几个，恢复时放最后。 */
    fun restore(list: List<Tab>, used: List<DocID>, closed: List<Tab>) {
        this.list = list
        this.used = used
        this.closed = closed.map { Closed(it, Int.MAX_VALUE) } + this.closed
    }

    // endregion

    private companion object {
        const val MOST = 20
    }
}

/** 看过的地方，前进后退用。 */
class Trail {
    data class Step(val doc: DocID?, val place: Int = 0)

    private val back = ArrayList<Step>()
    private val ahead = ArrayList<Step>()

    val canGoBack get() = back.isNotEmpty()
    val canGoAhead get() = ahead.isNotEmpty()

    /** 要离开 `here` 去别处了。 */
    fun leave(here: Step) {
        ahead.clear()
        if (back.lastOrNull() != here) back += here
        if (back.size > 100) back.removeAt(0)
    }

    /** 退一步或者进一步。`isThere` 说那里还去不去得了，去不了的跳过去。 */
    fun go(isBack: Boolean, here: Step, isThere: (Step) -> Boolean): Step? {
        val from = if (isBack) back else ahead
        while (from.isNotEmpty()) {
            val next = from.removeAt(from.size - 1)
            // 就是现在这里的，退了等于没退。
            if (next == here || !isThere(next)) continue
            (if (isBack) ahead else back) += here
            return next
        }
        return null
    }
}
