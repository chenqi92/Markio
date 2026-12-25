package com.welape.markio.model

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.ai.Assistant
import com.welape.markio.aide.Aide
import com.welape.markio.docs.GraphScope
import com.welape.markio.docs.ImportUndoTicket
import com.welape.markio.docs.ServerBookPublishTarget
import com.welape.markio.docs.SiteExportScope
import com.welape.markio.docs.refreshDueFeeds
import com.welape.markio.drawing.DiagramArtist
import com.welape.markio.drawing.Diagrams
import com.welape.markio.drawing.NoArtist
import com.welape.markio.editor.Editor
import com.welape.markio.library.BookSortMode
import com.welape.markio.library.ChapterOrder
import com.welape.markio.library.ConnectLink
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.library.FeedStore
import java.io.File
import com.welape.markio.library.FileNode
import com.welape.markio.library.FileTree
import com.welape.markio.library.Found
import com.welape.markio.library.Library
import com.welape.markio.library.LibraryEvent
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID
import com.welape.markio.library.PlaceStatus
import com.welape.markio.library.Recent
import com.welape.markio.library.Rescue
import com.welape.markio.library.SaveResult
import com.welape.markio.library.ServerSiteInfo
import com.welape.markio.library.Session
import com.welape.markio.library.TagCount
import com.welape.markio.library.Trouble
import com.welape.markio.library.signin.Grant
import com.welape.markio.platform.Gift
import com.welape.markio.side.SideState
import com.welape.markio.side.TreeState
import com.welape.markio.text.Edits
import com.welape.markio.text.FrontMatter
import com.welape.markio.text.Span
import com.welape.markio.text.Templates
import com.welape.markio.text.analyze
import java.net.URI
import java.time.Instant
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.util.Locale
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch

/** 界面看到的全部数据。动静从资料库来，这里只负责重新取一遍，不自己记账。只在主线程上用。 */
@Stable
class AppModel(val library: Library, internal val memory: Memory, internal val scope: CoroutineScope, assistant: Assistant, artist: DiagramArtist = NoArtist) {
    /** 正看着哪一栏。 */
    sealed interface Section {
        data object Shelf : Section
        data object Files : Section

        /** 全部文档，最近改的在前。 */
        data object All : Section
        data object Todos : Section
        data object Search : Section
        data object Bin : Section
        data class OfBook(val id: String) : Section
        data class OfPlace(val id: PlaceID) : Section
        data class OfTag(val name: String) : Section

        /** 文件那一页里的一层。 */
        data class InFolder(val own: Where) : Section

        /** 底栏上的几页，别的都是从它们走进去的。 */
        val isRoot get() = this == Shelf || this == Files || this == Todos || this == Search

        /** 记下来时的写法。 */
        val key get() = when (this) {
            Shelf -> "书架"
            Files -> "文件"
            All -> "文档"
            Todos -> "待办"
            Search -> "搜索"
            Bin -> "回收站"
            is OfBook -> "书$id"
            is OfPlace -> "源$id"
            is OfTag -> "签$name"
            is InFolder -> "夹${own.key}"
        }

        companion object {
            fun of(key: String): Section? = listOf(Shelf, Files, All, Todos, Search, Bin).firstOrNull { it.key == key } ?: key.drop(1).let { rest ->
                when (key.firstOrNull()) {
                    '书' -> OfBook(rest)
                    '源' -> runCatching { OfPlace(PlaceID.fromString(rest)) }.getOrNull()
                    '签' -> OfTag(rest)
                    '夹' -> runCatching { InFolder(whereOf(rest)) }.getOrNull()
                    else -> null
                }
            }
        }
    }

    /** 打开一篇以后翻到哪里。 */
    sealed interface Spot {
        /** 搜索、反向链接点进来，这几个字要看得见。`isLit` 是还要亮一下。 */
        data class Words(val range: Span, val isLit: Boolean = false) : Spot

        /** 链接里 `#` 后面的那一节。 */
        data class Heading(val anchor: String) : Spot

        /** 上次看到的地方，这个字所在的一行停在最上面。 */
        data class Top(val place: Int) : Spot
    }

    var places by mutableStateOf(emptyList<Place>()); private set
    var status by mutableStateOf(emptyMap<PlaceID, PlaceStatus>()); private set

