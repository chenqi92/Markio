package com.welape.markio.math

import com.welape.markio.math.MathFont.Constant
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/** 把公式的语法树排成一块，规则是 TeX 的那一套，尺寸照数学字体里的表。`measure` 量夹在公式里的几个字：它们用正文的字体，由界面来量。 */
class MathLayout(private val size: Double, private val measure: (text: String, voice: MathVoice, size: Float) -> Float) {
    private val font = MathFont.own

    /** `isCramped` 是分母、根号里面的，上标抬得低一点。 */
    private data class Way(val style: MathStyle, val isCramped: Boolean = false) {
        val script get() = copy(style = if (style < MathStyle.SCRIPT) MathStyle.SCRIPT else MathStyle.TINY)
        val lower get() = script.copy(isCramped = true)
        val cramped get() = copy(isCramped = true)
        val inside get() = copy(style = if (style == MathStyle.TINY) MathStyle.TINY else MathStyle.entries[style.ordinal + 1])
        val isDisplay get() = style == MathStyle.DISPLAY
    }

    fun picture(formula: Formula, isDisplay: Boolean) = box(formula.root, Way(if (isDisplay) MathStyle.DISPLAY else MathStyle.TEXT)).picture()

    private fun size(way: Way) = when (way.style) { MathStyle.SCRIPT -> size * font.scriptScale; MathStyle.TINY -> size * font.tinyScale; else -> size }

    /** 字体单位换成这一层的大小。 */
    private fun unit(way: Way) = size(way) / font.em
    private fun of(which: Constant, way: Way) = font[which] * unit(way)

    // region 一样东西

    private fun box(node: MathNode, way: Way): MathBox = when (node) {
        is MathNode.Row -> row(node.nodes, way)
        is MathNode.Sign -> sign(node, way)
        is MathNode.Name -> letters(node.text, way) ?: words(node.text, MathVoice.PLAIN, way)
        is MathNode.Words -> words(node.text, node.voice, way)
        is MathNode.Space -> MathBox(node.width * size(way))
        is MathNode.Fraction -> fraction(node, if (node.style != null && way.style < MathStyle.SCRIPT) way.copy(style = node.style) else way)
        is MathNode.Root -> root(node, way)
        is MathNode.Scripts -> scripts(node, way)
        is MathNode.Fenced -> fenced(node, way)
        is MathNode.Sized -> delimiter(node.text, node.height * size(way), way)
        is MathNode.Accent -> accent(node, way)
        is MathNode.Arrow -> arrow(node, way)
        is MathNode.Grid -> grid(node, way)
        is MathNode.Styled -> box(node.inside, way.copy(style = node.style))
        is MathNode.Roled -> box(node.inside, way)
        is MathNode.Phantom -> box(node.inside, way).also { it.clear() }
        is MathNode.Boxed -> {
            val inside = box(node.inside, way)
            val pad = size(way) * 0.3
            MathBox(inside.width + 2 * pad).apply {
                add(inside, pad)
                ascent = inside.ascent + pad
                descent = inside.descent + pad
                frame(of(Constant.RULE, way))
            }
        }
        is MathNode.Cancelled -> box(node.inside, way).also { it.cross(of(Constant.RULE, way)) }
    }

    /** 正文字体里的几个字。汉字顶天立地，西文矮一点。 */
    private fun words(text: String, voice: MathVoice, way: Way): MathBox {
        if (text.isEmpty()) return MathBox()
        val own = size(way) * if (voice == MathVoice.MONO) 0.92 else 0.95
        val isTall = text.any { it >= '\u2E80' }
        return MathBox(measure(text, voice, own.toFloat()).toDouble(), own * if (isTall) 0.86 else 0.74, own * if (isTall) 0.12 else 0.21).also { it.say(text, voice, own) }
    }

    /** 数学字体里的几个字挨着排。有一个字没有就不算。 */
    private fun letters(text: String, way: Way): MathBox? {
        val boxes = ArrayList<MathBox>(1)
        var at = 0
        while (at < text.length) {
            val code = text.codePointAt(at)
            boxes += glyph(font.glyph(code) ?: return null, way)
            at += Character.charCount(code)
        }
        return MathBox.row(boxes)
    }

