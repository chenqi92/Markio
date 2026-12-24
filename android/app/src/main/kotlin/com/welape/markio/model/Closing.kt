package com.welape.markio.model

import com.welape.markio.editor.Editor

/** 关了自动保存，要关掉的几篇里有没存的，问一句存不存。`then` 是定了以后接着关。 */
class Closing(private val editors: List<Editor>, private val then: () -> Unit) {
    val words get() = editors.words()

    /** 存好了才关。没存进去的原因编辑器会说，先不关。 */
    suspend fun save() {
        editors.forEach { it.save() }
        if (editors.none(Editor::isUnsaved)) then()
    }

    /** 回到上次存的样子再关。 */
    suspend fun drop() {
        editors.forEach { it.discard() }
        then()
    }
}

internal fun List<Editor>.words() = singleOrNull()?.let { "“${it.card.name}”还没存" } ?: "$size 篇还没存"
