package com.welape.markio.text

import java.util.concurrent.CancellationException
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertTrue

/** `dialect/find.json`，和只有这一端要操心的：自己写的正则跑得对不对、停不停得下来。 */
class FinderTest {
    private val keys = setOf(
        "text", "words", "regex", "case", "whole", "hits", "within", "from", "next", "previous", "with", "result", "error", "glob", "paths", "keeps", "names", "sorted",
    )
    private val all = cases("find.json", keys)
    private val wrong = ArrayList<String>()

    private fun check(name: String, want: Any?, got: Any?) {
        if (want != got) wrong.add("$name：$got，应该是 $want")
    }

    private fun report() = assertEquals("", wrong.joinToString("\n\n"))

    private fun Case.query() = Query(text("words"), this["regex"] == true, this["case"] == true, this["whole"] == true)

    @Test fun 每条用例都查了一样() {
        for (item in all) assertTrue(listOf("hits", "next", "result", "error", "keeps", "sorted").any { it in item }, item.name)
    }

    @Test fun 找和换() {
        for (item in all) {
            if ("words" !in item) continue
            if ("error" in item) {
                check(item.name, item["error"], try { Finder(item.query()).let { null } } catch (failure: Finder.Failure) { failure.message })
                continue
            }
            val text = item.text("text")
            val units = Units(text)
            val finder = Finder(item.query())
            val hits = finder.all(units, (item["within"] as String?)?.let { Marked.spans(it).ranges })
            if ("hits" in item) check(item.name, item["hits"], Marked.putSpans(hits.map { it.range }, text))
            for (key in listOf("next", "previous")) {
                if (key !in item) continue
                val from = Marked.spans(item.text("from")).ranges.single()
                check("${item.name}：$key", item[key], Finder.next(from, hits, isBackward = key == "previous")?.let { Marked.putSpans(listOf(hits[it].range), text) })
            }
            if ("result" in item) {
                val change = finder.change(hits, units, item.text("with"))
                check(item.name, item["result"], text.with(change.edits))
                check(item.name, change.edits.asReversed().map { it.text }, hits.map { finder.replacement(it, units, item.text("with")) })
            }
        }
        report()
    }

    @Test fun 通配() {
        for (item in all) if ("keeps" in item) check(item.name, item["keeps"], item.strings("paths").filter(Glob(item.text("glob"))::holds))
        report()
    }

    @Test fun 自然顺序() {
        for (item in all) {
            if ("sorted" !in item) continue
            check(item.name, item["sorted"], item.strings("names").sortedWith(Natural))
            check(item.name, item["sorted"], Natural.sorted(item.strings("names")) { it })
        }
        report()
    }

    @Test fun 汉字按拼音() {
        val names = listOf("张三.md", "茶.md", "李四.md", "啊.md", "z.md", "10.md", "2.md")
        assertEquals(listOf("2.md", "10.md"), names.sortedWith(Natural).take(2))
        assertEquals(listOf("啊.md", "茶.md", "李四.md", "张三.md"), names.sortedWith(Natural).filter { it[0] > '\u3000' })
        assertEquals(names.sortedWith(Natural), Natural.sorted(names) { it })
    }

    /** 少的一个个比，多的先摆一张表，两条路排出来的要一样。 */
    @Test fun 多了少了排得一样() {
        val dice = Dice(13)
        val pieces = listOf("第", "章", "a", "B", "b", "2", "10", "02", " ", "茶", "叶", ".", "-", "é", "É", "1", "🍵", "（")
        repeat(40) {
            val names = List(200) { (0 until dice.roll(1..6)).joinToString("") { pieces[dice.roll(pieces.indices)] } }
            assertEquals(names.sortedWith(Natural), Natural.sorted(names) { it })
        }
    }

    /** 甲在乙前、乙在丙前，甲就在丙前。有一处不是，排序会半路抛错。 */
    @Test fun 先后不会自己打架() {
        val names = "_-,. (1a２éÉzＡωя한あ茶叶㐀《（、。·…①ⅣⅫ\u0301🍵𠮷".codes().map { String(Character.toChars(it)) }
        for (a in names) for (b in names) {
            assertEquals(Integer.signum(Natural.compare(a, b)), -Integer.signum(Natural.compare(b, a)), "$a $b")
            for (c in names) if (Natural.compare(a, b) < 0 && Natural.compare(b, c) < 0) assertTrue(Natural.compare(a, c) < 0, "$a $b $c")
        }
        assertEquals(listOf("-", "（", "2", "茶", "b", "é", "f", "🍵"), listOf("🍵", "f", "é", "茶", "2", "（", "b", "-").sortedWith(Natural))
    }

