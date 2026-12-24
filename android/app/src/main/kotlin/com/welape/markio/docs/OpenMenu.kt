package com.welape.markio.docs

import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import com.welape.markio.design.Glyph
import com.welape.markio.model.AppModel
import com.welape.markio.shell.Choice

/** 从系统里挑一个文件或者文件夹来。 */
@Composable
fun OpenMenu(model: AppModel, isOpen: Boolean, close: () -> Unit) = DropdownMenu(isOpen, close) {
    Choice("打开文件…", Glyph.OpenFile) { close(); model.picking = "" }
    Choice("打开文件夹…", Glyph.Folder) { close(); model.isPickingFolder = true }
}
