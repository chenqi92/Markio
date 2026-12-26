package com.welape.markio.editor

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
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
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.library.EmbedResolver
import com.welape.markio.library.EmbeddedNote
import com.welape.markio.library.Proposal
import com.welape.markio.library.SaveResult
import com.welape.markio.model.AppModel
import com.welape.markio.shell.Choice
import com.welape.markio.text.Block
import com.welape.markio.text.Edits
import com.welape.markio.text.FrontMatter
import com.welape.markio.text.Links
import com.welape.markio.text.Mentions
import com.welape.markio.text.PropQuery
import com.welape.markio.text.Span
import com.welape.markio.text.TextChange
import com.welape.markio.text.TextKey
import com.welape.markio.text.analyze
import java.time.LocalDate

/**
 * 文档开头的 YAML 属性在排版视图里排成一行轻巧的卡片：
 * 布尔值点一下即切，文字/数字/日期/列表点开直接改或删，`+` 添加新属性；所有写回走 `Edits.setField` / `Edits.removeField` 最小改动。
 */
@Composable
internal fun FrontMatterPropsBar(editor: Editor, modifier: Modifier = Modifier) {
    val text = editor.draft.text
    val fields = remember(text) { analyze(text).front?.fields.orEmpty() }
    var editingField by remember { mutableStateOf<FrontMatter.Field?>(null) }
    var addingProp by remember { mutableStateOf(false) }
    var isCollapsed by remember(editor.doc) { mutableStateOf(fields.size > 3) }
    if (fields.isEmpty() && !addingProp) return

    val now = look
    val chipShape = RoundedCornerShape(7.dp)
    Row(
        modifier
            .fillMaxWidth()
            .horizontalScroll(rememberScrollState())
            .padding(horizontal = 16.dp, vertical = 5.dp),
        horizontalArrangement = Arrangement.spacedBy(6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            Modifier.clip(RoundedCornerShape(999.dp))
                .background(now[Use.Sunk])
                .clickable(role = Role.Button) { isCollapsed = !isCollapsed }
                .padding(horizontal = 9.dp, vertical = 4.dp),
            Alignment.Center,
        ) {
            Words(if (isCollapsed) "属性 (${fields.size}) ▸" else "属性 ▾", style(Voice.Ui, 12f, 600, Use.Ink2))
        }

        if (!isCollapsed) {
            for (field in fields) {
                val valueLabel = formatFrontValue(field.value)
                Box(
                    Modifier.clip(chipShape)
                        .background(now[Use.Sunk])
                        .border(1.dp, now[Use.Line], chipShape)
                        .clickable(enabled = !editor.isLocked, role = Role.Button) {
                            val boolVal = field.value as? FrontMatter.Value.Bool
                            if (boolVal != null) {
                                val edits = runCatching { Edits.setField(field.key, FrontMatter.Value.Bool(!boolVal.value), editor.draft.text) }.getOrNull().orEmpty()
                                if (edits.isNotEmpty()) editor.change(TextChange(edits, null))
                            } else {
                                editingField = field
                            }
                        }
                        .padding(horizontal = 10.dp, vertical = 5.dp),
                ) {
                    Row(horizontalArrangement = Arrangement.spacedBy(5.dp), verticalAlignment = Alignment.CenterVertically) {
                        Words(field.key, style(Voice.Ui, 12.5f, 600, Use.Ink2))
                        Words(valueLabel, style(Voice.Ui, 12.5f, 450, Use.Ink))
                    }
                }
            }
            if (!editor.isLocked) {
                Box(
                    Modifier.clip(chipShape)
                        .background(now[Use.Sunk])
                        .clickable(role = Role.Button) { addingProp = true }
                        .padding(horizontal = 9.dp, vertical = 5.dp),
                    Alignment.Center,
                ) { Words("+ 属性", style(Voice.Ui, 12.5f, 550, Use.Accent)) }
            }
        }
    }

    editingField?.let { field ->
        PropEditDialog(
            initialKey = field.key,
            initialValue = rawFrontValue(field.value),
            canEditKey = false,
            onSave = { key, rawVal ->
                editingField = null
                val parsed = parseFrontInput(rawVal)
                val edits = runCatching { Edits.setField(key, parsed, editor.draft.text) }.getOrNull().orEmpty()
                if (edits.isNotEmpty()) editor.change(TextChange(edits, null))
            },
            onRemove = {
                editingField = null
                val edits = runCatching { Edits.removeField(field.key, editor.draft.text) }.getOrNull().orEmpty()
                if (edits.isNotEmpty()) editor.change(TextChange(edits, null))
            },
            close = { editingField = null },
        )
    }

    if (addingProp) {
        PropEditDialog(
            initialKey = "",
            initialValue = "",
            canEditKey = true,
            onSave = { key, rawVal ->
                addingProp = false
                if (key.isNotBlank()) {
                    val parsed = parseFrontInput(rawVal)
                    val edits = runCatching { Edits.setField(key.trim(), parsed, editor.draft.text) }.getOrNull().orEmpty()
                    if (edits.isNotEmpty()) editor.change(TextChange(edits, null))
                }
            },
            onRemove = null,
            close = { addingProp = false },
        )
    }
}

