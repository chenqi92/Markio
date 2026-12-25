package com.welape.markio.editor

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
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
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Backdrop
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.glass
import com.welape.markio.design.look
import com.welape.markio.design.pointerHover
import com.welape.markio.design.style
import com.welape.markio.library.DocCard
import com.welape.markio.model.AppModel
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Split
import com.welape.markio.text.Block
import com.welape.markio.text.Link
import com.welape.markio.text.TableEdit
import java.net.URI

/** 点工具条里的“表格”弹出的 8×8 网格，划几格或点哪一格就建几行几列的空表。 */
@Composable
internal fun TableGridPickerPopup(isOpen: Boolean, close: () -> Unit, onPick: (rows: Int, cols: Int) -> Unit) {
    var hoverRow by remember(isOpen) { mutableIntStateOf(2) }
    var hoverCol by remember(isOpen) { mutableIntStateOf(3) }
    val now = look
    DropdownMenu(isOpen, close) {
        Column(Modifier.padding(horizontal = 14.dp, vertical = 10.dp), Arrangement.spacedBy(8.dp), Alignment.CenterHorizontally) {
            Words("$hoverRow × $hoverCol", digits(13.5f, Use.Ink))
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                for (r in 1..8) {
                    Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                        for (c in 1..8) {
                            val lit = r <= hoverRow && c <= hoverCol
                            val shape = RoundedCornerShape(3.dp)
                            Box(
                                Modifier.size(20.dp)
                                    .clip(shape)
                                    .background(if (lit) now[Use.Accent].copy(alpha = 0.24f) else now[Use.Sunk])
                                    .border(1.dp, if (lit) now[Use.Accent] else now[Use.Edge], shape)
                                    .pointerHover(now[Use.Accent].copy(alpha = 0.35f), shape)
                                    .clickable(role = Role.Button) {
                                        hoverRow = r
                                        hoverCol = c
                                        close()
                                        onPick(r, c)
                                    }
                                    .semantics { contentDescription = "${r}行${c}列" },
                            )
                        }
                    }
                }
            }
        }
    }
}

