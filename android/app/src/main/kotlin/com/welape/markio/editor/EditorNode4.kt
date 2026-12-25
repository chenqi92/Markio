package com.welape.markio.editor

import android.content.ClipData
import android.content.ClipDescription
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.graphics.pdf.PdfDocument
import android.net.Uri
import android.provider.CalendarContract
import android.provider.DocumentsContract
import com.welape.markio.library.CopyFormat
import com.welape.markio.library.Trouble
import com.welape.markio.model.AppModel
import com.welape.markio.model.editor
import com.welape.markio.text.Block
import com.welape.markio.text.CjkSpacing
import com.welape.markio.text.Edits
import com.welape.markio.text.HtmlPaste
import com.welape.markio.text.Link
import com.welape.markio.text.PageTyping
import com.welape.markio.text.Secrets
import com.welape.markio.text.Span
import com.welape.markio.text.TableEdit
import com.welape.markio.text.TextChange
import com.welape.markio.text.TextEdit
import com.welape.markio.text.TextKey
import com.welape.markio.text.analyze
import java.io.IOException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

internal const val RAW_MD_CLIP_LABEL = "markio-raw-md"

/** 切换 `<u>…</u>` 下划线，算一步撤销。 */
fun Editor.toggleUnderline() {
    if (isLocked) return
    val text = draft.text
    val sel = selection
    val s = sel.start.coerceIn(0, text.length)
    val e = sel.end.coerceIn(s, text.length)
    val slice = text.substring(s, e)
    if (slice.startsWith("<u>") && slice.endsWith("</u>") && slice.length >= 7) {
        val inner = slice.substring(3, slice.length - 4)
        change(TextChange(listOf(TextEdit(Span(s, e), inner)), Span(s, s + inner.length)))
    } else if (s >= 3 && e + 4 <= text.length && text.substring(s - 3, s) == "<u>" && text.substring(e, e + 4) == "</u>") {
        change(TextChange(listOf(TextEdit(Span(s - 3, e + 4), slice)), Span(s - 3, s - 3 + slice.length)))
    } else {
        val wrapped = "<u>$slice</u>"
        val nextSel = if (sel.isEmpty) Span.at(s + 3) else Span(s + 3, s + 3 + slice.length)
        change(TextChange(listOf(TextEdit(Span(s, e), wrapped)), nextSel))
    }
}

/** 中英文之间补空格（跳过代码、公式、网址、属性、文件名），算一步撤销。 */
fun Editor.formatCjkSpacing() {
    if (isLocked) return
    val formatted = CjkSpacing.format(draft.text) ?: return
    if (formatted == draft.text) return
    replace(formatted)
    model.said = "已整理中英文间距"
}

/** 括号与引号成对补齐及跳过右半边；返回 `false` 表示照系统默认打字。 */
fun Editor.typePaired(ch: String): Boolean {
    if (isLocked || ch.length != 1) return false
    val c = ch[0]
    if (c !in "([{\"'`<《「『【（）)]}>》」』】") return false
    val text = draft.text
    val sel = selection
    if (sel.end > text.length) return false
    val result = PageTyping.type(ch, text, sel, model.sight.smartQuotes) ?: return false
    change(TextChange(listOf(TextEdit(Span(0, text.length), result.text)), result.selection))
    return true
}

/** 空成对符号里按退格键时两边一起删；不需要成对删时返回 `false`。 */
fun Editor.backspacePair(): Boolean {
    if (isLocked || !selection.isEmpty) return false
    val text = draft.text
    if (selection.end > text.length) return false
    val result = PageTyping.backspace(text, selection) ?: return false
    change(TextChange(listOf(TextEdit(Span(0, text.length), result.text)), result.selection))
    return true
}

/** 当前光标所在的表格及行列坐标；不在表格里返回 `null`。 */
fun Editor.locatedTable(): TableEdit.Located? {
    val at = selection.start.coerceIn(0, draft.units.count)
    return TableEdit.locate(at, draft.text)
}