    @Test fun 先停在这么多处() {
        val units = Units("茶茶茶茶")
        assertEquals(3, Finder(Query("茶")).all(units, most = 3).size)
        assertEquals(3, Finder(Query("茶", isRegex = true)).all(units, most = 3).size)
        assertEquals(listOf(Span(0, 1), Span(1, 2), Span(3, 4)), Finder(Query("茶")).all(units, listOf(Span(0, 2), Span(3, 4)), 3).map { it.range })
    }

    /** 平常的找和正则两条路，照字面找的结果要一样。 */
    @Test fun 两条路找到的一样() {
        val dice = Dice(21)
        val pieces = listOf("a", "A", "b", "茶", "🍵", " ", "\n", "\r\n", "_", "1", "é", ".")
        fun pick(most: Int) = (0 until dice.roll(1..most)).joinToString("") { pieces[dice.roll(pieces.indices)] }
        repeat(600) {
            // 直接写在正则里的 \r\n 就只认 \r\n，和照字面找的不一样。
            val text = pick(30)
            val words = pick(3).replace("\r\n", "\n")
            for (isCase in listOf(false, true)) for (isWhole in listOf(false, true)) {
                val plain = Finder(Query(words, false, isCase, isWhole)).all(Units(text))
                val regex = Finder(Query(java.util.regex.Pattern.quote(words), true, isCase, isWhole)).all(Units(text))
                assertEquals(plain.map { it.range }, regex.map { it.range }, "${text.quoted()} 里找 ${words.quoted()}")
            }
        }
    }

    /** 自己写的和电脑上自带的那一套比，随便拼的几千条写法要找到同样的几处、同样的几组。 */
    @Test fun 和自带的正则一样() {
        val dice = Dice(77)
        val atoms = listOf("a", "b", "ab", "c", ".", "[ab]", "[^a]", "[a-c]", "\\d", "\\w", "\\b", "^", "$", "1", "茶", "(?:a|b)", "[a[bc]&&[^c]]", "\\Qb.\\E", "\\x61", "\\u0062", "\\S")
        val times = listOf("", "", "", "", "*", "+", "?", "*?", "+?", "??", "{2}", "{1,2}", "{0,2}?", "{2,}", "*+", "?+", "{1,2}+")
        fun rule(depth: Int): String = (0 until dice.roll(1..3)).joinToString("") {
            val atom = if (depth > 0 && dice.chance(0.4)) {
                val inner = rule(depth - 1) + if (dice.chance(0.3)) "|" + rule(depth - 1) else ""
                when (dice.roll(0..9)) {
                    in 0..4 -> "($inner)"
                    5, 6 -> "(?:$inner)"
                    7 -> "(?=$inner)"
                    8 -> "(?!$inner)"
                    else -> "(?>$inner)"
                }
            } else {
                atoms[dice.roll(atoms.indices)]
            }
            atom + times[dice.roll(times.indices)]
        }
        val letters = listOf("a", "a", "b", "b", "c", "1", "茶", " ", "\n", ".")
        var found = 0
        repeat(12_000) {
            val words = rule(2)
            // 空的一篇里有没有开头，几家说法不一样，用例里定过了。
            val text = (0 until dice.roll(1..9)).joinToString("") { letters[dice.roll(letters.indices)] }
            val flags = java.util.regex.Pattern.MULTILINE or java.util.regex.Pattern.UNICODE_CHARACTER_CLASS or java.util.regex.Pattern.UNIX_LINES
            val theirs = try { java.util.regex.Pattern.compile(words, flags) } catch (_: java.util.regex.PatternSyntaxException) { return@repeat }
            val match = theirs.matcher(text)
            val want = ArrayList<String>()
            while (match.find()) want.add("${match.start()}..${match.end()}")
            // 自带的那一套里，原地打转的循环记住的组各版不一样，只比在哪里。
            val got = Finder(Query(words, isRegex = true, isCaseSensitive = true)).all(Units(text)).map { "${it.range.start}..${it.range.end}" }
            assertEquals(want, got, "${text.quoted()} 里找 ${words.quoted()}")
            found += want.size
        }
        assertTrue(found > 10_000, "$found")
    }

