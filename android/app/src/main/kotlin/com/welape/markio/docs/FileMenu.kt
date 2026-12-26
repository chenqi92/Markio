package com.welape.markio.docs

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import com.welape.markio.design.Glyph
import com.welape.markio.design.Use
import com.welape.markio.find.Sweep
import com.welape.markio.library.FileNode
import com.welape.markio.library.Session
import com.welape.markio.model.AppModel
import com.welape.markio.model.Where
import com.welape.markio.model.batchAddTag
import com.welape.markio.model.setDocColor
import com.welape.markio.model.toggleDocPin
import com.welape.markio.shell.Choice
import com.welape.markio.shell.NameDialog
import com.welape.markio.shell.Split

/** 长按、右键一个或几个文件能做的事。只看不改的来源里，会动文件的那些不出现。`extra` 接在后面，`rename` 是不走到文件夹里去、就在这里改名。 */
@Composable
fun FileMenu(model: AppModel, all: List<Where>, isOpen: Boolean, extra: @Composable () -> Unit = {}, rename: ((Where) -> Unit)? = null, close: () -> Unit) {
    var pickingColor by remember(isOpen) { mutableStateOf(false) }
    var batchTagging by remember { mutableStateOf(false) }
    DropdownMenu(isOpen, close) {
        val files = model.files
        val context = LocalContext.current
        val isMine = all.isNotEmpty() && all.all { model.isWritable(it.place) }
        fun then(act: () -> Unit): () -> Unit = { close(); act() }
        val own = all.singleOrNull()
        if (pickingColor && own != null) {
            val card = model.docs.firstOrNull { it.place == own.place && it.path == own.path }
            if (card != null) {
                Choice("无颜色", isOn = card.color == null, act = then { model.setDocColor(card, null) })
                for ((code, info) in DOC_COLORS) {
                    Choice(info.first, Glyph.Palette, isOn = card.color == code, act = then { model.setDocColor(card, code) })
                }
            }
            return@DropdownMenu
        }
        if (own != null) {
            val kind = files.kind(own)
            val docCard = if (kind == FileNode.Kind.DOC) model.docs.firstOrNull { it.place == own.place && it.path == own.path } else null
            if (kind == FileNode.Kind.FOLDER) FolderChoices(model, own, close) else Choice("打开", Glyph.Doc, act = then { files.open(own) })
            Split()
            val isOn = files.isStarred(own)
            Choice(if (isOn) "不再收藏" else "收藏", if (isOn) Glyph.Starred else Glyph.Star, act = then { files.star(own, !isOn) })
            if (isMine && docCard != null) {
                Choice(if (docCard.isPinned) "取消置顶" else "置顶", Glyph.Pin, isOn = docCard.isPinned, act = then { model.toggleDocPin(docCard) })
                Choice("标记颜色…", Glyph.Palette) { pickingColor = true }
            }
            if (isMine) {
                Choice("改名", Glyph.Edit, act = then { rename?.invoke(own) ?: model.startRenaming(own) })
                Choice("移动到…", Glyph.Move, act = then { files.moving = all })
                if (kind == FileNode.Kind.DOC && docCard != null && model.writable.size > 1) {
                    Choice("移到别的来源…", Glyph.Drive, act = then { model.movingAcross = listOf(docCard.id) })
                }
                if (kind != FileNode.Kind.FOLDER) Choice("再来一份", Glyph.Doc, act = then { files.duplicate(own) })
            }
            Split()
            if (kind == FileNode.Kind.DOC) {
                Choice("拷贝双链", Glyph.Link, act = then { context.copy(files.link(own)) })
                if (docCard != null) {
                    if (own.place in model.serverSites) {
                        Choice("公开到网站…", Glyph.Globe, act = then { model.serverNotePublishDoc = docCard.id })
                    }
                    Choice("发布预览…", Glyph.Share, act = then { model.publishingDoc = docCard.id })
                    Choice("这一篇附近的关系图…", Glyph.Diagram, act = then { model.graphScope = GraphScope.Neighborhood(docCard.id) })
                }
            }
            Choice("拷贝路径", Glyph.Copy, act = then { context.copy(own.path) })
            if (kind == FileNode.Kind.DOC) Choice("带走一份…", Glyph.Pack, act = then { model.handOff(all) })
            if (kind == FileNode.Kind.DOC || kind == FileNode.Kind.TEXT) Choice("以前的版本", Glyph.History, act = then { model.showHistory(own) })
            if (kind == FileNode.Kind.PICTURE || kind == FileNode.Kind.OTHER) Choice("用别的应用打开", Glyph.Out, act = then { model.handing = own })
        } else if (all.isNotEmpty()) {
            Choice("打开", Glyph.Doc, act = then { all.forEach { files.open(it) } })
            if (isMine && all.distinctBy { it.place }.size == 1) Choice("移动到…", Glyph.Move, act = then { files.moving = all })
            if (isMine && model.writable.size > 1 && all.any { files.kind(it) == FileNode.Kind.DOC }) {
                Choice("移到别的来源…", Glyph.Drive, act = then {
                    val ids = all.mapNotNull { w -> model.docs.firstOrNull { it.place == w.place && it.path == w.path }?.id }
                    if (ids.isNotEmpty()) model.movingAcross = ids
                })
            }
            if (isMine && all.any { files.kind(it) == FileNode.Kind.DOC }) {
                Choice("批量加标签…", Glyph.Tag, act = then { batchTagging = true })
            }
            Choice("拷贝路径", Glyph.Copy, act = then { context.copy(all.joinToString("\n") { it.path }) })
            if (all.any { files.kind(it) == FileNode.Kind.DOC }) Choice("带走一份…", Glyph.Pack, act = then { model.handOff(all) })
        }
        extra()
        if (isMine) {
            Split()
            Choice("删除", Glyph.Bin, Use.Bad, act = then { files.trash(all) })
        }
    }
    if (batchTagging) {
        NameDialog("批量加标签", "", { batchTagging = false }) { tag ->
            model.batchAddTag(all, tag)
        }
    }
}

/** 文件夹和来源都有的几样。 */
@Composable
fun FolderChoices(model: AppModel, own: Where, close: () -> Unit) {
    // 只有平板的侧栏能照字面找。
    if (model.isDesk) Choice("在这里搜索", Glyph.Search) {
        close()
        model.side.sweep.reach = if (own.path.isEmpty()) Sweep.Reach.OfPlace(own.place) else Sweep.Reach.OfFolder(own)
        model.side.show(Session.Side.View.SEARCH)
    }
    if (!model.isWritable(own.place)) return
    Choice("新建文档", Glyph.NewDoc) { close(); model.startNaming(own, false) }
    Choice("新建文件夹", Glyph.NewFolder) { close(); model.startNaming(own, true) }
}

internal fun Context.copy(text: String) = getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText(null, text))