private fun formatFrontValue(v: FrontMatter.Value): String = when (v) {
    is FrontMatter.Value.Bool -> if (v.value) "是" else "否"
    is FrontMatter.Value.Number -> if (v.value == v.value.toLong().toDouble()) "${v.value.toLong()}" else "${v.value}"
    is FrontMatter.Value.Text -> v.value
    is FrontMatter.Value.Items -> v.values.joinToString(", ")
    is FrontMatter.Value.Raw -> v.value
}

private fun rawFrontValue(v: FrontMatter.Value): String = when (v) {
    is FrontMatter.Value.Bool -> if (v.value) "true" else "false"
    is FrontMatter.Value.Number -> if (v.value == v.value.toLong().toDouble()) "${v.value.toLong()}" else "${v.value}"
    is FrontMatter.Value.Text -> v.value
    is FrontMatter.Value.Items -> v.values.joinToString(", ")
    is FrontMatter.Value.Raw -> v.value
}

internal fun parseFrontInput(raw: String): FrontMatter.Value {
    val t = raw.trim()
    if (t.equals("true", ignoreCase = true) || t == "是") return FrontMatter.Value.Bool(true)
    if (t.equals("false", ignoreCase = true) || t == "否") return FrontMatter.Value.Bool(false)
    t.toDoubleOrNull()?.let { return FrontMatter.Value.Number(it) }
    if (',' in t || '，' in t) {
        val list = t.split(',', '，').map { it.trim() }.filter { it.isNotEmpty() }
        if (list.size > 1) return FrontMatter.Value.Items(list)
    }
    return FrontMatter.Value.Text(t)
}

@Composable
internal fun PropEditDialog(
    initialKey: String,
    initialValue: String,
    canEditKey: Boolean,
    onSave: (String, String) -> Unit,
    onRemove: (() -> Unit)?,
    close: () -> Unit,
) {
    var key by remember { mutableStateOf(initialKey) }
    var value by remember { mutableStateOf(initialValue) }
    AlertDialog(
        onDismissRequest = close,
        confirmButton = {
            TextButton({ onSave(key, value) }, enabled = key.isNotBlank()) { Text("保存") }
        },
        dismissButton = {
            if (onRemove != null) TextButton(onRemove) { Text("删掉属性", color = look[Use.Bad]) }
            TextButton(close) { Text("取消") }
        },
        title = { Text(if (canEditKey) "添加属性" else key) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                if (canEditKey) {
                    OutlinedTextField(key, { key = it }, Modifier.fillMaxWidth(), singleLine = true, placeholder = { Text("属性名，如 状态、截止") })
                }
                OutlinedTextField(value, { value = it }, Modifier.fillMaxWidth(), singleLine = true, placeholder = { Text("值（多个用逗号隔开）") })
            }
        },
    )
}

