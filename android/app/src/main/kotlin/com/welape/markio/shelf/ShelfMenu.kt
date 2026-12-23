package com.welape.markio.shelf

import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import com.welape.markio.design.Glyph
import com.welape.markio.model.AppModel
import com.welape.markio.places.PlaceKinds
import com.welape.markio.places.rememberPlaceAdder
import com.welape.markio.settings.SettingsSheet
import com.welape.markio.settings.Wardrobe
import com.welape.markio.shell.Choice

val LocalWardrobe = staticCompositionLocalOf<Wardrobe> { error("外面没有给主题") }

@Composable
fun ShelfMenu(model: AppModel, isOpen: Boolean, close: () -> Unit) {
    var isAdding by remember { mutableStateOf(false) }
    var isSetting by remember { mutableStateOf(false) }
    val adder = rememberPlaceAdder(model)
    DropdownMenu(isOpen, close) {
        Choice("今日笔记", Glyph.Today) { close(); model.today() }
        Choice("添加来源", Glyph.Drive) { close(); isAdding = true }
        Choice("回收站", Glyph.Bin) { close(); model.section = AppModel.Section.Bin }
        Choice("设置", Glyph.Settings) { close(); isSetting = true }
    }
    DropdownMenu(isAdding, { isAdding = false }) { PlaceKinds { isAdding = false; adder(it) } }
    if (isSetting) SettingsSheet(model, LocalWardrobe.current) { isSetting = false }
}
