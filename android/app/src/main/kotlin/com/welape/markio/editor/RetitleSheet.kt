package com.welape.markio.editor

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.text.BasicText
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.find.Sweep
import com.welape.markio.library.Retitling
import com.welape.markio.model.Done
import com.welape.markio.side.marked
import kotlinx.coroutines.delay

/** 改一节的标题，指到它的链接一起改。先看得到改哪几处、改成什么，能去掉某一处；改完一步撤得回来。`offer` 是标题在正文里已经改好了，只剩链接。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun RetitleSheet(editor: Editor, heading: Int, offer: Titles.Offer?, close: () -> Unit) = ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.List]) {
    val model = editor.model
    val old = remember { editor.headings.getOrNull(heading)?.text.orEmpty() }
    var name by remember { mutableStateOf(TextFieldValue(old, TextRange(0, old.length))) }
    var plan by remember { mutableStateOf<Retitling?>(null) }
    var leaving by remember { mutableStateOf(emptySet<String>()) }
    val focus = remember { FocusRequester() }
    LaunchedEffect(offer) { if (offer == null) focus.requestFocus() }
    LaunchedEffect(name.text) {
        val clean = name.text.trim()
        plan = null
        if (clean.isEmpty() && offer == null) return@LaunchedEffect
        delay(150)
        // 看的是磁盘上的，手上的先存好。名字没变的时候也看一眼有哪几处会跟着改，先心里有数。
        editor.save()
        if (editor.trouble == null) plan = model.attempt { model.library.run { if (offer == null) retitling(editor.doc, heading, clean) else retitling(editor.doc, offer.was) } }
        leaving = leaving.intersect(plan?.files.orEmpty().flatMap { it.lines }.mapTo(HashSet()) { it.id })
    }
    val links = plan?.files.orEmpty().sumOf { file -> file.lines.count { !it.isHeading && it.id !in leaving } }
    val isReady = plan != null && if (offer != null) links > 0 else name.text.isNotBlank() && name.text.trim() != old
    fun go() {
        val now = plan?.takeIf { isReady } ?: return
        close()
        model.finish {
            editor.save()
            val report = model.library.retitle(now, leaving)
            // 一处都没改成的，那一句还留着。
            if (report.changed.isNotEmpty()) editor.titles.forget()
            model.done = Done(report)
            model.refresh()
        }
    }
    Column(Modifier.padding(horizontal = 22.dp).padding(bottom = 20.dp), Arrangement.spacedBy(10.dp)) {
        SectionTitle(if (offer == null) "改标题" else "链接跟着改")
        if (offer == null) OutlinedTextField(
            name, { name = it }, Modifier.fillMaxWidth().focusRequester(focus).semantics { contentDescription = "新的标题" }, singleLine = true,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done), keyboardActions = KeyboardActions { go() },
        )
        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            Words(if (plan == null) "" else if (links == 0) "没有别处指到这一节" else "$links 处链接跟着改", style(Voice.Ui, 13.5f, use = Use.Ink2), Modifier.weight(1f).semantics { liveRegion = LiveRegionMode.Polite })
            Button(::go, enabled = isReady) { Text("改") }
        }
        LazyColumn(Modifier.weight(1f, fill = false).heightIn(max = 420.dp)) {
            for (file in plan?.files.orEmpty()) {
                val rows = file.lines.filter { !it.isHeading }
                if (rows.isEmpty()) continue
                item(file.path) { Words(file.path, style(Voice.Ui, 13f, 600, Use.Ink2), Modifier.padding(top = 10.dp, bottom = 2.dp)) }
                items(rows, { it.id }) { line ->
                    val isOn = line.id !in leaving
                    Row(
                        Modifier.fillMaxWidth().toggleable(isOn, role = Role.Checkbox) { leaving = if (it) leaving - line.id else leaving + line.id }.semantics(mergeDescendants = true) { contentDescription = "第 ${line.hit.line} 行：${line.hit.text.trim()}" }.heightIn(min = 46.dp),
                        Arrangement.spacedBy(8.dp), Alignment.CenterVertically,
                    ) {
                        Box(Modifier.size(28.dp), Alignment.Center) { Checkbox(isOn, null) }
                        BasicText(marked(Sweep.Line(line.id, line.hit.range, line.hit.text, listOf(line.hit.mark), line.hit), if (isOn) line.new else null, look), Modifier.weight(1f), style(Voice.Ui, 14.5f, use = Use.Ink), maxLines = 2, overflow = TextOverflow.Ellipsis)
                    }
                }
            }
            items(plan?.left.orEmpty(), { "没改 ${it.path}" }) { Words("${it.path}：${it.why}", style(Voice.Ui, 13f, use = Use.Need), Modifier.padding(top = 8.dp), lines = 2) }
        }
    }
}
