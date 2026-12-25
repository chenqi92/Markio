package com.welape.markio.side

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.design.Glyph
import com.welape.markio.find.Sweep
import com.welape.markio.library.Session.Side.View
import com.welape.markio.model.AppModel

/** 平板的侧栏现在看哪一样，开着还是收着，多宽。 */
@Stable
class SideState(model: AppModel) {
    var view by mutableStateOf(View.FILES)
    val tree = TreeState(model)

    /** 全库查找和替换。 */
    val sweep = Sweep(model)

    /** 再按一次全库查找，光标回到输入框。 */
    var searching by mutableIntStateOf(0); private set

    /** 要在标签那一栏里展开哪一个。 */
    var tag by mutableStateOf<String?>(null)
    var width by mutableFloatStateOf(270f)

    /** 开着还是藏起来了，重开还照这样。 */
    var isShown by mutableStateOf(true)

    /** 竖着拿放不下，开着的也先收在一边，叫一声才盖上来。 */
    var isTucked by mutableStateOf(false)

    /** 窗口窄得要收在一边。 */
    var isNarrow by mutableStateOf(false); private set
    var isShowingFeeds by mutableStateOf(false)
    val isOut get() = isShown && !isTucked

    fun fit(isNarrow: Boolean) {
        if (isNarrow == this.isNarrow) return
        this.isNarrow = isNarrow
        isTucked = isNarrow
    }

    fun show(view: View) {
        isShowingFeeds = false
        this.view = view
        put(true)
        if (view == View.SEARCH) searching++
    }

    fun showFeeds() {
        isShowingFeeds = true
        put(true)
    }

    /** 露出来，或者收起来。窄的时候收起来只是眼前，不算以后都不要了。 */
    fun put(isOut: Boolean) { if (isOut) { isShown = true; isTucked = false } else if (isNarrow) isTucked = true else isShown = false }

    companion object {
        val LEAST = 210f
        val MOST = 420f
    }
}

val View.title get() = when (this) { View.FILES -> "文件"; View.SEARCH -> "搜索"; View.TAGS -> "标签"; View.TODOS -> "待办" }
val View.glyph get() = when (this) { View.FILES -> Glyph.Folder; View.SEARCH -> Glyph.Search; View.TAGS -> Glyph.Tag; View.TODOS -> Glyph.Todo }
