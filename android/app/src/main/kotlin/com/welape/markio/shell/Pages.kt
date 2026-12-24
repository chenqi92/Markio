package com.welape.markio.shell

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.key
import androidx.compose.runtime.movableContentOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.listSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.runtime.snapshotFlow
import com.welape.markio.docs.BinScreen
import com.welape.markio.docs.DocList
import com.welape.markio.docs.FilesScreen
import com.welape.markio.docs.SearchScreen
import com.welape.markio.docs.TodoScreen
import com.welape.markio.editor.Editor
import com.welape.markio.library.DocID
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.AppModel.Spot
import com.welape.markio.model.isInside
import com.welape.markio.shelf.ShelfScreen

/** 列表那几页。点开一篇、换了一页再回来，还停在刚才那一行。 */
@Composable
internal fun rememberPages(model: AppModel): @Composable (Section) -> Unit {
    val kept = rememberSaveableStateHolder()
    LaunchedEffect(kept) {
        var last = model.section
        val passed = LinkedHashSet<Section>()
        snapshotFlow { model.section }.collect { now ->
            // 走进去的那几页，退出来就不记了，不然看过多少标签就攒多少。再往里走的，路过的几层还要回来。
            if (last != now && !last.isRoot) passed += last
            val left = passed.filter { it == now || it !is Section.InFolder || now == Section.Files || now is Section.InFolder && !now.own.isInside(it.own) }
            for (one in left) { if (one != now) kept.removeState(one.key); passed -= one }
            last = now
        }
    }
    return remember(kept) {
        movableContentOf { section ->
            key(section) {
                kept.SaveableStateProvider(section.key) {
                    when (section) {
                        Section.Shelf -> ShelfScreen(model)
                        Section.Todos -> TodoScreen(model)
                        Section.Search -> SearchScreen(model)
                        Section.Bin -> BinScreen(model)
                        Section.Files -> FilesScreen(model, null)
                        is Section.InFolder -> FilesScreen(model, section.own)
                        else -> DocList(model, section)
                    }
                }
            }
        }
    }
}

/** 问的那一页开着没有、说的是哪一次、正填着的半句话，也一样。 */
@Composable
internal fun KeepAide(model: AppModel) { rememberSaveable(saver = listSaver<AppModel, String>({ it.aide.kept() }, { model.also { one -> one.aide.restore(it) } })) { model } }

/** 切出去被系统收走了，再回来还是这一页、这一篇、看到的那一行。 */
@Composable
internal fun KeepSeat(model: AppModel) {
    rememberSaveable(saver = listSaver<AppModel, String>(
        {
            val open = model.doc?.let(model.keeping::find) as? Editor
            listOf(model.section.key, model.root.key, model.words, model.doc?.toString().orEmpty(), "${open?.stance?.top ?: 0}")
        },
        { (section, root, words, doc, top) ->
            // 应用还活着的时候，它自己记得，只差看到哪一行。
            if (model.isLoaded) { if (doc.isNotEmpty() && "${model.doc}" == doc) model.spot = Spot.Top(top.toInt()) } else {
                model.section = Section.of(root) ?: Section.Shelf
                model.section = Section.of(section) ?: Section.Shelf
                model.words = words
                if (doc.isNotEmpty()) model.show(DocID.fromString(doc), Spot.Top(top.toInt()))
            }
            model
        },
    )) { model }
}
