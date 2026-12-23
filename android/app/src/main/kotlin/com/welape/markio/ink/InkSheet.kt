package com.welape.markio.ink

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.editor.Editor
import java.time.LocalDate
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/** 一张手写从文件里读出来，再存回去。 */
internal class InkSheet(private val editor: Editor, private var path: String?) {
    val board = InkBoard()

    /** 旧的那张没读出来就不许存，不然一张空白会盖掉它。 */
    var isLoaded by mutableStateOf(path == null); private set
    private var saved = board.strokes
    private val writing = Mutex()

    /** 读不出来返回假。 */
    suspend fun load(): Boolean {
        val path = path ?: return true
        val file = editor.model.attempt { withContext(Dispatchers.Default) { InkFile.parse(editor.model.library.read(path, editor.card.place)) } to Unit } ?: return false
        if (file.first == null) return false.also { editor.model.trouble = "这张图里没有能接着写的笔画" }
        board.load(file.first!!)
        saved = board.strokes
        isLoaded = true
        return true
    }

    /** 存不下来返回假，这时候别关，笔画还都在屏幕上。 */
    suspend fun save(): Boolean = writing.withLock {
        val strokes = board.strokes
        if (!isLoaded || strokes === saved) return@withLock true
        val old = path
        // 新的一张什么都没写，就当没来过。
        if (old == null && strokes.isEmpty()) return@withLock true
        editor.model.attempt {
            val file = board.file()
            val svg = withContext(Dispatchers.Default) { file.svg() }
            if (old != null) {
                editor.model.library.write(svg, old, editor.card.place)
                editor.refreshPictures()
            } else {
                path = editor.attach(svg, "手写 ${LocalDate.now()}.svg", "手写")
            }
            saved = strokes
        } != null
    }
}
