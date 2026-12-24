package com.welape.markio.ai

import com.welape.markio.text.Block
import com.welape.markio.text.Span
import com.welape.markio.text.TextEdit
import com.welape.markio.text.analyze

/** 做一件事之前看哪一段，做完了放在哪里。 */
object Aim {
    /** 给它看的那一段：选中的，没选就是光标所在的一段；整篇；光标前面。头尾的空行不算。 */
    fun range(task: Task, text: String, select: Span): Span = trimmed(
        when (task.on) {
            Task.On.PAGE -> Span(0, text.length)
            Task.On.BEFORE -> Span(0, select.end)
            Task.On.SELECTION -> if (select.isEmpty) passage(text, select.start) else select
        }, text, isHead = task.on != Task.On.BEFORE,
    )

    private fun trimmed(range: Span, text: String, isHead: Boolean): Span {
        var (start, end) = range
        while (end > start && text[end - 1].isWhitespace()) end--
        // 第一行的缩进留着，前面的空行不要。
        if (isHead) { var at = start; while (at < end && text[at].isWhitespace()) if (text[at++] == '\n') start = at }
        return Span(start, end)
    }

    /** 光标所在的一段。停在空行上的，是它上面那一段。 */
    fun passage(text: String, place: Int): Span {
        val at = place.coerceIn(0, text.length)
        val start = lineStart(text, at)
        val line = Span(start, text.indexOf('\n', at).let { if (it < 0) text.length else it })
        val blocks = analyze(text).blocks
        if (text.substring(line.start, line.end).isBlank()) return blocks.lastOrNull { it.range.end <= at }?.range ?: line
        return blocks.lastOrNull { at in it.range.start..it.range.end }?.range ?: line
    }

    /**
     * 等的时候正文也许动过，原来 [was] 里的那一段现在在 [now] 的哪里。说不清是空的，那就只能拷贝。
     *
     * 先比前后没动过的部分；两头都动过的，两边全文都只有这一处才算，不拿最近的一处去猜。
     */
    fun locate(was: String, range: Span, now: String): Span? {
        val most = minOf(was.length, now.length)
        var head = 0
        while (head < most && was[head] == now[head]) head++
        if (range.end <= head) return range
        var tail = 0
        while (tail < most && was[was.length - 1 - tail] == now[now.length - 1 - tail]) tail++
        val shift = now.length - was.length
        if (range.start >= was.length - tail) return Span(range.start + shift, range.end + shift)
        val old = was.substring(range.start, range.end)
        fun only(text: String) = text.indexOf(old).takeIf { old.isNotEmpty() && it >= 0 && text.indexOf(old, it + 1) < 0 }
        return if (only(was) == null) null else only(now)?.let { Span(it, it + old.length) }
    }

    /** 放在后面，要插在哪里：选到的那一行末尾。在表格、代码、公式、账号块、文件头里的，挪到那一整块后面。`isPlain` 是纯文字，没有这些。 */
    fun below(text: String, range: Span, isPlain: Boolean = false): Int {
        val end = range.end.coerceIn(0, text.length).let { if (it > range.start && text[it - 1] == '\n') it - 1 else it }
        val at = lineEnd(text, end)
        return if (isPlain) at else maxOf(at, solid(text, end)?.range?.end ?: at)
    }

    /** 一整块，到它最后一行的末尾为止。文件头没有种类。 */
    private class Solid(val kind: Block.Kind?, val range: Span)

    /** 这里在哪一块插不进东西的里面，不在就是空的。 */
    private fun solid(text: String, at: Int): Solid? {
        val about = analyze(text)
        fun own(range: Span) = Span(range.start, range.start + text.substring(range.start, range.end).trimEnd('\n', '\r').length).takeIf { at in it.start..it.end }
        about.front?.let { own(it.range) }?.let { return Solid(null, it) }
        return about.blocks.firstNotNullOfOrNull { block -> if (block.kind in SOLID) own(block.range)?.let { Solid(block.kind, it) } else null }
    }

    private fun lineStart(text: String, at: Int) = text.lastIndexOf('\n', at - 1) + 1
    private fun lineEnd(text: String, at: Int) = text.indexOf('\n', at).let { if (it < 0) text.length else if (it > 0 && text[it - 1] == '\r') it - 1 else it }

    /** 放在后面。接着写的从光标写起，[range] 的末尾就是光标；别的另起一段，不把一行从中间劈开。 */
    fun after(task: Task, new: String, text: String, range: Span, isPlain: Boolean = false): TextEdit = when (task.on) {
        Task.On.BEFORE -> onward(new.trim('\n'), text, range.end.coerceIn(0, text.length), isPlain)
        // 整篇的事放在最后面。
        Task.On.PAGE -> apart(new, text, text.trimEnd().length)
        Task.On.SELECTION -> apart(new, text, below(text, range, isPlain))
    }

