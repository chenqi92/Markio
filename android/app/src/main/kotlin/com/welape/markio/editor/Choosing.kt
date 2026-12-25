package com.welape.markio.editor

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.design.Glyph
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.text.Heading
import com.welape.markio.text.Links
import com.welape.markio.text.Span
import com.welape.markio.text.TaskDates
import com.welape.markio.text.Templates
import com.welape.markio.text.TextEdit
import com.welape.markio.text.analyze
import java.time.LocalDateTime
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 列出来给人挑的一样。`note` 是在哪个文件夹，同名的几篇才分得清。 */
class Offer(val name: String, val glyph: Glyph, val note: String, internal val act: () -> Unit)

/** 边写边挑：`[[` 连到哪一篇、哪一节，行首的 `/` 变成什么。只看，不碰输入法手里的字。 */
@Stable
class Choosing internal constructor(private val editor: Editor, private val scope: CoroutineScope) {
    private enum class Kind { Link, Command, Tag, TaskDate }

    /** 正打着的记号从哪里开始，后面跟着写了什么。 */
    private data class Asking(val kind: Kind, val at: Int, val words: String)

    enum class Step { Up, Down, Accept, Cancel }

    var offers by mutableStateOf(emptyList<Offer>()); private set

    /** 停在第几样。 */
    var chosen by mutableIntStateOf(0); private set

    /** 挑了图片、手写这种要界面来做的。 */
    var reach: (FormatItem.Extra) -> Unit = {}

    private var asking: Asking? = null

    /** 正打着的记号后面跟着写了什么。没在问就是空的。 */
    internal val words get() = asking?.words

    /** 正问着的那个记号在哪里；按过退出键的记号在哪里。 */
    private var askAt = -1
    private var quietAt = -1

    /** 刚打的字才问；光标路过写好的链接、在代码里写 `[[`，都不问。`typed` 是刚打的字到哪里为止。 */
    internal fun note(words: CharSequence, select: Span, typed: Int, isPlain: Boolean) {
        val lineStart = if (select.isEmpty && isPlain) words.line(select.start).start else 0
        val found = if (select.isEmpty && isPlain) {
            linking(words, select.start)
                ?: commanding(words, lineStart, select.start)
                ?: dating(words, lineStart, select.start)
                ?: tagging(words, lineStart, select.start)
        } else null
        askAt = if (found != null && (select.start == typed || found.at == askAt)) found.at else -1
        if (askAt != quietAt) quietAt = -1
        val now = if (askAt < 0 || quietAt >= 0) null else found
        // 不问了，下回再问的时候名单、小节也许都变了。
        if (now == null) { goal = null; read = null }
        if (now == asking) return
        asking = now
        put(now?.let(::list).orEmpty())
    }

    private fun put(new: List<Offer>) {
        chosen = 0
        offers = new
    }

    /** 光标前面还没收尾的 `[[`。 */
    private fun linking(words: CharSequence, end: Int): Asking? {
        val open = if (end < 2) -1 else words.lastIndexOf("[[", end - 2)
        if (open < 0 || end - open > MOST_LETTERS || (open + 2 until end).any { words[it] == '\n' || words[it] == ']' || words[it] == '|' }) return null
        return Asking(Kind.Link, open, words.substring(open + 2, end))
    }

    /** 一行的开头打的 `/`，中文输入法里也可能是 `、`。 */
    private fun commanding(words: CharSequence, start: Int, end: Int): Asking? {
        var at = start
        while (at < end && words[at] in " \t>-*+0123456789.[]") at++
        if (at >= end || words[at] != '/' && words[at] != '、' || end - at > 12) return null
        val rest = words.substring(at + 1, end)
        return if (rest.any { it.isWhitespace() || it == '/' }) null else Asking(Kind.Command, at, rest)
    }

    /** 正文里打 `#` 补全已有标签（跳过行首的 `# ` 标题记号与双链内的 `#`）。 */
    private fun tagging(words: CharSequence, lineStart: Int, end: Int): Asking? {
        if (end <= lineStart) return null
        var hash = end - 1
        while (hash >= lineStart && !words[hash].isWhitespace() && words[hash] != '#') hash--
        if (hash < lineStart || words[hash] != '#') return null
        if (hash > lineStart && !words[hash - 1].isWhitespace()) return null
        val rest = words.substring(hash + 1, end)
        if (rest.length > 36 || rest.any { it in "[]()<>|`\"'" }) return null
        return Asking(Kind.Tag, hash, rest)
    }

