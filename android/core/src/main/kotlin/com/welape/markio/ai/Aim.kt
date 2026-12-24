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
        val start = text.lastIndexOf('\n', at - 1) + 1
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
        if (isPlain) return at
        val about = analyze(text)
        val whole = about.front?.range?.takeIf { end in it.start until it.end } ?: about.blocks.firstOrNull { it.kind in SOLID && end in it.range.start until maxOf(it.range.end, it.range.start + 1) }?.range ?: return at
        return maxOf(at, whole.start + text.substring(whole.start, whole.end).trimEnd('\n', '\r').length)
    }

    private fun lineEnd(text: String, at: Int) = text.indexOf('\n', at).let { if (it < 0) text.length else if (it > 0 && text[it - 1] == '\r') it - 1 else it }

    /** 放在后面。接着写的紧跟着光标；别的另起一段，不把一行从中间劈开。 */
    fun after(task: Task, new: String, text: String, range: Span, isPlain: Boolean = false): TextEdit {
        val end = range.end.coerceIn(0, text.length)
        if (task.on == Task.On.BEFORE) {
            val last = text.substring(0, end).trimEnd('\n', '\r')
            val isLineOver = last.length < end || last.isEmpty() || last.last() in ENDS
            return TextEdit(Span.at(end), if (last.length < end || last.isEmpty()) new else if (isLineOver) "\n\n" + new else new)
        }
        // 整篇的事放在最后面。
        return apart(new, text, if (task.on == Task.On.PAGE) text.trimEnd().length else below(text, range, isPlain))
    }

    /** 另起一段放在 [at] 后面，上下都隔开。 */
    private fun apart(new: String, text: String, at: Int): TextEdit {
        val rest = text.substring(at)
        val below = if (rest.isBlank() || rest.startsWith("\n\n") || rest.startsWith("\r\n\r\n")) "" else "\n"
        return TextEdit(Span.at(at), (if (at == 0) "" else "\n\n") + new.trim('\n') + below)
    }

    /** 放到光标处：空行就放在这一行，写着字的另起一段放在它后面。选着字的放在选中的后面，不盖掉。 */
    fun insert(new: String, text: String, select: Span, isPlain: Boolean = false): TextEdit {
        val at = select.end.coerceIn(0, text.length)
        val start = text.lastIndexOf('\n', at - 1) + 1
        val end = lineEnd(text, at)
        val below = below(text, select, isPlain)
        // 代码里的空行也还在代码里。
        if (!select.isEmpty || text.substring(start, end).isNotBlank() || below > end) return apart(new, text, below)
        val above = if (start <= 1 || text.substring(0, start).let { it.endsWith("\n\n") || it.endsWith("\n\r\n") }) "" else "\n"
        return TextEdit(Span(start, end), above + new.trim('\n') + (if (text.substring(end).let { it.isBlank() || it.startsWith("\n\n") || it.startsWith("\r\n\r\n") }) "" else "\n"))
    }

    /** 中间插进东西就坏掉的几种。 */
    private val SOLID = setOf(Block.Kind.TABLE, Block.Kind.CODE, Block.Kind.MATH, Block.Kind.DIAGRAM, Block.Kind.HTML, Block.Kind.CREDENTIAL)
    private const val ENDS = "。！？!?…”」』:："
}
