package com.welape.markio.text

/**
 * 照正则在文字里试。
 *
 * 不用系统自带的那一套：它一旦来回试起来就叫不停，也没有办法说最多试多少次，写得不巧的一句话就能把应用卡死；
 * 各版安卓带的又不一样。这里每一步都数着，随时能停，要记的也放在自己开的地方，不会把线程的栈撑破。
 */
internal class Machine(rule: Rule, private val groups: Int) {
    /** 试得太多了，或者要记的太多了。 */
    private object Overrun : RuntimeException() {
        private fun readResolve(): Any = Overrun
        override fun fillInStackTrace(): Throwable = this
    }

    private val heads = rule.heads()
    private val code: IntArray
    private val letters = ArrayList<Letters>()

    /** 前面是每一组的头尾，后面是每个循环走了几圈、上一圈从哪里开始。 */
    private var slots = groups * 2 + 2

    init {
        val out = Code()
        out.write(rule)
        out.add(DONE)
        code = out.list.copyOf(out.size)
    }

    // region 编

    /** 编成一步一步的。 */
    private inner class Code {
        var list = IntArray(64)
        var size = 0

        fun add(vararg steps: Int) {
            if (size + steps.size > list.size) list = list.copyOf(maxOf(list.size * 2, size + steps.size))
            steps.copyInto(list, size)
            size += steps.size
        }

        /** 往后跳多远要等后面的编完才知道，先空着。 */
        private fun jump(step: Int): Int {
            add(step, 0)
            return size - 1
        }

        private fun land(hole: Int) {
            list[hole] = size
        }

        private fun letter(rule: Rule.Letter) {
            if (rule.only != null) add(if (rule.isCaseBlind) FOLD else UNIT, rule.only.code) else add(LETTER, letters.size).also { letters.add(rule.test) }
        }

        fun write(rule: Rule) {
            when (rule) {
                is Rule.Letter -> letter(rule)
                is Rule.Break -> add(if (rule.isAny) ANY_BREAK else BREAK)
                is Rule.At -> add(AT, rule.spot.ordinal)
                is Rule.Row -> rule.items.forEach(::write)
                is Rule.Choice -> {
                    val ends = ArrayList<Int>()
                    rule.items.forEachIndexed { index, item ->
                        if (index == rule.items.size - 1) return@forEachIndexed write(item)
                        val other = jump(TRY)
                        write(item)
                        ends.add(jump(GO))
                        land(other)
                    }
                    ends.forEach(::land)
                }
                is Rule.Group -> {
                    add(KEEP, rule.number * 2)
                    write(rule.inner)
                    add(KEEP, rule.number * 2 + 1)
                }
                is Rule.Firm -> inside(FIRM, rule.inner)
                is Rule.Look -> if (rule.isBehind) behind(rule) else inside(if (rule.isNot) NOT_AHEAD else AHEAD, rule.inner)
                is Rule.Same -> add(if (rule.isCaseBlind) SAME_FOLD else SAME, rule.number * 2)
                is Rule.Times -> times(rule)
            }
        }

        /** 单独走的一小段，走完接着走后面的。 */
        private fun inside(step: Int, rule: Rule) {
            val hole = jump(step)
            write(rule)
            add(DONE)
            land(hole)
        }

        /** 往后看的，从最近的起点试起，要正好停在现在这里。 */
        private fun behind(rule: Rule.Look) {
            val reach = rule.inner.reach()
            val slot = slots++
            add(if (rule.isNot) NOT_BEHIND else BEHIND, 0, slot, reach.least, reach.most!!)
            val hole = size - 4
            write(rule.inner)
            add(HERE, slot, DONE)
            land(hole)
        }

        private fun times(rule: Rule.Times) {
            val inner = rule.inner
            if (rule.most == 0) return
            if (inner is Rule.Letter) {
                add(RUN)
                letter(inner)
                return add(rule.least, rule.most, rule.way.ordinal)
            }
            if (rule.way == Rule.Way.FIRM) return inside(FIRM, Rule.Times(inner, rule.least, rule.most, Rule.Way.MOST))
            val isLazy = rule.way == Rule.Way.LEAST
            if (rule.least == 0 && rule.most == 1) {
                val hole = jump(if (isLazy) TRY_LATER else TRY)
                write(inner)
                return land(hole)
            }
            if (rule.least <= 1 && rule.most == Rule.ENDLESS && inner.reach().least > 0) {
                // 每一圈都会往前走的，不用数圈，也不用看有没有原地打转。
                val hole = if (rule.least == 0) jump(if (isLazy) TRY_LATER else TRY) else -1
                val start = size
                write(inner)
                add(if (isLazy) TRY else TRY_LATER, start)
                if (hole >= 0) land(hole)
                return
            }
            val slot = slots
            slots += 2
            add(LOOP_START, slot)
            val start = size
            add(LOOP, slot, rule.least, rule.most, if (isLazy) 1 else 0, 0)
            val hole = size - 1
            write(inner)
            add(GO, start)
            land(hole)
        }
    }

