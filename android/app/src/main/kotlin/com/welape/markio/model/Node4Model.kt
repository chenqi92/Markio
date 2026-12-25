package com.welape.markio.model

import android.content.ClipboardManager
import android.content.Context
import com.welape.markio.editor.Editor
import com.welape.markio.library.BookSortMode
import com.welape.markio.library.ChapterOrder
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.library.SaveResult
import com.welape.markio.text.Edits
import com.welape.markio.text.FrontMatter
import com.welape.markio.text.Templates
import com.welape.markio.text.TextChange
import com.welape.markio.text.analyze
import java.net.URI
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.util.Locale

// MARK: - 日记路径、日期格式与模板展开

fun AppModel.dailyFileStem(day: LocalDate): String {
    val pattern = sight.dailyFormat.trim().ifEmpty { "yyyy-MM-dd" }
    return runCatching { day.format(DateTimeFormatter.ofPattern(pattern, Locale.SIMPLIFIED_CHINESE)) }
        .getOrElse { day.toString() }
        .replace('/', '-')
        .trim()
        .ifEmpty { day.toString() }
}

fun AppModel.dailyPathFor(day: LocalDate): String {
    val folder = sight.dailyFolder.trim().trim('/')
    val stem = dailyFileStem(day)
    return if (folder.isEmpty()) "$stem.md" else "$folder/$stem.md"
}

/** 打开或按配置的目录、文件名格式和模板新建指定日期的日记。 */
fun AppModel.openDaily(day: LocalDate) {
    val place = writable.firstOrNull()?.id ?: return Unit.also { trouble = NOWHERE }
    val path = dailyPathFor(day)
    val old = docs.firstOrNull { it.place == place && it.path == path }
    if (old != null) {
        show(old.id)
        return
    }
    val folder = path.substringBeforeLast('/', "")
    val stem = path.substringAfterLast('/').removeSuffix(".md")
    val customTpl = sight.dailyTemplate.trim()
    val now = LocalDateTime.of(day, LocalDateTime.now().toLocalTime())
    val moment = Templates.Moment(now.year, now.monthValue, now.dayOfMonth, now.hour, now.minute, now.second)
    if (customTpl.isNotEmpty()) {
        val expanded = Templates.expand(customTpl, stem, folder, moment)
        createWithCursor(place, folder, stem, expanded.text, expanded.cursor)
    } else {
        val head = "# ${day.format(DateTimeFormatter.ofPattern("M月d日 EEEE", Locale.SIMPLIFIED_CHINESE))}\n\n"
        createWithCursor(place, folder, stem, head, null)
    }
}

/** 从模板文本新建笔记（支持 `{{title}}`、`{{date}}`、`{{time}}`、`{{weekday}}`、`{{folder}}`、`{{cursor}}`）。 */
fun AppModel.newDocWithTemplate(templateText: String?, nameHint: String = "未命名") {
    val target = files.room() ?: return Unit.also { trouble = NOWHERE }
    val cleanName = nameHint.replace('/', ' ').trim().ifEmpty { "未命名" }
    if (templateText.isNullOrEmpty()) {
        createWithCursor(target.place, target.path, cleanName, "", null)
        return
    }
    val now = LocalDateTime.now()
    val moment = Templates.Moment(now.year, now.monthValue, now.dayOfMonth, now.hour, now.minute, now.second)
    val expanded = Templates.expand(templateText, cleanName, target.path, moment)
    createWithCursor(target.place, target.path, cleanName, expanded.text, expanded.cursor)
}

// MARK: - 随手记便笺与从剪贴板新建

var AppModel.quickNoteDraft: String
    get() = memory.quickNoteDraft
    set(value) { memory.quickNoteDraft = value }

fun AppModel.saveQuickNoteAsDoc() {
    val text = quickNoteDraft.trim()
    if (text.isEmpty()) return
    val target = files.room() ?: return Unit.also { trouble = NOWHERE }
    val title = deriveClipTitle(text)
    quickNoteDraft = ""
    createWithCursor(target.place, target.path, title, "$text\n", null)
}

fun AppModel.newDocFromClipboard(context: Context) {
    val board = context.getSystemService(ClipboardManager::class.java)
    val raw = board?.primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(context)?.toString()?.trim().orEmpty()
    if (raw.isEmpty()) {
        trouble = "剪贴板里还没有文字"
        return
    }
    newDocFromClipText(raw)
}

fun AppModel.newDocFromClipText(raw: String) {
    val target = files.room() ?: return Unit.also { trouble = NOWHERE }
    val trimmed = raw.trim()
    if (!trimmed.contains('\n') && (trimmed.startsWith("https://") || trimmed.startsWith("http://"))) {
        val host = runCatching { URI(trimmed).host?.removePrefix("www.") }.getOrNull().orEmpty().ifEmpty { "链接" }
        val body = "# $host\n\n[$trimmed]($trimmed)\n\n"
        createWithCursor(target.place, target.path, host, body, body.length)
        return
    }
    val title = deriveClipTitle(trimmed)
    createWithCursor(target.place, target.path, title, "$trimmed\n", null)
}

