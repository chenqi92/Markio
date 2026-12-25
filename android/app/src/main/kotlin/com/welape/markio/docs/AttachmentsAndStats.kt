package com.welape.markio.docs

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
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
import com.welape.markio.editor.Editor
import com.welape.markio.library.AttachmentUsage
import com.welape.markio.library.DocID
import com.welape.markio.library.MonthlyWriting
import com.welape.markio.library.PlaceID
import com.welape.markio.library.TextStats
import com.welape.markio.model.AppModel
import com.welape.markio.places.glyph

/** 六种文档标记颜色（严禁任何紫色/靛色）。 */
val DOC_COLORS: List<Pair<String, Pair<String, Color>>> = listOf(
    "red" to ("朱砂" to Color(0xFFD9534F)),
    "orange" to ("琥珀" to Color(0xFFE07A2F)),
    "amber" to ("藤黄" to Color(0xFFC89B2B)),
    "green" to ("松绿" to Color(0xFF3E8E5A)),
    "teal" to ("青瓷" to Color(0xFF2B8A8A)),
    "blue" to ("石青" to Color(0xFF3672B8)),
)

fun docColorOf(code: String?): Color? =
    code?.trim()?.lowercase()?.let { key -> DOC_COLORS.firstOrNull { it.first == key }?.second?.second }

@Composable
fun DocColorDot(colorCode: String?, modifier: Modifier = Modifier) {
    val c = docColorOf(colorCode) ?: return
    Box(modifier.size(8.dp).clip(CircleShape).background(c))
}

/** 盘点一个来源里的全部附件（连同正开着的未落盘草稿一起核对），找出孤儿附件并可一键送进回收站。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AttachmentsSheet(model: AppModel, placeId: PlaceID, close: () -> Unit) = ModalBottomSheet(close, containerColor = look[Use.Page]) {
    var filterIdx by remember { mutableIntStateOf(0) }
    var turn by remember { mutableIntStateOf(0) }
    var confirmingClean by remember { mutableStateOf(false) }

    val usages by produceState(emptyList<AttachmentUsage>(), placeId, model.docs, turn) {
        val openDrafts = model.keeping.open.filterIsInstance<Editor>().associate { it.doc to it.draft.text }
        value = model.attempt { model.library.attachments(placeId, openDrafts) }.orEmpty()
    }

    val unused = remember(usages) { usages.filter { it.isUnused } }
    val shown = if (filterIdx == 1) unused else usages
    val placeName = model.placeOf(placeId)?.name ?: "来源"
    val isWritable = model.isWritable(placeId)

    Column(Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, bottom = 28.dp), Arrangement.spacedBy(10.dp)) {
        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            SectionTitle("$placeName · 附件（${usages.size}）")
            if (isWritable && unused.isNotEmpty()) {
                TextButton({ confirmingClean = true }) {
                    Text("清理没用到的（${unused.size}）", color = look[Use.Bad])
                }
            }
        }
        SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
            val tabs = listOf("全部 (${usages.size})", "没用到 (${unused.size})")
            tabs.forEachIndexed { idx, label ->
                SegmentedButton(
                    selected = filterIdx == idx,
                    onClick = { filterIdx = idx },
                    shape = SegmentedButtonDefaults.itemShape(idx, tabs.size),
                ) { Text(label) }
            }
        }
        if (shown.isEmpty()) {
            Box(Modifier.fillMaxWidth().height(160.dp), Alignment.Center) {
                Words(if (filterIdx == 1) "没有孤儿附件" else "还没有附件", style(Voice.Ui, 14.5f, use = Use.Ink3))
            }
        } else {
            LazyColumn(Modifier.fillMaxWidth().heightIn(max = 380.dp)) {
                items(shown, { it.path }) { item ->
                    Row(
                        Modifier.fillMaxWidth().padding(vertical = 10.dp),
                        Arrangement.spacedBy(10.dp),
                        Alignment.CenterVertically,
                    ) {
                        Icon(if (item.isPicture) Glyph.Image else Glyph.Paperclip, use = Use.Ink2, size = 19.dp)
                        Column(Modifier.weight(1f), Arrangement.spacedBy(2.dp)) {
                            Words(item.path, style(Voice.Ui, 14f, 500, Use.Ink), lines = 2)
                            val refText = if (item.isUnused) "没有哪篇用到" else "被 ${item.usedBy.size} 篇引用"
                            Words("${formatBytes(item.size)} · $refText", style(Voice.Ui, 12.5f, use = if (item.isUnused) Use.Need else Use.Ink3))
                        }
                        if (isWritable && item.isUnused) {
                            TextButton({
                                model.act {
                                    model.library.trash(item.path, placeId)
                                    model.refresh()
                                    turn++
                                }
                            }) { Text("回收站", color = look[Use.Bad]) }
                        }
                    }
                    Hairline()
                }
            }
        }
    }

    if (confirmingClean) {
        val totalBytes = unused.sumOf { it.size }
        AlertDialog(
            onDismissRequest = { confirmingClean = false },
            confirmButton = {
                TextButton({
                    confirmingClean = false
                    val targets = unused.map { it.path }
                    model.act {
                        for (p in targets) model.library.trash(p, placeId)
                        model.refresh()
                        turn++
                    }
                }) { Text("移入回收站", color = look[Use.Bad]) }
            },
            dismissButton = { TextButton({ confirmingClean = false }) { Text("取消") } },
            title = { Text("移入回收站？") },
            text = { Text("将把 ${unused.size} 个未被引用的附件（共 ${formatBytes(totalBytes)}）移进回收站，需要时仍可还原。") },
        )
    }
}

private fun formatBytes(bytes: Long): String = when {
    bytes < 1024 -> "${bytes} B"
    bytes < 1024 * 1024 -> "%.1f KB".format(bytes / 1024.0)
    else -> "%.1f MB".format(bytes / (1024.0 * 1024.0))
}

/** 点底栏或侧栏字数弹出的单篇/选区字数与阅读耗时卡片。 */
@Composable
fun DocStatsDialog(editor: Editor, close: () -> Unit) {
    val text = editor.draft.text
    val sel = editor.selection
    val whole = remember(text) { TextStats.of(text) }
    val picked = remember(text, sel) {
        if (!sel.isEmpty && sel.end <= text.length) TextStats.of(text.substring(sel.start, sel.end)) else null
    }

    AlertDialog(
        onDismissRequest = close,
        confirmButton = { TextButton(close) { Text("好") } },
        title = { Text(editor.card.name) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                StatsGrid("整篇", whole)
                if (picked != null) {
                    Hairline()
                    StatsGrid("选中文字", picked)
                }
            }
        },
    )
}

