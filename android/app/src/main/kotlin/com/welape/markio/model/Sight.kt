package com.welape.markio.model

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.editor.ViewMode

/** 正文怎么看：字多大、源码折不折行、新开的用哪种看法。改了当场变，也记住。 */
@Stable
class Sight(private val memory: Memory) {
    private var nowZoom by mutableStateOf(memory.zoom)
    var zoom: Float
        get() = nowZoom
        set(new) { nowZoom = new.coerceIn(ZOOMS.first(), ZOOMS.last()); memory.zoom = nowZoom }

    private var wraps by mutableStateOf(memory.isWrapped)
    var isWrapped: Boolean
        get() = wraps
        set(new) { wraps = new; memory.isWrapped = new }

    private var blanks by mutableStateOf(memory.showsBlanks)
    var showsBlanks: Boolean
        get() = blanks
        set(new) { blanks = new; memory.showsBlanks = new }

    private var saves by mutableStateOf(memory.savesItself)
    var savesItself: Boolean
        get() = saves
        set(new) { saves = new; memory.savesItself = new }

    private var focuses by mutableStateOf(memory.isFocusing)
    var isFocusing: Boolean
        get() = focuses
        set(new) { focuses = new; memory.isFocusing = new }

    private var first by mutableStateOf(ViewMode.entries.firstOrNull { it.name == memory.view } ?: ViewMode.Page)

    /** 头一次打开的用哪种看法。 */
    var view: ViewMode
        get() = first
        set(new) { first = new; memory.view = new.name }

    /** 大一档、小一档。 */
    fun step(by: Int) { zoom = if (by > 0) ZOOMS.firstOrNull { it > zoom + 0.01f } ?: zoom else ZOOMS.lastOrNull { it < zoom - 0.01f } ?: zoom }

    companion object { val ZOOMS = listOf(0.75f, 0.85f, 1f, 1.1f, 1.25f, 1.5f, 1.75f, 2f) }
}
