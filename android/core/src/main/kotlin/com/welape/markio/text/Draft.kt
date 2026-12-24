package com.welape.markio.text

/**
 * 一篇正在写的文字：原文、撤销，和它现在的样子。只在一个线程上用。
 *
 * [isPlain] 的只当一串字：不是 Markdown 的文件、太大的文件。不解析，也没有样子可涂。
 * `language` 是文件的扩展名或者语言的名字，成对、缩进、加注释照它来。
 */
class Draft(text: String, val isPlain: Boolean = false, language: String? = null) {
    internal val document = Document(text, isPlain)
    private val source = Source(language ?: if (isPlain) null else "markdown")
    private var known: String? = text
    private var index: LineIndex? = null

    private val done = ArrayList<Step>()
    private val undone = ArrayList<Step>()

    /** 上次打字是什么时候，几个光标各停在哪里。空的是另起一步。 */
    private class Last(val time: Double, val carets: IntArray)

    private var last: Last? = null

    /** 现在几点，单位是秒。测试里换成假的。 */
    var clock: () -> Double = { System.nanoTime() / 1e9 }

    /** 界面说过已经涂到屏幕上的，和刚给出去、还不知道涂了没有的。 */
    private var applied: Screen? = null
    private var offered: Screen? = null
    private var tickets = 0

    val text: String get() = known ?: document.string().also { known = it }

    /** 现在的文字，查找、跳转都在它上面算。再改一个字它就不能用了，要拿到别的线程上去的先 [Units.copy] 一份。 */
    val units: Units get() = document.text

    /** 每一行从哪里开始，头一次用到时才算，以后跟着改。 */
    val lines: LineIndex get() = index ?: LineIndex(document.text).also { index = it }

    private fun inside(range: Span): Span = Span(range.start.coerceIn(0, document.count), range.end.coerceIn(0, document.count))

    /** 屏幕上已经改了，来说一声。连着打的字合成一步撤销。`isSameWord` 是输入法还在改刚才那个词，想多久都算一步。 */
    fun edit(range: Span, new: String, isSameWord: Boolean = false) {
        val inside = inside(range)
        if (inside.isEmpty && new.isEmpty()) return
        type(Step(listOf(Step.Patch(inside.start, document.string(inside), new))), isSameWord)
    }

    /** 几处一起改，算一步撤销。几处不分先后，互相不能重叠；`before` 是改之前的光标，撤销时放回去。 */
    fun edit(change: TextChange, before: List<Span> = emptyList()) {
        commit(change.edits, before, change.carets)
    }

    /** 字没变，可是屏幕上这一段重新放过，样子没了，下次要重涂。 */
    fun touch(range: Span) {
        applied?.edit(range, range.length)
        offered?.edit(range, range.length)
    }

    // region 按键

    /** 源码视图里做一个动作：打字、退格、走动、加光标。只挪光标的没有要改的地方。 */
    fun act(action: CaretAction, carets: Carets): Acted {
        val now = carets.clamped(document.count)
        val before = now.ranges
        markdown(action, before)?.let { typed ->
            val after = Carets.of(listOf(typed.select))
            return Acted(commit(typed.edits, before, after.ranges), after)
        }
        val (edits, after) = now.act(action, document.text, source) { lines }
        if (edits.isNotEmpty() && (action is CaretAction.Type || action is CaretAction.Delete)) {
            val step = step(edits, before, after.ranges)
            type(step, isSameWord = false)
            return Acted(TextChange(step.edits, after.ranges), after)
        }
        return Acted(commit(edits, before, after.ranges), after)
    }

