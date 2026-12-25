package com.welape.markio.aide

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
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
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.welape.markio.ai.How
import com.welape.markio.ai.Shared
import com.welape.markio.ai.Task
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.editor.Goal
import com.welape.markio.find.Press
import com.welape.markio.find.PressTier
import com.welape.markio.find.Tool
import com.welape.markio.platform.browse
import com.welape.markio.shell.Choice

/** 替人改好的一段，浮在正文下面。原文一直看得见，字也照样能打；点了“换上”才动它。 */
@Composable
internal fun TaskCard(doing: Doing, most: Dp, modifier: Modifier = Modifier) {
    val now = look
    val model = doing.editor.model
    val context = LocalContext.current
    val shape = RoundedCornerShape(now.skin.shape.radiusLarge.coerceIn(10.dp, 18.dp))
    val live = doing.live
    val made = doing.made
    fun follow(goal: Goal) = model.aide.follow(goal, null) { model.act { context.browse(it) } }
    BoxWithConstraints(modifier.widthIn(max = 720.dp).fillMaxWidth()) {
        val page = answerPage(maxWidth - EDGE * 2, model.sight.zoom)
        Column(
            Modifier.fillMaxWidth().heightIn(max = most).shadow(10.dp, shape).background(now[Use.Raised], shape).border(1.dp, now[Use.Line], shape).semantics { contentDescription = doing.task.name }.padding(vertical = 6.dp),
        ) {
            Row(Modifier.padding(start = EDGE, end = 6.dp).heightIn(min = 44.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
                // 字放大了，先让名字短一截，“停”和“收起”一直点得到。
                Row(Modifier.weight(1f), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
                    Words(doing.task.name, style(Voice.Ui, 15f, 650), Modifier.weight(1f, fill = false))
                    if (doing.task.needsLanguage) Languages(doing)
                }
                if (live != null) Press("停", tier = PressTier.Chip) { doing.halt() }
                Tool(Glyph.Close, "收起") { doing.drop() }
            }
            val missed = doing.missed?.let { "没重来成：$it" }
            if (made != null) Told(missed ?: ending(made.answer)?.first ?: doing.why ?: "写好了")
            if (doing.needsWords) Wanted(doing)
            val errand = doing.errand
            val notes = listOfNotNull(
                errand?.hidden?.takeIf { it > 0 }?.let { "有 $it 处没发" }, errand?.unseen?.takeIf { it > 0 }?.let { "${if (errand.isTail) "前面" else "后面"} ${"%,d".format(it)} 字没给它看" + if (doing.task.put == Task.Put.REPLACE) "，不能换上" else "" },
            )
            if (notes.isNotEmpty() && !doing.needsWords) Words(notes.joinToString("，"), style(Voice.Ui, 13f, use = Use.Need), Modifier.padding(horizontal = EDGE).padding(bottom = 4.dp), lines = 2)
            if (live != null && live.parts.isEmpty()) Row(Modifier.padding(horizontal = EDGE).heightIn(min = 36.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
                CircularProgressIndicator(Modifier.size(16.dp).semantics { contentDescription = "正在等回答" }, now[Use.Ink3], 2.dp)
                if (live.isThinking) Words("正在想，${live.seconds} 秒", style(Voice.Ui, 13f, use = Use.Ink2))
            }
            if (live != null && live.parts.isNotEmpty()) LazyColumn(Modifier.fillMaxWidth().weight(1f, fill = false), contentPadding = PaddingValues(horizontal = EDGE), reverseLayout = true) {
                item("末尾", "末尾") { Spacer(Modifier.height(1.dp)) }
                for (at in live.parts.indices.reversed()) item("$at", "答") { Part(live.parts[at], page, model, at == live.parts.lastIndex, ::follow) }
            }
            if (made != null) {
                if (doing.isNothing) Words(listOfNotNull(missed, "没有要做的事").joinToString("\n"), style(Voice.Ui, 15f, use = Use.Ink2), Modifier.padding(horizontal = EDGE, vertical = 6.dp), lines = 5)
                else LazyColumn(Modifier.fillMaxWidth().weight(1f, fill = false), contentPadding = PaddingValues(horizontal = EDGE, vertical = 2.dp)) {
                    // 跟着一起滚，不占下面那几颗钮的地方。
                    if (missed != null) item("没成") { Words(missed, style(Voice.Ui, 13.5f, 500, Use.Need), Modifier.padding(bottom = 4.dp), lines = 5) }
                    if (made.rows.isNotEmpty()) itemsIndexed(made.rows, { at, _ -> "行$at" }) { _, row -> MarkedRow(row, Modifier.fillMaxWidth()) }
                    else itemsIndexed(made.parts, { at, _ -> "$at" }) { _, part -> Part(part, page, model, false, ::follow) }
                }
                val end = ending(made.answer)
                val why = listOfNotNull(end?.first, made.answer.failure?.more, doing.why.takeIf { made.words.isNotEmpty() })
                if (why.isNotEmpty()) Words(why.joinToString("\n"), style(Voice.Ui, 13.5f, 500, if (made.answer.how == How.FAILED) Use.Bad else Use.Need), Modifier.padding(horizontal = EDGE, vertical = 4.dp).semantics { liveRegion = LiveRegionMode.Polite }, lines = 5)
                Buttons(doing, made)
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Buttons(doing: Doing, made: Doing.Made) = FlowRow(
    Modifier.padding(horizontal = EDGE).padding(top = 6.dp, bottom = 4.dp),
    Arrangement.spacedBy(7.dp),
    Arrangement.spacedBy(7.dp, Alignment.CenterVertically),
) {
    @Suppress("DEPRECATION") val board = LocalClipboardManager.current
    if (doing.canPut) {
        if (doing.canReplace) {
            Press("换上", tier = PressTier.Lead) { doing.replace() }
            Press("放在后面", use = Use.Ink, tier = PressTier.Normal) { doing.after() }
        } else {
            Press("放在后面", tier = PressTier.Lead) { doing.after() }
        }
    }
    if (made.words.isNotEmpty() && !doing.isNothing && (!doing.canPut || doing.task.put == Task.Put.SHOW)) Press("拷贝", tier = PressTier.Chip) { board.setText(AnnotatedString(made.words)) }
    if (doing.canGoBack) Press("用原来那份", tier = PressTier.Chip) { doing.goBack() }
    Press(if (made.answer.how == How.FAILED || made.answer.how == How.CUT) "再试" else "重来", tier = PressTier.Quiet) { doing.run() }
    Press("不要", tier = PressTier.Quiet) { doing.drop() }
}

/** 翻译成什么，挑过的记着。 */
@Composable
private fun Languages(doing: Doing) {
    var isOpen by remember { mutableStateOf(false) }
    Box {
        Row(Modifier.clip(RoundedCornerShape(8.dp)).clickable(role = Role.Button, onClickLabel = "换一种语言") { isOpen = true }.heightIn(min = 40.dp).padding(horizontal = 6.dp), verticalAlignment = Alignment.CenterVertically) {
            Words(doing.language, style(Voice.Ui, 14f, 500, Use.Accent))
            Icon(Glyph.Down, use = Use.Accent, size = 16.dp)
        }
        DropdownMenu(isOpen, { isOpen = false }) { for (one in Shared.languages) Choice(one, isOn = one == doing.language) { isOpen = false; doing.translate(one) } }
    }
}

/** 自己说要怎么改。 */
@Composable
private fun Wanted(doing: Doing) = Row(Modifier.padding(horizontal = EDGE).padding(bottom = 6.dp), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
    val now = look
    val focus = remember { FocusRequester() }
    LaunchedEffect(doing) { focus.requestFocus() }
    Box(Modifier.weight(1f).heightIn(min = 44.dp).background(now[Use.Sunk], RoundedCornerShape(12.dp)).padding(horizontal = 14.dp, vertical = 10.dp), Alignment.CenterStart) {
        BasicTextField(
            doing.words, { doing.words = it }, Modifier.fillMaxWidth().focusRequester(focus).semantics { contentDescription = "要怎么改" }, textStyle = style(Voice.Ui, 15.5f), maxLines = 4, cursorBrush = SolidColor(now[Use.Accent]),
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send), keyboardActions = KeyboardActions { doing.run() },
        )
    }
    Press("改", doing.words.isNotBlank(), tier = PressTier.Lead) { doing.run() }
}

private val EDGE = 16.dp
