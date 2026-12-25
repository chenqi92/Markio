package com.welape.markio.places

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TriStateCheckbox
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.state.ToggleableState
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.Attaching
import com.welape.markio.library.CertificateQuestion
import com.welape.markio.library.Direction
import com.welape.markio.library.Fetched
import com.welape.markio.library.FolderChoice
import com.welape.markio.library.FolderTicks
import com.welape.markio.library.Habits
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID
import com.welape.markio.library.StepKind
import com.welape.markio.library.SyncPass
import com.welape.markio.library.SyncRhythm
import com.welape.markio.library.SyncStep
import com.welape.markio.library.Trouble
import com.welape.markio.model.AppModel
import com.welape.markio.model.short
import com.welape.markio.platform.lend
import com.welape.markio.platform.toSend
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

private enum class SettingsSubPage { Main, Folders, Log }

/** 每处来源在这台设备上的同步设置、按需附件批量拉取、只发取回与同步记录。 */
@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
fun PlaceSettingsSheet(model: AppModel, initialPlace: Place, close: () -> Unit) =
    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        val placeId = initialPlace.id
        val place = model.placeOf(placeId) ?: initialPlace
        val status = model.status[placeId]
        val scope = rememberCoroutineScope()
        val context = LocalContext.current

        var subPage by remember { mutableStateOf(SettingsSubPage.Main) }
        var direction by remember(placeId) { mutableStateOf(place.habits.direction) }
        var folders by remember(placeId) { mutableStateOf(place.habits.folders) }
        var ignored by remember(placeId) { mutableStateOf(place.habits.ignored) }
        var attachments by remember(placeId) { mutableStateOf(place.habits.attachments) }
        var rhythm by remember(placeId) { mutableStateOf(place.habits.rhythm) }

        var savingJob by remember { mutableStateOf<Job?>(null) }
        var fetchingJob by remember { mutableStateOf<Job?>(null) }
        var fetchingProgress by remember { mutableStateOf<Fetched?>(null) }
        var reclaiming by remember { mutableStateOf(false) }
        var certificate by remember { mutableStateOf<CertificateQuestion?>(null) }

        fun builtHabits() = Habits(direction, folders, ignored, attachments, rhythm)

        fun pushHabits() {
            val next = builtHabits()
            if (next == place.habits) return
            savingJob?.cancel()
            savingJob = scope.launch {
                model.attempt { model.library.setHabits(placeId, next) }
                model.attempt { model.refresh() }
            }
        }

        when (subPage) {
            SettingsSubPage.Folders -> FolderTicksSubPage(
                model = model,
                placeId = placeId,
                ticks = folders,
                onTicksChange = {
                    folders = it
                    pushHabits()
                },
                onBack = { subPage = SettingsSubPage.Main },
            )
            SettingsSubPage.Log -> SyncLogSubPage(
                model = model,
                placeId = placeId,
                placeName = place.name,
                onExport = { text ->
                    scope.launch {
                        val fileName = "${place.name.ifBlank { "同步" }}-同步记录.txt"
                        val uri = context.lend(fileName, text.toByteArray(Charsets.UTF_8))
                        context.startActivity(toSend(uri, fileName))
                    }
                },
                onBack = { subPage = SettingsSubPage.Main },
            )
            SettingsSubPage.Main -> Column(
                Modifier.imePadding().verticalScroll(rememberScrollState()).padding(horizontal = 24.dp).padding(bottom = 28.dp),
                Arrangement.spacedBy(14.dp),
            ) {
                Words(place.name, style(Voice.Heading, 20f, look.skin.type.headingWeight, Use.Heading))

                status?.certificate?.let { cert ->
                    Row(
                        Modifier
                            .fillMaxWidth()
                            .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                            .clickable { certificate = cert }
                            .padding(12.dp),
                        Arrangement.spacedBy(10.dp),
                        Alignment.CenterVertically,
                    ) {
                        Icon(Glyph.Trouble, use = Use.Need, size = 20.dp)
                        Words(
                            if (cert.previous != null) "服务器换了证书，点此核对" else "核对服务器证书",
                            style(Voice.Ui, 14f, 550, Use.Need),
                            Modifier.weight(1f),
                        )
                        Icon(Glyph.Next, use = Use.Ink3, size = 18.dp)
                    }
                }

                status?.refused?.let { refused ->
                    Column(
                        Modifier
                            .fillMaxWidth()
                            .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                            .padding(12.dp),
                        Arrangement.spacedBy(8.dp),
                    ) {
                        Words(refused, style(Voice.Ui, 13.5f, use = Use.Need), lines = 4)
                        TextButton({ model.run { model.library.retry(placeId) } }) { Text("再试一次写入") }
                    }
                }

                Column(Arrangement.spacedBy(6.dp)) {
                    Words("方向", style(Voice.Ui, 13.5f, 550, Use.Ink2))
                    if (place.origin.isAlwaysReadOnly) {
                        FilterChip(selected = true, onClick = {}, label = { Text("只收") })
                    } else {
                        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            listOf(
                                Direction.Both to "两边都同步",
                                Direction.Receive to "只收",
                                Direction.Send to "只发",
                            ).forEach { (dir, label) ->
                                FilterChip(
                                    selected = direction == dir,
                                    onClick = {
                                        direction = dir
                                        pushHabits()
                                    },
                                    label = { Text(label) },
                                )
                            }
                        }
                    }
                }

                Row(
                    Modifier
                        .fillMaxWidth()
                        .background(look[Use.Page], RoundedCornerShape(look.skin.shape.radius))
                        .border(1.dp, look[Use.Line], RoundedCornerShape(look.skin.shape.radius))
                        .clickable { subPage = SettingsSubPage.Folders }
                        .padding(horizontal = 14.dp, vertical = 12.dp),
                    Arrangement.SpaceBetween,
                    Alignment.CenterVertically,
                ) {
                    Words("同步的文件夹", style(Voice.Ui, 15f))
                    Row(Arrangement.spacedBy(6.dp), Alignment.CenterVertically) {
                        Words(if (folders.isAll) "全部" else "部分", style(Voice.Ui, 14f, use = Use.Ink2))
                        Icon(Glyph.Next, use = Use.Ink3, size = 18.dp)
                    }
                }

                Column(Arrangement.spacedBy(6.dp)) {
                    Words("附件", style(Voice.Ui, 13.5f, 550, Use.Ink2))
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        listOf(
                            Attaching.Thrifty to "不用流量取大的",
                            Attaching.All to "都取",
                            Attaching.Asked to "点开再取",
                        ).forEach { (att, label) ->
                            FilterChip(
                                selected = attachments == att,
                                onClick = {
                                    attachments = att
                                    pushHabits()
                                },
                                label = { Text(label) },
                            )
                        }
                    }
                }

                val laterCount = status?.later ?: 0
                if (laterCount > 0 || fetchingJob != null) {
                    Row(
                        Modifier
                            .fillMaxWidth()
                            .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                            .padding(horizontal = 14.dp, vertical = 10.dp),
                        Arrangement.SpaceBetween,
                        Alignment.CenterVertically,
                    ) {
                        val prog = fetchingProgress
                        if (fetchingJob != null && prog != null) {
                            val total = prog.all?.takeIf { it > 0L }
                            val label = if (total != null) "正在取附件 ${((prog.done * 100L) / total).coerceIn(0L, 99L)}%" else "正在取附件…"
                            Words(label, digits(14f, Use.Ink))
                            TextButton({ fetchingJob?.cancel(); fetchingJob = null }) { Text("停下") }
                        } else {
                            Words("还有 $laterCount 个附件没取", style(Voice.Ui, 14f))
                            TextButton({
                                fetchingProgress = Fetched(0L, null)
                                fetchingJob = scope.launch {
                                    try {
                                        val tree = model.library.tree(placeId)
                                        val paths = tree.files("").filter { it.isLater }.map { it.path }
                                        if (paths.isNotEmpty()) {
                                            model.library.fetch(paths, placeId) { got ->
                                                scope.launch { fetchingProgress = got }
                                            }
                                            model.attempt { model.refresh() }
                                        }
                                    } catch (_: CancellationException) {
                                    } catch (t: Trouble) {
                                        if (t.code != Trouble.Code.Cancelled) model.trouble = t.message
                                    } catch (err: Exception) {
                                        model.trouble = err.message ?: "没取下来"
                                    } finally {
                                        fetchingJob = null
                                        fetchingProgress = null
                                    }
                                }
                            }) { Text("全部取下来") }
                        }
                    }
                }

                Column(Arrangement.spacedBy(6.dp)) {
                    Words("多久看一次", style(Voice.Ui, 13.5f, 550, Use.Ink2))
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        listOf(
                            SyncRhythm.Steady to "自动",
                            SyncRhythm.Asked to "只在点了以后",
                        ).forEach { (r, label) ->
                            FilterChip(
                                selected = rhythm == r,
                                onClick = {
                                    rhythm = r
                                    pushHabits()
                                },
                                label = { Text(label) },
                            )
                        }
                    }
                }

                OutlinedTextField(
                    value = ignored,
                    onValueChange = { ignored = it },
                    modifier = Modifier.fillMaxWidth().heightIn(min = 92.dp),
                    label = { Text("不同步的（一行一条，如 *.tmp 或 草稿/）") },
                    maxLines = 6,
                    keyboardOptions = KeyboardOptions(KeyboardCapitalization.None, autoCorrectEnabled = false, keyboardType = KeyboardType.Ascii),
                )

                Row(
                    Modifier
                        .fillMaxWidth()
                        .background(look[Use.Page], RoundedCornerShape(look.skin.shape.radius))
                        .border(1.dp, look[Use.Line], RoundedCornerShape(look.skin.shape.radius))
                        .clickable { subPage = SettingsSubPage.Log }
                        .padding(horizontal = 14.dp, vertical = 12.dp),
                    Arrangement.SpaceBetween,
                    Alignment.CenterVertically,
                ) {
                    Words("记录", style(Voice.Ui, 15f))
                    Icon(Glyph.Next, use = Use.Ink3, size = 18.dp)
                }

                if (direction == Direction.Send || !status?.unfollowed.isNullOrEmpty()) {
                    val unfollowed = status?.unfollowed.orEmpty()
                    Column(
                        Modifier
                            .fillMaxWidth()
                            .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                            .padding(12.dp),
                        Arrangement.spacedBy(8.dp),
                    ) {
                        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                            Words("只发模式（未跟 ${unfollowed.size} 项）", style(Voice.Ui, 13.5f, 550))
                            TextButton(
                                {
                                    reclaiming = true
                                    scope.launch {
                                        try {
                                            model.attempt { model.library.reclaim("", placeId) }
                                            model.attempt { model.refresh() }
                                        } finally {
                                            reclaiming = false
                                        }
                                    }
                                },
                                enabled = !reclaiming,
                            ) {
                                Text(if (reclaiming) "取回中…" else "从对面取回合并")
                            }
                        }
                        unfollowed.take(30).forEach { item ->
                            Column(Arrangement.spacedBy(1.dp)) {
                                Words(item.path, style(Voice.Mono, 12f), lines = 2)
                                Words(item.why, style(Voice.Ui, 11.5f, use = Use.Ink3), lines = 2)
                            }
                        }
                    }
                }

                val untouched = status?.untouched.orEmpty()
                if (untouched.isNotEmpty()) {
                    Column(
                        Modifier
                            .fillMaxWidth()
                            .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                            .padding(12.dp),
                        Arrangement.spacedBy(6.dp),
                    ) {
                        Words("未碰的条目（${untouched.size}）", style(Voice.Ui, 13.5f, 550))
                        untouched.take(30).forEach { item ->
                            Column(Arrangement.spacedBy(1.dp)) {
                                Words(item.path, style(Voice.Mono, 12f), lines = 2)
                                Words(item.why, style(Voice.Ui, 11.5f, use = Use.Ink3), lines = 2)
                            }
                        }
                    }
                }

                Row(Modifier.fillMaxWidth().padding(top = 4.dp), Arrangement.End) {
                    Button({
                        val next = builtHabits()
                        if (next != place.habits) {
                            scope.launch {
                                model.attempt { model.library.setHabits(placeId, next) }
                                model.attempt { model.refresh() }
                                close()
                            }
                        } else {
                            close()
                        }
                    }) {
                        Text("完成")
                    }
                }
            }
        }

        certificate?.let { cert ->
            CertificateSheet(model, cert, placeId, { certificate = null })
        }
    }

