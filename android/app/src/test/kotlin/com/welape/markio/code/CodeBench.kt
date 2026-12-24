package com.welape.markio.code

import android.app.Activity
import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Looper
import android.os.SystemClock
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.widget.FrameLayout
import com.welape.markio.aide.spare
import com.welape.markio.Bench
import com.welape.markio.MemoryLibrary
import com.welape.markio.OnScreen
import com.welape.markio.PlainMemory
import com.welape.markio.design.Look
import com.welape.markio.design.Use
import com.welape.markio.editor.Editor
import com.welape.markio.editor.PageStyle
import com.welape.markio.editor.ViewMode
import com.welape.markio.model.AppModel
import com.welape.markio.text.Span
import java.io.File
import java.time.Duration
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.runBlocking
import org.robolectric.Robolectric
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadows.ShadowChoreographer

/** 源码那一面单独放在一个真的窗口里，打字走输入法那条路。 */
class CodeBench(text: String, path: String = "日志.log", val library: MemoryLibrary = MemoryLibrary(), isDark: Boolean = false, private val isWrapped: Boolean = true, showsBlanks: Boolean = false) {
    val file = library.put(path, text)
    init {
        // 一帧就是一帧的时间。不然遇到一直在动的，就永远停不下来。
        ShadowChoreographer.setPaused(true)
        ShadowChoreographer.setFrameDelay(Duration.ofMillis(16))
    }
    private val activity = OnScreen.noted(Robolectric.buildActivity(Activity::class.java)).setup().get()
    private val metrics = activity.resources.displayMetrics
    val look = Look(Bench.skins.first { it.id == "native" }, isDark)
    val model = AppModel(library, PlainMemory(), CoroutineScope(SupervisorJob() + Dispatchers.Main), spare()).also { it.sight.view = ViewMode.Code }
    val editor = Editor(model, runBlocking { library.open(file.card.id, false) }, PageStyle(look, metrics.widthPixels.toFloat(), true, metrics.density))
    val view = CodeView(activity, editor)
    val text get() = editor.draft.text
    private val keys: InputConnection by lazy { view.onCreateInputConnection(EditorInfo())!! }

    init {
        view.use(CodeStyle(look, metrics.density, 1f, isWrapped, showsBlanks), px(56), 0)
        editor.code = view
        view.setBackgroundColor(look.argb(Use.Page))
        activity.setContentView(view, FrameLayout.LayoutParams(-1, -1))
        pass(60)
    }

    fun px(dp: Int) = (dp * metrics.density).toInt()
    fun idle() = shadowOf(Looper.getMainLooper()).idle()
    fun pass(millis: Long) = repeat(3) {
        shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(millis / 3))
        Thread.sleep(30)
        idle()
    }
    fun wait(what: String, done: () -> Boolean) { repeat(200) { if (done()) return; pass(60) }; error("等不到：$what") }

    fun focus(at: Int = editor.draft.units.count) { view.requestFocus(); view.pick(Span.at(at)); idle() }
    fun type(text: String) = text.forEach { keys.commitText("$it", 1); idle() }
    fun compose(text: String) { keys.setComposingText(text, 1); idle() }
    fun commit(text: String) { keys.commitText(text, 1); idle() }
    fun erase() { keys.deleteSurroundingText(1, 0); idle() }
    val wire get() = keys
    fun press(code: Int, meta: Int = 0) {
        val event = KeyEvent(0, 0, KeyEvent.ACTION_DOWN, code, 0, meta)
        if (meta and KeyEvent.META_CTRL_ON == 0 || !view.onKeyShortcut(code, event)) view.onKeyDown(code, event)
        idle()
    }

    private fun touch(action: Int, x: Float, y: Float, at: Long) { view.dispatchTouchEvent(MotionEvent.obtain(down, at, action, x, y, 0)); idle() }
    private var down = 0L
    fun tap(x: Float, y: Float) {
        down = SystemClock.uptimeMillis()
        touch(MotionEvent.ACTION_DOWN, x, y, down); touch(MotionEvent.ACTION_UP, x, y, down + 40)
        pass(400)
    }
    fun drag(from: Pair<Float, Float>, to: Pair<Float, Float>, hold: Long = 0) {
        down = SystemClock.uptimeMillis()
        touch(MotionEvent.ACTION_DOWN, from.first, from.second, down)
        if (hold > 0) pass(hold)
        for (step in 1..8) touch(MotionEvent.ACTION_MOVE, from.first + (to.first - from.first) * step / 8, from.second + (to.second - from.second) * step / 8, down + hold + step * 30)
        touch(MotionEvent.ACTION_UP, to.first, to.second, down + hold + 400)
        pass(100)
    }
    fun box(at: Int) = view.box(at) ?: error("第 $at 个字不在屏幕上")

    /** 屏幕上从栏底下起，依次是哪几行（从 1 数起），只算每一行的头一截。 */
    val shown get() = view.seen().filter { it.y >= view.floor - it.strip.height + 1 && it.bit.part == 0 }.map { it.bit.line + 1 }

    fun draw(): Bitmap = Bitmap.createBitmap(view.width, view.height, Bitmap.Config.ARGB_8888).also { view.draw(Canvas(it)) }
    fun shoot(name: String) {
        idle()
        val folder = File(System.getProperty("shots.out") ?: return)
        folder.mkdirs()
        File(folder, "$name.png").outputStream().use { draw().compress(Bitmap.CompressFormat.PNG, 100, it) }
    }
}
