package com.welape.markio.text

import java.io.File
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull
import org.json.JSONObject

class Node4DialectTest {
    private fun loadJson(name: String): Map<String, Any?> =
        fieldsOf(plain(JSONObject(File(dialect, name).readText())))

    @Test
    fun 表格加删挪对齐() {
        for (item in cases("table.json", setOf("text", "at", "do", "result", "to"))) {
            val text = item.text("text")
            val atList = (item["at"] as List<*>).map { (it as Double).toInt() }
            val (verb, rawArg) = fieldsOf(item["do"]).entries.single()
            val arg = rawArg as? String ?: ""
            val action = when (verb) {
                "insert_row" -> TableEdit.Action.InsertRow(TableEdit.Direction.fromCode(arg)!!)
                "remove_row" -> TableEdit.Action.RemoveRow
                "move_row" -> TableEdit.Action.MoveRow(TableEdit.Direction.fromCode(arg)!!)
                "insert_column" -> TableEdit.Action.InsertColumn(TableEdit.Direction.fromCode(arg)!!)
                "remove_column" -> TableEdit.Action.RemoveColumn
                "move_column" -> TableEdit.Action.MoveColumn(TableEdit.Direction.fromCode(arg)!!)
                "align" -> TableEdit.Action.Align(TableEdit.Alignment.fromCode(arg)!!)
                else -> error("不认识的表格动作 $verb")
            }
            val got = TableEdit.apply(action, TableEdit.CellPos(atList[0], atList[1]), text)
            val wantResult = item["result"] as? String
            if (wantResult != null) {
                assertEquals(wantResult, got?.text, item.name)
                val toList = (item["to"] as? List<*>)?.map { (it as Double).toInt() }
                if (toList != null && toList.size == 2) {
                    assertEquals(TableEdit.CellPos(toList[0], toList[1]), got?.to, "${item.name} 光标位置")
                }
            } else {
                assertNull(got, "${item.name} 应该不动")
            }
        }
    }

    @Test
    fun 排版打字配对与弯引号() {
        for (item in cases("typing.json", setOf("text", "do", "result", "quotes"))) {
            val (plainText, sel) = parseTypingCursor(item.text("text"))
            val quotes = item["quotes"] == true
            val job = fieldsOf(item["do"])
            val got = when {
                job["type"] is String -> PageTyping.type(job["type"] as String, plainText, sel, quotes)
                job["delete"] == true -> PageTyping.backspace(plainText, sel)
                else -> error("${item.name} 未知动作")
            }
            val want = item["result"] as? String
            if (want != null) {
                val formatted = got?.let { formatTypingCursor(it.text, it.selection) }
                assertEquals(want, formatted, item.name)
            } else {
                assertNull(got, "${item.name} 应不帮忙")
            }
        }
    }

    @Test
    fun 中英文之间加空格() {
        for (item in cases("spacing.json", setOf("text", "out"))) {
            val got = CjkSpacing.format(item.text("text"))
            assertEquals(item["out"] as? String, got, item.name)
        }
    }

    @Test
    fun 粘贴HTML转Markdown() {
        for (item in cases("paste.json", setOf("html", "out"))) {
            val got = HtmlPaste.toMarkdown(item.text("html"))
            assertEquals(item.text("out"), got, item.name)
        }
    }

    @Test
    fun 没连上的提及与连上() {
        val file = loadJson("mention.json")
        val findCases = (file["cases"] as List<*>).map { Case(fieldsOf(it)) }
        val linkCases = (file["link"] as List<*>).map { Case(fieldsOf(it)) }

        for (item in findCases) {
            val got = Mentions.find(item.text("text"), item.text("title"), texts(item["aliases"]).orEmpty()).map { it.markedLine }
            assertEquals(texts(item["out"]).orEmpty(), got, item.name)
        }
        for (item in linkCases) {
            val at = (item["at"] as? Double)?.toInt() ?: 0
            val got = Mentions.link(item.text("text"), at, item.text("title"), texts(item["aliases"]).orEmpty())
            assertEquals(item.text("result"), got, item.name)
        }
    }

