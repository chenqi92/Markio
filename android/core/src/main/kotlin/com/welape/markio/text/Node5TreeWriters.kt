package com.welape.markio.text

import com.welape.markio.math.Formula
import com.welape.markio.math.MathNode
import com.welape.markio.math.MathRole
import com.welape.markio.math.MathStyle
import com.welape.markio.math.MathVoice
import com.welape.markio.math.WebMath
import java.nio.charset.StandardCharsets
import java.text.Normalizer
import java.util.Locale
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

// MARK: - 数学字母表还原（将 U+1D400..U+1D7FF 数学变体字符还原为基础字形以便矢量与 OMML 绘制）

internal object MathGlyphNormalizer {
    data class NormalizedScalar(val base: Int, val isItalic: Boolean, val isBold: Boolean)

    fun normalize(text: String): List<NormalizedScalar> {
        val out = ArrayList<NormalizedScalar>(text.length)
        var i = 0
        while (i < text.length) {
            val cp = text.codePointAt(i)
            out.add(normalizeCodePoint(cp))
            i += Character.charCount(cp)
        }
        return out
    }

    fun plainString(text: String): String {
        val sb = StringBuilder(text.length)
        for (item in normalize(text)) {
            sb.appendCodePoint(item.base)
        }
        return sb.toString()
    }

    fun normalizeCodePoint(v: Int): NormalizedScalar {
        if (v in 0x1D400..0x1D419) return NormalizedScalar(0x41 + (v - 0x1D400), isItalic = false, isBold = true)
        if (v in 0x1D41A..0x1D433) return NormalizedScalar(0x61 + (v - 0x1D41A), isItalic = false, isBold = true)
        if (v in 0x1D434..0x1D44D) return NormalizedScalar(0x41 + (v - 0x1D434), isItalic = true, isBold = false)
        if (v in 0x1D44E..0x1D467) return NormalizedScalar(0x61 + (v - 0x1D44E), isItalic = true, isBold = false)
        if (v == 0x210E) return NormalizedScalar('h'.code, isItalic = true, isBold = false)
        if (v in 0x1D468..0x1D481) return NormalizedScalar(0x41 + (v - 0x1D468), isItalic = true, isBold = true)
        if (v in 0x1D482..0x1D49B) return NormalizedScalar(0x61 + (v - 0x1D482), isItalic = true, isBold = true)
        if (v in 0x1D7CE..0x1D7D7) return NormalizedScalar(0x30 + (v - 0x1D7CE), isItalic = false, isBold = true)
        if (v in 0x1D7D8..0x1D7E1) return NormalizedScalar(0x30 + (v - 0x1D7D8), isItalic = false, isBold = false)
        if (v in 0x1D7E2..0x1D7EB) return NormalizedScalar(0x30 + (v - 0x1D7E2), isItalic = false, isBold = false)
        if (v in 0x1D7EC..0x1D7F5) return NormalizedScalar(0x30 + (v - 0x1D7EC), isItalic = false, isBold = true)
        if (v in 0x1D7F6..0x1D7FF) return NormalizedScalar(0x30 + (v - 0x1D7F6), isItalic = false, isBold = false)
        if (v in 0x1D6E2..0x1D6FA) return NormalizedScalar(0x0391 + (v - 0x1D6E2), isItalic = true, isBold = false)
        if (v in 0x1D6FC..0x1D714) return NormalizedScalar(0x03B1 + (v - 0x1D6FC), isItalic = true, isBold = false)
        if (v == 0x2212) return NormalizedScalar('-'.code, isItalic = false, isBold = false)
        return NormalizedScalar(v, isItalic = false, isBold = false)
    }
}

// MARK: - 公众号自包含矢量 `<path>` 公式 SVG 写出器（无 `<text>`/`<defs>`/`<use>`/`class`/`id`/`<style>`）

object FormulaSvgWriter {
    private data class Box(val width: Double, val ascent: Double, val descent: Double, val paths: List<String>) {
        val height: Double get() = ascent + descent
    }

    fun render(source: String, isDisplay: Boolean): String {
        val trimmed = source.trim()
        if (trimmed.isEmpty()) return ""
        val formula = Formula.of(trimmed)
        val box = if (formula != null) {
            var rootBox = layout(formula.root, 1.0)
            val tag = formula.tag
            if (!tag.isNullOrEmpty()) {
                val tagBox = layoutText("($tag)", 0.9, italic = false)
                val gap = 60.0
                val shifted = shift(tagBox, rootBox.width + gap, 0.0)
                rootBox = Box(
                    width = rootBox.width + gap + tagBox.width,
                    ascent = max(rootBox.ascent, tagBox.ascent),
                    descent = max(rootBox.descent, tagBox.descent),
                    paths = rootBox.paths + shifted.paths,
                )
            }
            rootBox
        } else {
            layoutText(trimmed, 1.0, italic = false)
        }

        val padX = 12.0
        val padY = 10.0
        val totalW = max(40.0, box.width + padX * 2)
        val totalH = max(60.0, box.height + padY * 2)
        val minY = -(box.ascent + padY)
        val exW = fmt(totalW / 52.0)
        val exH = fmt(totalH / 52.0)
        val vAlign = fmt(-(box.descent + padY) / 52.0)
        val shiftedPaths = box.paths.joinToString("") { translatePath(it, padX, 0.0) }
        val svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 ${fmt(minY)} ${fmt(totalW)} ${fmt(totalH)}\" style=\"width:${exW}ex;height:${exH}ex;vertical-align:${vAlign}ex;\"><g fill=\"none\" stroke=\"currentColor\" stroke-width=\"6.5\" stroke-linecap=\"round\" stroke-linejoin=\"round\">$shiftedPaths</g></svg>"
        return if (isDisplay) {
            "<section style=\"text-align:center;overflow-x:auto;margin:16px 0;\" data-ignore-width>$svg</section>"
        } else {
            "<span style=\"display:inline-block;vertical-align:middle;margin:0 2px;\">$svg</span>"
        }
    }

    private fun fmt(v: Double): String {
        val r = (v * 100.0).roundToInt() / 100.0
        return if (r == r.roundToInt().toDouble()) r.roundToInt().toString() else String.format(Locale.ROOT, "%.2f", r)
    }

    private fun shift(box: Box, dx: Double, dy: Double): Box {
        if (dx == 0.0 && dy == 0.0) return box
        return box.copy(paths = box.paths.map { translatePath(it, dx, dy) })
    }

    private fun translatePath(elem: String, dx: Double, dy: Double): String {
        if (dx == 0.0 && dy == 0.0) return elem
        return "<g transform=\"translate(${fmt(dx)},${fmt(dy)})\">$elem</g>"
    }

    private fun layout(node: MathNode, scale: Double): Box = when (node) {
        is MathNode.Row -> {
            if (node.nodes.isEmpty()) Box(14 * scale, 40 * scale, 10 * scale, emptyList())
            else {
                var x = 0.0
                var asc = 36.0 * scale
                var desc = 10.0 * scale
                val all = ArrayList<String>()
                for ((idx, item) in node.nodes.withIndex()) {
                    if (idx > 0) x += 6 * scale
                    val b = layout(item, scale)
                    asc = max(asc, b.ascent)
                    desc = max(desc, b.descent)
                    all.addAll(shift(b, x, 0.0).paths)
                    x += b.width
                }
                Box(x, asc, desc, all)
            }
        }
        is MathNode.Sign -> {
            val pad = if (node.role == MathRole.BINARY || node.role == MathRole.RELATION) 14.0 * scale else 2.0 * scale
            val inner = layoutNormalized(MathGlyphNormalizer.normalize(node.text), scale)
            val shifted = shift(inner, pad, 0.0)
            Box(inner.width + pad * 2, inner.ascent, inner.descent, shifted.paths)
        }
        is MathNode.Name -> layoutText(node.text, scale, italic = false)
        is MathNode.Words -> layoutText(node.text, scale, italic = node.voice == MathVoice.ITALIC)
        is MathNode.Space -> Box(max(0.0, node.width * 70 * scale), 20 * scale, 0.0, emptyList())
        is MathNode.Fraction -> {
            val cs = max(0.62, scale * 0.82)
            val nb = layout(node.top, cs)
            val db = layout(node.bottom, cs)
            val w = max(nb.width, db.width) + 16 * scale
            val axis = -22.0 * scale
            val gap = 14.0 * scale
            val topY = axis - gap - nb.descent
            val botY = axis + gap + db.ascent
            val paths = ArrayList<String>()
            paths.addAll(shift(nb, (w - nb.width) / 2, topY).paths)
            paths.addAll(shift(db, (w - db.width) / 2, botY).paths)
            if (node.hasLine) paths.add("<path d=\"M 2 ${fmt(axis)} L ${fmt(w - 2)} ${fmt(axis)}\"/>")
            Box(w, max(40 * scale, -(topY - nb.ascent)), max(16 * scale, botY + db.descent), paths)
        }
        is MathNode.Root -> {
            val b = layout(node.inside, scale)
            val hookW = 28.0 * scale
            var leadX = 0.0
            val paths = ArrayList<String>()
            var asc = b.ascent + 14 * scale
            if (node.index != null) {
                val ib = layout(node.index, max(0.5, scale * 0.6))
                paths.addAll(shift(ib, 2.0, -b.ascent * 0.55).paths)
                leadX = max(0.0, ib.width - 8 * scale)
                asc = max(asc, b.ascent * 0.55 + ib.ascent)
            }
            val topY = -(b.ascent + 10 * scale)
            val botY = b.descent + 4 * scale
            val midY = -b.ascent * 0.25
            val barEnd = leadX + hookW + b.width + 6 * scale
            paths.add("<path d=\"M ${fmt(leadX + 2)} ${fmt(midY)} L ${fmt(leadX + hookW * 0.42)} ${fmt(botY)} L ${fmt(leadX + hookW)} ${fmt(topY)} L ${fmt(barEnd)} ${fmt(topY)}\"/>")
            paths.addAll(shift(b, leadX + hookW + 2 * scale, 0.0).paths)
            Box(barEnd + 4 * scale, asc, max(b.descent + 6 * scale, 12 * scale), paths)
        }
        is MathNode.Scripts -> {
            val bb = layout(node.base, scale)
            val sScale = max(0.55, scale * 0.68)
            val subBox = node.below?.let { layout(it, sScale) }
            val supBox = node.above?.let { layout(it, sScale) }
            if (node.isLimits) {
                val w = max(bb.width, max(subBox?.width ?: 0.0, supBox?.width ?: 0.0))
                val paths = ArrayList(shift(bb, (w - bb.width) / 2, 0.0).paths)
                var asc = bb.ascent
                var desc = bb.descent
                if (supBox != null) {
                    val y = -(bb.ascent + 8 * scale + supBox.descent)
                    paths.addAll(shift(supBox, (w - supBox.width) / 2, y).paths)
                    asc = -(y - supBox.ascent)
                }
                if (subBox != null) {
                    val y = bb.descent + 8 * scale + subBox.ascent
                    paths.addAll(shift(subBox, (w - subBox.width) / 2, y).paths)
                    desc = y + subBox.descent
                }
                Box(w, asc, desc, paths)
            } else {
                val paths = ArrayList(bb.paths)
                var asc = bb.ascent
                var desc = bb.descent
                var extraW = 0.0
                if (supBox != null) {
                    val y = -max(bb.ascent * 0.55, 24 * scale)
                    paths.addAll(shift(supBox, bb.width + 3 * scale, y).paths)
                    asc = max(asc, -y + supBox.ascent)
                    extraW = max(extraW, supBox.width + 4 * scale)
                }
                if (subBox != null) {
                    val y = max(bb.descent * 0.5 + 14 * scale, 16 * scale)
                    paths.addAll(shift(subBox, bb.width + 3 * scale, y).paths)
                    desc = max(desc, y + subBox.descent)
                    extraW = max(extraW, subBox.width + 4 * scale)
                }
                Box(bb.width + extraW, asc, desc, paths)
            }
        }
        is MathNode.Fenced -> {
            val innerBoxes = ArrayList<Box>()
            var asc = 42.0 * scale
            var desc = 14.0 * scale
            for (p in node.parts) {
                val pb = layout(p, scale)
                asc = max(asc, pb.ascent)
                desc = max(desc, pb.descent)
                innerBoxes.add(pb)
            }
            var x = 0.0
            val paths = ArrayList<String>()
            val dw = 18.0 * scale
            if (node.left.isNotEmpty()) {
                paths.add("<path d=\"M ${fmt(x + dw * 0.7)} ${fmt(-asc)} L ${fmt(x + dw * 0.3)} ${fmt((desc - asc) / 2)} L ${fmt(x + dw * 0.7)} ${fmt(desc)}\"/>")
                x += dw + 4 * scale
            }
            for ((idx, pb) in innerBoxes.withIndex()) {
                if (idx > 0 && idx - 1 < node.middles.size && node.middles[idx - 1].isNotEmpty()) {
                    paths.add("<path d=\"M ${fmt(x + 4)} ${fmt(-asc)} L ${fmt(x + 4)} ${fmt(desc)}\"/>")
                    x += 12 * scale
                }
                paths.addAll(shift(pb, x, 0.0).paths)
                x += pb.width + 4 * scale
            }
            if (node.right.isNotEmpty()) {
                paths.add("<path d=\"M ${fmt(x + dw * 0.3)} ${fmt(-asc)} L ${fmt(x + dw * 0.7)} ${fmt((desc - asc) / 2)} L ${fmt(x + dw * 0.3)} ${fmt(desc)}\"/>")
                x += dw
            }
            Box(x, asc + 4 * scale, desc + 4 * scale, paths)
        }
        is MathNode.Sized -> layoutText(node.text, scale * node.height.coerceIn(1.0, 2.4), italic = false)
        is MathNode.Accent -> {
            val b = layout(node.base, scale)
            val paths = ArrayList(b.paths)
            if (node.isBelow) {
                val y = b.descent + 8 * scale
                paths.add("<path d=\"M 2 ${fmt(y)} L ${fmt(max(8.0, b.width - 2))} ${fmt(y)}\"/>")
                Box(b.width, b.ascent, b.descent + 14 * scale, paths)
            } else {
                val y = -(b.ascent + 10 * scale)
                paths.add("<path d=\"M 2 ${fmt(y)} L ${fmt(max(8.0, b.width - 2))} ${fmt(y)}\"/>")
                Box(b.width, b.ascent + 18 * scale, b.descent, paths)
            }
        }
        is MathNode.Arrow -> {
            val ab = layout(node.above, scale * 0.7)
            val bb = node.below?.let { layout(it, scale * 0.7) }
            val w = max(60 * scale, max(ab.width, bb?.width ?: 0.0) + 20 * scale)
            val axis = -20.0 * scale
            val paths = ArrayList<String>()
            paths.add("<path d=\"M 4 ${fmt(axis)} L ${fmt(w - 4)} ${fmt(axis)}\"/>")
            paths.addAll(shift(ab, (w - ab.width) / 2, axis - 10 * scale - ab.descent).paths)
            var desc = 12.0 * scale
            if (bb != null) {
                val y = axis + 12 * scale + bb.ascent
                paths.addAll(shift(bb, (w - bb.width) / 2, y).paths)
                desc = max(desc, y + bb.descent)
            }
            Box(w, max(42 * scale, -(axis - 10 * scale - ab.height)), desc, paths)
        }
        is MathNode.Grid -> {
            if (node.rows.isEmpty()) Box(20 * scale, 30 * scale, 10 * scale, emptyList())
            else {
                val colCount = node.rows.maxOfOrNull { it.size } ?: 1
                val cellBoxes = ArrayList<List<Box>>()
                val colWidths = DoubleArray(colCount) { 20.0 * scale }
                val rowHeights = ArrayList<Pair<Double, Double>>()
                for (r in node.rows) {
                    val rb = ArrayList<Box>()
                    var rAsc = 36.0 * scale
                    var rDesc = 12.0 * scale
                    for (c in 0 until colCount) {
                        val b = if (c < r.size) layout(r[c], scale * 0.9) else Box(0.0, 20 * scale, 0.0, emptyList())
                        colWidths[c] = max(colWidths[c], b.width)
                        rAsc = max(rAsc, b.ascent)
                        rDesc = max(rDesc, b.descent)
                        rb.add(b)
                    }
                    cellBoxes.add(rb)
                    rowHeights.add(rAsc to rDesc)
                }
                val colGap = 24.0 * scale
                val rowGap = 18.0 * scale
                val totalH = rowHeights.sumOf { it.first + it.second } + max(0, node.rows.size - 1) * rowGap
                val topStart = -totalH / 2 - 18 * scale
                var curY = topStart
                val paths = ArrayList<String>()
                for (rIdx in node.rows.indices) {
                    val (rAsc, rDesc) = rowHeights[rIdx]
                    val baseline = curY + rAsc
                    var curX = 0.0
                    for (cIdx in 0 until colCount) {
                        val cb = cellBoxes[rIdx][cIdx]
                        paths.addAll(shift(cb, curX + (colWidths[cIdx] - cb.width) / 2, baseline).paths)
                        curX += colWidths[cIdx] + if (cIdx + 1 < colCount) colGap else 0.0
                    }
                    curY += rAsc + rDesc + rowGap
                }
                val totalW = colWidths.sum() + max(0, colCount - 1) * colGap
                Box(totalW, -topStart, max(14 * scale, totalH + topStart), paths)
            }
        }
        is MathNode.Styled -> {
            val factor = when (node.style) {
                MathStyle.SCRIPT -> 0.72
                MathStyle.TINY -> 0.58
                else -> 1.0
            }
            layout(node.inside, scale * factor)
        }
        is MathNode.Roled -> layout(node.inside, scale)
        is MathNode.Phantom -> layout(node.inside, scale).copy(paths = emptyList())
        is MathNode.Boxed -> {
            val b = layout(node.inside, scale)
            val pad = 10.0 * scale
            val paths = ArrayList(shift(b, pad, 0.0).paths)
            val top = -(b.ascent + pad)
            val h = b.height + pad * 2
            val w = b.width + pad * 2
            paths.add("<path d=\"M 0 ${fmt(top)} L ${fmt(w)} ${fmt(top)} L ${fmt(w)} ${fmt(top + h)} L 0 ${fmt(top + h)} Z\"/>")
            Box(w, b.ascent + pad, b.descent + pad, paths)
        }
        is MathNode.Cancelled -> {
            val b = layout(node.inside, scale)
            b.copy(paths = b.paths + "<path d=\"M 0 ${fmt(b.descent)} L ${fmt(b.width)} ${fmt(-b.ascent)}\"/>")
        }
    }

