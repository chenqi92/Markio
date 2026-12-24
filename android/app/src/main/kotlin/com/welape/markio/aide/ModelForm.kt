package com.welape.markio.aide

import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.welape.markio.ai.Assistant
import com.welape.markio.ai.Model
import com.welape.markio.ai.Provider
import com.welape.markio.ai.Shared
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.docs.SearchField
import com.welape.markio.find.Press
import com.welape.markio.shell.Choice
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ModelSheet(aide: Aide, close: () -> Unit) = ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.Page]) {
    Column(Modifier.imePadding().verticalScroll(rememberScrollState()).padding(horizontal = 24.dp).padding(bottom = 28.dp)) { ModelForm(aide) }
}

/** 接哪一家、地址、密钥、用哪个模型，填好了试一下。设置里和面板里是同一张。 */
@Composable
fun ModelForm(aide: Aide) = Column(Modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp)) {
    val choice = aide.choice
    val provider = aide.provider
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    var isPicking by remember { mutableStateOf(false) }
    var isListing by remember { mutableStateOf(false) }
    SectionTitle("模型")
    Box {
        Line("哪一家", provider?.name ?: "选一家") { isPicking = true }
        DropdownMenu(isPicking, { isPicking = false }) {
            if (provider != null) Choice("不用模型") { isPicking = false; scope.launch { aide.attempt { aide.rest() } } }
            for (one in Shared.providers) Choice(one.name, isOn = one == provider) { isPicking = false; scope.launch { aide.attempt { aide.assistant.choose(one) } } }
        }
    }
    if (provider == null) return@Column
    val base = aide.assistant.base(provider, choice)
    if (provider.isLocal) Address(aide, provider, base)
    val isKeyed = aide.assistant.isKeyed(provider, choice)
    if (isKeyed) Row(Modifier.fillMaxWidth().heightIn(min = 52.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
        Words("密钥", style(Voice.Ui, 15f), Modifier.weight(1f))
        Words("填好了", style(Voice.Ui, 14.5f, use = Use.Ink2))
        Press("去掉", use = Use.Bad) { scope.launch { aide.attempt { aide.setKey(provider, null) } } }
    } else Secret(aide, provider) { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(it))) }
    if (Assistant.isBare(base)) Note(Glyph.Unlocked, "这个地址没有加密，密钥和发出去的字会被同一网络里的人看到", Use.Need)
    val model = choice.models[provider.id]
    if (base.isNotEmpty() && (isKeyed || provider.isKeyless)) Line("用哪个", model?.name ?: "选一个") { isListing = true }
    if (aide.isReady) Trial(aide)
    NearbyRow(aide, provider)
    if (isListing) ModelsSheet(aide, provider, model?.id, isTalking = true, { isListing = false }) { one -> scope.launch { if (aide.attempt { aide.assistant.setModel(provider, one); true } == true) isListing = false } }
}