/** 光标进了表格时，键盘上方格式条换成表格操作条：上一格、下一格、加行、加列、对齐、挪动、删除、撤销。 */
@Composable
internal fun TableActionStrip(editor: Editor, located: TableEdit.Located, backdrop: Backdrop, leaveTable: () -> Unit) {
    var menu by remember { mutableStateOf("") }
    val closeMenu = { menu = "" }
    Row(
        Modifier.widthIn(max = 760.dp).height(52.dp).glass(backdrop, 26.dp).horizontalScroll(rememberScrollState()).padding(horizontal = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(2.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        StripTextButton("上一格") { editor.stepTableCell(false) }
        StripTextButton("下一格") { editor.stepTableCell(true) }
        StripTextButton("+行") { editor.applyTable(TableEdit.Action.InsertRow(TableEdit.Direction.Below)) }
        StripTextButton("+列") { editor.applyTable(TableEdit.Action.InsertColumn(TableEdit.Direction.Right)) }

        Box {
            StripTextButton("对齐") { menu = "对齐" }
            DropdownMenu(menu == "对齐", closeMenu) {
                Choice("左对齐") { closeMenu(); editor.applyTable(TableEdit.Action.Align(TableEdit.Alignment.Left)) }
                Choice("居中") { closeMenu(); editor.applyTable(TableEdit.Action.Align(TableEdit.Alignment.Center)) }
                Choice("右对齐") { closeMenu(); editor.applyTable(TableEdit.Action.Align(TableEdit.Alignment.Right)) }
                Choice("默认对齐") { closeMenu(); editor.applyTable(TableEdit.Action.Align(TableEdit.Alignment.None)) }
            }
        }

        Box {
            StripTextButton("调整") { menu = "调整" }
            DropdownMenu(menu == "调整", closeMenu) {
                if (located.pos.row > 0) {
                    Choice("上方插入一行") { closeMenu(); editor.applyTable(TableEdit.Action.InsertRow(TableEdit.Direction.Above)) }
                }
                Choice("下方插入一行") { closeMenu(); editor.applyTable(TableEdit.Action.InsertRow(TableEdit.Direction.Below)) }
                Choice("左侧插入一列") { closeMenu(); editor.applyTable(TableEdit.Action.InsertColumn(TableEdit.Direction.Left)) }
                Choice("右侧插入一列") { closeMenu(); editor.applyTable(TableEdit.Action.InsertColumn(TableEdit.Direction.Right)) }
                Split()
                if (located.pos.row > 1) {
                    Choice("这一行上移") { closeMenu(); editor.applyTable(TableEdit.Action.MoveRow(TableEdit.Direction.Up)) }
                }
                Choice("这一行下移") { closeMenu(); editor.applyTable(TableEdit.Action.MoveRow(TableEdit.Direction.Down)) }
                if (located.pos.column > 0) {
                    Choice("这一列左移") { closeMenu(); editor.applyTable(TableEdit.Action.MoveColumn(TableEdit.Direction.Left)) }
                }
                Choice("这一列右移") { closeMenu(); editor.applyTable(TableEdit.Action.MoveColumn(TableEdit.Direction.Right)) }
                Split()
                if (located.pos.row > 0) {
                    Choice("删除这一行", Glyph.Bin, Use.Bad) { closeMenu(); editor.applyTable(TableEdit.Action.RemoveRow) }
                }
                Choice("删除这一列", Glyph.Bin, Use.Bad) { closeMenu(); editor.applyTable(TableEdit.Action.RemoveColumn) }
                Choice("删除整张表", Glyph.Bin, Use.Bad) { closeMenu(); editor.deleteCurrentTable() }
            }
        }

        Box(
            Modifier.size(42.dp, 48.dp)
                .clickable(enabled = editor.canUndo, role = Role.Button) { editor.undo() }
                .semantics { contentDescription = "撤销" }
                .alpha(if (editor.canUndo) 1f else 0.35f),
            Alignment.Center,
        ) { Icon(Glyph.Undo, use = Use.BarInk, size = 21.dp) }

        StripTextButton("排版", isAccent = true, act = leaveTable)
    }
}

@Composable
private fun StripTextButton(title: String, isAccent: Boolean = false, act: () -> Unit) = Box(
    Modifier.height(46.dp).clickable(role = Role.Button, onClick = act).padding(horizontal = 10.dp),
    Alignment.Center,
) {
    Words(title, style(Voice.Ui, 14f, 550, if (isAccent) Use.Accent else Use.BarInk))
}

/** 段落左侧长按或菜单调出的块级操作弹层：整段上移/下移、复制一份、转成标题/列表/引用/代码块、拷贝这节链接、删除；若是代码块还带复制代码与改语言。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun BlockActionSheet(editor: Editor, place: Int, onChangeCodeLang: () -> Unit, close: () -> Unit) = ModalBottomSheet(close, containerColor = look[Use.List]) {
    val context = LocalContext.current
    val block = remember(place, editor.draft.text) { editor.blockAt(place) }
    var showsConvert by remember { mutableStateOf(false) }
    Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(start = 20.dp, end = 20.dp, bottom = 28.dp)) {
        SectionTitle(if (showsConvert) "转成" else "这一段", Modifier.padding(bottom = 8.dp))
        if (showsConvert) {
            for (kind in BlockConvertKind.entries) {
                SheetActionRow(kind.title) {
                    close()
                    editor.convertBlock(place, kind)
                }
            }
            Hairline(Modifier.padding(vertical = 6.dp))
            SheetActionRow("返回") { showsConvert = false }
        } else {
            if (block?.kind == Block.Kind.CODE) {
                SheetActionRow("复制代码", Glyph.Copy) { close(); editor.copyCodeBlock(context, place) }
                if (!editor.isLocked) {
                    SheetActionRow("改代码语言…", Glyph.Code) { close(); onChangeCodeLang() }
                }
                Hairline(Modifier.padding(vertical = 6.dp))
            }
            if (!editor.isLocked) {
                SheetActionRow("整段上移", Glyph.Up) { close(); editor.moveBlock(place, up = true) }
                SheetActionRow("整段下移", Glyph.Down) { close(); editor.moveBlock(place, up = false) }
                SheetActionRow("再来一段", Glyph.Copy) { close(); editor.duplicateBlock(place) }
                SheetActionRow("转成标题 / 列表 / 引用 / 代码…", Glyph.Heading) { showsConvert = true }
            }
            SheetActionRow("拷贝指向这一节的链接", Glyph.Link) { close(); editor.copySectionLink(context, place) }
            if (!editor.isLocked) {
                Hairline(Modifier.padding(vertical = 6.dp))
                SheetActionRow("删掉这一段", Glyph.Bin, Use.Bad) { close(); editor.deleteBlock(place) }
            }
        }
    }
}

@Composable
private fun SheetActionRow(title: String, glyph: Glyph? = null, use: Use = Use.Ink, act: () -> Unit) = Row(
    Modifier.fillMaxWidth().clickable(role = Role.Button, onClick = act).heightIn(min = 48.dp).padding(horizontal = 4.dp),
    Arrangement.spacedBy(12.dp),
    Alignment.CenterVertically,
) {
    if (glyph != null) Icon(glyph, use = if (use == Use.Ink) Use.Ink2 else use, size = 21.dp)
    Words(title, style(Voice.Ui, 15.5f, 450, use), Modifier.weight(1f))
}

/** 改代码块语言。 */
@Composable
internal fun CodeLanguageDialog(editor: Editor, place: Int, close: () -> Unit) {
    val common = remember { listOf("kotlin", "swift", "csharp", "go", "python", "javascript", "typescript", "rust", "java", "sql", "bash", "json", "yaml", "html", "css", "") }
    var lang by remember { mutableStateOf("") }
    AlertDialog(
        onDismissRequest = close,
        confirmButton = {
            TextButton({ close(); editor.setCodeBlockLanguage(place, lang) }) { Text("确定") }
        },
        dismissButton = { TextButton(close) { Text("取消") } },
        title = { Text("代码语言") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedTextField(lang, { lang = it }, Modifier.fillMaxWidth(), singleLine = true, placeholder = { Text("如 kotlin、swift、go") })
                Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), Arrangement.spacedBy(6.dp)) {
                    for (preset in common.filter { it.isNotEmpty() }) {
                        Box(
                            Modifier.clip(RoundedCornerShape(6.dp))
                                .background(look[Use.Sunk])
                                .clickable { close(); editor.setCodeBlockLanguage(place, preset) }
                                .padding(horizontal = 10.dp, vertical = 6.dp),
                        ) { Words(preset, style(Voice.Mono, 13f, use = Use.Ink2)) }
                    }
                }
            }
        },
    )
}