/** 在指定位置新建一张 `rows × columns` 空表。 */
fun Editor.insertTable(rows: Int, cols: Int) {
    if (isLocked) return
    val (table, caret) = TableEdit.makeTable(rows, cols)
    press(TextKey.Open(table.trimEnd('\n'), caret))
}

/** 对当前表格做加删挪对齐动作，算一步撤销。 */
fun Editor.applyTable(action: TableEdit.Action): Boolean {
    if (isLocked) return false
    val located = locatedTable() ?: return false
    val result = TableEdit.apply(action, located.pos, located.tableText) ?: return false
    val caret = located.range.start + TableEdit.caretOffset(result.to, result.text)
    change(TextChange(listOf(TextEdit(located.range, result.text)), Span.at(caret)))
    return true
}

/** 删除整张表格，算一步撤销。 */
fun Editor.deleteCurrentTable(): Boolean {
    if (isLocked) return false
    val located = locatedTable() ?: return false
    change(TextChange(listOf(TextEdit(located.range, "")), Span.at(located.range.start)))
    return true
}

/** 表格里切到上一格或下一格。 */
fun Editor.stepTableCell(forward: Boolean): Boolean =
    press(if (forward) TextKey.Tab else TextKey.BackTab)

/** 应用内拷贝：附带 `markio-raw-md` 标记，粘回本应用时保留 Markdown 原文。 */
fun Editor.copyRawSelection(context: Context): Boolean {
    val sel = selection
    if (sel.isEmpty) return false
    val text = draft.text
    val s = sel.start.coerceIn(0, text.length)
    val e = sel.end.coerceIn(s, text.length)
    if (s >= e) return false
    val raw = text.substring(s, e)
    context.getSystemService(ClipboardManager::class.java)
        ?.setPrimaryClip(ClipData.newPlainText(RAW_MD_CLIP_LABEL, raw))
    return true
}

/** 按五种格式之一拷贝整篇（或当前选区），自动剥除账号块。 */
fun Editor.copyAsFormat(context: Context, format: CopyFormat) {
    val sel = selection
    val source = if (!sel.isEmpty && sel.end <= draft.text.length) {
        draft.text.substring(sel.start, sel.end)
    } else {
        draft.text
    }
    val safeSource = Secrets.strip(source)
    if (format == CopyFormat.WeChat) {
        model.scope.launch {
            val imgs = HashMap<String, ByteArray>()
            for (l in analyze(safeSource).links) {
                if (l.kind == Link.Kind.IMAGE && !l.isExternal && l.target !in imgs) {
                    val loc = runCatching { model.library.locate(l.target, doc) }.getOrNull() ?: continue
                    val raw = runCatching { model.library.read(loc, card.place) }.getOrNull() ?: continue
                    imgs[l.target] = raw
                }
            }
            val article = com.welape.markio.library.NotePublisher.prepareWeChat(safeSource, card.name) { imgs[it] }
            model.said = com.welape.markio.docs.copyWeChatHtmlSafely(context, article)
        }
        return
    }
    val rendered = CopyFormat.render(format, safeSource)
    val board = context.getSystemService(ClipboardManager::class.java) ?: return
    val clip = when (format) {
        CopyFormat.RichText, CopyFormat.WeChat -> {
            val plain = CopyFormat.render(CopyFormat.PlainText, safeSource)
            ClipData.newHtmlText("Markio", plain, rendered)
        }
        CopyFormat.Markdown -> ClipData.newPlainText(RAW_MD_CLIP_LABEL, rendered)
        CopyFormat.Html, CopyFormat.PlainText -> ClipData.newPlainText("Markio", rendered)
    }
    board.setPrimaryClip(clip)
    model.said = when (format) {
        CopyFormat.Markdown -> "已拷贝 Markdown"
        CopyFormat.RichText -> "已拷贝带样式文本"
        CopyFormat.Html -> "已拷贝 HTML"
        CopyFormat.PlainText -> "已拷贝纯文字"
        CopyFormat.WeChat -> "已拷贝公众号样式"
    }
}

