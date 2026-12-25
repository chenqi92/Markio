package com.welape.markio.model

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.library.FileNode
import com.welape.markio.library.FileTree
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID
import com.welape.markio.library.Recent
import com.welape.markio.library.Star
import com.welape.markio.library.Trouble
import java.time.Instant

/** 每个来源里有哪些文件，和对它们能做的事。文件和文件夹都行，不只是文档。只在主线程上用。 */
@Stable
class Files(private val model: AppModel, private val memory: Memory) {
    private val library get() = model.library
    var trees by mutableStateOf(emptyMap<PlaceID, FileTree>()); private set
    var stars by mutableStateOf(emptyList<Star>()); private set
    var recents by mutableStateOf(emptyList<Recent>()); private set

    private var ordered by mutableStateOf(memory.order)
    var order: FileTree.Order
        get() = ordered
        set(new) { ordered = new; memory.order = new }
    private var extras by mutableStateOf(memory.showsExtras)

    /** 图片和别的文件也列出来。 */
    var showsExtras: Boolean
        get() = extras
        set(new) { extras = new; memory.showsExtras = new }

    private var follows by mutableStateOf(memory.followsDoc)

    /** 换了标签，树自动展开到正开着的那一篇。 */
    var followsDoc: Boolean
        get() = follows
        set(new) { follows = new; memory.followsDoc = new }

    /** 就地起名：给已有的改名，或者给新的起名。 */
    sealed interface Naming {
        data class Old(val own: Where) : Naming
        data class Fresh(val folder: Where, val isFolder: Boolean) : Naming
    }
    var naming by mutableStateOf<Naming?>(null)

    /** 正要挪的几个，等人挑文件夹。 */
    var moving by mutableStateOf(emptyList<Where>())

    /** 装着东西的文件夹，扔之前等人点头。 */
    var throwing by mutableStateOf(emptyList<Where>())

    /** 看过一次文件树才跟着更新。 */
    private var isWatched = false

    // region 名单

    suspend fun watch() {
        // 上一次还没取到就被叫停的，要再取一遍。
        if (isWatched && trees.isNotEmpty()) return
        isWatched = true
        model.attempt { load() }
    }

    /** 取齐了一起换上。够不着的那一处留着上次的，不碍着别处。 */
    suspend fun load() {
        if (isWatched) {
            val next = HashMap<PlaceID, FileTree>()
            for (place in model.places) next[place.id] = try { library.tree(place.id) } catch (_: Trouble) { trees[place.id] ?: continue }
            trees = next
        }
        stars = library.stars()
        recents = library.recents()
    }

    suspend fun loadRecents() { model.attempt { recents = library.recents() } }

    fun children(own: Where) = trees[own.place]?.children(own.path, order, showsExtras).orEmpty()
    fun node(own: Where) = trees[own.place]?.node(own.path)
    fun kind(own: Where) = if (own.path.isEmpty()) FileNode.Kind.FOLDER else node(own)?.kind ?: FileNode.Kind.of(own.path)
    private fun isFolder(own: Where) = kind(own) == FileNode.Kind.FOLDER

    /** 一处来源的全部文件夹，从上到下，来源自己在最前面。 */
    fun folders(place: PlaceID): List<Where> {
        val tree = trees[place] ?: return emptyList()
        val out = ArrayList<Where>()
        fun add(path: String) {
            out += Where(place, path)
            for (node in tree.children(path, showsExtras = true)) if (node.isFolder) add(node.path)
        }
        add("")
        return out
    }

    /** 文件夹里面一共有几个文件。 */
    fun count(own: Where) = if (isFolder(own)) trees[own.place]?.files(own.path)?.size ?: 0 else 0

    // endregion

    // region 打开

    /** 打开一个。文档、文字文件、图片自己看，别的交给系统。 */
    fun open(own: Where, at: AppModel.Spot? = null, isPassing: Boolean = false) = model.act { visit(own, at, isPassing) }

    suspend fun visit(own: Where, at: AppModel.Spot? = null, isPassing: Boolean = false) {
        val kind = kind(own)
        if (kind == FileNode.Kind.FOLDER) return
        // 附件还没取到这台设备上的，点开就是要取。
        library.fetch(own.path, own.place)
        when (kind) {
            FileNode.Kind.FOLDER -> return
            FileNode.Kind.DOC, FileNode.Kind.TEXT -> Unit
            FileNode.Kind.PICTURE -> model.note(DocCard(library.id(own.path, own.place), own.place, own.path, own.name, "", node(own)?.modified ?: Instant.now()))
            // 不认识的扩展名，里面是字的也照样能看能写。
            FileNode.Kind.OTHER -> try {
                model.note(library.open(own.path, own.place).card)
            } catch (trouble: Trouble) {
                if (trouble.code != Trouble.Code.Unreadable) throw trouble
                model.handing = own
                return
            }
        }
        val id = library.id(own.path, own.place)
        if (model.find(id) == null) model.note(library.card(id) ?: DocCard(id, own.place, own.path, own.name, "", Instant.now()))
        model.show(id, at, isPassing)
    }

    fun isStarred(own: Where) = stars.any { it.place == own.place && it.path == own.path }
    fun star(own: Where, isOn: Boolean) = model.act {
        library.setStar(own.path, own.place, isOn)
        stars = library.stars()
    }

