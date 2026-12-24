package com.welape.markio.aide

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import com.welape.markio.ai.Assistant
import com.welape.markio.ai.Model
import com.welape.markio.ai.Nearness
import com.welape.markio.ai.Provider
import com.welape.markio.ai.Shared
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.style
import com.welape.markio.find.Press
import com.welape.markio.library.Library
import com.welape.markio.library.Trouble
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** 意思相近的也找得到：什么时候算，停没停。头一遍要很久，跟着应用活着，切走再回来接着算。 */
@Stable
class Nearby(private val aide: Aide, private val assistant: Assistant, private val library: Library, private val scope: CoroutineScope) {
    var state by mutableStateOf<Nearness.State>(Nearness.State.Off); private set

    /** 人按了停。记着的，应用被收走再开也还是停着。 */
    var isStopped by mutableStateOf(false); private set
    private var job: Job? = null

    /** 算着的时候又改了，这一趟完了再来一趟。 */
    private var isDue = false
    private var isResting = false
    val isOn get() = aide.choice.near != null

    init { scope.launch { assistant.nearness.state.collect { state = it } } }

    /** 上次没算完的接着算，人按了停的不算。 */
    fun begin() {
        isStopped = assistant.choice.value.near?.isPaused == true
        if (isOn && !isStopped) run()
    }

    private fun hold(isPaused: Boolean) { scope.launch { aide.attempt { assistant.holdNear(isPaused) } } }

    /** 用这个模型算。人已经答应把整个库发过去了。 */
    fun turnOn(provider: Provider, model: Model) {
        scope.launch {
            aide.attempt {
                if (!aide.isReachable(assistant.base(provider))) return@attempt
                quit()
                assistant.setNear(provider, model)
                run()
            }
        }
    }

    /** 关掉，算好的也删掉。 */
    fun turnOff() {
        scope.launch {
            aide.attempt {
                quit()
                assistant.dropNear()
                isStopped = false
            }
        }
    }

    /** 停在这里，算好的留着。 */
    fun stop() {
        isStopped = true
        job?.cancel()
        hold(true)
    }

    /** 地址、密钥动过了，照新的重新看能不能算。不能算的说为什么。 */
    suspend fun recheck() {
        quit()
        if (assistant.choice.value.near != null && !isStopped) run()
    }

    private suspend fun quit() { job?.let { it.cancel(); it.join() } }

    /** 上一趟没做成的。断网这些过一会儿自己会好，密钥、余额这些要等人来管。 */
    private val failed get() = state as? Nearness.State.Failed

    /** 笔记变了，歇一会儿再跟上，正写着的一段不用改一个字算一次。 */
    fun follow() { if (isOn && !isStopped && failed?.isPassing != false) run(CALM) }

    /** 网通了、切回来了，上次断在半路的接着算，不等人再写什么。 */
    fun resume() { if (isOn && !isStopped && failed?.isPassing == true) run() }

    fun run(after: Long = 0) {
        if (isStopped) hold(false)
        isStopped = false
        if (job?.isActive == true) {
            // 还在歇着的，叫它马上开始就不再歇。
            if (after > 0 || !isResting) return Unit.also { isDue = true }
            job?.cancel()
        }
        isResting = after > 0
        job = scope.launch {
            delay(after)
            isResting = false
            do {
                isDue = false
                // 为什么没做成，状态里写着。
                try { assistant.nearness.build(library) } catch (_: Trouble) { break }
                if (isDue) delay(CALM)
            } while (isDue)
        }
    }

    private companion object { const val CALM = 20_000L }
}

/** 设置里的那一行：开关，用哪个算，算到哪里了。 */
@Composable
internal fun NearbyRow(aide: Aide, current: Provider) {
    val near = aide.near
    val now = aide.choice.near
    val provider = now?.let { Shared.provider(it.provider) } ?: current
    if (now == null && !(aide.isReady && provider.canMeasure)) return
    var isListing by remember { mutableStateOf(false) }
    var asking by remember { mutableStateOf<Model?>(null) }
    var isLeaving by remember { mutableStateOf(false) }
    Row(
        Modifier.fillMaxWidth().toggleable(now != null, role = Role.Switch) { if (it) isListing = true else isLeaving = true }.heightIn(min = 52.dp),
        Arrangement.SpaceBetween, Alignment.CenterVertically,
    ) {
        Words("意思相近的也找", style(Voice.Ui, 15f))
        Switch(now != null, null)
    }
    if (now != null) {
        Line("用哪个算", if (provider == current) now.model.name else "${provider.name}，${now.model.name}") { isListing = true }
        Progress(near)
    }
    if (isListing) ModelsSheet(aide, provider, now?.model?.id, isTalking = false, { isListing = false }) { asking = it; isListing = false }
    asking?.let { model ->
        val host = aide.assistant.host(provider)
        AlertDialog(
            { asking = null }, { TextButton({ asking = null; near.turnOn(provider, model) }) { Text("开") } }, dismissButton = { TextButton({ asking = null }) { Text("取消") } },
            title = { Text("发到 $host？") }, text = { Text("整个库的字会发到 $host") },
        )
    }
    if (isLeaving) AlertDialog(
        { isLeaving = false }, { TextButton({ isLeaving = false; near.turnOff() }) { Text("关") } }, dismissButton = { TextButton({ isLeaving = false }) { Text("取消") } },
        title = { Text("关掉？") }, text = { Text("算好的会删掉，再开要重新算") },
    )
}

@Composable
private fun Progress(near: Nearby) = Row(Modifier.fillMaxWidth().heightIn(min = 44.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
    val state = near.state
    val (words, act) = when {
        state is Nearness.State.Failed -> state.why to "再试"
        state is Nearness.State.Done -> if (state.left > 0) "%,d 篇算好了，%,d 篇它不收".format(state.count, state.left) to "再试" else "%,d 篇都算好了".format(state.count) to null
        near.isStopped -> (if (state is Nearness.State.Working) "停在 %,d / %,d 篇".format(state.done, state.total) else "停下了") to "接着算"
        state is Nearness.State.Working -> "算了 %,d / %,d 篇".format(state.done, state.total) to "停"
        else -> "正在看有哪些" to "停"
    }
    if (state is Nearness.State.Failed) Words(words, style(Voice.Ui, 14f, use = Use.Bad), Modifier.weight(1f), lines = 4) else Words(words, digits(14f, if (act == null) Use.Ok else Use.Ink2), Modifier.weight(1f))
    if (act != null) Press(act) { if (act == "停") near.stop() else near.run() }
}
