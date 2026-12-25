package com.welape.markio.editor

import android.graphics.Typeface
import android.text.Layout
import android.text.Spannable
import android.text.SpannableStringBuilder
import android.text.Spanned
import android.text.Spanned.SPAN_EXCLUSIVE_EXCLUSIVE
import android.text.Spanned.SPAN_INCLUSIVE_EXCLUSIVE
import android.text.Spanned.SPAN_INCLUSIVE_INCLUSIVE
import android.text.style.AlignmentSpan
import com.welape.markio.design.Use
import com.welape.markio.drawing.DiagramState
import com.welape.markio.text.CodeInk
import com.welape.markio.text.PaintBullet
import com.welape.markio.text.PaintKind
import com.welape.markio.text.PaintLine
import com.welape.markio.text.PaintRun
import com.welape.markio.text.Span
import com.welape.markio.text.shifted
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min
import kotlin.math.round

/** 把“这一行是什么”变成字体、颜色和行距，涂到文字上。原文一个字都不动。 */
class Styler(
    private val page: PageStyle,
    /** 图表画好了没有，给的是原文，和光标在不在里面。 */
    diagram: (String, Boolean) -> DiagramState = { _, _ -> DiagramState.Broken },
    /** 图有多大（第二个参数是写法里指定的宽度像素上限，如 `![图|300](…)`）。还没取到的先占一点地方。 */
    private val picture: (String, Float?) -> LineLook.Picture,
) {
    constructor(
        page: PageStyle,
        diagram: (String, Boolean) -> DiagramState = { _, _ -> DiagramState.Broken },
        picture: (String) -> LineLook.Picture,
    ) : this(page, diagram, { target, _ -> picture(target) })
    private val tables = Tables(page, ::lay)
    private val figures = Figures(page, diagram)

    /** `caret` 在放不下的表格里时，那一行露出原文来改。 */
    fun lay(lines: List<PaintLine>, text: Spannable, caret: Span) {
        for (line in lines) lay(line, text)
        val starts = lines.map { it.range.start }
        join(starts, text)
        var last = Span.at(-1)
        // 上下挨着的也看：旁边一行没了、不再是表格了，剩下的几行要重新对齐。
        for (start in starts) for (at in intArrayOf(text.line(start - 1).start, start, text.line(start).end)) {
            if (at in last || text.look(at)?.block != LineLook.Block.Table) continue
            last = text.whole(LineLook.Block.Table, at)
            tables.align(last, text, caret)
        }
    }

    /**
     * 整篇重新摆。几十行一段先摆好再接起来：往长文章里挂样子，挂一个就要理一遍全部的样子，一个个挂会越来越慢。
     *
     * 只在不连片的地方断开，圆角、表格都不会断在两段里。
     */
    fun lay(lines: List<PaintLine>, text: String, caret: Span): SpannableStringBuilder {
        val whole = SpannableStringBuilder()
        var from = 0
        while (from < lines.size) {
            var to = min(lines.size, from + 60)
            while (to < lines.size && (lines[to].kind != PaintKind.Gap || lines[to].quote > 0)) to++
            val start = lines[from].range.start
            val part = SpannableStringBuilder(text, start, lines[to - 1].range.end)
            lay(lines.subList(from, to).map { it.shifted(-start) }, part, Span((caret.start - start).coerceAtLeast(-1), (caret.end - start).coerceAtLeast(-1)))
            whole.append(part)
            from = to
        }
        return whole
    }

    /** 光标进出了放不下的表格的某一行。 */
    fun reopen(place: Int, text: Spannable, caret: Span) {
        if (text.look(place)?.isWrapped == true) tables.align(text.whole(LineLook.Block.Table, place), text, caret)
    }

    /** 图取来了，知道有多大了。 */
    fun fit(look: LineLook): LineLook {
        val old = look.picture ?: return look
        val reqPx = old.requestedWidthDp?.let { page.dp(it.toFloat()) }
        val new = picture(old.target, reqPx).copy(label = old.label, requestedWidthDp = old.requestedWidthDp)
        return look.copy(picture = new, above = room(new))
    }

    // region 一行

    private fun lay(raw: PaintLine, text: Spannable) {
        val (line, figure) = figures.of(raw)
        val (start, end) = line.range
        if (start == end) return
        val tail = if (text[end - 1] == '\n') end - 1 else end
        text.clear(start, end)
        val isFolded = (line.kind as? PaintKind.Drawing)?.isOpen?.not() ?: (tail > start && line.hidden.size == 1 && line.hidden[0] == Span(start, tail) && line.runs.none { it.kind is PaintRun.Kind.Formula })
        var look = LineLook(kind = line.kind, quote = line.quote, isFolded = isFolded, figure = figure)
        val ground = ground(line, look)
        look = ground.look

        val edge = line.quote * page.quoteStep + line.level * page.step
        val done = (line.bullet?.kind as? PaintBullet.Kind.Task)?.isDone == true
        val color = if (done) page.color(Use.Ink3) else page.color(ground.ink)
        var baseline = round(ground.height / 2 + PageStyle.middle(ground.size))
        // 字站在线上，大字也不压着线。
        if (page.isRuled) baseline = min(baseline, ground.height - page.lineHeight / 6 - ground.size * 0.2f)
        look = look.copy(
            edge = edge, indent = look.indent + edge, height = ground.height, baseline = baseline, size = ground.size, ink = color,
            bullet = line.bullet?.let {
                when (val kind = it.kind) {
                    PaintBullet.Kind.Dot -> LineLook.Bullet.Dot(line.level)
                    PaintBullet.Kind.Number -> LineLook.Bullet.Number(text.substring(it.range.start, it.range.end).trim())
                    is PaintBullet.Kind.Task -> LineLook.Bullet.Task(kind.isDone)
                }
            },
        )
        text.dress(Ground(ground.face, ground.size, color, ground.tracking, ground.isTabular), start, end)
        if (ground.isCentered) text.put(Center(), start, end)
        for (run in line.runs) if (run.kind !is PaintRun.Kind.Formula || line.hidden.none { run.range.start in it }) lay(run, inner(run.range, line.hidden), ground, text)
        applyHtmlUnderlines(line.runs, color, text)
        // 露着的公式、图表是要改的字，不是记号。
        if ((line.kind as? PaintKind.Drawing)?.isFence != false) for (mark in line.shown) if (line.runs.none { it.kind is PaintRun.Kind.Formula && it.range == mark }) text.put(Ink(page.color(Use.Syn)), mark.start, mark.end)
        val sums = sums(line, ground.size, page.width - look.indent, text)
        look = look.copy(hasSums = sums.isNotEmpty())
        for (mark in line.hidden) {
            // 挨着的记号并成了一段，公式自己占着的那几个字要让出来。
            var from = mark.start
            for (sum in sums) if (sum.start in mark.start until mark.end) {
                text.put(Folded(pad(mark, line)), from, sum.start)
                from = sum.end
            }
            text.put(Folded(pad(mark, line)), from, mark.end)
        }
        line.bullet?.let { text.put(Folded(), it.range.start, it.range.end) }
        // 表格里隔着竖线的两格不算挨着。
        if (ground.isProse) for (part in line.cells.map { it.range }.ifEmpty { listOf(Span(start, tail)) }) space(part, line, text)
        if (line.cells.isNotEmpty()) look = look.copy(plain = line.shifted(-start), cells = line.cells.map {
            LineLook.Cell(it.range.start - start, it.range.end - start, it.align, text.subSequence(it.range.start, it.range.end))
        })
        text.dress(row(look, page), start, end)
    }

    /** 收着的公式各自放好，返回它们各占哪几个字。 */
    private fun sums(line: PaintLine, size: Float, room: Float, text: Spannable): List<Span> = line.runs.mapNotNull { run ->
        if (run.kind !is PaintRun.Kind.Formula || line.hidden.none { run.range.start in it }) return@mapNotNull null
        text.put(figures.sum(run, size, room) ?: return@mapNotNull null, run.range.start, run.range.end)
        run.range
    }

    /** 行内代码的底色比字宽一点，两头收起来的标记正好让出这点地方。 */
    private fun pad(mark: Span, line: PaintLine): Float {
        val isBeside = line.runs.any { (it.kind == PaintRun.Kind.Code || it.kind == PaintRun.Kind.Math) && (it.range.start == mark.start || it.range.end == mark.end) }
        return if (isBeside) PageStyle.washPad(page.size) else 0f
    }

    /** 中文和西文、数字挨着的地方空开一点。 */
    private fun space(range: Span, line: PaintLine, text: Spannable) {
        val skip = (line.hidden + listOfNotNull(line.bullet?.range)).sortedBy { it.start }
        var next = 0
        var last = -1
        var before = Script.Other
        for (at in range.start until range.end) {
            while (next < skip.size && skip[next].end <= at) next++
            if (next < skip.size && at in skip[next]) continue
            val script = Script.of(text[at])
            if (script != before && script != Script.Other && before != Script.Other) text.put(Air(page.size * 0.16f), last, last + 1)
            last = at
            before = script
        }
    }

    /** 整行的样子。 */
    private data class Base(
        val face: Typeface,
        val size: Float,
        val ink: Use,
        val height: Float,
        val look: LineLook,
        val tracking: Float = 0f,
        val isTabular: Boolean = false,
        val isCentered: Boolean = false,
        /** 是不是平常的文章，中文和西文之间要空一点。 */
        val isProse: Boolean = true,
    )

    private fun ground(line: PaintLine, plain: LineLook): Base {
        val slots = page.skin.slots
        val size = page.size
        val look = if (line.quote > 0) plain.copy(block = LineLook.Block.Quote) else plain
        val body = Base(page.text(), size, if (line.quote > 0) Use.Ink2 else Use.Ink, page.lineHeight, look, page.skin.type.tracking * size)
        val code = Base(page.mono(), page.codeSize, Use.Ink, round(page.codeSize * 1.7f), look, isProse = false)
        val inset = page.dp(14f)
        return when (val kind = line.kind) {
            PaintKind.Gap -> body.copy(height = page.gap)
            PaintKind.Blank, PaintKind.Body -> body
            is PaintKind.Heading -> heading(kind.level, line.range.start == 0, body, slots.title)
            PaintKind.Code, PaintKind.Math -> code.copy(look = look.copy(block = LineLook.Block.Code, indent = inset))
            PaintKind.Fence -> code.copy(look = look.copy(block = LineLook.Block.Code, indent = inset), ink = Use.Syn, height = if (look.isFolded) page.dp(10f) else code.height)
            is PaintKind.Drawing -> if (kind.isOpen) {
                code.copy(look = look.copy(block = LineLook.Block.Code, indent = inset, below = figures.room(look.figure)), ink = if (kind.isFence) Use.Syn else Use.Ink)
            } else {
                // 收着的几行每行还占一点，从图上面空着的里头扣。
                val less = if (kind.isFirst) kind.source.count { it == '\n' } + (if (kind.isFence) 3f else 1f) else 0f
                code.copy(look = look.copy(above = figures.room(look.figure, less)), ink = Use.Syn, height = 1f)
            }
            PaintKind.Credential -> code.copy(look = look.copy(block = LineLook.Block.Credential, indent = inset))
            PaintKind.Front -> code.copy(look = look.copy(block = LineLook.Block.Front, indent = inset), ink = Use.Ink3)
            PaintKind.Html -> code.copy(ink = Use.Ink3)
            PaintKind.TableHead, PaintKind.Table -> {
                val isHead = kind == PaintKind.TableHead
                body.copy(
                    face = page.text(if (isHead) 600 else 400), size = round(size * 0.94f), ink = if (isHead) Use.Ink2 else Use.Ink,
                    height = round(page.lineHeight * 1.18f), look = look.copy(block = LineLook.Block.Table), isTabular = true,
                )
            }
            PaintKind.TableRule -> code.copy(look = look.copy(block = LineLook.Block.Table), ink = Use.Syn, height = if (look.isFolded) 1f else code.height)
            PaintKind.Rule -> body.copy(ink = Use.Syn)
            is PaintKind.Picture -> {
                val (cleanLabel, reqWidthDp) = parsePictureLabelAndWidth(kind.label)
                val reqPx = reqWidthDp?.let { page.dp(it.toFloat()) }
                val own = picture(kind.target, reqPx).copy(label = cleanLabel, requestedWidthDp = reqWidthDp)
                code.copy(look = look.copy(picture = own, above = room(own)), ink = Use.Syn, height = if (look.isFolded) page.dp(4f) else code.height)
            }
            is PaintKind.Callout -> body.copy(face = page.text(600), ink = Use.Ink, look = look.copy(block = LineLook.Block.Callout(kind.kind), indent = page.step))
            PaintKind.Footnote -> body.copy(size = round(size * 0.9f), ink = Use.Ink2)
        }
    }

    private fun heading(level: Int, isTop: Boolean, body: Base, slot: String): Base {
        val own = page.headingSize(level)
        val base = body.copy(
            face = page.heading(level), size = own, ink = Use.Heading, height = round(own * if (level == 1) 1.28f else 1.45f),
            tracking = page.skin.type.tracking * own, isCentered = level == 1 && slot == "center",
        )
        if (slot == "band" && level == 1 && isTop) return base.copy(ink = Use.BarInk, look = body.look.copy(isBand = true, below = page.dp(24f)))
        val above = if (isTop) 0f else round(page.size * when (level) { 1 -> 1.4f; 2 -> 1.2f; 3 -> 0.6f; else -> 0.3f })
        if (!page.isRuled) return base.copy(look = body.look.copy(above = above, below = if (level == 1) round(page.size * 0.2f) else 0f))
        // 占整数行，前后空一行，后面的字才还落在线上。
        return base.copy(height = page.lineHeight * ceil(own * 1.15f / page.lineHeight), look = body.look.copy(above = if (above > 0) page.lineHeight else 0f))
    }

    private fun room(picture: LineLook.Picture): Float = when {
        picture.height <= 0 -> 0f
        picture.label.isEmpty() || picture.isInk -> picture.height + page.dp(4f)
        else -> picture.height + page.lineHeight
    }

    // endregion

    // region 行里的几个字

    /** 去掉两头收起来的标记，底色、圆点只落在看得见的字上。 */
    private fun inner(range: Span, hidden: List<Span>): Span {
        val start = hidden.firstOrNull { it.start == range.start }?.end ?: range.start
        val end = hidden.lastOrNull { it.end == range.end }?.start ?: range.end
        return if (start <= end) Span(start, end) else range
    }

    private fun lay(run: PaintRun, range: Span, ground: Base, text: Spannable) {
        val (start, end) = range
        when (val kind = run.kind) {
            PaintRun.Kind.Strong -> text.put(Face(weight = 650), start, end)
            PaintRun.Kind.Emphasis -> emphasise(start, end, ground, text)
            PaintRun.Kind.Strike -> text.put(Ink(page.color(Use.Ink3), isStruck = true), start, end)
            PaintRun.Kind.Highlight -> text.put(Wash(Use.Mark, ground.size), start, end)
            // 露着原文的公式和行内代码一个样，收着的已经画成公式了。
            PaintRun.Kind.Code, PaintRun.Kind.Math, is PaintRun.Kind.Formula -> {
                val size = round(ground.size * 0.88f)
                text.put(Face(page.mono(), size), start, end)
                text.put(Wash(Use.Sunk, size), start, end)
            }
            PaintRun.Kind.Html -> text.put(Ink(page.color(Use.Ink3)), start, end)
            is PaintRun.Kind.Ink -> text.put(Ink(page.color(kind.ink.use)), start, end)
            PaintRun.Kind.Tag, PaintRun.Kind.Footnote, is PaintRun.Kind.Image -> text.put(Ink(page.color(Use.Link)), start, end)
            is PaintRun.Kind.Link -> {
                val color = page.color(Use.Link)
                text.put(Ink(color, line = if (page.skin.slots.link == "underline") color and 0xFFFFFF or (0x73 shl 24) else null), start, end)
                text.put(Leads(Goal(kind.target, kind.anchor, kind.isExternal)), start, end)
            }
        }
    }

    /** 识别成对的 `<u>…</u>` HTML 标签，给夹在中间的文字画下划线。 */
    private fun applyHtmlUnderlines(runs: List<PaintRun>, textColor: Int, text: Spannable) {
        var openEnd = -1
        for (run in runs) {
            if (run.kind != PaintRun.Kind.Html) continue
            val tag = text.subSequence(run.range.start, run.range.end).toString().lowercase()
            if (tag == "<u>") {
                openEnd = run.range.end
            } else if (tag == "</u>" && openEnd >= 0 && openEnd < run.range.start) {
                text.put(Ink(textColor, line = textColor), openEnd, run.range.start)
                openEnd = -1
            }
        }
    }

    /** 中文加点，西文才斜过来：汉字没有斜体，硬斜很难看。 */
    private fun emphasise(start: Int, end: Int, ground: Base, text: Spannable) {
        text.put(Dots(ground.size, page.color(ground.ink)), start, end)
        var from = start
        while (from < end) {
            val isHan = Script.of(text[from]) == Script.Han
            var to = from + 1
            while (to < end && (Script.of(text[to]) == Script.Han) == isHan) to++
            if (!isHan) text.put(Face(isLeaning = true), from, to)
            from = to
        }
    }

    // endregion

    // region 连成一片的几行

    /** 重涂过的几行和上下相邻的行是不是同一片，决定圆角、竖线和外边的线画在哪里。 */
    private fun join(starts: List<Int>, text: Spannable) {
        val touched = LinkedHashSet<Int>()
        for (start in starts) {
            var at = start
            settle(at, text)
            touched += at
            // 提示块的头一行变了，下面几行跟着变。
            do {
                at = text.line(at).end
                touched += at
            } while (settle(at, text))
        }
        val done = HashSet<Int>()
        for (start in touched) for (at in intArrayOf(text.line(start - 1).start, start)) if (done.add(at)) edge(at, text)
    }

    /** 引用里的一行，要看上面才知道是不是在提示块里。返回有没有变。 */
    private fun settle(start: Int, text: Spannable): Boolean {
        val own = text.look(start) ?: return false
        if (own.quote == 0 || own.kind is PaintKind.Callout) return false
        if (own.block != LineLook.Block.Quote && own.block !is LineLook.Block.Callout) return false
        val before = text.look(start - 1)
        val block = before?.takeIf { it.quote == own.quote }?.block as? LineLook.Block.Callout ?: LineLook.Block.Quote
        if (block == own.block) return false
        text.set(own.copy(block = block), start, page)
        return true
    }

    private fun edge(start: Int, text: Spannable) {
        val own = text.look(start)?.takeIf { it.block != null } ?: return
        val after = text.look(text.line(start).end)
        fun isSame(other: LineLook?) = other?.block == own.block && other?.quote == own.quote
        val isFirst = own.kind is PaintKind.Callout || !isSame(text.look(start - 1))
        val isLast = !isSame(after) || after?.kind is PaintKind.Callout
        if (isFirst != own.isFirst || isLast != own.isLast) text.set(own.copy(isFirst = isFirst, isLast = isLast), start, page)
    }

    // endregion
}

