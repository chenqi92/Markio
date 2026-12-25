package com.welape.markio.docs

import androidx.activity.compose.LocalActivity
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.listSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.model.AppModel
import com.welape.markio.places.glyph
import com.welape.markio.platform.Gift
import com.welape.markio.platform.accept
import com.welape.markio.platform.receive

/** 分享来的放在哪里：新的一篇，或者接在今日笔记后面。收起来就是不要了，回到分享它的那个应用。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun GiftSheet(model: AppModel, gift: Gift) {
    val activity = LocalActivity.current
    val files = LocalContext.current.contentResolver
    var chosen by remember(gift) { mutableStateOf(model.writable.firstOrNull()?.id) }
    val close = {
        model.gift = null
        // 正放着的让它放完，放好了自己会打开。
        if (!gift.isGoing) activity?.moveTaskToBack(true)
    }
    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.List]) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(bottom = 16.dp)) {
            SectionTitle("放进哪里", Modifier.padding(horizontal = 22.dp))
            Words(gift.about, style(Voice.Ui, 14f, use = Use.Ink2, leading = 1.5f), Modifier.padding(horizontal = 22.dp, vertical = 8.dp), lines = 3)
            if (model.writable.size > 1) {
                Column(Modifier.selectableGroup()) {
                    for (place in model.writable) Row(
                        Modifier.fillMaxWidth().selectable(place.id == chosen, role = Role.RadioButton) { chosen = place.id }.padding(horizontal = 22.dp).heightIn(min = 48.dp),
                        Arrangement.spacedBy(12.dp), Alignment.CenterVertically,
                    ) {
                        Icon(place.glyph, use = Use.Ink2, size = 21.dp)
                        Words(place.name, style(Voice.Ui, 15.5f), Modifier.weight(1f))
                        if (place.id == chosen) Icon(Glyph.Check, use = Use.Accent, size = 20.dp)
                    }
                }
                Hairline(Modifier.padding(horizontal = 22.dp, vertical = 6.dp))
            }
            if (gift.hasWebClipCandidate) {
                Row(
                    Modifier.fillMaxWidth().clickable(!gift.isGoing, role = Role.Button) {
                        val pid = chosen ?: return@clickable
                        val trimmed = gift.words.trim()
                        val singleUrl = trimmed.takeIf { !it.contains('\n') && (it.startsWith("http://") || it.startsWith("https://")) }
                        if (gift.html.isNotBlank()) {
                            gift.isGoing = true
                            model.scope.launch {
                                val clip = com.welape.markio.library.WebClipper.extract(
                                    url = singleUrl.orEmpty(),
                                    providedHtml = gift.html,
                                    baseUrl = singleUrl,
                                ).let { if (it.title.isEmpty() && gift.title.isNotEmpty()) it.copy(title = gift.title) else it }
                                val id = model.saveExtractedClip(clip, pid, "剪藏", null)
                                gift.isGoing = false
                                model.gift = null
                                if (id != null) model.show(id)
                            }
                        } else if (singleUrl != null) {
                            model.gift = null
                            model.webClipInitialUrl = singleUrl
                        }
                    }.padding(horizontal = 22.dp).heightIn(min = 52.dp),
                    Arrangement.spacedBy(12.dp), Alignment.CenterVertically,
                ) {
                    Icon(Glyph.Globe, use = if (gift.isGoing) Use.Ink3 else Use.Accent, size = 22.dp)
                    Words("按网页剪藏收进来", style(Voice.Ui, 16f, 500, if (gift.isGoing) Use.Ink3 else Use.Ink), Modifier.weight(1f))
                }
            }
            for ((name, glyph, isToday) in listOf(Triple("新的一篇", Glyph.NewDoc, false), Triple("今日笔记", Glyph.Today, true))) Row(
                Modifier.fillMaxWidth().clickable(!gift.isGoing, role = Role.Button) { chosen?.let { model.accept(gift, it, isToday, files) } }.padding(horizontal = 22.dp).heightIn(min = 52.dp),
                Arrangement.spacedBy(12.dp), Alignment.CenterVertically,
            ) {
                Icon(glyph, use = if (gift.isGoing) Use.Ink3 else Use.Accent, size = 22.dp)
                Words(name, style(Voice.Ui, 16f, 500, if (gift.isGoing) Use.Ink3 else Use.Ink), Modifier.weight(1f))
            }
            if (gift.isGoing) CircularProgressIndicator(Modifier.align(Alignment.CenterHorizontally).size(22.dp), look[Use.Accent], 2.dp)
        }
    }
}

/** 还没挑就被系统收走了，再回来接着挑。 */
@Composable
internal fun KeepGift(model: AppModel) {
    rememberSaveable(saver = listSaver<AppModel, String>({ model.gift?.kept().orEmpty() }, { kept -> model.also { if (it.gift == null) Gift.of(kept)?.let(it::receive) ?: it.tellOnce("刚才分享来的太长，没留住，再分享一次") } })) { model }
}