/**
 * 智能粘贴：
 * 1. `plainOnly == true`（`Ctrl+Shift+V`）或剪贴板带 `markio-raw-md` 应用内原文标记：原样粘贴纯文字；
 * 2. 光标在表格内且剪贴板含多格 TSV：调用 `TableEdit.pasteGrid` 自动扩列扩行填入；
 * 3. 剪贴板带 HTML（且非应用内原文）：调用 `HtmlPaste.toMarkdown` 转成干净的 Markdown。
 * 返回 `true` 表示已处理完毕。
 */
fun Editor.pasteSmart(context: Context, plainOnly: Boolean): Boolean {
    if (isLocked) return false
    val board = context.getSystemService(ClipboardManager::class.java) ?: return false
    val clip = board.primaryClip?.takeIf { it.itemCount > 0 } ?: return false
    val desc = clip.description
    val item = clip.getItemAt(0)
    val rawLabel = desc?.label?.toString()
    val plain = item.coerceToText(context)?.toString()

    if (plainOnly || rawLabel == RAW_MD_CLIP_LABEL) {
        val words = fitted(plain ?: return false)
        put(TextEdit(selection, words))
        return true
    }

    val located = locatedTable()
    if (located != null && !plain.isNullOrEmpty() && ('\t' in plain || ('\n' in plain.trim() && '|' !in plain))) {
        val rows = plain.replace("\r\n", "\n").trimEnd('\n').split('\n').map { it.split('\t') }
        if (rows.size > 1 || (rows.firstOrNull()?.size ?: 0) > 1) {
            val pasted = TableEdit.pasteGrid(rows, located.pos, located.tableText)
            if (pasted != null) {
                val caret = located.range.start + TableEdit.caretOffset(pasted.to, pasted.text)
                change(TextChange(listOf(TextEdit(located.range, pasted.text)), Span.at(caret)))
                return true
            }
        }
    }

    val html = item.htmlText
    if (!html.isNullOrBlank()) {
        val md = HtmlPaste.toMarkdown(html).trim()
        if (md.isNotEmpty()) {
            put(TextEdit(selection, fitted(md)))
            return true
        }
    }
    return false
}

// MARK: - 段落块、代码块、链接与图片操作

enum class BlockConvertKind(val title: String) {
    Body("正文"),
    H1("一级标题"),
    H2("二级标题"),
    H3("三级标题"),
    Bullet("无序列表"),
    Number("编号列表"),
    Todo("待办"),
    Quote("引用"),
    Code("代码块"),
}

fun Editor.blockAt(place: Int = selection.start): Block? {
    val text = draft.text
    val at = place.coerceIn(0, text.length)
    return analyze(text).blocks.firstOrNull { at in it.range.start..it.range.end }
}

/** 整段上移或下移，与相邻块交换，算一步撤销。 */
fun Editor.moveBlock(place: Int, up: Boolean): Boolean {
    if (isLocked) return false
    val text = draft.text
    val blocks = analyze(text).blocks.filter { it.kind != Block.Kind.FRONT_MATTER }
    val idx = blocks.indexOfFirst { place in it.range.start..it.range.end }
    if (idx < 0) return false
    val otherIdx = if (up) idx - 1 else idx + 1
    if (otherIdx !in blocks.indices) return false
    val a = if (up) blocks[otherIdx] else blocks[idx]
    val b = if (up) blocks[idx] else blocks[otherIdx]
    val aSlice = text.substring(a.range.start, a.range.end).trimEnd('\r', '\n')
    val bSlice = text.substring(b.range.start, b.range.end).trimEnd('\r', '\n')
    val between = text.substring(a.range.end, b.range.start).ifEmpty { "\n\n" }
    val trailing = text.substring(a.range.start, b.range.end).takeLastWhile { it == '\n' || it == '\r' }
    val combined = bSlice + between + aSlice + trailing
    val newCaret = if (up) a.range.start else a.range.start + bSlice.length + between.length
    change(TextChange(listOf(TextEdit(Span(a.range.start, b.range.end), combined)), Span.at(newCaret)))
    return true
}

