package com.welape.markio.docs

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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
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
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.Dp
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
import com.welape.markio.library.DocCard
import com.welape.markio.model.AppModel
import com.welape.markio.model.dailyPathFor
import com.welape.markio.model.openDaily
import com.welape.markio.model.quickNoteDraft
import com.welape.markio.model.saveQuickNoteAsDoc
import java.time.Instant
import java.time.LocalDate
import java.time.YearMonth
import java.time.ZoneId
import java.time.format.DateTimeFormatter

/** 月历弹窗：写过日记的日子标圆点，点哪一天就打开或新建那一天的日记。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MonthlyCalendarSheet(model: AppModel, close: () -> Unit) = ModalBottomSheet(close, containerColor = look[Use.Page]) {
    var ym by remember { mutableStateOf(YearMonth.now()) }
    val today = remember { LocalDate.now() }
    val now = look
    val existingPaths = remember(model.docs) { model.docs.mapTo(HashSet()) { it.path } }

    Column(Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, bottom = 28.dp), Arrangement.spacedBy(12.dp)) {
        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            TextButton({ ym = ym.minusMonths(1) }) { Text("上月") }
            Words("${ym.year} 年 ${ym.monthValue} 月", style(Voice.Heading, 17f, 650, Use.Ink))
            Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                if (ym != YearMonth.from(today)) {
                    TextButton({ ym = YearMonth.from(today) }) { Text("今天") }
                }
                TextButton({ ym = ym.plusMonths(1) }) { Text("下月") }
            }
        }

        val weekdays = listOf("一", "二", "三", "四", "五", "六", "日")
        Row(Modifier.fillMaxWidth()) {
            for (w in weekdays) {
                Box(Modifier.weight(1f), Alignment.Center) {
                    Words(w, style(Voice.Ui, 12.5f, 550, Use.Ink3))
                }
            }
        }

        val firstDay = ym.atDay(1)
        val leadingEmpty = firstDay.dayOfWeek.value - 1
        val totalDays = ym.lengthOfMonth()
        val cells = leadingEmpty + totalDays
        val rows = (cells + 6) / 7

        for (r in 0 until rows) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                for (c in 0 until 7) {
                    val idx = r * 7 + c - leadingEmpty + 1
                    if (idx !in 1..totalDays) {
                        Spacer(Modifier.weight(1f).height(44.dp))
                    } else {
                        val day = ym.atDay(idx)
                        val isToday = day == today
                        val hasNote = model.dailyPathFor(day) in existingPaths
                        Box(
                            Modifier.weight(1f)
                                .height(46.dp)
                                .clip(RoundedCornerShape(8.dp))
                                .background(if (isToday) now[Use.Wash] else now[Use.Page])
                                .clickable(role = Role.Button) {
                                    close()
                                    model.openDaily(day)
                                },
                            Alignment.Center,
                        ) {
                            Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(3.dp)) {
                                Words(
                                    "$idx",
                                    digits(14.5f, if (isToday) Use.WashInk else Use.Ink),
                                )
                                Box(
                                    Modifier.size(5.dp)
                                        .clip(CircleShape)
                                        .background(if (hasNote) now[Use.Accent] else now[Use.Page].copy(alpha = 0f)),
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

/** 从“模板”文件夹挑一个模板新建笔记（展开 `{{title}}`、`{{date}}`、`{{time}}`、`{{weekday}}`、`{{folder}}`、`{{cursor}}`）。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun TemplatePickerSheet(model: AppModel, close: () -> Unit) = ModalBottomSheet(close, containerColor = look[Use.List]) {
    var title by remember { mutableStateOf("") }
    val templates by produceState(emptyList<Pair<DocCard, String>>(), model.docs) {
        val candidates = model.docs.filter {
            it.original == null && (it.path.startsWith("模板/") || it.path.contains("/模板/") || it.path.lowercase().startsWith("templates/"))
        }
        val loaded = ArrayList<Pair<DocCard, String>>()
        for (card in candidates) {
            val raw = model.attempt { model.library.open(card.id, isQuiet = true).text } ?: continue
            loaded += card to raw
        }
        value = loaded
    }

    LazyColumn(Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, bottom = 28.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        item("标题") {
            SectionTitle("从模板新建")
            Spacer(Modifier.height(6.dp))
            OutlinedTextField(
                title,
                { title = it },
                Modifier.fillMaxWidth(),
                singleLine = true,
                placeholder = { Text("笔记题目（留空用“未命名”）") },
            )
        }
        item("空白") {
            TemplateRow("空白笔记", "") {
                close()
                model.newDocWithTemplate(null, title.trim().ifEmpty { "未命名" })
            }
        }
        items(templates, { it.first.id.toString() }) { (card, raw) ->
            Hairline()
            TemplateRow(card.name, card.excerpt) {
                close()
                model.newDocWithTemplate(raw, title.trim().ifEmpty { card.stem })
            }
        }
    }
}

@Composable
private fun TemplateRow(name: String, preview: String, act: () -> Unit) = Column(
    Modifier.fillMaxWidth().clickable(role = Role.Button, onClick = act).padding(vertical = 10.dp),
    Arrangement.spacedBy(3.dp),
) {
    Words(name, style(Voice.Text, 15.5f, 600, Use.Ink))
    if (preview.isNotEmpty()) Words(preview, style(Voice.Ui, 13f, use = Use.Ink3), lines = 1)
}

/** 随手记便笺：关掉再打开字还在，点“存成一篇”才正式落进资料库并清空便笺。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun QuickNoteSheet(model: AppModel, close: () -> Unit) = ModalBottomSheet(close, containerColor = look[Use.Page]) {
    var draft by remember { mutableStateOf(model.quickNoteDraft) }
    Column(Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, bottom = 28.dp), Arrangement.spacedBy(12.dp)) {
        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            SectionTitle("随手记")
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                if (draft.isNotBlank()) {
                    TextButton({
                        draft = ""
                        model.quickNoteDraft = ""
                    }) { Text("清空", color = look[Use.Bad]) }
                }
                Button(
                    onClick = {
                        model.quickNoteDraft = draft
                        close()
                        model.saveQuickNoteAsDoc()
                    },
                    enabled = draft.isNotBlank(),
                ) { Text("存成一篇") }
            }
        }
        OutlinedTextField(
            value = draft,
            onValueChange = {
                draft = it
                model.quickNoteDraft = it
            },
            modifier = Modifier.fillMaxWidth().heightIn(min = 160.dp, max = 320.dp),
            placeholder = { Text("想到什么先记下来…") },
        )
    }
}

/** 书架时间线看法：全部笔记按修改日期分天往下排。 */
fun LazyListScope.shelfTimelineItems(model: AppModel, margin: Dp) {
    val zone = ZoneId.systemDefault()
    val today = LocalDate.now(zone)
    val yesterday = today.minusDays(1)
    val fmt = DateTimeFormatter.ofPattern("yyyy年M月d日")
    val grouped = model.docs
        .filter { it.original == null }
        .sortedByDescending { it.modified }
        .groupBy { Instant.ofEpochMilli(it.modified.toEpochMilli()).atZone(zone).toLocalDate() }

    for ((day, list) in grouped) {
        val label = when (day) {
            today -> "今天"
            yesterday -> "昨天"
            else -> day.format(fmt)
        }
        item("day-$day") {
            Row(
                Modifier.fillMaxWidth().padding(horizontal = margin).padding(top = 22.dp, bottom = 4.dp),
                Arrangement.SpaceBetween,
                Alignment.CenterVertically,
            ) {
                SectionTitle(label)
                Words("${list.size} 篇", digits(12.5f, Use.Ink3))
            }
        }
        itemsIndexed(list, { _, card -> "tl-${card.id}" }) { idx, card ->
            Column(Modifier.padding(horizontal = margin)) {
                if (idx > 0) Hairline()
                DocRow(model, card, showsExcerpt = true)
            }
        }
    }
}
