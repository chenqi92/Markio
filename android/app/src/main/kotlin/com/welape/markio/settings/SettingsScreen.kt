package com.welape.markio.settings

import androidx.activity.compose.LocalActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import com.welape.markio.aide.ModelForm
import com.welape.markio.design.Cover
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.LocalLook
import com.welape.markio.design.LocalThemeTransitioner
import com.welape.markio.design.Look
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Skin
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.editor.ViewMode
import com.welape.markio.model.AppModel
import com.welape.markio.model.Book
import com.welape.markio.model.Shade
import com.welape.markio.places.AddPlace
import com.welape.markio.places.PlaceMenu
import com.welape.markio.places.PlaceRow
import java.util.UUID

/** 挑主题要改的两样，存在外面。 */
class Wardrobe(val all: List<Skin>, val skin: Skin, val shade: Shade, val wear: (Skin) -> Unit, val light: (Shade) -> Unit)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsSheet(model: AppModel, wardrobe: Wardrobe, close: () -> Unit) = ModalBottomSheet(
    close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.Page],
) { SettingsList(model, wardrobe) }

private enum class SettingsTab(val title: String) {
    All("全部"),
    Appearance("外观"),
    Writing("写作"),
    Places("来源"),
    Ai("模型"),
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsList(model: AppModel, wardrobe: Wardrobe) {
    val activity = LocalActivity.current
    val transitioner = LocalThemeTransitioner.current
    val now = look
    var activeTab by remember { mutableStateOf(SettingsTab.All) }
    fun shows(tab: SettingsTab) = activeTab == SettingsTab.All || activeTab == tab

    Column {
        Row(
            Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 20.dp, vertical = 6.dp),
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            for (tab in SettingsTab.entries) {
                val isOn = activeTab == tab
                val pillShape = RoundedCornerShape(999.dp)
                Box(
                    Modifier.clip(pillShape)
                        .background(now[if (isOn) Use.Wash else Use.Sunk])
                        .clickable(role = Role.Tab) { activeTab = tab }
                        .padding(horizontal = 12.dp, vertical = 6.dp),
                    Alignment.Center,
                ) {
                    Words(tab.title, style(Voice.Ui, 13f, if (isOn) 620 else 480, if (isOn) Use.WashInk else Use.Ink2))
                }
            }
        }
        Spacer(Modifier.height(6.dp))

        LazyColumn(Modifier.padding(horizontal = 20.dp)) {
            if (shows(SettingsTab.Appearance)) {
                item("主题") { SectionTitle("主题", Modifier.padding(bottom = 14.dp)) }
                items(wardrobe.all.chunked(2), { it[0].id }) { row ->
                    Row(Modifier.fillMaxWidth().padding(bottom = 16.dp), Arrangement.spacedBy(14.dp)) {
                        for (skin in row) SkinCard(skin, skin.id == wardrobe.skin.id, Modifier.weight(1f)) { origin ->
                            if (skin.id != wardrobe.skin.id) transitioner.trigger(activity, origin) { wardrobe.wear(skin) }
                        }
                        if (row.size == 1) Spacer(Modifier.weight(1f))
                    }
                }
                item("明暗") {
                    SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth().padding(bottom = 26.dp)) {
                        Shade.entries.forEachIndexed { at, shade ->
                            var center by remember { mutableStateOf<Offset?>(null) }
                            SegmentedButton(
                                selected = shade == wardrobe.shade,
                                onClick = {
                                    if (shade != wardrobe.shade) transitioner.trigger(activity, center) { wardrobe.light(shade) }
                                },
                                shape = SegmentedButtonDefaults.itemShape(at, Shade.entries.size),
                                modifier = Modifier.onGloballyPositioned { center = it.boundsInRoot().center },
                            ) { Text(shade.title) }
                        }
                    }
                }
            }

            if (shows(SettingsTab.Writing)) {
                item("正文") {
                    val sight = model.sight
                    SectionTitle("正文", Modifier.padding(bottom = 10.dp))
                    SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth().padding(bottom = 6.dp)) {
                        ViewMode.entries.forEachIndexed { at, mode -> SegmentedButton(mode == sight.view, { sight.view = mode }, SegmentedButtonDefaults.itemShape(at, ViewMode.entries.size)) { Text(mode.title) } }
                    }
                    Switched("源码自动换行", sight.isWrapped) { sight.isWrapped = it }
                    Switched("显示空格和制表符", sight.showsBlanks) { sight.showsBlanks = it }
                    Switched("打字时直引号转弯引号", sight.smartQuotes) { sight.smartQuotes = it }
                    // 打开的时候，手上没存的马上存好。
                    Switched("自动保存", sight.savesItself) { sight.savesItself = it; if (it) model.act { model.keeping.saveAll() } }
                    if (sight.allowedImageDomains.isNotEmpty()) {
                        Row(Modifier.fillMaxWidth().padding(top = 4.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                            Words("已放行外链图片域名（${sight.allowedImageDomains.size}）", style(Voice.Ui, 14f, use = Use.Ink2))
                            TextButton({ sight.allowedImageDomains = emptySet() }) { Text("清空") }
                        }
                    }
                    Spacer(Modifier.height(20.dp))
                }
                item("日记") {
                    val sight = model.sight
                    SectionTitle("日记", Modifier.padding(bottom = 10.dp))
                    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        OutlinedTextField(
                            value = sight.dailyFolder,
                            onValueChange = { sight.dailyFolder = it },
                            modifier = Modifier.fillMaxWidth(),
                            singleLine = true,
                            label = { Text("日记文件夹") },
                        )
                        OutlinedTextField(
                            value = sight.dailyFormat,
                            onValueChange = { sight.dailyFormat = it },
                            modifier = Modifier.fillMaxWidth(),
                            singleLine = true,
                            label = { Text("文件名日期格式（如 yyyy-MM-dd）") },
                        )
                        OutlinedTextField(
                            value = sight.dailyTemplate,
                            onValueChange = { sight.dailyTemplate = it },
                            modifier = Modifier.fillMaxWidth(),
                            minLines = 2,
                            maxLines = 4,
                            label = { Text("日记模板（可用 {{date}} {{weekday}} {{cursor}}）") },
                        )
                    }
                    Spacer(Modifier.height(22.dp))
                }
            }