    /** Markdown 的列表、引用里只有一个光标时，回车和制表键照排版视图的规矩。 */
    private fun markdown(action: CaretAction, carets: List<Span>): Typed? {
        val caret = carets.singleOrNull()?.takeIf { source.isMarkdown } ?: return null
        val key = when (action) {
            CaretAction.Enter -> TextKey.Enter
            CaretAction.Tab -> TextKey.Tab
            CaretAction.BackTab -> TextKey.BackTab
            else -> return null
        }
        // 没有语法树的，只看光标前后连着的几行。
        val near = if (isPlain) document.text.paragraph(caret) else Span.at(0)
        val page = if (isPlain) Page(Document(document.string(near)), document.text.newline) else Page(document)
        val select = caret.shifted(-near.start)
        if (!page.holds(select)) return null
        val line = page[page.line(select.start)]
        if (line.isTable) return null
        if (if (key == TextKey.Enter) line.bullet == null && line.quote == 0 else line.level == 0 || line.isVerbatim) return null
        val typed = page.press(key, select) ?: return null
        return Typed(typed.edits.map { TextEdit(it.range.shifted(near.start), it.text) }, typed.select.shifted(near.start))
    }

    /** 按键或者点了按钮。空的就照系统平常的来。 */
    fun press(key: TextKey, select: Span): TextChange? {
        if (isPlain) return pressPlain(key, select)
        val typed = Page(document).press(key, select) ?: return null
        return commit(typed.edits, listOf(select), listOf(typed.select))
    }

    /** 先去掉 `typed` 那几个字，再在那里按 `key`，算一步撤销。空的按键就只去掉字。 */
    fun instead(key: TextKey?, typed: Span): TextChange {
        val old = text
        val rest = old.removeRange(typed.start, typed.end)
        val made = key?.let { Page(Document(rest)).press(it, Span.at(typed.start)) }
        val step = Step.between(old, if (made == null) rest else Edits.apply(made.edits, rest))
        return commit(step.edits, listOf(Span.at(typed.end)), listOf(made?.select ?: Span.at(typed.start)))
    }

    /** 一串字里只有回车接缩进、退格删掉空的一对特别。 */
    private fun pressPlain(key: TextKey, select: Span): TextChange? = when {
        key == TextKey.Enter -> act(CaretAction.Enter, Carets.of(listOf(select))).change
        key == TextKey.Backspace && select.isEmpty && Source.isPair(select.start, document.text) -> act(CaretAction.Delete(CaretStep.LEFT), Carets.of(listOf(select))).change
        else -> null
    }

    // endregion

    /** 整篇换成这样，只动不一样的地方，算一步撤销。一样就是空的。 */
    fun replace(new: String): TextChange? {
        val step = Step.between(text, new)
        if (step.patches.isEmpty()) return null
        commit(step)
        return TextChange(step.edits)
    }

    private fun step(edits: List<TextEdit>, before: List<Span>, after: List<Span>): Step =
        Step(edits.inOrder().map { Step.Patch(it.range.start, document.string(it.range), it.text) }, before, after)

    /** 几处一起改算一步。没有要改的不算，撤销的时候才不会按了没反应。 */
    private fun commit(edits: List<TextEdit>, before: List<Span>, after: List<Span>): TextChange {
        val step = step(edits, before, after)
        if (edits.isNotEmpty()) commit(step)
        return TextChange(step.edits, after)
    }

    // region 撤销

    val canUndo: Boolean get() = done.isNotEmpty()
    val canRedo: Boolean get() = undone.isNotEmpty()

    fun undo(): TextChange? = move(done, undone)?.let { go(it.inverse) }

    fun redo(): TextChange? = move(undone, done)?.let(::go)

    private fun move(from: ArrayList<Step>, to: ArrayList<Step>): Step? {
        if (from.isEmpty()) return null
        return from.removeAt(from.size - 1).also(to::add)
    }

    private fun go(step: Step): TextChange {
        change(step.patches)
        last = null
        return TextChange(step.edits, step.carets)
    }

