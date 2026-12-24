package com.welape.markio.editor

import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import com.welape.markio.design.Glyph
import com.welape.markio.library.Coding
import com.welape.markio.shell.Act
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Split
import com.welape.markio.text.LineTool
import com.welape.markio.text.TextCodec

/** 一行一行的事，分成几组。没选中就对整篇，选中了只管碰到的行；上移下移这些只管光标在的那一行。 */
val LINE_TOOLS = listOf(
    listOf(LineTool.MOVE_UP to "上移", LineTool.MOVE_DOWN to "下移", LineTool.DUPLICATE to "再来一行", LineTool.DELETE to "删掉这一行", LineTool.JOIN to "接成一行", LineTool.COMMENT to "加上或去掉注释"),
    listOf(
        LineTool.SORT to "从小到大排", LineTool.SORT_DOWN to "从大到小排", LineTool.SORT_NUMBER to "按数字从小到大排", LineTool.SORT_NUMBER_DOWN to "按数字从大到小排",
        LineTool.SORT_LENGTH to "短的在前", LineTool.SORT_LENGTH_DOWN to "长的在前", LineTool.REVERSE to "倒过来",
    ),
    listOf(LineTool.UNIQUE to "去掉重复的行", LineTool.DROP_BLANK to "去掉空行", LineTool.TRIM to "去掉行尾的空格", LineTool.TABS_TO_SPACES to "制表符换成空格", LineTool.SPACES_TO_TABS to "空格换成制表符"),
    listOf(LineTool.UPPER to "改成大写", LineTool.LOWER to "改成小写", LineTool.TITLE to "每个词头大写"),
)

@Composable
internal fun LineChoices(editor: Editor, close: () -> Unit) {
    for (group in LINE_TOOLS) {
        for ((tool, name) in group) Choice(name) { close(); editor.run(tool) }
        Split()
    }
    for (act in Act.flags) if (act.need.holds(editor.model)) Choice(act.name) { close(); act.run(Act.Hands(editor.model, null, editor)) }
}

/** 改存成别的编码，或者照别的编码重新读。 */
@Composable
internal fun EncodingChoices(editor: Editor, close: () -> Unit) {
    var isReading by remember { mutableStateOf(false) }
    val model = editor.model
    if (isReading) for (own in TextCodec.Encoding.entries) Choice(own.title) { close(); model.finish { editor.reread(own) } } else {
        if (!editor.isLocked) {
            for (own in TextCodec.Encoding.entries) Choice("存成 ${own.title}", isOn = editor.coding.encoding == own) { close(); model.finish { editor.recode(Coding(own, editor.coding.newline)) } }
            Split()
        }
        Choice("照别的编码重新读…", Glyph.Sync) { isReading = true }
    }
}

@Composable
internal fun NewlineChoices(editor: Editor, close: () -> Unit) {
    if (!editor.isLocked) for (own in listOf(TextCodec.Newline.LF, TextCodec.Newline.CRLF)) Choice("换行 ${own.title}", isOn = editor.coding.newline == own) { close(); editor.model.finish { editor.recode(Coding(editor.coding.encoding, own)) } }
}

/** 跳到第几行：`12` 或者 `12:8`。 */
@Composable
internal fun LineDialog(editor: Editor, close: () -> Unit) {
    var text by remember { mutableStateOf("") }
    val focus = remember { FocusRequester() }
    val goal = place(text)
    fun go() { goal?.let { (line, column) -> close(); editor.go(line, column) } }
    AlertDialog(
        close, { TextButton(::go, enabled = goal != null) { Text("跳过去") } },
        dismissButton = { TextButton(close) { Text("取消") } }, title = { Text("跳到第几行") },
        text = {
            OutlinedTextField(
                text, { text = it }, Modifier.focusRequester(focus), singleLine = true, label = { Text("1 到 ${editor.draft.lines.count}") },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Decimal, imeAction = ImeAction.Go), keyboardActions = KeyboardActions { go() },
            )
            LaunchedEffect(Unit) { focus.requestFocus() }
        },
    )
}

/** `12`、`12:8`、`12.8` 都认，数字键盘上不一定打得出冒号。 */
internal fun place(text: String): Pair<Int, Int>? {
    val parts = text.split(':', '：', ' ', ',', '.').filter { it.isNotEmpty() }.map { it.toIntOrNull() ?: return null }
    return if (parts.isEmpty() || parts.size > 2) null else parts[0] to (parts.getOrNull(1) ?: 1)
}