    private fun glyph(glyph: Int, way: Way): MathBox {
        val (unit, around) = unit(way) to font.box(glyph)
        val box = MathBox(font.advance(glyph) * unit, max(0.0, around.top * unit), max(0.0, -around.bottom * unit))
        box.italic = font.italic(glyph) * unit
        box.peak = font.peak(glyph)?.let { it * unit }
        box.glyph = glyph
        box.draw(font.shape(glyph), unit)
        return box
    }

    private fun sign(node: MathNode.Sign, way: Way): MathBox {
        val own = letters(node.text, way) ?: return words(node.text, MathVoice.PLAIN, way)
        val glyph = own.glyph
        if (node.role != MathRole.LARGE || glyph == null) return own
        // 大号的求和、积分，中间对着分数线那么高。
        val variants = if (way.isDisplay) font.variants(glyph, isTall = true) else emptyList()
        val ink = if (variants.isEmpty()) own else glyph((variants.firstOrNull { it.size >= font.displayHeight } ?: variants.last()).glyph, way)
        return MathBox(ink.width).apply {
            italic = ink.italic
            add(ink, 0.0, of(Constant.AXIS, way) - (ink.ascent - ink.descent) / 2)
        }
    }

    // endregion

    // region 一串

    private fun role(node: MathNode): MathRole? = when (node) {
        is MathNode.Sign -> node.role
        is MathNode.Roled -> node.role
        is MathNode.Sized -> node.role
        is MathNode.Name -> MathRole.LARGE
        is MathNode.Space -> null
        is MathNode.Fenced, is MathNode.Fraction -> MathRole.INNER
        is MathNode.Arrow -> MathRole.RELATION
        is MathNode.Scripts -> role(node.base)
        is MathNode.Accent -> if (node.mark == "⏞" || node.mark == "⏟") role(node.base) else MathRole.ORDINARY
        else -> MathRole.ORDINARY
    }

    private fun row(nodes: List<MathNode>, way: Way): MathBox {
        val roles = nodes.mapTo(ArrayList(nodes.size), ::role)
        var last = -1
        for (at in roles.indices) {
            val own = roles[at] ?: continue
            // 前面没有东西可减的减号，是负号。
            if (own == MathRole.BINARY && (last < 0 || roles[last] in BEFORE_SIGN)) roles[at] = MathRole.ORDINARY
            if (last >= 0 && roles[last] == MathRole.BINARY && (own == MathRole.RELATION || own == MathRole.CLOSING || own == MathRole.PUNCTUATION)) roles[last] = MathRole.ORDINARY
            last = at
        }
        if (last >= 0 && roles[last] == MathRole.BINARY) roles[last] = MathRole.ORDINARY
        val boxes = ArrayList<MathBox>()
        var before: MathRole? = null
        for (at in nodes.indices) {
            roles[at]?.let { own ->
                val gap = before?.let { GAPS[it.ordinal][own.ordinal] } ?: 0
                if (gap > 0 || gap < 0 && way.style < MathStyle.SCRIPT) boxes += MathBox(abs(gap) / 18.0 * size(way))
                before = own
            }
            boxes += box(nodes[at], way)
        }
        return MathBox.row(boxes)
    }

    // endregion

    // region 上下标