    /** 所有来源的文档，最近改的在前。 */
    var docs by mutableStateOf(emptyList<DocCard>()); private set
    var books by mutableStateOf(emptyList<Book>()); private set
    var tags by mutableStateOf(emptyList<TagCount>()); private set

    /** 没存进去的几篇，最近写的在前。 */
    var rescues by mutableStateOf(emptyList<Rescue>()); private set
    var isLoaded by mutableStateOf(false); private set

    /** 刚才没做成的事，说一句就好。 */
    var trouble: String?
        get() = complaint
        set(new) {
            complaint = new
            remedy = null
        }
    private var complaint by mutableStateOf<String?>(null)

    /** 没做成的事有个现成的办法，点一下就行。 */
    class Remedy(val name: String, val act: () -> Unit)
    var remedy by mutableStateOf<Remedy?>(null); private set

    /** 正说着别的，就不盖掉它。 */
    fun tellOnce(why: String) { if (trouble == null) trouble = why }

    fun complain(why: String, remedy: Remedy) {
        trouble = why
        this.remedy = remedy
    }

    /** 正往用户选的文件夹里搬的来源。 */
    var moving by mutableStateOf(emptySet<PlaceID>())

    /** 正在添加、修、断开哪个来源。 */
    var placing by mutableStateOf<PlaceTask?>(null)

    /** 正看着哪一栏。 */
    private var now by mutableStateOf<Section>(Section.Shelf)
    var section: Section
        get() = now
        set(new) {
            if (new.isRoot) root = new
            if (new == Section.Files) inside = null else if (new is Section.InFolder) inside = new.own
            now = new
        }

    /** 文件那一页走到了哪一层。去别的一页转一圈，回来还在这里。 */
    private var inside: Where? = null

    /** 从底栏点过来：头一下回到走到的那一层，已经在这里了就回最外面。 */
    fun goFiles() { section = inside?.takeIf { root != Section.Files }?.let { root = Section.Files; Section.InFolder(it) } ?: Section.Files }

    /** 文集、标签这些是从哪一页走进去的，退出来还回到那里。 */
    var root by mutableStateOf<Section>(Section.Shelf); private set

    /** 搜的词和找到的。点开一条再退回来，还是这些。 */
    var words by mutableStateOf("")
    var found by mutableStateOf<List<Found>?>(null)

    /** 正打开的一篇。 */
    private var openDoc by mutableStateOf<DocID?>(null)
    var doc: DocID?
        get() = openDoc
        set(new) {
            if (new != openDoc) showsPhoneOutline = false
            openDoc = new
        }

    /** 宽屏下大纲跟窗口走，换篇不合上。 */
    private var outlineShown by mutableStateOf(memory.showsOutline)
    var showsOutline: Boolean
        get() = outlineShown
        set(new) {
            outlineShown = new
            memory.showsOutline = new
            if (new && isDesk && aide.isOpen) aide.put(false)
        }

    /** 手机上大纲是半屏弹层，换篇时收起。 */
    var showsPhoneOutline by mutableStateOf(false)

    fun toggleOutline(isNarrow: Boolean) {
        if (isNarrow) showsPhoneOutline = !showsPhoneOutline else showsOutline = !showsOutline
    }

    /** 打开以后翻到哪里。正开着的就是那一篇，也翻过去。 */
    var spot by mutableStateOf<Spot?>(null)

    /** 刚新建的那一篇，打开就能写，不用再点一下。 */
    var fresh: DocID? = null

    /** 不在书架里的文字文件、图片、单独打开的，都见过哪些。标签和题目要写名字。 */
    private val others = mutableStateMapOf<DocID, DocCard>()

    /** 一处处文件夹里有什么，和对它们能做的事。 */
    val files = Files(this, memory)

    /** 打开以后先翻出这一篇以前的版本。 */
    var historyOf by mutableStateOf<DocID?>(null)

    /** 改完好几个文件、做完一件事，底下说一句。 */
    var done by mutableStateOf<Done?>(null)
    var said by mutableStateOf<String?>(null)

    /** 要关掉的里面有没存的，等人说存不存。 */
    var closing by mutableStateOf<Closing?>(null)

    /** 正要带走的几篇。 */
    var parcel by mutableStateOf<Parcel?>(null)

