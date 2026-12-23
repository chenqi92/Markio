package com.welape.markio

import android.content.pm.ActivityInfo
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.os.Handler
import android.os.Looper
import android.view.PixelCopy
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.node.RootForTest
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsNode
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.getAllSemanticsNodes
import androidx.compose.ui.semantics.getOrNull
import androidx.core.view.children
import com.welape.markio.design.CoverArt
import com.welape.markio.design.LocalCovers
import com.welape.markio.design.Look
import com.welape.markio.design.Themed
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

/** 整个应用开在一个真的窗口里。平常用内存里的资料库，也能换成真的。 */
class Stagehand(skin: String = "native", isDark: Boolean = false, val shelf: Library = MemoryLibrary()) {
    val library get() = shelf as MemoryLibrary
    val model = AppModel(shelf, PlainMemory(), CoroutineScope(SupervisorJob() + Dispatchers.Main))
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
        stage.setup()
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

    /** 正写着的那张手写。 */
    val paper: InkCanvas get() = checkNotNull(find(activity.window.decorView)) { "没有打开的手写" }

    private inline fun <reified T : View> find(view: View): T? = generateSequence(listOf(view)) { row ->
        row.flatMap { (it as? ViewGroup)?.children?.toList().orEmpty() }.ifEmpty { null }
    }.flatten().filterIsInstance<T>().firstOrNull()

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

    /** 点一下写着 `words` 的那个，或者念出来是 `words` 的。弹出来的菜单、抽屉里也找。 */
    fun tap(words: String) {
        val nodes = nodes()
        val node = nodes.lastOrNull { it.says(words) && SemanticsActions.OnClick in it.config }
            ?: error("没有“$words”。有的是：${nodes.flatMap { it.words() }.distinct()}")
        node.config[SemanticsActions.OnClick].action!!.invoke()
        pass(600)
    }

    fun isShowing(words: String) = nodes().any { it.says(words) }

    private fun nodes() = windows().flatMap(::roots).flatMap { it.semanticsOwner.getAllSemanticsNodes(mergingEnabled = true) }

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
        folder.mkdirs()
        File(folder, "$name.png").outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }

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