@Composable
private fun FolderTicksSubPage(
    model: AppModel,
    placeId: PlaceID,
    ticks: FolderTicks,
    onTicksChange: (FolderTicks) -> Unit,
    onBack: () -> Unit,
) {
    var choices by remember { mutableStateOf<List<FolderChoice>>(emptyList()) }
    var isLoading by remember { mutableStateOf(true) }

    LaunchedEffect(placeId) {
        isLoading = true
        choices = model.attempt { model.library.knownFolders(placeId) }.orEmpty()
        isLoading = false
    }

    Column(
        Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 24.dp).padding(bottom = 28.dp),
        Arrangement.spacedBy(10.dp),
    ) {
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            TextButton(onBack) { Text("返回") }
            Words("同步的文件夹", style(Voice.Heading, 18f, look.skin.type.headingWeight, Use.Heading))
        }

        Row(
            Modifier
                .fillMaxWidth()
                .clickable {
                    val next = if (ticks.isAll) FolderTicks.all.with("", isOn = false) else FolderTicks.all
                    onTicksChange(next)
                }
                .padding(vertical = 4.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Checkbox(
                checked = ticks.isAll,
                onCheckedChange = { isOn ->
                    onTicksChange(if (isOn) FolderTicks.all else FolderTicks.all.with("", isOn = false))
                },
            )
            Words("全部文件夹", style(Voice.Ui, 15f, 550))
        }
        Hairline()

        if (isLoading) {
            CircularProgressIndicator(Modifier.size(22.dp).align(Alignment.CenterHorizontally), strokeWidth = 2.dp)
        } else if (choices.isEmpty()) {
            Words("还没有子文件夹", style(Voice.Ui, 14f, use = Use.Ink3))
        } else {
            choices.forEach { item ->
                val depth = item.path.count { it == '/' }
                val tick = ticks.state(item.path)
                val toggleState = when (tick) {
                    FolderTicks.Tick.On -> ToggleableState.On
                    FolderTicks.Tick.Some -> ToggleableState.Indeterminate
                    FolderTicks.Tick.Off -> ToggleableState.Off
                }
                Row(
                    Modifier
                        .fillMaxWidth()
                        .clickable { onTicksChange(ticks.with(item.path, isOn = tick != FolderTicks.Tick.On)) }
                        .padding(start = (depth * 16).dp, top = 2.dp, bottom = 2.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    TriStateCheckbox(
                        state = toggleState,
                        onClick = { onTicksChange(ticks.with(item.path, isOn = tick != FolderTicks.Tick.On)) },
                    )
                    Words(item.path.substringAfterLast('/'), style(Voice.Ui, 14.5f), Modifier.weight(1f))
                }
            }
        }
    }
}