/** 左边是什么，右边是现在选的。 */
@Composable
internal fun Line(name: String, now: String, act: () -> Unit) = Row(
    Modifier.fillMaxWidth().clickable(role = Role.Button, onClick = act).heightIn(min = 52.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically,
) {
    Words(name, style(Voice.Ui, 15f))
    Words(now, style(Voice.Ui, 14.5f, use = Use.Ink2).copy(textAlign = TextAlign.End), Modifier.weight(1f), keepsTail = true)
    Icon(Glyph.Down, use = Use.Ink3, size = 18.dp)
}

@Composable
private fun Note(glyph: Glyph, text: String, use: Use) = Row(Modifier.padding(vertical = 4.dp).semantics { liveRegion = LiveRegionMode.Polite }, Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
    Icon(glyph, use = use, size = 20.dp)
    Words(text, style(Voice.Ui, 14f, use = use), lines = 5)
}

@Composable
private fun Address(aide: Aide, provider: Provider, base: String) {
    val scope = rememberCoroutineScope()
    var text by remember(provider, base) { mutableStateOf(base) }
    var trouble by remember(provider) { mutableStateOf<String?>(null) }
    fun save() { scope.launch { trouble = said { text = aide.move(provider, text) } } }
    Row(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
        OutlinedTextField(
            text, { text = it; trouble = null }, Modifier.weight(1f), singleLine = true, label = { Text("地址") }, isError = trouble != null,
            keyboardOptions = KeyboardOptions(KeyboardCapitalization.None, autoCorrectEnabled = false, keyboardType = KeyboardType.Uri, imeAction = ImeAction.Done), keyboardActions = KeyboardActions { save() },
        )
        if (text != base) Press("用它", text.isNotBlank()) { save() }
    }
    trouble?.let { Note(Glyph.Trouble, it, Use.Bad) }
}

@Composable
private fun Secret(aide: Aide, provider: Provider, open: (String) -> Unit) {
    val scope = rememberCoroutineScope()
    var key by remember(provider, aide.assistant.base(provider, aide.choice)) { mutableStateOf("") }
    var trouble by remember(provider) { mutableStateOf<String?>(null) }
    fun save() { if (key.isNotBlank()) scope.launch { trouble = said { aide.setKey(provider, key) } } }
    Row(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
        OutlinedTextField(
            key, { key = it; trouble = null }, Modifier.weight(1f), singleLine = true, label = { Text(if (provider.isKeyless) "密钥（可不填）" else "密钥") }, visualTransformation = PasswordVisualTransformation(),
            keyboardOptions = KeyboardOptions(KeyboardCapitalization.None, autoCorrectEnabled = false, keyboardType = KeyboardType.Password, imeAction = ImeAction.Done), keyboardActions = KeyboardActions { save() },
        )
        if (key.isNotBlank()) Press("存") { save() } else provider.keys?.let { address -> Press("去拿一个") { open(address) } }
    }
    trouble?.let { Note(Glyph.Trouble, it, Use.Bad) }
}

/** 发一句不带笔记的过去，看通不通。 */
@Composable
private fun Trial(aide: Aide) {
    val scope = rememberCoroutineScope()
    var trying by remember { mutableStateOf<Job?>(null) }
    var said by remember(aide.choice.provider, aide.choice.models, aide.choice.bases, aide.choice.keyed) { mutableStateOf<Pair<Boolean, String>?>(null) }
    Row(Modifier.heightIn(min = 52.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
        Press("试一下", trying == null) {
            said = null
            trying = scope.launch {
                try {
                    var isRight = false
                    val why = said {
                        val route = aide.assistant.route() ?: return@said
                        if (!aide.isReachable(route.base)) return@said
                        val failure = aide.assistant.tryOut(route)
                        if (failure != null) throw IllegalStateException(listOfNotNull(failure.say, failure.more).joinToString("\n"))
                        isRight = true
                    }
                    said = if (why != null) false to why else if (isRight) true to "通了" else null
                } finally {
                    trying = null
                }
            }
        }
        if (trying != null) CircularProgressIndicator(Modifier.size(18.dp), look[Use.Ink3], 2.dp)
        said?.let { (isRight, words) -> Note(if (isRight) Glyph.Check else Glyph.Trouble, words, if (isRight) Use.Ok else Use.Bad) }
    }
}

/** 做一件事，没做成的说是为什么，空的就是成了。 */
private suspend fun said(work: suspend () -> Unit): String? = try {
    work()
    null
} catch (stop: CancellationException) {
    throw stop
} catch (error: Exception) {
    error.message ?: "没做成"
}

/** 名单从对面拉来，能找；没有列出来的，照名字手填。`isTalking` 是要拿来说话的，不然是换算意思的。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ModelsSheet(aide: Aide, provider: Provider, now: String?, isTalking: Boolean, close: () -> Unit, pick: (Model) -> Unit) = ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.List]) {
    var words by remember { mutableStateOf("") }
    var all by remember { mutableStateOf<List<Model>?>(null) }
    var trouble by remember { mutableStateOf<String?>(null) }
    var turn by remember { mutableIntStateOf(0) }
    LaunchedEffect(turn) {
        trouble = null
        all = null
        trouble = said { if (aide.isReachable(aide.assistant.base(provider))) all = if (isTalking) aide.assistant.models(provider) else aide.assistant.measurers(provider) else all = emptyList() }
    }
    val asked = words.trim()
    // 名字打全了的排第一个，回车要的就是它。
    val shown = remember(all, asked) { all.orEmpty().filter { asked.isEmpty() || it.id.contains(asked, ignoreCase = true) || it.name.contains(asked, ignoreCase = true) }.sortedByDescending { it.id.equals(asked, ignoreCase = true) || it.name.equals(asked, ignoreCase = true) } }
    SearchField(words, "找，或者填模型的名字", isEager = false, {
        // 名单还没来的，不知道有没有这一个，先等着。
        if (asked.isNotEmpty() && (all != null || trouble != null)) pick(shown.firstOrNull() ?: Model(asked, asked, null))
    }) { words = it }
    LazyColumn(Modifier.heightIn(min = 320.dp), contentPadding = PaddingValues(bottom = 28.dp)) {
        trouble?.let { why ->
            item("没拉到") {
                Row(Modifier.padding(horizontal = 24.dp, vertical = 6.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
                    Box(Modifier.weight(1f)) { Note(Glyph.Trouble, why, Use.Bad) }
                    Press("再试") { turn++ }
                }
            }
        }
        if (all == null && trouble == null) item("等着") { Box(Modifier.fillMaxWidth().padding(24.dp), Alignment.Center) { CircularProgressIndicator(Modifier.size(20.dp), look[Use.Ink3], 2.dp) } }
        if (asked.isNotEmpty() && all.orEmpty().none { it.id == asked }) item("手填") { Named("用 $asked", null, false) { pick(Model(asked, asked, null)) } }
        items(shown, { it.id }) { model -> Named(model.name, model.room, model.id == now) { pick(model) } }
    }
}

@Composable
private fun Named(name: String, room: Int?, isOn: Boolean, act: () -> Unit) = Row(
    Modifier.fillMaxWidth().clickable(role = Role.Button, onClick = act).heightIn(min = 50.dp).padding(horizontal = 24.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically,
) {
    Words(name, style(Voice.Ui, 15.5f), Modifier.weight(1f), keepsTail = true)
    if (room != null) Words(if (room >= 1_000_000) "${room / 1_000_000}M" else "${room / 1000}K", digits(12.5f))
    if (isOn) Icon(Glyph.Check, use = Use.Accent, size = 20.dp)
}
