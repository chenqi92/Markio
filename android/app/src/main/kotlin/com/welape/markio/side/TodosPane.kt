package com.welape.markio.side

import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.runtime.Composable
import androidx.compose.ui.unit.dp
import com.welape.markio.docs.TodoList
import com.welape.markio.model.AppModel

/** 没做完的事，按文档分开。勾、反悔都和手机上那一页一样。 */
@Composable
internal fun TodosPane(model: AppModel) = TodoList(model, PaddingValues(bottom = 24.dp), isSide = true)