    private fun scripts(node: MathNode.Scripts, way: Way): MathBox {
        val own = box(node.base, way)
        val isLarge = (node.base as? MathNode.Sign)?.role == MathRole.LARGE
        if (node.isLimits && (way.isDisplay || !isLarge && node.base !is MathNode.Name)) return limits(own, node, way)
        val low = node.below?.let { box(it, way.lower) }
        val high = node.above?.let { box(it, way.script) }
        var up = of(if (way.isCramped) Constant.SUPER_UP_CRAMPED else Constant.SUPER_UP, way)
        var down = of(Constant.SUB_DOWN, way)
        if (own.glyph == null) {
            up = max(up, own.ascent - of(Constant.SUPER_DROP, way))
            down = max(down, own.descent + of(Constant.SUB_DROP, way))
        }
        if (high != null) up = max(up, high.descent + of(Constant.SUPER_BOTTOM, way))
        if (low != null) down = max(down, low.ascent - of(Constant.SUB_TOP, way))
        if (low != null && high != null) {
            val lacks = of(Constant.SCRIPT_GAP, way) - (up - high.descent - (low.ascent - down))
            if (lacks > 0) {
                down += lacks
                val lift = of(Constant.SUPER_BOTTOM_WITH_SUB, way) - (up - high.descent)
                if (lift > 0) { up += lift; down -= lift }
            }
        }
        val (back, ahead) = if (isLarge) own.italic to 0.0 else 0.0 to own.italic
        return MathBox().apply {
            add(own, 0.0)
            if (low != null) add(low, own.width - back, -down)
            if (high != null) add(high, own.width + ahead, up)
            width = own.width + max((low?.width ?: 0.0) - back, high?.let { it.width + ahead } ?: 0.0) + of(Constant.AFTER_SCRIPT, way)
        }
    }

    private fun limits(own: MathBox, node: MathNode.Scripts, way: Way): MathBox {
        val low = node.below?.let { box(it, way.lower) }
        val high = node.above?.let { box(it, way.script) }
        val wide = max(own.width, max(low?.width ?: 0.0, high?.width ?: 0.0))
        return MathBox(wide).apply {
            add(own, (wide - own.width) / 2)
            if (high != null) add(high, (wide - high.width) / 2 + own.italic / 2, own.ascent + max(of(Constant.UPPER_GAP, way) + high.descent, of(Constant.UPPER_RISE, way)))
            if (low != null) add(low, (wide - low.width) / 2 - own.italic / 2, -own.descent - max(of(Constant.LOWER_GAP, way) + low.ascent, of(Constant.LOWER_DROP, way)))
        }
    }

    // endregion

    // region 分数和根号

    private fun fraction(node: MathNode.Fraction, way: Way): MathBox {
        fun of(display: Constant, plain: Constant) = of(if (way.isDisplay) display else plain, way)
        val thick = if (node.hasLine) of(Constant.RULE, way) else 0.0
        val axis = of(Constant.AXIS, way)
        val over = box(node.top, way.inside)
        val under = box(node.bottom, way.inside.cramped)
        var up: Double
        var down: Double
        if (node.hasLine) {
            up = max(of(Constant.TOP_UP_DISPLAY, Constant.TOP_UP), axis + thick / 2 + of(Constant.TOP_GAP_DISPLAY, Constant.TOP_GAP) + over.descent)
            down = max(of(Constant.BOTTOM_DOWN_DISPLAY, Constant.BOTTOM_DOWN), under.ascent + of(Constant.BOTTOM_GAP_DISPLAY, Constant.BOTTOM_GAP) - axis + thick / 2)
        } else {
            up = of(Constant.STACK_UP_DISPLAY, Constant.STACK_UP)
            down = of(Constant.STACK_DOWN_DISPLAY, Constant.STACK_DOWN)
            val lacks = of(Constant.STACK_GAP_DISPLAY, Constant.STACK_GAP) - (up - over.descent - under.ascent + down)
            if (lacks > 0) { up += lacks / 2; down += lacks / 2 }
        }
        val side = size(way) * 0.12
        val wide = max(over.width, under.width) + if (node.hasLine) size(way) * 0.1 else 0.0
        return MathBox(wide + 2 * side).apply {
            add(over, side + (wide - over.width) / 2, up)
            add(under, side + (wide - under.width) / 2, -down)
            if (node.hasLine) rule(side, axis - thick / 2, wide, thick)
        }
    }

