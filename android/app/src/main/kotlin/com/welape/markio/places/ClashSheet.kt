package com.welape.markio.places

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.docs.Compared
import com.welape.markio.library.DocCard
import com.welape.markio.model.AppModel

/** 两边都改过、合不到一起的一篇：看一看，留哪一份。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ClashSheet(model: AppModel, copy: DocCard, close: () -> Unit) {
    var texts by remember { mutableStateOf<List<String>?>(null) }
    var at by remember { mutableStateOf(0) }
    LaunchedEffect(copy.id) {
        val original = copy.original ?: return@LaunchedEffect
        texts = model.attempt { listOf(original, copy.id).map { model.library.open(it, isQuiet = true).text } }
    }
    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        Column(Modifier.padding(horizontal = 24.dp).padding(bottom = 28.dp), Arrangement.spacedBy(16.dp)) {
            Words(model.clashName(copy), style(Voice.Heading, 20f, look.skin.type.headingWeight, Use.Heading))
            SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                listOf("原来的", "另一份").forEachIndexed { index, name ->
                    SegmentedButton(at == index, { at = index }, SegmentedButtonDefaults.itemShape(index, 2)) { Text(name) }
                }
            }
            SelectionContainer(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState())) {
                Compared(texts?.get(at).orEmpty(), texts?.get(1 - at).orEmpty(), Modifier.fillMaxWidth())
            }
            Row(Modifier.fillMaxWidth(), Arrangement.End) {
                Button({ close(); model.run { model.library.settle(copy.id, keepCopy = at == 1) } }, enabled = texts != null) { Text(if (at == 0) "留原来的" else "留另一份") }
            }
        }
    }
}