@Composable
private fun SyncLogSubPage(
    model: AppModel,
    placeId: PlaceID,
    placeName: String,
    onExport: (String) -> Unit,
    onBack: () -> Unit,
) {
    val scope = rememberCoroutineScope()
    var passes by remember { mutableStateOf<List<SyncPass>>(emptyList()) }
    var hasMore by remember { mutableStateOf(false) }
    var expanded by remember { mutableStateOf(emptySet<Long>()) }
    val stepsByPass = remember { mutableStateMapOf<Long, List<SyncStep>>() }

    LaunchedEffect(placeId) {
        val got = model.attempt { model.library.syncLog(placeId, most = 100) }.orEmpty()
        passes = got
        hasMore = got.size == 100
    }

    Column(
        Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 24.dp).padding(bottom = 28.dp),
        Arrangement.spacedBy(10.dp),
    ) {
        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                TextButton(onBack) { Text("返回") }
                Words("$placeName 的记录", style(Voice.Heading, 18f, look.skin.type.headingWeight, Use.Heading))
            }
            if (passes.isNotEmpty()) {
                TextButton({
                    scope.launch {
                        val text = model.attempt { model.library.syncLogText(placeId) }.orEmpty()
                        if (text.isNotEmpty()) onExport(text)
                    }
                }) { Text("导出") }
            }
        }

        if (passes.isEmpty()) {
            Words("还没有同步记录", style(Voice.Ui, 14f, use = Use.Ink3))
        } else {
            passes.forEachIndexed { idx, pass ->
                if (idx > 0) Hairline()
                val isOpen = pass.id in expanded
                Column(
                    Modifier
                        .fillMaxWidth()
                        .clickable {
                            if (isOpen) {
                                expanded = expanded - pass.id
                            } else {
                                expanded = expanded + pass.id
                                if (pass.id !in stepsByPass) {
                                    scope.launch {
                                        stepsByPass[pass.id] = model.attempt { model.library.syncSteps(placeId, pass) }.orEmpty()
                                    }
                                }
                            }
                        }
                        .padding(vertical = 6.dp),
                    Arrangement.spacedBy(4.dp),
                ) {
                    Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                        Column(Modifier.weight(1f), Arrangement.spacedBy(2.dp)) {
                            Words(pass.summary, style(Voice.Ui, 14.5f, 500, if (pass.why == null) Use.Ink else Use.Need), lines = 2)
                            val timeText = pass.until?.let { "${pass.date.short()} – ${it.short()}" } ?: pass.date.short()
                            Words(timeText, digits(12f))
                        }
                        Icon(if (isOpen) Glyph.Up else Glyph.Down, use = Use.Ink3, size = 18.dp)
                    }
                    if (isOpen) {
                        val steps = stepsByPass[pass.id].orEmpty()
                        steps.forEach { step ->
                            Row(Modifier.padding(top = 3.dp), Arrangement.spacedBy(8.dp)) {
                                Words(
                                    stepName(step.kind),
                                    style(Voice.Ui, 11.5f, 600, if (step.kind == StepKind.Failed) Use.Bad else Use.Ink2),
                                )
                                Column(Arrangement.spacedBy(1.dp)) {
                                    if (step.path.isNotEmpty()) Words(step.path, style(Voice.Mono, 12f), lines = 2)
                                    if (!step.why.isNullOrEmpty()) Words(step.why, style(Voice.Ui, 12f, use = Use.Ink3), lines = 2)
                                }
                            }
                        }
                    }
                }
            }

            if (hasMore) {
                TextButton({
                    val lastId = passes.lastOrNull()?.id ?: return@TextButton
                    scope.launch {
                        val more = model.attempt { model.library.syncLog(placeId, most = 100, before = lastId) }.orEmpty()
                        passes = passes + more
                        hasMore = more.size == 100
                    }
                }) { Text("更早的记录") }
            }
        }
    }
}

private fun stepName(kind: StepKind): String = when (kind) {
    StepKind.Taken -> "收"
    StepKind.Sent -> "传"
    StepKind.Trashed -> "回收"
    StepKind.Removed -> "删"
    StepKind.Moved -> "改名"
    StepKind.Split -> "另存"
    StepKind.Failed -> "失败"
    StepKind.Said -> "记"
}
