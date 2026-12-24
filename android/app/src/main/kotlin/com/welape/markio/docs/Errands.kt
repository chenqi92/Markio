package com.welape.markio.docs

import android.content.ActivityNotFoundException
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.model.AppModel
import com.welape.markio.model.Files
import com.welape.markio.model.Where
import com.welape.markio.model.name
import com.welape.markio.places.glyph
import com.welape.markio.platform.lend
import com.welape.markio.platform.toView

/** 文件的那几个弹窗，都挂在最外面：菜单一收，挂在上面的也跟着没了。 */
@Composable
fun Errands(model: AppModel) {
    val files = model.files
    val context = LocalContext.current
    if (files.moving.isNotEmpty()) MoveSheet(files, files.moving) { files.moving = emptyList() }
    val throwing = files.throwing
    if (throwing.isNotEmpty()) AlertDialog(
        { files.throwing = emptyList() }, { TextButton({ files.trash(throwing, isSure = true) }) { Text("删除", color = look[Use.Bad]) } },
        dismissButton = { TextButton({ files.throwing = emptyList() }) { Text("取消") } },
        title = { Text(throwing.singleOrNull()?.let { "删除“${it.name}”？" } ?: "删除这 ${throwing.size} 个？") },
        text = { Text("里面有 ${throwing.sumOf { maxOf(1, files.count(it)) }} 个文件，一起放进回收站。") },
    )
    model.closing?.let { closing ->
        fun then(work: suspend () -> Unit): () -> Unit = { model.closing = null; model.act(work) }
        AlertDialog(
            { model.closing = null }, { TextButton(then(closing::save)) { Text("存") } },
            dismissButton = {
                TextButton({ model.closing = null }) { Text("取消") }
                TextButton(then(closing::drop)) { Text("不存", color = look[Use.Bad]) }
            },
            title = { Text(closing.words) }, text = { Text("不存的话，上次存过以后改的就没了。") },
        )
    }
    KeepGift(model)
    model.gift?.let { GiftSheet(model, it) }
    model.parcel?.let { ParcelSheet(model, it) { model.parcel = null } }
    model.handing?.let { own ->
        LaunchedEffect(own) {
            model.handing = null
            model.act {
                val uri = context.lend(own.name, model.library.read(own.path, own.place))
                try {
                    context.startActivity(toView(uri, own.name))
                } catch (_: ActivityNotFoundException) {
                    model.trouble = "没有能打开“${own.name}”的应用"
                }
            }
        }
    }
}

/** 移动到哪个文件夹。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun MoveSheet(files: Files, moving: List<Where>, close: () -> Unit) = ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.List]) {
    var words by remember { mutableStateOf("") }
    LaunchedEffect(Unit) { files.watch() }
    val goals = remember(moving, files.trees) { files.folders(moving.first().place).filter { files.canMove(moving, it) } }
    LazyColumn(Modifier.fillMaxWidth()) {
        item { SectionTitle("移动到", Modifier.padding(horizontal = 22.dp).padding(bottom = 4.dp)) }
        if (goals.size > 8) item { SearchField(words, "文件夹", isEager = false) { words = it } }
        items(goals.filter { it.path.contains(words.trim(), ignoreCase = true) }, { it.path }) { goal ->
            Row(
                Modifier.fillMaxWidth().clickable(role = Role.Button) { close(); files.move(moving, goal) }.padding(horizontal = 22.dp).heightIn(min = 50.dp),
                Arrangement.spacedBy(12.dp), Alignment.CenterVertically,
            ) {
                Icon(if (goal.path.isEmpty()) files.placeAt(goal)?.glyph ?: Glyph.Folder else Glyph.Folder, use = Use.Accent, size = 21.dp)
                Words(goal.path.replace("/", " / ").ifEmpty { files.title(goal) }, style(Voice.Ui, 15.5f), lines = 2)
            }
        }
    }
}