    fun forgetRecent(id: DocID) = model.act {
        library.forgetRecent(id)
        recents = library.recents()
    }

    // endregion

    // region 起名字

    /** 名字框里先放什么。文档不带 `.md`，免得误删。 */
    fun nameToEdit(own: Where) = node(own)?.name ?: own.name.removeSuffix(".md")

    /** 起的名字里有斜杠，不当成放进另一个文件夹。 */
    private fun single(name: String) = name.replace('/', ' ').trim()

    /** 名字起好了。空着就是不要了。 */
    fun name(text: String) {
        val now = naming ?: return
        naming = null
        when (now) {
            is Naming.Old -> rename(now.own, text)
            is Naming.Fresh -> make(text, now.folder, now.isFolder)
        }
    }

    /** 文档没写扩展名的还用原来的，别的文件写什么是什么。 */
    fun rename(own: Where, text: String) {
        val name = single(text)
        val above = own.above ?: return
        if (name.isEmpty() || name == nameToEdit(own)) return
        model.act {
            move(own, above / name)
            model.refresh()
        }
    }

    /** 真的建出来。撞了名就编号，不动原来的。 */
    fun make(text: String, folder: Where, isFolder: Boolean) {
        val name = single(text)
        if (name.isEmpty()) return
        model.act {
            if (isFolder) {
                val path = library.makeFolder((folder / name).path, folder.place)
                model.refresh()
                return@act model.reveal(Where(folder.place, path))
            }
            val kind = FileNode.Kind.of(name)
            // 写了别的扩展名的，照写的来。
            if (kind != FileNode.Kind.DOC && '.' in name && (kind == FileNode.Kind.TEXT || name.substringAfterLast('.').all { it.code < 128 && it.isLetter() })) {
                val path = library.attach(ByteArray(0), name, folder.path, folder.place)
                model.refresh()
                visit(Where(folder.place, path))
            } else {
                val card = library.create(folder.place, folder.path, name.removeSuffix(".md"), "")
                model.fresh = card.id
                model.refresh()
                model.show(card.id)
            }
        }
    }

    // endregion

    // region 挪、扔

    /** 能不能放进这个文件夹。同一个来源里才行，也不能放进自己里面。 */
    fun canMove(files: List<Where>, goal: Where) = model.isWritable(goal.place) && files.isNotEmpty() &&
        files.all { it.place == goal.place && it != goal && !goal.isInside(it) } && files.any { it.above != goal }

    fun move(files: List<Where>, goal: Where) {
        if (!canMove(files, goal)) return
        model.act {
            var last: Where? = null
            for (own in files) if (own.above != goal) last = move(own, goal / own.name)
            model.refresh()
            last?.let(model::reveal)
        }
    }

    /** 返回真正挪到了哪里。 */
    private suspend fun move(own: Where, goal: Where): Where {
        // 手上没存的先存好，不然存的时候还以为它在老地方。
        model.keeping.saveAll()
        val path = if (isFolder(own)) library.moveFolder(own.path, goal.path, own.place) else library.move(own.path, goal.path, own.place).path
        return Where(own.place, path).also { model.follow(own, it) }
    }

    fun duplicate(own: Where) = model.act {
        val path = library.duplicate(own.path, own.place)
        model.refresh()
        visit(Where(own.place, path))
    }

    /** 装着东西的文件夹，先问一句。 */
    fun trash(files: List<Where>, isSure: Boolean = false) {
        val all = files.filter { model.isWritable(it.place) && it.path.isNotEmpty() }
        if (all.isEmpty()) return
        if (!isSure && all.any { count(it) > 0 }) return Unit.also { throwing = all }
        throwing = emptyList()
        model.act {
            // 最后几个字先存好，回收站里的才是全的。
            model.keeping.saveAll()
            model.leave { card -> all.any { it.place == card.place && (it.path == card.path || Where(card.place, card.path).isInside(it)) } }
            try {
                for (own in all) if (isFolder(own)) library.trashFolder(own.path, own.place) else library.trash(own.path, own.place)
            } finally {
                model.refresh()
            }
        }
    }

    // endregion

    /** 双链的写法。重名的带上文件夹，才指得准。 */
    fun link(own: Where): String {
        val stem = own.name.substringBeforeLast('.', own.name)
        val twins = model.docs.count { it.stem.equals(stem, ignoreCase = true) }
        return if (twins > 1) "[[${own.path.substringBeforeLast('.', own.path)}]]" else "[[$stem]]"
    }

    /** 新的放在哪里：正看着的文件夹；看不出来就是第一个能写的来源。 */
    fun room(): Where? = model.room?.takeIf { model.isWritable(it.place) } ?: model.writable.firstOrNull()?.let { Where(it.id, "") }

    /** 只有一处来源的，最外面就是它里面的东西。 */
    fun outside(): Where? = model.places.singleOrNull()?.let { Where(it.id, "") }
    fun title(own: Where): String = if (own.path.isEmpty()) model.placeOf(own.place)?.name.orEmpty() else own.name
    fun placeAt(own: Where): Place? = model.placeOf(own.place)
}
