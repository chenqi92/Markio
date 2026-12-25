package com.welape.markio.places

import androidx.compose.foundation.layout.Box
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import com.welape.markio.design.Glyph
import com.welape.markio.library.Place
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

enum class PlaceKind(val title: String, val glyph: Glyph) {
    Folder("打开文件夹", Glyph.Folder),
    Peer("连接另一台设备", Glyph.Share),
    Git("Git", Glyph.Code),
    OneDrive("OneDrive", Glyph.Cloud),
    Dropbox("Dropbox", Glyph.Pack),
    Baidu("百度网盘", Glyph.Cloud),
    Alipan("阿里云盘", Glyph.Cloud),
    WebDAV("WebDAV", Glyph.Drive),
    S3("S3", Glyph.Bucket);

    companion object {
        fun of(origin: Place.Origin): PlaceKind = when (origin) {
            is Place.Origin.Peer -> Peer
            is Place.Origin.Git -> Git
            is Place.Origin.OneDrive -> OneDrive
            is Place.Origin.Dropbox -> Dropbox
            is Place.Origin.Baidu -> Baidu
            is Place.Origin.Alipan -> Alipan
            is Place.Origin.S3 -> S3
            is Place.Origin.WebDAV -> WebDAV
            Place.Origin.Own, is Place.Origin.Folder -> Folder
        }
    }
}

@Composable
fun PlaceKinds(pick: (PlaceKind) -> Unit) {
    PlaceKind.entries.forEach { item ->
        Choice(item.title, item.glyph) { pick(item) }
    }
}

/** 表单不挂在菜单上：菜单一收，挂在上面的也跟着没了。 */
@Composable
fun rememberPlaceAdder(model: AppModel): (PlaceKind) -> Unit {
    var form by remember { mutableStateOf<PlaceKind?>(null) }
    val folder = rememberFolderPicker { tree, name -> model.run { model.library.addFolder(tree, name) } }
    form?.let { kind -> RemoteSheet(model, kind) { form = null } }
    return { kind -> if (kind == PlaceKind.Folder) folder() else form = kind }
}
