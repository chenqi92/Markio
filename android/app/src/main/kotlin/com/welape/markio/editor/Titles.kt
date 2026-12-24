package com.welape.markio.editor

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.find.Press
import com.welape.markio.find.Tool
import com.welape.markio.library.Trouble
import com.welape.markio.text.Heading
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

/** 正文里直接改了标题的说法，指着旧名字的链接就断了。存好了、光标也离开那一行了，再问要不要跟着改。只在主线程上用。 */
@Stable
internal class Titles(private val editor: Editor, private val scope: CoroutineScope) {
    /** 第 `at` 个标题原来叫 `old`，现在叫 `new`，还有几处链接指着旧名字。`was` 是改之前的那些标题。 */
    class Offer(val at: Int, val old: String, val new: String, val was: List<Heading>, val links: Int)

    /** 正问着的。 */
    var offer by mutableStateOf<Offer?>(null); private set

    /** 上次问过以后的那些标题，改了说法就和它比。空的是等下一次大纲数好，从那时的样子看起。 */
    private var was: List<Heading>? = null

    /** 改过了，等存好、等光标离开那一行再问。 */
    private var isWaiting = false
    private var asking: Job? = null

    /** 大纲重新数过了。 */
    fun look() {
        isWaiting = false
        if (editor.isLocked || editor.card.isLoose || editor.modes.size == 1) return reset()
        val now = editor.headings
        val old = was?.takeIf { it.size == now.size } ?: return start()
        // 一次改了好几个，认不出谁是谁；一个都没有，就是改回去了。
        val at = now.indices.filter { now[it].text != old[it].text }.singleOrNull() ?: return start()
        // 这个说法问过了，接着写别的，不用一遍遍去翻全库。
        if (offer?.at == at && offer?.new == now[at].text) return
        if (editor.isWaiting || editor.heading == at) return Unit.also { isWaiting = true }
        asking?.cancel()
        asking = scope.launch {
            val links = try { editor.model.library.retitling(editor.doc, old).links } catch (_: Trouble) { return@launch }
            when {
                links == 0 -> forget()
                editor.heading == at -> isWaiting = true
                else -> offer = Offer(at, old[at].text, now[at].text, old, links)
            }
        }
    }

    /** 存好了，或者光标动了。大纲正要重数的，数完自己会来。 */
    fun touched() { if (isWaiting && editor.isOutlined) look() }

    private fun start() {
        reset()
        was = editor.headings
    }

    /** 答过了、不用问了：从现在这些标题起重新看。正文刚换过、大纲还没跟上的，等它数完再算。 */
    fun forget() = if (editor.isOutlined) start() else reset()

    /** 别处改过正文，那边的链接由那边管，这里不问。 */
    fun reset() {
        asking?.cancel()
        isWaiting = false
        was = null
        offer = null
    }
}

/** 问的那一句，在键盘上面占一行，不挡着写。 */
@Composable
internal fun TitleOffer(offer: Titles.Offer, follow: () -> Unit, no: () -> Unit) {
    val now = look
    val shape = RoundedCornerShape(now.skin.shape.radiusLarge.coerceIn(8.dp, 16.dp))
    Row(
        Modifier.widthIn(max = 520.dp).fillMaxWidth().shadow(8.dp, shape).background(now[Use.Raised], shape).border(1.dp, now[Use.Line], shape).padding(start = 14.dp, end = 6.dp).heightIn(min = 48.dp),
        Arrangement.spacedBy(8.dp), Alignment.CenterVertically,
    ) {
        Words("${offer.links} 处链接还指着“${offer.old}”", style(Voice.Ui, 14f, 500), Modifier.weight(1f).semantics { liveRegion = LiveRegionMode.Polite }, lines = 2)
        Press("跟着改…", act = follow)
        Tool(Glyph.Close, "不改", act = no)
    }
}
