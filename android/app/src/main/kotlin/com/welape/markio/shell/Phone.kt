package com.welape.markio.shell

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.welape.markio.docs.BinScreen
import com.welape.markio.docs.DocList
import com.welape.markio.docs.SearchScreen
import com.welape.markio.docs.TodoScreen
import com.welape.markio.library.DocID
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.shelf.ShelfScreen

/** 手机：下面浮着一条，写的时候整屏都给字。 */
@Composable
fun Phone(model: AppModel, editor: @Composable (DocID, (() -> Unit)?) -> Unit) = Box(Modifier.fillMaxSize()) {
    AnimatedContent(
        Step(model.section, model.doc), Modifier.fillMaxSize(), contentKey = { it.doc ?: it.section },
        transitionSpec = {
            val way = targetState.depth.compareTo(initialState.depth)
            if (way == 0) fadeIn() togetherWith fadeOut()
            else (slideInHorizontally { it / 4 * way } + fadeIn()) togetherWith (slideOutHorizontally { -it / 4 * way } + fadeOut())
        },
    ) { step ->
        if (step.doc != null) editor(step.doc) { model.back() } else when (step.section) {
            Section.Shelf -> ShelfScreen(model)
            Section.Todos -> TodoScreen(model)
            Section.Search -> SearchScreen(model)
            Section.Bin -> BinScreen(model)
            else -> DocList(model, step.section)
        }
    }
    AnimatedVisibility(
        model.doc == null, Modifier.align(Alignment.BottomCenter),
        enter = slideInVertically { it } + fadeIn(), exit = slideOutVertically { it } + fadeOut(),
    ) {
        val below = WindowInsets.safeDrawing.asPaddingValues().calculateBottomPadding()
        LocalStage.current.backdrop?.let {
            PhoneBar(tab(model.section), it, Modifier.padding(start = 20.dp, end = 20.dp, bottom = maxOf(below, 14.dp) + 4.dp)) { tab -> model.section = section(tab) }
        }
    }
}

private data class Step(val section: Section, val doc: DocID?) {
    /** 走进去几层，决定从哪边滑进来。 */
    val depth = when {
        doc != null -> 2
        section is Section.OfBook || section is Section.OfPlace || section is Section.OfTag || section == Section.Bin -> 1
        else -> 0
    }
}

/** 文集、来源、标签都是从书架走进去的。 */
private fun tab(section: Section) = when (section) {
    Section.All -> Tab.Docs
    Section.Todos -> Tab.Todos
    Section.Search -> Tab.Search
    else -> Tab.Shelf
}

private fun section(tab: Tab) = when (tab) {
    Tab.Shelf -> Section.Shelf
    Tab.Docs -> Section.All
    Tab.Todos -> Section.Todos
    Tab.Search -> Section.Search
}