// MARK: - 嵌入 `![[甲#节]]`（三层套嵌）与 ```查询 属性视图（表格 / 列表 / 看板改格写回）

internal data class EvaluatedQueryBlock(
    val source: String,
    val eval: PropQuery.Evaluation,
    val docsByPath: Map<String, Pair<DocCard, Map<String, FrontMatter.Value>>>,
)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun DocRichBlocksSheet(editor: Editor, close: () -> Unit) = ModalBottomSheet(close, containerColor = look[Use.Page]) {
    Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(start = 18.dp, end = 18.dp, bottom = 28.dp), Arrangement.spacedBy(14.dp)) {
        DocRichBlocksDeck(editor, onNavigate = close)
    }
}

@Composable
internal fun DocRichBlocksDeck(editor: Editor, onNavigate: () -> Unit = {}) {
    val model = editor.model
    val text = editor.draft.text
    var refreshTurn by remember { mutableIntStateOf(0) }

    val embeds by produceState(emptyList<EmbeddedNote>(), text, editor.doc, model.docs) {
        val placeDocs = model.docs.filter { it.place == editor.card.place }
        if ("![[" !in text || placeDocs.isEmpty()) {
            value = emptyList()
            return@produceState
        }
        val texts = HashMap<String, String>()
        for (card in placeDocs) {
            val openEditor = model.keeping.find(card.id) as? Editor
            val content = openEditor?.draft?.text ?: model.attempt { model.library.open(card.id, isQuiet = true).text } ?: continue
            texts[card.path] = content
        }
        val catalog = Links.Catalog(placeDocs.map { it.path })
        value = EmbedResolver.resolveEmbeds(text, editor.card.path, catalog) { texts[it] }.values.toList()
    }

    val queries by produceState(emptyList<EvaluatedQueryBlock>(), text, editor.doc, model.docs, refreshTurn) {
        val blocks = extractQueryBlocks(text)
        if (blocks.isEmpty()) {
            value = emptyList()
            return@produceState
        }
        val placeDocs = model.docs.filter { it.place == editor.card.place && it.original == null }
        val entries = ArrayList<PropQuery.DocEntry>(placeDocs.size)
        val byPath = HashMap<String, Pair<DocCard, Map<String, FrontMatter.Value>>>(placeDocs.size)
        for (card in placeDocs) {
            val props = if (card.props.isNotEmpty()) card.props else {
                val raw = model.attempt { model.library.open(card.id, isQuiet = true).text }.orEmpty()
                analyze(raw).front?.fields?.associate { it.key to it.value }.orEmpty()
            }
            val mergedProps = LinkedHashMap<String, FrontMatter.Value>(props)
            if ("标题" !in mergedProps) mergedProps["标题"] = FrontMatter.Value.Text(card.name)
            entries += PropQuery.DocEntry(card.path, mergedProps)
            byPath[card.path] = card to mergedProps
        }
        val today = LocalDate.now().toString()
        value = blocks.map { q -> EvaluatedQueryBlock(q, PropQuery.run(q, entries, today), byPath) }
    }

    if (embeds.isNotEmpty()) {
        SectionTitle("嵌入的笔记")
        for (note in embeds) {
            EmbedCardView(model, editor.card.place, note, depth = 1, onNavigate = onNavigate)
        }
    }

    if (queries.isNotEmpty()) {
        SectionTitle("查询视图")
        for (q in queries) {
            QueryResultCard(
                model = model,
                block = q,
                onNavigate = onNavigate,
                onMoveKanban = { card, fieldKey, targetGroup ->
                    model.act {
                        updateDocFrontField(model, card.id, fieldKey, FrontMatter.Value.Text(targetGroup))
                        model.refresh()
                        refreshTurn++
                    }
                },
            )
        }
    }
}

internal fun hasRichBlocks(text: String): Boolean =
    "![[" in text || "```查询" in text || "```query" in text