    private fun root(node: MathNode.Root, way: Way): MathBox {
        val own = box(node.inside, way.cramped)
        val thick = of(Constant.ROOT_RULE, way)
        var gap = of(if (way.isDisplay) Constant.ROOT_GAP_DISPLAY else Constant.ROOT_GAP, way)
        val sign = stretched("√", own.height + gap + thick, way, isTall = true)
        gap += max(0.0, sign.height - thick - own.height - gap) / 2
        val top = own.ascent + gap + thick
        var x = 0.0
        val box = MathBox()
        if (node.index != null) {
            val degree = box(node.index, Way(MathStyle.TINY))
            val lead = of(Constant.BEFORE_DEGREE, way)
            x = max(0.0, lead + degree.width + of(Constant.AFTER_DEGREE, way))
            box.add(degree, max(0.0, lead), top - sign.height + font.degreeRaise * sign.height + degree.descent)
        }
        box.add(sign, x, top - sign.ascent)
        box.rule(x + sign.width, top - thick, own.width + size(way) * 0.06, thick)
        box.add(own, x + sign.width)
        box.width = x + sign.width + own.width + size(way) * 0.1
        box.ascent = max(box.ascent, top + of(Constant.ROOT_EXTRA, way))
        return box
    }

    // endregion

    // region 会长高、变宽的

    /** 照着要的大小挑一个现成的，再大就一段段拼。 */
    private fun stretched(text: String, goal: Double, way: Way, isTall: Boolean): MathBox {
        val own = font.glyph(text.codePointAt(0)) ?: return words(text, MathVoice.PLAIN, way)
        val natural = glyph(own, way)
        if ((if (isTall) natural.height else natural.width) >= goal) return natural
        val variants = font.variants(own, isTall)
        variants.firstOrNull { it.size * unit(way) >= goal }?.let { return glyph(it.glyph, way) }
        val parts = font.parts(own, isTall)
        if (parts.isNotEmpty()) return assembled(parts, goal, way, isTall)
        return if (variants.isNotEmpty()) glyph(variants.last().glyph, way) else natural
    }

    private fun assembled(parts: List<MathFont.Part>, goal: Double, way: Way, isTall: Boolean): MathBox {
        val unit = unit(way)
        val overlap = font.overlap * unit
        fun least(all: List<MathFont.Part>) = all.sumOf { it.full * unit } - (all.size - 1) * overlap
        var all = parts
        var count = 2
        while (least(all) < goal && count <= 200 && parts.any { it.isExtender }) { all = parts.flatMap { part -> List(if (part.isExtender) count else 1) { part } }; count++ }
        // 拼得太长就多叠一点。
        val extra = max(0.0, least(all) - goal) / max(1, all.size - 1)
        val box = MathBox()
        var at = 0.0
        for ((index, part) in all.withIndex()) {
            if (index > 0) at -= min(max(overlap, min(all[index - 1].end, part.start) * unit), overlap + extra)
            val around = font.box(part.glyph)
            if (isTall) {
                box.draw(font.shape(part.glyph), unit, 0.0, at - around.bottom * unit)
                box.width = max(box.width, font.advance(part.glyph) * unit)
            } else {
                box.draw(font.shape(part.glyph), unit, at)
                box.reach(around.top * unit, -around.bottom * unit)
            }
            at += part.full * unit
        }
        if (isTall) box.ascent = at else box.width = at
        return box
    }

    /** 上下对着分数线那么高的括号。 */
    private fun delimiter(text: String, height: Double, way: Way): MathBox {
        if (text.isEmpty()) return MathBox(size(way) * 0.1)
        val own = stretched(text, height, way, isTall = true)
        return MathBox(own.width).apply { add(own, 0.0, of(Constant.AXIS, way) - (own.ascent - own.descent) / 2) }
    }

    private fun fenced(node: MathNode.Fenced, way: Way): MathBox {
        val boxes = node.parts.map { box(it, way) }
        val axis = of(Constant.AXIS, way)
        val reach = boxes.maxOf { max(it.ascent - axis, it.descent + axis) }
        // 和 TeX 一样，差一点点就不再长一级。
        val height = max(2 * reach * 0.901, 2 * reach - size(way) * 0.5)
        val all = arrayListOf(delimiter(node.left, height, way))
        for ((at, box) in boxes.withIndex()) {
            if (at > 0) { all += MathBox(size(way) * 0.17); all += delimiter(node.middles[at - 1], height, way); all += MathBox(size(way) * 0.17) }
            all += box
        }
        all += delimiter(node.right, height, way)
        return MathBox.row(all)
    }