private enum class Script {
    Han, Latin, Other;

    companion object {
        fun of(unit: Char): Script = when (unit.code) {
            in 0x30..0x39, in 0x41..0x5A, in 0x61..0x7A, in 0xC0..0x24F, in 0x370..0x52F -> Latin
            // 汉字、假名、谚文；标点自己带着空，不算。
            in 0x3041..0x30FF, in 0x3400..0x4DBF, in 0x4E00..0x9FFF, in 0xAC00..0xD7A3, in 0xF900..0xFAFF, in 0xD840..0xD87F, in 0xDC00..0xDFFF -> Han
            else -> Other
        }
    }
}

/** 大标题居中。 */
private class Center : AlignmentSpan, Own {
    override fun getAlignment() = Layout.Alignment.ALIGN_CENTER
}

/** 一片底色的上下内边距。 */
internal fun PageStyle.pad(look: LineLook): Float = when (look.block) {
    LineLook.Block.Code -> dp(if (look.kind == PaintKind.Fence && look.isFolded) 4f else 13f)
    LineLook.Block.Credential, LineLook.Block.Front -> dp(13f)
    is LineLook.Block.Callout -> dp(11f)
    LineLook.Block.Quote -> if (skin.slots.quote == "box") dp(13f) else 0f
    else -> 0f
}