private fun extractQueryBlocks(text: String): List<String> {
    val about = analyze(text)
    val out = ArrayList<String>()
    for (block in about.blocks) {
        if (block.kind != Block.Kind.CODE) continue
        val raw = text.substring(block.range.start, block.range.end).trim()
        val firstLine = raw.lineSequence().firstOrNull()?.trim().orEmpty()
        val lang = firstLine.trimStart('`', '~').trim()
        if (lang == "查询" || lang.equals("query", ignoreCase = true)) {
            out += block.text
        }
    }
    return out
}

private suspend fun updateDocFrontField(model: AppModel, docId: DocID, key: String, value: FrontMatter.Value) {
    val openEditor = model.keeping.find(docId) as? Editor
    if (openEditor != null && !openEditor.isLocked) {
        val edits = runCatching { Edits.setField(key, value, openEditor.draft.text) }.getOrNull().orEmpty()
        if (edits.isNotEmpty()) {
            openEditor.change(TextChange(edits, null))
            openEditor.save()
        }
        return
    }
    var opened = model.library.open(docId, isQuiet = true)
    while (true) {
        val edits = runCatching { Edits.setField(key, value, opened.text) }.getOrNull().orEmpty()
        if (edits.isEmpty()) return
        val updated = Edits.apply(edits, opened.text)
        when (val saved = model.library.save(docId, updated, opened.version)) {
            is SaveResult.Written -> {
                model.tell(docId)
                return
            }
            is SaveResult.ChangedOnDisk -> opened = opened.copy(text = saved.text, version = saved.version)
        }
    }
}

@Composable
private fun EmbedCardView(
    model: AppModel,
    place: java.util.UUID,
    note: EmbeddedNote,
    depth: Int,
    onNavigate: () -> Unit,
) {
    val now = look
    val shape = RoundedCornerShape(8.dp)
    Column(
        Modifier.fillMaxWidth()
            .clip(shape)
            .background(now[Use.Sunk])
            .border(1.dp, now[Use.Edge], shape)
            .clickable(role = Role.Button) {
                val card = model.docs.firstOrNull { it.place == place && it.path == note.path }
                if (card != null) {
                    onNavigate()
                    model.show(card.id, note.anchor?.let(AppModel.Spot::Heading))
                }
            }
            .padding(12.dp),
        Arrangement.spacedBy(6.dp),
    ) {
        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            val head = if (note.anchor.isNullOrEmpty()) note.title else "${note.title} · ${note.anchor}"
            Words(head, style(Voice.Ui, 13.5f, 650, Use.Accent))
            Icon(Glyph.Out, use = Use.Ink3, size = 16.dp)
        }
        if (note.body.isNotEmpty()) {
            Words(note.body, style(Voice.Text, 14f, use = Use.Ink, leading = 1.55f), lines = 8)
        }
        if (depth < EmbedResolver.MAX_DEPTH && note.nested.isNotEmpty()) {
            for (child in note.nested) {
                EmbedCardView(model, place, child, depth + 1, onNavigate)
            }
        }
    }
}

