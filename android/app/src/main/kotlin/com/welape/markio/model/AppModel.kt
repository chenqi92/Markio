package com.welape.markio.model

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.library.Library
import com.welape.markio.library.LibraryEvent
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID
import com.welape.markio.library.PlaceStatus
import com.welape.markio.library.TagCount
import com.welape.markio.text.Span
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.util.Locale
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch

/** 界面看到的全部数据。动静从资料库来，这里只负责重新取一遍，不自己记账。只在主线程上用。 */
@Stable
class AppModel(val library: Library, private val memory: Memory, private val scope: CoroutineScope) {
    /** 正看着哪一栏。 */
    sealed interface Section {
        data object Shelf : Section
        data object All : Section
        data object Todos : Section
        data object Search : Section
        data object Bin : Section
        data class OfBook(val id: String) : Section
        data class OfPlace(val id: PlaceID) : Section
        data class OfTag(val name: String) : Section
    }

    var places by mutableStateOf(emptyList<Place>()); private set
    var status by mutableStateOf(emptyMap<PlaceID, PlaceStatus>()); private set

    /** 所有来源的文档，最近改的在前。 */
    var docs by mutableStateOf(emptyList<DocCard>()); private set
    var books by mutableStateOf(emptyList<Book>()); private set
    var tags by mutableStateOf(emptyList<TagCount>()); private set
    var isLoaded by mutableStateOf(false); private set

    /** 刚才没做成的事，说一句就好。 */
    var trouble by mutableStateOf<String?>(null)
    var section by mutableStateOf<Section>(Section.Shelf)

    /** 正打开的一篇。 */
    var doc by mutableStateOf<DocID?>(null)

    /** 打开以后翻到哪里：搜索、反向链接点进来用。 */
    var place: Span? = null

    /** 刚新建的那一篇，打开就能写，不用再点一下。 */
    var fresh: DocID? = null

    /** 正开着的编辑器各自关心自己那一篇。 */
    private val listeners = HashMap<DocID, MutableList<() -> Unit>>()

    init {
        scope.launch { library.events.collect(::hear) }
    }

    /** 第一次打开也有地方可写，不用先连什么。 */
    suspend fun begin() {
        attempt {
            if (library.places().isEmpty()) {
                val own = library.addOwn("随手记")
                library.create(own.id, "", "从这里开始", WELCOME)
            }
            refresh()
        }
        isLoaded = true
        library.start()
    }

    suspend fun refresh() {
        // 取齐了一起换上，不让界面看见一半新一半旧。
        val places = library.places()
        val status = places.associate { it.id to library.status(it.id) }
        val docs = library.docs()
        val tags = library.tags()
        this.places = places
        this.status = status
        this.docs = docs
        this.tags = tags
        books = Book.sort(docs, places, memory)
        if (docs.none { it.id == going }) going = null
    }

    private suspend fun hear(event: LibraryEvent) {
        when (event) {
            is LibraryEvent.Status -> status = status + (event.place to library.status(event.place))
            is LibraryEvent.Incoming -> listeners[event.doc]?.toList()?.forEach { it() }
            is LibraryEvent.Docs -> attempt { refresh() }
        }
    }

    /** 这一篇在别处被改过时叫一声。返回的那个叫一下就不再听。 */
    fun listen(doc: DocID, hear: () -> Unit): () -> Unit {
        listeners.getOrPut(doc, ::mutableListOf).add(hear)
        return { listeners[doc]?.let { it.remove(hear); if (it.isEmpty()) listeners.remove(doc) } }
    }

    /** 做一件事，没做成就告诉用户，不吞掉。 */
    suspend fun <T> attempt(work: suspend () -> T): T? = try {
        work()
    } catch (stop: CancellationException) {
        throw stop
    } catch (error: Exception) {
        trouble = error.message ?: "没做成"
        null
    }

    /** 点一下就去做，做完重新取一遍。 */
    fun run(work: suspend () -> Unit) {
        scope.launch {
            attempt(work)
            attempt { refresh() }
        }
    }

    /** 界面已经退出去了还得做完的事。 */
    fun finish(work: suspend () -> Unit) {
        finishing.removeAll { it.isCompleted }
        finishing += scope.launch { attempt(work) }
    }

