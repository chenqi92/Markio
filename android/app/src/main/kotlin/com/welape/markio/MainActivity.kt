package com.welape.markio

import android.graphics.Color
import android.os.Bundle
import android.view.KeyEvent
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import com.welape.markio.design.LocalCovers
import com.welape.markio.design.Look
import com.welape.markio.design.Skin
import com.welape.markio.design.Themed
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.Shade
import com.welape.markio.settings.Wardrobe
import com.welape.markio.shelf.LocalWardrobe
import com.welape.markio.shell.Root

class MainActivity : ComponentActivity() {
    override fun onCreate(saved: Bundle?) {
        super.onCreate(saved)
        val app = application as MarkioApp
        setContent {
            var skin by remember { mutableStateOf(app.skins.firstOrNull { it.id == app.memory.skin } ?: app.skins.first()) }
            var shade by remember { mutableStateOf(app.memory.shade) }
            val isDark = if (shade == Shade.Auto) isSystemInDarkTheme() else shade == Shade.Dark
            LaunchedEffect(isDark) {
                val bars = if (isDark) SystemBarStyle.dark(Color.TRANSPARENT) else SystemBarStyle.light(Color.TRANSPARENT, Color.TRANSPARENT)
                enableEdgeToEdge(bars, bars)
            }
            val model = app.model
            LaunchedEffect(Unit) { if (!model.isLoaded) model.begin() }
            val wardrobe = Wardrobe(app.skins, skin, shade, { new: Skin -> skin = new; app.memory.skin = new.id }) { shade = it; app.memory.shade = it }
            CompositionLocalProvider(LocalCovers provides app.covers, LocalWardrobe provides wardrobe) {
                Themed(Look(skin, isDark)) {
                    Root(model)
                }
            }
        }
    }
    /** 接了键盘的时候。正文里的几个由编辑器先收。 */
    override fun onKeyShortcut(code: Int, event: KeyEvent): Boolean {
        val model = (application as MarkioApp).model
        when {
            code == KeyEvent.KEYCODE_N && !event.isShiftPressed -> model.newDoc()
            code == KeyEvent.KEYCODE_F && event.isShiftPressed -> { model.doc = null; model.section = Section.Search }
            code == KeyEvent.KEYCODE_W -> if (!model.back()) return super.onKeyShortcut(code, event)
            else -> return super.onKeyShortcut(code, event)
        }
        return true
    }
}
