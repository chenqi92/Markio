package com.welape.markio.library

import com.welape.markio.text.Graphemes
import com.welape.markio.text.Merge
import com.welape.markio.text.TextCodec
import com.welape.markio.text.canon

/**
 * 从文字上看出来：我写过去的还在不在，断在哪里，从哪一版合起。
 *
 * 拿不准的都往“没写成”那边算：最多是同一句话出现两遍，认错了却会丢掉一句。
 */
internal object Traces {
    /** 合并从哪里算起。 */
    sealed interface Start {
        /** 两边都有过的一版。 */
        data class Agreed(val hash: String) : Start

        /** 我写过去的被盖掉了，对方是从这一版改起的，空的是从没有改起。 */
        data class Overrun(val hash: String?) : Start

        /** 我上次没传完，那边可能只剩前半截，还可能被人接着改过。 */
        data class Unfinished(val hash: String?) : Start
        data object Nowhere : Start
    }

    /**
     * 我从 `before` 改到 `mine` 新写的每一行，在 `theirs` 里是不是一字不差地都在，而且一样多。
     *
     * 差一个字也不算：“第〔1〕段”和“第〔9〕段”、“买 2 盒”和“买 3 盒”都是两件事。
     */
    fun isThere(before: String, mine: String, theirs: String): Boolean {
        val new = lines(mine)
        val written = Merge.changes(lines(before), new).flatMap { new.subList(it.new.start, it.new.end) }.filter { !Merge.isBlank(it) }.mapTo(HashSet()) { it.canon() }
        if (written.isEmpty()) return true
        val own = count(new)
        val there = count(lines(theirs))
        return written.all { there.of(it) >= own.of(it) }
    }

    /**
     * 我新写的，在 `theirs` 里少了哪几行，各少几处。别处接着我那一行往下写的不算少：我写的一个字还在。
     * 行都过了 `canon()`。
     */
    fun missing(before: String, mine: String, theirs: String): HashMap<String, Int> {
        val old = count(lines(before))
        val all = lines(theirs)
        val there = count(all)
        val grown = Grown(all.filter { it.canon() !in old }, least = 5)
        val out = HashMap<String, Int>()
        val new = lines(mine)
        val own = count(new)
        for (line in new.distinctBy { it.canon() }) {
            val key = line.canon()
            val need = own.of(key)
            if (need <= old.of(key) || Merge.isBlank(line) || there.of(key) >= need || grown.count(line) >= need) continue
            out[key] = need - there.of(key)
        }
        return out
    }

    /**
     * 哪些行是在另一行的后面或者前面接着写出来的。按头尾几个字分好组，几千行对几千行也不慢。
     *
     * `least` 是不到这么多字的不算：太短的在别处碰巧就能对上。
     */
    private class Grown(lines: List<String>, private val least: Int) {
        private val heads = HashMap<String, ArrayList<String>>()
        private val tails = HashMap<String, ArrayList<String>>()

        init {
            for (line in lines) {
                val (head, tail) = ends(line) ?: continue
                heads.getOrPut(head) { ArrayList() }.add(line)
                tails.getOrPut(tail) { ArrayList() }.add(line)
            }
        }

        private fun ends(line: String): Pair<String, String>? {
            if (line.length < least) return null
            val letters = Graphemes.split(line)
            if (letters.size < least) return null
            return letters.take(least).joinToString("").canon() to letters.takeLast(least).joinToString("").canon()
        }

        fun count(line: String): Int {
            val (head, tail) = ends(line) ?: return 0
            return heads[head].orEmpty().count { it.startsWith(line) } + tails[tail].orEmpty().count { it.canon() != line.canon() && it.endsWith(line) }
        }
    }

    /** 没等到回音的那一次写成了没有：新写的都在，而且对方那份离我写的更近。 */
    fun landed(before: String, mine: String, theirs: String): Boolean =
        isThere(before, mine, theirs) && distance(mine, theirs) < distance(before, theirs)

    private fun lines(text: String): List<String> = (if ('\r' in text) text.replace("\r\n", "\n") else text).split('\n')

    private fun count(lines: List<String>): HashMap<String, Int> {
        val out = HashMap<String, Int>()
        for (line in lines) out[line.canon()] = out.of(line.canon()) + 1
        return out
    }

