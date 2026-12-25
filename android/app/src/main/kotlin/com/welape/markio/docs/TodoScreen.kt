package com.welape.markio.docs

import android.Manifest
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.pointerHover
import com.welape.markio.design.style
import com.welape.markio.library.SaveResult
import com.welape.markio.library.Todo
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Spot
import com.welape.markio.platform.TodoReminderScheduler
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Screen
import com.welape.markio.shell.Split
import com.welape.markio.text.CalendarDay
import com.welape.markio.text.Span
import com.welape.markio.text.TaskDates
import com.welape.markio.text.Templates
import java.time.LocalDate
import java.time.LocalDateTime
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** 所有文档里没做完的事，可按日子（过了/今天/以后/没定日子）或按笔记分组。 */
@Composable
fun TodoScreen(model: AppModel) = Screen("待办") { room -> TodoList(model, room) }

private data class DatedTodo(
    val todo: Todo,
    val parsed: TaskDates.Parsed,
    val bucket: TaskDates.Bucket,
)

/** 手机上一整页，平板上在侧栏里：点一下打勾画线，1.6 秒内再点一下即撤回，不弹撤销横幅；离开时立即落盘。 */
@Composable
internal fun TodoList(model: AppModel, room: PaddingValues, isSide: Boolean = false) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var todos by remember { mutableStateOf<List<Todo>?>(null) }
    var turn by remember { mutableIntStateOf(0) }
    var ticked by remember { mutableStateOf(emptyMap<String, Todo>()) }
    var groupByDate by rememberSaveable { mutableStateOf(false) }
    var customDating by remember { mutableStateOf<DatedTodo?>(null) }
    val pending = remember { HashMap<String, Job>() }

    var pendingAlarm by remember { mutableStateOf<(() -> Unit)?>(null) }
    val notifPermLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (granted) pendingAlarm?.invoke()
        pendingAlarm = null
    }

    LaunchedEffect(model.docs, turn) {
        val now = model.attempt { model.library.todos() } ?: todos.orEmpty()
        todos = now
        ticked = ticked.filterKeys { key -> now.any { it.key == key } }
    }

    DisposableEffect(Unit) {
        onDispose {
            val remaining = ticked.values.toList()
            for (job in pending.values) job.cancel()
            pending.clear()
            if (remaining.isNotEmpty()) {
                model.finish {
                    for (todo in remaining) finish(model, todo)
                }
            }
        }
    }

    fun toggleTick(todo: Todo) {
        val key = todo.key
        val existing = pending.remove(key)
        if (existing != null) {
            existing.cancel()
            ticked = ticked - key
            return
        }
        ticked = ticked + (key to todo)
        pending[key] = scope.launch {
            delay(UNDO_WINDOW_MS)
            pending.remove(key)
            if (key !in ticked) return@launch
            model.act {
                var isDone = false
                try {
                    isDone = finish(model, todo)
                } finally {
                    ticked = ticked - key
                }
                if (isDone) turn++
            }
        }
    }

    fun applyTodoDate(todo: Todo, day: CalendarDay?, atHHmm: String?) {
        model.act {
            if (updateTodoDateOnDisk(model, todo, day, atHHmm)) {
                turn++
                if (day != null && !atHHmm.isNullOrEmpty()) {
                    val scheduleWork = {
                        TodoReminderScheduler.schedule(context, todo.card.id, todo.mark, TaskDates.parse(todo.text).show, day, atHHmm)
                    }
                    // 只有在用户第一次设带钟点提醒时才请求系统通知权限。
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU && !TodoReminderScheduler.hasNotificationPermission(context)) {
                        pendingAlarm = scheduleWork
                        notifPermLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                    } else {
                        scheduleWork()
                    }
                }
            }
        }
    }

    Box(Modifier.fillMaxSize()) {
        if (todos?.isEmpty() == true) Empty(Glyph.Check, "没有没做完的事")
        todos?.takeIf { it.isNotEmpty() }?.let { all ->
            val nowDt = LocalDateTime.now()
            val moment = Templates.Moment(nowDt.year, nowDt.monthValue, nowDt.dayOfMonth, nowDt.hour, nowDt.minute, nowDt.second)
            val datedList = remember(all, nowDt.toLocalDate()) {
                all.map { t ->
                    val parsed = TaskDates.parse(t.text)
                    DatedTodo(t, parsed, TaskDates.group(parsed.day, parsed.at, moment))
                }
            }
            val hasAnyDated = remember(datedList) { datedList.any { it.parsed.day != null } }

            LazyColumn(Modifier.fillMaxSize(), contentPadding = room) {
                if (hasAnyDated || groupByDate) {
                    item("分组切换") {
                        SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 6.dp)) {
                            SegmentedButton(
                                selected = !groupByDate,
                                onClick = { groupByDate = false },
                                shape = SegmentedButtonDefaults.itemShape(0, 2),
                            ) { Text("按笔记") }
                            SegmentedButton(
                                selected = groupByDate,
                                onClick = { groupByDate = true },
                                shape = SegmentedButtonDefaults.itemShape(1, 2),
                            ) { Text("按日子") }
                        }
                    }
                }

                if (groupByDate) {
                    val order = listOf(
                        TaskDates.Bucket.Overdue to "过了",
                        TaskDates.Bucket.Today to "今天",
                        TaskDates.Bucket.Upcoming to "以后",
                        TaskDates.Bucket.Undated to "没定日子",
                    )
                    for ((bucket, title) in order) {
                        val itemsInBucket = datedList.filter { it.bucket == bucket }
                        if (itemsInBucket.isEmpty()) continue
                        item("bucket-${bucket.code}") {
                            Words(
                                "$title（${itemsInBucket.size}）",
                                style(Voice.Ui, 13f, 600, if (bucket == TaskDates.Bucket.Overdue) Use.Bad else Use.Ink2),
                                Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, top = 16.dp, bottom = 4.dp).semantics { heading() },
                            )
                        }
                        itemsIndexed(itemsInBucket, { _, d -> "d-${d.todo.key}" }) { at, d ->
                            if (at > 0) Hairline(Modifier.padding(start = 56.dp, end = 20.dp))
                            TodoRow(
                                item = d,
                                isDone = d.todo.key in ticked,
                                isFree = model.isWritable(d.todo.card.place),
                                showsDocName = true,
                                toggle = { toggleTick(d.todo) },
                                onSetDate = { day, hhmm -> applyTodoDate(d.todo, day, hhmm) },
                                onCustomDate = { customDating = d },
                            ) {
                                model.show(d.todo.card.id, Spot.Words(Span.at(d.todo.mark), isLit = true), isPassing = isSide)
                            }
                        }
                    }
                } else {
                    for ((card, own) in datedList.groupBy { it.todo.card }) {
                        item("${card.id}") {
                            Words(card.name, style(Voice.Ui, 13f, 550, Use.Ink2), Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, top = 16.dp, bottom = 4.dp).semantics { heading() })
                        }
                        itemsIndexed(own, { _, d -> d.todo.key }) { at, d ->
                            if (at > 0) Hairline(Modifier.padding(start = 56.dp, end = 20.dp))
                            TodoRow(
                                item = d,
                                isDone = d.todo.key in ticked,
                                isFree = model.isWritable(card.place),
                                showsDocName = false,
                                toggle = { toggleTick(d.todo) },
                                onSetDate = { day, hhmm -> applyTodoDate(d.todo, day, hhmm) },
                                onCustomDate = { customDating = d },
                            ) {
                                model.show(card.id, Spot.Words(Span.at(d.todo.mark), isLit = true), isPassing = isSide)
                            }
                        }
                    }
                }
            }
        }
    }

    customDating?.let { target ->
        CustomTodoDateDialog(
            initialDay = target.parsed.day?.formatted ?: LocalDate.now().toString(),
            initialAt = target.parsed.at.orEmpty(),
            onSave = { day, at ->
                customDating = null
                applyTodoDate(target.todo, day, at)
            },
            close = { customDating = null },
        )
    }
}

