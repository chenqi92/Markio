package com.welape.markio.editor

import android.graphics.Typeface
import android.os.Build
import com.welape.markio.design.Look
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.face
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.min
import kotlin.math.round

/**
 * 版面：字多大、一行多宽、行距多少。主题和这台设备一起决定。长度都是像素。
 *
 * `density` 是一个 dp 几个像素，`scale` 是系统里把字调大了几倍。
 */
class PageStyle(val look: Look, val room: Float, val isCompact: Boolean, val density: Float, val scale: Float = 1f) {
    val skin = look.skin
    val size = round(skin.type.size * scale * density)
    /** 一行有多宽。 */
    val width = floor(max(size * 8, min(room - 2 * dp(if (isCompact) 22f else 32f), round(skin.type.measure * size))))
    /** 两边各留多少。 */
    val margin = max(0f, floor((room - width) / 2))

    fun dp(value: Float) = value * density
    fun color(use: Use): Int = look.argb(use)

    /** 第一行离纸边多远。 */
    val top get() = dp(if (isCompact) 18f else 34f)
    val lineHeight = round(size * skin.type.leading)
    val isRuled = skin.slots.surface == "ruled"

    /** 段和段之间。印着横线的纸上空一整行，字才落得在线上。 */
    val gap = if (isRuled) lineHeight else round(size * 0.95f)

    /** 每进一层列表、引用，往里缩多少。 */
    val step = round(size * 1.55f)
    val quoteStep = round(if (skin.slots.quote == "hang") size * (if (isCompact) 1 else 2) else size * 1.1f)

    /** 表格外边留多少。只有横线的表格贴着正文两边。 */
    val tablePad = if (skin.slots.table == "plain") 0f else round(size * 0.6f)
    val codeSize = round(size * 0.83f)

    fun headingSize(level: Int) = when (level) {
        1 -> if (isCompact) size * 1.72f else skin.type.titleSize * size / skin.type.size
        2 -> size * 1.3f
        3 -> size * 1.13f
        else -> size
    }

    fun text(weight: Int = 400): Typeface = face(Voice.Text, weight)
    fun heading(level: Int): Typeface = face(Voice.Heading, max(skin.type.headingWeight, if (level > 2) 600 else 0))
    fun mono(weight: Int = 400): Typeface = face(Voice.Mono, weight)
    fun ui(weight: Int = 400): Typeface = face(Voice.Ui, weight)

    private fun face(voice: Voice, weight: Int) = skin.face(voice).weight(weight)

    override fun equals(other: Any?) = other is PageStyle && look == other.look && room == other.room && isCompact == other.isCompact &&
        density == other.density && scale == other.scale

    override fun hashCode() = room.hashCode() * 31 + look.hashCode()

    companion object {
        /** 行内代码的底色，两头比字宽出多少。 */
        fun washPad(size: Float) = round(size * 0.26f)

        /** 中文字身的正中在基线上面多少。 */
        fun middle(size: Float) = size * 0.38f
    }
}

/** 老系统只有粗和不粗两种。 */
internal fun Typeface.weight(weight: Int): Typeface = when {
    Build.VERSION.SDK_INT >= Build.VERSION_CODES.P -> Typeface.create(this, weight, false)
    weight >= 600 -> Typeface.create(this, Typeface.BOLD)
    else -> this
}
