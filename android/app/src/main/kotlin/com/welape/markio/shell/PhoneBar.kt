package com.welape.markio.shell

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
import com.welape.markio.design.Motion
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.glass
import com.welape.markio.design.look
import com.welape.markio.design.style

enum class Tab(val title: String, val glyph: Glyph) {
    Shelf("书架", Glyph.Shelf), Files("文件", Glyph.Folder), Todos("待办", Glyph.Todo), Search("搜索", Glyph.Search)
}

/** 手机下面浮着的一条。主栏宽稳，搜索单独一颗紧凑圆珠，主次错落。 */
@Composable
fun PhoneBar(now: Tab, backdrop: Backdrop, modifier: Modifier = Modifier, go: (Tab) -> Unit) {
    val tabs = Tab.entries - Tab.Search
    Row(
        modifier.widthIn(max = 460.dp).fillMaxWidth().height(HEIGHT).selectableGroup(),
        Arrangement.spacedBy(10.dp),
        Alignment.CenterVertically,
    ) {
        BoxWithConstraints(Modifier.weight(1f).fillMaxHeight().glass(backdrop, HEIGHT / 2).padding(4.dp)) {
            val each = maxWidth / tabs.size
            val at = tabs.indexOf(now)
            if (at >= 0) {
                val x by Motion.animatePillDp(each * at)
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
            Modifier.size(52.dp).glass(backdrop, 26.dp)
                .then(if (isOn) Modifier.background(look[Use.Accent], CircleShape) else Modifier)
                .selectable(isOn, remember { MutableInteractionSource() }, null, role = Role.Tab) { go(Tab.Search) }
                .semantics { contentDescription = Tab.Search.title },
            Alignment.Center,
        ) { Icon(Glyph.Search, use = if (isOn) Use.OnAccent else Use.BarInk, size = 22.dp) }
    }
}

/** 挨着的几个按钮合在一块玻璃里：主动作做成实色内嵌胶囊，辅助动作做成轻巧小图标，不再等大排一排。 */
@Composable
fun GlassButtons(backdrop: Backdrop, modifier: Modifier = Modifier, vararg buttons: Action) {
    Row(modifier.height(44.dp).glass(backdrop, 22.dp).padding(horizontal = 4.dp), Arrangement.spacedBy(2.dp), Alignment.CenterVertically) {
        for (button in buttons) {
            if (button.isPrimary) {
                Row(
                    Modifier.padding(horizontal = 2.dp).height(34.dp).clip(CircleShape).background(look[Use.Accent], CircleShape)
                        .clickable(remember { MutableInteractionSource() }, null, button.isOn, role = Role.Button, onClick = button.act)
                        .semantics(mergeDescendants = true) { contentDescription = button.name }
                        .alpha(if (button.isOn) 1f else 0.35f)
                        .padding(horizontal = if (button.label != null) 12.dp else 10.dp),
                    Arrangement.spacedBy(4.dp),
                    Alignment.CenterVertically,
                ) {
                    Icon(button.glyph, use = Use.OnAccent, size = 16.dp)
                    if (button.label != null) Words(button.label, style(Voice.Ui, 12.5f, 650, Use.OnAccent))
                }
            } else {
                Box(
                    Modifier.size(40.dp, 42.dp).clickable(remember { MutableInteractionSource() }, null, button.isOn, role = Role.Button, onClick = button.act)
                        .semantics { contentDescription = button.name }.alpha(if (button.isOn) 1f else 0.35f),
                    Alignment.Center,
                ) { Icon(button.glyph, use = button.use, size = 19.dp) }
            }
        }
    }
}

private val HEIGHT = 60.dp
