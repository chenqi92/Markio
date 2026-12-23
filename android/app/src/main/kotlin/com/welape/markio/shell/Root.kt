package com.welape.markio.shell

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.movableContentOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Use
import com.welape.markio.design.look
import com.welape.markio.editor.EditorScreen
import com.welape.markio.library.DocID
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section

/** 窄的地方是下面一条，宽的地方是侧栏。折叠屏开合只是换个宽窄：正写着的那一篇搬过去，光标、撤销都还在。 */
@Composable
fun Root(model: AppModel) {
    val stage = remember { Stage() }
    val editor = remember { movableContentOf<DocID, (() -> Unit)?> { id, back -> EditorScreen(model, id, back) } }
    CompositionLocalProvider(LocalStage provides stage) {
        BoxWithConstraints(Modifier.fillMaxSize().background(look[Use.Page])) {
            if (maxWidth < 600.dp) Phone(model, editor) else Desk(model, maxWidth, editor)
            stage.over?.invoke()
        }
    }
    BackHandler(model.doc != null || model.section != Section.Shelf) { model.back() }
    model.trouble?.let { trouble ->
        AlertDialog(
            { model.trouble = null }, { TextButton({ model.trouble = null }) { Text("好") } },
            title = { Text("没做成") }, text = { Text(trouble) },
        )
    }
}