fun Editor.duplicateBlock(place: Int): Boolean {
    if (isLocked) return false
    val text = draft.text
    val block = blockAt(place) ?: return false
    val slice = text.substring(block.range.start, block.range.end).trimEnd('\r', '\n')
    val insertAt = block.range.end
    val sep = if (insertAt > 0 && text[insertAt - 1] == '\n') "\n" else "\n\n"
    val added = "$sep$slice\n"
    change(TextChange(listOf(TextEdit(Span.at(insertAt), added)), Span.at(insertAt + sep.length)))
    return true
}

fun Editor.deleteBlock(place: Int): Boolean {
    if (isLocked) return false
    val text = draft.text
    val block = blockAt(place) ?: return false
    var end = block.range.end
    while (end < text.length && (text[end] == '\n' || text[end] == '\r')) end++
    change(TextChange(listOf(TextEdit(Span(block.range.start, end), "")), Span.at(block.range.start)))
    return true
}

fun Editor.convertBlock(place: Int, target: BlockConvertKind): Boolean {
    if (isLocked) return false
    val text = draft.text
    val block = blockAt(place) ?: return false
    val raw = text.substring(block.range.start, block.range.end).trimEnd('\r', '\n')
    val trailing = text.substring(block.range.start, block.range.end).drop(raw.length)
    val stripped = stripBlockPrefix(raw)
    val converted = when (target) {
        BlockConvertKind.Body -> stripped
        BlockConvertKind.H1 -> "# ${stripped.replace('\n', ' ')}"
        BlockConvertKind.H2 -> "## ${stripped.replace('\n', ' ')}"
        BlockConvertKind.H3 -> "### ${stripped.replace('\n', ' ')}"
        BlockConvertKind.Bullet -> stripped.lines().joinToString("\n") { "- $it" }
        BlockConvertKind.Number -> stripped.lines().mapIndexed { i, l -> "${i + 1}. $l" }.joinToString("\n")
        BlockConvertKind.Todo -> stripped.lines().joinToString("\n") { "- [ ] $it" }
        BlockConvertKind.Quote -> stripped.lines().joinToString("\n") { "> $it" }
        BlockConvertKind.Code -> "```\n$stripped\n```"
    }
    change(TextChange(listOf(TextEdit(block.range, converted + trailing)), Span.at(block.range.start + converted.length)))
    return true
}

private fun stripBlockPrefix(raw: String): String {
    val trimmed = raw.trim()
    if (trimmed.startsWith("```") && trimmed.endsWith("```") && trimmed.lines().size >= 2) {
        return trimmed.lines().drop(1).dropLast(1).joinToString("\n")
    }
    val prefixRegex = Regex("""^(?:#{1,6}\s+|>\s*(?:\[![^\]]+\]\s*)?|[-*+]\s+\[[ xX]\]\s+|[-*+]\s+|\d+\.\s+)""")
    return raw.lines().joinToString("\n") { it.replaceFirst(prefixRegex, "") }
}

/** 拷贝指向这一节（或这一篇）的双链。 */
fun Editor.copySectionLink(context: Context, place: Int = selection.start) {
    val stem = card.stem
    val h = headings.lastOrNull { it.range.start <= place }
    val link = if (h != null) "[[$stem#${h.text.trim()}]]" else "[[$stem]]"
    context.getSystemService(ClipboardManager::class.java)?.setPrimaryClip(ClipData.newPlainText(RAW_MD_CLIP_LABEL, link))
    model.said = "已拷贝链接 $link"
}

/** 拷贝当前代码块内容（不含上下围栏）。 */
fun Editor.copyCodeBlock(context: Context, place: Int = selection.start): Boolean {
    val block = blockAt(place)?.takeIf { it.kind == Block.Kind.CODE } ?: return false
    context.getSystemService(ClipboardManager::class.java)?.setPrimaryClip(ClipData.newPlainText("code", block.text))
    model.said = "已拷贝代码"
    return true
}

