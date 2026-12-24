package com.welape.markio.design

import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import org.json.JSONArray
import org.json.JSONObject

/** 颜色只按用途叫，不按色相叫。名字和 `design/themes` 里的键对应，首字母小写。 */
enum class Use {
    Desk, Bar, BarInk, BarInk2, Side, SideInk, SideInk2, SideLine, SideWash, SideWashInk,
    List, Page, Raised, Sunk, Ink, Ink2, Ink3, Heading, Line, Edge, Rule,
    Accent, OnAccent, Link, Wash, WashInk, Mark, Sel, Syn, Need, OnNeed, NeedWash, Lamp, Ok, Bad,
    CoverPaper, CoverInk, K1, K2, K3, K4, K5;

    val key = name.replaceFirstChar { it.lowercase() }
}

/**
 * 一套主题。数据来自 `design/themes`，各平台读同一份，这里只负责变成系统的颜色和字体。
 *
 * 代码里不许出现某套主题的名字：组件只认位置和取值，加一套主题不用改代码。
 */
@Immutable
class Skin private constructor(data: JSONObject) {
    val id: String = data.getString("id")
    val name: String = data.getString("name")
    val order = data.getInt("order")
    val fonts = Fonts(data.getJSONObject("fonts"))
    val type = Metrics(data.getJSONObject("type"))
    val shape = Shape(data.getJSONObject("shape"))
    val line: Dp = data.getJSONObject("chrome").getDouble("line").dp
    val slots = Slots(data.getJSONObject("slots"))
    private val light = palette(data.getJSONObject("light"))
    private val dark = palette(data.getJSONObject("dark"))
    private val covers = data.getJSONArray("covers").strings().map(::hex)
    private val coversDark = data.getJSONArray("coversDark").strings().map(::hex)

    class Fonts(data: JSONObject) {
        val text = data.getJSONArray("text").strings()
        val heading = data.getJSONArray("heading").strings()
        val ui = data.getJSONArray("ui").strings()
        val mono = data.getJSONArray("mono").strings()
    }

    class Metrics(data: JSONObject) {
        val size = data.getDouble("size").toFloat()
        val leading = data.getDouble("leading").toFloat()
        val measure = data.getDouble("measure").toFloat()
        val headingWeight = data.getInt("headingWeight")
        val titleSize = data.getDouble("titleSize").toFloat()
        val tracking = data.getDouble("tracking").toFloat()
        val rowSize = data.getDouble("rowSize").toFloat()
    }

    class Shape(data: JSONObject) {
        val radius = data.getDouble("radius").dp
        val radiusLarge = data.getDouble("radiusLarge").dp
    }

    /** 每个位置用哪种画法。 */
    class Slots(data: JSONObject) {
        val surface: String = data.getString("surface")
        val title: String = data.getString("title")
        val quote: String = data.getString("quote")
        val need: String = data.getString("need")
        val link: String = data.getString("link")
        val table: String = data.getString("table")
        val cover: String = data.getString("cover")
        val image: String = data.getString("image")
        val list: String = data.getString("list")
        val digits: String = data.getString("digits")
    }

    fun color(use: Use, isDark: Boolean): Color = (if (isDark) dark else light)[use.ordinal]

    /** 第几个文集用哪种封皮颜色。 */
    fun cover(index: Int, isDark: Boolean): Color = (if (isDark) coversDark else covers).let { it[index % it.size] }

    /** 封皮的全部颜色，图表里的几块也照它来。 */
    fun covers(isDark: Boolean): List<Int> = (if (isDark) coversDark else covers).map { it.toArgb() }

    companion object {
        /** 第一次打开用的那一套。 */
        const val FIRST = "native"

        fun parse(text: String) = Skin(JSONObject(text))

        private fun palette(data: JSONObject) = Use.entries.map { hex(data.optString(it.key)) }

        private fun JSONArray.strings() = List(length()) { getString(it) }
    }
}

/** 写坏了的颜色显示成洋红，一眼看得见，不悄悄退回黑色。 */
internal fun hex(text: String): Color {
    val digits = text.removePrefix("#").let { if (it.length == 3) it.map { c -> "$c$c" }.joinToString("") else it }
    return Color(0xFF000000 or (digits.takeIf { it.length == 6 }?.toLongOrNull(16) ?: 0xFF00FF))
}

/** 眼下用的主题和明暗。 */
@Immutable
data class Look(val skin: Skin, val isDark: Boolean) {
    operator fun get(use: Use) = skin.color(use, isDark)

    /** 给系统的画笔用的。 */
    fun argb(use: Use): Int = this[use].toArgb()
    fun cover(index: Int) = skin.cover(index, isDark)
}

val LocalLook = staticCompositionLocalOf<Look> { error("外面没有包主题") }

val look: Look
    @Composable @ReadOnlyComposable get() = LocalLook.current