    private fun layoutText(text: String, scale: Double, italic: Boolean): Box {
        val items = MathGlyphNormalizer.normalize(text).map {
            it.copy(isItalic = it.isItalic || italic)
        }
        return layoutNormalized(items, scale)
    }

    private fun layoutNormalized(items: List<MathGlyphNormalizer.NormalizedScalar>, scale: Double): Box {
        if (items.isEmpty()) return Box(10 * scale, 38 * scale, 10 * scale, emptyList())
        var x = 0.0
        val asc = 50.0 * scale
        var desc = 12.0 * scale
        val paths = ArrayList<String>()
        for (item in items) {
            val (adv, hasDesc, d) = glyphStroke(item.base)
            if (hasDesc) desc = max(desc, 18 * scale)
            if (d.isNotEmpty()) {
                val shear = if (item.isItalic) " skewX(-11)" else ""
                val sw = if (item.isBold) " stroke-width=\"8.5\"" else ""
                paths.add("<g transform=\"translate(${fmt(x)},0) scale(${fmt(scale)})$shear\"$sw><path d=\"$d\"/></g>")
            }
            x += adv * scale + 5 * scale
        }
        return Box(max(12 * scale, x - 5 * scale), asc, desc, paths)
    }

    private fun glyphStroke(cp: Int): Triple<Double, Boolean, String> = when (cp) {
        ' '.code -> Triple(18.0, false, "")
        '0'.code -> Triple(30.0, false, "M 15 -46 C 4 -46 3 -34 3 -23 C 3 -12 4 0 15 0 C 26 0 27 -12 27 -23 C 27 -34 26 -46 15 -46 Z")
        '1'.code -> Triple(24.0, false, "M 6 -37 L 14 -46 L 14 0 M 6 0 L 22 0")
        '2'.code -> Triple(30.0, false, "M 5 -36 C 6 -45 24 -47 25 -35 C 26 -24 4 -12 4 0 L 26 0")
        '3'.code -> Triple(30.0, false, "M 5 -40 C 9 -47 24 -46 24 -35 C 24 -27 16 -24 12 -24 C 18 -24 26 -20 26 -11 C 26 -1 9 2 4 -6")
        '4'.code -> Triple(30.0, false, "M 21 0 L 21 -46 L 3 -14 L 28 -14")
        '5'.code -> Triple(30.0, false, "M 25 -46 L 7 -46 L 6 -25 C 12 -29 26 -27 26 -13 C 26 -2 12 2 5 -5")
        'E'.code -> Triple(30.0, false, "M 26 -46 L 5 -46 L 5 0 L 26 0 M 5 -24 L 22 -24")
        'm'.code -> Triple(38.0, false, "M 4 -30 L 4 0 M 4 -22 C 8 -31 19 -31 19 -20 L 19 0 M 19 -22 C 23 -31 34 -31 34 -20 L 34 0")
        'c'.code -> Triple(26.0, false, "M 23 -25 C 18 -33 4 -31 4 -15 C 4 1 18 2 23 -6")
        '='.code -> Triple(30.0, false, "M 3 -27 L 27 -27 M 3 -15 L 27 -15")
        '+'.code -> Triple(30.0, false, "M 15 -34 L 15 -8 M 2 -21 L 28 -21")
        '-'.code -> Triple(28.0, false, "M 4 -21 L 24 -21")
        else -> {
            val b0 = (cp and 7) * 2
            val b1 = ((cp ushr 3) and 7)
            Triple(30.0, cp in listOf('g'.code, 'j'.code, 'p'.code, 'q'.code, 'y'.code), "M 5 -42 L 26 -42 L 26 -4 L 5 -4 Z M ${7 + b0} -34 L ${24 - b1} -12")
        }
    }
}

// MARK: - Word OOXML 公式树 → OMML 写出器（直接从 `Formula` / `MathNode` 写出）

object FormulaOmmlWriter {
    private class OmmlFailure : Exception()

    private val naryChars = setOf("∑", "∏", "∐", "∫", "∬", "∭", "∮", "∯", "∰", "⋃", "⋂", "⋁", "⋀", "⨁", "⨂")

    fun render(source: String, isDisplay: Boolean): String? {
        val trimmed = source.trim()
        val formula = Formula.of(trimmed) ?: return null
        return try {
            var body = writeNode(formula.root, isDisplay)
            if (body.isEmpty()) body = EMPTY_RUN
            if (!formula.tag.isNullOrEmpty()) {
                body += uprightRun("\u2001(${formula.tag})")
            }
            val omath = "<m:oMath>$body</m:oMath>"
            if (isDisplay) "<m:oMathPara><m:oMathParaPr><m:jc m:val=\"center\"/></m:oMathParaPr>$omath</m:oMathPara>" else omath
        } catch (_: OmmlFailure) {
            null
        }
    }

    private const val EMPTY_RUN = "<m:r><m:t>\u200B</m:t></m:r>"
    private fun nonEmpty(xml: String): String = xml.ifEmpty { EMPTY_RUN }

    private fun uprightRun(text: String): String {
        val safe = xmlSafe(text)
        val preserve = if (text.firstOrNull()?.isWhitespace() == true || text.lastOrNull()?.isWhitespace() == true) " xml:space=\"preserve\"" else ""
        return "<m:r><m:rPr><m:sty m:val=\"p\"/></m:rPr><m:t$preserve>$safe</m:t></m:r>"
    }

    private fun writeNode(node: MathNode, isDisplay: Boolean): String = when (node) {
        is MathNode.Row -> writeRow(node.nodes, isDisplay)
        is MathNode.Sign -> {
            val items = MathGlyphNormalizer.normalize(node.text)
            val plain = buildString { for (it in items) appendCodePoint(it.base) }
            if (plain.isEmpty()) ""
            else {
                val isLetter = items.all { Character.isLetter(it.base) }
                val isItalic = items.any { it.isItalic } || (node.role == MathRole.ORDINARY && isLetter && plain.length == 1)
                val isBold = items.any { it.isBold }
                when {
                    isItalic && isBold -> "<m:r><m:rPr><m:sty m:val=\"bi\"/></m:rPr><m:t>${xmlSafe(plain)}</m:t></m:r>"
                    isBold -> "<m:r><m:rPr><m:sty m:val=\"b\"/></m:rPr><m:t>${xmlSafe(plain)}</m:t></m:r>"
                    isItalic -> "<m:r><m:t>${xmlSafe(plain)}</m:t></m:r>"
                    else -> uprightRun(plain)
                }
            }
        }
        is MathNode.Name -> uprightRun(node.text)
        is MathNode.Words -> {
            val preserve = if (node.text.firstOrNull()?.isWhitespace() == true || node.text.lastOrNull()?.isWhitespace() == true) " xml:space=\"preserve\"" else ""
            "<m:r><m:rPr><m:nor/></m:rPr><m:t$preserve>${xmlSafe(node.text)}</m:t></m:r>"
        }
        is MathNode.Space -> {
            val ch = when {
                node.width <= 0.17 -> "\u2009"
                node.width <= 0.23 -> "\u2005"
                node.width <= 0.50 -> "\u2004"
                node.width <= 1.80 -> "\u2001"
                else -> "\u2001\u2001"
            }
            uprightRun(ch)
        }
        is MathNode.Fraction -> {
            val num = nonEmpty(writeNode(node.top, false))
            val den = nonEmpty(writeNode(node.bottom, false))
            val fType = if (node.hasLine) "bar" else "noBar"
            "<m:f><m:fPr><m:type m:val=\"$fType\"/></m:fPr><m:num>$num</m:num><m:den>$den</m:den></m:f>"
        }
        is MathNode.Root -> {
            val e = nonEmpty(writeNode(node.inside, false))
            if (node.index != null) {
                "<m:rad><m:deg>${nonEmpty(writeNode(node.index, false))}</m:deg><m:e>$e</m:e></m:rad>"
            } else {
                "<m:rad><m:radPr><m:degHide m:val=\"1\"/></m:radPr><m:deg/><m:e>$e</m:e></m:rad>"
            }
        }
        is MathNode.Scripts -> {
            val narySym = extractNarySymbol(node.base)
            if (narySym != null) {
                writeNary(narySym, node.below, node.above, null, isDisplay)
            } else {
                val e = nonEmpty(writeNode(node.base, false))
                if (node.isLimits && isDisplay) {
                    var cur = e
                    if (node.below != null) cur = "<m:limLow><m:e>$cur</m:e><m:lim>${nonEmpty(writeNode(node.below, false))}</m:lim></m:limLow>"
                    if (node.above != null) cur = "<m:limUpp><m:e>$cur</m:e><m:lim>${nonEmpty(writeNode(node.above, false))}</m:lim></m:limUpp>"
                    cur
                } else if (node.below != null && node.above != null) {
                    "<m:sSubSup><m:e>$e</m:e><m:sub>${nonEmpty(writeNode(node.below, false))}</m:sub><m:sup>${nonEmpty(writeNode(node.above, false))}</m:sup></m:sSubSup>"
                } else if (node.below != null) {
                    "<m:sSub><m:e>$e</m:e><m:sub>${nonEmpty(writeNode(node.below, false))}</m:sub></m:sSub>"
                } else if (node.above != null) {
                    "<m:sSup><m:e>$e</m:e><m:sup>${nonEmpty(writeNode(node.above, false))}</m:sup></m:sSup>"
                } else {
                    e
                }
            }
        }
        is MathNode.Fenced -> {
            val uniq = node.middles.toSet()
            if (uniq.size <= 1) {
                val sep = uniq.firstOrNull()?.let { "<m:sepChr m:val=\"${xmlSafe(it)}\"/>" }.orEmpty()
                val es = node.parts.joinToString("") { "<m:e>${nonEmpty(writeNode(it, false))}</m:e>" }
                "<m:d><m:dPr><m:begChr m:val=\"${xmlSafe(node.left)}\"/><m:endChr m:val=\"${xmlSafe(node.right)}\"/>$sep</m:dPr>$es</m:d>"
            } else {
                buildString {
                    if (node.left.isNotEmpty()) append(uprightRun(node.left))
                    for ((i, p) in node.parts.withIndex()) {
                        if (i > 0 && i - 1 < node.middles.size && node.middles[i - 1].isNotEmpty()) append(uprightRun(node.middles[i - 1]))
                        append(writeNode(p, false))
                    }
                    if (node.right.isNotEmpty()) append(uprightRun(node.right))
                }
            }
        }
        is MathNode.Sized -> uprightRun(node.text)
        is MathNode.Accent -> {
            val e = nonEmpty(writeNode(node.base, false))
            if (node.mark in setOf("‾", "\u0304", "\u0305", "_", "\u0332")) {
                "<m:bar><m:barPr><m:pos m:val=\"${if (node.isBelow) "bot" else "top"}\"/></m:barPr><m:e>$e</m:e></m:bar>"
            } else if (node.mark == "⏞" || node.mark == "⏟") {
                "<m:groupChr><m:groupChrPr><m:chr m:val=\"${xmlSafe(node.mark)}\"/><m:pos m:val=\"${if (node.isBelow) "bot" else "top"}\"/></m:groupChrPr><m:e>$e</m:e></m:groupChr>"
            } else {
                "<m:acc><m:accPr><m:chr m:val=\"${xmlSafe(node.mark)}\"/></m:accPr><m:e>$e</m:e></m:acc>"
            }
        }
        is MathNode.Arrow -> {
            val baseArrow = "<m:groupChr><m:groupChrPr><m:chr m:val=\"${xmlSafe(node.mark)}\"/><m:pos m:val=\"top\"/></m:groupChrPr><m:e>${nonEmpty(writeNode(node.above, false))}</m:e></m:groupChr>"
            if (node.below != null) "<m:limLow><m:e>$baseArrow</m:e><m:lim>${nonEmpty(writeNode(node.below, false))}</m:lim></m:limLow>" else baseArrow
        }
        is MathNode.Grid -> {
            val colCount = node.rows.maxOfOrNull { it.size } ?: 0
            if (node.rows.isEmpty() || colCount == 0) EMPTY_RUN
            else if (node.rows.size > 256 || colCount > 64) throw OmmlFailure()
            else if (node.isDisplay && colCount <= 2 && node.rows.size <= 64) {
                val es = node.rows.joinToString("") { r ->
                    val line = r.withIndex().joinToString("") { (ci, cell) -> (if (ci > 0) uprightRun("&") else "") + writeNode(cell, false) }
                    "<m:e>${nonEmpty(line)}</m:e>"
                }
                "<m:eqArr>$es</m:eqArr>"
            } else {
                val mrs = node.rows.joinToString("") { r ->
                    val cells = (0 until colCount).joinToString("") { c -> "<m:e>${nonEmpty(if (c < r.size) writeNode(r[c], false) else "")}</m:e>" }
                    "<m:mr>$cells</m:mr>"
                }
                "<m:m><m:mPr><m:plcHide m:val=\"1\"/><m:mcs><m:mc><m:mcPr><m:count m:val=\"$colCount\"/><m:mcJc m:val=\"center\"/></m:mcPr></m:mc></m:mcs></m:mPr>$mrs</m:m>"
            }
        }
        is MathNode.Styled -> writeNode(node.inside, isDisplay)
        is MathNode.Roled -> writeNode(node.inside, isDisplay)
        is MathNode.Phantom -> "<m:phant><m:phantPr><m:show m:val=\"0\"/></m:phantPr><m:e>${nonEmpty(writeNode(node.inside, false))}</m:e></m:phant>"
        is MathNode.Boxed -> "<m:borderBox><m:e>${nonEmpty(writeNode(node.inside, false))}</m:e></m:borderBox>"
        is MathNode.Cancelled -> "<m:borderBox><m:borderBoxPr><m:hideTop m:val=\"1\"/><m:hideBot m:val=\"1\"/><m:hideLeft m:val=\"1\"/><m:hideRight m:val=\"1\"/><m:strikeBLTR m:val=\"1\"/></m:borderBoxPr><m:e>${nonEmpty(writeNode(node.inside, false))}</m:e></m:borderBox>"
    }

    private fun writeRow(list: List<MathNode>, isDisplay: Boolean): String {
        val sb = StringBuilder()
        var i = 0
        while (i < list.size) {
            val cur = list[i]
            val narySym = extractNarySymbol(cur)
            if (narySym != null) {
                val op = list.getOrNull(i + 1)
                sb.append(writeNary(narySym, null, null, op, isDisplay))
                i += if (op != null) 2 else 1
                continue
            }
            if (cur is MathNode.Scripts) {
                val baseNary = extractNarySymbol(cur.base)
                if (baseNary != null) {
                    val op = list.getOrNull(i + 1)
                    sb.append(writeNary(baseNary, cur.below, cur.above, op, isDisplay))
                    i += if (op != null) 2 else 1
                    continue
                }
            }
            if (cur is MathNode.Name && i + 1 < list.size) {
                sb.append("<m:func><m:fName>${uprightRun(cur.text)}</m:fName><m:e>${nonEmpty(writeNode(list[i + 1], false))}</m:e></m:func>")
                i += 2
                continue
            }
            sb.append(writeNode(cur, isDisplay))
            i++
        }
        return sb.toString()
    }

    private fun extractNarySymbol(node: MathNode): String? {
        if (node is MathNode.Sign) {
            val plain = MathGlyphNormalizer.plainString(node.text)
            if (plain in naryChars) return plain
        }
        return null
    }