/** 修改当前围栏代码块的语言标记。 */
fun Editor.setCodeBlockLanguage(place: Int, language: String): Boolean {
    if (isLocked) return false
    val text = draft.text
    val block = blockAt(place)?.takeIf { it.kind == Block.Kind.CODE } ?: return false
    val lineEnd = text.indexOf('\n', block.range.start).takeIf { it in block.range.start..block.range.end } ?: return false
    val firstLine = text.substring(block.range.start, lineEnd)
    val fence = firstLine.trimStart().takeWhile { it == '`' || it == '~' }
    if (fence.length < 3) return false
    val lead = firstLine.takeWhile { it == ' ' || it == '\t' || it == '>' }
    val newFirst = lead + fence + language.trim()
    change(TextChange(listOf(TextEdit(Span(block.range.start, lineEnd), newFirst)), Span.at(block.range.start + newFirst.length)))
    return true
}

fun Editor.linkAt(place: Int = selection.start): Link? {
    val text = draft.text
    val at = place.coerceIn(0, text.length)
    return analyze(text).links.firstOrNull { at in it.range.start..it.range.end }
}

fun Editor.editLinkTarget(link: Link, newTarget: String): Boolean {
    if (isLocked) return false
    val edits = runCatching { Edits.setTarget(link, newTarget.trim(), draft.text) }.getOrNull() ?: return false
    if (edits.isEmpty()) return false
    change(TextChange(edits, Span.at(link.range.start)))
    return true
}

/** 取消链接，只保留可见文字。 */
fun Editor.unlinkAt(link: Link): Boolean {
    if (isLocked) return false
    val text = draft.text
    val raw = text.substring(link.range.start, link.range.end)
    val visible = when {
        link.label != null && link.label!!.isNotEmpty() -> link.label!!
        raw.startsWith("[[") && raw.endsWith("]]") -> raw.removePrefix("[[").removeSuffix("]]").substringAfterLast('|')
        raw.startsWith("[") && "](" in raw -> raw.substringAfter('[').substringBefore("](")
        else -> link.target
    }
    change(TextChange(listOf(TextEdit(link.range, visible)), Span(link.range.start, link.range.start + visible.length)))
    return true
}

/** 解析图片标签里的宽度写法：`图|300` 或 `300` -> `(干净说明, 宽度dp?)`。 */
internal fun parsePictureLabelAndWidth(rawLabel: String): Pair<String, Int?> {
    val trimmed = rawLabel.trim()
    val wholeWidth = trimmed.toIntOrNull()?.takeIf { it in 40..4000 }
    if (wholeWidth != null) return "" to wholeWidth
    val pipe = trimmed.lastIndexOf('|')
    if (pipe >= 0) {
        val w = trimmed.substring(pipe + 1).trim().toIntOrNull()?.takeIf { it in 40..4000 }
        if (w != null) return trimmed.substring(0, pipe).trim() to w
    }
    return rawLabel to null
}

/** 修改图片语法里的显示宽度（如 `![图|300](…)` 或 `![[图.png|300]]`），`widthDp == null` 恢复原大。 */
fun Editor.setImageWidth(place: Int, widthDp: Int?): Boolean {
    if (isLocked) return false
    val text = draft.text
    val lineSpan = text.line(place.coerceIn(0, text.length))
    val lineStr = text.substring(lineSpan.start, lineSpan.end)
    val updated = rewriteImageWidthInLine(lineStr, widthDp) ?: return false
    if (updated == lineStr) return false
    change(TextChange(listOf(TextEdit(lineSpan, updated)), Span.at(lineSpan.start)))
    return true
}

