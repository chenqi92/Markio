package com.welape.markio.docs

import android.os.SystemClock
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextDecoration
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
import com.welape.markio.library.SaveResult
import com.welape.markio.library.Todo
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Spot
import com.welape.markio.shell.Screen
import com.welape.markio.text.Span
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** 所有文档里没做完的事，按哪一篇归在一起。 */
@Composable
fun TodoScreen(model: AppModel) = Screen("待办") { room -> TodoList(model, room) }

/** 手机上一整页，平板上在侧栏里：点一下打勾画线，1.6 秒内再点一下即撤回，不弹撤销横幅；离开时立即落盘。 */
@Composable
internal fun TodoList(model: AppModel, room: PaddingValues, isSide: Boolean = false) {
    val scope = rememberCoroutineScope()
    var todos by remember { mutableStateOf<List<Todo>?>(null) }
    var turn by remember { mutableIntStateOf(0) }
    var ticked by remember { mutableStateOf(emptyMap<String, Todo>()) }
    val pending = remember { HashMap<String, Job>() }

    LaunchedEffect(model.docs, turn) {
        val now = model.attempt { model.library.todos() } ?: todos.orEmpty()
        todos = now
        ticked = ticked.filterKeys { key -> now.any { it.key == key } }
    }

    DisposableEffect(Unit) {
        onDispose {
            val remaining = ticked.values.toList()
            for (job in pending.values) job.cancel()
            pending.clear()
            if (remaining.isNotEmpty()) {
                model.finish {
                    for (todo in remaining) finish(model, todo)
                }
            }
        }
    }

    fun toggleTick(todo: Todo) {
        val key = todo.key
        // 1.6 秒内再点一下立即反悔撤回，还没写盘所以不留垃圾历史、也不弹横条。
        val existing = pending.remove(key)
        if (existing != null) {
            existing.cancel()
            ticked = ticked - key
            return
        }
        ticked = ticked + (key to todo)
        pending[key] = scope.launch {
            delay(UNDO_WINDOW_MS)
            pending.remove(key)
            if (key !in ticked) return@launch
            model.act {
                var isDone = false
                try {
                    isDone = finish(model, todo)
                } finally {
                    ticked = ticked - key
                }
                if (isDone) turn++
            }
        }
    }

    Box(Modifier.fillMaxSize()) {
        if (todos?.isEmpty() == true) Empty(Glyph.Check, "没有没做完的事")
        // 取来了再摆，不然一开始是空的，记着的位置就没了。
        todos?.let { all -> LazyColumn(Modifier.fillMaxSize(), contentPadding = room) {
            for ((card, own) in all.groupBy { it.card }) {
                item("${card.id}") {
                    Words(card.name, style(Voice.Ui, 13f, 550, Use.Ink2), Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, top = 16.dp, bottom = 4.dp).semantics { heading() })
                }
                itemsIndexed(own, { _, todo -> todo.key }) { at, todo ->
                    if (at > 0) Hairline(Modifier.padding(start = 56.dp, end = 20.dp))
                    TodoRow(todo, todo.key in ticked, model.isWritable(card.place), { toggleTick(todo) }) {
                        model.show(card.id, Spot.Words(Span.at(todo.mark), isLit = true), isPassing = isSide)
                    }
                }
            }
        } }
    }
}

/** 1.6 秒内再点一次可撤回。 */
private const val UNDO_WINDOW_MS = 1_600L
private val Todo.key get() = "${card.id}#$mark"

@Composable
private fun TodoRow(todo: Todo, isDone: Boolean, isFree: Boolean, toggle: () -> Unit, open: () -> Unit) {
    val now = look
    Row(
        Modifier.fillMaxWidth()
            .pointerHover(now[Use.Wash].copy(alpha = 0.45f), RoundedCornerShape(0.dp))
            .padding(start = 8.dp, end = 20.dp),
        verticalAlignment = Alignment.Top,
    ) {
        Box(
            Modifier.size(48.dp)
                .toggleable(isDone, isFree, Role.Checkbox) { toggle() }
                .semantics { contentDescription = if (isDone) "点一下撤回：${todo.text}" else "做完了：${todo.text}" },
            Alignment.Center,
        ) {
            val shape = RoundedCornerShape(now.skin.shape.radius.coerceAtMost(5.dp))
            if (isDone) Box(Modifier.size(20.dp).background(now[Use.Accent], shape), Alignment.Center) { Icon(Glyph.Check, use = Use.OnAccent, size = 18.dp) }
            else Box(Modifier.size(20.dp).border(1.6.dp, now[if (isFree) Use.Edge else Use.Line], shape))
        }
        val words = style(Voice.Text, now.skin.type.rowSize, use = if (isDone) Use.Ink3 else Use.Ink)
        Words(todo.text, if (isDone) words.copy(textDecoration = TextDecoration.LineThrough) else words, Modifier.weight(1f).clickable(onClick = open).padding(vertical = 13.dp), lines = 4)
    }
}

/** 只改方括号里那一个字，旁边开着的那一篇跟着变。那里已经不是没打勾的方框就不动它，返回假。 */
private suspend fun finish(model: AppModel, todo: Todo): Boolean {
    val doc = todo.card.id
    var (_, text, version) = model.library.open(doc, isQuiet = true)
    while (todo.mark > 0 && text.startsWith("[ ]", todo.mark - 1)) {
        when (val result = model.library.save(doc, text.replaceRange(todo.mark, todo.mark + 1, "x"), version)) {
            is SaveResult.Written -> return true.also { model.tell(doc) }
            // 同一篇里刚勾过另一条。
            is SaveResult.ChangedOnDisk -> { text = result.text; version = result.version }
        }
    }
    return false
}