    private fun writeNary(chr: String, below: MathNode?, above: MathNode?, operand: MathNode?, isDisplay: Boolean): String {
        val limLoc = if (isDisplay && (chr == "∑" || chr == "∏" || chr == "∐")) "undOvr" else "subSup"
        val subHide = if (below == null) "1" else "0"
        val supHide = if (above == null) "1" else "0"
        val subXml = below?.let { nonEmpty(writeNode(it, false)) }.orEmpty()
        val supXml = above?.let { nonEmpty(writeNode(it, false)) }.orEmpty()
        val eXml = operand?.let { nonEmpty(writeNode(it, false)) } ?: EMPTY_RUN
        return "<m:nary><m:naryPr><m:chr m:val=\"${xmlSafe(chr)}\"/><m:limLoc m:val=\"$limLoc\"/><m:subHide m:val=\"$subHide\"/><m:supHide m:val=\"$supHide\"/></m:naryPr><m:sub>$subXml</m:sub><m:sup>$supXml</m:sup><m:e>$eXml</m:e></m:nary>"
    }

    internal fun xmlSafe(raw: String): String = buildString(raw.length) {
        var i = 0
        while (i < raw.length) {
            val cp = raw.codePointAt(i)
            i += Character.charCount(cp)
            if (cp <= 0x08 || cp == 0x0B || cp == 0x0C || cp in 0x0E..0x1F || cp == 0xFFFE || cp == 0xFFFF || cp in 0xD800..0xDFFF) continue
            when (cp) {
                '&'.code -> append("&amp;")
                '<'.code -> append("&lt;")
                '>'.code -> append("&gt;")
                '"'.code -> append("&quot;")
                '\''.code -> append("&apos;")
                else -> appendCodePoint(cp)
            }
        }
    }
}

// MARK: - 发布排版写出器（公众号四套浅色样式、知乎语义 HTML、掘金/CSDN Markdown、小红书纯文字）

enum class WeChatTheme(val wireName: String, val displayName: String) {
    WARM_MAGAZINE("warm_magazine", "暖橘·杂志"),
    CLEAN_TECH("clean_tech", "清爽·科技"),
    CLASSIC_INK("classic_ink", "墨色·经典"),
    MINIMAL_PROSE("minimal_prose", "极简·文章");

    companion object {
        fun fromWire(name: String): WeChatTheme? = entries.firstOrNull { it.wireName == name }
    }
}

data class WeChatImageAsset(val src: String, val pixelWidth: Int? = null)

data class WeChatRenderedArticle(
    val title: String,
    val html: String,
    val plainText: String,
    val characterCount: Int,
    val missingImages: List<String> = emptyList(),
)

data class XiaohongshuRenderedPost(val title: String, val text: String, val wordCount: Int)

object PublishTreeWriter {
    internal val calloutLabels = mapOf(
        "note" to "备注", "info" to "信息", "todo" to "待办", "tip" to "提示", "important" to "重要", "success" to "成功",
        "question" to "问题", "warning" to "警告", "caution" to "注意", "failure" to "失败", "danger" to "危险",
        "bug" to "缺陷", "example" to "示例", "quote" to "引用", "abstract" to "摘要",
    )

    private data class ThemePalette(
        val accent: String, val bodyText: String, val headingText: String,
        val quoteBg: String, val quoteBorder: String,
        val codeBg: String, val codeText: String, val codeBorder: String,
        val inlineCodeBg: String, val inlineCodeText: String,
        val highlightBg: String, val tableHeadBg: String, val tableBorder: String,
        val ruleStyle: String,
        val kwColor: String, val strColor: String, val fnColor: String, val numColor: String, val cmtColor: String,
    ) {
        fun headingOpen(level: Int, theme: WeChatTheme): String {
            val safeLevel = level.coerceIn(2, 6)
            val size = when (safeLevel) { 2 -> 20; 3 -> 18; 4 -> 16; else -> 15 }
            return when {
                theme == WeChatTheme.WARM_MAGAZINE && safeLevel == 2 ->
                    "<h2 style=\"margin:32px 0 16px;padding-bottom:8px;border-bottom:2px solid $accent;font-size:${size}px;line-height:1.4;font-weight:bold;color:$headingText;\">"
                theme == WeChatTheme.CLEAN_TECH && safeLevel == 2 ->
                    "<h2 style=\"margin:30px 0 14px;padding-left:10px;border-left:4px solid $accent;font-size:${size}px;line-height:1.4;font-weight:bold;color:$headingText;\">"
                theme == WeChatTheme.CLASSIC_INK && safeLevel == 2 ->
                    "<h2 style=\"margin:32px 0 16px;padding:4px 0;border-top:1px solid $accent;border-bottom:1px solid $accent;font-size:${size}px;line-height:1.45;font-weight:bold;color:$headingText;text-align:center;\">"
                theme == WeChatTheme.MINIMAL_PROSE && safeLevel == 2 ->
                    "<h2 style=\"margin:28px 0 12px;font-size:${size}px;line-height:1.45;font-weight:bold;color:$headingText;letter-spacing:0.5px;\">"
                else ->
                    "<h$safeLevel style=\"margin:22px 0 10px;font-size:${size}px;line-height:1.45;font-weight:bold;color:$headingText;\">"
            }
        }

        companion object {
            fun of(theme: WeChatTheme): ThemePalette = when (theme) {
                WeChatTheme.WARM_MAGAZINE -> ThemePalette(
                    "#d95f2a", "#2c2a29", "#1f1d1b", "#fdf6f0", "4px solid #d95f2a",
                    "#262320", "#f6f2ed", "none", "#f9ece3", "#b84718",
                    "#ffe8b3", "#faf1ea", "#e6d8ce", "border:0;border-top:2px dashed #e6c5b0;margin:28px auto;width:48%;",
                    "#ff9e64", "#9ece6a", "#7dcfff", "#e0af68", "#9aa5ce",
                )
                WeChatTheme.CLEAN_TECH -> ThemePalette(
                    "#0a84ff", "#24292f", "#0f172a", "#f0f7ff", "3px solid #0a84ff",
                    "#0d1117", "#e6edf3", "1px solid #30363d", "#eff4f9", "#0969da",
                    "#fff3a3", "#f4f8fc", "#d0d7de", "border:0;border-top:1px solid #d0d7de;margin:24px 0;",
                    "#ff7b72", "#a5d6ff", "#79c0ff", "#ffa657", "#8b949e",
                )
                WeChatTheme.CLASSIC_INK -> ThemePalette(
                    "#1d1d1f", "#2b2b2b", "#111111", "#f7f6f2", "3px double #1d1d1f",
                    "#f4f3ef", "#1f2328", "1px solid #d8d5cd", "#efede7", "#1d1d1f",
                    "#f5e6a8", "#f2f0ea", "#c9c5bc", "border:0;border-top:1px solid #1d1d1f;margin:28px auto;width:32%;",
                    "#9a3412", "#166534", "#1e40af", "#92400e", "#6b7280",
                )
                WeChatTheme.MINIMAL_PROSE -> ThemePalette(
                    "#4b5563", "#374151", "#111827", "#f9fafb", "2px solid #9ca3af",
                    "#f8fafc", "#1e293b", "1px solid #e2e8f0", "#f1f5f9", "#334155",
                    "#fef08a", "#f8fafc", "#e2e8f0", "border:0;border-top:1px solid #e5e7eb;margin:24px 0;",
                    "#0f766e", "#15803d", "#0369a1", "#b45309", "#64748b",
                )
            }
        }
    }

    fun renderWeChat(
        markdown: String,
        fallbackTitle: String = "",
        theme: WeChatTheme = WeChatTheme.WARM_MAGAZINE,
        imageResolver: (String) -> WeChatImageAsset? = { null },
        diagramResolver: (String) -> WeChatImageAsset? = { null },
    ): WeChatRenderedArticle {
        val doc = Document(markdown)
        val analysis = analyze(markdown)
        val title = (analysis.title ?: fallbackTitle).trim()
        val palette = ThemePalette.of(theme)
        val pen = WeChatPen(doc, theme, palette, imageResolver, diagramResolver)
        val html = pen.write()
        val plain = renderXiaohongshu(markdown, title).text
        return WeChatRenderedArticle(title, html, plain, html.length, pen.missingImages)
    }

