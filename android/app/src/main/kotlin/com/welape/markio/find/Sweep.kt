package com.welape.markio.find

import androidx.compose.runtime.Stable
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.library.DocID
import com.welape.markio.library.FileHits
import com.welape.markio.library.PlaceID
import com.welape.markio.library.ReplaceReport
import com.welape.markio.library.Scope
import com.welape.markio.model.AppModel
import com.welape.markio.model.Where
import com.welape.markio.model.isInside
import com.welape.markio.model.key
import com.welape.markio.text.Finder
import com.welape.markio.text.Glob
import com.welape.markio.text.Query
import com.welape.markio.text.Span
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.channels.ReceiveChannel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.buffer
import kotlinx.coroutines.flow.produceIn
import kotlinx.coroutines.launch

/** 在一堆文件里照字面找和换。侧栏换去看别的，找到的还在。 */
@Stable
class Sweep(private val model: AppModel) {
    /** 在哪里找。 */
    sealed interface Reach {
        data object All : Reach
        data class OfPlace(val id: PlaceID) : Reach
        data class OfFolder(val own: Where) : Reach
        data object Tabs : Reach
    }

    /** 找到的一处。照字面找到的才有 [hit]，才能换。 */
    class Line(val id: String, val range: Span?, val text: String, val marks: List<Span>, val hit: FileHits.Found?)
    class File(val own: Where, val doc: DocID?, val lines: List<Line>, /** 照字面找到的原样，换的时候交回去。 */ val found: FileHits?) { val id = own.key }

    sealed interface Row {
        val id: String
        class OfFile(val file: File, val isOpen: Boolean) : Row { override val id = file.id }
        class OfLine(val line: Line, val file: File) : Row { override val id = line.id }
        class SkippedHead(val count: Int, val isOpen: Boolean) : Row { override val id = "没能找的" }
        class Skipped(val own: Where, val why: String) : Row { override val id = "没能找的 ${own.key}" }
    }

    /** 问的是什么。变了就重新找。 */
    data class Ask(val query: Query, val glob: String, val reach: Reach, val isLiteral: Boolean)

    private var asked by mutableStateOf(Query(""))
    var query: Query get() = asked; set(new) { asked = new; look() }
    var filler by mutableStateOf("")
    private var replaces by mutableStateOf(false)
    var isReplacing: Boolean get() = replaces; set(new) { replaces = new; look() }
    private var globbed by mutableStateOf("")
    var glob: String get() = globbed; set(new) { globbed = new; look() }
    private var filters by mutableStateOf(false)
    var isFiltering: Boolean get() = filters; set(new) { filters = new; look() }
    private var reached by mutableStateOf<Reach>(Reach.All)
    var reach: Reach get() = reached; set(new) { reached = new; look() }

    /** 点到了哪一处。 */
    var lead by mutableStateOf<String?>(null)
    var files by mutableStateOf(emptyList<File>()); private set
    private var skipped by mutableStateOf(emptyList<Row.Skipped>())
    var isRunning by mutableStateOf(false); private set

    /** 太多了，停在一半。 */
    var isPaused by mutableStateOf(false); private set
    var failure by mutableStateOf<String?>(null); private set

    /** 找过一遍了，没有就是真的没有。 */
    var isDone by mutableStateOf(false); private set
    var report by mutableStateOf<ReplaceReport?>(null); private set
    var isWriting by mutableStateOf(false); private set
    private var folded by mutableStateOf(emptySet<String>())
    private var showsSkipped by mutableStateOf(false)

    private val own = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var most = STEP
    private var flow: ReceiveChannel<FileHits>? = null

    /** 现在列着的是照哪一句找的。换的时候照它，不照正在改的那一句。 */
    private var answered: Query? = null
    private var last: Ask? = null
    private var work: Job? = null

