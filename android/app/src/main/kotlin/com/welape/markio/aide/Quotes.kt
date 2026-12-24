package com.welape.markio.aide

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.welape.markio.ai.About
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.find.Press
import com.welape.markio.library.Answered
import com.welape.markio.library.Scope
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Spot
import com.welape.markio.text.Quote
import com.welape.markio.text.Ranker
import com.welape.markio.text.Terms
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext

/** 找到的一段，和从里面截出来的一两句。 */
internal class Quoted(val one: Answered, val quote: List<Quote>)

/** 搜的是一句问话，找两三段能回答的。不用模型，也不往外发。只是几个词的，一段都不给。 */
@Composable
internal fun quotesFor(model: AppModel, words: String): List<Quoted> {
    val asked = words.trim()
    val quotes by produceState(emptyList<Quoted>(), asked, model.docs) {
        if (!Terms.isAsking(asked)) return@produceState Unit.also { value = emptyList() }
        delay(180)
        value = model.attempt {
            val all = model.library.answers(asked, Scope.All, MOST)
            withContext(Dispatchers.Default) { if (all.match == Ranker.Match.NOTHING) emptyList() else all.found.map { Quoted(it, it.quote(asked)) } }
        }.orEmpty()
    }
    return quotes
}

/** 摆在结果上面，点了跳到那一段。选好了模型的，还能接着问。 */
@Composable
internal fun Quotes(model: AppModel, words: String, quotes: List<Quoted>, side: Dp = 20.dp, ink: Use = Use.Ink, ink2: Use = Use.Ink2, ground: Use = Use.Sunk) {
    val asked = words.trim()
    val canAsk = model.aide.isReady && Terms.isAsking(asked)
    if (quotes.isEmpty() && !canAsk) return
    Column(Modifier.fillMaxWidth().padding(horizontal = side).padding(bottom = 12.dp), Arrangement.spacedBy(8.dp)) {
        for (one in quotes) One(one, ink, ink2, ground) { model.show(one.one.card.id, Spot.Words(one.one.range, isLit = true)) }
        if (canAsk) Press("问整个库") { model.aide.put(true); model.aide.ask(asked, about = listOf(About.All)) }
    }
}

@Composable
private fun One(quoted: Quoted, ink: Use, ink2: Use, ground: Use, act: () -> Unit) {
    val one = quoted.one
    val now = look
    val shape = RoundedCornerShape(now.skin.shape.radiusLarge.coerceIn(8.dp, 14.dp))
    Column(Modifier.fillMaxWidth().clip(shape).background(now[ground], shape).clickable(role = Role.Button, onClick = act).padding(horizontal = 14.dp, vertical = 11.dp), Arrangement.spacedBy(5.dp)) {
        BasicText(marked(quoted.quote), style = style(Voice.Text, 15f, use = ink, leading = 1.6f), maxLines = 4, overflow = TextOverflow.Ellipsis)
        Words(if (one.section.isEmpty() || one.section == one.card.name) one.card.name else "${one.card.name} · ${one.section}", style(Voice.Ui, 13f, use = ink2))
    }
}

/** 问到的字垫着荧光。 */
@Composable
private fun marked(quotes: List<Quote>): AnnotatedString {
    val now = look
    return buildAnnotatedString {
        for (quote in quotes) if (quote.isHit) withStyle(SpanStyle(now[Use.Ink], background = now[Use.Mark])) { append(quote.text) } else append(quote.text)
    }
}

private const val MOST = 3
