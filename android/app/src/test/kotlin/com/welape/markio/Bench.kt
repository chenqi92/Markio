package com.welape.markio

import android.app.Activity
import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Looper
import android.view.KeyEvent
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.widget.FrameLayout
import com.welape.markio.ai.Assistant
import com.welape.markio.aide.spare
import com.welape.markio.design.Look
import com.welape.markio.design.Skin
import com.welape.markio.design.Use
import com.welape.markio.drawing.DiagramArtist
import com.welape.markio.drawing.NoArtist
import com.welape.markio.editor.Editor
import com.welape.markio.editor.PageScroller
import com.welape.markio.editor.PageStyle
import com.welape.markio.model.AppModel
import java.io.File
import java.time.Duration
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.runBlocking
import org.robolectric.Robolectric
import org.robolectric.Shadows.shadowOf

/** 一张开着的纸，放在一个真的窗口里，打字走输入法那条路。 */
class Bench(text: String, skin: String = "native", isDark: Boolean = false, val library: MemoryLibrary = MemoryLibrary(), artist: DiagramArtist = NoArtist, assistant: Assistant = spare()) {
    val file = library.put("运维/数据库备份.md", text)
    private val activity = OnScreen.noted(Robolectric.buildActivity(Activity::class.java)).setup().get()
    private val metrics = activity.resources.displayMetrics
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    val look = Look(skins.first { it.id == skin }, isDark)
    val model = AppModel(library, PlainMemory(), scope, assistant, artist)
    val editor = Editor(model, runBlocking { library.open(file.card.id) }, PageStyle(look, metrics.widthPixels.toFloat(), true, metrics.density))
    val scroller = PageScroller(activity, editor)
    val page get() = scroller.page
    val text get() = page.editableText.toString()
    private val keys: InputConnection by lazy { page.onCreateInputConnection(EditorInfo())!! }

    init {
        scroller.use(look, px(56), 0)
        scroller.setBackgroundColor(look.argb(Use.Page))
        activity.setContentView(scroller, FrameLayout.LayoutParams(-1, -1))
        idle()
    }

    fun px(dp: Int) = (dp * metrics.density).toInt()
    fun idle() = shadowOf(Looper.getMainLooper()).idle()

    /** 过了这么久。存盘、数字数都是等一会儿才做的。 */
    fun pass(millis: Long) = repeat(3) {
        shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(millis / 3))
        Thread.sleep(30)
        idle()
    }

    fun focus(at: Int = page.length()) {
        page.requestFocus()
        page.setSelection(at)
        idle()
    }

    /** 软键盘打出来的字，回车也走这里。 */
    fun type(text: String) = text.forEach { keys.commitText("$it", 1); idle() }

    /** 还没定下来的拼音。 */
    fun compose(text: String) { keys.setComposingText(text, 1); idle() }
    fun commit(text: String) { keys.commitText(text, 1); idle() }
    fun erase() { keys.deleteSurroundingText(1, 0); idle() }
    fun press(code: Int, meta: Int = 0) {
        val event = KeyEvent(0, 0, KeyEvent.ACTION_DOWN, code, 0, meta)
        if (meta and KeyEvent.META_CTRL_ON != 0) page.onKeyShortcut(code, event) else page.onKeyDown(code, event)
        idle()
    }

    fun shoot(name: String) {
        idle()
        val bitmap = Bitmap.createBitmap(scroller.width, scroller.height, Bitmap.Config.ARGB_8888)
        scroller.draw(Canvas(bitmap).apply { translate(0f, -scroller.scrollY.toFloat()) })
        val folder = File(System.getProperty("shots.out") ?: return)
        folder.mkdirs()
        File(folder, "$name.png").outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }

    companion object {
        val skins by lazy { File("../../design/themes").listFiles()!!.filter { it.extension == "json" }.map { Skin.parse(it.readText()) } }
    }
}