    val count get() = files.sumOf { it.lines.size }
    val canReplace get() = isReplacing && !isWriting && !isRunning && answered == query && files.any { file -> file.lines.any { it.hit != null } }
    val ask get() = Ask(query, if (isFiltering) glob else "", reach, isReplacing)

    val rows by derivedStateOf {
        val out = ArrayList<Row>()
        for (file in files) {
            val isOpen = file.id !in folded
            out += Row.OfFile(file, isOpen)
            if (isOpen) for (line in file.lines) out += Row.OfLine(line, file)
        }
        if (skipped.isNotEmpty()) {
            out += Row.SkippedHead(skipped.size, showsSkipped)
            if (showsSkipped) out += skipped
        }
        out
    }

    // region 找

    /** 停一下再找，上一次的立刻作废。问的没变就不重来，除非 `isAgain`。 */
    fun look(isAgain: Boolean = false) {
        val ask = ask
        if (!isAgain && ask == last) return
        last = ask
        drop()
        failure = null
        most = STEP
        if (query.words.isEmpty()) return clear()
        isRunning = true
        work = own.launch {
            if (!isAgain) delay(150)
            try {
                // 找的是磁盘上的，正在打的先存好。
                model.keeping.saveAll()
                val found = model.library.grep(ask.query, scope(ask.reach), Glob(ask.glob)).buffer(0).produceIn(this)
                clear()
                isRunning = true
                answered = ask.query
                flow = found
                pull()
                if (files.isEmpty() && !ask.isLiteral && failure == null) loosely(ask)
                isRunning = false
                isDone = true
                // 停在一半的留着这根管子，等人点接着找。
                if (!isPaused) found.cancel()
            } catch (stop: CancellationException) {
                throw stop
            } catch (error: Exception) {
                clear()
                failure = if (error is Finder.Failure) error.message else error.message ?: "没找成"
            }
        }
    }

    private fun clear() {
        files = emptyList()
        skipped = emptyList()
        lead = null
        isDone = false
        isRunning = false
        isPaused = false
        answered = null
    }

    private fun drop() {
        work?.cancel()
        flow?.cancel()
        flow = null
        isRunning = false
        isPaused = false
    }

    /** 接着往下找。 */
    fun more() {
        if (!isPaused) return
        isPaused = false
        isRunning = true
        most = count + STEP
        own.launch {
            try {
                pull()
            } catch (stop: CancellationException) {
                throw stop
            } catch (error: Exception) {
                failure = error.message ?: "没找完"
            } finally {
                isRunning = false
            }
        }
    }

    fun stop() {
        drop()
        isDone = true
    }

    /** 找到一批摆一批，不是来一个就重画一次。 */
    private suspend fun pull() {
        val flow = flow ?: return
        val batch = ArrayList<FileHits>()
        var total = count
        var shown = System.nanoTime()
        fun put() {
            val (bad, good) = batch.partition { it.skipped != null }
            files = files + good.map { one -> File(Where(one.place, one.path), one.doc, one.hits.map { Line("${one.place}/${one.path}:${it.range.start}", it.range, it.text, listOf(it.mark), it) }, one) }
            skipped = skipped + bad.map { Row.Skipped(Where(it.place, it.path), it.skipped.orEmpty()) }
            batch.clear()
            shown = System.nanoTime()
        }
        while (total < most) {
            val one = flow.receiveCatching()
            one.exceptionOrNull()?.let { put(); throw it }
            batch += one.getOrNull() ?: break
            total += batch.last().hits.size
            if (System.nanoTime() - shown > 80_000_000) put()
        }
        put()
        isPaused = total >= most
    }

