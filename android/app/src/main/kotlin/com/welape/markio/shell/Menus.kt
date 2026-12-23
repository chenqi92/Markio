package com.welape.markio.shell

import androidx.compose.foundation.layout.padding
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenuItem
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
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.style

/** 菜单里的一项。 */
@Composable
fun Choice(name: String, glyph: Glyph? = null, use: Use = Use.Ink, isOn: Boolean = false, act: () -> Unit) = DropdownMenuItem(
    { Words(name, style(Voice.Ui, 15f, 450, use)) }, act,
    leadingIcon = glyph?.let { { Icon(it, use = if (use == Use.Ink) Use.Ink2 else use, size = 22.dp) } },
    trailingIcon = if (isOn) ({ Icon(Glyph.Check, use = Use.Accent, size = 20.dp) }) else null,
)

@Composable
fun Split() = Hairline(Modifier.padding(vertical = 6.dp))

/** 问一个名字，原来的先全选上。 */
@Composable
fun NameDialog(title: String, old: String, close: () -> Unit, done: (String) -> Unit) {
    var name by remember { mutableStateOf(TextFieldValue(old, TextRange(0, old.length))) }
    val focus = remember { FocusRequester() }
    AlertDialog(
        close, { TextButton({ close(); done(name.text) }, enabled = name.text.isNotBlank()) { Text(title) } },
        dismissButton = { TextButton(close) { Text("取消") } },
        title = { Text(title) },
        text = {
            OutlinedTextField(name, { name = it }, Modifier.focusRequester(focus), singleLine = true)
            LaunchedEffect(Unit) { focus.requestFocus() }
        },
    )
}
