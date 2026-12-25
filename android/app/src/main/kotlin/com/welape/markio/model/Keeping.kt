package com.welape.markio.model

import android.os.SystemClock
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.library.DocID
import com.welape.markio.library.Library
import com.welape.markio.library.Trouble
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** 手上可能有没存完的字。切走之前都要等它一下。 */
interface Unfinished {
    /** 是哪一篇的。 */
    val doc: DocID

    /** 收好：自己存的写进文件，等人按的留一份底稿，都不会丢。 */
    suspend fun settle()
}

/** 切走时手上的先存好，没传的马上传；回来了、网通了，马上收别处写的。`finished` 等着刚关掉的那几篇存完。 */
class Keeping(private val library: Library, private val scope: CoroutineScope, private val finished: suspend () -> Unit, private val leaving: suspend () -> Unit) {
    /** 开着的编辑器。 */
    val open: Set<Unfinished> get() = all

    /** 状态栏、标签页要跟着变：正看着的那一篇读到了没有，关掉了没有。 */
    private var all by mutableStateOf(emptySet<Unfinished>())
    private var isAway = false
    private var waiting: Job? = null

    /** 上次叫醒资料库是什么时候。 */
    private var woken = -DOZE

    fun join(one: Unfinished) { all += one }
    fun leave(one: Unfinished) { all -= one }
    fun find(doc: DocID) = all.firstOrNull { it.doc == doc }

    /** 开着的都收好。 */
    suspend fun saveAll() {
        finished()
        all.toList().forEach { it.settle() }
    }

    /** 切走了。系统还给几秒，传不完的下次接着来。 */
    fun goAway() {
        isAway = true
        scope.launch {
            saveAll()
            // 开着什么也记下来，被系统收走了还照原样。
            leaving()
            // 也许已经回来了。
            if (!isAway) return@launch
            library.front(false)
            library.pause()
            library.flush()
        }
    }

    fun comeBack() {
        isAway = false
        library.front(true)
        wake()
        // 单独打开的文件，别的软件可能改过。
        scope.launch { try { library.lookAgain() } catch (_: Trouble) { } }
    }

    /** 网断了又通、换了一个网。刚叫醒过的，资料库一时不理，就等一会儿再叫，别白叫了。 */
    fun online() {
        waiting?.cancel()
        waiting = scope.launch {
            if (!isAway) delay(woken + DOZE - SystemClock.uptimeMillis())
            if (isAway) library.flush() else wake()
        }
    }

    private fun wake() {
        woken = SystemClock.uptimeMillis()
        library.wake()
    }

    private companion object {
        /** 比资料库自己算的十秒多一点。 */
        const val DOZE = 10_200L
    }
}