internal fun Spannable.put(span: Any, start: Int, end: Int) {
    if (start < end) setSpan(span, start, end, SPAN_EXCLUSIVE_EXCLUSIVE)
}

/** 整行的样子。在行首、篇末接着打字，新字先跟着这一行，等重涂的时候不会跳一下。 */
internal fun Spannable.dress(span: Any, start: Int, end: Int) {
    val isOpen = end == length && this[end - 1] != '\n'
    setSpan(span, start, end, if (isOpen) SPAN_INCLUSIVE_INCLUSIVE else SPAN_INCLUSIVE_EXCLUSIVE)
}

/** 去掉我们自己挂的。跨到旁边一行去的只收回这一段：在行首插进一整行，原来那行没变，不会再涂，样子得给它留着。 */
internal fun Spannable.clear(start: Int, end: Int) {
    for (span in getSpans(start, end, Own::class.java)) {
        val (from, to) = getSpanStart(span) to getSpanEnd(span)
        when {
            from >= end || to <= start -> Unit
            from >= start && to > end -> setSpan(span, end, to, getSpanFlags(span))
            from < start && to <= end -> setSpan(span, from, start, getSpanFlags(span))
            else -> removeSpan(span)
        }
    }
}

internal fun Spannable.look(place: Int): LineLook? = row(place)?.look

