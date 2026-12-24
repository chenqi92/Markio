package com.welape.markio.docs

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Icon
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.FileNode
import com.welape.markio.library.Place
import com.welape.markio.model.AppModel
import com.welape.markio.model.Parcel
import com.welape.markio.model.weigh
import com.welape.markio.platform.giveUp
import com.welape.markio.platform.lent
import com.welape.markio.platform.rememberFolderPicker
import com.welape.markio.platform.shareRoom
import com.welape.markio.platform.toSend

/** 带走一份：有哪几个文件、多大、什么带不上，去掉不要的，放进一个文件夹或者分享一个压缩包。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ParcelSheet(model: AppModel, parcel: Parcel, close: () -> Unit) = ModalBottomSheet(
    // 正抄着的时候，先停下来再收。
    { if (parcel.step != null) parcel.stop() else close() }, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.List],
) {
    val context = LocalContext.current
    DisposableEffect(parcel) { onDispose(parcel::stop) }
    val folder = rememberFolderPicker { tree, name ->
        parcel.toFolder(tree) { made -> close(); model.said = "放进“$name”里的“$made”了" }
        // 只用这一次，不占着权限。抄完了再还。
        parcel.afterwards { if (model.places.none { (it.origin as? Place.Origin.Folder)?.tree == tree }) context.contentResolver.giveUp(tree) }
    }
    val step = parcel.step
    val plan = parcel.plan
    Column(Modifier.padding(horizontal = 22.dp).padding(bottom = 20.dp), Arrangement.spacedBy(8.dp)) {
        SectionTitle("带走“${parcel.name}”")
        val about = if (plan == null) if (parcel.trouble == null) "正在看有哪些文件" else "" else "${parcel.files.size} 个文件，${weigh(parcel.size)}"
        Words(about, style(Voice.Ui, 14f, use = Use.Ink2))
        parcel.trouble?.let { Words(it, style(Voice.Ui, 14f, use = Use.Bad), lines = 3) }
        Ticked("链接指到的几篇也带上", parcel.withLinked, step == null) { parcel.look(it) }
        LazyColumn(Modifier.weight(1f, fill = false).heightIn(max = 440.dp)) {
            items(plan?.files.orEmpty(), { it.path }) { file ->
                // 选中的几篇一定带，附件能去掉。
                Ticked(file.goal, file.path !in parcel.leaving, step == null && !file.isDoc, "${file.goal}，${weigh(file.size)}", { Icon(glyph(FileNode.Kind.of(file.path)), use = Use.Ink2, size = 18.dp) }, { Words(weigh(file.size), digits(13f)) }) { parcel.leave(file.path, !it) }
            }
            if (parcel.left.isNotEmpty()) item("带不上的") { Words("带不上的", style(Voice.Ui, 13.5f, 600, Use.Need), Modifier.padding(top = 14.dp, bottom = 4.dp)) }
            items(parcel.left) { Words(it, style(Voice.Ui, 13.5f, use = Use.Ink2), Modifier.padding(vertical = 4.dp), lines = 2) }
        }
        if (step != null) Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
            LinearProgressIndicator({ step.done.toFloat() / maxOf(1, step.all) }, Modifier.weight(1f).semantics { contentDescription = "第 ${step.done} 个，共 ${step.all} 个" })
            Words("${step.done} / ${step.all}", digits(13f))
            TextButton(parcel::stop) { Text("停") }
        } else Row(Modifier.fillMaxWidth().heightIn(min = 48.dp), Arrangement.spacedBy(10.dp, Alignment.End), Alignment.CenterVertically) {
            OutlinedButton({ folder() }, enabled = parcel.files.isNotEmpty()) { Text("放进文件夹…") }
            Button({ parcel.toZip(context.shareRoom()) { file -> close(); context.startActivity(toSend(context.lent(file), file.name)) } }, enabled = parcel.files.isNotEmpty()) { Text("分享压缩包") }
        }
    }
}

@Composable
private fun Ticked(name: String, isOn: Boolean, isFree: Boolean, label: String = name, icon: (@Composable () -> Unit)? = null, trailing: (@Composable () -> Unit)? = null, change: (Boolean) -> Unit) = Row(
    Modifier.fillMaxWidth().toggleable(isOn, isFree, Role.Checkbox, onValueChange = change).semantics(mergeDescendants = true) { contentDescription = label }.heightIn(min = 46.dp),
    Arrangement.spacedBy(9.dp), Alignment.CenterVertically,
) {
    Box(Modifier.size(28.dp), Alignment.Center) { Checkbox(isOn, null, enabled = isFree) }
    icon?.invoke()
    Words(name, style(Voice.Ui, 14.5f), Modifier.weight(1f), lines = 2)
    trailing?.invoke()
}