    // endregion

    // region 帽子、横线、长箭头

    /** 盖在一个字上的，底边在字体说的那个高度上，正中在零。字体里只有平常大小的那几个，尖角、横线、箭头照着要多宽自己画。 */
    private fun cap(mark: String, least: Double, way: Way): MathBox {
        val size = size(way)
        val isSharp = mark == "^" || mark == "~"
        val wide = max(least, size * if (isSharp) 0.36 else 0.44)
        val high = size * when (mark) { "^" -> 0.13; "~" -> 0.12; "‾" -> 0.05; else -> 0.2 } + if (isSharp) min(size * 0.1, (wide - size * 0.36) * 0.06) else 0.0
        val from = of(Constant.ACCENT_BASE, way) + size * 0.07
        val box = MathBox(wide, from + high)
        if (mark == "^") return box.apply { peaked(-wide / 2, from, wide, high, size * 0.065) }
        if (mark == "‾") return box.apply { rule(-wide / 2, from, wide, high) }
        val glyph = font.glyph(mark.codePointAt(0)) ?: return MathBox()
        if (mark == "~" || mark == "→" || mark == "←" || mark == "↔") return box.apply { draw(fitted(glyph, wide, high), 1.0, -wide / 2, from) }
        val own = glyph(glyph, way)
        return MathBox(own.width).apply { add(own, -(font.box(glyph).left + font.box(glyph).right) / 2.0 * unit(way)) }
    }

    /** 把一个字拉成这么宽、这么高，左下角在原点。 */
    private fun fitted(glyph: Int, width: Double, height: Double): Outline {
        val box = font.box(glyph)
        return Outline.Maker().apply { add(font.shape(glyph), { (it - box.left) * width / (box.right - box.left) }, { (it - box.bottom) * height / (box.top - box.bottom) }) }.make()
    }

    private fun accent(node: MathNode.Accent, way: Way): MathBox {
        val own = box(node.base, if (node.isBelow) way else way.cramped)
        val box = MathBox(own.width)
        if (node.isWide && (node.mark == "‾" || node.mark == "_")) {
            val gap = of(if (node.isBelow) Constant.UNDER_GAP else Constant.OVER_GAP, way)
            val thick = of(if (node.isBelow) Constant.UNDER_RULE else Constant.OVER_RULE, way)
            box.add(own, 0.0)
            box.rule(0.0, if (node.isBelow) -own.descent - gap - thick else own.ascent + gap, own.width, thick)
            if (node.isBelow) box.descent += of(Constant.UNDER_EXTRA, way) else box.ascent += of(Constant.OVER_EXTRA, way)
            return box
        }
        if (node.isWide && node.mark != "^" && node.mark != "~") {
            // 大括号、长箭头，跟着内容变宽。
            val over = stretched(node.mark, own.width, way, isTall = false)
            val gap = size(way) * 0.08
            box.width = max(own.width, over.width)
            box.add(own, (box.width - own.width) / 2)
            box.add(over, (box.width - over.width) / 2, if (node.isBelow) -own.descent - gap - over.ascent else own.ascent + gap + over.descent)
            return box
        }
        box.add(own, 0.0)
        // 对着字里标好的那一点。
        val middle = if (own.glyph == null) own.width / 2 else own.peak ?: ((own.width + own.italic) / 2)
        box.add(cap(node.mark, if (node.isWide) own.width else 0.0, way), middle, max(0.0, own.ascent - of(Constant.ACCENT_BASE, way)))
        return box
    }

