package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.seconds
import kotlin.time.measureTimedValue

class MergeTest {
    private fun merged(base: String?, mine: String, theirs: String): String? = (Merge.text(base, mine, theirs) as? Merge.Result.Merged)?.text

    @Test fun 只有一边改过就用那一边() {
        assertEquals("a\nB\n", merged("a\nb\n", "a\nB\n", "a\nb\n"))
        assertEquals("a\n", merged("a\nb\n", "a\nb\n", "a\n"))
        assertEquals("", merged("", "", ""))
        assertEquals("", merged("a", "", "a"))
    }

    @Test fun 文末单独的回车后面不会多出换行() {
        val base = "甲\n乙\n丙\n丁\n戊"
        assertEquals("甲改\n乙\n丙\n丁\n戊\r", merged(base, "甲改\n乙\n丙\n丁\n戊", base + "\r"))
        assertEquals("甲改\n乙\n丙\n丁\n戊\r", merged(base, base + "\r", "甲改\n乙\n丙\n丁\n戊"))
    }

    @Test fun 改在不同地方都留下() {
        assertEquals("一改\n\n二\n\n三改\n", merged("一\n\n二\n\n三\n", "一改\n\n二\n\n三\n", "一\n\n二\n\n三改\n"))
        val old = "- [ ] 买茶\n- [ ] 换水\n- [ ] 记账\n"
        assertEquals(
            "- [x] 买茶\n- [x] 换水\n- [ ] 记账\n",
            merged(old, old.replace("[ ] 买茶", "[x] 买茶"), old.replace("[ ] 换水", "[x] 换水")),
        )
    }

    @Test fun 在同一处各自添加都留下() {
        assertEquals("a\n对方\n本地\n", merged("a\n", "a\n本地\n", "a\n对方\n"))
        assertEquals("a\n同\n本地\n", merged("a\n", "a\n同\n本地\n", "a\n同\n"))
        assertEquals("a\n对方\n本地", merged("a\n", "a\n本地", "a\n对方"), "末行没有换行也不能连成一行")
        assertEquals("a\n对方\n本地", merged("a", "a\n本地", "a\n对方"))
        assertEquals("a\n同\n对方", merged("a\n", "a\n同", "a\n同\n对方\n"))
        assertEquals("对方\n本地\n", merged("", "本地\n", "对方\n"))
    }

    @Test fun 只差一个字的两行都留下() {
        assertEquals("头\n第〔9〕段\n第〔1〕段\n", merged("头\n", "头\n第〔1〕段\n", "头\n第〔9〕段\n"))
        assertEquals("头\n第〔12〕段\n第〔1〕段\n", merged("头\n", "头\n第〔1〕段\n", "头\n第〔12〕段\n"))
        assertEquals(null, merged("第〔1〕段\n", "第〔2〕段\n", "第〔3〕段\n"), "同一处换成不同的，不能拼成别的数")
        assertEquals(null, merged("第〔1〕段\n", "第〔12〕段\n", "第〔13〕段\n"))
    }

    @Test fun 一边删一边改留下改过的() {
        assertEquals("a\nB\nc\n", merged("a\nb\nc\n", "a\nc\n", "a\nB\nc\n"))
        assertEquals("a\nb\nC\nd\n", merged("a\nb\nc\nd\n", "a\n", "a\nb\nC\nd\n"))
        assertEquals("a\nb\n新\nc\nd\n", merged("a\nb\nc\nd\n", "a\nd\n", "a\nb\n新\nc\nd\n"), "插在删掉的段落中间也不丢")
    }

    @Test fun 一边插在前面一边改这行() {
        assertEquals("a\n新\nB\n", merged("a\nb\n", "a\nB\n", "a\n新\nb\n"))
        assertEquals("a\n新\nB\n", merged("a\nb\n", "a\n新\nb\n", "a\nB\n"))
        assertEquals("a\nB\n新\n", merged("a\nb\n", "a\nB\n", "a\nb\n新\n"))
        assertEquals("新\nb\n", merged("a\nb\n", "新\na\nb\n", "b\n"))
    }

    @Test fun 同一行改了不同的词逐词合() {
        val old = "先烧水。再洗杯。最后投茶。\n"
        assertEquals(
            "先烧水到九十度。再洗杯。最后投三克茶。\n",
            merged(old, old.replace("烧水", "烧水到九十度"), old.replace("投茶", "投三克茶")),
        )
        assertEquals("the slow brown dog\n", merged("the quick brown fox\n", "the slow brown fox\n", "the quick brown dog\n"))
    }

    @Test fun 同一处改得不一样合不上() {
        assertEquals(null, merged("头\n茶很好\n尾\n", "头\n茶很香\n尾\n", "头\n茶很苦\n尾\n加\n"))
        assertEquals(null, merged("今天\n", "今天喝茶\n", "今天修灯\n"), "接在同一个地方，先后说不清")
        assertEquals(null, merged("今天天气很好\n", "昨天下了雨\n", "今天心情很好\n"), "改掉一大半的不逐词拼")
    }

