package com.welape.markio.docs

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import com.welape.markio.design.Glyph
import com.welape.markio.design.Use
import com.welape.markio.editor.Closeup
import com.welape.markio.editor.PictureExhibit
import com.welape.markio.editor.Pictures
import com.welape.markio.library.DocCard
import com.welape.markio.model.AppModel
import com.welape.markio.model.Where
import com.welape.markio.shell.Action
import com.welape.markio.shell.Screen

/** 看一张图：放得下就照原样，放不下就缩到放得下。 */
@Composable
fun PictureScreen(model: AppModel, card: DocCard, back: (() -> Unit)?) {
    var picture by remember(card.id) { mutableStateOf<PictureExhibit?>(null) }
    var isMissing by remember(card.id) { mutableStateOf(false) }
    LaunchedEffect(card.id, card.modified) {
        picture = model.attempt { Pictures.read(card.path, model.library.read(card.path, card.place)) }?.let { PictureExhibit(it, card.file) { model.library.read(card.path, card.place) } }
        isMissing = picture == null
    }
    val own = Where(card.place, card.path)
    Screen(card.file, Use.Page, back, listOf(Action(Glyph.Out, "用别的应用打开") { model.handing = own })) { room ->
        if (isMissing) Empty(Glyph.Image, "这张图打不开")
        picture?.let { Closeup(it, room) }
    }
}