    /** 带走一份。手上的先存好，抄出去的才是全的。 */
    fun handOff(all: List<Where>): Unit = act {
        val docs = all.filter { files.kind(it) == FileNode.Kind.DOC }
        if (docs.isEmpty()) return@act
        keeping.saveAll()
        val ids = docs.map { library.id(it.path, it.place) }
        // 等着人按存的，抄出去的会是旧样子，先说一声。
        val unsaved = ids.mapNotNull { (keeping.find(it) as? Editor)?.takeIf(Editor::isUnsaved) }
        if (unsaved.isNotEmpty()) return@act complain(unsaved.words(), Remedy("存了再带走") { act { unsaved.forEach { it.save() }; if (unsaved.none(Editor::isUnsaved)) handOff(all) } })
        val name = docs.singleOrNull()?.name?.substringBeforeLast('.') ?: docs[0].above?.path?.substringAfterLast('/')?.ifEmpty { null } ?: placeOf(docs[0].place)?.name.orEmpty()
        parcel = Parcel(library, ids, name, scope).also { it.look(withLinked = false) }
    }

    /** 要用系统选择器挑一个文件，值是从哪个文件旁边挑起，空字是哪里都行。 */
    var picking by mutableStateOf<String?>(null)

    var isPickingFolder by mutableStateOf(false)

    /** 正看着的要另存成一个新文件，先叫这个名字。 */
    var savingAs by mutableStateOf<String?>(null)

    /** 别的应用交过来的那一篇，看完了退回到那边去。 */
    var visitor: DocID? = null

    /** 别的应用分享来的，等人挑放在哪里。 */
    var gift by mutableStateOf<Gift?>(null)

    /** 刚登录好、还没用来连上的，连接页看见它就接着往下走。应用被收走过的，从 [Library.freshGrant] 找回来。 */
    var grant by mutableStateOf<Grant?>(null)

    /** 扫码或点开连接码带进来的直连参数。 */
    var incomingConnect by mutableStateOf<ConnectLink?>(null)

    fun connectFromLink(link: ConnectLink) {
        incomingConnect = link
    }

    /** 自己打不开的一个，等着交给别的应用。 */
    var handing by mutableStateOf<Where?>(null)

    /** 有侧栏和标签页的宽窗口。 */
    var isDesk by mutableStateOf(false)

    /** 平板上开着的几篇。手机上是空的，折叠屏合上了也留着。 */
    val tabs = Tabs().also { it.onClose = { id -> if (id != doc) keeping.find(id)?.let { one -> finish((one as Editor)::close) } } }
    val side = SideState(this)
    internal val trail = Trail()

    /** 快速打开正填着什么，空的就是没开着。 */
    var quick by mutableStateOf<String?>(null)

    /** 每一篇上次停在哪里、用哪种看法，关掉了的也记着，后看的在后。 */
    val stances = LinkedHashMap<DocID, Session.Tab>()
    internal var isRestored = false

    val sight = Sight(memory)
    val diagrams = Diagrams(artist, scope)

    /** 手上没存完的，和切走、回来时要做的。 */
    val keeping = Keeping(library, scope, ::finished) { if (isRestored) library.remember(session()); aide.pause() }

