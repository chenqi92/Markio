package com.welape.markio.editor

import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Backdrop
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.glass
import com.welape.markio.design.style
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Split
import com.welape.markio.text.CaretAction

/** 写字时浮在键盘上面的一条，常用的不用切键盘。 */
@Composable
internal fun FormatBar(editor: Editor, backdrop: Backdrop, pick: () -> Unit, ink: () -> Unit, line: () -> Unit) {
    if (editor.isTyping) return CodeBar(editor, backdrop, line)
    var isPicking by remember { mutableStateOf(false) }
    @Composable fun Item(item: FormatItem) = Key(item.glyph, item.name) { editor.choosing.take(item) }
    Row(
        Modifier.widthIn(max = 720.dp).height(52.dp).glass(backdrop, 26.dp).horizontalScroll(rememberScrollState()).padding(horizontal = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Tasks(editor)
        Box {
            Key(Glyph.Heading, "标题") { isPicking = true }
            DropdownMenu(isPicking, { isPicking = false }) {
                for (item in FormatItem.headings) Choice(item.name) { isPicking = false; editor.choosing.take(item) }
            }
        }
        for (item in listOf(FormatItem.strong, FormatItem.emphasis, FormatItem.highlight) + FormatItem.blocks) Item(item)
        // 单独打开的文件旁边放不了东西。
        if (!editor.card.isLoose) {
            Key(Glyph.Image, "图片", act = pick)
            Key(Glyph.Pen, "手写", act = ink)
        }
        for (item in listOf(FormatItem.link, FormatItem.code, FormatItem.strike)) Item(item)
        for (item in FormatItem.inserts) Item(item)
        Key(Glyph.Undo, "撤销", editor.canUndo) { editor.undo() }
        Key(Glyph.Redo, "重做", editor.canRedo) { editor.redoStep() }
    }
}

/** 写源码时的一条：缩进、行、查找、跳行、编码。Markdown 的几样格式接在后面。 */
@Composable
private fun CodeBar(editor: Editor, backdrop: Backdrop, line: () -> Unit) {
    var open by remember { mutableStateOf("") }
    val close = { open = "" }
    Row(
        Modifier.widthIn(max = 720.dp).height(52.dp).glass(backdrop, 26.dp).horizontalScroll(rememberScrollState()).padding(horizontal = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        @Composable fun Word(text: String, name: String, act: () -> Unit) = Box(Modifier.height(48.dp).clickable(role = Role.Button, onClick = act).semantics { contentDescription = name }.padding(horizontal = 11.dp), Alignment.Center) {
            Words(text, style(Voice.Ui, 15f, 550, Use.BarInk))
        }
        Tasks(editor)
        Key(Glyph.Undo, "撤销", editor.canUndo) { editor.undo() }
        Key(Glyph.Redo, "重做", editor.canRedo) { editor.redoStep() }
        Key(Glyph.Indent, "缩进") { editor.code?.act(CaretAction.Tab) }
        Key(Glyph.Outdent, "少缩进") { editor.code?.act(CaretAction.BackTab) }
        Box {
            Word("行", "行") { open = "行" }
            DropdownMenu(open == "行", close) { LineChoices(editor, close) }
        }
        Key(Glyph.Search, "查找") { editor.finding.open(isReplacing = false) }
        Word("${editor.caret.line}:${editor.caret.column}", "跳到第几行", line)
        Box {
            Word(editor.coding.encoding.title, "编码和换行") { open = "编码" }
            DropdownMenu(open == "编码", close) { EncodingChoices(editor, close); Split(); NewlineChoices(editor, close) }
        }
        if (editor.modes.size > 1) for (item in listOf(FormatItem.strong, FormatItem.highlight) + FormatItem.blocks + FormatItem.link) Key(item.glyph, item.name) { editor.press(item.does) }
    }
}

/** 替人改这一段。没选好模型就没有这一颗。 */
@Composable
private fun Tasks(editor: Editor) {
    val aide = editor.model.aide
    if (!aide.isReady) return
    var isOpen by remember { mutableStateOf(false) }
    Box {
        Key(Glyph.Chat, "改写、翻译、总结") { isOpen = true }
        DropdownMenu(isOpen, { isOpen = false }) { for (task in aide.tasks(editor)) Choice(task.name) { isOpen = false; aide.start(task, editor) } }
    }
}

@Composable
private fun Key(glyph: Glyph, name: String, isOn: Boolean = true, act: () -> Unit) = Box(
    Modifier.size(46.dp, 48.dp).clickable(enabled = isOn, role = Role.Button, onClick = act).semantics { contentDescription = name }.alpha(if (isOn) 1f else 0.35f),
    Alignment.Center,
) { Icon(glyph, use = Use.BarInk, size = 23.dp) }