    // endregion
    // region 找

    /**
     * 从前往后，互不重叠，加进 `hits`，到 `most` 处为止。只在 `range` 里面找，外面的看得见。
     *
     * 试得太多了是假，那时已经找到的都在 `hits` 里。`check` 隔一会儿叫一次，不要了就在里面抛。
     */
    fun find(text: Units, range: Span, most: Int, hits: ArrayList<Hit>, check: () -> Unit): Boolean = text.bare { chars, base -> Search(text, chars, base, range.end, check).run(range.start, most, hits) }

    private inner class Search(private val text: Units, private val chars: CharArray, private val base: Int, private val end: Int, private val check: () -> Unit) {
        private val slots = IntArray(this@Machine.slots) { -1 }
        private var stack = IntArray(1024)
        private var top = 0

        /** 还能走多少步才要停下来问一声，和这一处已经走了多少。 */
        private var rest = BREATH
        private var spent = 0L
        private val longest = maxOf(MOST_STEPS, 8L * text.count)

        private fun breathe() {
            check()
            spent += BREATH - rest
            rest = BREATH
            if (spent > longest) throw Overrun
        }

        fun run(from: Int, most: Int, hits: ArrayList<Hit>): Boolean {
            var at = from
            try {
                while (at <= end && hits.size < most) {
                    if (heads != null) {
                        val stop = minOf(end, at + BREATH)
                        while (at < stop && !heads.has(chars[base + at])) at++
                        if (at == end) break
                        if (at == stop) {
                            check()
                            continue
                        }
                    }
                    spent = 0
                    val stop = go(0, at, end)
                    if (stop < 0) {
                        at += width(text.codeAt(at))
                        continue
                    }
                    val found = Span(at, stop)
                    // 没有字的一处，前后两段都会找到。
                    if (hits.lastOrNull()?.range != found) hits.add(Hit(found, List(groups) { group(it + 1) }))
                    slots.fill(-1)
                    top = 0
                    at = if (stop > at) stop else at + width(text.codeAt(at))
                }
                return true
            } catch (_: Overrun) {
                return false
            }
        }

        private fun group(number: Int): Span? {
            val start = slots[number * 2]
            val stop = slots[number * 2 + 1]
            return if (start < 0 || stop < start) null else Span(start, stop)
        }

        /** 记一步：`kind` 见下面几种，倒回来时从上往下拆。 */
        private fun push(kind: Int, a: Int, b: Int, c: Int) {
            if (top + 4 > stack.size) {
                if (stack.size >= MOST_KEPT) throw Overrun
                stack = stack.copyOf(stack.size * 2)
            }
            stack[top] = kind
            stack[top + 1] = a
            stack[top + 2] = b
            stack[top + 3] = c
            top += 4
        }

        private fun put(slot: Int, value: Int) {
            push(OLD, slot, slots[slot], 0)
            slots[slot] = value
        }

        /** 从第 `pc` 步、第 `from` 个字走起，走到 [DONE] 给出停在哪里，走不通是 -1。`limit` 是最多吃到哪里。 */
        private fun go(pc: Int, from: Int, limit: Int): Int {
            val floor = top
            val code = code
            var step = pc
            var at = from
            while (true) {
                if (--rest < 0) breathe()
                var isStuck = false
                when (code[step]) {
                    DONE -> return at
                    UNIT, FOLD, LETTER -> {
                        val next = one(step, at, limit)
                        if (next < 0) isStuck = true else at = next
                        step += 2
                    }
                    BREAK, ANY_BREAK -> {
                        val next = lineBreak(at, limit, code[step] == ANY_BREAK)
                        if (next < 0) isStuck = true else at = next
                        step++
                    }
                    AT -> {
                        isStuck = !isAt(at, spots[code[step + 1]])
                        step += 2
                    }
                    HERE -> {
                        isStuck = at != slots[code[step + 1]]
                        step += 2
                    }
                    GO -> step = code[step + 1]
                    TRY -> {
                        push(CHOICE, code[step + 1], at, 0)
                        step += 2
                    }
                    TRY_LATER -> {
                        push(CHOICE, step + 2, at, 0)
                        step = code[step + 1]
                    }
                    KEEP -> {
                        put(code[step + 1], at)
                        step += 2
                    }
                    SAME, SAME_FOLD -> {
                        val next = same(code[step + 1], at, limit, code[step] == SAME_FOLD)
                        if (next < 0) isStuck = true else at = next
                        step += 2
                    }
                    RUN -> {
                        val least = code[step + 3]
                        val most = code[step + 4]
                        val way = code[step + 5]
                        val near = many(step + 1, at, limit, least)
                        if (near < 0) {
                            isStuck = true
                        } else if (way == LEAST) {
                            push(MORE, step, near, least)
                            at = near
                            step += 6
                        } else {
                            val far = manyMost(step + 1, near, limit, if (most == Rule.ENDLESS) most else most - least)
                            if (far > near && way == MOST) push(FEWER, step + 6, far, near)
                            at = far
                            step += 6
                        }
                    }
                    LOOP_START -> {
                        put(code[step + 1], 0)
                        put(code[step + 1] + 1, -1)
                        step += 2
                    }
                    LOOP -> {
                        val slot = code[step + 1]
                        val count = slots[slot]
                        val exit = code[step + 5]
                        // 上一圈一个字也没吃，再转也是一样。
                        val isIdle = count > 0 && slots[slot + 1] == at
                        when {
                            isIdle || count >= code[step + 3] -> step = exit
                            count >= code[step + 2] && code[step + 4] == 1 -> {
                                push(TURN, step, at, 0)
                                step = exit
                            }
                            else -> {
                                if (count >= code[step + 2]) push(CHOICE, exit, at, 0)
                                put(slot, count + 1)
                                put(slot + 1, at)
                                step += 6
                            }
                        }
                    }
                    FIRM, AHEAD -> {
                        val before = top
                        val stop = go(step + 2, at, if (code[step] == FIRM) limit else text.count)
                        if (stop < 0) {
                            isStuck = true
                        } else {
                            settle(before)
                            if (code[step] == FIRM) at = stop
                            step = code[step + 1]
                        }
                    }
                    NOT_AHEAD -> {
                        val before = top
                        if (go(step + 2, at, text.count) < 0) {
                            step = code[step + 1]
                        } else {
                            undo(before)
                            isStuck = true
                        }
                    }
                    BEHIND, NOT_BEHIND -> {
                        val before = top
                        val isFound = behind(step, at)
                        if (code[step] == NOT_BEHIND) {
                            if (isFound) undo(before)
                            if (isFound) isStuck = true else step = code[step + 1]
                        } else if (isFound) {
                            settle(before)
                            step = code[step + 1]
                        } else {
                            isStuck = true
                        }
                    }
                }
                if (!isStuck) continue

                // 走不通了，倒回最近一个还有别的走法的地方。
                while (true) {
                    if (top == floor) return -1
                    top -= 4
                    val a = stack[top + 1]
                    val b = stack[top + 2]
                    val c = stack[top + 3]
                    when (stack[top]) {
                        OLD -> {
                            slots[a] = b
                            continue
                        }
                        CHOICE -> {
                            step = a
                            at = b
                        }
                        // 少吃一个字。后面要的是定好的一个字，就直接退到有它的地方。
                        FEWER -> {
                            var place = b - 1
                            if (place > c && chars[base + place].isLowSurrogate() && chars[base + place - 1].isHighSurrogate()) place--
                            if (code[a] == UNIT) {
                                val want = code[a + 1]
                                while (place > c && chars[base + place].code != want) place--
                                rest -= b - place
                            }
                            if (place > c) push(FEWER, a, place, c)
                            step = a
                            at = place
                        }
                        // 多吃一个字。
                        MORE -> {
                            val next = if (c < code[a + 4]) many(a + 1, b, limit, 1) else -1
                            if (next < 0) continue
                            push(MORE, a, next, c + 1)
                            step = a + 6
                            at = next
                        }
                        // 再转一圈。
                        TURN -> {
                            val slot = code[a + 1]
                            put(slot, slots[slot] + 1)
                            put(slot + 1, b)
                            step = a + 6
                            at = b
                        }
                    }
                    break
                }
            }
        }

        private fun behind(step: Int, at: Int): Boolean {
            slots[code[step + 2]] = at
            for (count in code[step + 3]..minOf(code[step + 4], at)) if (!text.isInside(at - count) && go(step + 5, at - count, at) >= 0) return true
            return false
        }

        /** 里面试出来了就不再换，只留下几组记在哪里，好在倒回来时放回去。 */
        private fun settle(from: Int) {
            var to = from
            for (at in from until top step 4) {
                if (stack[at] != OLD) continue
                if (at != to) System.arraycopy(stack, at, stack, to, 4)
                to += 4
            }
            top = to
        }

        private fun undo(from: Int) {
            while (top > from) {
                top -= 4
                if (stack[top] == OLD) slots[stack[top + 1]] = stack[top + 2]
            }
        }

        // 一个字

        /** 过了这个字是哪里，对不上是 -1。 */
        private fun letter(want: Letters, at: Int, limit: Int): Int {
            if (at >= limit) return -1
            val unit = chars[base + at]
            if (!unit.isSurrogate()) return if (want.has(unit)) at + 1 else -1
            val code = text.codeAt(at)
            val next = at + width(code)
            return if (next <= limit && want.holds(code)) next else -1
        }

        /** 第 `step` 步写着要哪个字。连着要 `count` 个，给出过了以后在哪里。 */
        private fun many(step: Int, from: Int, limit: Int, count: Int): Int {
            var at = from
            repeat(count) {
                at = one(step, at, limit)
                if (at < 0) return -1
            }
            rest -= count
            return at
        }

        private fun one(step: Int, at: Int, limit: Int): Int = when (code[step]) {
            UNIT -> if (at < limit && chars[base + at].code == code[step + 1]) at + 1 else -1
            FOLD -> if (at < limit && LetterCase.small[chars[base + at].code].code == code[step + 1]) at + 1 else -1
            else -> letter(letters[code[step + 1]], at, limit)
        }

        /** 能吃多少吃多少。 */
        private fun manyMost(step: Int, from: Int, limit: Int, most: Int): Int {
            var at = from
            if (code[step] == LETTER) {
                val want = letters[code[step + 1]]
                var left = most
                while (left > 0) {
                    // 几百万字的一行也要时不时停下来问一声。
                    val stop = minOf(limit, at + BREATH)
                    while (at < stop && left > 0 && !chars[base + at].isSurrogate() && want.has(chars[base + at])) {
                        at++
                        left--
                    }
                    if (left > 0 && at == stop && at < limit) {
                        rest -= BREATH
                        breathe()
                        continue
                    }
                    if (left == 0 || at >= limit || !chars[base + at].isSurrogate()) break
                    val next = letter(want, at, limit)
                    if (next < 0) break
                    at = next
                    left--
                }
            } else {
                var left = most
                while (left > 0) {
                    val next = one(step, at, limit)
                    if (next < 0) break
                    at = next
                    left--
                }
            }
            rest -= at - from
            return at
        }

        private fun lineBreak(at: Int, limit: Int, isAny: Boolean): Int {
            if (at >= limit) return -1
            return when (chars[base + at]) {
                '\r' -> if (at + 1 < limit && chars[base + at + 1] == '\n') at + 2 else if (isAny) at + 1 else -1
                '\n' -> at + 1
                '\u000B', '\u000C', '\u0085', '\u2028', '\u2029' -> if (isAny) at + 1 else -1
                else -> -1
            }
        }

        private fun same(slot: Int, at: Int, limit: Int, isFold: Boolean): Int {
            val start = slots[slot]
            val length = slots[slot + 1] - start
            if (start < 0 || length < 0 || at + length > limit) return -1
            rest -= length
            for (step in 0 until length) {
                val a = chars[base + start + step]
                val b = chars[base + at + step]
                if (a != b && !(isFold && LetterCase.small[a.code] == LetterCase.small[b.code])) return -1
            }
            return at + length
        }

        private fun isAt(at: Int, spot: Rule.Spot): Boolean = when (spot) {
            // 以换行结尾的，后面那个空行只有末尾、没有开头。
            Rule.Spot.LINE_START -> at == 0 || at < text.count && text.isLineStart(at)
            Rule.Spot.LINE_END -> at == text.count || text[at].isNewline && !(at > 0 && text[at] == '\n' && text[at - 1] == '\r')
            Rule.Spot.TEXT_START -> at == 0
            Rule.Spot.TEXT_END -> at == text.count
            Rule.Spot.LAST_LINE_END -> at == text.count || text.lineAfter(at) == text.count && isAt(at, Rule.Spot.LINE_END)
            Rule.Spot.WORD, Rule.Spot.NOT_WORD -> {
                val before = at > 0 && RuleReader.isWordLetter(text.codeBefore(at))
                val after = at < text.count && RuleReader.isWordLetter(text.codeAt(at))
                (before != after) == (spot == Rule.Spot.WORD)
            }
            Rule.Spot.EDGE -> !(at > 0 && at < text.count && isWordy(text.codeBefore(at)) && isWordy(text.codeAt(at)))
        }
    }

