package com.welape.markio.docs

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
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
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.look
import com.welape.markio.design.style

/** 列表里的一行，就地起名。回车、点到别处都算数，返回和 esc 是不要了。 */
@Composable
fun NameRow(glyph: Glyph, label: String, old: String, done: (String) -> Unit, modifier: Modifier = Modifier.padding(horizontal = 20.dp).heightIn(min = 52.dp), size: Float = 16.5f, icon: Dp = 28.dp, cancel: () -> Unit) {
    Row(modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
        Box(Modifier.width(icon), Alignment.CenterStart) { Icon(glyph, use = Use.Accent, size = icon - 6.dp) }
        NameField(label, old, size, Modifier.weight(1f), done, cancel)
    }
}

@Composable
private fun NameField(label: String, old: String, size: Float, modifier: Modifier, done: (String) -> Unit, cancel: () -> Unit) {
    // 带扩展名的只先选上前面那一截。
    var text by remember { mutableStateOf(TextFieldValue(old, TextRange(0, old.lastIndexOf('.').takeIf { it > 0 } ?: old.length))) }
    var isOver by remember { mutableStateOf(false) }
    var wasIn by remember { mutableStateOf(false) }
    val focus = remember { FocusRequester() }
    fun end(act: () -> Unit) { if (!isOver) { isOver = true; act() } }
    BackHandler { end(cancel) }
    BasicTextField(
        text, { text = it },
        modifier.border(1.5.dp, look[Use.Accent], RoundedCornerShape(minOf(look.skin.shape.radius, 8.dp))).padding(horizontal = 8.dp, vertical = 7.dp).focusRequester(focus)
            .onFocusChanged { if (it.isFocused) wasIn = true else if (wasIn) end { done(text.text) } }
            .onPreviewKeyEvent { if (it.key == Key.Escape && it.type == KeyEventType.KeyDown) true.also { end(cancel) } else false }
            .semantics { contentDescription = label },
        textStyle = style(Voice.Ui, size), singleLine = true, cursorBrush = SolidColor(look[Use.Accent]),
        keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done), keyboardActions = KeyboardActions { end { done(text.text) } },
    )
    LaunchedEffect(Unit) { focus.requestFocus() }
}
