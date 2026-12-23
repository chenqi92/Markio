package com.welape.markio.editor

import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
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

/** 写字时浮在键盘上面的一条，常用的不用切键盘。 */
@Composable
internal fun FormatBar(editor: Editor, backdrop: Backdrop, pick: () -> Unit, ink: () -> Unit) {
    var isPicking by remember { mutableStateOf(false) }
    @Composable fun Item(item: FormatItem) = Key(item.glyph, item.name) { editor.press(item.does) }
    Row(
        Modifier.widthIn(max = 720.dp).height(52.dp).glass(backdrop, 26.dp).horizontalScroll(rememberScrollState()).padding(horizontal = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box {
            Key(Glyph.Heading, "标题") { isPicking = true }
            DropdownMenu(isPicking, { isPicking = false }) {
                for (item in FormatItem.headings) Choice(item.name) { isPicking = false; editor.press(item.does) }
            }
        }
        for (item in listOf(FormatItem.strong, FormatItem.emphasis, FormatItem.highlight) + FormatItem.blocks) Item(item)
        Key(Glyph.Image, "图片", act = pick)
        Key(Glyph.Pen, "手写", act = ink)
        for (item in listOf(FormatItem.link, FormatItem.code, FormatItem.strike)) Item(item)
        Key(Glyph.Table, "表格") { editor.press(FormatItem.table) }
        Key(Glyph.Undo, "撤销", editor.canUndo) { editor.undo() }
        Key(Glyph.Redo, "重做", editor.canRedo) { editor.redoStep() }
    }
}

@Composable
private fun Key(glyph: Glyph, name: String, isOn: Boolean = true, act: () -> Unit) = Box(
    Modifier.size(46.dp, 48.dp).clickable(enabled = isOn, role = Role.Button, onClick = act).semantics { contentDescription = name }.alpha(if (isOn) 1f else 0.35f),
    Alignment.Center,
) { Icon(glyph, use = Use.BarInk, size = 23.dp) }

/** 打了 `[[`，接着写的字像哪一篇，点一下就连过去。 */
@Composable
internal fun LinkSuggest(editor: Editor, words: String, backdrop: Backdrop) {
    val cards = remember(words, editor.model.docs) {
        editor.model.docs.asSequence().filter { it.id != editor.doc && it.original == null && it.name.contains(words, ignoreCase = true) }.take(12).toList()
    }
    if (cards.isEmpty()) return
    Row(
        Modifier.widthIn(max = 720.dp).height(44.dp).glass(backdrop, 22.dp).horizontalScroll(rememberScrollState()).padding(horizontal = 6.dp),
        Arrangement.spacedBy(2.dp), Alignment.CenterVertically,
    ) {
        for (card in cards) Box(Modifier.height(44.dp).clickable(role = Role.Button) { editor.link(card) }.padding(horizontal = 14.dp), Alignment.Center) {
            Words(card.name, style(Voice.Ui, 15f, 500, Use.BarInk), Modifier.widthIn(max = 220.dp))
        }
    }
}
