package com.welape.markio

import android.content.pm.ActivityInfo
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.PixelCopy
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.node.RootForTest
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsNode
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.getAllSemanticsNodes
import androidx.compose.ui.semantics.getOrNull
import androidx.compose.ui.state.ToggleableState
import androidx.compose.ui.text.AnnotatedString
import androidx.core.graphics.Insets
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.children
import com.welape.markio.ai.Assistant
import com.welape.markio.aide.spare
import com.welape.markio.design.CoverArt
import com.welape.markio.design.LocalCovers
import com.welape.markio.design.Look
import com.welape.markio.design.Themed
import com.welape.markio.drawing.DiagramArtist
import com.welape.markio.drawing.NoArtist
import com.welape.markio.editor.PageView
import com.welape.markio.ink.InkCanvas
import com.welape.markio.library.Library
import com.welape.markio.model.AppModel
import com.welape.markio.model.Shade
import com.welape.markio.settings.Wardrobe
import com.welape.markio.shelf.LocalWardrobe
import com.welape.markio.shell.Root
import java.io.File
import java.time.Duration
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import org.robolectric.Robolectric
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.shadows.ShadowChoreographer

/** 整个应用开在一个真的窗口里。平常用内存里的资料库，也能换成真的。`saved` 是上次被系统收走时记下的。 */
class Stagehand(skin: String = "native", isDark: Boolean = false, val shelf: Library = MemoryLibrary(), saved: Bundle? = null, artist: DiagramArtist = NoArtist, assistant: Assistant = spare()) {
    val library get() = shelf as MemoryLibrary
    val model = AppModel(shelf, PlainMemory(), CoroutineScope(SupervisorJob() + Dispatchers.Main), assistant, artist)
    init {
        // 一帧就是一帧的时间。不然遇到一直在动的，就永远停不下来。
        ShadowChoreographer.setPaused(true)
        ShadowChoreographer.setFrameDelay(Duration.ofMillis(16))
        // 和清单里写的一样：开合、转屏都不重开。
        val app = RuntimeEnvironment.getApplication()
        val info = ActivityInfo().apply { name = ComponentActivity::class.java.name; packageName = app.packageName; configChanges = -1; flags = ActivityInfo.FLAG_HARDWARE_ACCELERATED }
        shadowOf(app.packageManager).addOrUpdateActivity(info)
    }

    private val stage = OnScreen.noted(Robolectric.buildActivity(ComponentActivity::class.java))
    val activity: ComponentActivity = stage.get().apply { setTheme(android.R.style.Theme_Material_Light_NoActionBar) }

    /** 正开着的那张纸。 */
    val page: PageView get() {
        repeat(30) { find<PageView>(activity.window.decorView)?.let { return it }; pass(100) }
        error("没有打开的文档")
    }

    init {
        if (saved == null) stage.setup() else stage.setup(saved)
        val chosen = Bench.skins.first { it.id == skin }
        activity.enableEdgeToEdge()
        val covers = CoverArt(File("../../design/covers.json").readText())
        activity.setContent {
            CompositionLocalProvider(LocalCovers provides covers, LocalWardrobe provides Wardrobe(Bench.skins, chosen, if (isDark) Shade.Dark else Shade.Light, {}, {})) {
                Themed(Look(chosen, isDark)) { Root(model) }
            }
        }
        CoroutineScope(Dispatchers.Main).launch { model.begin() }
        pass(600)
    }

    fun put(path: String, text: String) = library.put(path, text).card.also {
        CoroutineScope(Dispatchers.Main).launch { model.refresh() }
        pass(100)
    }

    /** 和点了文里那张手写一样。 */
    fun ink(path: String) = page.editor.write(path)

    /** 装着整个界面的那一块，拖放从它进来。 */
    val composer: View get() = checkNotNull(find<androidx.compose.ui.platform.AbstractComposeView>(activity.window.decorView)).let { (it as ViewGroup).getChildAt(0) }

    /** 正写着的那张手写。 */
    val paper: InkCanvas get() = checkNotNull(find(activity.window.decorView)) { "没有打开的手写" }

    private inline fun <reified T : View> find(view: View): T? = generateSequence(listOf(view)) { row ->
        row.flatMap { (it as? ViewGroup)?.children?.toList().orEmpty() }.ifEmpty { null }
    }.flatten().filterIsInstance<T>().firstOrNull()

    /** 切到别的应用，再切回来。 */
    fun leave() { stage.pause().stop(); pass(100) }
    fun comeBack() { stage.restart().resume(); pass(100) }

    /** 切走以后被系统收走了，只剩这个包里记下的。 */
    fun freeze(): Bundle {
        leave()
        return Bundle().also(stage::saveInstanceState)
    }

    /** 折叠屏开合、窗口拖大。 */
    fun resize(qualifiers: String) {
        RuntimeEnvironment.setQualifiers(qualifiers)
        stage.configurationChange()
        pass(600)
    }