internal fun CharSequence.row(place: Int): Row? {
    if (this !is Spanned || place < 0 || place >= length) return null
    return getSpans(place, place + 1, Row::class.java).firstOrNull { getSpanStart(it) <= place && getSpanEnd(it) > place }
}

internal fun Spannable.set(look: LineLook, start: Int, page: PageStyle) {
    val line = line(start)
    row(start)?.let(::removeSpan)
    dress(row(look, page), line.start, line.end)
}

private fun row(look: LineLook, page: PageStyle) = Row(look, page.pad(look), if (page.isRuled) page.lineHeight else 0f)

/** `place` 所在的一行，含换行符。 */
internal fun CharSequence.line(place: Int): Span {
    val at = place.coerceIn(0, length)
    var start = at
    while (start > 0 && this[start - 1] != '\n') start--
    var end = at
    while (end < length && this[end] != '\n') end++
    return Span(start, min(length, end + 1))
}

/** `place` 所在的那一片从哪里到哪里。 */
internal fun Spannable.whole(block: LineLook.Block, place: Int): Span {
    var (start, end) = line(place)
    while (start > 0 && look(start - 1)?.block == block) start = line(start - 1).start
    while (end < length && look(end)?.block == block) end = max(end + 1, line(end).end)
    return Span(start, min(end, length))
}

/** 代码里分的几样，各用主题的哪个颜色。 */
internal val CodeInk.use: Use
    get() = when (this) {
        CodeInk.KEYWORD -> Use.K1
        CodeInk.STRING -> Use.K2
        CodeInk.NAME -> Use.K3
        CodeInk.NUMBER -> Use.K4
        CodeInk.COMMENT -> Use.K5
    }