    private class WeChatPen(
        private val doc: Document,
        private val theme: WeChatTheme,
        private val palette: ThemePalette,
        private val imageResolver: (String) -> WeChatImageAsset?,
        private val diagramResolver: (String) -> WeChatImageAsset?,
    ) {
        private var chunk = Chunk()
        private var text = Units("")
        private var skippedH1 = false
        private val extLinks = ArrayList<Pair<String, String>>()
        private val extIndexByUrl = HashMap<String, Int>()
        private val footnoteOrder = ArrayList<Triple<String, Int, Int>>()
        private val footnoteMap = HashMap<String, Int>()
        val missingImages = ArrayList<String>()

        private fun enter(idx: Int) {
            chunk = doc.chunks[idx]
            text = doc.text.part(doc.starts[idx], chunk.length)
        }

        private fun words(node: Node): String = chunk.words(node, text).string()

        fun write(): String {
            val body = StringBuilder()
            for (cIdx in doc.chunks.indices) {
                enter(cIdx)
                body.append(renderBlocks(0, chunk.nodes.size, 0))
            }
            if (footnoteOrder.isNotEmpty()) {
                body.append("<p style=\"margin:24px 0 8px;font-size:14px;font-weight:bold;color:${palette.headingText};\">注释</p>")
                var idx = 0
                while (idx < footnoteOrder.size) {
                    val (_, cIdx, nIdx) = footnoteOrder[idx]
                    enter(cIdx)
                    val stop = chunk.nodes[nIdx].stop
                    val inner = StringBuilder()
                    var at = nIdx + 1
                    while (at < stop) {
                        val sn = chunk.nodes[at]
                        if (sn.kind == Kind.PARAGRAPH) inner.append(renderInlines(at + 1, sn.stop))
                        at = max(at + 1, sn.stop)
                    }
                    body.append("<p style=\"margin:4px 0;font-size:13px;line-height:1.6;color:#6b7280;\">[${idx + 1}] $inner</p>")
                    idx++
                }
            }
            if (extLinks.isNotEmpty()) {
                body.append("<p style=\"margin:24px 0 8px;font-size:14px;font-weight:bold;color:${palette.headingText};\">引用链接</p>")
                for ((i, link) in extLinks.withIndex()) {
                    val labelPart = if (link.first.isEmpty()) "" else "${link.first.webSafe}："
                    body.append("<p style=\"margin:2px 0;font-size:13px;line-height:1.6;color:#6b7280;word-break:break-all;\">[${i + 1}] $labelPart${link.second.webSafe}</p>")
                }
            }
            val guardP = "<p style=\"font-size:0;line-height:0;margin:0;\">&nbsp;</p>"
            return "<section style=\"font-size:16px;line-height:1.75;color:${palette.bodyText};text-align:left;\">$guardP$body$guardP</section>"
        }

        private fun renderBlocks(from: Int, to: Int, listDepth: Int): String {
            val out = StringBuilder()
            var at = from
            val leftMargin = if (listDepth > 0) "margin-left:${listDepth * 20}px;" else ""
            while (at < to) {
                val node = chunk.nodes[at]
                val stop = node.stop
                when (node.kind) {
                    Kind.HEADING -> {
                        val lv = node.detail
                        if (lv == 1 && !skippedH1) {
                            skippedH1 = true
                            at = stop
                            continue
                        }
                        val safeLv = max(2, lv).coerceAtMost(6)
                        out.append(palette.headingOpen(safeLv, theme)).append(renderInlines(at + 1, stop)).append("</h$safeLv>")
                        at = stop
                    }
                    Kind.PARAGRAPH -> {
                        if (chunk.isFormula(at)) {
                            out.append(FormulaSvgWriter.render(words(chunk.nodes[at + 1]), isDisplay = true))
                        } else {
                            val inner = renderInlines(at + 1, stop)
                            if (inner.isNotEmpty()) out.append("<p style=\"margin:0 0 16px;${leftMargin}line-height:1.75;\">$inner</p>")
                        }
                        at = stop
                    }
                    Kind.LIST -> {
                        out.append(renderList(at, listDepth + 1))
                        at = stop
                    }
                    Kind.QUOTE -> {
                        val inner = renderBlocks(at + 1, stop, 0)
                        out.append("<section style=\"margin:16px 0;${leftMargin}padding:10px 14px;border-left:${palette.quoteBorder};background:${palette.quoteBg};color:${palette.bodyText};\">$inner</section>")
                        at = stop
                    }
                    Kind.CALLOUT -> {
                        val kindName = chunk.names[node.from]
                        var bodyStart = at + 1
                        val titleHtml = if (bodyStart < stop && chunk.nodes[bodyStart].kind == Kind.CALLOUT_TITLE) {
                            val ts = chunk.nodes[bodyStart].stop
                            renderInlines(bodyStart + 1, ts).also { bodyStart = ts }
                        } else {
                            (calloutLabels[kindName] ?: kindName).webSafe
                        }
                        val bodyHtml = renderBlocks(bodyStart, stop, 0)
                        out.append("<section style=\"margin:16px 0;${leftMargin}padding:12px 14px;border-left:${palette.quoteBorder};background:${palette.quoteBg};border-radius:6px;\"><p style=\"margin:0 0 6px;font-weight:bold;color:${palette.accent};\">$titleHtml</p>$bodyHtml</section>")
                        at = stop
                    }
                    Kind.CODE, Kind.INDENTED -> {
                        val lang = if (node.kind == Kind.CODE) WebPage.fence(node, text).first else ""
                        out.append(renderCodeBlock(chunk.words(node, text), lang, leftMargin))
                        at = stop
                    }
                    Kind.DIAGRAM -> {
                        val src = words(node)
                        val img = diagramResolver(src)
                        if (img != null) {
                            val wAttr = img.pixelWidth?.let { " data-w=\"$it\"" }.orEmpty()
                            out.append("<p style=\"margin:16px 0;${leftMargin}text-align:center;\"><img src=\"${img.src.webSafe}\"$wAttr style=\"max-width:100%;display:block;margin:0 auto;\" alt=\"流程图\"/></p>")
                        } else {
                            out.append(renderCodeBlock(chunk.words(node, text), "", leftMargin))
                        }
                        at = stop
                    }
                    Kind.MATH -> {
                        out.append(FormulaSvgWriter.render(words(node), isDisplay = true))
                        at = stop
                    }
                    Kind.TABLE -> {
                        out.append(renderTable(at, leftMargin))
                        at = stop
                    }
                    Kind.RULE -> {
                        out.append("<hr style=\"${palette.ruleStyle}\"/>")
                        at = max(at + 1, stop)
                    }
                    else -> at = max(at + 1, stop)
                }
            }
            return out.toString()
        }

        private fun renderList(listIdx: Int, depth: Int): String {
            val listNode = chunk.nodes[listIdx]
            var dEnd = listNode.start
            while (dEnd < text.count && text[dEnd].isAsciiDigit) dEnd++
            val startNum = text.string(listNode.start, dEnd).toIntOrNull()
            var counter = startNum ?: 1
            val out = StringBuilder()

            var itemIdx = listIdx + 1
            while (itemIdx < listNode.stop) {
                val itemNode = chunk.nodes[itemIdx]
                val itemStop = itemNode.stop
                val (bullet, indent) = when (itemNode.kind) {
                    Kind.TASK -> (if (itemNode.isOn) "☑ " else "☐ ") to 20
                    Kind.ITEM -> if (startNum != null) "${counter++}. " to 20 else (when (depth) { 1 -> "• "; 2 -> "◦ "; else -> "▪ " }) to 14
                    else -> { itemIdx = max(itemIdx + 1, itemStop); continue }
                }
                val padLeft = depth * 20
                var child = itemIdx + 1
                var emittedFirst = false
                while (child < itemStop) {
                    val cNode = chunk.nodes[child]
                    val cStop = cNode.stop
                    if (cNode.kind == Kind.PARAGRAPH && !chunk.isFormula(child)) {
                        val inner = renderInlines(child + 1, cStop)
                        if (!emittedFirst) {
                            out.append("<p style=\"margin:4px 0;padding-left:${padLeft}px;text-indent:-${indent}px;line-height:1.75;\"><span style=\"color:${palette.accent};\">$bullet</span>$inner</p>")
                            emittedFirst = true
                        } else {
                            out.append("<p style=\"margin:4px 0;padding-left:${padLeft}px;line-height:1.75;\">$inner</p>")
                        }
                    } else {
                        if (!emittedFirst) {
                            out.append("<p style=\"margin:4px 0;padding-left:${padLeft}px;text-indent:-${indent}px;line-height:1.75;\"><span style=\"color:${palette.accent};\">$bullet</span></p>")
                            emittedFirst = true
                        }
                        out.append(renderBlocks(child, cStop, depth))
                    }
                    child = cStop
                }
                itemIdx = itemStop
            }
            return out.toString()
        }

        private fun renderCodeBlock(source: Units, lang: String, leftMargin: String): String {
            val borderCss = if (palette.codeBorder == "none") "" else "border:${palette.codeBorder};"
            val colored = StringBuilder()
            var pos = 0
            for (tok in CodeLanguage.named(lang)?.tokens(source).orEmpty()) {
                colored.append(formatCodeSegment(source.string(pos, tok.range.start)))
                val color = when (tok.ink) {
                    CodeInk.KEYWORD -> palette.kwColor
                    CodeInk.STRING -> palette.strColor
                    CodeInk.NAME -> palette.fnColor
                    CodeInk.NUMBER -> palette.numColor
                    CodeInk.COMMENT -> palette.cmtColor
                }
                colored.append("<span style=\"color:$color;\">${formatCodeSegment(source.string(tok.range))}</span>")
                pos = tok.range.end
            }
            colored.append(formatCodeSegment(source.string(pos)))
            var codeBody = colored.toString()
            if (codeBody.endsWith("<br/>")) codeBody = codeBody.dropLast(5)
            return "<pre style=\"margin:16px 0;${leftMargin}overflow-x:auto;padding:14px 16px;background:${palette.codeBg};color:${palette.codeText};${borderCss}border-radius:8px;\" data-ignore-width><code style=\"display:block;white-space:pre;font-family:Menlo,Consolas,monospace;font-size:14px;line-height:1.7;\">$codeBody</code></pre>"
        }

        private fun formatCodeSegment(seg: String): String = buildString {
            val expanded = seg.replace("\r\n", "\n").replace("\t", "    ")
            var atLineStart = false
            for (ch in expanded) {
                when (ch) {
                    '\n' -> { append("<br/>"); atLineStart = true }
                    ' ' -> append(if (atLineStart) "&nbsp;" else " ")
                    '&' -> { append("&amp;"); atLineStart = false }
                    '<' -> { append("&lt;"); atLineStart = false }
                    '>' -> { append("&gt;"); atLineStart = false }
                    '"' -> { append("&quot;"); atLineStart = false }
                    else -> { append(ch); atLineStart = false }
                }
            }
        }

        private fun renderTable(tableIdx: Int, leftMargin: String): String {
            val out = StringBuilder("<section style=\"margin:16px 0;${leftMargin}max-width:100%;overflow-x:auto;\" data-ignore-width><table style=\"width:100%;border-collapse:collapse;font-size:14px;\">")
            var inBody = false
            chunk.forChildren(tableIdx) { row ->
                val isHead = chunk.nodes[row].isOn
                if (isHead) out.append("<thead><tr>")
                else {
                    if (!inBody) { out.append("<tbody>"); inBody = true }
                    out.append("<tr>")
                }
                chunk.forChildren(row) { cell ->
                    val alignCss = when (PaintCell.Align.entries[chunk.nodes[cell].detail]) {
                        PaintCell.Align.CENTER -> "text-align:center;"
                        PaintCell.Align.END -> "text-align:right;"
                        PaintCell.Align.START -> "text-align:left;"
                    }
                    val inner = renderInlines(cell + 1, chunk.nodes[cell].stop)
                    if (isHead) {
                        out.append("<th style=\"border:1px solid ${palette.tableBorder};padding:8px 10px;background:${palette.tableHeadBg};font-weight:bold;$alignCss\">$inner</th>")
                    } else {
                        out.append("<td style=\"border:1px solid ${palette.tableBorder};padding:8px 10px;$alignCss\">$inner</td>")
                    }
                }
                out.append(if (isHead) "</tr></thead>" else "</tr>")
            }
            if (inBody) out.append("</tbody>")
            out.append("</table></section>")
            return out.toString()
        }

        private fun renderInlines(from: Int, to: Int): String {
            val out = StringBuilder()
            var at = from
            while (at < to) {
                val node = chunk.nodes[at]
                val stop = node.stop
                when (node.kind) {
                    Kind.TEXT, Kind.ESCAPE -> { out.append(words(node).webSafe); at++ }
                    Kind.SOFT_BREAK -> { if (!joins(at)) out.append(' '); at++ }
                    Kind.HARD_BREAK -> { out.append("<br/>"); at++ }
                    Kind.CODE_SPAN -> {
                        out.append("<code style=\"padding:2px 5px;border-radius:4px;background:${palette.inlineCodeBg};color:${palette.inlineCodeText};font-family:Menlo,Consolas,monospace;font-size:14px;\">${words(node).webSafe}</code>")
                        at++
                    }
                    Kind.MATH_SPAN -> { out.append(FormulaSvgWriter.render(words(node), node.isOn)); at++ }
                    Kind.STRONG -> { out.append("<strong style=\"font-weight:bold;color:${palette.headingText};\">${renderInlines(at + 1, stop)}</strong>"); at = stop }
                    Kind.EMPHASIS -> { out.append("<em style=\"font-style:italic;\">${renderInlines(at + 1, stop)}</em>"); at = stop }
                    Kind.STRIKE -> { out.append("<del style=\"color:#8a8a8a;\">${renderInlines(at + 1, stop)}</del>"); at = stop }
                    Kind.HIGHLIGHT -> { out.append("<span style=\"background:${palette.highlightBg};padding:1px 3px;border-radius:3px;\">${renderInlines(at + 1, stop)}</span>"); at = stop }
                    Kind.LINK -> { out.append(renderWeChatLink(at, stop, node)); at = stop }
                    Kind.FOOTNOTE_MARK -> {
                        val num = registerFootnote(chunk.names[node.from])
                        if (num > 0) out.append("<sup style=\"font-size:12px;color:${palette.accent};\">[$num]</sup>")
                        at++
                    }
                    else -> at = max(at + 1, stop)
                }
            }
            return out.toString()
        }

        private fun renderWeChatLink(at: Int, stop: Int, node: Node): String {
            val link = chunk.links[node.from]
            val picTarget = link.picture
            if (picTarget != null) {
                val lower = picTarget.lowercase(Locale.ROOT)
                if (lower.endsWith(".mp4") || lower.endsWith(".mov") || lower.endsWith(".mp3") || lower.endsWith(".m4a") || lower.endsWith(".wav")) {
                    return "（此处有媒体：${picTarget.substringAfterLast('/').webSafe}）"
                }
                val rawLabel = if (link.kind == Link.Kind.EMBED) link.label.orEmpty() else PlainText(chunk, text).string(at)
                val alt = rawLabel.substringBefore('|')
                val resolved = imageResolver(picTarget)
                return if (resolved != null && !resolved.src.startsWith("file:")) {
                    val wAttr = resolved.pixelWidth?.let { " data-w=\"$it\"" }.orEmpty()
                    "<img src=\"${resolved.src.webSafe}\"$wAttr style=\"max-width:100%;display:block;margin:12px auto;\" alt=\"${alt.webSafe}\"/>"
                } else if (link.target.isExternal && (picTarget.startsWith("http://") || picTarget.startsWith("https://"))) {
                    "<img src=\"${picTarget.webSafe}\" style=\"max-width:100%;display:block;margin:12px auto;\" alt=\"${alt.webSafe}\"/>"
                } else {
                    missingImages.add(picTarget)
                    "<span>（图片：${alt.ifEmpty { picTarget }.webSafe}）</span>"
                }
            }
            if (link.kind == Link.Kind.WIKI || link.kind == Link.Kind.EMBED) return link.shown.webSafe

            val innerHtml = renderInlines(at + 1, stop)
            val plainLabel = PlainText(chunk, text).string(at).trim()
            if (!link.target.isExternal) return innerHtml
            val url = link.target.url.trim()
            val lowerUrl = url.lowercase(Locale.ROOT)
            if (lowerUrl.startsWith("https://mp.weixin.qq.com/") || lowerUrl.startsWith("http://mp.weixin.qq.com/")) {
                return "<a href=\"${url.webSafe}\" style=\"color:${palette.accent};text-decoration:underline;\">$innerHtml</a>"
            }
            if (!lowerUrl.startsWith("http://") && !lowerUrl.startsWith("https://")) return innerHtml
            if (plainLabel == url) return url.webSafe
            val num = extIndexByUrl.getOrPut(url) {
                extLinks.add(plainLabel to url)
                extLinks.size
            }
            return "<span style=\"color:${palette.accent};\">$innerHtml</span><sup style=\"font-size:12px;color:#8a8a8a;\">[$num]</sup>"
        }

        private fun registerFootnote(rawName: String): Int {
            val folded = foldName(rawName)
            footnoteMap[folded]?.let { return it }
            for ((cIdx, ch) in doc.chunks.withIndex()) {
                if (ch.notes.any { foldName(it) == folded }) {
                    val nIdx = ch.nodes.indexOfFirst { it.kind == Kind.FOOTNOTE && foldName(ch.names[it.from]) == folded }
                    if (nIdx >= 0) {
                        footnoteOrder.add(Triple(folded, cIdx, nIdx))
                        val num = footnoteOrder.size
                        footnoteMap[folded] = num
                        return num
                    }
                }
            }
            return 0
        }

        private fun joins(at: Int): Boolean {
            if (at <= 0 || at + 1 >= chunk.nodes.size) return false
            if (chunk.nodes[at - 1].kind != Kind.TEXT || chunk.nodes[at + 1].kind != Kind.TEXT) return false
            val l = words(chunk.nodes[at - 1]).let { if (it.isEmpty()) return false else it.codePointBefore(it.length) }
            val r = words(chunk.nodes[at + 1]).let { if (it.isEmpty()) return false else it.codePointAt(0) }
            return joinsWithoutSpace(l) && joinsWithoutSpace(r)
        }
    }

    // 2. 知乎干净语义 HTML

    fun renderZhihuHtml(markdown: String, imageUrlResolver: (String) -> String? = { null }): String {
        val doc = Document(markdown)
        val out = StringBuilder()
        var skippedFirstH1 = false

        for (cIdx in doc.chunks.indices) {
            val chunk = doc.chunks[cIdx]
            val text = doc.text.part(doc.starts[cIdx], chunk.length)
            fun words(n: Node) = chunk.words(n, text).string()

            fun walkInlines(from: Int, to: Int): String = buildString {
                var at = from
                while (at < to) {
                    val n = chunk.nodes[at]
                    val stop = n.stop
                    when (n.kind) {
                        Kind.TEXT, Kind.ESCAPE -> { append(words(n).webSafe); at++ }
                        Kind.SOFT_BREAK -> { append(' '); at++ }
                        Kind.HARD_BREAK -> { append("<br>"); at++ }
                        Kind.CODE_SPAN -> { append("<code>${words(n).webSafe}</code>"); at++ }
                        Kind.MATH_SPAN -> {
                            val tex = words(n).trim()
                            val alt = if (n.isOn) "$tex\\\\" else tex
                            append("<img class=\"Formula-image\" data-eeimg=\"true\" src=\"\" alt=\"${alt.webSafe}\">")
                            at++
                        }
                        Kind.STRONG -> { append("<strong>${walkInlines(at + 1, stop)}</strong>"); at = stop }
                        Kind.EMPHASIS -> { append("<em>${walkInlines(at + 1, stop)}</em>"); at = stop }
                        Kind.STRIKE -> { append("<del>${walkInlines(at + 1, stop)}</del>"); at = stop }
                        Kind.HIGHLIGHT -> { append("<strong>${walkInlines(at + 1, stop)}</strong>"); at = stop }
                        Kind.LINK -> {
                            val ln = chunk.links[n.from]
                            val pic = ln.picture
                            if (pic != null) {
                                val alt = if (ln.kind == Link.Kind.EMBED) ln.label.orEmpty() else PlainText(chunk, text).string(at)
                                val src = imageUrlResolver(pic) ?: if (ln.target.isExternal) pic else ""
                                if (src.isNotEmpty()) {
                                    append("<figure><img src=\"${src.webSafe}\" alt=\"${alt.webSafe}\">${if (alt.isEmpty()) "" else "<figcaption>${alt.webSafe}</figcaption>"}</figure>")
                                }
                            } else if (ln.kind == Link.Kind.WIKI || ln.kind == Link.Kind.EMBED) {
                                append(ln.shown.webSafe)
                            } else if (ln.target.isExternal) {
                                append("<a href=\"${ln.target.url.webSafe}\">${walkInlines(at + 1, stop)}</a>")
                            } else {
                                append(walkInlines(at + 1, stop))
                            }
                            at = stop
                        }
                        else -> at = max(at + 1, stop)
                    }
                }
            }

            fun walkBlocks(from: Int, to: Int): String = buildString {
                var at = from
                while (at < to) {
                    val n = chunk.nodes[at]
                    val stop = n.stop
                    when (n.kind) {
                        Kind.HEADING -> {
                            if (n.detail == 1 && !skippedFirstH1) { skippedFirstH1 = true; at = stop; continue }
                            val tag = if (n.detail <= 2) "h2" else "h3"
                            append("<$tag>${walkInlines(at + 1, stop)}</$tag>\n")
                            at = stop
                        }
                        Kind.PARAGRAPH -> {
                            if (chunk.isFormula(at)) {
                                val tex = words(chunk.nodes[at + 1]).trim()
                                append("<p><img class=\"Formula-image\" data-eeimg=\"true\" src=\"\" alt=\"${"$tex\\\\".webSafe}\"></p>\n")
                            } else {
                                val inner = walkInlines(at + 1, stop)
                                if (inner.isNotEmpty()) append("<p>$inner</p>\n")
                            }
                            at = stop
                        }
                        Kind.LIST -> {
                            var d = n.start
                            while (d < text.count && text[d].isAsciiDigit) d++
                            val tag = if (d > n.start) "ol" else "ul"
                            append("<$tag>\n")
                            var item = at + 1
                            while (item < stop) {
                                val iNode = chunk.nodes[item]
                                val iStop = iNode.stop
                                val pfx = if (iNode.kind == Kind.TASK) (if (iNode.isOn) "[x] " else "[ ] ") else ""
                                append("<li>$pfx")
                                var sub = item + 1
                                while (sub < iStop) {
                                    val sn = chunk.nodes[sub]
                                    if (sn.kind == Kind.PARAGRAPH && !chunk.isFormula(sub)) append(walkInlines(sub + 1, sn.stop))
                                    else append(walkBlocks(sub, sn.stop))
                                    sub = sn.stop
                                }
                                append("</li>\n")
                                item = iStop
                            }
                            append("</$tag>\n")
                            at = stop
                        }
                        Kind.QUOTE, Kind.CALLOUT -> { append("<blockquote>${walkBlocks(at + 1, stop)}</blockquote>\n"); at = stop }
                        Kind.CODE, Kind.INDENTED -> {
                            val lang = if (n.kind == Kind.CODE) WebPage.fence(n, text).first else ""
                            val langAttr = if (lang.isEmpty()) "" else " lang=\"${lang.webSafe}\""
                            append("<pre$langAttr><code>${words(n).webSafe}</code></pre>\n")
                            at = stop
                        }
                        Kind.MATH -> {
                            val tex = words(n).trim()
                            append("<p><img class=\"Formula-image\" data-eeimg=\"true\" src=\"\" alt=\"${"$tex\\\\".webSafe}\"></p>\n")
                            at = stop
                        }
                        Kind.TABLE -> {
                            append("<table><tbody>\n")
                            chunk.forChildren(at) { r ->
                                val isHead = chunk.nodes[r].isOn
                                append("<tr>")
                                chunk.forChildren(r) { c ->
                                    val ct = if (isHead) "th" else "td"
                                    append("<$ct>${walkInlines(c + 1, chunk.nodes[c].stop)}</$ct>")
                                }
                                append("</tr>\n")
                            }
                            append("</tbody></table>\n")
                            at = stop
                        }
                        Kind.RULE -> { append("<hr>\n"); at = max(at + 1, stop) }
                        else -> at = max(at + 1, stop)
                    }
                }
            }
            out.append(walkBlocks(0, chunk.nodes.size))
        }
        return out.toString()
    }

    // 3. 掘金 / CSDN 干净标准 Markdown

    fun renderStandardMarkdown(markdown: String, imageUrlResolver: (String) -> String? = { null }): String {
        val lines = markdown.replace("\r\n", "\n").split('\n').toMutableList()
        if (lines.firstOrNull() == "---") {
            val endIdx = lines.drop(1).indexOf("---")
            if (endIdx >= 0) repeat(endIdx + 2) { lines.removeAt(0) }
        }
        val cleaned = ArrayList<String>()
        var inCred = false
        var credFence = ""
        for (line in lines) {
            val t = line.trim()
            if (!inCred) {
                if ((t.startsWith("```") || t.startsWith("~~~")) &&
                    t.dropWhile { it == '`' || it == '~' }.trim().lowercase(Locale.ROOT).startsWith("credential")
                ) {
                    inCred = true
                    credFence = t.takeWhile { it == '`' || it == '~' }
                    continue
                }
                if (t.startsWith("%%") && t.endsWith("%%") && t.length >= 4) continue
                if (t.startsWith("> [!") && t.contains(']')) {
                    val close = t.indexOf(']')
                    val rest = t.substring(close + 1).trim()
                    val kind = t.substring(4, close).lowercase(Locale.ROOT)
                    val label = rest.ifEmpty { calloutLabels[kind] ?: kind }
                    cleaned.add("> **$label**")
                    continue
                }
                cleaned.add(rewriteMarkdownLine(line, imageUrlResolver))
            } else if (t.startsWith(credFence) && t.dropWhile { it == credFence.first() }.trim().isEmpty()) {
                inCred = false
            }
        }
        return cleaned.joinToString("\n").trim() + "\n"
    }