@Composable
private fun QueryResultCard(
    model: AppModel,
    block: EvaluatedQueryBlock,
    onNavigate: () -> Unit,
    onMoveKanban: (DocCard, String, String) -> Unit,
) {
    val now = look
    val eval = block.eval
    val shape = RoundedCornerShape(9.dp)
    Column(
        Modifier.fillMaxWidth()
            .clip(shape)
            .background(now[Use.Sunk])
            .border(1.dp, now[Use.Line], shape)
            .padding(12.dp),
        Arrangement.spacedBy(8.dp),
    ) {
        if (eval.errorLine != null) {
            Words("第 ${eval.errorLine} 行看不懂：${eval.errorMessage ?: "请检查写法"}", style(Voice.Ui, 13.5f, 550, Use.Bad))
            return@Column
        }
        when (eval.layout) {
            PropQuery.ViewLayout.List -> {
                if (eval.paths.isEmpty()) {
                    Words("没有符合条件的笔记", style(Voice.Ui, 13.5f, use = Use.Ink3))
                }
                for (path in eval.paths) {
                    val (card, props) = block.docsByPath[path] ?: continue
                    Row(
                        Modifier.fillMaxWidth().clickable { onNavigate(); model.show(card.id) }.padding(vertical = 6.dp),
                        Arrangement.SpaceBetween,
                        Alignment.CenterVertically,
                    ) {
                        Words(card.name, style(Voice.Text, 14.5f, 550, Use.Ink), Modifier.weight(1f))
                        val summary = eval.columns.mapNotNull { col -> props[col]?.let(::formatFrontValue) }.joinToString(" · ")
                        if (summary.isNotEmpty()) Words(summary, style(Voice.Ui, 12.5f, use = Use.Ink2))
                    }
                }
            }
            PropQuery.ViewLayout.Board -> {
                val groupKey = eval.groupBy.orEmpty()
                val allGroupNames = eval.groups.map { it.name }.filter { it != "未分组" }
                Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), Arrangement.spacedBy(10.dp)) {
                    for (group in eval.groups) {
                        Column(
                            Modifier.width(210.dp)
                                .clip(RoundedCornerShape(8.dp))
                                .background(now[Use.Page])
                                .border(1.dp, now[Use.Line], RoundedCornerShape(8.dp))
                                .padding(10.dp),
                            Arrangement.spacedBy(7.dp),
                        ) {
                            Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                                Words(group.name, style(Voice.Ui, 13.5f, 650, Use.Ink))
                                Words("${group.paths.size}", digits(12f, Use.Ink3))
                            }
                            for (path in group.paths) {
                                val (card, _) = block.docsByPath[path] ?: continue
                                var movingMenu by remember { mutableStateOf(false) }
                                Box(
                                    Modifier.fillMaxWidth()
                                        .clip(RoundedCornerShape(6.dp))
                                        .background(now[Use.Sunk])
                                        .clickable { onNavigate(); model.show(card.id) }
                                        .padding(9.dp),
                                ) {
                                    Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                                        Words(card.name, style(Voice.Text, 13.5f, 550, Use.Ink), Modifier.weight(1f), lines = 2)
                                        if (groupKey.isNotEmpty() && model.isWritable(card.place) && allGroupNames.isNotEmpty()) {
                                            Box {
                                                Icon(
                                                    Glyph.Move,
                                                    Modifier.clickable { movingMenu = true }.padding(2.dp),
                                                    use = Use.Ink3,
                                                    size = 16.dp,
                                                )
                                                DropdownMenu(movingMenu, { movingMenu = false }) {
                                                    for (target in allGroupNames) if (target != group.name) {
                                                        Choice("移到「$target」") {
                                                            movingMenu = false
                                                            onMoveKanban(card, groupKey, target)
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            PropQuery.ViewLayout.Table -> {
                val cols = eval.columns.ifEmpty { listOf("标题") }
                Column(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState())) {
                    Row(Modifier.padding(vertical = 4.dp), Arrangement.spacedBy(14.dp)) {
                        Words("笔记", style(Voice.Ui, 12.5f, 650, Use.Ink2), Modifier.widthIn(min = 130.dp))
                        for (col in cols) if (col != "标题") {
                            Words(col, style(Voice.Ui, 12.5f, 650, Use.Ink2), Modifier.widthIn(min = 90.dp))
                        }
                    }
                    Hairline()
                    for (path in eval.paths) {
                        val (card, props) = block.docsByPath[path] ?: continue
                        Row(
                            Modifier.clickable { onNavigate(); model.show(card.id) }.padding(vertical = 7.dp),
                            Arrangement.spacedBy(14.dp),
                            Alignment.CenterVertically,
                        ) {
                            Words(card.name, style(Voice.Text, 14f, 550, Use.Accent), Modifier.widthIn(min = 130.dp))
                            for (col in cols) if (col != "标题") {
                                val cell = props[col]?.let(::formatFrontValue).orEmpty()
                                Words(cell.ifEmpty { "—" }, style(Voice.Ui, 13.5f, use = Use.Ink), Modifier.widthIn(min = 90.dp))
                            }
                        }
                    }
                }
            }
        }
    }
}

/** 点选式生成 ```查询 代码块的弹窗。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun QueryBuilderDialog(editor: Editor, close: () -> Unit) {
    var folder by remember { mutableStateOf("") }
    var condition by remember { mutableStateOf("") }
    var sortField by remember { mutableStateOf("") }
    var viewIdx by remember { mutableIntStateOf(0) }
    var groupBy by remember { mutableStateOf("状态") }
    var columns by remember { mutableStateOf("") }
    val views = listOf("表格", "列表", "看板")

    AlertDialog(
        onDismissRequest = close,
        confirmButton = {
            TextButton({
                val lines = ArrayList<String>()
                lines += "```查询"
                if (folder.isNotBlank()) lines += "哪里 ${folder.trim()}"
                if (condition.isNotBlank()) lines += "满足 ${condition.trim()}"
                if (sortField.isNotBlank()) lines += "排 ${sortField.trim()}"
                val viewName = views[viewIdx]
                if (viewName == "看板" && groupBy.isNotBlank()) {
                    lines += "看成 看板 按 ${groupBy.trim()}"
                } else if (viewName != "表格") {
                    lines += "看成 $viewName"
                }
                if (columns.isNotBlank()) lines += "显示 ${columns.trim()}"
                lines += "```"
                close()
                editor.press(TextKey.Insert(lines.joinToString("\n")))
            }) { Text("插入查询") }
        },
        dismissButton = { TextButton(close) { Text("取消") } },
        title = { Text("新建属性查询") },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), Arrangement.spacedBy(8.dp)) {
                SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                    views.forEachIndexed { idx, label ->
                        SegmentedButton(
                            selected = viewIdx == idx,
                            onClick = { viewIdx = idx },
                            shape = SegmentedButtonDefaults.itemShape(idx, views.size),
                        ) { Text(label) }
                    }
                }
                OutlinedTextField(folder, { folder = it }, Modifier.fillMaxWidth(), singleLine = true, placeholder = { Text("文件夹（留空查整个来源）") })
                OutlinedTextField(condition, { condition = it }, Modifier.fillMaxWidth(), singleLine = true, placeholder = { Text("条件，如 状态 = 进行中") })
                if (views[viewIdx] == "看板") {
                    OutlinedTextField(groupBy, { groupBy = it }, Modifier.fillMaxWidth(), singleLine = true, placeholder = { Text("看板分组属性，如 状态") })
                }
                OutlinedTextField(sortField, { sortField = it }, Modifier.fillMaxWidth(), singleLine = true, placeholder = { Text("排序属性，如 截止 降序") })
                OutlinedTextField(columns, { columns = it }, Modifier.fillMaxWidth(), singleLine = true, placeholder = { Text("显示列，如 状态, 截止") })
            }
        },
    )
}

// MARK: - 没连上的提及（单处“连上”与“全部连上”说清篇数处数并支持一步撤回）

internal data class DocMentionItem(
    val card: DocCard,
    val hit: Mentions.Hit,
    val aliases: List<String>,
)

@Composable
internal fun UnlinkedMentionsSection(editor: Editor, close: () -> Unit) {
    val model = editor.model
    var turn by remember { mutableIntStateOf(0) }
    var confirmingAll by remember { mutableStateOf(false) }

    val mentions by produceState(emptyList<DocMentionItem>(), editor.doc, editor.draft.text, model.docs, turn) {
        val title = editor.card.stem
        if (title.length < 2) {
            value = emptyList()
            return@produceState
        }
        val front = analyze(editor.draft.text).front
        val aliases = front?.fields
            ?.filter { it.key.lowercase() in setOf("aliases", "alias", "别名") }
            ?.flatMap { f ->
                when (val v = f.value) {
                    is FrontMatter.Value.Items -> v.values
                    is FrontMatter.Value.Text -> v.value.split(',', '，').map { it.trim() }.filter { it.isNotEmpty() }
                    else -> emptyList()
                }
            }.orEmpty()

        val peers = model.docs.filter { it.place == editor.card.place && it.id != editor.doc && it.original == null && model.isWritable(it.place) }
        val found = ArrayList<DocMentionItem>()
        for (peer in peers) {
            val raw = (model.keeping.find(peer.id) as? Editor)?.draft?.text
                ?: model.attempt { model.library.open(peer.id, isQuiet = true).text }
                ?: continue
            for (hit in Mentions.find(raw, title, aliases)) {
                found += DocMentionItem(peer, hit, aliases)
            }
        }
        value = found
    }

    if (mentions.isEmpty()) return

    Column(Modifier.fillMaxWidth().padding(top = 18.dp), Arrangement.spacedBy(6.dp)) {
        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            SectionTitle("提到但没连上（${mentions.size}）")
            TextButton({ confirmingAll = true }) { Text("全部连上") }
        }
        for (item in mentions.take(25)) {
            Row(
                Modifier.fillMaxWidth()
                    .clip(RoundedCornerShape(7.dp))
                    .background(look[Use.Sunk])
                    .padding(horizontal = 10.dp, vertical = 8.dp),
                Arrangement.spacedBy(8.dp),
                Alignment.CenterVertically,
            ) {
                Column(
                    Modifier.weight(1f).clickable {
                        close()
                        model.show(item.card.id, AppModel.Spot.Words(item.hit.range, isLit = true))
                    },
                    Arrangement.spacedBy(2.dp),
                ) {
                    Words(item.card.name, style(Voice.Ui, 13.5f, 600, Use.Ink))
                    Words(item.hit.markedLine.replace("‹", "【").replace("›", "】"), style(Voice.Ui, 12.5f, use = Use.Ink2), lines = 2)
                }
                TextButton({
                    model.act {
                        val opened = model.library.open(item.card.id, isQuiet = true)
                        val updated = Mentions.link(opened.text, item.hit.range.start, editor.card.stem, item.aliases)
                        if (updated != opened.text) {
                            val proposal = Proposal.Rewrite(item.card.id, listOf(Proposal.Patch(Span(0, opened.text.length), opened.text, updated)))
                            val report = model.library.carryOut(listOf(proposal))
                            model.tell(item.card.id)
                            model.complain("已连上「${item.card.name}」里的 1 处", AppModel.Remedy("撤销") {
                                model.act {
                                    model.library.undo(report)
                                    model.tell(item.card.id)
                                    turn++
                                }
                            })
                            turn++
                        }
                    }
                }) { Text("连上") }
            }
        }
    }

    if (confirmingAll) {
        val docCount = mentions.map { it.card.id }.distinct().size
        AlertDialog(
            onDismissRequest = { confirmingAll = false },
            confirmButton = {
                TextButton({
                    confirmingAll = false
                    val snapshot = mentions
                    model.act {
                        val proposals = ArrayList<Proposal>()
                        val byDoc = snapshot.groupBy { it.card.id }
                        for ((docId, list) in byDoc) {
                            val opened = model.library.open(docId, isQuiet = true)
                            val updated = Mentions.linkAll(opened.text, editor.card.stem, list.first().aliases)
                            if (updated != opened.text) {
                                proposals += Proposal.Rewrite(docId, listOf(Proposal.Patch(Span(0, opened.text.length), opened.text, updated)))
                            }
                        }
                        if (proposals.isNotEmpty()) {
                            val report = model.library.carryOut(proposals)
                            for (docId in byDoc.keys) model.tell(docId)
                            model.complain(
                                "已连上 ${report.changed.size} 篇里的 ${snapshot.size} 处",
                                AppModel.Remedy("撤销") {
                                    model.act {
                                        model.library.undo(report)
                                        for (docId in byDoc.keys) model.tell(docId)
                                        turn++
                                    }
                                },
                            )
                            turn++
                        }
                    }
                }) { Text("全部连上") }
            },
            dismissButton = { TextButton({ confirmingAll = false }) { Text("取消") } },
            title = { Text("全部连上？") },
            text = { Text("将修改 $docCount 篇笔记里的 ${mentions.size} 处文字为双链。") },
        )
    }
}
