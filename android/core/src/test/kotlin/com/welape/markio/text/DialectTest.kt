package com.welape.markio.text

import java.io.File
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFails
import kotlin.test.assertFailsWith
import kotlin.test.assertNotNull
import kotlin.test.assertNull

/** 几端共用的用例。一次把对不上的都列出来，不是碰到第一条就停。 */
class DialectTest {
    private val wrong = ArrayList<String>()

    private fun check(name: String, want: Any?, got: Any?) {
        if (want != got) wrong.add("$name：$got，应该是 $want")
    }

    private fun report() = assertEquals("", wrong.joinToString("\n\n"))

    @Test fun 文件一个没漏() {
        val found = File(dialect, "markdown").list()!!.filter { it.endsWith(".json") }.sorted()
        assertEquals(markdown.map { "$it.json" }, found)
    }

    /** 新加了一份用例，这里会先说出来：要么写上由谁来跑，要么写进欠着的。 */
    @Test fun 别的用例也一个没漏() {
        val found = dialect.list()!!.filter { it.endsWith(".json") }.sorted()
        assertEquals((others.keys + owed).sorted(), found)
        if (owed.isNotEmpty()) println("还没有实现的用例：${owed.joinToString("、")}")
    }

    /** `html` 和 `public_html` 是渲染器的事，这里不看。 */
    @Test fun 分析() {
        for (file in markdown) for (item in cases("markdown/$file.json", setOf("text", "analysis", "aliases", "html", "public_html"))) {
            val text = item.text("text")
            val found = analyze(text)
            if ("analysis" in item) {
                mismatch(found.fields(text), item["analysis"])?.let { wrong.add("$file ${item.name}$it\n${text.quoted()}") }
            }
            if ("aliases" in item) check(item.name, item["aliases"], found.front?.aliases)
        }
        report()
    }

    @Test fun 标题的锚点() {
        for (item in cases("anchors.json", setOf("headings", "anchors"))) {
            val anchors = Anchors()
            check(item.name, item["anchors"], item.strings("headings").map(anchors::assign))
        }
        report()
    }

    @Test fun 哪里不一样() {
        for (item in cases("compare.json", setOf("old", "new", "marks"))) {
            check(item.name, item["marks"], Compare.marks(item.text("old"), item.text("new")).map { item.text("new").substring(it.start, it.end) })
        }
        report()
    }

    @Test fun 链接指到哪里() {
        for (item in cases("resolve.json", setOf("files", "aliases", "from", "targets"))) {
            val files = item.catalog()
            for ((target, want) in fieldsOf(item["targets"]!!)) {
                check("${item.name} $target", want, Links.resolve(target, item.text("from"), files))
            }
        }
        report()
    }

    @Test fun 改名以后链接怎么写() {
        for (item in cases("rename.json", setOf("files", "aliases", "from", "to", "documents"))) {
            val files = item.catalog()
            for ((path, texts) in fieldsOf(item["documents"]!!)) {
                val (before, after) = texts(texts)!!.also { assertEquals(2, it.size) }
                val changed = Links.retarget(before, path, item.text("from"), item.text("to"), files)
                check("${item.name} $path", after.takeIf { it != before }, changed)
            }
        }
        report()
    }

    @Test fun 标题换了说法链接怎么跟() {
        for (item in cases("heading.json", setOf("path", "files", "aliases", "heading", "to", "documents", "left", "error"))) {
            val path = item.text("path")
            val documents = fieldsOf(item["documents"]!!).mapValues { (_, texts) -> texts(texts)!!.also { assertEquals(2, it.size) } }
            val own = documents.getValue(path)[0]
            val at = (item["heading"] as Double).toInt()
            if ("error" in item) {
                assertEquals(Edits.Failure.Reason.INVALID, assertFailsWith<Edits.Failure>(item.name) { Edits.setHeading(at, item.text("to"), own) }.reason, item.name)
                continue
            }
            val edited = Edits.apply(Edits.setHeading(at, item.text("to"), own), own)
            val job = assertNotNull(Reheading.of(path, analyze(own).headings, analyze(edited).headings, item.catalog()), item.name)
            for ((place, texts) in documents) {
                val text = if (place == path) edited else texts[0]
                val change = job.change(text, place)
                check("${item.name} $place", texts[1], Edits.apply(change.edits, text))
                check("${item.name} $place", texts(fieldsOf(item["left"])[place]).orEmpty(), change.left.map(text::cut))
            }
        }
        report()
    }

