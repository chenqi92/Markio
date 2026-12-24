package com.welape.markio.drawing

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.RectF
import android.os.SystemClock
import android.util.LruCache
import com.welape.markio.design.Look
import com.welape.markio.design.Skin
import kotlin.math.min
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.yield

/** 画好的一张图表，白天、夜里各一份。`svg` 导出网页时原样放进去，`png` 是屏幕上、纸上摆的。大小是 dp。 */
class DiagramDrawing(val width: Float, val height: Float, val svg: String, val svgDark: String, private val png: ByteArray, private val pngDark: ByteArray) {
    internal val weight get() = png.size + pngDark.size + (svg.length + svgDark.length) * 2

    /** 解开的像素占地方，记着的有限，挤掉了再解一遍。 */
    fun image(isDark: Boolean): Bitmap? = shown[this to isDark] ?: (if (isDark) pngDark else png).let { BitmapFactory.decodeByteArray(it, 0, it.size) }?.also { shown.put(this to isDark, it) }

    private companion object {
        val shown = object : LruCache<Pair<DiagramDrawing, Boolean>, Bitmap>(min(64L shl 20, Runtime.getRuntime().maxMemory() / 6).toInt()) {
            override fun sizeOf(key: Pair<DiagramDrawing, Boolean>, value: Bitmap) = value.allocationByteCount
        }
    }
}

/** 真正动手画的那一个。 */
interface DiagramArtist {
    /** 画一张。写得不对就是空的；这台机器上没有能画的部件就抛 [Missing]；卡住了、被系统收走了抛别的什么都行。 */
    suspend fun draw(source: String, day: String, night: String): DiagramDrawing?

    /** 画好的 [svg] 只取 [part] 那一块（dp），照一 dp [scale] 个像素再画一遍，是一张 PNG。画不成就是空的。 */
    suspend fun piece(svg: String, part: RectF, scale: Float): ByteArray? = null

    /** 手上那一块不要了，下次用到再开。 */
    fun rest()

    class Missing : Exception("这台设备上没有系统网页组件")
}

/** 没有能画的，照原文放着。 */
object NoArtist : DiagramArtist {
    override suspend fun draw(source: String, day: String, night: String): DiagramDrawing? = throw DiagramArtist.Missing()
    override fun rest() = Unit
}

/** 画好了没有。 */
sealed interface DiagramState {
    data object Loading : DiagramState

    /** 画不出来，照原文放着。 */
    data object Broken : DiagramState
    class Ready(val drawing: DiagramDrawing) : DiagramState
}

/** 把 mermaid 写的图表画出来：一张一张排着画，画过的记着。只在主线程上用。 */
class Diagrams(private val artist: DiagramArtist, private val scope: CoroutineScope, private val now: () -> Long = SystemClock::elapsedRealtime) {
    private data class Key(val source: String, val skin: String, val size: Float)
    private class Task(val key: Key, val skin: Skin, val isSecond: Boolean = false)

    /** 后用到的在后面，占得太多就从前面丢。 */
    private val done = LinkedHashMap<Key, DiagramState>(16, 0.75f, true)
    private var weight = 0L

    /** 卡住了的，过了这个时候再试。 */
    private val again = HashMap<Key, Long>()
    private val waiting = HashMap<Key, LinkedHashSet<(String) -> Unit>>()
    private val queue = ArrayDeque<Task>()
    private var working: Job? = null
    private var resting: Job? = null
    private var isMissing = false

    /** 正在写的那一块，上一回画成的样子。写到一半画不出来时先留着它。 */
    private var last: Pair<String, DiagramDrawing>? = null

    /** `isOpen` 是光标在里面，正在写。还没画好的，画好了、画不成了叫一声 `arrived`。`size` 是 dp。 */
    fun state(source: String, skin: Skin, size: Float, isOpen: Boolean, arrived: (String) -> Unit): DiagramState {
        if (isMissing || source.isBlank() || source.length > MOST_LETTERS) return DiagramState.Broken
        val key = Key(source, skin.id, size)
        if ((again[key] ?: Long.MAX_VALUE) <= now()) { again -= key; done -= key }
        val state = done[key]
        if (state is DiagramState.Ready) {
            if (isOpen) last = source to state.drawing
            return state
        }
        if (state == null) {
            // 接着打字，前一个字的样子就不用画了。还有别人等着的，让它自己再来要一次。
            val stale = if (isOpen && key !in waiting) queue.filter { it.key.skin == key.skin && isNear(it.key.source, source) } else emptyList()
            queue -= stale.toSet()
            val freed = stale.mapNotNull { waiting.remove(it.key)?.to(it.key.source) }
            // 光标来回走，同一个问了好几遍的只记一次。
            waiting.getOrPut(key) { queue += Task(key, skin); LinkedHashSet() } += arrived
            if (working?.isActive != true) working = scope.launch(Dispatchers.Main) { work() }
            for ((calls, own) in freed) calls.forEach { it(own) }
        }
        val old = last
        if (isOpen && old != null && isNear(old.first, source)) return DiagramState.Ready(old.second)
        return state ?: DiagramState.Loading
    }