    /** 问和改：选了哪个模型，说到哪里了。 */
    val aide = Aide(this, assistant, scope)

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
            // 上次看着的那一篇，这期间也许在别处删了。
            doc?.let { id -> if (find(id) == null) library.card(id)?.let(::note) ?: run { doc = null } }
            val where = section
            if ((where is Section.OfBook || where is Section.OfPlace || where is Section.InFolder) && placeOf(where) == null) section = root
        }
        attempt { restore() }
        attempt { aide.begin() }
        isRestored = true
        // 刚从手机的样子展开、或者被系统收走又回来的，正看着的那一篇也要有个标签。
        if (isDesk) doc?.let(::find)?.let { tabs.open(it, null) }
        isLoaded = true
        library.start()
    }

    suspend fun refresh() {
        // 取齐了一起换上，不让界面看见一半新一半旧。
        val places = library.places()
        val status = places.associate { it.id to library.status(it.id) }
        val docs = library.docs()
        val tags = library.tags()
        val rescues = library.rescues()
        this.places = places
        this.status = status
        this.docs = docs
        this.tags = tags
        this.rescues = rescues
        books = Book.sort(docs, places, memory)
        files.load()
        follow()
        tabs.follow(::find)
        side.tree.build()
        scope.launch { probeServerSites() }
    }

    /** 自建 Markio 服务端的 WebDAV 来源及其站点信息（普通 WebDAV 不在表里，静默隐藏“公开”与“问题”）。 */
    var serverSites by mutableStateOf(emptyMap<PlaceID, ServerSiteInfo>()); private set
    val totalWaitingQuestions: Int get() = serverSites.values.sumOf { it.waiting }
    val firstServerPlace: PlaceID? get() = places.firstOrNull { it.id in serverSites }?.id

    suspend fun probeServerSites(only: PlaceID? = null) {
        val currentPlaces = places
        val validIds = currentPlaces.mapTo(HashSet()) { it.id }
        var next = serverSites.filterKeys { it in validIds }
        for (place in currentPlaces) {
            if (only != null && place.id != only) continue
            if (place.origin !is Place.Origin.WebDAV) {
                next = next - place.id
                continue
            }
            val info = runCatching { library.serverProbeSite(place.id) }.getOrNull()
            next = if (info != null) next + (place.id to info) else next - place.id
        }
        serverSites = next
    }

    private suspend fun hear(event: LibraryEvent) {
        when (event) {
            is LibraryEvent.Status -> {
                val wasSyncing = status[event.place]?.isSyncing == true
                val nextStatus = library.status(event.place)
                status = status + (event.place to nextStatus)
                if (wasSyncing && !nextStatus.isSyncing) {
                    scope.launch { probeServerSites(only = event.place) }
                }
            }
            is LibraryEvent.Incoming -> tell(event.doc)
            is LibraryEvent.Docs -> { attempt { refresh() }; aide.near.follow() }
            is LibraryEvent.Arrived -> {
                for (one in keeping.open.filterIsInstance<Editor>()) {
                    if (one.card.place == event.place) one.pictures.came(event.path)
                }
                attempt { files.load() }
            }
        }
    }

    /** 这一篇在别处被改过时叫一声。返回的那个叫一下就不再听。 */
    fun listen(doc: DocID, hear: () -> Unit): () -> Unit {
        listeners.getOrPut(doc, ::mutableListOf).add(hear)
        return { listeners[doc]?.let { it.remove(hear); if (it.isEmpty()) listeners.remove(doc) } }
    }

    /** 不是正开着的那个编辑器改的，让它并进来。 */
    fun tell(doc: DocID) = listeners[doc]?.toList()?.forEach { it() }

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

    /** 网断了又通，和切回来的时候：没传的接着传，没算完的接着算，到点的订阅刷新一遍。 */
    fun online() { keeping.online(); aide.near.resume() }
    fun comeBack() {
        keeping.comeBack()
        aide.near.resume()
        if (hasFeedSubscriptions) refreshDueFeeds(force = false)
    }

    /** 点一下就去做，没做成说一声。 */
    fun act(work: suspend () -> Unit) { scope.launch { attempt(work) } }

    fun card(id: DocID) = docs.firstOrNull { it.id == id }

    /** 书架里的，和见过的不在书架里的。 */
    fun find(id: DocID) = card(id) ?: others[id]
    fun note(card: DocCard) { if (card(card.id) == null) others[card.id] = card }

    /** 改了名、挪了位置的跟上。没了的就当不认识。 */
    private suspend fun follow() {
        for (card in others.values.toList()) if (!card.isLoose) {
            val now = if (card(card.id) == null) library.card(card.id) else null
            if (now == null) others -= card.id else if (now.path != card.path) others[card.id] = now
        }
    }

    /** 自己动手挪的，不等下一次来取。 */
    internal fun follow(old: Where, new: Where) {
        side.tree.follow(old, new)
        val now = section as? Section.InFolder ?: return
        if (now.own == old) section = Section.InFolder(new) else if (now.own.isInside(old)) section = Section.InFolder(Where(new.place, new.path + now.own.path.drop(old.path.length)))
    }

    /** 这几篇要扔掉了，正看着的先让开。 */
    internal fun leave(which: (DocCard) -> Boolean) {
        // 写着、写好没点的，编辑器还留在手上。不收掉，同名的再建一篇，打开的还是扔掉的那些字。
        for (one in keeping.open.filterIsInstance<Editor>()) if (which(find(one.doc) ?: one.card)) {
            one.isUnwanted = true
            one.doing?.drop()
            if (one.doc != doc && tabs[one.doc] == null) finish(one::close)
        }
        closeTabs(tabs.list.filter { tab -> find(tab.id)?.let(which) == true }.mapTo(HashSet()) { it.id }, isForgetting = true)
        if (doc?.let(::find)?.let(which) == true) doc = null
        val now = section as? Section.InFolder ?: return
        if (which(DocCard(now.own.place, now.own.place, now.own.path, "", "", Instant.EPOCH))) section = now.own.above?.let(Section::InFolder) ?: Section.Files
    }

    /** 合不上的两份留一份。另一份跟着就没有了，开着的让开。 */
    suspend fun settle(copy: DocCard, keepCopy: Boolean) {
        keeping.saveAll()
        library.settle(copy.id, keepCopy)
        leave { it.id == copy.id }
    }

    /** 刚建好、刚挪过去的，让人看得见。 */
    internal fun reveal(own: Where) { if (isDesk) side.tree.reveal(own) }

    /** 合不上的另一份，原来那篇叫什么。 */
    fun clashName(copy: DocCard) = copy.original?.let(::card)?.name ?: copy.name
    fun placeOf(id: PlaceID) = places.firstOrNull { it.id == id }
    fun book(id: String) = books.firstOrNull { it.id == id }

    /** 两份合不上，等人来选的。只看不改的选了也写不回去。 */
    val clashes get() = docs.filter { it.original != null && isWritable(it.place) }

    fun docs(section: Section): List<DocCard> = when (section) {
        is Section.OfBook -> docs.filter { Book.id(it) == section.id }
        is Section.OfPlace -> docs.filter { it.place == section.id }
        // 要去索引里问。
        is Section.OfTag -> emptyList()
        else -> docs
    }

    val writable get() = places.filter { !it.isReadOnly }
    fun isWritable(place: PlaceID) = placeOf(place)?.isReadOnly == false

    /** 这一栏是哪个来源里的。几处合在一起的是空的。 */
    fun placeOf(section: Section) = when (section) {
        is Section.OfPlace -> placeOf(section.id)
        is Section.OfBook -> book(section.id)?.let { placeOf(it.place) }
        is Section.InFolder -> placeOf(section.own.place)
        else -> null
    }

    /** 正看着的是哪个文件夹，新的就放在这里。 */
    val room: Where? get() = when (val now = section) {
        is Section.OfBook -> book(now.id)?.let { Where(it.place, it.folder) }
        is Section.OfPlace -> Where(now.id, "")
        is Section.InFolder -> now.own
        else -> if (isDesk) side.tree.room else null
    }

    /** 在正看着的地方新建一篇。那里不让写，就放进第一个能写的来源。 */
    fun newDoc() = files.room()?.let { create(it.place, it.path, "未命名", "") } ?: Unit.also { trouble = NOWHERE }

    /** 今天的日记，有就打开，没有就新建。 */
    fun today() = openDaily(LocalDate.now())

    internal fun createWithCursor(place: PlaceID, folder: String, name: String, text: String, cursorOffset: Int? = null) {
        scope.launch {
            val card = attempt { library.create(place, folder, name, text) }
            attempt { refresh() }
            if (cursorOffset == null) fresh = card?.id
            card?.let { show(it.id, cursorOffset?.let { c -> Spot.Words(Span.at(c.coerceIn(0, text.length))) }) }
        }
    }

    private fun create(place: PlaceID, folder: String, name: String, text: String) =
        createWithCursor(place, folder, name, text, null)

    /** 写完离开了。没收拾成也不要紧，还是原来的样子。 */
    suspend fun tidy(id: DocID) = try {
        library.tidy(id)
    } catch (stop: CancellationException) {
        throw stop
    } catch (_: Exception) {
    }

    /** `isPassing` 是只看一眼，再点另一篇就换掉它。 */
    fun show(id: DocID, at: Spot? = null, isPassing: Boolean = false) {
        if (doc != id || at != null) trail.leave(here)
        if (isDesk) find(id)?.let { tabs.open(it, doc, isPassing) }
        spot = at
        doc = id
        touched()
    }

    /** 最近打开过的那一个。 */
    suspend fun reopen(one: Recent, isPassing: Boolean = false) {
        if (find(one.id) == null) note(library.card(one.id) ?: throw Trouble(Trouble.Code.NotFound, "“${one.name}”不在了"))
        show(one.id, isPassing = isPassing)
    }

    /** 键盘停在文件树里。 */
    var isInTree = false

    /** 键盘停在树里哪一行，就改哪一行。 */
    fun renamePicked() { (side.tree.leadRow as? TreeState.Row.File)?.own?.takeIf { isWritable(it.place) }?.let(::startRenaming) }

    /** 在正看着的地方添一个文件夹。 */
    fun newFolder() = files.room()?.let { startNaming(it, isFolder = true) } ?: Unit.also { trouble = NOWHERE }

    /** 去某一页，正开着的那一篇让开。标签都还在。 */
    fun go(to: Section) {
        if (doc != null) trail.leave(here)
        root = Section.Shelf
        section = to
        doc = null
        if (side.isNarrow) side.put(false)
    }

    /** 就地改名。从最近打开的那里来的，先走到它在的文件夹。 */
    fun startRenaming(own: Where) {
        if (isDesk) showInTree(own) else own.above?.let(::walk)
        files.naming = Files.Naming.Old(own)
    }

    fun startNaming(folder: Where, isFolder: Boolean) {
        if (!isDesk) walk(folder) else { side.show(Session.Side.View.FILES); side.tree.expose(folder) }
        files.naming = Files.Naming.Fresh(folder, isFolder)
        if (isDesk) { side.tree.build(); side.tree.aim("新") }
    }

    private fun walk(folder: Where) {
        doc = null
        section = if (folder == files.outside()) Section.Files else Section.InFolder(folder)
    }

    fun showHistory(own: Where) = act {
        historyOf = library.id(own.path, own.place)
        files.visit(own)
    }

    /** 搜到、引用到的那几个字。 */
    fun show(found: Found) = show(found.card.id, found.jumpRange?.let { Spot.Words(it, isLit = true) })

    /** 接着写没存进去的那一篇。原来的打不开了，资料库会照样另写一篇，字都在。 */
    fun resume(one: Rescue) {
        // 连点两下，不能写出两篇。
        if (!resuming.add(one.id)) return
        scope.launch {
            finished()
            // 连底稿都没留下的还在手上，那里的字才是最新的。
            if (keeping.find(one.id) != null) show(one.id) else attempt { show(library.resume(one).card.also(::note).id) }
            attempt { refresh() }
            resuming -= one.id
        }
    }
    private val resuming = HashSet<DocID>()

    fun trash(card: DocCard) = files.trash(listOf(Where(card.place, card.path)), isSure = true)

    /** 只改名，还留在原来的文件夹里。 */
    fun rename(card: DocCard, name: String) = files.rename(Where(card.place, card.path), name)

    /** 从侧栏直接去的，不算从哪里走进去。 */
    private var noting: Job? = null

    /** 开着的变了，停一下就记下来。 */
    fun touched() {
        if (!isRestored || noting != null) return
        noting = scope.launch {
            delay(500)
            noting = null
            library.remember(session())
        }
    }

    /** 在同一篇里跳走之前，记下从哪里来的。 */
    fun leaving() = trail.leave(here)

    /** 开始、结束专注。 */
    fun focus() {
        sight.isFocusing = !sight.isFocusing
        editor?.focused(sight.isFocusing)
    }

    /** 哪一篇要导出成网页，先挑放在哪里。 */
    var exporting by mutableStateOf<DocID?>(null)

    /** 哪一篇要直接导出成 PDF / Word (.docx) / 电子书 (.epub) 文件。 */
    var exportingPdf by mutableStateOf<DocID?>(null)
    var exportingDocx by mutableStateOf<DocID?>(null)
    var exportingEpub by mutableStateOf<DocID?>(null)
    var exportingBookEpub by mutableStateOf<Book?>(null)

    /** 第四节点的全局浮层开关：随手记、月历、从模板新建、资料库月度统计、附件盘点、跨来源搬移。 */
    var showQuickNote by mutableStateOf(false)
    var showCalendar by mutableStateOf(false)
    var showTemplatePicker by mutableStateOf(false)
    var showLibraryStats by mutableStateOf(false)
    var attachmentsPlace by mutableStateOf<PlaceID?>(null)
    var movingAcross by mutableStateOf<List<DocID>>(emptyList())

    /** 第五节点的全局浮层与订阅状态：导入、剪藏、订阅、发布预览、网站导出、关系图。 */
    val feedStore: FeedStore by lazy {
        val dir = library.homeDirectory?.resolve("feeds") ?: File(System.getProperty("java.io.tmpdir"), "markio-feeds")
        FeedStore(dir)
    }
    var hasFeedSubscriptions by mutableStateOf(runCatching { feedStore.hasSubscriptions }.getOrDefault(false))
    var feedTurn by mutableIntStateOf(0)
    fun syncFeedState() {
        hasFeedSubscriptions = feedStore.hasSubscriptions
        feedTurn++
    }
    var showImportSheet by mutableStateOf(false)
    var lastImportUndo by mutableStateOf<ImportUndoTicket?>(null)
    var webClipInitialUrl by mutableStateOf<String?>(null)
    var showFeedsSheet by mutableStateOf(false)
    var publishingDoc by mutableStateOf<DocID?>(null)
    var siteExportScope by mutableStateOf<SiteExportScope?>(null)
    var graphScope by mutableStateOf<GraphScope?>(null)
    var serverNotePublishDoc by mutableStateOf<DocID?>(null)
    var serverBookPublishTarget by mutableStateOf<ServerBookPublishTarget?>(null)
    var serverQuestionsPlace by mutableStateOf<PlaceID?>(null)

    /** 菜单、快捷键要正开着的那一篇做的事。 */
    enum class Ask { Line, History, Rename, Retitle, Stats, QueryBuilder, RichBlocks }
    var ask by mutableStateOf<Ask?>(null)

    fun jump(section: Section) {
        root = Section.Shelf
        this.section = section
    }

    /** 从这一层退出去是哪一层。只有一处来源的，它自己就是最外面。 */
    private fun outside(own: Where) = own.above?.takeIf { it.path.isNotEmpty() || places.size > 1 }?.let(Section::InFolder)

    /** 往回退一步。已经在最外面就返回假，交给系统。 */
    fun back(): Boolean {
        if (doc != visitor) visitor = null
        if (quick != null) { quick = null; return true }
        if (aide.isOpen && !isDesk) { aide.put(false); return true }
        if (isDesk && side.isNarrow && side.isOut) { side.put(false); return true }
        // 写好了还没点的，别跟着这一篇一起没了：先收卡片，再按一下才退出去。
        editor?.doing?.let { it.back(); return true }
        if (aide.comeBack()) return true
        when {
            doc != null -> editor?.takeIf { it.isUnsaved && !isDesk }?.let { one -> closing = Closing(listOf(one)) { doc = null } } ?: run { doc = null }
            section != Section.Shelf -> {
                section = (section as? Section.InFolder)?.let { outside(it.own) } ?: if (section == root) Section.Shelf else root
                doc = null
            }
            else -> return false
        }
        return true
    }
}