    /** 从光标接着写。代码、公式里头原样接上；表格、文件头这些中间插不进东西的，放在那一整块后面。 */
    private fun onward(new: String, text: String, at: Int, isPlain: Boolean): TextEdit {
        val here = TextEdit(Span.at(at), new)
        if (isPlain || new.isEmpty()) return here
        val (start, end) = lineStart(text, at) to lineEnd(text, at)
        solid(text, at)?.let { own ->
            // 围栏那两行不能动，动了整块就散了。
            val isFence = (start <= own.range.start || end >= own.range.end) && FENCES.any(text.substring(start, end).trimStart(' ', '\t', '>')::startsWith)
            return if (own.kind in OPEN && !isFence) here else apart(new, text, own.range.end)
        }
        val (lead, rest) = text.substring(start, at) to text.substring(at, end)
        bare(lead, new)?.let { words ->
            // 记号后面已经写着字的，就插在那里。
            return TextEdit(Span.at(at), words + if (lead.isNotBlank() && rest.isNotBlank()) "" else gap(lead + words, text.substring(at)))
        }
        val (old, own) = mark(lead) to mark(new)
        // 标题、一条条的、一句话说完了的，都不把新的粘在同一行上。
        if (own != null || rest.isBlank() && (old == Mark.HEADING || isOver(lead))) {
            return TextEdit(Span.at(end), (if (old == own && own in CLOSE) "\n" else "\n\n") + new + gap(new, text.substring(end)))
        }
        val isTight = new.first().let { it.code < 128 && it.isLetterOrDigit() } && lead.last().let { it.code < 128 && (it.isLetterOrDigit() || it in ",;") }
        return if (isTight) TextEdit(here.range, " $new") else here
    }

    /** 一句话说完了。括号里头说完的也算，光有一个右括号的不算。 */
    private fun isOver(line: String) = line.trimEnd(')', '）').lastOrNull().let { it != null && it in ENDS }

    /** 这一行光标前面只有空白和记号的，要接上去的字：又写了一遍的记号去掉。写着字的是空的。 */
    private fun bare(lead: String, new: String): String? {
        var (rest, out) = lead.trimStart() to new
        while (rest.isNotEmpty()) {
            val mark = Mark.entries.firstNotNullOfOrNull { it.at(rest) } ?: return null
            rest = rest.substring(mark.length)
            Mark.entries.first { it.at(mark) != null }.at(out)?.let { out = out.substring(it.length) }
        }
        return out
    }

    /** 新写的和后面紧跟着的字之间隔开几行。两边都是一条条的，挨着就好。 */
    private fun gap(new: String, after: String): String {
        val rest = after.substringBefore('\n')
        val next = if (rest.isBlank()) after.substringAfter('\n', "").substringBefore('\n') else rest
        if (next.isBlank()) return ""
        val own = mark(new.substringAfterLast('\n'))
        return (if (rest.isBlank()) "" else "\n") + if (own in CLOSE && own == mark(next)) "" else "\n"
    }

    /** 行首的记号。 */
    private enum class Mark(regex: String) {
        QUOTE("> ?"), HEADING("#{1,6}[ \\t]+"), ITEM("(?:[-*+]|\\d{1,9}[.)])[ \\t]+"), BOX("\\[[ xX]][ \\t]+"), BLOCK("\\||```|~~~|\\$\\$");
        private val regex = Regex(regex)
        fun at(text: String) = regex.matchAt(text, 0)?.value
    }

    private fun mark(line: String) = line.trimStart().let { own -> Mark.entries.firstOrNull { it.at(own) != null } }

    /** 另起一段放在 [at] 后面，上下都隔开。 */
    private fun apart(new: String, text: String, at: Int): TextEdit {
        val rest = text.substring(at)
        val below = if (rest.isBlank() || rest.startsWith("\n\n") || rest.startsWith("\r\n\r\n")) "" else "\n"
        return TextEdit(Span.at(at), (if (at == 0) "" else "\n\n") + new.trim('\n') + below)
    }

    /** 放到光标处：空行就放在这一行，写着字的另起一段放在它后面。选着字的放在选中的后面，不盖掉。 */
    fun insert(new: String, text: String, select: Span, isPlain: Boolean = false): TextEdit {
        val at = select.end.coerceIn(0, text.length)
        val start = lineStart(text, at)
        val end = lineEnd(text, at)
        val below = below(text, select, isPlain)
        // 代码里的空行也还在代码里。
        if (!select.isEmpty || text.substring(start, end).isNotBlank() || below > end) return apart(new, text, below)
        val above = if (start <= 1 || text.substring(0, start).let { it.endsWith("\n\n") || it.endsWith("\n\r\n") }) "" else "\n"
        return TextEdit(Span(start, end), above + new.trim('\n') + (if (text.substring(end).let { it.isBlank() || it.startsWith("\n\n") || it.startsWith("\r\n\r\n") }) "" else "\n"))
    }

    /** 中间插进东西就坏掉的几种。 */
    private val SOLID = setOf(Block.Kind.TABLE, Block.Kind.CODE, Block.Kind.MATH, Block.Kind.DIAGRAM, Block.Kind.HTML, Block.Kind.CREDENTIAL)

    /** 里头还能接着写的几种。 */
    private val OPEN = setOf(Block.Kind.CODE, Block.Kind.MATH, Block.Kind.DIAGRAM)
    private val FENCES = listOf("```", "~~~", "$$")

    /** 一条挨着一条写的，中间不用空行。 */
    private val CLOSE = setOf(Mark.QUOTE, Mark.ITEM)
    private const val ENDS = "。！？.!?…”」』:："
}