private fun rewriteImageWidthInLine(line: String, widthDp: Int?): String? {
    val mdImg = Regex("""!\[([^\]]*)]\(([^)]+)\)""").find(line)
    if (mdImg != null) {
        val (cleanAlt, _) = parsePictureLabelAndWidth(mdImg.groupValues[1])
        val newAlt = when {
            widthDp == null -> cleanAlt
            cleanAlt.isEmpty() -> "|$widthDp"
            else -> "$cleanAlt|$widthDp"
        }
        return line.replaceRange(mdImg.range, "![$newAlt](${mdImg.groupValues[2]})")
    }
    val wikiImg = Regex("""!\[\[([^\]|]+)(?:\|([^\]]*))?]]""").find(line)
    if (wikiImg != null) {
        val target = wikiImg.groupValues[1]
        val (cleanAlt, _) = parsePictureLabelAndWidth(wikiImg.groupValues[2])
        val tail = when {
            widthDp == null && cleanAlt.isEmpty() -> ""
            widthDp == null -> "|$cleanAlt"
            cleanAlt.isEmpty() -> "|$widthDp"
            else -> "|$cleanAlt|$widthDp"
        }
        return line.replaceRange(wikiImg.range, "![[$target$tail]]")
    }
    return null
}

// MARK: - 直接输出 PDF 文件（不经系统打印框）、发邮件与加到系统日历提醒

object PdfExporter {
    fun name(editor: Editor): String =
        editor.card.name.map { if (it in "/\\:*?\"<>|\n") ' ' else it }.joinToString("").trim().take(80).ifEmpty { editor.card.stem } + ".pdf"
}

/** 安卓直接生成 A4 PDF 文件写进用户挑的位置，不弹系统打印框。 */
fun AppModel.exportDirectPdf(uri: Uri, context: Context) = finish {
    val editor = editor ?: return@finish
    // ISO A4: 210mm × 297mm = 595.28pt × 841.89pt
    val sheets = PagePrinter.lay(editor, 595.28f, 841.89f)
    val pdf = PdfDocument()
    try {
        for (at in 0 until sheets.count) {
            val page = pdf.startPage(PdfDocument.PageInfo.Builder(sheets.width.toInt(), sheets.height.toInt(), at + 1).create())
            sheets.draw(page.canvas, at)
            pdf.finishPage(page)
        }
        withContext(Dispatchers.IO) {
            try {
                val rawOut = java.io.ByteArrayOutputStream()
                pdf.writeTo(rawOut)
                val cleanMd = Secrets.strip(editor.draft.text)
                val outline = analyze(cleanMd).headings.map { h ->
                    com.welape.markio.library.PdfOutlineHeading(h.level.coerceIn(1, 6), h.text, 1)
                }
                val patched = com.welape.markio.library.PdfTailPatcher.patch(rawOut.toByteArray(), editor.card.name, outline)
                context.contentResolver.openOutputStream(uri, "wt")?.use { it.write(patched) } ?: throw IOException()
            } catch (error: Exception) {
                if (error !is IOException && error !is SecurityException) throw error
                runCatching { DocumentsContract.deleteDocument(context.contentResolver, uri) }
                throw Trouble(Trouble.Code.Other, "PDF 没写进去，换个地方再试一次")
            }
        }
    } finally {
        pdf.close()
    }
    said = "PDF 写好了"
}

fun Editor.sendByMail(context: Context) {
    val plain = CopyFormat.render(CopyFormat.PlainText, Secrets.strip(draft.text))
    val intent = Intent(Intent.ACTION_SENDTO, Uri.parse("mailto:"))
        .putExtra(Intent.EXTRA_SUBJECT, card.name)
        .putExtra(Intent.EXTRA_TEXT, plain)
    runCatching { context.startActivity(Intent.createChooser(intent, null)) }
        .onFailure { model.trouble = "这台设备上没有装邮件应用" }
}

fun Editor.addToSystemReminder(context: Context, titleOverride: String? = null) {
    val title = titleOverride ?: card.name
    val body = CopyFormat.render(CopyFormat.PlainText, Secrets.strip(draft.text)).take(1200)
    val intent = Intent(Intent.ACTION_INSERT)
        .setData(CalendarContract.Events.CONTENT_URI)
        .putExtra(CalendarContract.Events.TITLE, title)
        .putExtra(CalendarContract.Events.DESCRIPTION, body)
    runCatching { context.startActivity(intent) }
        .onFailure { model.trouble = "没有能收提醒或日程的应用" }
}