    private fun rewriteMarkdownLine(line: String, imageUrlResolver: (String) -> String?): String {
        var res = line
        while (true) {
            val start = res.indexOf("[[")
            if (start < 0) break
            val isEmbed = start > 0 && res[start - 1] == '!'
            val end = res.indexOf("]]", start + 2)
            if (end < 0) break
            val inner = res.substring(start + 2, end)
            val parts = inner.split('|', limit = 2)
            val target = parts[0]
            val display = if (parts.size > 1) parts[1] else target.substringBefore('#')
            val replaceStart = if (isEmbed) start - 1 else start
            val url = if (isEmbed) imageUrlResolver(target) else null
            val rep = if (url != null) "![$display]($url)" else display
            res = res.substring(0, replaceStart) + rep + res.substring(end + 2)
        }
        val bang = res.indexOf("![")
        if (bang >= 0) {
            val mid = res.indexOf("](", bang + 2)
            val close = if (mid >= 0) res.indexOf(')', mid + 2) else -1
            if (mid >= 0 && close >= 0) {
                val target = res.substring(mid + 2, close)
                val mapped = imageUrlResolver(target)
                if (mapped != null) res = res.substring(0, mid + 2) + mapped + res.substring(close)
            }
        }
        return res
    }

    // 4. 小红书纯文字

    fun renderXiaohongshu(markdown: String, fallbackTitle: String = ""): XiaohongshuRenderedPost {
        val analysis = analyze(markdown)
        val title = (analysis.title ?: fallbackTitle).trim()
        val paragraphs = ArrayList<String>()
        var skippedTitle = false
        for (block in analysis.blocks) {
            if (block.kind == Block.Kind.CREDENTIAL) continue
            val t = block.text.trim()
            if (t.isEmpty()) continue
            when (block.kind) {
                Block.Kind.HEADING -> {
                    if (!skippedTitle && t == title) { skippedTitle = true; continue }
                    paragraphs.add("【$t】")
                }
                Block.Kind.LIST_ITEM -> paragraphs.add("• $t")
                Block.Kind.QUOTE, Block.Kind.CALLOUT -> paragraphs.add("「$t」")
                else -> paragraphs.add(t)
            }
        }
        val body = paragraphs.joinToString("\n\n")
        val count = body.count { !it.isWhitespace() }
        return XiaohongshuRenderedPost(title, body, count)
    }
}

// MARK: - Word (.docx) 严格 XSD 顺序 OOXML 部件写出器

data class DocxImageSlot(val rId: String, val mediaFileName: String, val targetPath: String, val cxEmu: Int, val cyEmu: Int)

data class DocxPackageDraft(val xmlParts: Map<String, String>, val images: List<DocxImageSlot>, val warnings: List<String>)

object DocxXmlWriter {
    fun write(
        markdown: String,
        title: String = "未命名",
        author: String = "Markio",
        createdIso: String = "2026-12-24T00:00:00Z",
        modifiedIso: String = "2026-12-24T00:00:00Z",
        imageSizer: (String) -> Triple<String, Int, Int>? = { null },
    ): DocxPackageDraft {
        val doc = Document(markdown)
        val analysis = analyze(markdown)
        val docTitle = (analysis.title ?: title).trim()
        val pen = DocxPen(doc, imageSizer)
        val bodyXml = pen.writeBody()
        val hasFootnotes = pen.footnotesXmlList.isNotEmpty()

        val parts = LinkedHashMap<String, String>()
        parts["[Content_Types].xml"] = buildContentTypes(hasFootnotes, pen.images.map { it.mediaFileName.substringAfterLast('.', "png") }.toSet())
        parts["_rels/.rels"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/></Relationships>"
        parts["docProps/core.xml"] = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><dcterms:created xsi:type=\"dcterms:W3CDTF\">${FormulaOmmlWriter.xmlSafe(createdIso)}</dcterms:created><dc:creator>${FormulaOmmlWriter.xmlSafe(author)}</dc:creator><dc:language>zh-CN</dc:language><dcterms:modified xsi:type=\"dcterms:W3CDTF\">${FormulaOmmlWriter.xmlSafe(modifiedIso)}</dcterms:modified><dc:title>${FormulaOmmlWriter.xmlSafe(docTitle)}</dc:title></cp:coreProperties>"
        parts["word/styles.xml"] = STYLES_XML
        parts["word/numbering.xml"] = buildNumberingXml(pen.orderedListStarts)
        parts["word/settings.xml"] = buildSettingsXml(hasFootnotes)
        parts["word/footer1.xml"] = FOOTER_XML
        parts["word/_rels/document.xml.rels"] = pen.buildDocumentRels(hasFootnotes)
        if (hasFootnotes) {
            parts["word/footnotes.xml"] = pen.buildFootnotesXml()
            if (pen.footnoteHyperlinks.isNotEmpty()) parts["word/_rels/footnotes.xml.rels"] = pen.buildFootnoteRels()
        }
        parts["word/document.xml"] = bodyXml
        return DocxPackageDraft(parts, pen.images, pen.warnings)
    }

    private fun buildContentTypes(hasFootnotes: Boolean, imageExts: Set<String>): String {
        val sb = StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">")
        sb.append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>")
        sb.append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>")
        for (ext in (imageExts + "png").sorted()) {
            val mime = when (ext.lowercase(Locale.ROOT)) {
                "jpg", "jpeg" -> "image/jpeg"
                "gif" -> "image/gif"
                "svg" -> "image/svg+xml"
                else -> "image/png"
            }
            sb.append("<Default Extension=\"$ext\" ContentType=\"$mime\"/>")
        }
        sb.append("<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>")
        sb.append("<Override PartName=\"/word/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml\"/>")
        sb.append("<Override PartName=\"/word/numbering.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml\"/>")
        sb.append("<Override PartName=\"/word/settings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml\"/>")
        sb.append("<Override PartName=\"/word/footer1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml\"/>")
        if (hasFootnotes) sb.append("<Override PartName=\"/word/footnotes.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.footnotes+xml\"/>")
        sb.append("<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>")
        sb.append("</Types>")
        return sb.toString()
    }

    private fun buildSettingsXml(hasFootnotes: Boolean): String {
        val fnPr = if (hasFootnotes) "<w:footnotePr><w:footnote w:id=\"-1\"/><w:footnote w:id=\"0\"/></w:footnotePr>" else ""
        return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<w:settings xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"><w:zoom w:percent=\"100\"/><w:defaultTabStop w:val=\"420\"/><w:characterSpacingControl w:val=\"compressPunctuation\"/>$fnPr<w:compat><w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"15\"/></w:compat><m:mathPr><m:mathFont m:val=\"Cambria Math\"/><m:defJc m:val=\"centerGroup\"/><m:intLim m:val=\"subSup\"/><m:naryLim m:val=\"undOvr\"/></m:mathPr><w:themeFontLang w:val=\"en-US\" w:eastAsia=\"zh-CN\"/><w:decimalSymbol w:val=\".\"/><w:listSeparator w:val=\",\"/></w:settings>"
    }

    private const val FOOTER_XML = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<w:ftr xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:p><w:pPr><w:pStyle w:val=\"Footer\"/><w:jc w:val=\"center\"/></w:pPr><w:r><w:fldChar w:fldCharType=\"begin\"/></w:r><w:r><w:instrText xml:space=\"preserve\"> PAGE </w:instrText></w:r><w:r><w:fldChar w:fldCharType=\"separate\"/></w:r><w:r><w:t>1</w:t></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r></w:p></w:ftr>"

    private const val STYLES_XML = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" +
        "<w:styles xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\" w:eastAsia=\"宋体\" w:cs=\"Times New Roman\"/><w:sz w:val=\"22\"/><w:szCs w:val=\"22\"/><w:lang w:val=\"en-US\" w:eastAsia=\"zh-CN\" w:bidi=\"ar-SA\"/></w:rPr></w:rPrDefault><w:pPrDefault><w:pPr><w:spacing w:after=\"160\" w:line=\"360\" w:lineRule=\"auto\"/></w:pPr></w:pPrDefault></w:docDefaults>" +
        "<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/><w:qFormat/></w:style>" +
        "<w:style w:type=\"character\" w:default=\"1\" w:styleId=\"DefaultParagraphFont\"><w:name w:val=\"Default Paragraph Font\"/><w:uiPriority w:val=\"1\"/><w:semiHidden/></w:style>" +
        "<w:style w:type=\"table\" w:default=\"1\" w:styleId=\"TableNormal\"><w:name w:val=\"Normal Table\"/><w:uiPriority w:val=\"99\"/><w:semiHidden/><w:tblPr><w:tblInd w:w=\"0\" w:type=\"dxa\"/><w:tblCellMar><w:top w:w=\"0\" w:type=\"dxa\"/><w:left w:w=\"108\" w:type=\"dxa\"/><w:bottom w:w=\"0\" w:type=\"dxa\"/><w:right w:w=\"108\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr></w:style>" +
        "<w:style w:type=\"numbering\" w:default=\"1\" w:styleId=\"NoList\"><w:name w:val=\"No List\"/><w:uiPriority w:val=\"99\"/><w:semiHidden/></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"heading1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/><w:next w:val=\"Normal\"/><w:uiPriority w:val=\"9\"/><w:qFormat/><w:pPr><w:keepNext/><w:keepLines/><w:spacing w:before=\"360\" w:after=\"120\"/><w:outlineLvl w:val=\"0\"/></w:pPr><w:rPr><w:rFonts w:eastAsia=\"黑体\"/><w:b/><w:bCs/><w:sz w:val=\"36\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"heading2\"><w:name w:val=\"heading 2\"/><w:basedOn w:val=\"heading1\"/><w:next w:val=\"Normal\"/><w:uiPriority w:val=\"9\"/><w:qFormat/><w:pPr><w:outlineLvl w:val=\"1\"/></w:pPr><w:rPr><w:sz w:val=\"30\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"heading3\"><w:name w:val=\"heading 3\"/><w:basedOn w:val=\"heading1\"/><w:next w:val=\"Normal\"/><w:uiPriority w:val=\"9\"/><w:qFormat/><w:pPr><w:outlineLvl w:val=\"2\"/></w:pPr><w:rPr><w:sz w:val=\"26\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"heading4\"><w:name w:val=\"heading 4\"/><w:basedOn w:val=\"heading1\"/><w:next w:val=\"Normal\"/><w:uiPriority w:val=\"9\"/><w:qFormat/><w:pPr><w:outlineLvl w:val=\"3\"/></w:pPr><w:rPr><w:sz w:val=\"24\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"heading5\"><w:name w:val=\"heading 5\"/><w:basedOn w:val=\"heading1\"/><w:next w:val=\"Normal\"/><w:uiPriority w:val=\"9\"/><w:qFormat/><w:pPr><w:outlineLvl w:val=\"4\"/></w:pPr><w:rPr><w:sz w:val=\"22\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"heading6\"><w:name w:val=\"heading 6\"/><w:basedOn w:val=\"heading1\"/><w:next w:val=\"Normal\"/><w:uiPriority w:val=\"9\"/><w:qFormat/><w:pPr><w:outlineLvl w:val=\"5\"/></w:pPr><w:rPr><w:color w:val=\"595959\"/><w:sz w:val=\"22\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"ListParagraph\"><w:name w:val=\"List Paragraph\"/><w:basedOn w:val=\"Normal\"/><w:uiPriority w:val=\"34\"/><w:qFormat/><w:pPr><w:spacing w:after=\"40\"/></w:pPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Quote\"><w:name w:val=\"Quote\"/><w:basedOn w:val=\"Normal\"/><w:uiPriority w:val=\"29\"/><w:qFormat/><w:pPr><w:pBdr><w:left w:val=\"single\" w:sz=\"18\" w:space=\"10\" w:color=\"BFBFBF\"/></w:pBdr><w:ind w:left=\"284\"/></w:pPr><w:rPr><w:color w:val=\"595959\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:customStyle=\"1\" w:styleId=\"CalloutBox\"><w:name w:val=\"Callout Box\"/><w:basedOn w:val=\"Normal\"/><w:qFormat/><w:pPr><w:pBdr><w:left w:val=\"single\" w:sz=\"24\" w:space=\"10\" w:color=\"1F5F8B\"/></w:pBdr><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F2F7FA\"/><w:spacing w:after=\"80\"/><w:ind w:left=\"284\"/></w:pPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"HTMLPreformatted\"><w:name w:val=\"HTML Preformatted\"/><w:basedOn w:val=\"Normal\"/><w:uiPriority w:val=\"99\"/><w:pPr><w:pBdr><w:top w:val=\"single\" w:sz=\"4\" w:space=\"6\" w:color=\"D9D9D9\"/><w:left w:val=\"single\" w:sz=\"4\" w:space=\"6\" w:color=\"D9D9D9\"/><w:bottom w:val=\"single\" w:sz=\"4\" w:space=\"6\" w:color=\"D9D9D9\"/><w:right w:val=\"single\" w:sz=\"4\" w:space=\"6\" w:color=\"D9D9D9\"/></w:pBdr><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F6F6F6\"/><w:wordWrap w:val=\"0\"/><w:autoSpaceDE w:val=\"0\"/><w:autoSpaceDN w:val=\"0\"/><w:spacing w:after=\"0\" w:line=\"276\" w:lineRule=\"auto\"/><w:ind w:left=\"142\" w:right=\"142\"/><w:jc w:val=\"left\"/></w:pPr><w:rPr><w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\" w:cs=\"Consolas\"/><w:noProof/><w:sz w:val=\"19\"/></w:rPr></w:style>" +
        "<w:style w:type=\"character\" w:styleId=\"HTMLCode\"><w:name w:val=\"HTML Code\"/><w:uiPriority w:val=\"99\"/><w:rPr><w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\" w:cs=\"Consolas\"/><w:noProof/><w:sz w:val=\"20\"/><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F2F2F2\"/></w:rPr></w:style>" +
        "<w:style w:type=\"character\" w:styleId=\"Hyperlink\"><w:name w:val=\"Hyperlink\"/><w:uiPriority w:val=\"99\"/><w:rPr><w:color w:val=\"0563C1\"/><w:u w:val=\"single\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"FootnoteText\"><w:name w:val=\"footnote text\"/><w:basedOn w:val=\"Normal\"/><w:uiPriority w:val=\"99\"/><w:pPr><w:snapToGrid w:val=\"0\"/><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/><w:jc w:val=\"left\"/></w:pPr><w:rPr><w:sz w:val=\"18\"/></w:rPr></w:style>" +
        "<w:style w:type=\"character\" w:styleId=\"FootnoteReference\"><w:name w:val=\"footnote reference\"/><w:uiPriority w:val=\"99\"/><w:rPr><w:vertAlign w:val=\"superscript\"/></w:rPr></w:style>" +
        "<w:style w:type=\"paragraph\" w:styleId=\"Footer\"><w:name w:val=\"footer\"/><w:basedOn w:val=\"Normal\"/><w:uiPriority w:val=\"99\"/><w:pPr><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/></w:pPr><w:rPr><w:sz w:val=\"18\"/></w:rPr></w:style>" +
        "<w:style w:type=\"table\" w:styleId=\"TableGrid\"><w:name w:val=\"Table Grid\"/><w:basedOn w:val=\"TableNormal\"/><w:uiPriority w:val=\"39\"/><w:pPr><w:spacing w:after=\"0\" w:line=\"300\" w:lineRule=\"auto\"/></w:pPr><w:tblPr><w:tblBorders><w:top w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"BFBFBF\"/><w:left w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"BFBFBF\"/><w:bottom w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"BFBFBF\"/><w:right w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"BFBFBF\"/><w:insideH w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"BFBFBF\"/><w:insideV w:val=\"single\" w:sz=\"4\" w:space=\"0\" w:color=\"BFBFBF\"/></w:tblBorders></w:tblPr><w:tblStylePr w:type=\"firstRow\"><w:rPr><w:b/><w:bCs/></w:rPr><w:tcPr><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"F2F2F2\"/></w:tcPr></w:tblStylePr></w:style>" +
        "</w:styles>"

