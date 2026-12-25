package com.welape.markio.find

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
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.selection.toggleable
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
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.isShiftPressed
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.TextFieldValue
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
import com.welape.markio.design.style
import com.welape.markio.text.Query

/** 正文上面那一条：找，和换。窄的地方开关另排一行。 */
@Composable
fun FindBar(finding: Finding, isLocked: Boolean, isNarrow: Boolean, modifier: Modifier = Modifier) {
    val now = look
    val focus = remember { FocusRequester() }
    LaunchedEffect(finding.calls) { focus.requestFocus() }
    val hasHits = finding.hits.isNotEmpty()
    Column(modifier.fillMaxWidth().background(now[Use.Bar]).clickable(enabled = false) {}.semantics { contentDescription = "查找" }) {
        Column(Modifier.padding(horizontal = if (isNarrow) 12.dp else 16.dp, vertical = 6.dp), Arrangement.spacedBy(6.dp)) {
            Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(4.dp), Alignment.CenterVertically) {
                FindField("查找内容", finding.query.words, { finding.query = finding.query.copy(words = it) }, Modifier.weight(1f).focusRequester(focus), finding.calls, { finding.go(it) }, finding::close) {
                    if (!isNarrow) QueryOptions(finding.query) { finding.query = it }
                }
                if (!isNarrow) { Summary(finding, Modifier.widthIn(min = 116.dp)); Scope(finding) }
                Tool(Glyph.Up, "上一处", isOn = hasHits) { finding.go(isBack = true) }
                Tool(Glyph.Down, "下一处", isOn = hasHits) { finding.go(isBack = false) }
                if (!isLocked) Tool(Glyph.Replace, "替换", isPicked = finding.isReplacing) { finding.isReplacing = !finding.isReplacing }
                Tool(Glyph.Close, "关上查找", act = finding::close)
            }
            if (isNarrow) Row(verticalAlignment = Alignment.CenterVertically) {
                QueryOptions(finding.query) { finding.query = it }
                Scope(finding)
                Spacer(Modifier.width(8.dp))
                Summary(finding, Modifier.weight(1f))
            }
            if (finding.isReplacing && !isLocked) Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(6.dp), Alignment.CenterVertically) {
                FindField("换成", finding.filler, { finding.filler = it }, Modifier.weight(1f), 0, { finding.replace() }, finding::close) {}
                Press("替换", finding.at >= 0) { finding.replace() }
                Press("全部替换", hasHits) { finding.replaceAll() }
            }
        }
        Hairline()
    }
}

@Composable
private fun Summary(finding: Finding, modifier: Modifier) =
    Words(finding.summary, digits(13f, if (finding.failure == null) Use.BarInk2 else Use.Bad), modifier.padding(horizontal = 4.dp).semantics { liveRegion = LiveRegionMode.Polite }, lines = 2)

@Composable
private fun Scope(finding: Finding) = Tool(Glyph.Within, "只在选中的里面找", isPicked = finding.scope != null, act = finding::toggleScope)

/** 要找的、要换成的。回车是下一处，按着 Shift 是上一处。`calls` 变了就把里面的字全选上。 */
@Composable
internal fun FindField(label: String, text: String, change: (String) -> Unit, modifier: Modifier, calls: Int, go: (isBack: Boolean) -> Unit, close: () -> Unit, inks: Triple<Use, Use, Use> = Triple(Use.Page, Use.Line, Use.Ink), trailing: @Composable () -> Unit) {
    val now = look
    var isIn by remember { mutableStateOf(false) }
    var value by remember { mutableStateOf(TextFieldValue(text)) }
    // 外面换了要找的字，这里跟上。
    if (value.text != text) value = TextFieldValue(text, TextRange(0, text.length))
    LaunchedEffect(calls) { value = value.copy(selection = TextRange(0, value.text.length)) }
    val shape = RoundedCornerShape(minOf(now.skin.shape.radius, 9.dp))
    Row(modifier.heightIn(min = 40.dp).background(now[inks.first], shape).border(if (isIn) 1.5.dp else 1.dp, now[if (isIn) Use.Accent else inks.second], shape).padding(start = 10.dp, end = 2.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.weight(1f), Alignment.CenterStart) {
            if (text.isEmpty()) Words(label, style(Voice.Ui, 15f, use = Use.Ink3))
            BasicTextField(
                value, { value = it; if (it.text != text) change(it.text) },
                Modifier.fillMaxWidth().onFocusChanged { isIn = it.isFocused }.semantics { contentDescription = label }.onPreviewKeyEvent {
                    if (it.type != KeyEventType.KeyDown) false else when (it.key) {
                        Key.Enter, Key.NumPadEnter -> true.also { _ -> go(it.isShiftPressed) }
                        Key.Escape -> true.also { close() }
                        else -> false
                    }
                },
                textStyle = style(Voice.Ui, 15f, use = inks.third), singleLine = true, cursorBrush = SolidColor(now[Use.Accent]),
                keyboardOptions = KeyboardOptions(KeyboardCapitalization.None, autoCorrectEnabled = false, imeAction = ImeAction.Search), keyboardActions = KeyboardActions { go(false) },
            )
        }
        trailing()
    }
}

