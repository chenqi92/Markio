package com.welape.markio.shell

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.foundation.shape.RoundedCornerShape
import com.welape.markio.design.Hairline
import com.welape.markio.design.Use
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.pointerHover
import com.welape.markio.editor.EncodingChoices
import com.welape.markio.editor.NewlineChoices
import com.welape.markio.library.Place
import com.welape.markio.model.AppModel
import com.welape.markio.model.PlaceTask
import com.welape.markio.model.Sight
import com.welape.markio.model.complaint
import com.welape.markio.model.editor
import com.welape.markio.model.steps
import kotlin.math.roundToInt
import kotlinx.coroutines.delay

/** 最底下一条：同步得怎么样，光标在哪里，多少字，什么编码，多大。 */
@Composable
internal fun StatusBar(model: AppModel, modifier: Modifier = Modifier) = Column(modifier.fillMaxWidth().background(look[Use.Bar])) {
    val editor = model.editor
    var open by remember { mutableStateOf("") }
    val close = { open = "" }
    Hairline()
    Row(Modifier.fillMaxWidth().height(32.dp).padding(horizontal = 8.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.weight(1f)) { Sync(model) }
        if (editor?.working != null) Busy { editor.working?.cancel() }
        if (editor != null) {
            val caret = editor.caret
            Word("${caret.line}:${caret.column}", "第 ${caret.line} 行，第 ${caret.column} 个字，跳到第几行") { model.ask = AppModel.Ask.Line }
            if (caret.picked > 0) Word("选中 %,d 字".format(caret.picked), "字数与阅读时间") { model.ask = AppModel.Ask.Stats }
            Word("%,d 字".format(editor.count), "字数与阅读时间") { model.ask = AppModel.Ask.Stats }
            Box {
                Word(editor.coding.encoding.title, "编码 ${editor.coding.encoding.title}") { open = "编码" }
                DropdownMenu(open == "编码", close) { EncodingChoices(editor, close) }
            }
            Box {
                Word(editor.coding.newline.title, "换行 ${editor.coding.newline.title}", if (editor.isLocked) null else ({ open = "换行" }))
                DropdownMenu(open == "换行", close) { NewlineChoices(editor, close) }
            }
        }
        Box {
            Word(percent(model.sight.zoom), "字的大小 ${percent(model.sight.zoom)}") { open = "大小" }
            DropdownMenu(open == "大小", close) { for (step in Sight.ZOOMS.asReversed()) Choice(percent(step), isOn = step == model.sight.zoom) { close(); model.sight.zoom = step } }
        }
    }
}

private fun percent(zoom: Float) = "${(zoom * 100).roundToInt()}%"

@Composable
private fun Word(text: String, label: String = text, act: (() -> Unit)? = null, use: Use = Use.BarInk2) = Box(
    Modifier.fillMaxHeight()
        .then(if (act == null) Modifier else Modifier.pointerHover(look[Use.BarInk2].copy(alpha = 0.12f), RoundedCornerShape(4.dp)).clickable(role = Role.Button, onClick = act))
        .semantics(mergeDescendants = true) { contentDescription = label }
        .padding(horizontal = 9.dp),
    Alignment.Center,
) { Words(text, digits(13f, use)) }

@Composable
private fun Word(text: String, label: String, act: (() -> Unit)?) = Word(text, label, act, Use.BarInk2)

/** 正看着的这一篇在哪个来源里，就说哪个的；停在书架上就说全部的。 */
@Composable
private fun Sync(model: AppModel) {
    val editor = model.editor
    val places: List<Place> = model.doc?.let(model::find)?.let { model.placeOf(it.place) }?.let(::listOf) ?: model.places
    val status = places.mapNotNull { model.status[it.id] }
    val broken = places.firstOrNull { model.status[it.id]?.trouble != null }
    val steps = status.firstNotNullOfOrNull { it.steps }
    val trouble = editor?.trouble
    when {
        trouble != null -> Word("没存进去：$trouble", use = Use.Bad)
        steps != null -> Word("正在同步 $steps")
        status.any { it.isSyncing } -> Word("正在同步")
        broken != null -> Word(model.complaint(broken), act = { model.placing = PlaceTask.Mend(broken) }, use = Use.Need)
        editor?.isWaiting == true -> Word("还没存")
        places.any { it.origin.isRemote } && status.any { it.lastSynced != null } -> Word("已同步")
        editor != null -> Word("已存好")
    }
}

/** 后台正算着一件大事。一眨眼就算完的不用说。 */
@Composable
private fun Busy(stop: () -> Unit) {
    var isLong by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { delay(300); isLong = true }
    if (!isLong) return
    CircularProgressIndicator(Modifier.size(13.dp), look[Use.BarInk2], 2.dp)
    Word("停", "停下来", stop)
}
