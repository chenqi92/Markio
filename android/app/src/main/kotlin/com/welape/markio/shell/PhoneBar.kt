package com.welape.markio.shell

import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.spring
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Backdrop
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.glass
import com.welape.markio.design.look
import com.welape.markio.design.style

enum class Tab(val title: String, val glyph: Glyph) {
    Shelf("书架", Glyph.Shelf), Files("文件", Glyph.Folder), Todos("待办", Glyph.Todo), Search("搜索", Glyph.Search)
}

/** 手机下面浮着的一条。搜索单独一颗，拇指够得着。 */
@Composable
fun PhoneBar(now: Tab, backdrop: Backdrop, modifier: Modifier = Modifier, go: (Tab) -> Unit) {
    val tabs = Tab.entries - Tab.Search
    Row(modifier.widthIn(max = 460.dp).fillMaxWidth().height(HEIGHT).selectableGroup(), Arrangement.spacedBy(10.dp)) {
        BoxWithConstraints(Modifier.weight(1f).fillMaxHeight().glass(backdrop, HEIGHT / 2).padding(4.dp)) {
            val each = maxWidth / tabs.size
            val at = tabs.indexOf(now)
            if (at >= 0) {
                val x by animateDpAsState(each * at, spring(dampingRatio = 0.78f, stiffness = Spring.StiffnessMediumLow))
                Box(Modifier.offset(x = x).width(each).fillMaxHeight().background(look[Use.BarInk].copy(alpha = 0.09f), CircleShape))
            }
            Row(Modifier.fillMaxSize()) {
                for (tab in tabs) {
                    val isOn = tab == now
                    Column(
                        Modifier.width(each).fillMaxHeight().clip(CircleShape).selectable(isOn, remember { MutableInteractionSource() }, null, role = Role.Tab) { go(tab) },
                        Arrangement.Center, Alignment.CenterHorizontally,
                    ) {
                        val use = if (isOn) Use.Accent else Use.BarInk
                        Icon(tab.glyph, use = use)
                        Words(tab.title, style(Voice.Ui, 11f, if (isOn) 650 else 500, use))
                    }
                }
            }
        }
        val isOn = now == Tab.Search
        Box(
            Modifier.size(HEIGHT).glass(backdrop, HEIGHT / 2)
                .selectable(isOn, remember { MutableInteractionSource() }, null, role = Role.Tab) { go(Tab.Search) }
                .semantics { contentDescription = Tab.Search.title },
            Alignment.Center,
        ) { Icon(Glyph.Search, use = if (isOn) Use.Accent else Use.BarInk, size = 26.dp) }
    }
}

/** 挨着的几个按钮，合在一块玻璃里。 */
@Composable
fun GlassButtons(backdrop: Backdrop, modifier: Modifier = Modifier, vararg buttons: Action) {
    Row(modifier.height(46.dp).glass(backdrop, 23.dp).padding(horizontal = 3.dp), verticalAlignment = Alignment.CenterVertically) {
        for (button in buttons) {
            Box(
                Modifier.size(48.dp, 46.dp).clickable(remember { MutableInteractionSource() }, null, button.isOn, role = Role.Button, onClick = button.act)
                    .semantics { contentDescription = button.name }.alpha(if (button.isOn) 1f else 0.35f),
                Alignment.Center,
            ) { Icon(button.glyph, use = button.use) }
        }
    }
}

private val HEIGHT = 62.dp
