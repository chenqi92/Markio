package com.welape.markio.code

import com.welape.markio.design.Use
import com.welape.markio.editor.use
import com.welape.markio.text.Draft
import com.welape.markio.text.LineIndex
import com.welape.markio.text.PaintKind
import com.welape.markio.text.PaintLine
import com.welape.markio.text.PaintRun
import com.welape.markio.text.SourceInk
import com.welape.markio.text.Span

/** 几个字是什么颜色。 */
internal class Ink(val range: Span, val use: Use)

/** `range` 里哪几个字是什么颜色，没说的照平常的来。只算这几屏，不管整篇。 */
internal fun inks(range: Span, draft: Draft, lines: LineIndex, language: String?, isDoc: Boolean): List<Ink> {
    val text = draft.units
    if (isDoc) {
        if (!draft.isPlain) return draft.looks(range).flatMap(::inks)
        // 太大的没有整篇解析，就这几屏单看。
        val part = Draft(text.string(range))
        return part.looks(Span(0, range.length)).flatMap(::inks).map { Ink(Span(it.range.start + range.start, it.range.end + range.start), it.use) }
    }
    language ?: return emptyList()
    // 往前多看一段，跨行的注释、字符串才接得上。几兆字的一行不从头看，颜色偶尔认错。
    val start = maxOf(lines.start(lines.line(maxOf(0, range.start - 20_000))), range.start - 200_000)
    return SourceInk.runs(text, Span(start, range.end), language).mapNotNull { run -> (run.kind as? PaintRun.Kind.Ink)?.takeIf { run.range.end > range.start }?.let { Ink(run.range, it.ink.use) } }
}

private fun inks(line: PaintLine): List<Ink> {
    val out = ArrayList<Ink>()
    when (val kind = line.kind) {
        is PaintKind.Heading -> out += Ink(line.range, Use.Link)
        is PaintKind.Drawing -> if (kind.isFence) out += Ink(line.range, Use.Syn)
        PaintKind.Fence, PaintKind.Rule, PaintKind.TableRule, PaintKind.Front -> out += Ink(line.range, Use.Syn)
        else -> Unit
    }
    for (run in line.runs) {
        val use = when (val kind = run.kind) {
            PaintRun.Kind.Code, PaintRun.Kind.Math -> Use.K2
            is PaintRun.Kind.Link, is PaintRun.Kind.Image -> Use.Link
            PaintRun.Kind.Tag -> Use.K1
            PaintRun.Kind.Html, PaintRun.Kind.Footnote -> Use.Syn
            is PaintRun.Kind.Ink -> kind.ink.use
            PaintRun.Kind.Strong, PaintRun.Kind.Emphasis -> Use.Heading
            else -> null
        }
        if (use != null) out += Ink(run.range, use)
    }
    line.bullet?.let { out += Ink(it.range, Use.K3) }
    if (line.kind !is PaintKind.Drawing) for (mark in line.hidden + line.shown) out += Ink(mark, Use.Syn)
    // 公式整个都是收着的，不能跟着记号淡下去。
    for (run in line.runs) if (run.kind is PaintRun.Kind.Formula) out += Ink(run.range, Use.K2)
    return out
}
