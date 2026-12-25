package com.welape.markio.side

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.pointerHover
import com.welape.markio.design.style
import com.welape.markio.find.Sweep
import com.welape.markio.library.PlaceID
import com.welape.markio.library.Session.Side.View
import com.welape.markio.model.AppModel
import com.welape.markio.places.AddPlace
import com.welape.markio.places.PlaceChoices
import com.welape.markio.places.PlaceMark
import com.welape.markio.places.glyph
import com.welape.markio.settings.SettingsSheet
import com.welape.markio.shelf.LocalWardrobe
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Split

/** 平板的侧栏：看哪一处、看哪一样，和最底下的几件事。 */
@Composable
fun SideBar(model: AppModel, modifier: Modifier = Modifier) {
    val safe = WindowInsets.safeDrawing.asPaddingValues()
    val side = model.side
    var isSetting by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { model.files.watch(); side.tree.build() }
    val showingFeeds = side.isShowingFeeds && model.hasFeedSubscriptions
    Column(modifier.fillMaxHeight().background(look[Use.Side]).padding(top = safe.calculateTopPadding())) {
        Switcher(model)
        Row(
            Modifier.fillMaxWidth().padding(horizontal = 10.dp).padding(bottom = 6.dp)
                .background(look[Use.SideLine].copy(alpha = 0.42f), RoundedCornerShape(10.dp)).padding(2.dp).selectableGroup(),
            Arrangement.spacedBy(2.dp),
        ) {
            for (view in View.entries) {
                val isOn = !showingFeeds && side.view == view
                Box(
                    Modifier.weight(1f).height(34.dp).clip(SHAPE)
                        .background(if (isOn) look[Use.SideWash] else look[Use.Side].copy(alpha = 0f))
                        .then(if (isOn) Modifier else Modifier.pointerHover(look[Use.SideWash].copy(alpha = 0.45f), SHAPE))
                        .selectable(isOn, role = Role.Tab) { side.isShowingFeeds = false; side.view = view }
                        .semantics { contentDescription = view.title },
                    Alignment.Center,
                ) { Icon(view.glyph, use = if (isOn) Use.SideWashInk else Use.SideInk2, size = 18.dp) }
            }
            if (model.hasFeedSubscriptions) {
                Box(
                    Modifier.weight(1f).height(34.dp).clip(SHAPE)
                        .background(if (showingFeeds) look[Use.SideWash] else look[Use.Side].copy(alpha = 0f))
                        .then(if (showingFeeds) Modifier else Modifier.pointerHover(look[Use.SideWash].copy(alpha = 0.45f), SHAPE))
                        .selectable(showingFeeds, role = Role.Tab) { side.isShowingFeeds = true }
                        .semantics { contentDescription = "订阅" },
                    Alignment.Center,
                ) { Icon(Glyph.Globe, use = if (showingFeeds) Use.SideWashInk else Use.SideInk2, size = 18.dp) }
            }
        }
        Box(Modifier.weight(1f).fillMaxWidth()) {
            if (showingFeeds) {
                com.welape.markio.docs.FeedsPane(model)
            } else {
                when (side.view) {
                    View.FILES -> TreeView(model)
                    View.SEARCH -> SearchPane(model)
                    View.TAGS -> TagsPane(model)
                    View.TODOS -> TodosPane(model)
                }
            }
        }
        Hairline(use = Use.SideLine)
        Row(
            Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 4.dp).padding(bottom = safe.calculateBottomPadding()),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Foot(Glyph.Bin, "回收站") { model.go(AppModel.Section.Bin) }
            Foot(Glyph.Settings, "设置") { isSetting = true }
            Spacer(Modifier.weight(1f))
            Foot(Glyph.NewFolder, "新建文件夹", size = 18.5.dp, use = Use.SideInk) { model.newFolder() }
            Row(
                Modifier.padding(start = 4.dp).height(34.dp).clip(RoundedCornerShape(999.dp))
                    .background(look[Use.SideWash], RoundedCornerShape(999.dp))
                    .clickable(role = Role.Button, onClick = { model.newDoc() })
                    .semantics(mergeDescendants = true) { contentDescription = "新建文档" }
                    .padding(horizontal = 12.dp),
                Arrangement.spacedBy(5.dp),
                Alignment.CenterVertically,
            ) {
                Icon(Glyph.Add, use = Use.SideWashInk, size = 15.dp)
                Words("新建", style(Voice.Ui, 13f, 650, Use.SideWashInk))
            }
        }
    }
    if (isSetting) SettingsSheet(model, LocalWardrobe.current) { isSetting = false }
}

internal val SHAPE = RoundedCornerShape(8.dp)

