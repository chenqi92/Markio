package com.welape.markio.side

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.docs.Empty
import com.welape.markio.docs.FileMenu
import com.welape.markio.docs.copy
import com.welape.markio.library.DocCard
import com.welape.markio.library.TagCount
import com.welape.markio.model.AppModel
import com.welape.markio.model.Where
import com.welape.markio.shell.Choice
import com.welape.markio.shell.NameDialog
import com.welape.markio.text.Natural

/** 标签照 `/` 分层以后的一行。只写了 `#项目/甲` 的，外面那层“项目”也要有，它自己没有次数。 */
internal data class TagLine(val name: String, val depth: Int, val count: Int?) { val short get() = name.substringAfterLast('/') }

internal fun tagLines(tags: List<TagCount>, open: Set<String>): List<TagLine> {
    val counts = tags.associate { it.name to it.count }
    val names = counts.keys.flatMapTo(HashSet()) { name -> generateSequence(name) { it.substringBeforeLast('/', "").ifEmpty { null } } }
    val below = names.groupBy { it.substringBeforeLast('/', "") }
    val out = ArrayList<TagLine>()
    fun add(above: String, depth: Int) {
        for (name in Natural.sorted(below[above].orEmpty()) { it }) {
            out += TagLine(name, depth, counts[name])
            if (name in open) add(name, depth + 1)
        }
    }
    add("", 0)
    return out
}

/** 全部标签，照 `/` 分层。点一个，在下面列出带它的文档。 */
@Composable
internal fun TagsPane(model: AppModel) {
    val side = model.side
    val context = LocalContext.current
    var open by remember { mutableStateOf(emptySet<String>()) }
    val docs = remember { mutableStateMapOf<String, List<DocCard>>() }
    var renaming by remember { mutableStateOf<String?>(null) }
    var mergingPair by remember { mutableStateOf<Pair<String, String>?>(null) }
    var menu by remember { mutableStateOf<String?>(null) }
    LaunchedEffect(side.tag) {
        val tag = side.tag ?: return@LaunchedEffect
        side.tag = null
        open = open + generateSequence(tag) { it.substringBeforeLast('/', "").ifEmpty { null } }
    }
    LaunchedEffect(open, model.docs) { for (name in open) model.attempt { model.library.docs(name) }?.let { docs[name] = it } }
    val lines = tagLines(model.tags, open)
    Column(Modifier.fillMaxSize()) {
        side.sweep.report?.let { ReportBox(side.sweep, it) }
        if (lines.isEmpty() && model.isLoaded) Empty(Glyph.Tag, "还没有标签")
        LazyColumn(Modifier.weight(1f), contentPadding = PaddingValues(bottom = 24.dp)) {
            for (line in lines) {
                item("#${line.name}") {
                    val isOpen = line.name in open
                    Box {
                        SideLine(
                            line.short, Modifier.semantics { contentDescription = "标签 ${line.name}，${line.count ?: 0} 篇"; stateDescription = if (isOpen) "展开着" else "收着" }, line.depth,
                            act = { open = if (isOpen) open - line.name else open + line.name }, more = { menu = line.name }, icon = { Icon(Glyph.Next, Modifier.rotate(if (isOpen) 90f else 0f), it, 18.dp) },
                        ) { use -> line.count?.let { Words("$it", digits(12.5f, use)) } }
                        DropdownMenu(menu == line.name, { menu = null }) {
                            if (model.writable.isNotEmpty()) {
                                Choice("改名或并入…", Glyph.Edit) { menu = null; renaming = line.name }
                            }
                            Choice("拷贝", Glyph.Copy) { menu = null; context.copy("#${line.name}") }
                        }
                    }
                }
                // 里面一层的标签在它自己那里列，这里只列正好带这一个的。
                if (line.name in open) items(docs[line.name].orEmpty(), { "${line.name} ${it.id}" }) { card ->
                    var isOpen by remember { mutableStateOf(false) }
                    Box {
                        SideLine(card.name, Modifier.padding(start = 6.dp), line.depth + 1, model.doc == card.id, act = { model.show(card.id, isPassing = true) }, more = { isOpen = true }, icon = { Icon(Glyph.Doc, use = it, size = 17.dp) })
                        FileMenu(model, listOf(Where(card.place, card.path)), isOpen) { isOpen = false }
                    }
                }
            }
        }
    }
    renaming?.let { old ->
        NameDialog("改名", old, { renaming = null }) { rawNew ->
            val target = rawNew.trim().trim('#')
            if (target.isNotEmpty() && target != old) {
                val exists = model.tags.any { it.name == target || it.name.startsWith("$target/") }
                if (exists) {
                    mergingPair = old to target
                } else {
                    side.sweep.rename(old, target)
                }
            }
        }
    }
    mergingPair?.let { (old, target) ->
        val affected = model.tags.filter { it.name == old || it.name.startsWith("$old/") }.sumOf { it.count }
        AlertDialog(
            onDismissRequest = { mergingPair = null },
            confirmButton = {
                TextButton({
                    mergingPair = null
                    side.sweep.rename(old, target)
                }) { Text("合并标签") }
            },
            dismissButton = { TextButton({ mergingPair = null }) { Text("取消") } },
            title = { Text("把 #$old 并入 #$target？") },
            text = { Text("将修改约 $affected 篇笔记里的标签，合并后可一键撤销。") },
        )
    }
}