/** 编辑链接目标或取消链接。 */
@Composable
internal fun LinkEditDialog(editor: Editor, link: Link, close: () -> Unit) {
    var target by remember(link) { mutableStateOf(link.target) }
    AlertDialog(
        onDismissRequest = close,
        confirmButton = {
            TextButton(
                { close(); editor.editLinkTarget(link, target) },
                enabled = target.isNotBlank(),
            ) { Text("保存") }
        },
        dismissButton = {
            if (!editor.isLocked) {
                TextButton({ close(); editor.unlinkAt(link) }) { Text("取消链接", color = look[Use.Bad]) }
            }
            TextButton(close) { Text("关闭") }
        },
        title = { Text("编辑链接") },
        text = {
            OutlinedTextField(target, { target = it }, Modifier.fillMaxWidth(), singleLine = true)
        },
    )
}

/** 图片操作对话框：调整显示宽度（写入 `![图|300](…)` / `![[图|300]]`）、拷贝地址、外链图片按域名放行。 */
@Composable
internal fun ImageOptionsDialog(editor: Editor, target: String, place: Int, close: () -> Unit) {
    val context = LocalContext.current
    val host = remember(target) {
        if ("://" in target) runCatching { URI(target).host?.lowercase() }.getOrNull() else null
    }
    val presets = listOf(240 to "小 (240)", 360 to "中 (360)", 480 to "大 (480)", 640 to "宽 (640)", null to "原大")
    AlertDialog(
        onDismissRequest = close,
        confirmButton = { TextButton(close) { Text("关闭") } },
        title = { Text("图片") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (!editor.isLocked) {
                    Words("显示宽度", style(Voice.Ui, 13f, 600, Use.Ink2))
                    Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), Arrangement.spacedBy(6.dp)) {
                        for ((w, label) in presets) {
                            Box(
                                Modifier.clip(RoundedCornerShape(7.dp))
                                    .background(look[Use.Sunk])
                                    .clickable {
                                        close()
                                        editor.setImageWidth(place, w)
                                    }
                                    .padding(horizontal = 11.dp, vertical = 8.dp),
                            ) {
                                Words(label, style(Voice.Ui, 13.5f, 500, Use.Ink))
                            }
                        }
                    }
                }
                if (!host.isNullOrEmpty()) {
                    val allowed = host in editor.model.sight.allowedImageDomains
                    TextButton({
                        if (allowed) {
                            editor.model.sight.allowedImageDomains = editor.model.sight.allowedImageDomains - host
                        } else {
                            editor.model.sight.allowImageDomain(host)
                            editor.pictures.allowAndReloadDomain(host)
                        }
                        close()
                    }) {
                        Text(if (allowed) "不再自动加载 $host 的图片" else "总是加载 $host 的图片")
                    }
                }
                TextButton({
                    context.getSystemService(android.content.ClipboardManager::class.java)
                        ?.setPrimaryClip(android.content.ClipData.newPlainText("image", target))
                    editor.model.said = "已拷贝图片地址"
                    close()
                }) { Text("拷贝图片地址") }
            }
        },
    )
}