    /** 打的字、退的格，接得上就和上一步算在一起。 */
    private fun type(step: Step, isSameWord: Boolean) {
        change(step.patches)
        undone.clear()
        val now = clock()
        val before = last
        val patches = step.patches
        // 补了另一半括号的，光标不在新字的后面。
        var shift = 0
        val carets = IntArray(patches.size) { index ->
            shift += patches[index].new.length - patches[index].old.length
            if (step.after.size == patches.size) step.after[index].end else patches[index].end + shift
        }
        last = Last(now, carets)
        val isSoon = before != null && (isSameWord || now - before.time < PAUSE) && before.carets.size == patches.size &&
            patches.indices.all { before.carets[it] in patches[it].at..patches[it].end }
        val joined = if (isSoon) done.lastOrNull()?.join(step) else null
        if (joined != null) done[done.size - 1] = joined else remember(step)
    }

    private fun commit(step: Step) {
        change(step.patches)
        undone.clear()
        last = null
        remember(step)
    }

    private fun remember(step: Step) {
        done.add(step)
        if (done.size > MOST_STEPS) done.removeAt(0)
        if (step.weight <= 1 shl 20) return
        var weight = step.weight.toLong()
        var first = done.size - 1
        while (first > 0) {
            weight += done[first - 1].weight
            if (weight > mostWeight) break
            first--
        }
        done.subList(0, first).clear()
    }

    private fun change(patches: List<Step.Patch>) {
        known = null
        document.edit(patches)
        index?.edit(patches.map { LineIndex.Change(Span(it.at, it.end), it.new.length) }, document.text)
        for (patch in patches.asReversed()) {
            applied?.edit(Span(patch.at, patch.end), patch.new.length)
            offered?.edit(Span(patch.at, patch.end), patch.new.length)
        }
    }

    // endregion
    // region 样子

    /**
     * 从 `since` 那一次到现在，哪几行要重新涂。0 是从头涂，长文先要 `first` 这一段，别的用 [paintedLines] 慢慢取。
     *
     * `select` 是空的表示没在写，这时标记全收着。
     */
    fun paint(since: Int, select: Span?, first: Span? = null): Paint {
        if (offered?.ticket == since) applied = offered
        if (applied?.ticket != since) applied = null
        tickets++
        if (isPlain) return Paint(tickets, emptyList())
        val now = Screen(document, tickets, select)
        offered = now
        return Paint(tickets, applied?.let { now.lines(it) } ?: first?.let { now.lines(inside(it)) } ?: now.lines())
    }

    /** 上一次给出去的样子里，`range` 碰到的几行。那以后改过字的是空的，要重新 [paint]。 */
    fun paintedLines(range: Span): List<PaintLine> = offered?.takeIf { !it.isTouched }?.lines(inside(range)).orEmpty()

    /** `range` 碰到的几行是什么，源码视图照它上色。和屏幕上涂到哪一次没有关系，随时能问。 */
    fun looks(range: Span): List<PaintLine> = if (isPlain) emptyList() else Screen(document, 0, null).lines(inside(range))

    // endregion

    private companion object {
        /** 连着打的字算一步，停下这么久就另起一步。 */
        const val PAUSE = 1.0
        const val MOST_STEPS = 2000

        /** 大文件整篇排一次序就是几千万个字，记得太多会把内存用完。 */
        val mostWeight = minOf(1L shl 27, Runtime.getRuntime().maxMemory() / 8)
    }
}

/** 光标所在的连着几行，前后隔着空行。再长也只要这么多行。 */
private fun Units.paragraph(range: Span): Span {
    fun isBlank(start: Int) = lineEnd(start).let { skipBlanks(start, it) == it }
    var from = lineStart(range.start)
    var to = lineEnd(range.end)
    for (step in 0 until NEAR_LINES) {
        if (from == 0) break
        val line = lineStart(before(from))
        if (isBlank(line)) break
        from = line
    }
    for (step in 0 until NEAR_LINES) {
        val line = lineAfter(to)
        if (line < 0 || isBlank(line)) break
        to = lineEnd(line)
    }
    return Span(from, to)
}

private const val NEAR_LINES = 200