    fun pass(millis: Long) = repeat(4) {
        shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(millis / 4))
        Thread.sleep(20)
        shadowOf(Looper.getMainLooper()).idle()
    }

    /** 后台线程做完才算，界面的钟要跟着走。 */
    fun wait(what: String, done: () -> Boolean) {
        repeat(100) { if (done()) return; pass(80) }
        error("等不到：$what")
    }

    /** 点一下写着 `words` 的那个，或者念出来是 `words` 的。弹出来的菜单、抽屉里也找。灰着的点了不算，等它能点。 */
    fun tap(words: String, wait: Long = 600) {
        fun find() = nodes().lastOrNull { it.says(words) && SemanticsActions.OnClick in it.config }
        if (find()?.config?.contains(SemanticsProperties.Disabled) == true) wait("“$words”能点") { find()?.config?.contains(SemanticsProperties.Disabled) != true }
        val node = find() ?: error("没有“$words”。有的是：${said()}")
        node.config[SemanticsActions.OnClick].action!!.invoke()
        pass(wait)
    }

    /** 只在左边的侧栏里找。书架上常常也有一样的名字。 */
    fun tapSide(words: String, wait: Long = 600) {
        val edge = activity.resources.displayMetrics.density * 210
        nodes(activity.window.decorView).last { it.says(words) && SemanticsActions.OnClick in it.config && it.positionInRoot.x < edge }.config[SemanticsActions.OnClick].action!!.invoke()
        pass(wait)
    }

    /** 按住写着 `words` 的那个。 */
    fun hold(words: String) {
        nodes().last { it.says(words) && SemanticsActions.OnLongClick in it.config }.config[SemanticsActions.OnLongClick].action!!.invoke()
        pass(600)
    }
    /** 写着 `words` 的那个在屏幕的哪里，像素。`isLeft` 是只在左边的侧栏里找。 */
    fun spot(words: String, isLeft: Boolean = false): Rect =
        nodes(activity.window.decorView).last { it.says(words) && (!isLeft || it.positionInRoot.x < activity.resources.displayMetrics.density * 210) }.boundsInRoot

    /** 手指从一处拖到另一处，`hold` 是先按住多久。 */
    fun drag(from: Pair<Float, Float>, to: Pair<Float, Float>, hold: Long = 0) {
        val down = SystemClock.uptimeMillis()
        fun touch(action: Int, x: Float, y: Float) { activity.window.decorView.dispatchTouchEvent(MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, x, y, 0)); shadowOf(Looper.getMainLooper()).idle() }
        touch(MotionEvent.ACTION_DOWN, from.first, from.second)
        // 界面里等长按的那一下，照的是墙上的钟。
        if (hold > 0) { Thread.sleep(hold); pass(hold) }
        for (step in 1..12) { touch(MotionEvent.ACTION_MOVE, from.first + (to.first - from.first) * step / 12, from.second + (to.second - from.second) * step / 12); pass(32) }
        touch(MotionEvent.ACTION_UP, to.first, to.second)
        pass(600)
    }

    /** 正填着的那一格按回车。 */
    fun enter() {
        nodes().last { SemanticsActions.OnImeAction in it.config && it.config.getOrNull(SemanticsProperties.Focused) == true }.config[SemanticsActions.OnImeAction].action!!.invoke()
        pass(600)
    }

    /** 读屏的人在这一行上找得到的操作。 */
    fun actions(words: String) = roots(activity.window.decorView).flatMap { it.semanticsOwner.getAllSemanticsNodes(mergingEnabled = false) }.filter { node ->
        SemanticsActions.CustomActions in node.config && node.within().any { it.says(words) }
    }.flatMap { it.config[SemanticsActions.CustomActions].map { one -> one.label } }
    private fun SemanticsNode.within(): List<SemanticsNode> = listOf(this) + children.flatMap { it.within() }
    fun canHold(words: String) = nodes().any { it.says(words) && SemanticsActions.OnLongClick in it.config }

    /** 在标着 `label` 的、或者里面已经写着它的那一格里填字。 */
    fun fill(label: String, text: String) {
        val node = nodes().lastOrNull { SemanticsActions.SetText in it.config && (it.says(label) || it.config[SemanticsProperties.EditableText].text == label) } ?: error("没有“$label”这一格。有的是：${said()}")
        node.config[SemanticsActions.SetText].action!!.invoke(AnnotatedString(text))
        pass(300)
    }
    /** 写完按了键盘上的回车。 */
    fun enter(label: String) {
        nodes().last { it.says(label) && SemanticsActions.OnImeAction in it.config }.config[SemanticsActions.OnImeAction].action!!.invoke()
        pass(300)
    }
    fun filled(label: String) = nodes().last { it.says(label) && SemanticsActions.SetText in it.config }.config[SemanticsProperties.EditableText].text
    fun canTap(words: String) = nodes().any { it.says(words) && SemanticsActions.OnClick in it.config && SemanticsProperties.Disabled !in it.config }
    fun isTicked(words: String) = nodes().last { it.says(words) }.config.getOrNull(SemanticsProperties.ToggleableState) == ToggleableState.On

    /** 最上面那一层里最长的列表往下滚这么多，和它现在滚到了哪里。 */
    fun scroll(by: Float) {
        list().config[SemanticsActions.ScrollBy].action!!.invoke(0f, by)
        pass(600)
    }
    val scrolled get() = list().config[SemanticsProperties.VerticalScrollAxisRange].value()
    private fun list() = windows().reversed().firstNotNullOf { lists(it).maxByOrNull { list -> list.size.height } }
    private fun lists(window: View) = nodes(window).filter { SemanticsActions.ScrollBy in it.config && SemanticsProperties.VerticalScrollAxisRange in it.config }

    /** 键盘上来了，占多高（dp）。零是收回去。 */
    fun keyboard(height: Int) {
        keys = (height * activity.resources.displayMetrics.density).toInt()
        val insets = WindowInsetsCompat.Builder().setInsets(WindowInsetsCompat.Type.ime(), Insets.of(0, 0, 0, keys)).setVisible(WindowInsetsCompat.Type.ime(), keys > 0)
            .setInsets(WindowInsetsCompat.Type.statusBars(), Insets.of(0, (28 * activity.resources.displayMetrics.density).toInt(), 0, 0)).build()
        ViewCompat.dispatchApplyWindowInsets(activity.window.decorView, insets)
        pass(800)
    }
    private var keys = 0

    /** 按返回，收掉最上面的菜单、抽屉。 */
    fun back() {
        val top = windows().last()
        for (action in listOf(KeyEvent.ACTION_DOWN, KeyEvent.ACTION_UP)) top.dispatchKeyEvent(KeyEvent(action, KeyEvent.KEYCODE_BACK))
        pass(600)
    }

    fun isShowing(words: String) = nodes().any { it.says(words) }
    fun said() = nodes().flatMap { it.words() }.distinct()

    private fun nodes() = windows().flatMap(::nodes)
    private fun nodes(window: View) = roots(window).flatMap { it.semanticsOwner.getAllSemanticsNodes(mergingEnabled = true) }

    private fun SemanticsNode.words() = config.getOrNull(SemanticsProperties.ContentDescription).orEmpty() +
        config.getOrNull(SemanticsProperties.Text).orEmpty().map { it.text }
    private fun SemanticsNode.says(what: String) = words().any { it == what }

    private fun roots(view: View): List<RootForTest> =
        listOfNotNull(view as? RootForTest) + ((view as? ViewGroup)?.children?.flatMap(::roots)?.toList().orEmpty())

    /** 开着的窗口，从下到上：应用自己的，然后是菜单、抽屉。 */
    private fun windows(): List<View> {
        val global = Class.forName("android.view.WindowManagerGlobal")
        val views = global.getDeclaredField("mViews").apply { isAccessible = true }.get(global.getMethod("getInstance").invoke(null))
        return (views as List<*>).filterIsInstance<View>().filter { it.isAttachedToWindow && it.width > 0 }
    }

    fun shoot(name: String) {
        val folder = File(System.getProperty("shots.out") ?: return)
        val whole = activity.window.decorView
        val bitmap = Bitmap.createBitmap(whole.width, whole.height, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        for (view in windows()) {
            val how = view.layoutParams as? WindowManager.LayoutParams
            if (how != null && how.flags and WindowManager.LayoutParams.FLAG_DIM_BEHIND != 0) canvas.drawColor(Color.argb((how.dimAmount * 255).toInt(), 0, 0, 0))
            val at = IntArray(2).also(view::getLocationOnScreen)
            canvas.drawBitmap(if (view === whole) copy() else plain(view), at[0].toFloat(), at[1].toFloat(), null)
        }
        // 键盘自己画不出来，用一块灰的占着地方。
        if (keys > 0) canvas.drawRect(0f, (whole.height - keys).toFloat(), whole.width.toFloat(), whole.height.toFloat(), Paint().apply { color = Color.GRAY })
        folder.mkdirs()
        File(folder, "$name.png").outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }

    /** 窗口里现在是什么样子。 */
    fun look() = copy()

    private fun copy(): Bitmap {
        val bitmap = Bitmap.createBitmap(activity.window.decorView.width, activity.window.decorView.height, Bitmap.Config.ARGB_8888)
        var result = -1
        PixelCopy.request(activity.window, bitmap, { result = it }, Handler(Looper.getMainLooper()))
        pass(100)
        check(result == PixelCopy.SUCCESS) { "没截到：$result" }
        return bitmap
    }

    /** 菜单和抽屉没有自己的 Window，只能不带阴影地画一遍。 */
    private fun plain(view: View) = Bitmap.createBitmap(view.width, view.height, Bitmap.Config.ARGB_8888).also { view.draw(Canvas(it)) }
}
