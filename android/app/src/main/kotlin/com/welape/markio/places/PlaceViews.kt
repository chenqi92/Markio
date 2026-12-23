package com.welape.markio.places

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceStatus
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.shelf.NeedRow
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Split

val Place.glyph
    get() = when (origin) {
        Place.Origin.Own, is Place.Origin.Folder -> Glyph.Folder
        is Place.Origin.WebDAV -> Glyph.Drive
        is Place.Origin.S3 -> Glyph.Bucket
    }

/** 几个来源看着不一样时，才值得说一篇在哪里。 */
val AppModel.showsPlaces get() = places.distinctBy { it.glyph }.size > 1

@Composable
fun PlaceRow(model: AppModel, place: Place, modifier: Modifier = Modifier) =
    Row(modifier.fillMaxWidth().padding(vertical = 13.dp), Arrangement.spacedBy(11.dp), Alignment.CenterVertically) {
        Icon(place.glyph, size = 21.dp)
        Row(Modifier.weight(1f), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
            Words(place.name, style(Voice.Ui, 15f, 550), Modifier.weight(1f, fill = false))
            PlaceMark(model.status[place.id])
        }
        Words("${model.docs(Section.OfPlace(place.id)).size} 篇", digits(13f))
    }

/** 在同步就转，没同步成就亮一下，平常什么都没有。 */
@Composable
fun PlaceMark(status: PlaceStatus?) {
    val trouble = status?.trouble
    if (status?.isSyncing == true) CircularProgressIndicator(Modifier.size(14.dp).semantics { contentDescription = "正在同步" }, look[Use.Ink3], 2.dp)
    else if (trouble != null) Icon(Glyph.Trouble, Modifier.semantics { contentDescription = trouble }, Use.Need, 18.dp)
}

@Composable
fun PlaceMenu(model: AppModel, place: Place, isOpen: Boolean, close: () -> Unit) = DropdownMenu(isOpen, close) {
    model.status[place.id]?.trouble?.let { Words(it, style(Voice.Ui, 13f, use = Use.Need), Modifier.padding(16.dp, 8.dp), lines = 4) }
    Choice("现在同步", Glyph.Sync) { close(); model.run { model.library.refresh(place.id) } }
    Choice("只看不改", Glyph.Look, isOn = place.isReadOnly) { close(); model.run { model.library.setReadOnly(place.id, !place.isReadOnly) } }
    Split()
    Choice("断开", Glyph.Close, Use.Bad) { close(); model.run { model.library.remove(place.id) } }
}

/** 对面一下少了一大批，删不删由人定。 */
@Composable
fun HeldRow(model: AppModel, place: Place, modifier: Modifier = Modifier) {
    val held = model.status[place.id]?.held.orEmpty()
    var isAsking by remember { mutableStateOf(false) }
    NeedRow(Glyph.Trouble, "“${place.name}”少了 ${held.size} 篇，是你删的吗？", modifier) { isAsking = true }
    fun answer(isGone: Boolean) {
        isAsking = false
        model.run { model.library.answerHeld(place.id, isGone) }
    }
    if (isAsking) AlertDialog(
        { isAsking = false }, { TextButton({ answer(false) }) { Text("不是，补回来") } },
        dismissButton = { TextButton({ answer(true) }) { Text("是我删的", color = look[Use.Bad]) } },
        title = { Text("“${place.name}”少了 ${held.size} 篇") },
        text = { Text(held.take(6).joinToString("\n") + if (held.size > 6) "\n……" else "") },
    )
}
