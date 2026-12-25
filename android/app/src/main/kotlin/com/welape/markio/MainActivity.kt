package com.welape.markio

import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.os.Build
import android.os.Bundle
import android.view.KeyEvent
import android.view.KeyboardShortcutGroup
import android.view.Menu
import android.view.View
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import com.welape.markio.design.LocalCovers
import com.welape.markio.design.LocalThemeTransitioner
import com.welape.markio.design.Look
import com.welape.markio.design.Skin
import com.welape.markio.design.ThemeRevealOverlay
import com.welape.markio.design.ThemeTransitioner
import com.welape.markio.design.Themed
import com.welape.markio.editor.EditorScreen
import com.welape.markio.library.DocID
import com.welape.markio.model.Shade
import com.welape.markio.model.newDocFromClipboard
import com.welape.markio.platform.ACTION_OPEN_CLIPBOARD
import com.welape.markio.platform.ACTION_OPEN_DOC
import com.welape.markio.platform.ACTION_OPEN_NEW_DOC
import com.welape.markio.platform.ACTION_OPEN_QUICK_NOTE
import com.welape.markio.platform.ACTION_OPEN_TODAY
import com.welape.markio.platform.EXTRA_SHORTCUT_DOC_ID
import com.welape.markio.platform.MarkioAppWidgetProvider
import com.welape.markio.platform.open
import com.welape.markio.platform.receive
import com.welape.markio.platform.signedIn
import com.welape.markio.platform.toConnectLink
import com.welape.markio.platform.toGift
import com.welape.markio.platform.toOpen
import com.welape.markio.platform.toSignIn
import com.welape.markio.settings.Wardrobe
import com.welape.markio.shelf.LocalWardrobe
import com.welape.markio.shell.Act
import com.welape.markio.shell.Holding
import com.welape.markio.shell.Root

