package com.welape.markio.ai

import com.welape.markio.library.Json

/** 说话的方式只有这两种。 */
enum class Wire { ANTHROPIC, OPENAI }

/** 能接的一家。地址后面接着写 `/chat/completions` 或 `/v1/messages`。 */
data class Provider(
    val id: String, val name: String, val wire: Wire, val base: String,
    /** 去哪里拿密钥。 */
    val keys: String?,
    val isKeyless: Boolean = false,
    /** 是本机或者家里的，地址自己填，不加密也行。 */
    val isLocal: Boolean = false,
    /** 大陆能直接用。 */
    val isNear: Boolean = false,
    /** 最多写多少字，写在哪个名字里。 */
    val limitKey: String = "max_tokens",
    val tellsUsage: Boolean = true,
) {
    /** 会不会把一段话换算成一串数。另一种说法的没有这一样。 */
    val canMeasure: Boolean get() = wire == Wire.OPENAI
}

/** 能替人做的一件事。 */
data class Task(
    val id: String, val name: String, val keys: String, val on: On, val put: Put,
    /** 对模型说什么。 */
    val say: String,
) {
    /** 给它看什么：选中的，整篇，光标前面。 */
    enum class On { SELECTION, PAGE, BEFORE }

    /** 结果怎么放：换掉，放在后面，只看。 */
    enum class Put { REPLACE, AFTER, SHOW }

    val needsLanguage get() = "{language}" in say
    val needsWords get() = "{ask}" in say

    /** 填好了的那句话。人写的可能带着花括号，只填一遍。 */
    fun saying(language: String = "", ask: String = ""): String = HOLES.replace(say) { if (it.value == "{ask}") ask else language }

    private companion object { val HOLES = Regex("\\{(?:language|ask)\\}") }
}

/** 让它自己翻笔记时给它的一样工具。 */
data class Tool(val name: String, val description: String, val input: Map<String, Any?>, /** 要改笔记的，只是提出来。 */ val writes: Boolean = false)

/** `ai/` 里几端共用的那几份数据。 */
object Shared {
    val providers: List<Provider> by lazy {
        val all = items(read("providers.json")["providers"]).map(::provider)
        if (Shared::class.java.getResource("$FOLDER/cn.json") == null) all else near(all)
    }

    /** 名字里带着这几个字的，不是拿来说话的。 */
    val hides: List<String> by lazy { words(read("providers.json")["hides"]) }
    private val doings by lazy { read("tasks.json") }
    val tasks: List<Task> by lazy {
        items(doings["tasks"]).map {
            Task(it.text("id"), it.text("name"), it.text("keys"), Task.On.valueOf(it.text("on").uppercase()), Task.Put.valueOf(it.text("put").uppercase()), it.text("say"))
        }
    }
    val languages: List<String> by lazy { words(doings["languages"]) }

    /** 平常说在最前面的规矩。 */
    val system: String by lazy { doings.text("system") }
    private val kit by lazy { read("tools.json") }
    val tools: List<Tool> by lazy { items(kit["tools"]).map { Tool(it.text("name"), it.text("description"), map(it["input"]), it["writes"] == true) } }

    /** 让它自己翻笔记时的规矩。 */
    val toolSystem: String by lazy { kit.text("system") }

    fun provider(id: String?) = providers.firstOrNull { it.id == id }
    fun task(id: String) = tasks.first { it.id == id }

    /** 编译时说了只留大陆能用的，就只有这几家。 */
    internal fun near(all: List<Provider>) = all.filter { it.isNear }

    private fun provider(it: Map<String, Any?>) = Provider(
        it.text("id"), it.text("name"), Wire.valueOf(it.text("wire").uppercase()), it.text("base"), it["keys"] as String?, it["keyless"] == true, it["local"] == true, it["cn"] == true,
        it["limitKey"] as String? ?: "max_tokens", it["usage"] != false,
    )

    private const val FOLDER = "/markio/ai"
    internal fun words(name: String): String = Shared::class.java.getResourceAsStream("$FOLDER/$name")!!.use { it.readBytes().decodeToString() }
    private fun read(name: String): Map<String, Any?> = map(Json.read(words(name), isExact = true))
    private fun items(value: Any?) = (value as List<*>).map(::map)
    private fun words(value: Any?) = (value as List<*>).map { it as String }
    private fun Map<String, Any?>.text(key: String) = get(key) as? String ?: error("ai/ 里少了 $key")
}

/** 种类不对的当空的，对面给什么都不会出错。 */
@Suppress("UNCHECKED_CAST")
internal fun map(value: Any?): Map<String, Any?> = value as? Map<String, Any?> ?: emptyMap()
internal fun list(value: Any?): List<Any?> = value as? List<*> ?: emptyList<Any?>()
internal fun Map<String, Any?>.words(key: String): String = get(key) as? String ?: ""