    /** 等它画好。导出、打印的时候用。画不出来就是空的。 */
    suspend fun drawing(source: String, skin: Skin, size: Float): DiagramDrawing? {
        while (true) {
            val next = CompletableDeferred<Unit>()
            when (val state = state(source, skin, size, isOpen = false) { next.complete(Unit) }) {
                is DiagramState.Ready -> return state.drawing
                DiagramState.Broken -> return null
                DiagramState.Loading -> next.await()
            }
        }
    }

    /** 是不是同一张图改了几个字。 */
    private fun isNear(one: String, other: String) = one.commonPrefixWith(other).length * 2 >= min(one.length, other.length)

    private suspend fun work() {
        resting?.cancel()
        // 正在排版时来要的，等这一遍排完再动手。
        yield()
        while (true) {
            val task = queue.removeFirstOrNull() ?: break
            val state = if (isMissing) DiagramState.Broken else draw(task)
            if (state == null && !task.isSecond) {
                queue += Task(task.key, task.skin, isSecond = true)
                continue
            }
            keep(task.key, state ?: DiagramState.Broken)
            if (state == null) again[task.key] = now() + REST
            waiting.remove(task.key)?.forEach { it(task.key.source) }
        }
        rest()
    }

    private fun rest() {
        resting?.cancel()
        resting = scope.launch(Dispatchers.Main) {
            delay(IDLE)
            artist.rest()
        }
    }

    /** 放大看的时候，露着的 [part] 照一 dp [scale] 个像素重画一份。没画成的是空的，先看着原来那一份。 */
    suspend fun piece(drawing: DiagramDrawing, isDark: Boolean, part: RectF, scale: Float): Bitmap? {
        resting?.cancel()
        return try {
            val made = withTimeout(PATIENCE) { artist.piece(if (isDark) drawing.svgDark else drawing.svg, part, scale) }
            withContext(Dispatchers.Default) { made?.let { BitmapFactory.decodeByteArray(it, 0, it.size) } }
        } catch (_: TimeoutCancellationException) {
            artist.rest()
            null
        } catch (stop: CancellationException) {
            throw stop
        } catch (_: Exception) {
            null
        } finally {
            if (working?.isActive != true) rest()
        }
    }

    private fun keep(key: Key, state: DiagramState) {
        fun weigh(state: DiagramState?) = ((state as? DiagramState.Ready)?.drawing?.weight ?: 0) + 500L
        weight += weigh(state)
        done.put(key, state)?.let { weight -= weigh(it) }
        val old = done.entries.iterator()
        while (weight > MOST_KEPT && done.size > 1 && old.hasNext()) {
            val one = old.next()
            weight -= weigh(one.value)
            again -= one.key
            old.remove()
        }
    }

    /** 空的是卡住了，不是写法的事。 */
    private suspend fun draw(task: Task): DiagramState? = try {
        val made = withTimeout(PATIENCE) { artist.draw(task.key.source, DiagramLook.of(Look(task.skin, false), task.key.size), DiagramLook.of(Look(task.skin, true), task.key.size)) }
        // 头一次解开放在后台，画的时候就不卡。
        if (made != null) withContext(Dispatchers.Default) { made.image(isDark = false) }
        if (made == null || made.width <= 0 || made.height <= 0) DiagramState.Broken else DiagramState.Ready(made)
    } catch (_: DiagramArtist.Missing) {
        isMissing = true
        DiagramState.Broken
    } catch (_: TimeoutCancellationException) {
        artist.rest()
        null
    } catch (stop: CancellationException) {
        throw stop
    } catch (_: Exception) {
        artist.rest()
        null
    }

    companion object {
        /** 有的写法会让它一直算下去。到点就不等了。 */
        const val PATIENCE = 12_000L

        /** 卡住了的，过这么久再试。 */
        const val REST = 60_000L

        /** 这么久没有要画的，就把画图的那一块还给系统，它占几十兆。 */
        const val IDLE = 30_000L
        private const val MOST_LETTERS = 50_000

        /** 画过的最多记这么多字节。 */
        private const val MOST_KEPT = 24L shl 20
    }
}