@Composable
private fun StatsGrid(heading: String, stats: TextStats) = Column(verticalArrangement = Arrangement.spacedBy(5.dp)) {
    Words(heading, style(Voice.Ui, 12.5f, 650, Use.Ink2))
    StatLine("字与词", "%,d".format(stats.words))
    StatLine("非空白字符", "%,d".format(stats.characters))
    StatLine("段落", "%,d".format(stats.paragraphs))
    StatLine("标点与符号", "%,d".format(stats.punctuation))
    StatLine("读完大约", if (stats.readingMinutes == 0) "不到 1 分钟" else "${stats.readingMinutes} 分钟")
}

@Composable
private fun StatLine(label: String, value: String) = Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween) {
    Words(label, style(Voice.Ui, 14f, use = Use.Ink2))
    Words(value, digits(14f, Use.Ink))
}

/** 整个资料库每月写字统计：原生 Compose Canvas 柱状图（严禁用第三方图表包与任何紫色）。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun LibraryStatsSheet(model: AppModel, close: () -> Unit) = ModalBottomSheet(close, containerColor = look[Use.Page]) {
    val months by produceState(emptyList<MonthlyWriting>(), model.docs) {
        value = model.attempt { model.library.monthlyWritingStats() }.orEmpty()
    }
    val totalWords = remember(model.docs) { model.docs.filter { it.original == null }.sumOf { it.words } }
    val totalDocs = remember(model.docs) { model.docs.count { it.original == null } }
    val now = look

    Column(Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, bottom = 30.dp), Arrangement.spacedBy(14.dp)) {
        SectionTitle("写作统计")
        Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(12.dp)) {
            SummaryBox("笔记总数", "%,d 篇".format(totalDocs), Modifier.weight(1f))
            SummaryBox("累计字数", "%,d 字".format(totalWords), Modifier.weight(1f))
        }
        val recent = months.takeLast(12)
        if (recent.isNotEmpty()) {
            val maxWords = recent.maxOf { it.words }.coerceAtLeast(1)
            val barColor = now[Use.Accent]
            val trackColor = now[Use.Sunk]
            Column(
                Modifier.fillMaxWidth()
                    .clip(RoundedCornerShape(10.dp))
                    .background(now[Use.List])
                    .border(1.dp, now[Use.Line], RoundedCornerShape(10.dp))
                    .padding(14.dp),
                Arrangement.spacedBy(8.dp),
            ) {
                Canvas(Modifier.fillMaxWidth().height(130.dp)) {
                    val count = recent.size
                    val slotW = size.width / count
                    val barW = (slotW * 0.56f).coerceIn(8f, 34f)
                    val radius = CornerRadius(4.dp.toPx(), 4.dp.toPx())
                    recent.forEachIndexed { idx, item ->
                        val x = idx * slotW + (slotW - barW) / 2f
                        drawRoundRect(trackColor, Offset(x, 0f), Size(barW, size.height), radius)
                        val ratio = (item.words.toFloat() / maxWords).coerceIn(0.04f, 1f)
                        val h = size.height * ratio
                        drawRoundRect(barColor, Offset(x, size.height - h), Size(barW, h), radius)
                    }
                }
                Row(Modifier.fillMaxWidth()) {
                    for (m in recent) {
                        Box(Modifier.weight(1f), Alignment.Center) {
                            Words(m.month.takeLast(2), digits(11f, Use.Ink3))
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun SummaryBox(title: String, value: String, modifier: Modifier) {
    val now = look
    Column(
        modifier
            .clip(RoundedCornerShape(9.dp))
            .background(now[Use.Sunk])
            .padding(horizontal = 14.dp, vertical = 12.dp),
        Arrangement.spacedBy(4.dp),
    ) {
        Words(title, style(Voice.Ui, 12.5f, use = Use.Ink2))
        Words(value, digits(18f, Use.Ink))
    }
}

/** 跨来源搬移文档（先写好正文和附件并校验字节一致，再把原件移入回收站）。 */
@Composable
fun CrossPlaceMoveDialog(model: AppModel, docIds: List<DocID>, close: () -> Unit) {
    val sourcePlaces = remember(docIds, model.docs) { docIds.mapNotNull { model.find(it)?.place }.toSet() }
    val targets = remember(model.writable, sourcePlaces) {
        model.writable.filter { sourcePlaces.size > 1 || it.id !in sourcePlaces }
    }
    var selectedPlace by remember(targets) { mutableStateOf(targets.firstOrNull()?.id) }
    var targetFolder by remember { mutableStateOf("") }

    AlertDialog(
        onDismissRequest = close,
        confirmButton = {
            Button(
                onClick = {
                    val dest = selectedPlace ?: return@Button
                    val folder = targetFolder.trim().trim('/')
                    close()
                    model.run {
                        model.keeping.saveAll()
                        var lastMovedId: DocID? = null
                        for (id in docIds) {
                            val card = model.find(id)
                            if (card != null && card.place != dest) {
                                lastMovedId = model.library.moveAcrossPlaces(id, dest, folder).id
                            }
                        }
                        if (docIds.size == 1 && lastMovedId != null) model.show(lastMovedId)
                        model.said = "已移到「${model.placeOf(dest)?.name.orEmpty()}」"
                    }
                },
                enabled = selectedPlace != null,
            ) { Text("搬过去") }
        },
        dismissButton = { TextButton(close) { Text("取消") } },
        title = { Text(if (docIds.size == 1) "移到别的来源" else "把这 ${docIds.size} 篇移到别的来源") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                for (place in targets) {
                    val isOn = place.id == selectedPlace
                    Row(
                        Modifier.fillMaxWidth()
                            .clip(RoundedCornerShape(8.dp))
                            .background(if (isOn) look[Use.Wash] else look[Use.Sunk])
                            .clickable { selectedPlace = place.id }
                            .padding(horizontal = 12.dp, vertical = 10.dp),
                        Arrangement.spacedBy(10.dp),
                        Alignment.CenterVertically,
                    ) {
                        Icon(place.glyph, use = if (isOn) Use.WashInk else Use.Ink2, size = 19.dp)
                        Words(place.name, style(Voice.Ui, 14.5f, 550, if (isOn) Use.WashInk else Use.Ink))
                    }
                }
                Spacer(Modifier.width(4.dp))
                OutlinedTextField(
                    targetFolder,
                    { targetFolder = it },
                    Modifier.fillMaxWidth(),
                    singleLine = true,
                    placeholder = { Text("目标文件夹（留空放最外层）") },
                )
            }
        },
    )
}
