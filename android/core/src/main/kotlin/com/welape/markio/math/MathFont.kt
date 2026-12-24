package com.welape.markio.math

/**
 * 数学字体，和字体里那张专门的表：上下标抬多高、分数线多粗、括号怎么一段段拼长。
 *
 * 用的是 `design/fonts` 里排公式的那一份，装在程序里自己解开：系统不给看那张表，老的安卓连 WOFF2 都读不了。
 */
internal class MathFont(file: ByteArray) {
    /** 按字体单位存着，用的时候乘上字号。`at` 是表里第几个。 */
    enum class Constant(val at: Int) {
        AXIS(1), ACCENT_BASE(2), SUB_DOWN(4), SUB_TOP(5), SUB_DROP(6), SUPER_UP(7), SUPER_UP_CRAMPED(8), SUPER_BOTTOM(9), SUPER_DROP(10), SCRIPT_GAP(11), SUPER_BOTTOM_WITH_SUB(12), AFTER_SCRIPT(13),
        UPPER_GAP(14), UPPER_RISE(15), LOWER_GAP(16), LOWER_DROP(17), STACK_UP(18), STACK_UP_DISPLAY(19), STACK_DOWN(20), STACK_DOWN_DISPLAY(21), STACK_GAP(22), STACK_GAP_DISPLAY(23),
        TOP_UP(28), TOP_UP_DISPLAY(29), BOTTOM_DOWN(30), BOTTOM_DOWN_DISPLAY(31), TOP_GAP(32), TOP_GAP_DISPLAY(33), RULE(34), BOTTOM_GAP(35), BOTTOM_GAP_DISPLAY(36),
        OVER_GAP(39), OVER_RULE(40), OVER_EXTRA(41), UNDER_GAP(42), UNDER_RULE(43), UNDER_EXTRA(44),
        ROOT_GAP(45), ROOT_GAP_DISPLAY(46), ROOT_RULE(47), ROOT_EXTRA(48), BEFORE_DEGREE(49), AFTER_DEGREE(50),
    }

    /** 拼长括号用的一段。 */
    class Part(val glyph: Int, val start: Int, val end: Int, val full: Int, val isExtender: Boolean)
    class Variant(val glyph: Int, val size: Int)
    private class Making(val variants: List<Variant>, val parts: List<Part>)

    private val font = Woff(file)
    private val math = font.tables.getValue("MATH")
    private val constants = u16(math, 4)
    private val letters = HashMap<Int, Int>()
    private val italics: Map<Int, Int>
    private val peaks: Map<Int, Int>
    private val tall: Map<Int, Making>
    private val wide: Map<Int, Making>
    private val advances: IntArray

    /** 一个字身有多少单位。 */
    val em = u16(font.tables.getValue("head"), 18).toDouble()
    val overlap: Double

    init {
        val count = u16(font.tables.getValue("hhea"), 34)
        val widths = font.tables.getValue("hmtx")
        advances = IntArray(font.shapes.size) { u16(widths, minOf(it, count - 1) * 4) }
        readLetters(font.tables.getValue("cmap"))
        val (info, variants) = u16(math, 6) to u16(math, 8)
        italics = marked(info + u16(math, info))
        peaks = marked(info + u16(math, info + 2))
        overlap = u16(math, variants).toDouble()
        val up = covered(variants + u16(math, variants + 2))
        val across = covered(variants + u16(math, variants + 4))
        val most = u16(math, variants + 6)
        tall = up.withIndex().associate { (at, glyph) -> glyph to made(variants + u16(math, variants + 10 + at * 2)) }
        wide = across.withIndex().associate { (at, glyph) -> glyph to made(variants + u16(math, variants + 10 + (most + at) * 2)) }
    }

    // region 问

    operator fun get(which: Constant) = value(which.at)
    val scriptScale = s16(math, constants) / 100.0
    val tinyScale = s16(math, constants + 2) / 100.0
    val displayHeight = u16(math, constants + 6)
    val degreeRaise = value(51) / 100.0

    fun italic(glyph: Int) = (italics[glyph] ?: 0).toDouble()

    /** 字母上面的帽子对着哪里。 */
    fun peak(glyph: Int) = peaks[glyph]
    fun variants(glyph: Int, isTall: Boolean) = (if (isTall) tall else wide)[glyph]?.variants.orEmpty()
    fun parts(glyph: Int, isTall: Boolean) = (if (isTall) tall else wide)[glyph]?.parts.orEmpty()

    /** 没有这个字就是空的。 */
    fun glyph(code: Int) = letters[code]
    fun advance(glyph: Int) = advances[glyph].toDouble()
    fun box(glyph: Int) = font.boxes[glyph]
    fun shape(glyph: Int) = font.shapes[glyph]

    // endregion

    // region 读表

    private fun u16(data: ByteArray, at: Int) = (data[at].toInt() and 0xFF shl 8) or (data[at + 1].toInt() and 0xFF)
    private fun s16(data: ByteArray, at: Int) = u16(data, at).toShort().toInt()
    private fun u32(data: ByteArray, at: Int) = (u16(data, at) shl 16) or u16(data, at + 2)
    private fun value(index: Int) = s16(math, constants + 8 + index * 4).toDouble()

    private fun readLetters(map: ByteArray) {
        // 十二号表里连着编号的一段一段记，全部的字都在。
        val table = (0 until u16(map, 2)).map { u32(map, 4 + it * 8 + 4) }.first { u16(map, it) == 12 }
        repeat(u32(map, table + 12)) { group ->
            val own = table + 16 + group * 12
            val (from, glyph) = u32(map, own) to u32(map, own + 8)
            for (code in from..u32(map, own + 4)) letters[code] = glyph + code - from
        }
    }

    private fun covered(at: Int): List<Int> = (0 until u16(math, at + 2)).flatMap {
        if (u16(math, at) == 1) listOf(u16(math, at + 4 + it * 2)) else (u16(math, at + 4 + it * 6)..u16(math, at + 6 + it * 6)).toList()
    }

    private fun marked(at: Int) = covered(at + u16(math, at)).withIndex().associate { (index, glyph) -> glyph to s16(math, at + 4 + index * 4) }

    private fun made(at: Int): Making {
        val variants = List(u16(math, at + 2)) { Variant(u16(math, at + 4 + it * 4), u16(math, at + 6 + it * 4)) }
        if (u16(math, at) == 0) return Making(variants, emptyList())
        val own = at + u16(math, at)
        return Making(variants, List(u16(math, own + 4)) {
            val place = own + 6 + it * 10
            Part(u16(math, place), u16(math, place + 2), u16(math, place + 4), u16(math, place + 6), u16(math, place + 8) and 1 == 1)
        })
    }

    // endregion

    companion object {
        /** 原来的字体文件，装进导出的网页里，别的机器上看也一样。 */
        fun web() = read("markio-math.woff2")
        private fun read(name: String): ByteArray = MathFont::class.java.getResourceAsStream("/markio/$name")!!.use { it.readBytes() }

        /** 头一次用到才解开。哪个线程都能要。 */
        val own by lazy { MathFont(read("markio-math.font")) }
    }
}