    private fun buildNumberingXml(orderedStarts: List<Triple<Int, Int, Int>>): String {
        val bullets = listOf("•", "◦", "▪")
        val formats = listOf("decimal", "lowerLetter", "lowerRoman")
        val sb = StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<w:numbering xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\">")
        sb.append("<w:abstractNum w:abstractNumId=\"0\"><w:multiLevelType w:val=\"hybridMultilevel\"/>")
        for (lv in 0..8) sb.append("<w:lvl w:ilvl=\"$lv\"><w:start w:val=\"1\"/><w:numFmt w:val=\"bullet\"/><w:lvlText w:val=\"${bullets[lv % 3]}\"/><w:lvlJc w:val=\"left\"/><w:pPr><w:ind w:left=\"${420 * (lv + 1)}\" w:hanging=\"420\"/></w:pPr></w:lvl>")
        sb.append("</w:abstractNum>")
        sb.append("<w:abstractNum w:abstractNumId=\"1\"><w:multiLevelType w:val=\"multilevel\"/>")
        for (lv in 0..8) sb.append("<w:lvl w:ilvl=\"$lv\"><w:start w:val=\"1\"/><w:numFmt w:val=\"${formats[lv % 3]}\"/><w:lvlText w:val=\"%${lv + 1}.\"/><w:lvlJc w:val=\"left\"/><w:pPr><w:ind w:left=\"${420 * (lv + 1)}\" w:hanging=\"420\"/></w:pPr></w:lvl>")
        sb.append("</w:abstractNum>")
        sb.append("<w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>")
        for ((numId, ilvl, start) in orderedStarts) {
            sb.append("<w:num w:numId=\"$numId\"><w:abstractNumId w:val=\"1\"/><w:lvlOverride w:ilvl=\"$ilvl\"><w:startOverride w:val=\"$start\"/></w:lvlOverride></w:num>")
        }
        sb.append("</w:numbering>")
        return sb.toString()
    }

    internal fun makePPr(
        style: String? = null, keepNext: Boolean = false, numPr: Pair<Int, Int>? = null,
        bottomBorder: Boolean = false, spacingAfter: Int? = null, indLeft: Int? = null, indHanging: Int? = null, jc: String? = null,
    ): String {
        val inner = StringBuilder()
        if (style != null) inner.append("<w:pStyle w:val=\"$style\"/>")
        if (keepNext) inner.append("<w:keepNext/>")
        if (numPr != null) {
            val clamped = numPr.first.coerceIn(0, 8)
            inner.append("<w:numPr><w:ilvl w:val=\"$clamped\"/><w:numId w:val=\"${numPr.second}\"/></w:numPr>")
        }
        if (bottomBorder) inner.append("<w:pBdr><w:bottom w:val=\"single\" w:sz=\"6\" w:space=\"1\" w:color=\"BFBFBF\"/></w:pBdr>")
        if (spacingAfter != null) inner.append("<w:spacing w:after=\"$spacingAfter\"/>")
        if (indLeft != null || indHanging != null) {
            val l = indLeft?.let { " w:left=\"$it\"" }.orEmpty()
            val h = indHanging?.let { " w:hanging=\"$it\"" }.orEmpty()
            inner.append("<w:ind$l$h/>")
        }
        if (jc != null) inner.append("<w:jc w:val=\"$jc\"/>")
        return if (inner.isEmpty()) "" else "<w:pPr>$inner</w:pPr>"
    }

    private data class RunStyle(
        val rStyle: String? = null, val eastAsiaHint: Boolean = false, val bold: Boolean = false,
        val italic: Boolean = false, val strike: Boolean = false, val highlight: Boolean = false, val color: String? = null,
    ) {
        val xml: String get() {
            val sb = StringBuilder()
            if (rStyle != null) sb.append("<w:rStyle w:val=\"$rStyle\"/>")
            if (eastAsiaHint) sb.append("<w:rFonts w:eastAsia=\"宋体\" w:hint=\"eastAsia\"/>")
            if (bold) sb.append("<w:b/><w:bCs/>")
            if (italic) sb.append("<w:i/><w:iCs/>")
            if (strike) sb.append("<w:strike/>")
            if (color != null) sb.append("<w:color w:val=\"$color\"/>")
            if (highlight) sb.append("<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"FFF3A3\"/>")
            return if (sb.isEmpty()) "" else "<w:rPr>$sb</w:rPr>"
        }
    }

    private class DocxPen(private val doc: Document, private val imageSizer: (String) -> Triple<String, Int, Int>?) {
        private var chunk = Chunk()
        private var text = Units("")
        private var nextRelNumber = 10
        private var nextBookmarkId = 1
        private var nextDocPrId = 1
        private var nextSdtId = 1001
        private var nextOrderedNumId = 2
        private var headingCount = 0
        private var lastWasTable = false
        private var inFootnoteMode = false

        val orderedListStarts = ArrayList<Triple<Int, Int, Int>>()
        val hyperlinks = ArrayList<Pair<String, String>>()
        val footnoteHyperlinks = ArrayList<Pair<String, String>>()
        val images = ArrayList<DocxImageSlot>()
        val warnings = ArrayList<String>()
        val footnotesXmlList = ArrayList<Pair<Int, String>>()
        private val footnoteOrder = ArrayList<IntArray>() // [id, chunkIdx, nodeIdx]
        private val footnoteNames = ArrayList<String>()
        private val footnoteEmittedRef = HashSet<Int>()

        private fun enter(idx: Int) {
            chunk = doc.chunks[idx]
            text = doc.text.part(doc.starts[idx], chunk.length)
        }

        private fun words(n: Node) = chunk.words(n, text).string()

        fun writeBody(): String {
            val body = StringBuilder()
            for (cIdx in doc.chunks.indices) {
                enter(cIdx)
                body.append(walkBlocks(0, chunk.nodes.size, 0, 0))
            }
            if (body.isEmpty()) body.append("<w:p/>")

            inFootnoteMode = true
            var fIdx = 0
            while (fIdx < footnoteOrder.size) {
                val (fnId, cIdx, nIdx) = footnoteOrder[fIdx]
                enter(cIdx)
                val stop = chunk.nodes[nIdx].stop
                val runs = StringBuilder("<w:r><w:rPr><w:rStyle w:val=\"FootnoteReference\"/></w:rPr><w:footnoteRef/></w:r><w:r><w:t xml:space=\"preserve\"> </w:t></w:r>")
                var sub = nIdx + 1
                while (sub < stop) {
                    val sn = chunk.nodes[sub]
                    if (sn.kind == Kind.PARAGRAPH) runs.append(walkInlines(sub + 1, sn.stop, RunStyle()))
                    sub = sn.stop
                }
                footnotesXmlList.add(fnId to "<w:footnote w:id=\"$fnId\"><w:p><w:pPr><w:pStyle w:val=\"FootnoteText\"/></w:pPr>$runs</w:p></w:footnote>")
                fIdx++
            }
            inFootnoteMode = false

            val sectPr = "<w:sectPr><w:footerReference w:type=\"default\" r:id=\"rId5\"/><w:pgSz w:w=\"11906\" w:h=\"16838\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\" w:header=\"851\" w:footer=\"992\" w:gutter=\"0\"/><w:cols w:space=\"425\"/></w:sectPr>"
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" xmlns:w14=\"http://schemas.microsoft.com/office/word/2010/wordml\" mc:Ignorable=\"w14\"><w:body>$body$sectPr</w:body></w:document>"
        }

        fun buildDocumentRels(hasFootnotes: Boolean): String {
            val sb = StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">")
            sb.append("<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>")
            sb.append("<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering\" Target=\"numbering.xml\"/>")
            sb.append("<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/settings\" Target=\"settings.xml\"/>")
            if (hasFootnotes) sb.append("<Relationship Id=\"rId4\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footnotes\" Target=\"footnotes.xml\"/>")
            sb.append("<Relationship Id=\"rId5\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer\" Target=\"footer1.xml\"/>")
            for (img in images) sb.append("<Relationship Id=\"${img.rId}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/${FormulaOmmlWriter.xmlSafe(img.mediaFileName)}\"/>")
            for ((rId, url) in hyperlinks) sb.append("<Relationship Id=\"$rId\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"${FormulaOmmlWriter.xmlSafe(percentEncodeNonAsciiUrl(url))}\" TargetMode=\"External\"/>")
            sb.append("</Relationships>")
            return sb.toString()
        }

        fun buildFootnoteRels(): String = buildString {
            append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">")
            for ((rId, url) in footnoteHyperlinks) append("<Relationship Id=\"$rId\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"${FormulaOmmlWriter.xmlSafe(percentEncodeNonAsciiUrl(url))}\" TargetMode=\"External\"/>")
            append("</Relationships>")
        }

        fun buildFootnotesXml(): String = buildString {
            append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n<w:footnotes xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">")
            append("<w:footnote w:type=\"separator\" w:id=\"-1\"><w:p><w:pPr><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/></w:pPr><w:r><w:separator/></w:r></w:p></w:footnote>")
            append("<w:footnote w:type=\"continuationSeparator\" w:id=\"0\"><w:p><w:pPr><w:spacing w:after=\"0\" w:line=\"240\" w:lineRule=\"auto\"/></w:pPr><w:r><w:continuationSeparator/></w:r></w:p></w:footnote>")
            for ((_, xml) in footnotesXmlList) append(xml)
            append("</w:footnotes>")
        }

        private fun percentEncodeNonAsciiUrl(url: String): String = buildString {
            for (b in url.toByteArray(StandardCharsets.UTF_8)) {
                val u = b.toInt() and 0xFF
                if (u >= 0x80 || u == 0x20 || u == 0x22 || u == 0x3C || u == 0x3E) append(String.format(Locale.ROOT, "%%%02X", u))
                else append(u.toChar())
            }
        }

        private fun walkBlocks(from: Int, to: Int, quoteDepth: Int, listDepth: Int): String {
            val out = StringBuilder()
            var at = from
            while (at < to) {
                val n = chunk.nodes[at]
                val stop = n.stop
                if (n.kind != Kind.TABLE) lastWasTable = false
                when (n.kind) {
                    Kind.HEADING -> {
                        val safeLv = n.detail.coerceIn(1, 6)
                        headingCount++
                        val bmId = nextBookmarkId++
                        out.append("<w:p>${makePPr(style = "heading$safeLv")}<w:bookmarkStart w:id=\"$bmId\" w:name=\"h_$headingCount\"/>${walkInlines(at + 1, stop, RunStyle())}<w:bookmarkEnd w:id=\"$bmId\"/></w:p>")
                        at = stop
                    }
                    Kind.PARAGRAPH -> {
                        if (chunk.isFormula(at)) {
                            out.append(writeDisplayMathParagraph(words(chunk.nodes[at + 1])))
                        } else {
                            val st = if (quoteDepth > 0) "Quote" else if (listDepth > 0) "ListParagraph" else null
                            val ind = if (quoteDepth > 1) 284 * quoteDepth else if (listDepth > 0) 420 * listDepth else null
                            out.append("<w:p>${makePPr(style = st, indLeft = ind)}${walkInlines(at + 1, stop, RunStyle())}</w:p>")
                        }
                        at = stop
                    }
                    Kind.LIST -> { out.append(walkList(at, listDepth)); at = stop }
                    Kind.QUOTE -> { out.append(walkBlocks(at + 1, stop, quoteDepth + 1, listDepth)); at = stop }
                    Kind.CALLOUT -> {
                        val kindName = chunk.names[n.from]
                        var bodyStart = at + 1
                        val titleRuns = if (bodyStart < stop && chunk.nodes[bodyStart].kind == Kind.CALLOUT_TITLE) {
                            val ts = chunk.nodes[bodyStart].stop
                            walkInlines(bodyStart + 1, ts, RunStyle(bold = true, color = "1F5F8B")).also { bodyStart = ts }
                        } else {
                            emitTextRuns(PublishTreeWriter.calloutLabels[kindName] ?: kindName, RunStyle(bold = true, color = "1F5F8B"))
                        }
                        out.append("<w:p>${makePPr(style = "CalloutBox", keepNext = true)}$titleRuns</w:p>")
                        var sub = bodyStart
                        while (sub < stop) {
                            val sn = chunk.nodes[sub]
                            if (sn.kind == Kind.PARAGRAPH && !chunk.isFormula(sub)) {
                                out.append("<w:p>${makePPr(style = "CalloutBox", spacingAfter = 120)}${walkInlines(sub + 1, sn.stop, RunStyle())}</w:p>")
                            } else {
                                out.append(walkBlocks(sub, sn.stop, 1, listDepth))
                            }
                            sub = sn.stop
                        }
                        at = stop
                    }
                    Kind.CODE, Kind.INDENTED, Kind.DIAGRAM -> { out.append(writeCodeParagraphs(words(n))); at = stop }
                    Kind.MATH -> { out.append(writeDisplayMathParagraph(words(n))); at = stop }
                    Kind.TABLE -> {
                        if (lastWasTable) out.append("<w:p/>")
                        out.append(writeTable(at))
                        lastWasTable = true
                        at = stop
                    }
                    Kind.RULE -> { out.append("<w:p>${makePPr(bottomBorder = true)}</w:p>"); at = max(at + 1, stop) }
                    else -> at = max(at + 1, stop)
                }
            }
            return out.toString()
        }

        private fun walkList(listIdx: Int, depth: Int): String {
            val listNode = chunk.nodes[listIdx]
            val clampedIlvl = depth.coerceIn(0, 8)
            var dEnd = listNode.start
            while (dEnd < text.count && text[dEnd].isAsciiDigit) dEnd++
            val startVal = text.string(listNode.start, dEnd).toIntOrNull()
            val numId = if (startVal != null) {
                val id = nextOrderedNumId++
                orderedListStarts.add(Triple(id, clampedIlvl, max(1, startVal)))
                id
            } else 1

            val out = StringBuilder()
            var itemIdx = listIdx + 1
            while (itemIdx < listNode.stop) {
                val iNode = chunk.nodes[itemIdx]
                val iStop = iNode.stop
                var child = itemIdx + 1
                var firstParaDone = false
                while (child < iStop) {
                    val cNode = chunk.nodes[child]
                    val cStop = cNode.stop
                    if (cNode.kind == Kind.PARAGRAPH && !chunk.isFormula(child)) {
                        val inner = walkInlines(child + 1, cStop, RunStyle())
                        if (!firstParaDone) {
                            firstParaDone = true
                            if (iNode.kind == Kind.TASK) {
                                val sdtId = nextSdtId++
                                val pPr = makePPr(style = "ListParagraph", indLeft = 420 * (clampedIlvl + 1), indHanging = 420)
                                val checkedVal = if (iNode.isOn) "1" else "0"
                                val glyph = if (iNode.isOn) "☒" else "☐"
                                val sdt = "<w:sdt><w:sdtPr><w:id w:val=\"$sdtId\"/><w14:checkbox><w14:checked w14:val=\"$checkedVal\"/><w14:checkedState w14:val=\"2612\" w14:font=\"MS Gothic\"/><w14:uncheckedState w14:val=\"2610\" w14:font=\"MS Gothic\"/></w14:checkbox></w:sdtPr><w:sdtContent><w:r><w:rPr><w:rFonts w:ascii=\"MS Gothic\" w:hAnsi=\"MS Gothic\" w:eastAsia=\"MS Gothic\" w:hint=\"eastAsia\"/></w:rPr><w:t>$glyph</w:t></w:r></w:sdtContent></w:sdt><w:r><w:tab/></w:r>"
                                out.append("<w:p>$pPr$sdt$inner</w:p>")
                            } else {
                                out.append("<w:p>${makePPr(style = "ListParagraph", numPr = clampedIlvl to numId)}$inner</w:p>")
                            }
                        } else {
                            out.append("<w:p>${makePPr(style = "ListParagraph", indLeft = 420 * (clampedIlvl + 1))}$inner</w:p>")
                        }
                    } else {
                        out.append(walkBlocks(child, cStop, 0, depth + 1))
                    }
                    child = cStop
                }
                itemIdx = iStop
            }
            return out.toString()
        }

        private fun writeDisplayMathParagraph(tex: String): String {
            val omml = FormulaOmmlWriter.render(tex, isDisplay = true)
            return if (omml != null) "<w:p>$omml</w:p>" else "<w:p>${emitTextRuns(tex, RunStyle(rStyle = "HTMLCode"))}</w:p>"
        }

        private fun writeCodeParagraphs(source: String): String {
            val lines = source.replace("\r\n", "\n").split('\n')
            val out = StringBuilder()
            for ((idx, line) in lines.withIndex()) {
                val pPr = makePPr(style = "HTMLPreformatted", spacingAfter = if (idx == lines.lastIndex) 160 else null)
                val expanded = line.replace("\t", "    ")
                if (expanded.isEmpty()) out.append("<w:p>$pPr</w:p>")
                else out.append("<w:p>$pPr<w:r><w:t xml:space=\"preserve\">${FormulaOmmlWriter.xmlSafe(expanded)}</w:t></w:r></w:p>")
            }
            return out.toString()
        }

        private fun writeTable(tableIdx: Int): String {
            data class CellData(val align: PaintCell.Align, val from: Int, val to: Int, val vw: Int)
            val rows = ArrayList<Pair<Boolean, List<CellData>>>()
            chunk.forChildren(tableIdx) { r ->
                val isHead = chunk.nodes[r].isOn
                val cells = ArrayList<CellData>()
                chunk.forChildren(r) { c ->
                    val s = PlainText(chunk, text).string(c)
                    val vw = s.sumOf { (if (it.code >= 0x2E80) 2 else 1) }.coerceIn(4, 40)
                    cells.add(CellData(PaintCell.Align.entries[chunk.nodes[c].detail], c + 1, chunk.nodes[c].stop, vw))
                }
                if (cells.isNotEmpty()) rows.add(isHead to cells)
            }
            if (rows.isEmpty()) return ""
            var colCount = rows.maxOf { it.second.size }
            if (colCount > 63) {
                warnings.add("表格超过 63 列，已截断至前 63 列")
                colCount = 63
            }
            val weights = IntArray(colCount) { 4 }
            for ((_, cells) in rows) for (ci in 0 until min(colCount, cells.size)) weights[ci] = max(weights[ci], cells[ci].vw)
            val totalWeight = max(1, weights.sum())
            val totalDxa = 9026
            val colWidths = IntArray(colCount) { max(720 / max(1, colCount / 12), totalDxa * weights[it] / totalWeight) }
            val sumExceptLast = (0 until colCount - 1).sumOf { colWidths[it] }
            if (sumExceptLast < totalDxa - 360) colWidths[colCount - 1] = totalDxa - sumExceptLast
            val actualTotal = colWidths.sum()

            val out = StringBuilder("<w:tbl><w:tblPr><w:tblStyle w:val=\"TableGrid\"/><w:tblW w:w=\"$actualTotal\" w:type=\"dxa\"/><w:tblLayout w:type=\"fixed\"/><w:tblLook w:val=\"0420\" w:firstRow=\"1\" w:lastRow=\"0\" w:firstColumn=\"0\" w:lastColumn=\"0\" w:noHBand=\"0\" w:noVBand=\"1\"/></w:tblPr><w:tblGrid>")
            for (w in colWidths) out.append("<w:gridCol w:w=\"$w\"/>")
            out.append("</w:tblGrid>")
            for ((isHead, cells) in rows) {
                out.append("<w:tr>").append(if (isHead) "<w:trPr><w:cantSplit/><w:tblHeader/></w:trPr>" else "<w:trPr><w:cantSplit/></w:trPr>")
                for (ci in 0 until colCount) {
                    val cw = colWidths[ci]
                    out.append("<w:tc><w:tcPr><w:tcW w:w=\"$cw\" w:type=\"dxa\"/></w:tcPr>")
                    if (ci < cells.size) {
                        val cell = cells[ci]
                        val jc = when (cell.align) { PaintCell.Align.CENTER -> "center"; PaintCell.Align.END -> "right"; PaintCell.Align.START -> null }
                        val inner = walkInlines(cell.from, cell.to, RunStyle())
                        if (inner.isEmpty() && jc == null) out.append("<w:p/>") else out.append("<w:p>${makePPr(jc = jc)}$inner</w:p>")
                    } else out.append("<w:p/>")
                    out.append("</w:tc>")
                }
                out.append("</w:tr>")
            }
            out.append("</w:tbl>")
            return out.toString()
        }

        private fun walkInlines(from: Int, to: Int, style: RunStyle): String {
            val out = StringBuilder()
            var at = from
            var prevWasMath = false
            while (at < to) {
                val n = chunk.nodes[at]
                val stop = n.stop
                when (n.kind) {
                    Kind.TEXT, Kind.ESCAPE -> { prevWasMath = false; out.append(emitTextRuns(words(n), style)); at++ }
                    Kind.SOFT_BREAK -> { prevWasMath = false; if (!joins(at)) out.append(emitTextRuns(" ", style)); at++ }
                    Kind.HARD_BREAK -> { prevWasMath = false; out.append("<w:r><w:br/></w:r>"); at++ }
                    Kind.CODE_SPAN -> { prevWasMath = false; out.append(emitTextRuns(words(n), style.copy(rStyle = "HTMLCode"))); at++ }
                    Kind.MATH_SPAN -> {
                        val tex = words(n)
                        val omml = FormulaOmmlWriter.render(tex, isDisplay = false)
                        if (omml != null) {
                            if (prevWasMath) out.append("<w:r><w:t>\u200B</w:t></w:r>")
                            out.append(omml)
                            prevWasMath = true
                        } else {
                            prevWasMath = false
                            out.append(emitTextRuns(tex, style.copy(rStyle = "HTMLCode")))
                        }
                        at++
                    }
                    Kind.STRONG -> { prevWasMath = false; out.append(walkInlines(at + 1, stop, style.copy(bold = true))); at = stop }
                    Kind.EMPHASIS -> { prevWasMath = false; out.append(walkInlines(at + 1, stop, style.copy(italic = true))); at = stop }
                    Kind.STRIKE -> { prevWasMath = false; out.append(walkInlines(at + 1, stop, style.copy(strike = true))); at = stop }
                    Kind.HIGHLIGHT -> { prevWasMath = false; out.append(walkInlines(at + 1, stop, style.copy(highlight = true))); at = stop }
                    Kind.LINK -> { prevWasMath = false; out.append(writeLinkOrImage(at, stop, n, style)); at = stop }
                    Kind.FOOTNOTE_MARK -> {
                        prevWasMath = false
                        if (!inFootnoteMode) {
                            val fnId = resolveFootnoteId(chunk.names[n.from])
                            if (fnId != null) {
                                if (footnoteEmittedRef.add(fnId)) {
                                    val bmId = nextBookmarkId++
                                    out.append("<w:bookmarkStart w:id=\"$bmId\" w:name=\"fn_$fnId\"/><w:r><w:rPr><w:rStyle w:val=\"FootnoteReference\"/></w:rPr><w:footnoteReference w:id=\"$fnId\"/></w:r><w:bookmarkEnd w:id=\"$bmId\"/>")
                                } else {
                                    out.append("<w:hyperlink w:anchor=\"fn_$fnId\" w:history=\"1\"><w:r><w:rPr><w:rStyle w:val=\"FootnoteReference\"/></w:rPr><w:t>$fnId</w:t></w:r></w:hyperlink>")
                                }
                            }
                        }
                        at++
                    }
                    else -> at = max(at + 1, stop)
                }
            }
            return out.toString()
        }

        private fun writeLinkOrImage(at: Int, stop: Int, node: Node, style: RunStyle): String {
            val ln = chunk.links[node.from]
            val pic = ln.picture
            if (pic != null) {
                val alt = if (ln.kind == Link.Kind.EMBED) ln.label.orEmpty() else PlainText(chunk, text).string(at)
                val sized = imageSizer(pic)
                return if (sized != null) {
                    val rId = "rId${nextRelNumber++}"
                    val docPrId = nextDocPrId++
                    val mediaFile = "image$docPrId.${sized.first}"
                    images.add(DocxImageSlot(rId, mediaFile, pic, sized.second, sized.third))
                    val safeAlt = FormulaOmmlWriter.xmlSafe(alt)
                    "<w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"${sized.second}\" cy=\"${sized.third}\"/><wp:docPr id=\"$docPrId\" name=\"图 $docPrId\" descr=\"$safeAlt\"/><wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr><a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic><pic:nvPicPr><pic:cNvPr id=\"$docPrId\" name=\"$mediaFile\"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed=\"$rId\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"${sized.second}\" cy=\"${sized.third}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>"
                } else {
                    emitTextRuns("〔图：${alt.ifEmpty { pic }}〕", style)
                }
            }
            if (ln.kind == Link.Kind.WIKI || ln.kind == Link.Kind.EMBED) return emitTextRuns(ln.shown, style)
            if (ln.target.isExternal && (ln.target.url.startsWith("http://") || ln.target.url.startsWith("https://") || ln.target.url.startsWith("mailto:"))) {
                val rId = "rId${nextRelNumber++}"
                if (inFootnoteMode) footnoteHyperlinks.add(rId to ln.target.url) else hyperlinks.add(rId to ln.target.url)
                return "<w:hyperlink r:id=\"$rId\" w:history=\"1\">${walkInlines(at + 1, stop, style.copy(rStyle = "Hyperlink"))}</w:hyperlink>"
            }
            return walkInlines(at + 1, stop, style)
        }

        private fun resolveFootnoteId(rawName: String): Int? {
            val folded = foldName(rawName)
            val existingIdx = footnoteNames.indexOf(folded)
            if (existingIdx >= 0) return footnoteOrder[existingIdx][0]
            for ((cIdx, ch) in doc.chunks.withIndex()) {
                if (ch.notes.any { foldName(it) == folded }) {
                    val nIdx = ch.nodes.indexOfFirst { it.kind == Kind.FOOTNOTE && foldName(ch.names[it.from]) == folded }
                    if (nIdx >= 0) {
                        val id = footnoteOrder.size + 1
                        if (id > 32767) return null
                        footnoteNames.add(folded)
                        footnoteOrder.add(intArrayOf(id, cIdx, nIdx))
                        return id
                    }
                }
            }
            return null
        }

        private fun emitTextRuns(raw: String, style: RunStyle): String {
            if (raw.isEmpty()) return ""
            val ambiguous = setOf('\u201C', '\u201D', '\u2018', '\u2019', '\u2014', '\u2026')
            val hasCjk = raw.any { it.code >= 0x2E80 }
            val out = StringBuilder()
            val buf = StringBuilder()
            var bufHint = false

            fun flush() {
                if (buf.isEmpty()) return
                val s = buf.toString()
                val rs = if (bufHint) style.copy(eastAsiaHint = true) else style
                val preserve = if (s.startsWith(' ') || s.endsWith(' ')) " xml:space=\"preserve\"" else ""
                out.append("<w:r>${rs.xml}<w:t$preserve>${FormulaOmmlWriter.xmlSafe(s)}</w:t></w:r>")
                buf.clear()
            }

            for (ch in raw) {
                if (ch == '\t') {
                    flush()
                    out.append("<w:r>${style.xml}<w:tab/></w:r>")
                    continue
                }
                val needsHint = hasCjk && (ch in ambiguous || ch.code >= 0x4E00)
                if (buf.isNotEmpty() && needsHint != bufHint) flush()
                bufHint = needsHint
                buf.append(ch)
            }
            flush()
            return out.toString()
        }

        private fun joins(at: Int): Boolean {
            if (at <= 0 || at + 1 >= chunk.nodes.size) return false
            if (chunk.nodes[at - 1].kind != Kind.TEXT || chunk.nodes[at + 1].kind != Kind.TEXT) return false
            val l = words(chunk.nodes[at - 1]).let { if (it.isEmpty()) return false else it.codePointBefore(it.length) }
            val r = words(chunk.nodes[at + 1]).let { if (it.isEmpty()) return false else it.codePointAt(0) }
            return joinsWithoutSpace(l) && joinsWithoutSpace(r)
        }
    }
}