    // endregion

    private companion object {
        val spots = Rule.Spot.entries

        /** 走这么多步问一声还要不要。 */
        const val BREATH = 1 shl 16

        /** 从一个地方开始，最多试这么多步。 */
        const val MOST_STEPS = 1L shl 26

        /** 最多记这么多个数，合十六兆。 */
        const val MOST_KEPT = 1 shl 22

        // 步子
        const val DONE = 0
        const val UNIT = 1
        const val FOLD = 2
        const val LETTER = 3
        const val BREAK = 4
        const val ANY_BREAK = 5
        const val AT = 6
        const val GO = 7

        /** 先走下一步，不通再去那边；[TRY_LATER] 是先去那边。 */
        const val TRY = 8
        const val TRY_LATER = 9
        const val KEEP = 10
        const val SAME = 11
        const val SAME_FOLD = 12

        /** 正好在记下的那个地方。 */
        const val HERE = 21

        /** 同一个字连着几个：后面两格是哪个字，再后面是最少、最多和怎么吃。 */
        const val RUN = 13
        const val LOOP_START = 14
        const val LOOP = 15
        const val FIRM = 16
        const val AHEAD = 17
        const val NOT_AHEAD = 18
        const val BEHIND = 19
        const val NOT_BEHIND = 20

        val MOST = Rule.Way.MOST.ordinal
        val LEAST = Rule.Way.LEAST.ordinal

        // 记下来的
        const val OLD = 0
        const val CHOICE = 1
        const val FEWER = 2
        const val MORE = 3
        const val TURN = 4
    }
}
