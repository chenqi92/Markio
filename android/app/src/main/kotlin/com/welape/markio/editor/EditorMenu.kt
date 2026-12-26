package com.welape.markio.editor

import android.content.Intent
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.style
import com.welape.markio.library.CopyFormat
import com.welape.markio.model.AppModel
import com.welape.markio.model.Where
import com.welape.markio.model.setReadOnly
import com.welape.markio.places.glyph
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Split
import com.welape.markio.text.Secrets
import com.welape.markio.text.TextCodec

@Composable
internal fun EditorMenu(
    editor: Editor, isOpen: Boolean, isNarrow: Boolean, close: () -> Unit, pick: () -> Unit, ink: () -> Unit, history: () -> Unit, rename: () -> Unit, line: () -> Unit,
) {
    val context = LocalContext.current
    val sight = editor.model.sight
    /** 点进了里面哪一层。 */
    var inside by remember(isOpen) { mutableStateOf("") }
    fun then(act: () -> Unit): () -> Unit = { close(); act() }
    DropdownMenu(isOpen, close) {
        val card = editor.card
        when (inside) {
            "行" -> return@DropdownMenu LineChoices(editor, close)
            "编码" -> { EncodingChoices(editor, close); Split(); NewlineChoices(editor, close); return@DropdownMenu }
            "拷贝为" -> {
                Choice("拷贝 Markdown", Glyph.Copy, act = then { editor.copyAsFormat(context, CopyFormat.Markdown) })
                Choice("拷贝带样式文本", Glyph.Text, act = then { editor.copyAsFormat(context, CopyFormat.RichText) })
                Choice("拷贝 HTML", Glyph.Code, act = then { editor.copyAsFormat(context, CopyFormat.Html) })
                Choice("拷贝纯文字", Glyph.Menu, act = then { editor.copyAsFormat(context, CopyFormat.PlainText) })
                Choice("拷贝微信公众号样式", Glyph.Share, act = then { editor.copyAsFormat(context, CopyFormat.WeChat) })
                return@DropdownMenu
            }
            "视图与排版" -> {
                Choice("跳到第几行…", Glyph.Forward, act = then(line))
                if (editor.heading >= 0 && !editor.isLocked) Choice("改标题，链接跟着改…", Glyph.Heading, act = then { editor.model.ask = AppModel.Ask.Retitle })
                if (!editor.isLocked) Choice("中英文之间加空格", Glyph.Text, act = then(editor::formatCjkSpacing))
                if (!editor.isLocked && card.isDoc) Choice("插入属性查询…", Glyph.Filter, act = then { editor.model.ask = AppModel.Ask.QueryBuilder })
                if (!editor.isLocked) Choice("这一段…", Glyph.Menu, act = then { editor.openBlockMenu(editor.selection.start) })
                if (!editor.isLocked) Choice("行操作…", Glyph.Text) { inside = "行" }
                Split()
                if (editor.mode != ViewMode.Code) Choice("专注", Glyph.Focus, isOn = sight.isFocusing, act = then(editor.model::focus))
                if (editor.mode != ViewMode.Page) {
                    Choice("自动换行", Glyph.Wrap, isOn = sight.isWrapped, act = then { sight.isWrapped = !sight.isWrapped })
                    val folds = editor.code?.folds
                    if (folds?.all?.isNotEmpty() == true) Choice(if (folds.shut.isEmpty()) "全部折起" else "全部打开", Glyph.FoldAll, act = then { editor.code?.foldAll(folds.shut.isEmpty()) })
                }
                Choice("${editor.coding.encoding.title}，${editor.coding.newline.title}…", Glyph.Encoding) { inside = "编码" }
                return@DropdownMenu
            }
            "分享与导出" -> {
                Choice("分享原文", Glyph.Share, act = then {
                    val send = Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, Secrets.strip(editor.draft.text)).putExtra(Intent.EXTRA_SUBJECT, card.name)
                    context.startActivity(Intent.createChooser(send, null))
                })
                if (card.isDoc && !card.isLoose) Choice("带走一份…", Glyph.Pack, act = then { editor.model.handOff(listOf(Where(card.place, card.path))) })
                if (editor.modes.size > 1) {
                    Choice("导出网页…", Glyph.Out, act = then { editor.model.exporting = editor.doc })
                    Choice("导出 Word (.docx)…", Glyph.Doc, act = then { editor.model.exportingDocx = editor.doc })
                    Choice("导出电子书 (.epub)…", Glyph.Shelf, act = then { editor.model.exportingEpub = editor.doc })
                    Choice("导出 PDF…", Glyph.Doc, act = then { editor.model.exportingPdf = editor.doc })
                    Choice("打印或存成 PDF", Glyph.Print, act = then { PagePrinter(editor).print(context) })
                }
                Split()
                Choice("发邮件…", Glyph.Mail, act = then { editor.sendByMail(context) })
                Choice("加到日程或提醒…", Glyph.Bell, act = then { editor.addToSystemReminder(context) })
                Choice("另存为…", Glyph.OpenFile, act = then { editor.model.savingAs = card.file })
                return@DropdownMenu
            }
        }
        if (isNarrow) {
            for (mode in editor.modes) if (mode != ViewMode.Both && mode != editor.mode) {
                Choice(if (mode == ViewMode.Code) "看源码" else "看排版", if (mode == ViewMode.Code) Glyph.Code else Glyph.Text, act = then { editor.turn(mode) })
            }
        }
        Choice("查找", Glyph.Search, act = then { editor.finding.open(isReplacing = false) })
        if (!editor.isLocked) Choice("查找和替换", Glyph.Replace, act = then { editor.finding.open(isReplacing = true) })
        if (!editor.isLocked && !card.isLoose && card.isDoc) {
            Choice("手写", Glyph.Pen, act = then(ink))
            Choice("插入图片", Glyph.Image, act = then(pick))
        }
        Choice("视图与排版…", Glyph.Filter) { inside = "视图与排版" }
        Split()
        Choice("拷贝为…", Glyph.Copy) { inside = "拷贝为" }
        if (card.isDoc) {
            if (!card.isLoose && card.place in editor.model.serverSites) {
                Choice("公开到网站…", Glyph.Globe, act = then { editor.model.serverNotePublishDoc = editor.doc })
            }
            Choice("发布预览…", Glyph.Share, act = then { editor.model.publishingDoc = editor.doc })
            Choice("这一篇附近的关系图…", Glyph.Diagram, act = then { editor.model.graphScope = com.welape.markio.docs.GraphScope.Neighborhood(editor.doc) })
        }
        Choice("分享与导出…", Glyph.Out) { inside = "分享与导出" }
        Split()
        Choice("字数与阅读时间…", Glyph.Chart, act = then { editor.model.ask = AppModel.Ask.Stats })
        if (!sight.savesItself && !editor.isLocked) Choice("存", Glyph.Check, act = then { editor.model.finish(editor::save) })
        Choice("以前的版本", Glyph.History, act = then(history))
        if (editor.isLocked || card.isLoose) return@DropdownMenu
        if (editor.model.writable.size > 1) {
            Choice("移到别的来源…", Glyph.Move, act = then { editor.model.movingAcross = listOf(card.id) })
        }
        Choice("改名", Glyph.Edit, act = then(rename))
        Split()
        Choice("删除", Glyph.Bin, Use.Bad, act = then { editor.model.trash(card) })
    }
}

