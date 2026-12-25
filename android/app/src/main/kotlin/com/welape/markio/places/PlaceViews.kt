package com.welape.markio.places

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceStatus
import com.welape.markio.library.Trouble
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.PlaceTask
import com.welape.markio.model.disconnect
import com.welape.markio.model.setReadOnly
import com.welape.markio.model.short
import com.welape.markio.model.steps
import com.welape.markio.shelf.NeedRow
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Split

val Place.glyph
    get() = when (origin) {
        Place.Origin.Own, is Place.Origin.Folder -> Glyph.Folder
        is Place.Origin.Peer -> Glyph.Share
        is Place.Origin.Baidu, is Place.Origin.Alipan -> Glyph.Cloud
        is Place.Origin.WebDAV, is Place.Origin.Git, is Place.Origin.OneDrive, is Place.Origin.Dropbox -> Glyph.Drive
        is Place.Origin.S3 -> Glyph.Bucket
    }

/** 几个来源看着不一样时，才值得说一篇在哪里。 */
val AppModel.showsPlaces get() = places.distinctBy { it.glyph }.size > 1

@Composable
fun PlaceRow(model: AppModel, place: Place, modifier: Modifier = Modifier) =
    Row(modifier.fillMaxWidth().padding(vertical = 13.dp), Arrangement.spacedBy(11.dp), Alignment.CenterVertically) {
        Icon(place.glyph, size = 21.dp)
        Row(Modifier.weight(1f), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
            Words(place.name, style(Voice.Ui, 15f, 550), Modifier.weight(1f, fill = false))
            PlaceMark(model.status[place.id])
        }
        Words("${model.docs(Section.OfPlace(place.id)).size} 篇", digits(13f))
    }

/** 要做的多就说做到第几件，在同步就转，没同步成就亮一下，平常什么都没有。 */
@Composable
fun PlaceMark(status: PlaceStatus?, use: Use = Use.Ink3) {
    val trouble = status?.trouble
    val steps = status?.steps
    if (steps != null) Words(steps, digits(12.5f, use), Modifier.semantics { contentDescription = "正在同步，$steps" })
    else if (status?.isSyncing == true) CircularProgressIndicator(Modifier.size(14.dp).semantics { contentDescription = "正在同步" }, look[use], 2.dp)
    else if (trouble != null) Icon(Glyph.Trouble, Modifier.semantics { contentDescription = trouble }, Use.Need, 18.dp)
}

@Composable
fun PlaceMenu(model: AppModel, place: Place, isOpen: Boolean, close: () -> Unit) = DropdownMenu(isOpen, close) { PlaceChoices(model, place, close) }

/** 一处来源能做的事，挂在别的菜单里也用这一份。 */
@Composable
fun PlaceChoices(model: AppModel, place: Place, close: () -> Unit) {
    val status = model.status[place.id]
    val unsent by produceState(0, place.id, status?.lastSynced) {
        // 只是顺便说一声，问不到就不说。
        value = try { model.library.unsent(place.id) } catch (_: Trouble) { 0 }
    }
    status?.trouble?.let { Line(it, Use.Need) }
    val now = status?.steps?.let { "正在同步，$it" } ?: listOfNotNull(
        status?.lastSynced?.let { "上次同步：${it.short()}" },
        if (unsent > 0) "还有 $unsent 个没传" else null,
        if ((status?.later ?: 0) > 0) "还有 ${status!!.later} 个附件没取" else null,
    ).joinToString("\n")
    if (now.isNotEmpty()) Line(now, Use.Ink2)
    Choice("现在同步", Glyph.Sync) { close(); model.run { model.library.refresh(place.id) } }
    Choice("盘点附件…", Glyph.Paperclip) { close(); model.attachmentsPlace = place.id }
    if (!place.isReadOnly) {
        Choice("导入笔记…", Glyph.OpenFile) { close(); model.showImportSheet = true }
    }
    model.serverSites[place.id]?.let { site ->
        Choice("网站公开…", Glyph.Globe) {
            close()
            model.serverBookPublishTarget = com.welape.markio.docs.ServerBookPublishTarget(place.id, null)
        }
        val badge = if (site.waiting > 0) "（${site.waiting}）" else ""
        Choice("访客问题$badge…", Glyph.Chat) {
            close()
            model.serverQuestionsPlace = place.id
        }
    }
    Choice("导出成网站…", Glyph.Globe) { close(); model.siteExportScope = com.welape.markio.docs.SiteExportScope.OfPlace(place.id) }
    if (place.origin.isRemote) {
        Choice("同步设置与记录…", Glyph.Filter) { close(); model.placing = PlaceTask.Settings(place) }
    } else {
        Choice("让别的设备连这处…", Glyph.Share) { close(); model.placing = PlaceTask.Host(place) }
    }
    val isMoving = place.id in model.moving
    when {
        place.origin == Place.Origin.Own -> if (!isMoving) Choice("搬到手机的文件夹里…", Glyph.Move) { close(); model.placing = PlaceTask.Rehome(place) }
        place.origin is Place.Origin.Folder -> Choice("重新选文件夹…", Glyph.Folder) { close(); model.placing = PlaceTask.Mend(place) }
        place.origin is Place.Origin.Peer -> Choice("改设备地址…", Glyph.Settings) { close(); model.placing = PlaceTask.Mend(place) }
        place.origin.takesGrant -> Choice("改文件夹或重新登录…", Glyph.Settings) { close(); model.placing = PlaceTask.Mend(place) }
        else -> Choice("改地址和密码…", Glyph.Settings) { close(); model.placing = PlaceTask.Mend(place) }
    }
    Choice("改名", Glyph.Edit) { close(); model.placing = PlaceTask.Rename(place) }
    if (!place.origin.isAlwaysReadOnly) {
        Choice("只看不改", Glyph.Look, isOn = place.isReadOnly) { close(); model.setReadOnly(place, !place.isReadOnly) }
    }
    // 搬到一半不能走。
    if (isMoving) return
    Split()
    Choice("断开", Glyph.Close, Use.Bad) { close(); model.disconnect(place) }
}

@Composable
private fun Line(text: String, use: Use) = Words(text, style(Voice.Ui, 13f, use = use), Modifier.widthIn(max = 280.dp).padding(16.dp, 6.dp), lines = 4)

/** 对面一下少了一大批，删不删由人定。 */
@Composable
fun HeldRow(model: AppModel, place: Place, modifier: Modifier = Modifier) {
    val held = model.status[place.id]?.held.orEmpty()
    var isAsking by remember { mutableStateOf(false) }
    NeedRow(Glyph.Trouble, "“${place.name}”少了 ${held.size} 篇，是你删的吗？", modifier) { isAsking = true }
    fun answer(isGone: Boolean) {
        isAsking = false
        model.run { model.library.answerHeld(place.id, isGone) }
    }
    if (isAsking) AlertDialog(
        { isAsking = false }, { TextButton({ answer(false) }) { Text("不是，补回来") } },
        dismissButton = { TextButton({ answer(true) }) { Text("是我删的", color = look[Use.Bad]) } },
        title = { Text("“${place.name}”少了 ${held.size} 篇") },
        text = { Text(held.take(6).joinToString("\n") + if (held.size > 6) "\n……" else "") },
    )
}