// MARK: - EPUB 3.3 严格 XHTML 1.1 章节写出器

data class EpubHeadingEntry(val level: Int, val title: String, val id: String)

data class EpubChapterXhtml(
    val title: String,
    val xhtml: String,
    val headings: List<EpubHeadingEntry>,
    val hasMathML: Boolean,
    val hasSvg: Boolean,
)

object EpubXhtmlWriter {
    fun writeChapter(
        markdown: String,
        fallbackTitle: String,
        chapterIndex: Int,
        cssRelativeHref: String = "../book.css",
        imageHrefResolver: (String) -> String? = { null },
        docHrefResolver: (String, String?) -> String? = { _, _ -> null },
    ): EpubChapterXhtml {
        val doc = Document(markdown)
        val analysis = analyze(markdown)
        val chTitle = (analysis.title ?: fallbackTitle).trim()
        val chapterPrefix = "c$chapterIndex"

        var headingSeq = 0
        val headings = ArrayList<EpubHeadingEntry>()
        var hasMathML = false
        val footnoteOrder = ArrayList<IntArray>()
        val footnoteNames = ArrayList<String>()

        fun resolveFootnote(rawName: String): Int? {
            val folded = foldName(rawName)
            val idx = footnoteNames.indexOf(folded)
            if (idx >= 0) return footnoteOrder[idx][0]
            for ((cIdx, ch) in doc.chunks.withIndex()) {
                if (ch.notes.any { foldName(it) == folded }) {
                    val nIdx = ch.nodes.indexOfFirst { it.kind == Kind.FOOTNOTE && foldName(ch.names[it.from]) == folded }
                    if (nIdx >= 0) {
                        val num = footnoteOrder.size + 1
                        footnoteNames.add(folded)
                        footnoteOrder.add(intArrayOf(num, cIdx, nIdx))
                        return num
                    }
                }
            }
            return null
        }

        fun renderMath(source: String, isDisplay: Boolean): String {
            val trimmed = source.trim()
            val formula = Formula.of(trimmed) ?: return "<code>${FormulaOmmlWriter.xmlSafe(trimmed)}</code>"
            hasMathML = true
            val raw = WebMath.of(formula, trimmed, isDisplay)
            val dispAttr = if (isDisplay) " display=\"block\"" else ""
            return when {
                raw.startsWith("<math>") ->
                    "<math xmlns=\"http://www.w3.org/1998/Math/MathML\" alttext=\"${FormulaOmmlWriter.xmlSafe(trimmed)}\">" + raw.removePrefix("<math>")
                raw.startsWith("<math display=\"block\">") ->
                    "<math xmlns=\"http://www.w3.org/1998/Math/MathML\"$dispAttr alttext=\"${FormulaOmmlWriter.xmlSafe(trimmed)}\">" + raw.removePrefix("<math display=\"block\">")
                else -> raw
            }
        }

        fun walkChunkInlines(chunk: Chunk, text: Units, from: Int, to: Int): String = buildString {
            var at = from
            while (at < to) {
                val n = chunk.nodes[at]
                val stop = n.stop
                val w = { chunk.words(n, text).string() }
                when (n.kind) {
                    Kind.TEXT, Kind.ESCAPE -> { append(FormulaOmmlWriter.xmlSafe(w())); at++ }
                    Kind.SOFT_BREAK -> { append(' '); at++ }
                    Kind.HARD_BREAK -> { append("<br/>"); at++ }
                    Kind.CODE_SPAN -> { append("<code>${FormulaOmmlWriter.xmlSafe(w())}</code>"); at++ }
                    Kind.MATH_SPAN -> { append(renderMath(w(), n.isOn)); at++ }
                    Kind.STRONG -> { append("<strong>${walkChunkInlines(chunk, text, at + 1, stop)}</strong>"); at = stop }
                    Kind.EMPHASIS -> { append("<em>${walkChunkInlines(chunk, text, at + 1, stop)}</em>"); at = stop }
                    Kind.STRIKE -> { append("<del>${walkChunkInlines(chunk, text, at + 1, stop)}</del>"); at = stop }
                    Kind.HIGHLIGHT -> { append("<mark>${walkChunkInlines(chunk, text, at + 1, stop)}</mark>"); at = stop }
                    Kind.LINK -> {
                        val ln = chunk.links[n.from]
                        val pic = ln.picture
                        if (pic != null) {
                            val alt = if (ln.kind == Link.Kind.EMBED) ln.label.orEmpty() else PlainText(chunk, text).string(at)
                            val href = imageHrefResolver(pic)
                            if (href != null) append("<img src=\"${FormulaOmmlWriter.xmlSafe(href)}\" alt=\"${FormulaOmmlWriter.xmlSafe(alt)}\"/>")
                            else append(FormulaOmmlWriter.xmlSafe(alt.ifEmpty { pic }))
                        } else if (ln.kind == Link.Kind.WIKI || ln.kind == Link.Kind.EMBED) {
                            val href = docHrefResolver(ln.target.path, ln.target.anchor)
                            if (href != null) append("<a href=\"${FormulaOmmlWriter.xmlSafe(href)}\">${FormulaOmmlWriter.xmlSafe(ln.shown)}</a>")
                            else append(FormulaOmmlWriter.xmlSafe(ln.shown))
                        } else if (ln.target.isExternal && (ln.target.url.startsWith("http://") || ln.target.url.startsWith("https://"))) {
                            append("<a href=\"${FormulaOmmlWriter.xmlSafe(ln.target.url)}\">${walkChunkInlines(chunk, text, at + 1, stop)}</a>")
                        } else {
                            val href = docHrefResolver(ln.target.path, ln.target.anchor)
                            if (href != null) append("<a href=\"${FormulaOmmlWriter.xmlSafe(href)}\">${walkChunkInlines(chunk, text, at + 1, stop)}</a>")
                            else append(walkChunkInlines(chunk, text, at + 1, stop))
                        }
                        at = stop
                    }
                    Kind.FOOTNOTE_MARK -> {
                        val num = resolveFootnote(chunk.names[n.from])
                        if (num != null) append("<a epub:type=\"noteref\" role=\"doc-noteref\" id=\"$chapterPrefix-r$num\" href=\"#$chapterPrefix-fn$num\">$num</a>")
                        at++
                    }
                    else -> at = max(at + 1, stop)
                }
            }
        }

        fun walkChunkBlocks(chunk: Chunk, text: Units, from: Int, to: Int): String = buildString {
            var at = from
            while (at < to) {
                val n = chunk.nodes[at]
                val stop = n.stop
                val w = { chunk.words(n, text).string() }
                when (n.kind) {
                    Kind.HEADING -> {
                        val safeLv = n.detail.coerceIn(1, 6)
                        val hid = "$chapterPrefix-h${++headingSeq}"
                        headings.add(EpubHeadingEntry(safeLv, PlainText(chunk, text).string(at), hid))
                        append("<h$safeLv id=\"$hid\">${walkChunkInlines(chunk, text, at + 1, stop)}</h$safeLv>\n")
                        at = stop
                    }
                    Kind.PARAGRAPH -> {
                        if (chunk.isFormula(at)) append("<div class=\"math-block\">${renderMath(chunk.words(chunk.nodes[at + 1], text).string(), true)}</div>\n")
                        else {
                            val inner = walkChunkInlines(chunk, text, at + 1, stop)
                            if (inner.isNotEmpty()) append("<p>$inner</p>\n")
                        }
                        at = stop
                    }
                    Kind.LIST -> {
                        var d = n.start
                        while (d < text.count && text[d].isAsciiDigit) d++
                        val startNum = text.string(n.start, d).toIntOrNull()
                        val tag = if (startNum == null) "ul" else "ol"
                        val sAttr = if (startNum != null && startNum != 1) " start=\"$startNum\"" else ""
                        append("<$tag$sAttr>\n")
                        var item = at + 1
                        while (item < stop) {
                            val iNode = chunk.nodes[item]
                            val pfx = if (iNode.kind == Kind.TASK) (if (iNode.isOn) "☑ " else "☐ ") else ""
                            append("<li>$pfx")
                            var sub = item + 1
                            while (sub < iNode.stop) {
                                val sn = chunk.nodes[sub]
                                if (sn.kind == Kind.PARAGRAPH && !chunk.isFormula(sub)) append(walkChunkInlines(chunk, text, sub + 1, sn.stop))
                                else append(walkChunkBlocks(chunk, text, sub, sn.stop))
                                sub = sn.stop
                            }
                            append("</li>\n")
                            item = iNode.stop
                        }
                        append("</$tag>\n")
                        at = stop
                    }
                    Kind.QUOTE -> { append("<blockquote>${walkChunkBlocks(chunk, text, at + 1, stop)}</blockquote>\n"); at = stop }
                    Kind.CALLOUT -> {
                        val kindName = chunk.names[n.from]
                        var bodyStart = at + 1
                        val titleXml = if (bodyStart < stop && chunk.nodes[bodyStart].kind == Kind.CALLOUT_TITLE) {
                            val ts = chunk.nodes[bodyStart].stop
                            walkChunkInlines(chunk, text, bodyStart + 1, ts).also { bodyStart = ts }
                        } else FormulaOmmlWriter.xmlSafe(PublishTreeWriter.calloutLabels[kindName] ?: kindName)
                        append("<blockquote><p><strong>$titleXml</strong></p>${walkChunkBlocks(chunk, text, bodyStart, stop)}</blockquote>\n")
                        at = stop
                    }
                    Kind.CODE, Kind.INDENTED, Kind.DIAGRAM -> { append("<pre><code>${FormulaOmmlWriter.xmlSafe(w())}</code></pre>\n"); at = stop }
                    Kind.MATH -> { append("<div class=\"math-block\">${renderMath(w(), true)}</div>\n"); at = stop }
                    Kind.TABLE -> {
                        append("<table>\n")
                        var inBody = false
                        chunk.forChildren(at) { r ->
                            val isHead = chunk.nodes[r].isOn
                            if (isHead) append("<thead><tr>") else { if (!inBody) { append("<tbody>"); inBody = true }; append("<tr>") }
                            chunk.forChildren(r) { c ->
                                val ct = if (isHead) "th" else "td"
                                append("<$ct>${walkChunkInlines(chunk, text, c + 1, chunk.nodes[c].stop)}</$ct>")
                            }
                            append(if (isHead) "</tr></thead>\n" else "</tr>\n")
                        }
                        if (inBody) append("</tbody>")
                        append("</table>\n")
                        at = stop
                    }
                    Kind.RULE -> { append("<hr/>\n"); at = max(at + 1, stop) }
                    else -> at = max(at + 1, stop)
                }
            }
        }

        val body = StringBuilder()
        for (cIdx in doc.chunks.indices) {
            val ch = doc.chunks[cIdx]
            val tx = doc.text.part(doc.starts[cIdx], ch.length)
            body.append(walkChunkBlocks(ch, tx, 0, ch.nodes.size))
        }
        var fIdx = 0
        while (fIdx < footnoteOrder.size) {
            val (num, cIdx, nIdx) = footnoteOrder[fIdx]
            val ch = doc.chunks[cIdx]
            val tx = doc.text.part(doc.starts[cIdx], ch.length)
            val stop = ch.nodes[nIdx].stop
            val inner = StringBuilder()
            var sub = nIdx + 1
            while (sub < stop) {
                val sn = ch.nodes[sub]
                if (sn.kind == Kind.PARAGRAPH) inner.append(walkChunkInlines(ch, tx, sub + 1, sn.stop))
                sub = sn.stop
            }
            body.append("<aside epub:type=\"footnote\" role=\"doc-footnote\" id=\"$chapterPrefix-fn$num\"><p><a href=\"#$chapterPrefix-r$num\">$num</a> $inner</p></aside>\n")
            fIdx++
        }

        val full = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE html>\n" +
            "<html xmlns=\"http://www.w3.org/1999/xhtml\" xmlns:epub=\"http://www.idpf.org/2007/ops\" lang=\"zh-Hans\" xml:lang=\"zh-Hans\">" +
            "<head><meta charset=\"UTF-8\"/><title>${FormulaOmmlWriter.xmlSafe(chTitle)}</title><link rel=\"stylesheet\" type=\"text/css\" href=\"${FormulaOmmlWriter.xmlSafe(cssRelativeHref)}\"/></head>" +
            "<body>\n$body</body></html>"
        return EpubChapterXhtml(chTitle, full, headings, hasMathML, hasSvg = false)
    }
}

