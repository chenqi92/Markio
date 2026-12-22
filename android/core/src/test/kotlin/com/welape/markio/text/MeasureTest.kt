package com.welape.markio.text

import kotlin.test.Test
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 打一个字要多久。平时不跑，要看数时：`MEASURE=1 gradle :core:test --tests '*MeasureTest' -i`。 */
class MeasureTest {
    @Test
    @EnabledIfEnvironmentVariable(named = "MEASURE", matches = ".+")
    fun 耗时() {
        val page = "# 第一章\n\n同一包茶，换一壶水就是**另一杯**。能控制的只有三样：[水质](水质.md)、水温、时间。茶之为饮，发乎神农氏，闻于鲁周公。[[茶经]]里说 #读书/唐代 的水，==山水上==。\n\n- 绿茶\n- 白茶，九十度\n  - [ ] 买\n\n> 引用一句，`代码`\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n"
        val plain = "茶之为饮，发乎神农氏，闻于鲁周公。齐有晏婴，汉有扬雄、司马相如，吴有韦曜。"
        // 头几遍虚拟机还没热起来，不算。
        repeat(3) { report("热身", page.repeat(580), 200) }
        for (times in listOf(1, 60, 580)) report("常见的一篇", page.repeat(times), 200)
        report("一段到底", plain.repeat(97_000 / plain.length), 50)
        report("一个大列表", "- 茶之为饮，**发乎**神农氏\n".repeat(97_000 / 17), 50)
        report("一段代码", "```\n" + "let a = 1\n".repeat(9_700) + "```\n", 50)
        report("一个大引用", "> 茶之为饮，发乎神农氏\n>\n".repeat(97_000 / 16), 50)
        report("一个大表格", "| a | b |\n|---|---|\n" + "| 茶之为饮 | 发乎神农氏 |\n".repeat(97_000 / 17), 50)
        report("正文一行一段", (plain + "\n\n").repeat(97_000 / plain.length), 200)
    }

    private fun report(name: String, text: String, times: Int) {
        lateinit var draft: Draft
        val opened = time { draft = Draft(text).also { it.paint(0, Span.at(0)) } }
        val whole = time { analyze(text) }
        val lines = arrayListOf("$name ${text.length} 字：打开 ${ms(opened)}，analyze ${ms(whole)}")
        for ((place, ratio) in listOf("头" to 0.02, "中" to 0.5, "尾" to 0.98)) {
            var at = (text.length * ratio).toInt()
            var ticket = draft.paint(0, Span.at(at)).ticket
            val back = ArrayList<Long>()
            val spent = (0 until times).map {
                val typed = time {
                    draft.edit(Span.at(at), "字")
                    ticket = draft.paint(ticket, Span.at(at + 1)).ticket
                }
                at++
                back.add(time { draft.text })
                typed
            }.sorted()
            lines.add("    $place：中位 ${ms(spent[times / 2])}，最慢 ${ms(spent.last())}；取整篇文字 ${ms(back.sorted()[times / 2])}")
        }
        println(lines.joinToString("\n"))
    }

    private inline fun time(action: () -> Unit): Long = System.nanoTime().let { start -> action(); System.nanoTime() - start }

    private fun ms(nanos: Long): String = "%.2f ms".format(nanos / 1e6)
}