private fun deriveClipTitle(text: String): String {
    val firstLine = text.lineSequence().map { it.trim() }.firstOrNull { it.isNotEmpty() }.orEmpty()
    val stripped = firstLine.trimStart('#', '-', '*', '>', ' ').trim()
    val cut = stripped.split('。', '！', '？', '.', '!', '?').firstOrNull()?.trim().orEmpty().ifEmpty { stripped }
    return cut.replace(Regex("[/\\\\:*?\"<>|]"), " ").trim().take(28).ifEmpty { "随手记" }
}

// MARK: - 存下来的搜索词

var AppModel.savedSearches: List<String>
    get() = memory.savedSearches
    set(value) { memory.savedSearches = value }

fun AppModel.toggleSavedSearch(query: String) {
    val q = query.trim()
    if (q.isEmpty()) return
    val cur = savedSearches
    savedSearches = if (q in cur) cur - q else listOf(q) + cur
}

// MARK: - 文集排序模式、章节重排、置顶、颜色与批量加标签

fun AppModel.bookSortMode(bookId: String): BookSortMode =
    when (memory.bookSortModes[bookId]) {
        "Custom" -> BookSortMode.Custom
        "Name" -> BookSortMode.Name
        else -> BookSortMode.Recent
    }

fun AppModel.setBookSortMode(bookId: String, mode: BookSortMode) {
    memory.bookSortModes = memory.bookSortModes + (bookId to mode.name)
}

/** 修改单篇的前置属性（若正打开着就改编辑器并落盘，否则直接读写磁盘）。 */
private suspend fun AppModel.mutateDocFront(docId: DocID, transform: (String) -> List<com.welape.markio.text.TextEdit>) {
    val openEditor = keeping.find(docId) as? Editor
    if (openEditor != null && !openEditor.isLocked) {
        val edits = runCatching { transform(openEditor.draft.text) }.getOrNull().orEmpty()
        if (edits.isNotEmpty()) {
            openEditor.change(TextChange(edits, null))
            openEditor.save()
        }
        return
    }
    var opened = library.open(docId, isQuiet = true)
    while (true) {
        val edits = runCatching { transform(opened.text) }.getOrNull().orEmpty()
        if (edits.isEmpty()) return
        val updated = Edits.apply(edits, opened.text)
        when (val res = library.save(docId, updated, opened.version)) {
            is SaveResult.Written -> {
                tell(docId)
                return
            }
            is SaveResult.ChangedOnDisk -> opened = opened.copy(text = res.text, version = res.version)
        }
    }
}

fun AppModel.toggleDocPin(card: DocCard) = run {
    val next = !card.isPinned
    mutateDocFront(card.id) { text ->
        if (next) Edits.setField("pinned", FrontMatter.Value.Bool(true), text)
        else Edits.removeField("pinned", text)
    }
}

fun AppModel.setDocColor(card: DocCard, color: String?) = run {
    mutateDocFront(card.id) { text ->
        if (color.isNullOrBlank()) Edits.removeField("color", text)
        else Edits.setField("color", FrontMatter.Value.Text(color), text)
    }
}

fun AppModel.reorderBookChapter(current: List<DocCard>, movedId: DocID, toIndex: Int) = run {
    val updates = ChapterOrder.minimalOrderUpdates(current, movedId, toIndex)
    for ((id, newOrder) in updates) {
        mutateDocFront(id) { text ->
            Edits.setField("order", FrontMatter.Value.Number(newOrder.toDouble()), text)
        }
    }
}

fun AppModel.batchAddTag(targets: List<Where>, rawTag: String) = run {
    val clean = rawTag.trim().trim('#')
    if (clean.isEmpty()) return@run
    for (own in targets) {
        if (!isWritable(own.place) || files.kind(own) != com.welape.markio.library.FileNode.Kind.DOC) continue
        val id = library.id(own.path, own.place)
        mutateDocFront(id) { text ->
            val existing = analyze(text).front?.fields
                ?.firstOrNull { it.key.lowercase() in setOf("tags", "tag") }
                ?.value
            val merged = when (existing) {
                is FrontMatter.Value.Items -> (existing.values + clean).distinct()
                is FrontMatter.Value.Text -> (existing.value.split(',', '，', ' ').map { it.trim() }.filter { it.isNotEmpty() } + clean).distinct()
                else -> listOf(clean)
            }
            Edits.setField("tags", FrontMatter.Value.Items(merged), text)
        }
    }
    said = "已加标签 #$clean"
}