// MARK: - 静态网站页面 HTML 写出器（逐段 RFC 3986 编码、去 `credential`、支持带 `#` 的文件名双链）

object StaticSiteHtmlWriter {
    fun encodePathSegments(relativePath: String): String =
        relativePath.split('/').joinToString("/") { encodeSegment(it) }

    fun encodeSegment(segment: String): String = buildString {
        val nfc = Normalizer.normalize(segment, Normalizer.Form.NFC)
        for (b in nfc.toByteArray(StandardCharsets.UTF_8)) {
            val u = b.toInt() and 0xFF
            val isUnreserved = u in 0x41..0x5A || u in 0x61..0x7A || u in 0x30..0x39 || u == 0x2D || u == 0x5F || u == 0x2E || u == 0x7E
            if (isUnreserved) append(u.toChar()) else append(String.format(Locale.ROOT, "%%%02X", u))
        }
    }

    fun relativeEncodedHref(fromHtmlPath: String, toPath: String, anchor: String? = null): String {
        val fromDirs = fromHtmlPath.split('/').dropLast(1)
        val toParts = toPath.split('/')
        var common = 0
        while (common < fromDirs.size && common < toParts.size - 1 && fromDirs[common] == toParts[common]) common++
        val rel = ArrayList<String>()
        repeat(fromDirs.size - common) { rel.add("..") }
        rel.addAll(toParts.subList(common, toParts.size))
        var encoded = rel.joinToString("/") { if (it == "..") ".." else encodeSegment(it) }
        if (!anchor.isNullOrEmpty()) encoded += "#" + encodeSegment(anchor)
        return encoded
    }

    fun renderArticleBody(
        markdown: String,
        resolveDocHref: (String, String?) -> String?,
        resolveAssetHref: (String) -> String?,
    ): Pair<String, List<String>> {
        val doc = Document(markdown)
        val headings = analyze(markdown).headings
        val anchors = headings.map { it.anchor }
        val headingIndex = HeadingIndex(headings)
        val broken = ArrayList<String>()
        val out = StringBuilder()
        var headingCursor = 0

        for (cIdx in doc.chunks.indices) {
            val chunk = doc.chunks[cIdx]
            val text = doc.text.part(doc.starts[cIdx], chunk.length)

            fun walkInlines(from: Int, to: Int): String = buildString {
                var at = from
                while (at < to) {
                    val n = chunk.nodes[at]
                    val stop = n.stop
                    val w = { chunk.words(n, text).string() }
                    when (n.kind) {
                        Kind.TEXT, Kind.ESCAPE -> { append(w().webSafe); at++ }
                        Kind.SOFT_BREAK -> { append('\n'); at++ }
                        Kind.HARD_BREAK -> { append("<br>\n"); at++ }
                        Kind.CODE_SPAN -> { append("<code>${w().webSafe}</code>"); at++ }
                        Kind.MATH_SPAN -> {
                            val src = w()
                            val f = Formula.of(src)
                            if (f != null) append("<span class=\"mk-math\">${WebMath.of(f, src, n.isOn)}</span>")
                            else append("<span class=\"mk-math\">${src.webSafe}</span>")
                            at++
                        }
                        Kind.STRONG -> { append("<strong>${walkInlines(at + 1, stop)}</strong>"); at = stop }
                        Kind.EMPHASIS -> { append("<em>${walkInlines(at + 1, stop)}</em>"); at = stop }
                        Kind.STRIKE -> { append("<del>${walkInlines(at + 1, stop)}</del>"); at = stop }
                        Kind.HIGHLIGHT -> { append("<mark>${walkInlines(at + 1, stop)}</mark>"); at = stop }
                        Kind.LINK -> {
                            val ln = chunk.links[n.from]
                            val pic = ln.picture
                            if (pic != null) {
                                val alt = if (ln.kind == Link.Kind.EMBED) ln.label.orEmpty() else PlainText(chunk, text).string(at)
                                if (ln.target.isExternal && (pic.startsWith("http://") || pic.startsWith("https://"))) {
                                    append("<img src=\"${pic.webSafe}\" alt=\"${alt.webSafe}\">")
                                } else {
                                    val assetHref = resolveAssetHref(pic)
                                    if (assetHref != null) append("<img src=\"${assetHref.webSafe}\" alt=\"${alt.webSafe}\">")
                                    else { broken.add(pic); append(alt.webSafe) }
                                }
                            } else if (ln.kind == Link.Kind.WIKI || ln.kind == Link.Kind.EMBED) {
                                val rawWhole = if (n.start >= 0 && n.end <= text.count && n.start < n.end) text.string(n.start, n.end) else ""
                                val rawInner = rawWhole.removePrefix("!").let { s ->
                                    if (s.startsWith("[[") && s.endsWith("]]")) s.substring(2, s.length - 2).substringBefore('|').trim() else ""
                                }
                                if (ln.target.path.isEmpty() && ln.target.anchor != null) {
                                    val resolvedAnc = headingIndex.find(ln.target.anchor)?.let(anchors::get) ?: ln.target.anchor
                                    append("<a class=\"mk-link\" href=\"#${encodeSegment(resolvedAnc).webSafe}\">${ln.shown.webSafe}</a>")
                                } else {
                                    val href = resolveDocHref(ln.target.path, ln.target.anchor)
                                    val literalHref = if (href == null && rawInner.isNotEmpty()) resolveDocHref(rawInner, null) else null
                                    when {
                                        href != null -> append("<a class=\"mk-link\" href=\"${href.webSafe}\">${ln.shown.webSafe}</a>")
                                        literalHref != null -> append("<a class=\"mk-link\" href=\"${literalHref.webSafe}\">${(ln.label ?: rawInner).webSafe}</a>")
                                        else -> { broken.add(ln.target.path); append(ln.shown.webSafe) }
                                    }
                                }
                            } else if (ln.target.isExternal) {
                                append("<a href=\"${ln.target.url.webSafe}\" rel=\"noopener noreferrer\">${walkInlines(at + 1, stop)}</a>")
                            } else {
                                val href = resolveDocHref(ln.target.path, ln.target.anchor) ?: resolveAssetHref(ln.target.path)
                                if (href != null) append("<a href=\"${href.webSafe}\">${walkInlines(at + 1, stop)}</a>")
                                else { broken.add(ln.target.path); append(walkInlines(at + 1, stop)) }
                            }
                            at = stop
                        }
                        else -> at = max(at + 1, stop)
                    }
                }
            }

            fun walkBlocks(from: Int, to: Int): String = buildString {
                var at = from
                while (at < to) {
                    val n = chunk.nodes[at]
                    val stop = n.stop
                    val w = { chunk.words(n, text).string() }
                    when (n.kind) {
                        Kind.HEADING -> {
                            val id = anchors.getOrNull(headingCursor++)?.let { " id=\"${it.webSafe}\"" }.orEmpty()
                            append("<h${n.detail}$id>${walkInlines(at + 1, stop)}</h${n.detail}>\n")
                            at = stop
                        }
                        Kind.PARAGRAPH -> {
                            if (chunk.isFormula(at)) {
                                val src = chunk.words(chunk.nodes[at + 1], text).string()
                                val f = Formula.of(src)
                                append("<div class=\"mk-math mk-math-display\">${if (f != null) WebMath.of(f, src, true) else src.webSafe}</div>\n")
                            } else append("<p>${walkInlines(at + 1, stop)}</p>\n")
                            at = stop
                        }
                        Kind.LIST -> {
                            var d = n.start
                            while (d < text.count && text[d].isAsciiDigit) d++
                            val tag = if (d > n.start) "ol" else "ul"
                            append("<$tag>\n")
                            var item = at + 1
                            while (item < stop) {
                                val iNode = chunk.nodes[item]
                                if (iNode.kind == Kind.TASK) append("<li class=\"mk-task\"><input type=\"checkbox\"${if (iNode.isOn) " checked" else ""} disabled> ${walkBlocks(item + 1, iNode.stop)}</li>\n")
                                else append("<li>${walkBlocks(item + 1, iNode.stop)}</li>\n")
                                item = iNode.stop
                            }
                            append("</$tag>\n")
                            at = stop
                        }
                        Kind.QUOTE -> { append("<blockquote>${walkBlocks(at + 1, stop)}</blockquote>\n"); at = stop }
                        Kind.CALLOUT -> {
                            val kindName = chunk.names[n.from]
                            var bodyStart = at + 1
                            val titleHtml = if (bodyStart < stop && chunk.nodes[bodyStart].kind == Kind.CALLOUT_TITLE) {
                                val ts = chunk.nodes[bodyStart].stop
                                walkInlines(bodyStart + 1, ts).also { bodyStart = ts }
                            } else (PublishTreeWriter.calloutLabels[kindName] ?: kindName).webSafe
                            append("<div class=\"mk-callout\" data-callout=\"${kindName.webSafe}\"><div class=\"mk-callout-title\">$titleHtml</div><div class=\"mk-callout-body\">${walkBlocks(bodyStart, stop)}</div></div>\n")
                            at = stop
                        }
                        Kind.CODE, Kind.INDENTED, Kind.DIAGRAM -> {
                            val lang = if (n.kind == Kind.CODE) WebPage.fence(n, text).first else ""
                            val cls = if (lang.isEmpty()) "" else " class=\"language-${lang.webSafe}\""
                            append("<pre><code$cls>${w().webSafe}</code></pre>\n")
                            at = stop
                        }
                        Kind.MATH -> {
                            val src = w()
                            val f = Formula.of(src)
                            append("<div class=\"mk-math mk-math-display\">${if (f != null) WebMath.of(f, src, true) else src.webSafe}</div>\n")
                            at = stop
                        }
                        Kind.TABLE -> {
                            append("<div class=\"mk-table\"><table>\n")
                            var inBody = false
                            chunk.forChildren(at) { r ->
                                val isHead = chunk.nodes[r].isOn
                                if (isHead) append("<thead><tr>") else { if (!inBody) { append("<tbody>"); inBody = true }; append("<tr>") }
                                chunk.forChildren(r) { c ->
                                    val ct = if (isHead) "th" else "td"
                                    append("<$ct>${walkInlines(c + 1, chunk.nodes[c].stop)}</$ct>")
                                }
                                append(if (isHead) "</tr></thead>\n" else "</tr>\n")
                            }
                            if (inBody) append("</tbody>")
                            append("</table></div>\n")
                            at = stop
                        }
                        Kind.RULE -> { append("<hr>\n"); at = max(at + 1, stop) }
                        else -> at = max(at + 1, stop)
                    }
                }
            }
            out.append(walkBlocks(0, chunk.nodes.size))
        }
        return out.toString() to broken
    }
}
