package com.welape.markio.side

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.library.DocID
import com.welape.markio.library.FileNode
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID
import com.welape.markio.library.Recent
import com.welape.markio.library.Star
import com.welape.markio.model.AppModel
import com.welape.markio.model.Files
import com.welape.markio.model.Where
import com.welape.markio.model.above
import com.welape.markio.model.isInside
import com.welape.markio.model.key

/** 侧栏里的文件树：展开了哪些、选中了哪些、键盘停在哪一行。 */
@Stable
class TreeState(private val model: AppModel) {
    enum class Part(val title: String) { Stars("收藏"), Recents("最近"), Files("文件") }

    /** 一行。`id` 是认它的字，换了位置就换了。 */
    sealed interface Row {
        val id: String
        val name: String
        val depth: Int get() = 0

        data class Head(val part: Part, val isOpen: Boolean) : Row { override val id = "段${part.name}"; override val name = "" }
        data class Starred(val star: Star) : Row { override val id = "星${star.place}/${star.path}"; override val name = star.name }
        data class Seen(val one: Recent) : Row { override val id = "近${one.id}"; override val name = one.name }
        data class Source(val place: Place, val isOpen: Boolean) : Row { val own = Where(place.id, ""); override val id = own.key; override val name = place.name }
        data class File(val own: Where, val node: FileNode, override val depth: Int, val isOpen: Boolean) : Row { override val id = own.key; override val name get() = node.name }

        /** 正在起名字的新文件、新文件夹。 */
        data class Fresh(val isFolder: Boolean, override val depth: Int) : Row { override val id = "新"; override val name = "" }
    }

    var rows by mutableStateOf(emptyList<Row>()); private set

    /** “最近”和收藏里名字一样的，后面要说在哪个文件夹。 */
    var twins by mutableStateOf(emptySet<String>()); private set

    /** 展开着的文件夹。全部来源一起看时，来源自己也在里面。 */
    var open by mutableStateOf(emptySet<Where>()); private set

    /** 只看这一处，空的是全部来源。 */
    var place by mutableStateOf<PlaceID?>(null); private set
    var shut by mutableStateOf(emptySet<Part>()); private set
    var picked by mutableStateOf(emptySet<String>()); private set

    /** 键盘停在哪一行，按住 Shift 从哪一行选起。 */
    var lead by mutableStateOf<String?>(null); private set
    private var anchor: String? = null

    /** 要翻到看得见的那一行。`turn` 变了就算新的一次；那一行还没摆出来就等着。 */
    data class Goal(val id: String, val turn: Int)
    var goal by mutableStateOf<Goal?>(null); private set

    private val files get() = model.files

    fun look(place: PlaceID?) {
        if (place == this.place) return
        this.place = place
        clear()
        build()
    }
    private fun clear() { picked = emptySet(); lead = null; anchor = null }

    // region 摆

    /** 照展开的样子排成一行一行。名单、次序、起名的变了都来叫一次。 */
    fun build() {
        val out = ArrayList<Row>()
        fun isMine(own: PlaceID?) = place == null || own == null || own == place
        val stars = files.stars.filter { isMine(it.place) }
        val recents = files.recents.filter { isMine(it.place) }.take(MOST)
        twins = (stars.map { it.name } + recents.map { it.name }).groupBy { it }.filterValues { it.size > 1 }.keys
        if (stars.isNotEmpty()) {
            out += Row.Head(Part.Stars, Part.Stars !in shut)
            if (Part.Stars !in shut) out += stars.map(Row::Starred)
        }
        if (recents.isNotEmpty()) {
            out += Row.Head(Part.Recents, Part.Recents !in shut)
            if (Part.Recents !in shut) out += recents.map(Row::Seen)
        }
        if (out.isNotEmpty()) out += Row.Head(Part.Files, Part.Files !in shut)
        if (out.isEmpty() || Part.Files !in shut) {
            val only = place
            if (only != null) add(Where(only, ""), 0, out) else for (one in model.places) {
                val own = Where(one.id, "")
                out += Row.Source(one, own in open)
                if (own in open) add(own, 1, out)
            }
        }
        if (out != rows) rows = out
        settle()
    }

    private fun add(folder: Where, depth: Int, out: ArrayList<Row>) {
        (files.naming as? Files.Naming.Fresh)?.takeIf { it.folder == folder }?.let { out += Row.Fresh(it.isFolder, depth) }
        for (node in files.children(folder)) {
            val own = Where(folder.place, node.path)
            val isOpen = node.isFolder && own in open
            out += Row.File(own, node, depth, isOpen)
            if (isOpen) add(own, depth + 1, out)
        }
    }

    // endregion

    // region 展开

    fun toggle(own: Where) = set(own, own !in open)

    fun set(own: Where, isOpen: Boolean) {
        if (own in open == isOpen) return
        open = if (isOpen) open + own else open - own
        build()
    }

    fun toggle(part: Part) {
        shut = if (part in shut) shut - part else shut + part
        build()
    }

    fun shutAll() {
        open = emptySet()
        build()
    }

    /** 让这个文件夹里面的都看得见：正看着别的来源就换过去，上面几层都展开。 */
    fun expose(folder: Where) {
        if (place != null && place != folder.place) { place = folder.place; clear() }
        unfold(folder)
        build()
    }

    private fun unfold(folder: Where) {
        shut = shut - Part.Files
        // 只看一处的时候，来源自己不占一行，也不用展开。
        open = open + generateSequence(folder) { it.above }.filterNot { it.path.isEmpty() && place != null }
    }

