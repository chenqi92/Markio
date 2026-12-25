package com.welape.markio.shelf

import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.platform.LocalContext
import com.welape.markio.design.Glyph
import com.welape.markio.model.AppModel
import com.welape.markio.model.newDocFromClipboard
import com.welape.markio.places.PlaceKinds
import com.welape.markio.places.rememberPlaceAdder
import com.welape.markio.settings.SettingsSheet
import com.welape.markio.settings.Wardrobe
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Split

val LocalWardrobe = staticCompositionLocalOf<Wardrobe> { error("外面没有给主题") }

@Composable
fun ShelfMenu(model: AppModel, isOpen: Boolean, close: () -> Unit) {
    var isAdding by remember { mutableStateOf(false) }
    var isSetting by remember { mutableStateOf(false) }
    val context = LocalContext.current
    val adder = rememberPlaceAdder(model)
    DropdownMenu(isOpen, close) {
        Choice("今日笔记", Glyph.Today) { close(); model.today() }
        Choice("日记月历…", Glyph.Today) { close(); model.showCalendar = true }
        Choice("随手记…", Glyph.Flash) { close(); model.showQuickNote = true }
        Choice("从模板新建…", Glyph.NewDoc) { close(); model.showTemplatePicker = true }
        Choice("从剪贴板新建", Glyph.Copy) { close(); model.newDocFromClipboard(context) }
        Split()
        Choice("写作统计…", Glyph.Chart) { close(); model.showLibraryStats = true }
        Choice("关系图…", Glyph.Diagram) { close(); model.graphScope = com.welape.markio.docs.GraphScope.Full }
        Choice("导入笔记…", Glyph.OpenFile) { close(); model.showImportSheet = true }
        Choice("剪藏网页…", Glyph.Globe) { close(); model.webClipInitialUrl = "" }
        Choice("订阅…", Glyph.Globe) {
            close()
            if (model.isDesk && model.hasFeedSubscriptions) model.side.showFeeds() else model.showFeedsSheet = true
        }
        model.firstServerPlace?.let { serverPlace ->
            Split()
            Choice("网站公开…", Glyph.Globe) {
                close()
                model.serverBookPublishTarget = com.welape.markio.docs.ServerBookPublishTarget(serverPlace, null)
            }
            val waiting = model.totalWaitingQuestions
            Choice(if (waiting > 0) "访客问题（$waiting）…" else "访客问题…", Glyph.Chat) {
                close()
                model.serverQuestionsPlace = serverPlace
            }
        }
        Choice("添加来源", Glyph.Drive) { close(); isAdding = true }
        Choice("回收站", Glyph.Bin) { close(); model.section = AppModel.Section.Bin }
        Choice("设置", Glyph.Settings) { close(); isSetting = true }
    }
    DropdownMenu(isAdding, { isAdding = false }) { PlaceKinds { isAdding = false; adder(it) } }
    if (isSetting) SettingsSheet(model, LocalWardrobe.current) { isSetting = false }
}