    /** 刚关掉的那一篇存好了再打开，不然看到的是少几个字的旧样子。 */
    suspend fun finished() = finishing.toList().joinAll()
    private val finishing = ArrayList<Job>()

    fun card(id: DocID) = docs.firstOrNull { it.id == id }

    /** 合不上的另一份，原来那篇叫什么。 */
    fun clashName(copy: DocCard) = copy.original?.let(::card)?.name ?: copy.name
    fun placeOf(id: PlaceID) = places.firstOrNull { it.id == id }
    fun book(id: String) = books.firstOrNull { it.id == id }

    /** 两份合不上，等人来选的。 */
    val clashes get() = docs.filter { it.original != null }

    fun docs(section: Section): List<DocCard> = when (section) {
        is Section.OfBook -> docs.filter { Book.id(it) == section.id }
        is Section.OfPlace -> docs.filter { it.place == section.id }
        else -> docs
    }

    /** 列表和正文并排时，选了一栏就先摆出第一篇，不留一大片空白。 */
    fun showFirst() {
        val now = section
        if (doc != null || now != Section.All && now !is Section.OfBook && now !is Section.OfPlace) return
        docs(now).firstOrNull { it.id != going }?.let { show(it.id) }
    }

    /** 列表和正文正并排着，往回退就是两样一起离开。 */
    var isSplit = false

    /** 正在扔掉的，列表里还没来得及去掉。 */
    private var going: DocID? = null

    /** 在正看着的那个文集里新建一篇。 */
    fun newDoc() {
        val now = section
        val book = (now as? Section.OfBook)?.let { book(it.id) }
        val place = book?.place ?: (now as? Section.OfPlace)?.id ?: places.firstOrNull { !it.isReadOnly }?.id
        if (place == null) trouble = "没有能写的来源，先添加一个文件夹" else create(place, book?.folder.orEmpty(), "未命名", "")
    }

    /** 今天的日记，有就打开，没有就新建。 */
    fun today() {
        val place = places.firstOrNull { !it.isReadOnly }?.id ?: return
        val day = LocalDate.now()
        val old = docs.firstOrNull { it.place == place && it.path == "日记/$day.md" }
        if (old != null) return show(old.id)
        create(place, "日记", "$day", "# ${day.format(DateTimeFormatter.ofPattern("M月d日 EEEE", Locale.SIMPLIFIED_CHINESE))}\n\n")
    }

    private fun create(place: PlaceID, folder: String, name: String, text: String) {
        scope.launch {
            val card = attempt { library.create(place, folder, name, text) }
            attempt { refresh() }
            fresh = card?.id
            card?.let { show(it.id) }
        }
    }

    /** 写完离开了。没收拾成也不要紧，还是原来的样子。 */
    suspend fun tidy(id: DocID) = try {
        library.tidy(id)
    } catch (stop: CancellationException) {
        throw stop
    } catch (_: Exception) {
    }

    fun show(id: DocID, at: Span? = null) {
        place = at
        doc = id
    }

    fun trash(card: DocCard) {
        going = card.id
        if (doc == card.id) doc = null
        run { library.trash(card.id) }
    }

    fun move(card: DocCard, path: String) = run { library.move(card.id, path) }

    /** 只改名，还留在原来的文件夹里。 */
    fun rename(card: DocCard, name: String) {
        val clean = name.trim()
        if (clean.isNotEmpty()) move(card, (if (card.folder.isEmpty()) "" else card.folder + "/") + clean + ".md")
    }

    /** 往回退一步。已经在最外面就返回假，交给系统。 */
    fun back(): Boolean {
        when {
            isSplit && section != Section.Shelf -> {
                section = Section.Shelf
                doc = null
            }
            doc != null -> doc = null
            section != Section.Shelf -> section = Section.Shelf
            else -> return false
        }
        return true
    }
}

/** 记在这台设备上的几个小选择。 */
interface Memory {
    var skin: String
    var shade: Shade
    var bookColors: Map<String, Int>
}

enum class Shade(val title: String) { Auto("跟随系统"), Light("白天"), Dark("夜里") }