    @Test
    fun 按属性查询() {
        val file = loadJson("view.json")
        val now = file["now"] as String
        val docs = (file["docs"] as List<*>).map { raw ->
            val d = fieldsOf(raw)
            val path = d["path"] as String
            val props = fieldsOf(d["props"]).mapValues { (_, v) -> fieldValue(v) }
            PropQuery.DocEntry(path, props)
        }
        val testCases = (file["cases"] as List<*>).map { Case(fieldsOf(it)) }
        for (item in testCases) {
            val eval = PropQuery.run(item.text("text"), docs, now)
            val wantErr = (item["error"] as? Double)?.toInt()
            if (wantErr != null) {
                assertEquals(wantErr, eval.errorLine, "${item.name} 错误行号")
                continue
            }
            assertNull(eval.errorLine, "${item.name} 不应报错")
            assertEquals(texts(item["out"]).orEmpty(), eval.paths, item.name)
            (item["as"] as? String)?.let { assertEquals(it, eval.layout.label, "${item.name} 看法") }
            texts(item["columns"])?.let { assertEquals(it, eval.columns, "${item.name} 列") }
            (item["by"] as? String)?.let { assertEquals(it, eval.groupBy, "${item.name} 分组字段") }
            (item["groups"] as? List<*>)?.let { rawGroups ->
                val wantGroups = rawGroups.map { g ->
                    val pair = g as List<*>
                    PropQuery.BoardGroup(pair[0] as String, texts(pair[1]).orEmpty())
                }
                assertEquals(wantGroups, eval.groups, "${item.name} 看板分组")
            }
        }
    }

    @Test
    fun 模板变量与日期展开() {
        val file = loadJson("template.json")
        val now = Templates.Moment.parse(file["now"] as String)!!
        val title = file["title"] as String
        val folder = file["folder"] as String
        val testCases = (file["cases"] as List<*>).map { Case(fieldsOf(it)) }

        for (item in testCases) {
            val expanded = Templates.expand(item.text("text"), title, folder, now)
            val formatted = if (expanded.cursor != null) {
                expanded.text.substring(0, expanded.cursor) + "‸" + expanded.text.substring(expanded.cursor)
            } else {
                expanded.text
            }
            assertEquals(item.text("out"), formatted, item.name)
        }
    }

    @Test
    fun 待办的日子解析补全分组与写回() {
        val file = loadJson("dates.json")
        val now = Templates.Moment.parse(file["now"] as String)!!

        for (raw in file["tasks"] as List<*>) {
            val item = fieldsOf(raw)
            val line = item["text"] as String
            val parsed = TaskDates.parse(line)
            assertEquals(item["day"] as? String, parsed.day?.formatted, "tasks day: $line")
            assertEquals(item["at"] as? String, parsed.at, "tasks at: $line")
            assertEquals(item["show"] as? String, parsed.show, "tasks show: $line")
        }

        for (raw in file["type"] as List<*>) {
            val item = fieldsOf(raw)
            val word = item["word"] as String
            assertEquals(item["out"] as? String, TaskDates.complete(word, now), "type: $word")
        }

        for (raw in file["group"] as List<*>) {
            val item = fieldsOf(raw)
            val day = (item["day"] as? String)?.let(CalendarDay::parse)
            val at = item["at"] as? String
            assertEquals(item["out"] as String, TaskDates.group(day, at, now).code, "group: $day $at")
        }

        for (raw in file["set"] as List<*>) {
            val item = Case(fieldsOf(raw))
            val day = (item["day"] as? String)?.let(CalendarDay::parse)
            val at = item["at"] as? String
            val got = TaskDates.setDate(item.text("text"), day, at)
            assertEquals(item["result"] as? String, got, "set: ${item.name}")
        }
    }

    private fun parseTypingCursor(marked: String): Pair<String, Span> {
        val sb = StringBuilder(marked.length)
        var caret: Int? = null
        var selStart: Int? = null
        var selEnd: Int? = null
        for (ch in marked) {
            when (ch) {
                '‸' -> caret = sb.length
                '‹' -> selStart = sb.length
                '›' -> selEnd = sb.length
                else -> sb.append(ch)
            }
        }
        return if (selStart != null && selEnd != null) {
            sb.toString() to Span(selStart, selEnd)
        } else {
            val c = caret ?: sb.length
            sb.toString() to Span(c, c)
        }
    }

    private fun formatTypingCursor(text: String, selection: Span): String =
        if (selection.isEmpty) {
            text.substring(0, selection.start) + "‸" + text.substring(selection.start)
        } else {
            text.substring(0, selection.start) + "‹" + text.substring(selection.start, selection.end) + "›" + text.substring(selection.end)
        }
}
