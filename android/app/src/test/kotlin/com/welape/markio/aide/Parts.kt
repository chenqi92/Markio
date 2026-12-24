package com.welape.markio.aide

import android.os.SystemClock
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import androidx.core.view.children
import com.welape.markio.Stagehand
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch

/** 等一件要跑一会儿的事，界面照样走。直接堵着主线程等，会和界面互相等死。 */
fun <T> Stagehand.get(work: suspend () -> T): T {
    var done: Result<T>? = null
    CoroutineScope(Dispatchers.Main).launch { done = runCatching { work() } }
    wait("做完") { done != null }
    return done!!.getOrThrow()
}

/** 露在屏幕上的几截回答，从上到下。 */
fun Stagehand.parts(): List<AnswerView> {
    fun all(view: View): List<AnswerView> = listOfNotNull(view as? AnswerView) + (view as? ViewGroup)?.children?.flatMap(::all)?.toList().orEmpty()
    return all(activity.window.decorView).filter { it.isAttachedToWindow && it.isShown && it.width > 0 }.sortedBy { view -> IntArray(2).also(view::getLocationInWindow)[1] }
}

/** 手指点在 `words` 头一次出现的地方。 */
fun AnswerView.tap(words: String) {
    val at = "$text".indexOf(words)
    check(at >= 0) { "没有“$words”：$text" }
    val line = layout.getLineForOffset(at)
    val x = totalPaddingLeft + (layout.getPrimaryHorizontal(at) + layout.getPrimaryHorizontal(at + words.length)) / 2
    val y = (layout.getLineTop(line) + layout.getLineBottom(line)) / 2f
    val down = SystemClock.uptimeMillis()
    for (action in listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) dispatchTouchEvent(MotionEvent.obtain(down, down + 30, action, x, y, 0))
}
