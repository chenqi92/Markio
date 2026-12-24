package com.welape.markio.editor

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInWindow
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Backdrop
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.glass
import com.welape.markio.design.look
import com.welape.markio.design.style
import kotlin.math.roundToInt

/** 手机上地方小，列出来的排成一条，放在键盘上面。 */
@Composable
internal fun OfferStrip(choosing: Choosing, backdrop: Backdrop) {
    val offers = choosing.offers
    if (offers.isEmpty()) return
    BackHandler { choosing.choose(Choosing.Step.Cancel) }
    val scroll = rememberScrollState()
    LaunchedEffect(offers) { scroll.scrollTo(0) }
    Row(
        Modifier.widthIn(max = 720.dp).height(48.dp).glass(backdrop, 24.dp).horizontalScroll(scroll).padding(horizontal = 6.dp),
        Arrangement.spacedBy(2.dp), Alignment.CenterVertically,
    ) {
        val isSame = offers.groupingBy { it.name }.eachCount()
        for (offer in offers) Row(
            Modifier.height(48.dp).clickable(role = Role.Button) { choosing.choose(offer) }.padding(horizontal = 12.dp), Arrangement.spacedBy(7.dp), Alignment.CenterVertically,
        ) {
            Icon(offer.glyph, use = Use.BarInk2, size = 18.dp)
            Words(offer.name, style(Voice.Ui, 15f, 500, Use.BarInk), Modifier.widthIn(max = 220.dp))
            if (isSame.getValue(offer.name) > 1 && offer.note.isNotEmpty()) Words(offer.note, style(Voice.Ui, 13f, use = Use.BarInk2), Modifier.widthIn(max = 140.dp), keepsTail = true)
        }
    }
}

/** 平板上竖着的一列，跟在光标下面，底下放不下就放到上面。`top`、`bottom` 是栏和键盘盖住多少像素。 */
@Composable
internal fun OfferList(editor: Editor, top: Int, bottom: Int) {
    val choosing = editor.choosing
    val offers = choosing.offers
    if (offers.isEmpty()) return
    BackHandler { choosing.choose(Choosing.Step.Cancel) }
    val density = LocalDensity.current
    var origin by remember { mutableStateOf(Offset.Zero) }
    val spot = remember(offers, editor.caret, top, bottom) { editor.surface?.caretBox } ?: return
    BoxWithConstraints(Modifier.fillMaxSize().onGloballyPositioned { origin = it.positionInWindow() }) {
        with(density) {
            val now = look
            val tall = (ROW * offers.size + 12.dp).coerceAtMost(300.dp)
            val (wide, high) = WIDTH.toPx() to tall.toPx()
            val gap = 6.dp.toPx()
            val isAbove = spot.bottom - origin.y + gap + high > constraints.maxHeight - bottom && spot.top - origin.y - gap - high > top
            val x = (spot.left - origin.x - 14.dp.toPx()).coerceIn(8.dp.toPx(), maxOf(8.dp.toPx(), constraints.maxWidth - wide - 8.dp.toPx()))
            val y = if (isAbove) spot.top - origin.y - gap - high else spot.bottom - origin.y + gap
            val shape = RoundedCornerShape(now.skin.shape.radius.coerceIn(4.dp, 12.dp))
            val list = rememberLazyListState()
            LaunchedEffect(choosing.chosen, offers) { list.scrollToItem(maxOf(0, choosing.chosen - 4)) }
            LazyColumn(
                Modifier.offset { IntOffset(x.roundToInt(), y.roundToInt()) }.width(WIDTH).height(tall).shadow(14.dp, shape, ambientColor = Color.Black.copy(alpha = 0.2f)).clip(shape).background(now[Use.Raised]).border(1.dp, now[Use.Line], shape),
                list, PaddingValues(6.dp),
            ) {
                itemsIndexed(offers) { index, offer ->
                    val isOn = index == choosing.chosen
                    Row(
                        Modifier.fillMaxWidth().height(ROW).clip(RoundedCornerShape(7.dp)).background(if (isOn) now[Use.Wash] else now[Use.Raised]).clickable(role = Role.Button) { choosing.choose(offer) }.semantics { selected = isOn }.padding(horizontal = 9.dp),
                        Arrangement.spacedBy(10.dp), Alignment.CenterVertically,
                    ) {
                        Box(Modifier.size(20.dp), Alignment.Center) { Icon(offer.glyph, use = if (isOn) Use.WashInk else Use.Ink2, size = 18.dp) }
                        Words(offer.name, style(Voice.Ui, 14.5f, if (isOn) 550 else 400, if (isOn) Use.WashInk else Use.Ink), Modifier.weight(1f))
                        if (offer.note.isNotEmpty()) Words(offer.note, style(Voice.Ui, 12.5f, use = if (isOn) Use.WashInk else Use.Ink3), Modifier.widthIn(max = 110.dp), keepsTail = true)
                    }
                }
            }
        }
    }
}

private val WIDTH = 280.dp
private val ROW = 40.dp