    private fun arrow(node: MathNode.Arrow, way: Way): MathBox {
        val high = box(node.above, way.script)
        val low = node.below?.let { box(it, way.lower) }
        val wide = max(high.width, low?.width ?: 0.0) + size(way)
        val own = stretched(node.mark, wide, way, isTall = false)
        val gap = size(way) * 0.12
        return MathBox(max(own.width, wide)).apply {
            add(own, (width - own.width) / 2)
            add(high, (width - high.width) / 2, own.ascent + gap + high.descent)
            if (low != null) add(low, (width - low.width) / 2, -own.descent - gap - low.ascent)
        }
    }

    // endregion

    // region 矩阵、对齐

    private fun grid(node: MathNode.Grid, outside: Way): MathBox {
        val way = if (node.isTight) outside.script else outside.copy(style = if (node.isDisplay) MathStyle.DISPLAY else if (outside.isDisplay) MathStyle.TEXT else outside.style)
        val size = size(way)
        // 对齐的等号写在一列的开头，前面照样要空开。
        fun cell(node: MathNode, isLate: Boolean) = box(if (isLate) MathNode.Row(listOf(MathNode.Words("", MathVoice.PLAIN)) + ((node as? MathNode.Row)?.nodes ?: listOf(node))) else node, way)
        val cells = node.rows.map { row -> row.mapIndexed { column, one -> cell(one, node.isDisplay && column % 2 == 1) } }
        val count = cells.maxOfOrNull { it.size } ?: 0
        if (count == 0) return MathBox()
        val widths = List(count) { column -> cells.maxOf { it.getOrNull(column)?.width ?: 0.0 } }
        val isPaired = node.isDisplay && node.sides.size == 2
        fun gap(column: Int) = when { column == 0 -> 0.0; isPaired -> if (column % 2 == 1) 0.0 else size * 2; else -> size * if (node.isTight) 0.5 else 1.0 }
        val tall = size * if (node.isTight) 0.7 else 0.85
        val deep = size * if (node.isTight) 0.2 else 0.35
        val between = size * if (node.isTight) 0.12 else if (node.isDisplay) 0.35 else 0.2
        var y = 0.0
        var bottom = 0.0
        val lines = cells.mapIndexed { at, row ->
            val up = max(tall, row.maxOf { it.ascent })
            y -= if (at == 0) up else bottom + between + up
            bottom = max(deep, row.maxOf { it.descent })
            y
        }
        val height = bottom - y
        val lift = height / 2 + of(Constant.AXIS, way)
        val box = MathBox(widths.sum() + (0 until count).sumOf(::gap))
        for ((at, row) in cells.withIndex()) {
            var x = 0.0
            for ((column, cell) in row.withIndex()) {
                x += gap(column)
                val slack = widths[column] - cell.width
                box.add(cell, x + when (node.sides[column % node.sides.size]) { MathSide.START -> 0.0; MathSide.CENTER -> slack / 2; MathSide.END -> slack }, lines[at] + lift)
                x += widths[column]
            }
        }
        box.reach(lift, height - lift)
        return box
    }

    // endregion

    companion object {
        /** 头一次用要解开字体，几十毫秒。知道要用了就先在后台备好。 */
        fun warm() { MathFont.own }

        private val BEFORE_SIGN = setOf(MathRole.BINARY, MathRole.LARGE, MathRole.RELATION, MathRole.OPENING, MathRole.PUNCTUATION)

        /** 两样东西挨着空多少，单位是 1/18 字宽。负的表示写在上下标里就不空。 */
        private val GAPS = arrayOf(
            // 普 大 二 关 开 收 点 内
            intArrayOf(0, 3, -4, -5, 0, 0, 0, -3), intArrayOf(3, 3, 0, -5, 0, 0, 0, -3), intArrayOf(-4, -4, 0, 0, -4, 0, 0, -4), intArrayOf(-5, -5, 0, 0, -5, 0, 0, -5),
            intArrayOf(0, 0, 0, 0, 0, 0, 0, 0), intArrayOf(0, 3, -4, -5, 0, 0, 0, -3), intArrayOf(-3, -3, 0, -3, -3, -3, -3, -3), intArrayOf(-3, 3, -4, -5, -3, 0, -3, -3),
        )
    }
}
