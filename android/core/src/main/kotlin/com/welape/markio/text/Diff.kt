package com.welape.markio.text

/** 两串东西哪里不一样。一模一样的字才算同一项，要放宽的先自己换成同一种写法。 */
internal object Diff {
    /** 一处不一样：旧的这几项换成了新的那几项。 */
    data class Change(val old: Span, val new: Span)

    fun changes(old: List<String>, new: List<String>): List<Change> {
        // 前后一样的先放一边，几十万行里只改了一行的，不用每一行都编号。
        val least = minOf(old.size, new.size)
        var head = 0
        while (head < least && old[head] == new[head]) head++
        var tail = 0
        while (tail < least - head && old[old.size - 1 - tail] == new[new.size - 1 - tail]) tail++
        // 换成编号再比，长行只比一次。
        val numbers = HashMap<String, Int>()
        val number = { item: String -> numbers.getOrPut(item) { numbers.size } }
        val a = IntArray(old.size - head - tail) { number(old[head + it]) }
        val b = IntArray(new.size - head - tail) { number(new[head + it]) }
        val partners = Matcher(a, b).run()
        val out = ArrayList<Change>()
        var i = 0
        var j = 0
        for (x in 0..a.size) {
            val y = if (x < a.size) partners[x] else b.size
            if (y < 0) continue
            if (x > i || y > j) out.add(Change(Span(head + i, head + x), Span(head + j, head + y)))
            i = x + 1
            j = y + 1
        }
        return out
    }
}

/** 找出两边对得上的。先认两边都只出现一次的，免得拿空行这些去凑。 */
private class Matcher(private val a: IntArray, private val b: IntArray) {
    /** `a` 里的每一项对上了 `b` 的第几项，没有就是 -1。 */
    private val partners = IntArray(a.size) { -1 }

    fun run(): IntArray {
        match(Span(0, a.size), Span(0, b.size))
        return partners
    }

    private fun match(old: Span, new: Span) {
        var i = old.start
        var j = new.start
        var x = old.end
        var y = new.end
        while (i < x && j < y && a[i] == b[j]) partners[i++] = j++
        while (i < x && j < y && a[x - 1] == b[y - 1]) partners[--x] = --y
        if (i >= x || j >= y) return
        val anchors = anchors(Span(i, x), Span(j, y))
        if (anchors.isEmpty()) return plain(Span(i, x), Span(j, y))
        for (p in anchors) {
            val q = partners[p]
            match(Span(i, p), Span(j, q))
            i = p + 1
            j = q + 1
        }
        match(Span(i, x), Span(j, y))
    }

    /** 两边都只出现一次、先后也一致的，记进 [partners]，返回它们在 `a` 里的位置。 */
    private fun anchors(old: Span, new: Span): List<Int> {
        val there = HashMap<Int, Int>()
        for (j in new.start until new.end) there[b[j]] = if (b[j] in there) -1 else j
        val here = HashMap<Int, Int>()
        for (i in old.start until old.end) here[a[i]] = (here[a[i]] ?: 0) + 1
        // 最长的一串递增。
        val piles = ArrayList<Node>()
        for (i in old.start until old.end) {
            val j = there[a[i]] ?: -1
            if (j < 0 || here[a[i]] != 1) continue
            var low = 0
            var high = piles.size
            while (low < high) {
                val middle = (low + high) / 2
                if (piles[middle].new < j) low = middle + 1 else high = middle
            }
            val node = Node(i, j, if (low > 0) piles[low - 1] else null)
            if (low == piles.size) piles.add(node) else piles[low] = node
        }
        val out = ArrayList<Int>()
        var node = piles.lastOrNull()
        while (node != null) {
            partners[node.old] = node.new
            out.add(node.old)
            node = node.below
        }
        out.reverse()
        return out
    }

    private class Node(val old: Int, val new: Int, val below: Node?)

    /** 没有只出现一次的，老老实实比。太大的算整段换掉，细比没有意义还很慢。 */
    private fun plain(old: Span, new: Span) {
        if (old.length + new.length > MOST) return
        val found = Myers(a.copyOfRange(old.start, old.end), b.copyOfRange(new.start, new.end)).run()
        var j = 0
        for (i in 0 until old.length) {
            if (found.isGone[i]) continue
            while (found.isNew[j]) j++
            partners[old.start + i] = new.start + j++
        }
    }

    private companion object {
        const val MOST = 4000
    }
}
