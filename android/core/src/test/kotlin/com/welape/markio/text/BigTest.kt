package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.seconds
import kotlin.time.measureTime

/**
 * 大文件上的每一件事要多快，界限是约定里写的三倍；约定没写的，只看有没有慢得离谱。
 *
 * 平常只跑小的看对不对，`MEASURE=1` 跑 20 MB 的，把每次的用时打出来。
 */
class BigTest {
    private val isReal = System.getenv("MEASURE") != null
    private val lineCount = if (isReal) 210_000 else 5_000

    /** 每行都不一样，先后是乱的。 */
    private val log by lazy {
        (0 until lineCount).joinToString("") { line ->
            val id = line * 7919L % 210_000 + 100_000
            "2026-12-23 ${id % 14 + 10}:15:36.${id % 900 + 100} INFO  worker-${id % 9} request id=$id path=/api/items status=200 took=${id % 90 + 10}ms\n"
        }
    }
    private val page by lazy { "## 一节\n\n一段**字**，里面有[链接](a.md)。\n\n- 甲\n- 乙\n\n".repeat(if (isReal) 24_000 else 800) }

    private inline fun most(times: Int, limit: Duration, name: String, work: (Int) -> Unit) {
        val spent = List(times) { index -> measureTime { work(index) } }.sorted()
        if (!isReal) return
        println("用时 $name：中位 ${spent[times / 2]}，p95 ${spent[minOf(times - 1, times * 95 / 100)]}，最慢 ${spent.last()}（$times 次）")
        assertTrue(spent[times / 2] < limit, "$name ${spent[times / 2]}")
    }

    @Test fun 打开和按键() {
        if (isReal) println("用时 日志 ${log.length} 字，Markdown ${page.length} 字")
        most(5, 1.seconds, "日志打开") { Draft(log, isPlain = true) }
        val units = Units(log)
        most(7, 150.milliseconds, "日志数行") { LineIndex(units) }
        val draft = Draft(log, isPlain = true)
        for ((place, at) in listOf("头" to 5, "中" to units.count / 2, "尾" to units.count - 5)) {
            most(60, 48.milliseconds, "日志${place}上按一个键") { index ->
                draft.edit(Span.at(at + index), "x")
                draft.lines.line(at)
            }
        }
        val line = Draft("字".repeat(100_000), isPlain = true)
        for ((place, at) in listOf("头" to 0, "中" to 50_000, "尾" to 100_000)) most(60, 48.milliseconds, "十万字一行，${place}上按一个键") { line.edit(Span.at(at), "x") }
        assertEquals(lineCount + 1, draft.lines.count)
    }

    @Test fun 一千个光标打字() {
        for ((name, draft) in listOf("日志" to Draft(log, isPlain = true), "1 MB 日志" to Draft(log.take(1_000_000), isPlain = true), "Markdown" to Draft(page))) {
            val lines = draft.lines
            var carets = Carets.of(List(1000) { Span.at(lines.start((it.toLong() * lines.count / 1000).toInt())) })
            most(30, 150.milliseconds, "$name，1000 个光标打一个字") { carets = draft.act(CaretAction.Type("x"), carets).carets }
            assertEquals(1000, carets.all.size)
        }
    }

    @Test fun 长的Markdown() {
        most(5, 600.milliseconds, "Markdown 打开，先画一屏") { Draft(page).paint(0, Span.at(0), Span(0, 4000)) }
        val draft = Draft(page)
        val middle = page.length / 2
        var ticket = draft.paint(0, Span.at(middle), Span(0, 4000)).ticket
        most(60, 48.milliseconds, "Markdown 中间按一个键") { index ->
            draft.edit(Span.at(middle + index), "x")
            ticket = draft.paint(ticket, Span.at(middle + index + 1)).ticket
        }
        most(60, 48.milliseconds, "Markdown 取看得见的一屏颜色") { draft.looks(Span(middle, middle + 4000)) }
        val code = Units(log)
        most(60, 48.milliseconds, "日志取看得见的一屏颜色") { SourceInk.runs(code, Span(code.count / 2, code.count / 2 + 8000), "yaml") }
    }

    @Test fun 整篇做一件事() {
        val units = Units(log)
        for (query in listOf(Query("error"), Query("Status=200 took=13"), Query("10:15:37", isCaseSensitive = true), Query("took=9\\d", isRegex = true), Query("(\\w+)=(\\d+)", isRegex = true, isCaseSensitive = true))) {
            most(5, 2700.milliseconds, "日志里找“${query.words}”") { Finder(query).all(units) }
        }
        val lines = LineIndex(units)
        for (language in listOf("swift", "md")) most(3, 2.seconds, "日志折叠 $language") { Folding.all(units, lines, language) }
        for (tool in LineTool.entries) most(1, 10.seconds, "日志 ${tool.code}") { tool.change(units, listOf(Span.at(0)), "swift") }
        for ((name, new) in listOf("一行" to "x$log", "每一行" to log.replace("INFO", "DEBUG"))) {
            val draft = Draft(log, isPlain = true)
            most(1, 10.seconds, "日志换掉$name") { draft.replace(new) }
            assertEquals(new, draft.text)
        }
    }
}
