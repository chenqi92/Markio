package com.welape.markio.aide

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import com.welape.markio.ai.About
import com.welape.markio.ai.Chats
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.docs.SearchField
import com.welape.markio.find.Tool
import com.welape.markio.model.AppModel
import com.welape.markio.model.isPicture
import com.welape.markio.model.short
import com.welape.markio.shell.Choice
import com.welape.markio.shell.NameDialog
import com.welape.markio.shell.Split
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext

/** 整个应用只有一份的几样：头一次发之前问一句，挑模型，挑要对一段字做什么。 */
@Composable
fun AideSheets(model: AppModel) {
    val aide = model.aide
    aide.consent?.let { asked ->
        AlertDialog(
            { asked.say(false) }, { TextButton({ asked.say(true) }) { Text("发") } }, dismissButton = { TextButton({ asked.say(false) }) { Text("取消") } },
            title = { Text("发到 ${asked.host}？") }, text = { Text("选中的字和你问到的笔记会发到 ${asked.host}") },
        )
    }
    if (aide.isChoosing) ModelSheet(aide) { aide.isChoosing = false }
    aide.picking?.let { TaskSheet(aide, it) }
}

/** 对选中的字能做的几件。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun TaskSheet(aide: Aide, picking: Aide.Picking) = ModalBottomSheet({ aide.picking = null }, containerColor = look[Use.List]) {
    LazyColumn(contentPadding = PaddingValues(bottom = 28.dp)) {
        items(aide.tasks(picking.editor), { it.id }) { task ->
            Row(Modifier.fillMaxWidth().clickable(role = Role.Button) { aide.start(task, picking.editor, picking.select) }.heightIn(min = 50.dp).padding(horizontal = 24.dp), verticalAlignment = Alignment.CenterVertically) {
                Words(task.name, style(Voice.Ui, 16f, 450))
            }
        }
    }
}

/** 以前的对话：找、改名、存成一篇、删掉。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ChatsSheet(aide: Aide) = ModalBottomSheet({ aide.isListing = false }, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.List]) {
    var words by remember { mutableStateOf("") }
    // 改了名、删了，再列一遍。
    var turn by remember { mutableIntStateOf(0) }
    val all by produceState<List<Chats.Entry>?>(null, words, turn, aide.chat) {
        if (words.isNotEmpty()) delay(120)
        value = aide.attempt { aide.assistant.chats.list(words) }.orEmpty()
    }
    var renaming by remember { mutableStateOf<Chats.Entry?>(null) }
    var removing by remember { mutableStateOf<Chats.Entry?>(null) }
    SearchField(words, "找以前的对话", isEager = false) { words = it }
    LazyColumn(Modifier.heightIn(min = 260.dp), contentPadding = PaddingValues(bottom = 28.dp)) {
        if (all?.isEmpty() == true) item("没有") { Words(if (words.isBlank()) "还没有以前的对话" else "没有找到“${words.trim()}”", style(Voice.Ui, 15f, use = Use.Ink2), Modifier.padding(24.dp)) }
        items(all.orEmpty(), { it.id.toString() }) { one ->
            var isOpen by remember { mutableStateOf(false) }
            Row(Modifier.fillMaxWidth().clickable(role = Role.Button) { aide.open(one.id) }.padding(start = 24.dp, end = 10.dp).heightIn(min = 58.dp), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f), Arrangement.spacedBy(3.dp)) {
                    Words(one.name, style(Voice.Ui, 15.5f, if (one.id == aide.chat.id) 650 else 500))
                    if (one.spot.isNotEmpty()) Words(one.spot, style(Voice.Ui, 13.5f, use = Use.Ink2))
                    Words("${one.changed.short()}，${one.count} 句", digits(12.5f))
                }
                Box {
                    Tool(Glyph.More, "更多") { isOpen = true }
                    DropdownMenu(isOpen, { isOpen = false }) {
                        Choice("改名…") { isOpen = false; renaming = one }
                        Choice("存成一篇") { isOpen = false; aide.saveChat(one.id) }
                        Split()
                        Choice("删掉…", use = Use.Bad) { isOpen = false; removing = one }
                    }
                }
            }
        }
    }
    renaming?.let { one -> NameDialog("改名", one.name, { renaming = null }) { aide.rename(one.id, it) { turn++ } } }
    removing?.let { one ->
        AlertDialog(
            { removing = null }, { TextButton({ removing = null; aide.remove(one.id) { turn++ } }) { Text("删掉", color = look[Use.Bad]) } }, dismissButton = { TextButton({ removing = null }) { Text("取消") } },
            title = { Text("删掉“${one.name}”？") }, text = { Text("删了就找不回来") },
        )
    }
}

/** 挑要带着什么去问：开着的几篇、整个库、某个文件夹、某个标签、几个文件。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun AboutSheet(model: AppModel) = ModalBottomSheet({ model.aide.isAdding = false }, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.List]) {
    val aide = model.aide
    var words by remember { mutableStateOf("") }
    class Offer(val glyph: Glyph, val about: About, val note: String = "")
    val docs = model.docs
    val offers by produceState<Pair<List<Offer>, List<Offer>>?>(null, words, docs, model.tags) {
        if (words.isNotEmpty()) delay(100)
        val asked = words.trim()
        val (tags, places) = model.tags to model.places
        value = withContext(Dispatchers.Default) {
            fun fits(name: String) = asked.isEmpty() || name.contains(asked, ignoreCase = true)
            val folders = docs.asSequence().filter { !it.isPicture && it.folder.isNotEmpty() }.flatMap { card -> generateSequence(card.folder) { it.substringBeforeLast('/', "").ifEmpty { null } }.map { card.place to it } }.distinct()
            fun name(place: java.util.UUID) = places.firstOrNull { it.id == place }?.name.orEmpty()
            val wide = (if (places.size > 1) places.filter { fits(it.name) }.map { Offer(Glyph.Drive, About.Folder(it.id, "", it.name)) } else emptyList()) +
                folders.filter { fits(it.second.substringAfterLast('/')) }.sortedBy { it.second }.take(MOST).map { (place, path) -> Offer(Glyph.Folder, About.Folder(place, path, path.substringAfterLast('/')), if ('/' in path) path.substringBeforeLast('/') else if (places.size > 1) name(place) else "") } +
                tags.asSequence().filter { fits(it.name) }.take(MOST).map { Offer(Glyph.Tag, About.Tag(it.name)) }
            val some = docs.asSequence().filter { !it.isPicture && it.original == null && fits(it.name) }.sortedByDescending { it.opened ?: it.modified }.take(if (asked.isEmpty()) FEW else MOST).map { Offer(Glyph.Doc, About.Doc(it.id, it.name), it.folder) }
            wide to some.toList()
        }
    }
    fun carry(one: About) { aide.carry(one); aide.isAdding = false }
    SearchField(words, "文件夹、标签、文件", isEager = false) { words = it }
    LazyColumn(Modifier.heightIn(min = 320.dp), contentPadding = PaddingValues(bottom = 28.dp)) {
        if (words.isBlank()) {
            item("整个库") { Row(Glyph.Shelf, "整个库", "", About.All in aide.about) { carry(About.All) } }
            if (aide.tabs.size > 1) item("开着的") { Row(Glyph.Doc, "开着的 ${aide.tabs.size} 篇", "", false) { aide.carryTabs(); aide.isAdding = false } }
        }
        val (wide, some) = offers ?: return@LazyColumn
        if (some.isNotEmpty() && words.isBlank()) item("线") { Hairline(Modifier.padding(horizontal = 24.dp, vertical = 6.dp)) }
        items(some) { Row(it.glyph, it.about.name, it.note, it.about in aide.about) { carry(it.about) } }
        if (wide.isNotEmpty()) item("线二") { Hairline(Modifier.padding(horizontal = 24.dp, vertical = 6.dp)) }
        items(wide) { Row(it.glyph, if (it.about is About.Tag) "#${it.about.name}" else it.about.name, it.note, it.about in aide.about) { carry(it.about) } }
    }
}

@Composable
private fun Row(glyph: Glyph, name: String, note: String, isOn: Boolean, act: () -> Unit) = Row(
    Modifier.fillMaxWidth().clickable(role = Role.Button, onClick = act).heightIn(min = 50.dp).padding(horizontal = 24.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically,
) {
    Icon(glyph, use = Use.Ink3, size = 21.dp)
    Words(name, style(Voice.Ui, 15.5f), Modifier.weight(1f))
    if (note.isNotEmpty()) Words(note, style(Voice.Ui, 13f, use = Use.Ink3), Modifier.weight(0.5f, fill = false), keepsTail = true)
    if (isOn) Icon(Glyph.Check, use = Use.Accent, size = 20.dp)
}

private const val MOST = 40
private const val FEW = 12
