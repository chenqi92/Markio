package com.welape.markio.editor

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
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
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.docs.Compared
import com.welape.markio.docs.Empty
import com.welape.markio.docs.FoundRow
import com.welape.markio.library.Found
import com.welape.markio.library.OldVersion
import com.welape.markio.model.precise
import com.welape.markio.text.Span

/** 这一篇有哪些小节，谁提到了它。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun SideSheet(editor: Editor, close: () -> Unit) = ModalBottomSheet(close, containerColor = look[Use.List]) {
    val links by produceState(emptyList<Found>()) { value = editor.model.attempt { editor.model.library.backlinks(editor.doc) }.orEmpty() }
    LazyColumn(contentPadding = PaddingValues(start = 22.dp, end = 22.dp, bottom = 28.dp)) {
        if (editor.headings.isNotEmpty()) item { SectionTitle("大纲", Modifier.padding(bottom = 6.dp)) }
        items(editor.headings) { heading ->
            Words(
                heading.text, style(Voice.Ui, 15.5f, if (heading.level == 1) 600 else 400),
                Modifier.fillMaxWidth().clickable { close(); editor.reveal(Span.at(heading.range.start)) }.padding(start = (14 * (heading.level - 1)).dp, top = 11.dp, bottom = 11.dp), lines = 2,
            )
        }
        if (links.isNotEmpty()) item { SectionTitle("谁链接到这里", Modifier.padding(top = 20.dp, bottom = 6.dp)) }
        items(links) { link -> FoundRow(link, side = 0.dp) { close(); editor.model.show(link.card.id, link.range) } }
        item {
            Hairline(Modifier.padding(top = 14.dp))
            Row(Modifier.fillMaxWidth().padding(vertical = 14.dp), Arrangement.SpaceBetween) {
                Words("字数", style(Voice.Ui, 15f, use = Use.Ink2))
                Words("%,d".format(editor.count), digits(15f, Use.Ink))
            }
        }
    }
}

/** 以前存过的样子，挑一个放回来。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun HistorySheet(editor: Editor, close: () -> Unit) = ModalBottomSheet(close, containerColor = look[Use.List]) {
    val versions by produceState<List<OldVersion>?>(null) { value = editor.model.attempt { editor.model.library.history(editor.doc) }.orEmpty() }
    var chosen by remember { mutableStateOf<OldVersion?>(null) }
    val old = chosen
    if (old != null) return@ModalBottomSheet OldPage(old, editor.draft.text, { chosen = null }) { close(); editor.replace(old.text) }
    if (versions?.isEmpty() == true) return@ModalBottomSheet Column(Modifier.heightIn(min = 220.dp, max = 220.dp)) { Empty(Glyph.History, "还没有以前的版本") }
    LazyColumn(contentPadding = PaddingValues(start = 22.dp, end = 22.dp, bottom = 28.dp)) {
        item { SectionTitle("以前的版本", Modifier.padding(bottom = 6.dp)) }
        items(versions.orEmpty(), { it.id }) { version ->
            Row(Modifier.fillMaxWidth().clickable { chosen = version }.padding(vertical = 14.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                Words(version.date.precise(), digits(15.5f, Use.Ink))
                Words("%,d 字".format(version.text.count { !it.isWhitespace() }), digits(13.5f))
            }
        }
    }
}

@Composable
private fun OldPage(old: OldVersion, now: String, back: () -> Unit, putBack: () -> Unit) = Column(Modifier.padding(horizontal = 22.dp)) {
    Row(Modifier.fillMaxWidth().padding(bottom = 10.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
        TextButton(back) { Text("返回") }
        Words(old.date.precise(), digits(14f, Use.Ink2))
        Button(putBack) { Text("放回这一版") }
    }
    SelectionContainer(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState()).padding(bottom = 28.dp)) {
        Compared(old.text, now, Modifier.fillMaxWidth())
    }
}