/** 没存进去是为什么、锁着怎么办。 */
@Composable
internal fun StateMenu(editor: Editor, isOpen: Boolean, close: () -> Unit) {
    val model = editor.model
    var isCopying by remember(isOpen) { mutableStateOf(false) }
    DropdownMenu(isOpen, close) {
        if (isCopying) {
            for (place in model.writable) Choice(place.name, place.glyph) { close(); model.run { model.show(editor.copy(place.id).id) } }
            return@DropdownMenu
        }
        editor.trouble?.let { Words(it, style(Voice.Ui, 13f, use = Use.Bad), Modifier.widthIn(max = 280.dp).padding(16.dp, 8.dp), lines = 5) }
        val place = model.placeOf(editor.card.place)
        if (editor.isLocked && place != null) Choice("改成可以写", Glyph.Unlocked) { close(); model.setReadOnly(place, false) }
        else if (editor.isMisfit) Choice(TO_UTF8, Glyph.Sync) { close(); model.finish { editor.recode(editor.coding.copy(encoding = TextCodec.Encoding.UTF8)) } }
        else Choice("再试一次", Glyph.Sync) { close(); model.finish(editor::save) }
        if (model.writable.isNotEmpty()) Choice("另存一份", Glyph.Doc) { isCopying = true }
    }
}