    /** 待办行里打 `@` 补全自然日期（`@今天`、`@明天`、`@周六` -> `@YYYY-MM-DD`）。 */
    private fun dating(words: CharSequence, lineStart: Int, end: Int): Asking? {
        if (end <= lineStart) return null
        val linePrefix = words.substring(lineStart, end)
        if (!TASK_PREFIX.containsMatchIn(linePrefix)) return null
        val at = linePrefix.lastIndexOf('@')
        if (at < 0) return null
        val absAt = lineStart + at
        if (absAt > lineStart && !words[absAt - 1].isWhitespace()) return null
        val word = words.substring(absAt + 1, end)
        if (word.length > 16 || word.any { it.isWhitespace() }) return null
        return Asking(Kind.TaskDate, absAt, word)
    }

    // region 列哪些

    private fun list(asking: Asking): List<Offer> = when (asking.kind) {
        Kind.Command -> {
            // 单独打开的文件旁边放不了东西。说得正好的排在前面。
            val fits = FormatItem.commands.filter { it.isLike(asking.words) && (it.extra == null || !editor.card.isLoose) }.sortedBy { !it.isExactly(asking.words) }
            fits.map { item -> Offer(item.name, item.glyph, "") { put(item, Span(asking.at, caret)) } } + tasks(asking)
        }
        Kind.Link -> {
            val hash = asking.words.indexOf('#')
            if (hash < 0) docs(asking) else headings(asking, asking.words.take(hash), asking.words.drop(hash + 1))
        }
        Kind.Tag -> {
            val q = asking.words
            editor.model.tags
                .filter { q.isEmpty() || it.name.contains(q, ignoreCase = true) }
                .take(MOST)
                .map { tag ->
                    Offer("#${tag.name}", Glyph.Tag, "${tag.count} 篇") {
                        editor.put(TextEdit(Span(asking.at, caret), "#${tag.name} "))
                    }
                }
        }
        Kind.TaskDate -> {
            val dt = LocalDateTime.now()
            val now = Templates.Moment(dt.year, dt.monthValue, dt.dayOfMonth, dt.hour, dt.minute, dt.second)
            val candidates = LinkedHashMap<String, String>()
            val typed = asking.words.trim()
            if (typed.isNotEmpty()) {
                TaskDates.complete(typed, now)?.let { iso -> candidates[typed] = iso }
            }
            for (preset in listOf("今天", "明天", "后天", "下周一", "周六", "周日")) {
                if (typed.isEmpty() || preset.startsWith(typed)) {
                    TaskDates.complete(preset, now)?.let { iso ->
                        if (iso !in candidates.values) candidates[preset] = iso
                    }
                }
            }
            candidates.entries.take(MOST).map { (label, iso) ->
                Offer("@$iso", Glyph.Today, label) {
                    editor.put(TextEdit(Span(asking.at, caret), "@$iso"))
                }
            }
        }
    }

    /** 选好了模型的，还能替人改这一段、接着写。 */
    private fun tasks(asking: Asking): List<Offer> {
        val aide = editor.model.aide
        val words = asking.words
        if (!aide.isReady) return emptyList()
        return aide.tasks(editor).filter { words.isEmpty() || it.name.contains(words) || it.keys.split(' ').any { key -> key.startsWith(words, ignoreCase = true) } }
            .map { task -> Offer(task.name, Glyph.Chat, "") { editor.instead(null, Span(asking.at, caret)); aide.start(task, editor) } }
    }

    private val near get() = editor.model.docs.filter { it.place == editor.card.place }

    private fun docs(asking: Asking): List<Offer> {
        val words = asking.words
        return near.asSequence().filter { it.id != editor.doc && it.original == null && (it.name.contains(words, ignoreCase = true) || it.stem.contains(words, ignoreCase = true)) }.take(MOST)
            .map { card -> Offer(card.name, Glyph.Doc, card.folder) { link(asking, target(card)) } }.toList()
    }

    /** 名字够说清楚是哪一篇的就写名字，同名的写上在哪里。 */
    private fun target(card: DocCard): String {
        val files = Links.Catalog(near.map { it.path })
        val path = card.path.removeSuffix(".md")
        return listOf(card.stem, path, "/$path").firstOrNull { Links.resolve(it, editor.card.path, files).singleOrNull() == card.path } ?: path
    }

