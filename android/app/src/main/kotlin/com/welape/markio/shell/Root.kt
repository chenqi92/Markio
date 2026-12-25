package com.welape.markio.shell

import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalActivity
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.movableContentOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.welape.markio.aide.AideSheets
import com.welape.markio.aide.Panel
import com.welape.markio.design.Motion
import com.welape.markio.design.Use
import com.welape.markio.design.look
import com.welape.markio.docs.AttachmentsSheet
import com.welape.markio.docs.CrossPlaceMoveDialog
import com.welape.markio.docs.Errands
import com.welape.markio.docs.FeedsSheet
import com.welape.markio.docs.ImportUndoBanner
import com.welape.markio.docs.ImportWizardSheet
import com.welape.markio.docs.LibraryStatsSheet
import com.welape.markio.docs.MonthlyCalendarSheet
import com.welape.markio.docs.NoteGraphSheet
import com.welape.markio.docs.PictureScreen
import com.welape.markio.docs.PublishSheet
import com.welape.markio.docs.QuickNoteSheet
import com.welape.markio.docs.ServerBookPublishSheet
import com.welape.markio.docs.ServerNotePublishSheet
import com.welape.markio.docs.ServerQuestionsSheet
import com.welape.markio.docs.StaticSiteExportSheet
import com.welape.markio.docs.TemplatePickerSheet
import com.welape.markio.docs.WebClipSheet
import com.welape.markio.editor.EditorScreen
import com.welape.markio.library.DocID
import com.welape.markio.library.FileNode
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.places.Placing
import com.welape.markio.platform.Picking
import com.welape.markio.platform.openAppSettings
import com.welape.markio.platform.rememberLocalAccess

/** 上面盖着一整页的时候，读屏的不能走到底下去：那里的字还在念，钮也点得到。只换说明，里面的不重新摆。 */
@Composable
private fun Under(isCovered: Boolean, content: @Composable BoxScope.() -> Unit) = Box(if (isCovered) Modifier.fillMaxSize().clearAndSetSemantics { } else Modifier.fillMaxSize(), content = content)

/** 窄的地方是下面一条，宽的地方是侧栏。折叠屏开合只是换个宽窄：正写着的那一篇搬过去，光标、撤销都还在。 */
@Composable
fun Root(model: AppModel) {
    KeepSeat(model)
    KeepAide(model)
    LifecycleEventEffect(Lifecycle.Event.ON_START, onEvent = model::comeBack)
    LifecycleEventEffect(Lifecycle.Event.ON_STOP, onEvent = model.keeping::goAway)
    val stage = remember { Stage() }
    val pages = rememberPages(model)
    val editor = remember { movableContentOf<DocID, (() -> Unit)?> { id, back ->
        val card = model.find(id)
        if (card != null && FileNode.Kind.of(card.path) == FileNode.Kind.PICTURE) PictureScreen(model, card, back) else EditorScreen(model, id, back)
    } }
    CompositionLocalProvider(LocalStage provides stage) {
        BoxWithConstraints(Modifier.fillMaxSize().background(look[Use.Page])) {
            val width = maxWidth
            Under(model.quick != null) {
                Under(stage.over != null) {
                    if (width < 600.dp) {
                        Under(model.aide.isOpen) { Phone(model, pages, editor) }
                        AnimatedVisibility(model.aide.isOpen, enter = Motion.enterVertical(divisor = 6), exit = Motion.exitVertical(divisor = 6)) { Panel(model, isPage = true, Modifier.fillMaxSize()) }
                    } else Desk(model, width, pages, editor)
                }
                stage.over?.invoke()
            }
            Said(model)
            model.lastImportUndo?.let { ticket ->
                ImportUndoBanner(model, ticket, Modifier.align(Alignment.BottomCenter))
            }
            model.quick?.let { start -> QuickOpen(model, start, Act.Hands(model, LocalActivity.current)) }
        }
    }
    val activity = LocalActivity.current
    BackHandler(model.aide.isOpen && !model.isDesk || model.doc != null || model.section != Section.Shelf || model.quick != null || model.isDesk && model.side.isNarrow && model.side.isOut) {
        val isVisit = model.doc != null && model.doc == model.visitor
        model.back()
        // 从文件管理器来的，看完还回到那里。
        if (isVisit && model.doc == null) activity?.moveTaskToBack(true)
    }
    Picking(model)
    Placing(model)
    Errands(model)
    if (model.showQuickNote) QuickNoteSheet(model) { model.showQuickNote = false }
    if (model.showCalendar) MonthlyCalendarSheet(model) { model.showCalendar = false }
    if (model.showTemplatePicker) TemplatePickerSheet(model) { model.showTemplatePicker = false }
    if (model.showLibraryStats) LibraryStatsSheet(model) { model.showLibraryStats = false }
    if (model.showImportSheet) ImportWizardSheet(model) { model.showImportSheet = false }
    model.webClipInitialUrl?.let { initUrl -> WebClipSheet(model, initUrl) { model.webClipInitialUrl = null } }
    if (model.showFeedsSheet) FeedsSheet(model) { model.showFeedsSheet = false }
    model.publishingDoc?.let { pid -> PublishSheet(model, pid) { model.publishingDoc = null } }
    model.siteExportScope?.let { sc -> StaticSiteExportSheet(model, sc) { model.siteExportScope = null } }
    model.graphScope?.let { gs -> NoteGraphSheet(model, gs) { model.graphScope = null } }
    model.serverNotePublishDoc?.let { nid -> ServerNotePublishSheet(model, nid) { model.serverNotePublishDoc = null } }
    model.serverBookPublishTarget?.let { bt -> ServerBookPublishSheet(model, bt) { model.serverBookPublishTarget = null } }
    model.serverQuestionsPlace?.let { qp -> ServerQuestionsSheet(model, qp) { model.serverQuestionsPlace = null } }
    model.attachmentsPlace?.let { pid -> AttachmentsSheet(model, pid) { model.attachmentsPlace = null } }
    if (model.movingAcross.isNotEmpty()) CrossPlaceMoveDialog(model, model.movingAcross) { model.movingAcross = emptyList() }
    val context = LocalContext.current
    val access = rememberLocalAccess()
    SideEffect { model.aide.reach = access; model.aide.openSettings = context::openAppSettings }
    AideSheets(model)
    model.trouble?.let { trouble ->
        val remedy = model.remedy
        AlertDialog(
            { model.trouble = null },
            { TextButton({ model.trouble = null; remedy?.act?.invoke() }) { Text(remedy?.name ?: "好") } },
            dismissButton = remedy?.let { { TextButton({ model.trouble = null }) { Text("取消") } } },
            title = { Text("没做成") }, text = { Text(trouble) },
        )
    }
}