/** 1.6 秒内再点一次可撤回。 */
private const val UNDO_WINDOW_MS = 1_600L
private val Todo.key get() = "${card.id}#$mark"

@Composable
private fun TodoRow(
    item: DatedTodo,
    isDone: Boolean,
    isFree: Boolean,
    showsDocName: Boolean,
    toggle: () -> Unit,
    onSetDate: (CalendarDay?, String?) -> Unit,
    onCustomDate: () -> Unit,
    open: () -> Unit,
) {
    val now = look
    val todo = item.todo
    val parsed = item.parsed
    var dateMenu by remember { mutableStateOf(false) }

    Row(
        Modifier.fillMaxWidth()
            .pointerHover(now[Use.Wash].copy(alpha = 0.45f), RoundedCornerShape(0.dp))
            .padding(start = 8.dp, end = 16.dp),
        verticalAlignment = Alignment.Top,
    ) {
        Box(
            Modifier.size(48.dp)
                .toggleable(isDone, isFree, Role.Checkbox) { toggle() }
                .semantics { contentDescription = if (isDone) "点一下撤回：${parsed.show}" else "做完了：${parsed.show}" },
            Alignment.Center,
        ) {
            val shape = RoundedCornerShape(now.skin.shape.radius.coerceAtMost(5.dp))
            if (isDone) Box(Modifier.size(20.dp).background(now[Use.Accent], shape), Alignment.Center) { Icon(Glyph.Check, use = Use.OnAccent, size = 18.dp) }
            else Box(Modifier.size(20.dp).border(1.6.dp, now[if (isFree) Use.Edge else Use.Line], shape))
        }
        Column(Modifier.weight(1f).clickable(onClick = open).padding(vertical = 12.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
            val displayWords = parsed.show.ifEmpty { todo.text }
            val words = style(Voice.Text, now.skin.type.rowSize, use = if (isDone) Use.Ink3 else Use.Ink)
            Words(displayWords, if (isDone) words.copy(textDecoration = TextDecoration.LineThrough) else words, lines = 4)
            if (showsDocName) {
                Words(todo.card.name, style(Voice.Ui, 12f, use = Use.Ink3))
            }
        }
        if (parsed.day != null || isFree) {
            Box(Modifier.padding(top = 10.dp)) {
                val badge = parsed.day?.let { d -> if (parsed.at != null) "${d.month}/${d.day} ${parsed.at}" else "${d.month}/${d.day}" }
                val isOverdue = item.bucket == TaskDates.Bucket.Overdue && !isDone
                if (badge != null) {
                    Box(
                        Modifier.clip(RoundedCornerShape(6.dp))
                            .background(now[if (isOverdue) Use.NeedWash else Use.Sunk])
                            .clickable(enabled = isFree) { dateMenu = true }
                            .padding(horizontal = 8.dp, vertical = 4.dp),
                    ) {
                        Words(badge, digits(12f, if (isOverdue) Use.Bad else Use.Ink2))
                    }
                } else {
                    Box(
                        Modifier.size(32.dp).clickable { dateMenu = true },
                        Alignment.Center,
                    ) { Icon(Glyph.Today, use = Use.Ink3, size = 17.dp) }
                }
                DropdownMenu(dateMenu, { dateMenu = false }) {
                    val today = LocalDate.now()
                    fun cal(d: LocalDate) = CalendarDay(d.year, d.monthValue, d.dayOfMonth)
                    Choice("今天", Glyph.Today) { dateMenu = false; onSetDate(cal(today), parsed.at) }
                    Choice("明天", Glyph.Today) { dateMenu = false; onSetDate(cal(today.plusDays(1)), parsed.at) }
                    Choice("明天 09:00 提醒", Glyph.Bell) { dateMenu = false; onSetDate(cal(today.plusDays(1)), "09:00") }
                    Choice("自定义日子与钟点…", Glyph.Edit) { dateMenu = false; onCustomDate() }
                    if (parsed.day != null) {
                        Split()
                        Choice("去掉日子", Glyph.Close, Use.Bad) { dateMenu = false; onSetDate(null, null) }
                    }
                }
            }
        }
    }
}

@Composable
private fun CustomTodoDateDialog(
    initialDay: String,
    initialAt: String,
    onSave: (CalendarDay?, String?) -> Unit,
    close: () -> Unit,
) {
    var dayText by remember { mutableStateOf(initialDay) }
    var atText by remember { mutableStateOf(initialAt) }
    val parsedDay = CalendarDay.parse(dayText.trim())
    val validAt = atText.trim().let { raw ->
        raw.isEmpty() || Regex("""^\d{1,2}:\d{2}$""").matches(raw)
    }
    AlertDialog(
        onDismissRequest = close,
        confirmButton = {
            TextButton(
                onClick = {
                    val hhmm = atText.trim().takeIf { it.isNotEmpty() }?.let { raw ->
                        val p = raw.split(':')
                        "%02d:%02d".format(p[0].toInt().coerceIn(0, 23), p[1].toInt().coerceIn(0, 59))
                    }
                    onSave(parsedDay, hhmm)
                },
                enabled = parsedDay != null && validAt,
            ) { Text("确定") }
        },
        dismissButton = { TextButton(close) { Text("取消") } },
        title = { Text("设日子与提醒") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedTextField(dayText, { dayText = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("日期 YYYY-MM-DD") })
                OutlinedTextField(atText, { atText = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("钟点 HH:mm（可留空）") })
            }
        },
    )
}