    /** `#` 前面写的是哪一篇。一个字一个字往下打的时候，不用回回把名单理一遍。 */
    private var goal: Pair<String, DocID?>? = null

    private fun goal(name: String): DocID? {
        goal?.takeIf { it.first == name }?.let { return it.second }
        val path = Links.resolve(name, editor.card.path, Links.Catalog(near.map { it.path })).firstOrNull()
        return near.firstOrNull { it.path == path }?.id.also { goal = name to it }
    }

    /** 别的文档有哪几节，读过的先记着，换一篇再重读。 */
    private var read: Pair<DocID, List<Heading>>? = null
    private var reading: Job? = null

    /** `#` 前面是空的就是这一篇自己。 */
    private fun headings(asking: Asking, name: String, words: String): List<Offer> {
        val all = if (name.isBlank()) editor.headings else {
            val id = goal(name) ?: return emptyList()
            read?.takeIf { it.first == id }?.second ?: return emptyList<Offer>().also { read(id) }
        }
        return all.filter { it.text.contains(words, ignoreCase = true) }.distinctBy { it.anchor }.take(MOST).map { heading ->
            // 标题里有链接自己要用的字，就写它的锚点。重名的几节也只有锚点分得清。
            val isPlain = heading.text.none { it in "[]|#^" } && all.first { it.text == heading.text } === heading
            Offer(heading.text, Glyph.Heading, "") { link(asking, "$name#${if (isPlain) heading.text.trim() else heading.anchor}") }
        }
    }

    private fun read(id: DocID) {
        reading?.cancel()
        reading = scope.launch {
            val text = editor.model.attempt { editor.model.library.open(id, isQuiet = true).text } ?: return@launch
            read = id to withContext(Dispatchers.Default) { analyze(text).headings }
            // 读的时候又打了几个字，照现在写的列。
            asking?.takeIf { it.kind == Kind.Link }?.let { put(list(it)) }
        }
    }

    // endregion

    // region 挑

    private val caret get() = editor.selection.start

    /** 列着东西的时候，上下键、回车、退出键归它用。返回假是没列着。 */
    fun choose(step: Step): Boolean {
        if (offers.isEmpty()) return false
        when (step) {
            Step.Up -> chosen = (chosen + offers.size - 1) % offers.size
            Step.Down -> chosen = (chosen + 1) % offers.size
            Step.Accept -> choose(offers[chosen])
            Step.Cancel -> { quietAt = askAt; asking = null; put(emptyList()) }
        }
        return true
    }

    fun choose(one: Offer) {
        if (editor.isLocked || asking == null) return
        // 手指点的时候，西文键盘常常还捏着这个词，先让它定下来。
        editor.finish()
        one.act()
        askAt = -1
        asking = null
        put(emptyList())
    }

    /** 工具条上点的。行首正打着 `/…`，就当是从里面挑了这一样。 */
    fun take(item: FormatItem) {
        if (item.extra == FormatItem.Extra.Underline) {
            editor.toggleUnderline()
            return
        }
        val now = asking
        if (now?.kind == Kind.Command && offers.isNotEmpty()) choose(Offer(item.name, item.glyph, "") { put(item, Span(now.at, caret)) }) else item.extra?.let(reach) ?: editor.press(item.does)
    }

    /** 打的 `/…` 去掉，换成挑中的，撤销一次就回到刚打完的样子。 */
    private fun put(item: FormatItem, typed: Span) {
        if (item.extra == FormatItem.Extra.Underline) {
            editor.instead(null, typed)
            editor.toggleUnderline()
            return
        }
        editor.instead(item.does.takeIf { item.extra == null }, typed)
        item.extra?.let(reach)
    }

    /** 把正打着的 `[[…` 换成写好的链接。 */
    private fun link(asking: Asking, target: String) {
        val end = caret
        val rest = if (editor.draft.units.string(end, minOf(end + 2, editor.draft.units.count)) == "]]") 2 else 0
        editor.put(TextEdit(Span(asking.at + 2, end + rest), "$target]]"))
    }

    // endregion

    private companion object {
        const val MOST = 12
        const val MOST_LETTERS = 90
        val TASK_PREFIX = Regex("""^\s*(?:>\s*)*[-*+]\s+\[ ]""")
    }
}