    /** 展开到这一个，选中它，翻到看得见。 */
    fun reveal(own: Where) {
        if (place != null && place != own.place) return
        own.above?.let(::unfold)
        build()
        pick(own.key)
    }

    fun restore(open: Set<Where>, place: PlaceID?) {
        this.open = open
        this.place = place
        build()
    }

    /** 改了名、挪了位置，展开着的和选中的跟着走。 */
    fun follow(old: Where, new: Where) {
        fun moved(own: Where) = if (own == old) new else if (own.isInside(old)) Where(new.place, new.path + own.path.drop(old.path.length)) else own
        fun moved(id: String) = if (id == old.key) new.key else if (id.startsWith(old.key + "/")) new.key + id.drop(old.key.length) else id
        open = open.mapTo(HashSet(), ::moved)
        picked = picked.mapTo(HashSet()) { moved(it) }
        lead = lead?.let { moved(it) }
        anchor = anchor?.let { moved(it) }
        build()
    }

    // endregion

    // region 选

    enum class Reach { Only, Toggle, Extend }

    fun pick(id: String, reach: Reach = Reach.Only) {
        when (reach) {
            Reach.Only -> { picked = setOf(id); anchor = id }
            Reach.Toggle -> { picked = if (id in picked) picked - id else picked + id; anchor = id }
            Reach.Extend -> {
                val (from, to) = index(anchor) to index(id)
                if (from < 0 || to < 0) return pick(id)
                picked = rows.subList(minOf(from, to), maxOf(from, to) + 1).filter { it !is Row.Head }.mapTo(HashSet()) { it.id }
            }
        }
        lead = id
        aim(id)
    }

    /** 刚建好的那一行，要等名单换过才有它，摆出来了再翻过去。 */
    fun aim(id: String) { goal = Goal(id, (goal?.turn ?: 0) + 1) }

    /** 没了的、收起来看不见的，不再算选中。不然按一下删除，删掉的是看不见的那几个。 */
    private fun settle() {
        if (picked.isEmpty()) return
        val seen = rows.mapTo(HashSet()) { it.id }
        val isWhole = model.places.all { files.trees[it.id]?.isPartial == false }
        // 名单还没来全的先不管。
        if (isWhole && goal?.id !in picked) picked = picked.filterTo(HashSet()) { it in seen }
    }

    private fun index(id: String?) = if (id == null) -1 else rows.indexOfFirst { it.id == id }
    val leadRow get() = rows.getOrNull(index(lead))

    /** 上下移动，分段的标题跳过去。 */
    fun move(step: Int, isExtending: Boolean = false) {
        var at = index(lead).let { if (it < 0 && step < 0) rows.size else it }
        do at += step while (rows.getOrNull(at) is Row.Head)
        rows.getOrNull(at)?.let { pick(it.id, if (isExtending) Reach.Extend else Reach.Only) }
    }

    fun moveToEnd(isBottom: Boolean) {
        lead = null
        move(if (isBottom) -1 else 1)
    }

    private fun folder(row: Row?): Pair<Where, Boolean>? = when (row) {
        is Row.Source -> row.own to row.isOpen
        is Row.File -> if (row.node.isFolder) row.own to row.isOpen else null
        else -> null
    }

    /** 右键：没展开的展开，展开了的进到里面第一个。 */
    fun goIn() { folder(leadRow)?.let { (own, isOpen) -> if (isOpen) move(1) else set(own, true) } }

    /** 左键：展开着的收起来，不然回到外面一层。 */
    fun goOut() {
        val row = leadRow ?: return
        folder(row)?.let { (own, isOpen) -> if (isOpen) return set(own, false) }
        (row as? Row.File)?.own?.above?.key?.let { if (index(it) >= 0) pick(it) }
    }

    /** 连着打几个字，跳到名字以它开头的下一个。只打了一个字的时候往下一个找，接着打的停在原处也算。 */
    fun jump(letters: String) {
        val from = index(lead).let { if (letters.length > 1) maxOf(it, 0) else it + 1 }
        val order = rows.indices.drop(from) + rows.indices.take(from)
        order.firstOrNull { rows[it].name.startsWith(letters, ignoreCase = true) }?.let { pick(rows[it].id) }
    }

    /** 选中的文件和文件夹。选中的文件夹里面的不再单独算。 */
    val chosen: List<Where> get() {
        val all = rows.filterIsInstance<Row.File>().filter { it.id in picked }.map { it.own }
        val set = all.toHashSet()
        return all.filter { own -> generateSequence(own.above) { it.above }.none { it in set } }
    }

    /** 新的放在哪个文件夹里：选中的文件夹里面，或者选中的文件旁边。 */
    val room: Where? get() = when (val row = leadRow) {
        is Row.Source -> row.own
        is Row.File -> if (row.node.isFolder) row.own else row.own.above
        else -> place?.let { Where(it, "") }
    }

    // endregion

    /** 正开着的这一篇在树里是哪一行。 */
    fun isNow(row: Row, doc: DocID?, own: Where?) = when (row) {
        is Row.File -> own != null && row.own == own
        is Row.Seen -> doc != null && row.one.id == doc
        is Row.Starred -> own != null && row.star.place == own.place && row.star.path == own.path
        else -> false
    }

    private companion object {
        const val MOST = 5
    }
}
