package com.welape.markio.text

import java.io.File
import org.json.JSONArray
import org.json.JSONObject

/** 仓库里的 `dialect/`、`ai/`、`sync/`，几端的实现读的是同一份。 */
val dialect: File = shared("dialect")
val ai: File = shared("ai")
val sync: File = shared("sync")
private fun shared(name: String) = generateSequence(File("").absoluteFile) { it.parentFile }.map { File(it, name) }.first { it.isDirectory }

/** 用例里的一条。JSON 的对象是 `Map`，数组是 `List`。 */
class Case(private val fields: Map<String, Any?>) {
    val name: String get() = fields["name"] as? String ?: error("有一条用例没有名字")

    operator fun get(key: String): Any? = fields[key]

    operator fun contains(key: String): Boolean = key in fields

    fun text(key: String): String = fields[key] as? String ?: error("“$name”里没有 $key")

    fun strings(key: String): List<String> = texts(fields[key]) ?: error("“$name”里没有 $key")

    fun catalog(): Links.Catalog = Links.Catalog(strings("files")).also { files ->
        for ((path, names) in fieldsOf(this["aliases"])) texts(names)!!.forEach { files.addAlias(it, path) }
    }
}

fun texts(value: Any?): List<String>? = (value as? List<*>)?.map { it as String }

@Suppress("UNCHECKED_CAST")
fun fieldsOf(value: Any?): Map<String, Any?> = value as Map<String, Any?>? ?: emptyMap()

/** `keys` 是认识的字段。多出来的多半是名字写错了，其实没检查，所以要报错。 */
fun cases(name: String, keys: Set<String>, folder: File = dialect): List<Case> {
    val file = fieldsOf(plain(JSONObject(File(folder, name).readText())))
    check(file.keys.all { it == "about" || it == "cases" }) { "$name 的样子不对" }
    return (file["cases"] as List<*>).map { item ->
        val strange = fieldsOf(item).keys - keys - "name"
        Case(fieldsOf(item)).also { check(strange.isEmpty()) { "$name 的“${it.name}”里有不认识的 $strange" } }
    }
}

fun plain(value: Any?): Any? = when (value) {
    is JSONObject -> value.keySet().associateWith { plain(value[it]) }
    is JSONArray -> value.map(::plain)
    is Number -> value.toDouble()
    JSONObject.NULL -> null
    else -> value
}

/** `want` 写了的都要相等，没写的不管。列表的个数也要一样。对不上时说清楚是哪一处。 */
fun mismatch(mine: Any?, want: Any?, at: String = ""): String? {
    if (mine is Map<*, *> && want is Map<*, *>) {
        return want.entries.firstNotNullOfOrNull { (key, value) ->
            if (key in mine) mismatch(mine[key], value, "$at.$key") else "$at：没有 $key 这一项"
        }
    }
    if (mine is List<*> && want is List<*>) {
        if (mine.size != want.size) return "$at：有 ${mine.size} 个，应该是 ${want.size} 个\n$mine\n$want"
        return mine.indices.firstNotNullOfOrNull { mismatch(mine[it], want[it], "$at[$it]") }
    }
    return if (mine == want) null else "$at：$mine，应该是 $want"
}

/** 属性的值，写法和 [FrontMatter.Value] 对应。 */
fun fieldValue(value: Any?): FrontMatter.Value = when (value) {
    is Boolean -> FrontMatter.Value.Bool(value)
    is Double -> FrontMatter.Value.Number(value)
    is String -> FrontMatter.Value.Text(value)
    is List<*> -> FrontMatter.Value.Items(texts(value)!!)
    is Map<*, *> -> FrontMatter.Value.Raw(value["raw"] as String)
    else -> error("$value 不是属性的值")
}

private fun written(value: FrontMatter.Value): Any = when (value) {
    is FrontMatter.Value.Bool -> value.value
    is FrontMatter.Value.Number -> value.value
    is FrontMatter.Value.Text -> value.value
    is FrontMatter.Value.Items -> value.values
    is FrontMatter.Value.Raw -> mapOf("raw" to value.value)
}

/** 写成用例的样子：字段名照用例，位置换成从原文切出来的文字。 */
fun Analysis.fields(text: String): Map<String, Any?> = mapOf(
    "title" to title,
    "front" to front?.let { front ->
        mapOf(
            "span" to text.cut(front.range),
            "fields" to front.fields.map { mapOf("key" to it.key, "value" to written(it.value), "span" to text.cut(it.range)) },
        )
    },
    "headings" to headings.map { mapOf("level" to it.level.toDouble(), "text" to it.text, "anchor" to it.anchor, "span" to text.cut(it.range)) },
    "links" to links.map {
        mapOf(
            "kind" to it.kind.code, "target" to it.target, "anchor" to it.anchor, "label" to it.label,
            "span" to text.cut(it.range), "target_span" to text.cut(it.targetRange), "external" to it.isExternal,
        )
    },
    "tags" to tags.map { mapOf("name" to it.name, "span" to text.cut(it.range)) },
    "tasks" to tasks.map { mapOf("done" to it.isDone, "text" to it.text, "span" to text.cut(it.range), "mark" to text.cut(it.mark)) },
    "blocks" to blocks.map {
        mapOf("kind" to it.kind.code, "text" to it.text, "section" to it.section?.toDouble(), "span" to text.cut(it.range), "id" to it.id)
    },
)
