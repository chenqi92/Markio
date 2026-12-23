package com.welape.markio.docs

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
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
import com.welape.markio.library.Binned
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.short
import com.welape.markio.places.glyph
import com.welape.markio.places.showsPlaces
import com.welape.markio.shell.Action
import com.welape.markio.shell.Screen

/** 删掉的都在这里，放回去还是原来那一篇。 */
@Composable
fun BinScreen(model: AppModel) {
    var all by remember { mutableStateOf<List<Binned>?>(null) }
    var turn by remember { mutableIntStateOf(0) }
    var isAsking by remember { mutableStateOf(false) }
    LaunchedEffect(model.docs, turn) { all = model.attempt { model.library.binned() }.orEmpty() }
    val clear = Action(Glyph.Bin, "清空", !all.isNullOrEmpty()) { isAsking = true }
    Screen("回收站", back = { model.section = Section.Shelf }, actions = listOf(clear)) { room ->
        if (all?.isEmpty() == true) Empty(Glyph.Bin, "回收站是空的")
        LazyColumn(Modifier.fillMaxSize(), contentPadding = room) {
            itemsIndexed(all.orEmpty(), { _, one -> "${one.place} ${one.date} ${one.path}" }) { at, one ->
                if (at > 0) Hairline(Modifier.padding(horizontal = 20.dp))
                BinRow(model, one) {
                    model.run {
                        model.library.restore(one)
                        turn++
                    }
                }
            }
        }
    }
    if (isAsking) AlertDialog(
        { isAsking = false },
        {
            TextButton({
                isAsking = false
                model.run {
                    model.library.emptyBin()
                    turn++
                }
            }) { Text("清空", color = look[Use.Bad]) }
        },
        dismissButton = { TextButton({ isAsking = false }) { Text("取消") } },
        title = { Text("清空回收站？") },
        text = { Text("${all.orEmpty().size} 个文件，删掉就找不回来了。") },
    )
}

@Composable
private fun BinRow(model: AppModel, one: Binned, restore: () -> Unit) {
    val now = look
    Row(Modifier.fillMaxWidth().padding(start = 20.dp, end = 8.dp, top = 6.dp, bottom = 6.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
        Column(Modifier.weight(1f), Arrangement.spacedBy(3.dp)) {
            Words(one.name, style(Voice.Text, now.skin.type.rowSize, 550))
            if (one.folder.isNotEmpty()) Words(one.folder, style(Voice.Ui, 13f, use = Use.Ink3))
        }
        if (model.showsPlaces) model.placeOf(one.place)?.let { Icon(it.glyph, use = Use.Ink3, size = 17.dp) }
        Words(one.date.short(), digits(13f))
        Box(Modifier.size(48.dp).clip(CircleShape).clickable(role = Role.Button, onClick = restore).semantics { contentDescription = "放回：${one.name}" }, Alignment.Center) {
            Icon(Glyph.Undo, use = Use.Accent, size = 22.dp)
        }
    }
}