@Composable
private fun Foot(glyph: Glyph, name: String, size: androidx.compose.ui.unit.Dp = 17.5.dp, use: Use = Use.SideInk2, act: () -> Unit) =
    Box(Modifier.size(38.dp).clip(SHAPE).pointerHover(look[Use.SideWash].copy(alpha = 0.45f), SHAPE).clickable(role = Role.Button, onClick = act).semantics { contentDescription = name }, Alignment.Center) { Icon(glyph, use = use, size = size) }

/** 看哪一处来源，或者全部一起看。 */
@Composable
private fun Switcher(model: AppModel) {
    var isOpen by remember { mutableStateOf(false) }
    val tree = model.side.tree
    val place = tree.place?.let(model::placeOf)
    // 看着的那一处断开了，就回到全部。
    if (tree.place != null && place == null && model.isLoaded) LaunchedEffect(Unit) { tree.look(null) }
    fun choose(id: PlaceID?) {
        isOpen = false
        tree.look(id)
        // 只看这一处，找也就在这一处找。
        model.side.sweep.reach = id?.let(Sweep.Reach::OfPlace) ?: Sweep.Reach.All
        model.touched()
    }
    Box(Modifier.padding(horizontal = 10.dp, vertical = 4.dp)) {
        Row(
            Modifier.fillMaxWidth().clip(SHAPE).pointerHover(look[Use.SideWash].copy(alpha = 0.45f), SHAPE).clickable(role = Role.Button) { isOpen = true }.semantics(mergeDescendants = true) { contentDescription = "来源：${place?.name ?: "全部来源"}" }.padding(horizontal = 10.dp).heightIn(min = 46.dp),
            Arrangement.spacedBy(10.dp), Alignment.CenterVertically,
        ) {
            Icon(place?.glyph ?: Glyph.All, use = Use.SideInk2, size = 20.dp)
            Words(place?.name ?: "全部来源", style(Voice.Ui, 15.5f, 600, Use.SideInk), Modifier.weight(1f))
            if (place != null) PlaceMark(model.status[place.id], Use.SideInk2)
            Icon(Glyph.Down, use = Use.SideInk2, size = 18.dp)
        }
        DropdownMenu(isOpen, { isOpen = false }) {
            Choice("全部来源", Glyph.All, isOn = place == null) { choose(null) }
            for (one in model.places) Choice(one.name, one.glyph, isOn = one.id == place?.id) { choose(one.id) }
            Split()
            AddPlace(model) { open -> Choice("添加来源…", Glyph.Add, act = open) }
            if (place != null) { Split(); PlaceChoices(model, place) { isOpen = false } }
        }
    }
}

/** 侧栏里几种看法共用的一行。`isOn` 是选中的。 */
@OptIn(ExperimentalFoundationApi::class)
@Composable
internal fun SideLine(
    name: String, modifier: Modifier = Modifier, depth: Int = 0, isOn: Boolean = false, isStrong: Boolean = false, lines: Int = 1,
    act: (() -> Unit)? = null, more: (() -> Unit)? = null, icon: @Composable (Use) -> Unit, trailing: @Composable RowScope.(Use) -> Unit = {},
) = Row(
    Modifier.fillMaxWidth().padding(horizontal = 8.dp).clip(SHAPE)
        .background(if (isOn) look[Use.SideWash] else look[Use.Side])
        .then(if (isOn) Modifier else Modifier.pointerHover(look[Use.SideWash].copy(alpha = 0.45f), SHAPE))
        .then(if (act == null) Modifier else Modifier.combinedClickable(role = Role.Button, onLongClickLabel = more?.let { "更多" }, onLongClick = more, onClick = act))
        .semantics { selected = isOn }
        .then(modifier)
        // 太深的不再往里缩，不然名字一个字也放不下。
        .padding(start = 8.dp + 14.dp * minOf(depth, 9), end = 8.dp).heightIn(min = HEIGHT),
    Arrangement.spacedBy(8.dp), Alignment.CenterVertically,
) {
    Box(Modifier.width(20.dp), Alignment.Center) { icon(if (isOn) Use.SideWashInk else Use.SideInk2) }
    Words(name, style(Voice.Ui, 15f, if (isStrong) 600 else 420, if (isOn) Use.SideWashInk else Use.SideInk), Modifier.weight(1f), lines, keepsTail = lines == 1)
    trailing(if (isOn) Use.SideWashInk else Use.SideInk2)
}

internal val HEIGHT = 42.dp

/** 同名的几个，后面跟上在哪个文件夹。 */
@Composable
internal fun Whereabouts(folder: String, use: Use) = Words(folder, style(Voice.Ui, 12.5f, use = use), Modifier.widthIn(max = 100.dp))
