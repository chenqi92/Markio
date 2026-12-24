package com.welape.markio.drawing

import com.welape.markio.design.Look
import com.welape.markio.design.Use
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToInt

/** 一个颜色，差多少倍照 WCAG 算。 */
@JvmInline
value class Tone(val argb: Int) {
    private fun part(shift: Int) = argb shr shift and 255
    val hex get() = "#%06x".format(argb and 0xFFFFFF)

    private val light: Double get() {
        fun even(part: Int) = (part / 255.0).let { if (it <= 0.04045) it / 12.92 else ((it + 0.055) / 1.055).pow(2.4) }
        return 0.2126 * even(part(16)) + 0.7152 * even(part(8)) + 0.0722 * even(part(0))
    }

    fun contrast(other: Tone) = (max(light, other.light) + 0.05) / (min(light, other.light) + 0.05)

    /** 掺进去一些别的颜色。 */
    fun mixed(other: Tone, share: Double): Tone {
        fun own(shift: Int) = (part(shift) + (other.part(shift) - part(shift)) * share).roundToInt() shl shift
        return Tone(0xFF shl 24 or own(16) or own(8) or own(0))
    }
}

/**
 * 图表里写在颜色块上的字，和块的颜色。
 *
 * 块照主题的封面颜色来，字在纸和墨里挑看得清的那一个；怎么都不够清楚的，块自己深一点或者浅一点。
 */
class DiagramTones(look: Look) {
    private val page = Tone(look.argb(Use.Page))
    private val ink = Tone(look.argb(Use.Ink))
    val covers = look.skin.covers(look.isDark).map(::Tone)

    /** 饼图、甘特图里几块共用一种字。挑合得来的颜色多的那一种，合不来的颜色不用。 */
    val common = if (covers.count { page.contrast(it) >= CLEAR } >= covers.count { ink.contrast(it) >= CLEAR }) page else ink

    /** 上面写 `common` 看得清的几块，至少有一块。 */
    val blocks: List<Tone>

    init {
        val other = if (common == page) ink else page
        val own = covers.filter { common.contrast(it) >= CLEAR }.distinct()
        // 颜色少的主题，几块要分得开，再添几种深浅不同的。
        val more = if (own.size >= 4) emptyList() else own.flatMap { listOf(it.mixed(common, 0.2), it.mixed(common, 0.35), it.mixed(other, 0.3)) }.filter { common.contrast(it) >= CLEAR }
        blocks = (own + more).distinct().ifEmpty { listOf(other) }
    }

    /** 自己一种字的一块：一个分支、时间线上的一段。 */
    fun pair(index: Int): Pair<Tone, Tone> {
        val cover = covers[index % covers.size]
        val text = if (page.contrast(cover) >= ink.contrast(cover)) page else ink
        return block(cover, text) to text
    }

    /** 做着的、做完的两种，写的都是正文的颜色，也要分得开。`line` 是主题里线的颜色。 */
    fun stages(line: Tone): Pair<Tone, Tone> {
        val (active, done) = inked(covers[1 % covers.size]) to inked(line)
        return active to if (done == active) done.mixed(page, 0.5) else done
    }

    /** 上面写正文颜色的一块。 */
    fun inked(color: Tone) = block(color, ink)

    /** 上面写的是 `text`，尽量还是原来的颜色，看不清就一点点往另一头挪。 */
    fun block(color: Tone, text: Tone): Tone {
        val away = if (text == page) ink else page
        return (0..20).firstNotNullOfOrNull { step -> color.mixed(away, step / 20.0).takeIf { text.contrast(it) >= CLEAR } } ?: away
    }

    private companion object {
        /** 正文那么大的字要差到这么多倍才看得清。 */
        const val CLEAR = 4.5
    }
}
