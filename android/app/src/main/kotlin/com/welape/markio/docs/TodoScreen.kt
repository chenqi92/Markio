package com.welape.markio.docs

import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.Todo
import com.welape.markio.model.AppModel
import com.welape.markio.shell.Screen
import com.welape.markio.text.Span

/** 所有文档里没做完的事，按哪一篇归在一起。 */
@Composable
fun TodoScreen(model: AppModel) {
    var todos by remember { mutableStateOf<List<Todo>?>(null) }
    LaunchedEffect(model.docs) { todos = model.attempt { model.library.todos() }.orEmpty() }
    Screen("待办") { room ->
        if (todos?.isEmpty() == true) Empty(Glyph.Check, "没有没做完的事")
        LazyColumn(Modifier.fillMaxSize(), contentPadding = room) {
            for ((card, own) in todos.orEmpty().groupBy { it.card }) {
                item("${card.id}") {
                    Words(card.name, style(Voice.Ui, 13f, 550, Use.Ink2), Modifier.fillMaxWidth().padding(start = 20.dp, end = 20.dp, top = 16.dp, bottom = 4.dp).semantics { heading() })
                }
                itemsIndexed(own, { _, todo -> "${card.id}#${todo.mark}" }) { at, todo ->
                    if (at > 0) Hairline(Modifier.padding(start = 56.dp, end = 20.dp))
                    TodoRow(todo, { model.run { finish(model, todo) } }) { model.show(card.id, Span.at(todo.mark)) }
                }
            }
        }
    }
}

@Composable
private fun TodoRow(todo: Todo, done: () -> Unit, open: () -> Unit) {
    val now = look
    Row(Modifier.fillMaxWidth().padding(start = 8.dp, end = 20.dp), verticalAlignment = Alignment.CenterVertically) {
        Box(Modifier.size(48.dp).clickable(role = Role.Checkbox, onClick = done).semantics { contentDescription = "做完了：${todo.text}" }, Alignment.Center) {
            Box(Modifier.size(20.dp).border(1.6.dp, now[Use.Edge], RoundedCornerShape(now.skin.shape.radius.coerceAtMost(5.dp))))
        }
        Words(todo.text, style(Voice.Text, now.skin.type.rowSize), Modifier.weight(1f).clickable(onClick = open).padding(vertical = 13.dp), lines = 4)
    }
}

/** 只改方括号里那一个字。文档在这期间变过，就不动它，重新取一遍。 */
private suspend fun finish(model: AppModel, todo: Todo) {
    val opened = model.library.open(todo.card.id)
    if (todo.mark > 0 && opened.text.startsWith("[ ]", todo.mark - 1)) {
        model.library.save(todo.card.id, opened.text.replaceRange(todo.mark, todo.mark + 1, "x"), opened.version)
    }
}