            if (shows(SettingsTab.Ai)) {
                item("模型") {
                    ModelForm(model.aide)
                    Spacer(Modifier.height(26.dp))
                }
            }

            if (shows(SettingsTab.Places)) {
                item("来源") { SectionTitle("来源", Modifier.padding(bottom = 4.dp)) }
                items(model.places, { it.id.toString() }) { place ->
                    var isOpen by remember { mutableStateOf(false) }
                    Box {
                        PlaceRow(model, place, Modifier.clickable(role = Role.Button) { isOpen = true })
                        Box(Modifier.align(Alignment.BottomEnd)) { PlaceMenu(model, place, isOpen) { isOpen = false } }
                    }
                    Hairline()
                }
                item("添加来源") {
                    AddPlace(model) { open ->
                        Row(Modifier.fillMaxWidth().clickable(role = Role.Button, onClick = open).padding(vertical = 14.dp), Arrangement.spacedBy(11.dp), Alignment.CenterVertically) {
                            Icon(Glyph.Add, use = Use.Accent, size = 21.dp)
                            Words("添加来源", style(Voice.Ui, 15f, 550, Use.Accent))
                        }
                    }
                    Spacer(Modifier.height(28.dp))
                }
            }
        }
    }
}

@Composable
private fun Switched(name: String, isOn: Boolean, change: (Boolean) -> Unit) = Row(
    Modifier.fillMaxWidth().toggleable(isOn, role = Role.Switch, onValueChange = change).heightIn(min = 52.dp), Arrangement.SpaceBetween, Alignment.CenterVertically,
) {
    Words(name, style(Voice.Ui, 15f))
    Switch(isOn, null)
}

/** 一套主题的小样：它自己的纸、字和封面。 */
@Composable
private fun SkinCard(skin: Skin, isOn: Boolean, modifier: Modifier, wear: (Offset?) -> Unit) {
    val outer = look
    val own = Look(skin, outer.isDark)
    var center by remember { mutableStateOf<Offset?>(null) }
    Column(
        modifier
            .onGloballyPositioned { center = it.boundsInRoot().center }
            .selectable(isOn, role = Role.RadioButton) { wear(center) },
        Arrangement.spacedBy(8.dp),
        Alignment.CenterHorizontally,
    ) {
        val shape = RoundedCornerShape(10.dp)
        CompositionLocalProvider(LocalLook provides own) {
            Row(
                Modifier.fillMaxWidth().clip(shape).background(own[Use.Page]).border(if (isOn) 2.5.dp else 1.dp, outer[if (isOn) Use.Accent else Use.Line], shape).padding(12.dp),
                Arrangement.spacedBy(11.dp),
            ) {
                Cover(SAMPLE, Modifier.width(48.dp))
                Column(Modifier.weight(1f), Arrangement.spacedBy(7.dp)) {
                    Words("茶", style(Voice.Heading, 21f, skin.type.headingWeight, Use.Heading, 1.2f))
                    for (share in listOf(1f, 0.86f, 0.6f)) Box(Modifier.fillMaxWidth(share).height(2.dp).background(own[Use.Ink3].copy(alpha = 0.55f)))
                }
            }
        }
        Words(skin.name, style(Voice.Ui, 14f, if (isOn) 650 else 400))
    }
}

private val SAMPLE = Book("样", UUID(0, 0), "", "茶与水", 28, 0)