    private fun Map<String, Int>.of(line: String): Int = this[line] ?: 0

    private fun distance(a: String, b: String): Int = Merge.changes(lines(a), lines(b)).sumOf { it.old.end - it.old.start + it.new.end - it.new.start }

    /** 照 `start` 合。`before` 是起点的原文。 */
    fun merge(start: Start, before: String?, mine: String, theirs: String): Merge.Result = when (start) {
        Start.Nowhere -> Merge.text(null, mine, theirs)
        // 起点的原文没留下，就当各写各的。
        is Start.Agreed -> Merge.text(before, mine, theirs)
        is Start.Overrun -> Merge.text(before.orEmpty(), additions(before.orEmpty(), mine, theirs), theirs)
        is Start.Unfinished -> {
            // 少掉的不能当成是别人删的，只拿两边都还有的当起点。
            val whole = mended(lines(mine), lines(theirs))
            Merge.text(Merge.kept(lines(before.orEmpty()), whole).joinToString("\n"), mine, whole.joinToString("\n"))
        }
    }

    /** 只添不减，而且只添少了的。要是连带把对方的行换回我的，两台设备都以为自己被盖掉时，会来回换个没完。 */
    private fun additions(before: String, mine: String, theirs: String): String {
        val need = missing(before, mine, theirs)
        val old = lines(before)
        val new = lines(mine)
        val kept = ArrayList<String>()
        var at = 0
        for (change in Merge.changes(old, new)) {
            val added = new.subList(change.new.start, change.new.end).filter { line ->
                if (Merge.isBlank(line)) return@filter true
                val left = need.of(line.canon())
                if (left > 0) need[line.canon()] = left - 1
                left > 0
            }
            val grown = Grown(added, least = 1)
            kept += old.subList(at, change.old.start)
            // 原来的那一行整个还在我改过的里面，才用我的换掉它。
            kept += old.subList(change.old.start, change.old.end).filter { Merge.isBlank(it) || grown.count(it) == 0 }
            if (!added.all(Merge::isBlank)) kept += added
            at = change.old.end
        }
        return (kept + old.subList(at, old.size)).joinToString("\n")
    }

    /**
     * 断在半路的那一行照我写的补完整，免得合出来一行整的、一行半截的。
     *
     * 别处接着往下写的话，它会夹在中间。开头一样的有好几行，先认上一行也对得上的。
     */
    fun mended(mine: List<String>, theirs: List<String>): List<String> {
        val known = mine.mapTo(HashSet()) { it.canon() }
        val there = theirs.mapTo(HashSet()) { it.canon() }
        for ((at, half) in theirs.withIndex()) {
            if (half.isEmpty() || half.canon() in known) continue
            val whole = mine.indices.filter { mine[it].startsWith(half) && mine[it].canon() !in there }
            val first = whole.firstOrNull() ?: continue
            val follows = whole.firstOrNull { at > 0 && it > 0 && mine[it - 1].canon() == theirs[at - 1].canon() } ?: first
            return theirs.toMutableList().also { it[at] = mine[follows] }
        }
        return theirs
    }

    /** 像不像只传了前半截：结尾的几行没了，剩下的最后一行又断在半路。 */
    fun looksCut(before: ByteArray?, theirs: ByteArray): Boolean {
        val new = plain(theirs)
        // 断在一个字的中间，一看就知道。
        if (new == null && isInsideWord(theirs)) return true
        if (before == null || before.isEmpty()) return false
        if (theirs.isEmpty()) return true
        val oldLines = lines(plain(before) ?: return false)
        val newLines = lines(new ?: return false)
        val last = newLines.last()
        val ending = oldLines.lastOrNull { !Merge.isBlank(it) }
        if (last.isEmpty() || ending == null) return false
        val isBroken = oldLines.last().isEmpty() || oldLines.any { it.canon() != last.canon() && it.startsWith(last) }
        return isBroken && newLines.none { it.canon() == ending.canon() }
    }

    private fun plain(data: ByteArray): String? = TextCodec.strictly(data, Charsets.UTF_8)

    private fun isInsideWord(data: ByteArray): Boolean = (1..3).any { cut ->
        data.size > cut && data[data.size - cut].toInt() and 0xff >= 0xc0 && plain(data.copyOf(data.size - cut)) != null
    }
}