/** 只改方括号里那一个字，旁边开着的那一篇跟着变。那里已经不是没打勾的方框就不动它，返回假。 */
private suspend fun finish(model: AppModel, todo: Todo): Boolean {
    val doc = todo.card.id
    var (_, text, version) = model.library.open(doc, isQuiet = true)
    while (todo.mark > 0 && text.startsWith("[ ]", todo.mark - 1)) {
        when (val result = model.library.save(doc, text.replaceRange(todo.mark, todo.mark + 1, "x"), version)) {
            is SaveResult.Written -> return true.also { model.tell(doc) }
            // 同一篇里刚勾过另一条。
            is SaveResult.ChangedOnDisk -> { text = result.text; version = result.version }
        }
    }
    return false
}

/** 改待办行末尾的 `@YYYY-MM-DD HH:mm` 日期标记并写盘。 */
private suspend fun updateTodoDateOnDisk(model: AppModel, todo: Todo, day: CalendarDay?, atHHmm: String?): Boolean {
    val doc = todo.card.id
    var (_, text, version) = model.library.open(doc, isQuiet = true)
    while (todo.mark in 1 until text.length) {
        var lineStart = todo.mark
        while (lineStart > 0 && text[lineStart - 1] != '\n') lineStart--
        var lineEnd = todo.mark
        while (lineEnd < text.length && text[lineEnd] != '\n' && text[lineEnd] != '\r') lineEnd++
        val oldLine = text.substring(lineStart, lineEnd)
        val newLine = TaskDates.setDate(oldLine, day, atHHmm) ?: return false
        val updated = text.replaceRange(lineStart, lineEnd, newLine)
        when (val result = model.library.save(doc, updated, version)) {
            is SaveResult.Written -> return true.also { model.tell(doc) }
            is SaveResult.ChangedOnDisk -> { text = result.text; version = result.version }
        }
    }
    return false
}