/** 怎么找的三个小开关。一篇里找和全库找用的是同一组。 */
@Composable
fun QueryOptions(query: Query, on: Use = Use.Wash, onInk: Use = Use.WashInk, off: Use = Use.Ink2, change: (Query) -> Unit) = Row {
    @Composable fun Option(name: String, sign: String, isOn: Boolean, line: TextDecoration? = null, act: () -> Unit) = Box(
        Modifier.size(36.dp).padding(3.dp).clip(RoundedCornerShape(6.dp)).background(if (isOn) look[on] else look[on].copy(alpha = 0f)).toggleable(isOn, role = Role.Checkbox) { act() }.semantics { contentDescription = name },
        Alignment.Center,
    ) { Words(sign, style(Voice.Mono, 13f, 500, if (isOn) onInk else off).copy(textDecoration = line)) }
    Option("区分大小写", "Aa", query.isCaseSensitive) { change(query.copy(isCaseSensitive = !query.isCaseSensitive)) }
    Option("整个词", "ab", query.isWholeWord, TextDecoration.Underline) { change(query.copy(isWholeWord = !query.isWholeWord)) }
    Option("正则", ".*", query.isRegex) { change(query.copy(isRegex = !query.isRegex)) }
}

/** 一个图标钮，`isPicked` 是开着。 */
@Composable
internal fun Tool(glyph: Glyph, name: String, isOn: Boolean = true, isPicked: Boolean = false, inks: Triple<Use, Use, Use> = Triple(Use.Wash, Use.WashInk, Use.Ink2), act: () -> Unit) = Box(
    Modifier.size(38.dp).padding(2.dp).clip(RoundedCornerShape(8.dp)).background(if (isPicked) look[inks.first] else look[inks.first].copy(alpha = 0f)).clickable(enabled = isOn, role = Role.Button, onClick = act)
        .semantics { contentDescription = name }.alpha(if (isOn) 1f else 0.35f),
    Alignment.Center,
) { Icon(glyph, use = if (isPicked) inks.second else inks.third, size = 20.dp) }

internal enum PressTier { Lead, Normal, Chip, Quiet }

/** 按主次四阶区分体量的文字钮：主动作高一档实色突出，次动作细框，辅助用小胶囊，取消重来无框退让。 */
@Composable
internal fun Press(name: String, isOn: Boolean = true, use: Use = Use.Accent, tier: PressTier = PressTier.Normal, act: () -> Unit) {
    val now = look
    val height = when (tier) {
        PressTier.Lead -> 38.dp
        PressTier.Normal -> 32.dp
        PressTier.Chip -> 27.dp
        PressTier.Quiet -> 27.dp
    }
    val radius = when (tier) {
        PressTier.Lead -> minOf(now.skin.shape.radius + 2.dp, 11.dp)
        PressTier.Normal -> minOf(now.skin.shape.radius, 8.dp)
        PressTier.Chip -> 999.dp
        PressTier.Quiet -> 6.dp
    }
    val hPad = when (tier) {
        PressTier.Lead -> 16.dp
        PressTier.Normal -> 12.dp
        PressTier.Chip -> 10.dp
        PressTier.Quiet -> 8.dp
    }
    val shape = RoundedCornerShape(radius)
    val mod = when (tier) {
        PressTier.Lead -> Modifier.height(height).clip(shape).background(now[Use.Accent], shape)
        PressTier.Normal -> Modifier.height(height).clip(shape).background(now[Use.Raised], shape).border(1.dp, now[Use.Edge], shape)
        PressTier.Chip -> Modifier.height(height).clip(shape).background(now[Use.Sunk], shape).border(0.75.dp, now[Use.Line], shape)
        PressTier.Quiet -> Modifier.height(height).clip(shape)
    }
    val fontSize = when (tier) {
        PressTier.Lead -> 14.5f
        PressTier.Normal -> 13.5f
        PressTier.Chip, PressTier.Quiet -> 12.5f
    }
    val weight = when (tier) {
        PressTier.Lead -> 650
        PressTier.Normal, PressTier.Chip -> 550
        PressTier.Quiet -> 500
    }
    val ink = when (tier) {
        PressTier.Lead -> Use.OnAccent
        PressTier.Quiet -> Use.Ink2
        PressTier.Chip -> Use.Ink2
        PressTier.Normal -> use
    }
    Box(
        mod.clickable(enabled = isOn, role = Role.Button, onClick = act).alpha(if (isOn) 1f else 0.4f).padding(horizontal = hPad),
        Alignment.Center,
    ) { Words(name, style(Voice.Ui, fontSize, weight, ink)) }
}
