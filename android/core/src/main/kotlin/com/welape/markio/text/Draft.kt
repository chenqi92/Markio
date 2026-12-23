package com.welape.markio.text

/** 一篇正在写的文字：原文、撤销，和它现在的样子。只在一个线程上用。 */
class Draft(text: String) {
    internal val document = Document(text)
    private var known: String? = text

    private val done = ArrayList<Step>()
    private val undone = ArrayList<Step>()

    /** 上次打字是什么时候，光标停在哪里。空的是另起一步。 */
    private class Typed(val time: Double, val caret: Int)

    private var typed: Typed? = null

    /** 现在几点，单位是秒。测试里换成假的。 */
    var clock: () -> Double = { System.nanoTime() / 1e9 }

    /** 界面说过已经涂到屏幕上的，和刚给出去、还不知道涂了没有的。 */
    private var applied: Screen? = null
    private var offered: Screen? = null
    private var tickets = 0

    val text: String get() = known ?: document.string().also { known = it }

    /** 屏幕上已经改了，来说一声。连着打的字合成一步撤销。`isSameWord` 是输入法还在改刚才那个词，想多久都算一步。 */
    fun edit(range: Span, new: String, isSameWord: Boolean = false) {
        val start = range.start.coerceIn(0, document.count)
        val end = range.end.coerceIn(0, document.count)
        if (start == end && new.isEmpty()) return
        val patch = Step.Patch(start, document.string(Span(start, end)), new)
        change(listOf(patch))
        undone.clear()
        val now = clock()
        val isSoon = typed?.let { (isSameWord || now - it.time < PAUSE) && it.caret in patch.at..patch.end } ?: false
        typed = Typed(now, start + new.length)
        val joined = if (isSoon) done.lastOrNull()?.join(patch) else null
        if (joined != null) done[done.size - 1] = joined else remember(Step(listOf(patch)))
    }

    /** 字没变，可是屏幕上这一段重新放过，样子没了，下次要重涂。 */
    fun touch(range: Span) {
        applied?.edit(range, range.length)
        offered?.edit(range, range.length)
    }

    /** 按键或者点了按钮。空的就照系统平常的来。 */
    fun press(key: TextKey, select: Span): TextChange? {
        val typed = Page(document).press(key, select) ?: return null
        if (typed.edits.isEmpty()) return TextChange(emptyList(), typed.select)
        val step = Step(typed.edits.map { Step.Patch(it.range.start, document.string(it.range), it.text) })
        commit(step)
        return TextChange(step.edits, typed.select)
    }

    /** 整篇换成这样，只动不一样的地方，算一步撤销。一样就是空的。 */
    fun replace(new: String): TextChange? {
        val step = Step.between(text, new)
        if (step.patches.isEmpty()) return null
        commit(step)
        return TextChange(step.edits)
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
        typed = null
        return TextChange(step.edits, step.caret)
    }

    private fun commit(step: Step) {
        change(step.patches)
        undone.clear()
        typed = null
        remember(step)
    }

    private fun remember(step: Step) {
        done.add(step)
        if (done.size > MOST_STEPS) done.removeAt(0)
    }

    private fun change(patches: List<Step.Patch>) {
        known = null
        document.edit(patches)
        for (patch in patches.asReversed()) {
            applied?.edit(Span(patch.at, patch.end), patch.new.length)
            offered?.edit(Span(patch.at, patch.end), patch.new.length)
        }
    }

    // endregion

    /**
     * 从 `since` 那一次到现在，哪几行要重新涂。0 是整篇。
     *
     * `select` 是空的表示没在写，这时标记全收着。
     */
    fun paint(since: Int, select: Span?): Paint {
        if (offered?.ticket == since) applied = offered
        if (applied?.ticket != since) applied = null
        tickets++
        val now = Screen(document, tickets, select)
        offered = now
        return Paint(tickets, applied?.let { now.lines(it) } ?: now.lines())
    }

    private companion object {
        /** 连着打的字算一步，停下这么久就另起一步。 */
        const val PAUSE = 1.0
        const val MOST_STEPS = 2000
    }
}