/** 手机/平板长按站内双链弹出的小卡片预览，不离开正写着的这一篇。 */
@Composable
internal fun WikilinkPreviewDialog(editor: Editor, goal: Goal, close: () -> Unit) {
    val model = editor.model
    val preview by produceState<Pair<DocCard, String>?>(null, goal) {
        val card = model.attempt { model.library.follow(goal.target, editor.doc) }?.firstOrNull() ?: return@produceState
        val raw = model.attempt { model.library.open(card.id, isQuiet = true).text } ?: return@produceState
        val body = com.welape.markio.library.EmbedResolver.extractSection(raw, goal.anchor).ifEmpty { card.excerpt }
        value = card to body.take(600)
    }
    AlertDialog(
        onDismissRequest = close,
        confirmButton = {
            val pair = preview
            if (pair != null) {
                TextButton({
                    close()
                    val spot = goal.anchor?.let(AppModel.Spot::Heading)
                    model.show(pair.first.id, spot)
                }) { Text("打开") }
            }
        },
        dismissButton = { TextButton(close) { Text("收起") } },
        title = {
            val title = preview?.first?.name ?: goal.target
            Text(if (goal.anchor.isNullOrEmpty()) title else "$title · ${goal.anchor}")
        },
        text = {
            val body = preview?.second
            if (body == null) {
                Words("找不到“${goal.target}”", style(Voice.Ui, 14f, use = Use.Ink3))
            } else {
                Column(Modifier.heightIn(max = 260.dp).verticalScroll(rememberScrollState())) {
                    Words(body, style(Voice.Text, 14.5f, use = Use.Ink, leading = 1.55f), lines = 16)
                }
            }
        },
    )
}