class MainActivity : ComponentActivity() {
    override fun onCreate(saved: Bundle?) {
        super.onCreate(saved)
        // 正文以外的问答、出处、搜索结果里也有笔记的字，一样不给系统的内容捕捉。
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) window.decorView.importantForContentCapture = View.IMPORTANT_FOR_CONTENT_CAPTURE_NO_EXCLUDE_DESCENDANTS
        val app = application as MarkioApp
        if (saved == null) take(intent)
        setContent {
            var skin by remember { mutableStateOf(app.skins.firstOrNull { it.id == app.memory.skin } ?: app.skins.first()) }
            var shade by remember { mutableStateOf(app.memory.shade) }
            val isDark = if (shade == Shade.Auto) isSystemInDarkTheme() else shade == Shade.Dark
            LaunchedEffect(isDark) {
                val bars = if (isDark) SystemBarStyle.dark(Color.TRANSPARENT) else SystemBarStyle.light(Color.TRANSPARENT, Color.TRANSPARENT)
                enableEdgeToEdge(bars, bars)
            }
            val model = app.model
            val transitioner = remember { ThemeTransitioner() }
            LaunchedEffect(Unit) { if (!model.isLoaded) model.begin() }
            LaunchedEffect(model.docs) { if (model.isLoaded) MarkioAppWidgetProvider.refresh(this@MainActivity) }
            val wardrobe = Wardrobe(app.skins, skin, shade, { new: Skin -> skin = new; app.memory.skin = new.id }) { shade = it; app.memory.shade = it }
            CompositionLocalProvider(LocalCovers provides app.covers, LocalWardrobe provides wardrobe, LocalThemeTransitioner provides transitioner) {
                Themed(Look(skin, isDark)) {
                    Box(Modifier.fillMaxSize()) {
                        Root(model)
                        ThemeRevealOverlay(transitioner)
                    }
                }
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        take(intent)
    }

    /** 别的应用让打开一个文件，或者分享来的，或者扫码连接、网页登录回来、桌面快捷入口。 */
    private fun take(intent: Intent) {
        val model = (application as MarkioApp).model
        when (intent.action) {
            ACTION_OPEN_TODAY -> { model.act { kotlinx.coroutines.delay(80); model.today() }; return }
            ACTION_OPEN_QUICK_NOTE -> { model.showQuickNote = true; return }
            ACTION_OPEN_NEW_DOC -> { model.act { kotlinx.coroutines.delay(80); model.newDoc() }; return }
            ACTION_OPEN_CLIPBOARD -> { model.newDocFromClipboard(this); return }
            ACTION_OPEN_DOC -> {
                intent.getStringExtra(EXTRA_SHORTCUT_DOC_ID)?.let { raw ->
                    runCatching { DocID.fromString(raw) }.getOrNull()?.let { id ->
                        model.act { kotlinx.coroutines.delay(80); model.show(id) }
                    }
                }
                return
            }
        }
        intent.data?.let { uri ->
            val scheme = uri.scheme?.lowercase()
            if ((scheme == "markio" || scheme == "com.welape.markio") && uri.host?.lowercase() == "clip") {
                model.webClipInitialUrl = uri.getQueryParameter("url").orEmpty()
                return
            }
        }
        intent.toOpen()?.let { model.open(it, contentResolver, isVisit = true) }
        intent.toGift()?.let(model::receive)
        intent.toConnectLink()?.let(model::connectFromLink)
        intent.toSignIn()?.let(model::signedIn)
    }

    private val holding = Holding()

    /** 接了键盘的时候。先问是不是整个应用的快捷键，别的才交给正文。 */
    override fun dispatchKeyEvent(event: KeyEvent): Boolean {
        val model = (application as MarkioApp).model
        // 松开 Ctrl，挨个换的标签才算定下来。
        if (event.action == KeyEvent.ACTION_UP && (event.keyCode == KeyEvent.KEYCODE_CTRL_LEFT || event.keyCode == KeyEvent.KEYCODE_CTRL_RIGHT)) model.tabs.settle(model.doc)
        return holding.isStray(event, currentFocus) || Act.press(model, this, event) || super.dispatchKeyEvent(event)
    }

    override fun onProvideKeyboardShortcuts(data: MutableList<KeyboardShortcutGroup>, menu: Menu?, device: Int) {
        super.onProvideKeyboardShortcuts(data, menu, device)
        data += Act.shortcuts((application as MarkioApp).model)
    }
}

private const val EXTRA_DOC_ID = "com.welape.markio.DOC_ID"

fun Context.openDocWindow(id: DocID) {
    val intent = Intent(this, DocActivity::class.java)
        .putExtra(EXTRA_DOC_ID, id.toString())
        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_MULTIPLE_TASK or Intent.FLAG_ACTIVITY_LAUNCH_ADJACENT)
    startActivity(intent)
}

/** 另开一窗单独看与写一篇文档（平板分屏 / 桌面模式按住 Alt 双击）。 */
class DocActivity : ComponentActivity() {
    override fun onCreate(saved: Bundle?) {
        super.onCreate(saved)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) window.decorView.importantForContentCapture = View.IMPORTANT_FOR_CONTENT_CAPTURE_NO_EXCLUDE_DESCENDANTS
        val docId = intent.getStringExtra(EXTRA_DOC_ID)?.let { runCatching { DocID.fromString(it) }.getOrNull() }
        if (docId == null) {
            finish()
            return
        }
        val app = application as MarkioApp
        setContent {
            val skin = app.skins.firstOrNull { it.id == app.memory.skin } ?: app.skins.first()
            val shade = app.memory.shade
            val isDark = if (shade == Shade.Auto) isSystemInDarkTheme() else shade == Shade.Dark
            LaunchedEffect(isDark) {
                val bars = if (isDark) SystemBarStyle.dark(Color.TRANSPARENT) else SystemBarStyle.light(Color.TRANSPARENT, Color.TRANSPARENT)
                enableEdgeToEdge(bars, bars)
            }
            val model = remember { app.makeWindowModel().also { it.doc = docId } }
            LaunchedEffect(Unit) { if (!model.isLoaded) model.begin() }
            CompositionLocalProvider(LocalCovers provides app.covers) {
                Themed(Look(skin, isDark)) {
                    EditorScreen(model, docId, back = ::finish)
                }
            }
        }
    }
}