    /** 照字面一处都没有，就按意思分开写的词再找一回。 */
    private suspend fun loosely(ask: Ask) {
        if (ask.query.isRegex || ask.query.isCaseSensitive || ask.query.isWholeWord || ask.glob.isNotBlank() || ask.reach == Reach.Tabs) return
        val place = (ask.reach as? Reach.OfPlace)?.id ?: (ask.reach as? Reach.OfFolder)?.own?.place
        val found = model.library.search(ask.query.words, 200, place)
        files = found.groupBy { it.card.id }.values.mapNotNull { some ->
            val own = Where(some[0].card.place, some[0].card.path)
            if (ask.reach is Reach.OfFolder && !own.isInside(ask.reach.own)) return@mapNotNull null
            File(own, some[0].card.id, some.mapIndexed { at, one -> Line("${own.key}:$at", one.jumpRange, one.snippet, one.marks, null) }, null)
        }
    }

    private fun scope(reach: Reach): Scope = when (reach) {
        Reach.All -> Scope.All
        is Reach.OfPlace -> Scope.OfPlace(reach.id)
        is Reach.OfFolder -> if (reach.own.path.isEmpty()) Scope.OfPlace(reach.own.place) else Scope.OfFolder(reach.own.path, reach.own.place)
        Reach.Tabs -> Scope.OfDocs(model.tabs.list.map { it.id })
    }

    // endregion

    // region 摆

    fun fold(id: String) { folded = if (id in folded) folded - id else folded + id }
    fun foldAll(isFolded: Boolean) { folded = if (isFolded) files.mapTo(HashSet()) { it.id } else emptySet() }
    fun toggleSkipped() { showsSkipped = !showsSkipped }

    /** 这一处、这个文件不要换。 */
    fun drop(line: Line, file: File) {
        files = files.mapNotNull { one -> if (one !== file) one else File(one.own, one.doc, one.lines - line, one.found).takeIf { it.lines.isNotEmpty() } }
    }
    fun drop(file: File) { files = files - file }

    fun open(file: File, line: Line?) {
        lead = line?.id
        val spot = line?.range?.let(AppModel.Spot::Words)
        model.files.open(file.own, spot, isPassing = true)
    }

    /** 往下、往上一处。 */
    fun walk(step: Int) {
        val all = files.filter { it.id !in folded }.flatMap { file -> file.lines.map { file to it } }
        if (all.isEmpty()) return
        val at = all.indexOfFirst { it.second.id == lead }
        val (file, line) = all[if (at < 0) if (step > 0) 0 else all.size - 1 else (at + step).coerceIn(0, all.size - 1)]
        open(file, line)
    }

    // endregion

    // region 换

    fun replaceAll() {
        val query = answered ?: return
        if (!canReplace) return
        val wanted = files.mapNotNull { file -> file.found?.copy(hits = file.lines.mapNotNull { it.hit })?.takeIf { it.hits.isNotEmpty() } }
        val filler = filler
        write { model.library.replace(wanted, query, filler, goesOn = { goesOn }) }
    }

    /** 正在换的时候点了停：没改到的也会说出来。 */
    @Volatile private var goesOn = true
    fun halt() { goesOn = false }

    fun undo() {
        val old = report?.takeIf { it.canUndo } ?: return
        write { model.library.undo(old) }
    }

    /** 标签改名，全库一起改。`#项目` 改了，`#项目/甲` 也跟着。 */
    fun rename(old: String, new: String) {
        val name = new.trim().trim('#')
        if (name.isEmpty() || name == old) return
        write { model.library.renameTag(old, name).also { model.side.tag = name } }
    }

    /** 做完说改了多少，能撤销。标题改名也走这里。 */
    fun write(change: suspend () -> ReplaceReport) {
        if (isWriting) return
        isWriting = true
        goesOn = true
        own.launch {
            try {
                model.keeping.saveAll()
                val done = model.attempt { change() } ?: return@launch
                report = done
                drop()
                clear()
                last = null
                model.attempt { model.refresh() }
            } finally {
                isWriting = false
            }
        }
    }

    fun forget() { report = null }

    // endregion

    private companion object {
        /** 先列这么多处，再多要人点一下才接着找。 */
        const val STEP = 5_000
    }
}
