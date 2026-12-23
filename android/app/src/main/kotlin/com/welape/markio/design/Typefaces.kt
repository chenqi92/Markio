package com.welape.markio.design

import android.graphics.Typeface
import android.os.Build
import androidx.compose.ui.text.PlatformTextStyle
import androidx.compose.ui.text.font.DeviceFontFamilyName
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import java.util.concurrent.ConcurrentHashMap

/** 主题写的字体名换成这台机器上有的。中文一律由系统接着往下找，不用自己配。 */
internal object Typefaces {
    private val faces = ConcurrentHashMap<List<String>, Typeface>()
    private val families = ConcurrentHashMap<List<String>, FontFamily>()

    /** 安卓默认在字的上下多留一圈，中文会偏下。 */
    val style = PlatformTextStyle(includeFontPadding = false)

    fun find(names: List<String>): FontFamily = families.getOrPut(names) {
        val own = names.dropLast(1).firstOrNull { installed(it) != null }
        when {
            own != null -> FontFamily(WEIGHTS.map { Font(DeviceFontFamilyName(own), FontWeight(it)) })
            names.last() == "serif" -> FontFamily.Serif
            names.last() == "monospace" -> FontFamily.Monospace
            else -> FontFamily.SansSerif
        }
    }

    fun face(names: List<String>): Typeface = faces.getOrPut(names) {
        names.dropLast(1).firstNotNullOfOrNull(::installed) ?: when (names.last()) {
            "serif" -> Typeface.SERIF
            "monospace" -> Typeface.MONOSPACE
            else -> Typeface.SANS_SERIF
        }
    }

    private val WEIGHTS = listOf(400, 500, 600, 700, 800)

    /** 没有的字体，系统会悄悄给默认的那个，所以要看给回来的叫什么。 */
    private fun installed(name: String): Typeface? {
        val face = Typeface.create(name, Typeface.NORMAL)
        val isReal = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) face.systemFontFamilyName == name else face != Typeface.DEFAULT
        return face.takeIf { isReal }
    }
}

/** 编辑器用系统的文本视图，要的是系统的字体。 */
fun Skin.face(voice: Voice): Typeface = Typefaces.face(names(voice))