    @Test fun 带走几篇抄成什么样() {
        for (item in cases("handoff.json", setOf("files", "aliases", "docs", "linked", "without", "out", "left", "secrets"))) {
            val all = fieldsOf(item["files"]!!)
            val files = Links.Catalog(all.keys)
            for ((path, names) in fieldsOf(item["aliases"])) texts(names)!!.forEach { files.addAlias(it, path) }
            val without = texts(item["without"]).orEmpty().toSet()
            val job = Handoff(item.strings("docs"), item["linked"] == true, files) { all[it] as String? }
            val out = job.copies.filter { it.from !in without }.associate { it.to to if (it.isDoc) job.text(it.from, without) else it.from }
            check(item.name, item["out"], out)
            check(item.name, item["left"] ?: emptyList<Any>(), job.left.map { listOf(it.path, it.link, it.why.code) })
            check(item.name, item["secrets"] ?: 0.0, job.secrets.toDouble())
            // 只看抄出去的这些，每个链接都找得到。
            for (copy in job.copies) {
                val text = out[copy.to]?.takeIf { copy.isDoc } ?: continue
                for (link in analyze(text).links) {
                    if (link.isExternal || link.target.isEmpty()) continue
                    val goal = Links.join(Links.folder(copy.to), Target.decode(link.target)) ?: continue
                    val isSaid = without.isNotEmpty() || job.left.any { it.link == text.cut(link.range) }
                    if (goal !in out && !isSaid) wrong.add("${item.name}：${copy.to} 里的 ${text.cut(link.range)} 指空了")
                }
            }
        }
        report()
    }

    @Test fun 最小改动() {
        for (item in cases("edit.json", setOf("text", "do", "result", "error"))) {
            val text = item.text("text")
            val (verb, job) = fieldsOf(item["do"]).entries.single()
            var error: String? = null
            val result = try {
                Edits.apply(edits(verb, fieldsOf(job), text), text)
            } catch (failure: Edits.Failure) {
                error = failure.reason.name.lowercase()
                null
            }
            check(item.name, item["result"], result)
            check(item.name, item["error"], error)
        }
        report()
    }

    private fun edits(verb: String, job: Map<String, Any?>, text: String): List<TextEdit> {
        val found = analyze(text)
        return when (verb) {
            "set_field" -> Edits.setField(job["key"] as String, fieldValue(job["value"]), text)
            "remove_field" -> Edits.removeField(job["key"] as String, text)
            "set_task" -> Edits.setTask(found.tasks[(job["task"] as Double).toInt()], job["done"] as Boolean, text)
            "set_link_target" -> Edits.setTarget(found.links[(job["link"] as Double).toInt()], job["target"] as String, text)
            else -> error("不认识的动作 $verb")
        }
    }

    @Test fun 编码() {
        for (item in cases("encoding.json", setOf("bytes", "text", "encoding", "newline", "error", "binary"))) {
            val bytes = item.text("bytes").filter { it != ' ' }.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
            check(item.name, item["binary"] ?: false, TextCodec.isBinary(bytes))
            val read = try {
                TextCodec.decode(bytes)
            } catch (_: TextCodec.Failure) {
                null
            }
            check(item.name, "error" !in item, read != null)
            if (read == null || "error" in item) continue
            check(item.name, item["text"], read.text)
            check(item.name, item["encoding"], read.encoding.code)
            check(item.name, item["newline"], read.newline.code)
            check(item.name, bytes.toList(), TextCodec.encode(read.text, read.encoding).toList())
        }
        report()
    }

    @Test fun 用例对不上要说出来() {
        val mine = mapOf("a" to listOf(mapOf("b" to 1.0, "c" to null)))
        assertNull(mismatch(mine, mapOf("a" to listOf(mapOf("b" to 1.0)))), "没写的不管")
        assertNotNull(mismatch(mine, mapOf("a" to listOf(mapOf("b" to 2.0)))))
        assertNotNull(mismatch(mine, mapOf("a" to emptyList<Any>())), "个数要一样")
        assertNotNull(mismatch(mine, mapOf("d" to null)), "不认识的字段")
        assertFails { cases("markdown/basics.json", setOf("text")) }
    }

    private companion object {
        val markdown = listOf(
            "basics", "callouts", "cjk", "code", "credentials", "footnotes", "ignored", "links", "math", "properties", "public", "safety", "tags", "tasks",
        )

        /** 哪一份由哪个测试跑。 */
        val others = mapOf(
            "anchors.json" to "DialectTest", "carets.json" to "CaretTest", "compare.json" to "DialectTest", "edit.json" to "DialectTest", "encoding.json" to "DialectTest",
            "find.json" to "FinderTest", "lines.json" to "LineTest", "quick.json" to "GuessTest", "rename.json" to "DialectTest", "resolve.json" to "DialectTest",
            "skipped.json" to "SkippedTest", "history.json" to "HistoryTest", "retag.json" to "ReplaceTest", "tree.json" to "FileTreeTest",
            "heading.json" to "DialectTest", "handoff.json" to "DialectTest",
            "dates.json" to "Node4DialectTest", "mention.json" to "Node4DialectTest", "paste.json" to "Node4DialectTest",
            "spacing.json" to "Node4DialectTest", "table.json" to "Node4DialectTest", "template.json" to "Node4DialectTest",
            "typing.json" to "Node4DialectTest", "view.json" to "Node4DialectTest",
        )

        /** 欠着的，做完一份挪一份。 */
        val owed = emptySet<String>()
    }
}