    @Test fun 分组记的是哪一段() {
        fun groups(words: String, text: String) = Finder(Query(words, isRegex = true)).all(Units(text)).map { hit -> hit.groups.map { it?.let(text::cut) } }
        assertEquals(listOf(listOf("2026", "12"), listOf("26", "1")), groups("(\\d+)-(\\d+)", "2026-12 26-1"))
        assertEquals(listOf(listOf("b", null)), groups("(a|b)*(c)?", "ab").take(1))
        assertEquals(listOf(listOf<String?>("ab")), groups("(?<两字>ab)\\k<两字>", "abab"))
        assertEquals(listOf(listOf<String?>("a")), groups("(a)\\1", "aa"))
        assertEquals(listOf(listOf<String?>("a")), groups("(a)\\1", "Aa").map { row -> row.map { it?.lowercase() } }, "前后大小写不一样的也算")
        assertEquals(listOf(listOf<String?>("x1")), groups("(?=(x\\d))x", "x1 xx"), "往前看的时候记下的也留着")
        assertEquals(listOf(listOf<String?>(null)), groups("(?!(b))a", "a"))
    }

    @Test fun 几样写法() {
        fun find(words: String, text: String, isCase: Boolean = true) = Finder(Query(words, isRegex = true, isCaseSensitive = isCase)).all(Units(text)).map { text.cut(it.range) }
        assertEquals(listOf("b2"), find("(?<=a1)b\\d", "a1b2 b3"))
        assertEquals(listOf("b3"), find("(?<!a\\d?)b\\d", "a1b2 ab4 b3"))
        assertEquals(listOf("c"), find("(?<=^(ab|b))c", "abc xbc"))
        assertEquals(listOf("TEA", "tea"), find("(?i)tea", "TEA tea"))
        assertEquals(listOf("aB"), find("a(?i)b(?-i)(?!C)", "aB aBC ab"  .replace("ab", "Ab")))
        assertEquals(listOf("a\nb"), find("(?s)a.b", "a\nb"))
        assertEquals(listOf("a1"), find("(?x) a \\d # 说明", "a1 a"))
        assertEquals(listOf("茶", "叶"), find("\\p{IsHan}", "a茶é叶"))
        assertEquals(listOf("é"), find("[^\\x00-\\x7F&&[^\\p{Han}]]", "a茶é叶".replace("茶", "").replace("叶", "")))
        assertEquals(listOf("É"), find("é", "É", isCase = false))
        assertEquals(listOf("K"), find("[a-k]", "K", isCase = false))
        assertEquals(listOf("🍵🍵"), find("[🍵🍺]+", "a🍵🍵b"))
        assertEquals(listOf("a]"), find("[]a]+", "a]"))
        assertEquals(listOf("{x}"), find("{x}", "{x}"))
        assertEquals(listOf("a-"), find("[a-]+", "a-b"))
        assertEquals(listOf("\r\n", "\u2028"), find("\\R", "a\r\nb\u2028"))
        assertEquals(listOf("cat"), find("\\bcat\\b", "cat cats concat"))
        assertEquals(listOf(""), find("\\z", "a\n"))
        for (words in listOf("\\y", "(?<=a*)b", "(?q)", "[a", "a**", "\\p{没有}", "\\2(a)", "\\k<x>", "(?<x", "\\u12", "{2}", "[b-\\x61]")) {
            assertFailsWith<Finder.Failure>(words) { Finder(Query(words, isRegex = true)) }
        }
    }

    /** 很长的一行会把记的地方用完，不能因为它别的行也找不到了。 */
    @Test fun 太长的一行不连累别的行() {
        val long = "ab".repeat(1_000_000)
        val text = "az\n$long\nabz\n$long\nz"
        assertEquals(listOf("az", "abz", "z"), Finder(Query("(?:a|b)*z", isRegex = true)).all(Units(text)).map { text.cut(it.range) })
    }

    /** 试起来没完没了的，到了数就算了，别的行照样找。 */
    @Test fun 没完没了的一行跳过() {
        val text = "aaa\n${"a".repeat(40)}b\naa"
        val began = System.nanoTime()
        assertEquals(listOf("aaa", "aa"), Finder(Query("^(a+)+$", isRegex = true)).all(Units(text)).map { text.cut(it.range) })
        assertTrue(System.nanoTime() - began < 20_000_000_000, "要在能等的时间里")
    }

    @Test fun 取消了马上停() {
        // 试起来没完没了的、很长的一行、照字面找的，都要问得到。
        val slow = Units("a".repeat(40) + "b")
        val many = Units("a".repeat(4_000_000))
        for ((words, text) in listOf(Query("(a+)+$", isRegex = true) to slow, Query(".*b", isRegex = true) to many, Query("b") to many, Query("b", isRegex = true) to many)) {
            var asked = 0
            val began = System.nanoTime()
            assertFailsWith<CancellationException>(words.words) { Finder(words).all(text) { if (++asked == 3) throw CancellationException() } }
            assertTrue(System.nanoTime() - began < 2_000_000_000, "${words.words} 停得太慢")
        }
    }
}
