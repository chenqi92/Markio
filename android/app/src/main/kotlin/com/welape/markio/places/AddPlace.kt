package com.welape.markio.places

import androidx.compose.foundation.layout.Box
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import com.welape.markio.design.Glyph
import com.welape.markio.model.AppModel
import com.welape.markio.platform.rememberFolderPicker
import com.welape.markio.shell.Choice

/** 点了先问从哪里来。`label` 是那个钮长什么样。 */
@Composable
fun AddPlace(model: AppModel, label: @Composable (open: () -> Unit) -> Unit) {
    var isOpen by remember { mutableStateOf(false) }
    val adder = rememberPlaceAdder(model)
    Box {
        label { isOpen = true }
        DropdownMenu(isOpen, { isOpen = false }) { PlaceKinds { isOpen = false; adder(it) } }
    }
}

enum class PlaceKind { Folder, WebDAV, S3 }

@Composable
fun PlaceKinds(pick: (PlaceKind) -> Unit) {
    Choice("打开文件夹", Glyph.Folder) { pick(PlaceKind.Folder) }
    Choice("WebDAV", Glyph.Drive) { pick(PlaceKind.WebDAV) }
    Choice("S3", Glyph.Bucket) { pick(PlaceKind.S3) }
}

/** 表单不挂在菜单上：菜单一收，挂在上面的也跟着没了。 */
@Composable
fun rememberPlaceAdder(model: AppModel): (PlaceKind) -> Unit {
    var form by remember { mutableStateOf<PlaceKind?>(null) }
    val folder = rememberFolderPicker { tree, name -> model.run { model.library.addFolder(tree, name) } }
    form?.let { kind -> RemoteSheet(model, kind == PlaceKind.S3) { form = null } }
    return { kind -> if (kind == PlaceKind.Folder) folder() else form = kind }
}
