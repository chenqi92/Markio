package com.welape.markio.aide

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.ai.Answer
import com.welape.markio.ai.Citations
import com.welape.markio.ai.Cite
import com.welape.markio.ai.Exchange
import com.welape.markio.ai.Heard
import com.welape.markio.ai.Proposed
import com.welape.markio.ai.Slices
import com.welape.markio.ai.Source
import com.welape.markio.ai.Speaking
import com.welape.markio.math.MathLayout
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 正在说的一条。网络那边随到随收，屏幕隔一会儿来看一眼，来得再碎也不会一个字画一遍。 */
@Stable
class Live(from: Source, private val cites: List<Cite> = emptyList()) {
    private val speaking = Speaking(from, cites)
    private val said = Pile { Citations.mark(it, cites) }
    private val thought = Pile { it }

    /** 排成几截的回答，只有最后一截会变。 */
    var parts by mutableStateOf(emptyList<String>()); private set

    /** 想了几秒，零是没有想过。 */
    var seconds by mutableIntStateOf(0); private set
    var hasThought by mutableStateOf(false); private set
    var isThinking by mutableStateOf(false); private set
    var steps by mutableStateOf(emptyList<String>()); private set
    var proposals by mutableStateOf(emptyList<Proposed>()); private set

    /** 想的是什么，点开了才搬过来。 */
    var isUnfolded by mutableStateOf(false)
    var thoughts by mutableStateOf(emptyList<String>()); private set

    /** 一头长、一头排。定下来的几截只收拾一次。 */
    private class Pile(private val mark: (String) -> String) {
        private val slices = Slices()
        private val closed = ArrayList<String>()
        private var seen = 0

        /** 多了字就给一份新的，没多是空的。 */
        fun take(all: StringBuilder): List<String>? {
            if (all.length == seen) return null
            slices.add(all.substring(seen))
            seen = all.length
            for (at in closed.size until slices.closed.size) closed += mark(slices.closed[at])
            return closed + listOf(mark(slices.tail)).filter { it.isNotBlank() }
        }
    }

    /** 现在说到哪里了，搬到屏幕上。 */
    private fun look() = synchronized(speaking) {
        said.take(speaking.text)?.let { parts = it }
        if (speaking.thinking.isNotEmpty()) {
            hasThought = true
            seconds = speaking.seconds
            isThinking = speaking.text.isEmpty() && !speaking.isOver
            if (isUnfolded) thought.take(speaking.thinking)?.let { thoughts = it }
        }
        if (speaking.isStepped(steps.size, proposals.size)) speaking.answer().let { steps = it.steps; proposals = it.proposals }
    }

    /** 听到说完。停下来的话已经出来的字留着，照样有一份回答。 */
    suspend fun listen(flow: Flow<Heard>, tick: (Answer) -> Unit = {}): Answer {
        try {
            coroutineScope {
                val ticking = launch {
                    var turn = 0
                    while (true) {
                        delay(TICK)
                        look()
                        if (++turn % SAVE == 0) tick(answer())
                    }
                }
                withContext(Dispatchers.Default) {
                    var isWarm = false
                    flow.collect { one ->
                        // 头一次见到公式，趁还没画先把字库备好。
                        if (!isWarm && one is Heard.Text && '$' in one.text) { isWarm = true; MathLayout.warm() }
                        synchronized(speaking) { speaking.hear(one) }
                    }
                }
                ticking.cancel()
            }
        } catch (stop: CancellationException) {
            synchronized(speaking) { speaking.stop() }
            look()
            throw stop
        }
        look()
        return answer()
    }

    fun answer(): Answer = synchronized(speaking) { speaking.answer() }

    private companion object {
        /** 一秒看二十来眼，眼睛觉得是连着的。 */
        const val TICK = 45L

        /** 说两秒存一次，应用没了也还剩这些。 */
        const val SAVE = 45
    }
}

/** 说完了的一问一答，切好了、编号也换好了，直接拿去排。 */
class Laid(val exchange: Exchange, ready: List<String>? = null) {
    val parts = ready ?: Slices(Citations.mark(exchange.answer.text, exchange.answer.cites)).all
    val thoughts = if (exchange.answer.thinking.isBlank()) emptyList() else Slices(exchange.answer.thinking).all

    /** 回答里真用到了的那几段。 */
    val cites = exchange.answer.cites.filter { one -> parts.any { "(cite:${one.number})" in it } }

    /** 提出来的几处，旧的新的并好了。 */
    val changes = exchange.answer.proposals.map { it to Marked.of(it.change) }

    init { if (parts.any { '$' in it }) MathLayout.warm() }
}