    @Test fun 换行符跟着改过的那一边() {
        assertEquals("A\nb\nC\n", merged("a\r\nb\r\nc\r\n", "A\r\nb\r\nc\r\n", "a\nb\nC\n"))
        assertEquals("A\r\nb\r\nC\r\n", merged("a\nb\nc\n", "A\r\nb\r\nc\r\n", "a\nb\nC\n"))
        assertEquals("\r", merged("", "", "\r"), "单独的回车原样留着")
    }

    @Test fun 属性里同一个键加了两遍就不硬合() {
        val base = "---\ntitle: 茶\n---\n正文\n"
        val mine = "---\ntitle: 茶\ntags: [泡法]\n---\n正文\n"
        assertEquals(null, merged(base, mine, "---\ntitle: 茶\ntags: [产地]\n---\n正文\n"))
        assertEquals("---\ntitle: 茶\nslug: tea\ntags: [泡法]\n---\n正文\n", merged(base, mine, "---\ntitle: 茶\nslug: tea\n---\n正文\n"))
        assertEquals("---\nslug: tea\ntitle: 茶\n---\n正文\n", merged("正文\n", "---\ntitle: 茶\n---\n正文\n", "---\nslug: tea\n---\n正文\n"))
    }

    @Test fun 各自新建的过半相同才合() {
        val template = "# 12 月 22 日\n\n## 今天\n\n## 想到的\n\n"
        val phone = template.replace("## 今天\n", "## 今天\n- 取快递\n")
        val mac = template.replace("## 想到的\n", "## 想到的\n- 封面换成线装\n")
        val both = assertNotNull(merged(null, phone, mac))
        assertTrue("- 取快递\n" in both && "- 封面换成线装\n" in both)
        assertEquals(1, both.windowed(5).count { it == "## 今天" })
        assertEquals(null, merged(null, "# 茶\n水温\n", "# 茶\n产地\n"), "正好一半不算过半")
        assertEquals(null, merged(null, "# 茶\n水温\n", "# 路由\n旁路由\n"))
        assertEquals("写了\n", merged(null, "", "写了\n"))
        assertEquals("写了\n", merged(null, "写了\n", "\n"))
    }

    @Test fun 很长的一篇也合得快() {
        val base = List(20_000) { "第 $it 行，随便写点什么" }
        val mine = base.mapIndexed { i, line -> if (i % 40 == 0) "$line，自己改的" else line }
        val theirs = base.mapIndexed { i, line -> if (i % 40 == 20) "$line，对方改的" else line }
        val (text, time) = measureTimedValue { merged(base.joinToString("\n"), mine.joinToString("\n"), theirs.joinToString("\n")) }
        assertEquals(500, text?.lines()?.count { it.endsWith("自己改的") })
        assertEquals(500, text?.lines()?.count { it.endsWith("对方改的") })
        assertTrue(time < 3.seconds, "用了 $time")
    }

    /** 一样短的改法有好几种，挑得不一样，合出来的先后就不一样。结果是从 Swift 6.4 那边打出来的。 */
    @Test fun 一样短的改法挑同一种() {
        val cases = listOf(
            Triple("a", "cacab", "0-0:0-3 1-1:4-5"),
            Triple("cacac", "a", "0-3:0-0 4-5:1-1"),
            Triple("bbaa", "cba", "0-0:0-1 1-3:2-2"),
            Triple("ababba", "baab", "0-1:0-0 3-5:2-2 6-6:3-4"),
            Triple("fdacfa", "caaf", "0-3:0-0 4-4:1-3 5-6:4-4"),
            Triple("abcabba", "cbabac", "0-2:0-0 3-4:1-1 5-5:2-3 7-7:5-6"),
            Triple("abcabcabcabc", "cabbacbacabb", "0-2:0-0 4-4:2-3 5-6:4-4 7-7:5-6 8-8:7-8 11-12:11-12"),
        )
        for ((old, new, want) in cases) {
            val changes = Diff.changes(old.map(Char::toString), new.map(Char::toString))
            assertEquals(want, changes.joinToString(" ") { "${it.old.start}-${it.old.end}:${it.new.start}-${it.new.end}" }, "$old → $new")
        }
    }

    @Test fun 照着差别改得回去() {
        val dice = Dice(41)
        repeat(3000) {
            val old = List(dice.roll(0..14)) { "abcd"[dice.roll(0..3)].toString() }
            val new = List(dice.roll(0..14)) { "abcd"[dice.roll(0..3)].toString() }
            val out = ArrayList<String>()
            var at = 0
            for (change in Diff.changes(old, new)) {
                out += old.subList(at, change.old.start) + new.subList(change.new.start, change.new.end)
                at = change.old.end
            }
            assertEquals(new, out + old.subList(at, old.size), "$old → $new")
        }
    }
}