/** 这一天的日记在哪里，新写的时候开头是什么。 */
internal fun daily(day: LocalDate) = "日记/$day.md" to "# ${day.format(DateTimeFormatter.ofPattern("M月d日 EEEE", Locale.SIMPLIFIED_CHINESE))}\n\n"

internal const val NOWHERE = "没有能写的来源，先添加一个文件夹"

/** 记在这台设备上的几个小选择。 */
interface Memory {
    var skin: String
    var shade: Shade
    var bookColors: Map<String, Int>

    /** 文件怎么排，图片和别的文件列不列出来。 */
    var order: FileTree.Order
    var showsExtras: Boolean
    var followsDoc: Boolean

    /** 新开的用哪种看法，是 [ViewMode] 的名字。 */
    var view: String

    /** 字放大多少，源码折不折行、画不画空格。 */
    var zoom: Float
    var isWrapped: Boolean
    var showsBlanks: Boolean

    /** 停笔就自己存，还是等人按。 */
    var savesItself: Boolean

    /** 专注：别的几段画淡，写着的那一行停在差不多高的地方。 */
    var isFocusing: Boolean

    /** 宽屏下是否常驻显示大纲。 */
    var showsOutline: Boolean

    var smartQuotes: Boolean
        get() = false
        set(_) {}

    var allowedImageDomains: Set<String>
        get() = emptySet()
        set(_) {}

    var dailyFolder: String
        get() = "日记"
        set(_) {}

    var dailyFormat: String
        get() = "yyyy-MM-dd"
        set(_) {}

    var dailyTemplate: String
        get() = ""
        set(_) {}

    var quickNoteDraft: String
        get() = ""
        set(_) {}

    var savedSearches: List<String>
        get() = emptyList()
        set(_) {}

    var bookSortModes: Map<String, String>
        get() = emptyMap()
        set(_) {}
}

enum class Shade(val title: String) { Auto("跟随系统"), Light("白天"), Dark("夜里") }
