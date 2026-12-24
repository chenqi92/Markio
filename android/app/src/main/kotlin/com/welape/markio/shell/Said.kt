package com.welape.markio.shell

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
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
import com.welape.markio.model.AppModel
import com.welape.markio.model.undo
import kotlinx.coroutines.delay

/** 做完一件事，底下说一句。改了好几个文件的能撤销，留得久一点；有没改成的，等人自己收。 */
@Composable
internal fun BoxScope.Said(model: AppModel) {
    val done = model.done
    val words = done?.words ?: model.said ?: return
    LaunchedEffect(done, model.said) {
        if (done != null && done.left.isNotEmpty()) return@LaunchedEffect
        delay(if (done?.report?.canUndo == true) 12_000 else 4_000)
        model.done = null
        model.said = null
    }
    val now = look
    val shape = RoundedCornerShape(now.skin.shape.radiusLarge.coerceIn(8.dp, 16.dp))
    val bottom = WindowInsets.safeDrawing.asPaddingValues().calculateBottomPadding() + if (model.isDesk) 44.dp else if (model.aide.isOpen) 128.dp else if (model.doc == null) 92.dp else 20.dp
    Box(Modifier.align(Alignment.BottomCenter).padding(horizontal = 16.dp).padding(bottom = bottom).widthIn(max = 520.dp).fillMaxWidth(), Alignment.BottomCenter) {
        Column(Modifier.shadow(12.dp, shape).background(now[Use.Raised], shape).border(1.dp, now[Use.Line], shape).padding(start = 16.dp, end = 8.dp, top = 6.dp, bottom = 6.dp)) {
            Row(Modifier.heightIn(min = 44.dp), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                Words(words, style(Voice.Ui, 15f, 550), Modifier.weight(1f, fill = false).semantics { liveRegion = LiveRegionMode.Polite }, lines = 3)
                if (done?.report?.canUndo == true) Press(if (done.isBack) "重做" else "撤销") { model.undo(done) }
                Tool(Glyph.Close, "收起这句") { model.done = null; model.said = null }
            }
            for (line in done?.left.orEmpty().take(5)) Words(line, style(Voice.Ui, 13f, use = Use.Ink2), Modifier.padding(bottom = 4.dp), lines = 2)
        }
    }
}
