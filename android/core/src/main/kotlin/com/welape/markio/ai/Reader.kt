package com.welape.markio.ai

import com.welape.markio.library.Json
import com.welape.markio.library.Proposal

/** 一次回答里出来的事。 */
sealed interface Heard {
    data class Text(val text: String) : Heard
    data class Thinking(val text: String) : Heard

    /** 参数攒齐了才给。 */
    data class Using(val call: Call) : Heard

    /** 读进去的连同用缓存的，和写出来的。来几次就以最后一次为准。 */
    data class Usage(val read: Int, val wrote: Int) : Heard

    /** 翻笔记翻到了哪一步，一句话，和这一步里有几处没发。 */
    data class Step(val what: String, val hidden: Int = 0) : Heard

    /** 提出来的一处改动。 */
    data class Proposing(val change: Proposal) : Heard

    /** 这一轮收好了，接着往下问要带回去。 */
    data class Kept(val turn: Turn) : Heard

    /** [said] 是要原样带回去的那一份，[failure] 只有没成的时候有。 */
    data class End(val how: How, val said: Turn.Said, val failure: Failure? = null, val code: String = "", val message: String = "") : Heard
}

/** 怎么停下来的。`PAUSE` 是它让原样接着发一次，界面上看不到。 */
enum class How { DONE, LONG, TOOL, REFUSED, FAILED, CUT, PAUSE }

/** 把一个个字节读成一件件事。一个汉字可能断在两包之间，所以攒够一行再认字。只在一个线程上用。 */
internal class Reader(private val wire: Wire, private val from: Source, private val hear: (Heard) -> Unit) {
    private var line = java.io.ByteArrayOutputStream(1024)
    private val pending = StringBuilder()

    /** 不是一条条来的，整个收着，最后当一份读。 */
    private val whole = StringBuilder()
    private var isStream = false
    private val text = StringBuilder()
    private val calls = ArrayList<Call>()
    private var read = 0
    private var wrote = 0
    private var hasUsage = false
    private var stop: String? = null

    /** 已经说完了，后面来的不用再收。 */
    var isOver = false
        private set

    fun feed(bytes: ByteArray, count: Int = bytes.size) {
        var from = 0
        for (at in 0 until count) if (bytes[at] == '\n'.code.toByte()) {
            line.write(bytes, from, at - from)
            from = at + 1
            take()
            if (isOver) return
        }
        line.write(bytes, from, count - from)
    }

    private fun take() {
        val words = line.toByteArray().decodeToString().removeSuffix("\r").removePrefix("\uFEFF")
        line.reset()
        when {
            words.isEmpty() -> { pending.clear(); if (whole.isNotEmpty()) whole.append('\n') }
            words.startsWith("data:") -> {
                isStream = true
                val data = words.substring(5).trim()
                if (data == "[DONE]") { isDone = true; return finish() }
                // 一件事多半就一行；写成几行的，攒到读得懂为止。
                pending.append(if (pending.isEmpty()) "" else "\n").append(data)
                val event = Json.read(pending.toString(), isExact = true) ?: return
                pending.clear()
                event(map(event))
            }
            words[0] == ':' || !words.startsWith("{") && whole.isEmpty() && words.substringBefore(':') in FIELDS -> {}
            !isStream -> whole.append(words).append('\n')
        }
    }

    /** 对面不再说了。 */
    fun finish() {
        if (isOver) return
        if (line.size() > 0) take()
        if (isOver) return
        if (!isStream && whole.isNotBlank()) {
            val all = map(Json.read(whole.toString(), isExact = true))
            if (all.isEmpty()) return end(How.FAILED, Failure(if (Failure.isPage(whole)) Failure.PAGE else "它的回应看不懂"))
            isStream = true
            if (wire == Wire.OPENAI) event(all) else message(all)
            if (isOver) return
        }
        if (wire == Wire.OPENAI) close()
        val how = when (stop) {
            // 只说了停、没说为什么的也算说完；什么都没说就断了的才是断了。
            null -> if (wire == Wire.OPENAI && isDone) How.DONE else How.CUT
            "max_tokens", "length", "model_context_window_exceeded" -> How.LONG
            "tool_use", "tool_calls", "function_call" -> if (calls.isEmpty()) How.CUT else How.TOOL
            "refusal", "content_filter" -> How.REFUSED
            "pause_turn" -> How.PAUSE
            else -> if (calls.isNotEmpty()) How.TOOL else How.DONE
        }
        end(how)
    }

    /** 半路断了。`why` 是不只是断了。 */
    fun cut(why: Failure? = null) { if (!isOver) { if (wire == Wire.OPENAI) flush(); end(How.CUT, why) } }
    private var isDone = false

    private fun fail(code: String, message: String) = end(How.FAILED, Failure.of(code, message), code, message)

    private fun end(how: How, failure: Failure? = null, code: String = "", message: String = "") {
        isOver = true
        // 好好说完了才做工具。出错、断了的那一次，攒齐了的也不算。
        if (how == How.TOOL) for (call in calls) hear(Heard.Using(call))
        val content = blocks.values.filter { it["type"] in listOf("text", "tool_use", "thinking", "redacted_thinking") && isWhole(it) }
        hear(Heard.End(how, Turn.Said(from, text.toString(), if (how == How.TOOL) calls.toList() else emptyList(), if (how == How.TOOL) content else content.filter { it["type"] != "tool_use" }, keep(how)), failure, code, message))
    }

    private fun say(new: String) {
        if (new.isEmpty()) return
        text.append(new)
        hear(Heard.Text(new))
    }

    private fun think(new: String) {
        if (new.isEmpty()) return
        hear(Heard.Thinking(new))
    }

    private fun usage(read: Int?, wrote: Int?) {
        if (read != null) this.read = read
        if (wrote != null) this.wrote = wrote
        if (read != null || wrote != null) hear(Heard.Usage(this.read, this.wrote))
    }

    private fun event(it: Map<String, Any?>) {
        val error = it["error"]
        if (error != null) return map(error).let { about -> fail((about["code"] ?: about["type"])?.toString().orEmpty(), about.words("message").ifEmpty { error as? String ?: "" }) }
        if (wire == Wire.ANTHROPIC) anthropic(it) else openai(it)
    }

    // region 一种说法

    /** 第几块是什么样，照来的先后。 */
    private val blocks = LinkedHashMap<Int, Map<String, Any?>>()
    private val inputs = HashMap<Int, StringBuilder>()
    private val closed = HashSet<Int>()

    /** 没收尾的思考没有签名，带回去对面不认；没收尾的工具参数是半截的。 */
    private fun isWhole(block: Map<String, Any?>) = when (block["type"]) {
        "text" -> block.words("text").isNotEmpty()
        "thinking" -> block.words("signature").isNotEmpty()
        "tool_use" -> calls.any { it.id == block["id"] }
        else -> true
    }

    private fun anthropic(it: Map<String, Any?>) {
        val at = number(it["index"]) ?: 0
        when (it["type"]) {
            "message_start" -> map(map(it["message"])["usage"]).let { usage(read(it), number(it["output_tokens"])) }
            "content_block_start" -> {
                val block = map(it["content_block"])
                blocks[at] = block
                say(if (block["type"] == "text") block.words("text") else "")
                think(if (block["type"] == "thinking") block.words("thinking") else "")
            }
            "content_block_delta" -> {
                val delta = map(it["delta"])
                val block = blocks[at] ?: return
                fun add(key: String) { blocks[at] = block + (key to block.words(key) + delta.words(key)) }
                when (delta["type"]) {
                    "text_delta" -> { add("text"); say(delta.words("text")) }
                    "thinking_delta" -> { add("thinking"); think(delta.words("thinking")) }
                    "signature_delta" -> add("signature")
                    "input_json_delta" -> inputs.getOrPut(at, ::StringBuilder).append(delta.words("partial_json"))
                }
            }
            "content_block_stop" -> shut(at)
            "message_delta" -> {
                stop = map(it["delta"])["stop_reason"] as? String ?: stop
                map(it["usage"]).let { usage(null, number(it["output_tokens"])) }
            }
            "message_stop" -> finish()
            "message" -> message(it)
        }
    }

    private fun shut(at: Int) {
        val block = blocks[at] ?: return
        if (block["type"] != "tool_use" || !closed.add(at)) return
        val words = inputs[at]?.toString().orEmpty()
        // 断在半截的不当工具做。
        val input = if (words.isBlank()) map(block["input"]) else Json.read(words, isExact = true) as? Map<*, *> ?: return
        val call = Call(block.words("id"), block.words("name"), map(input))
        blocks[at] = block + ("input" to call.input)
        calls += call
    }

    /** 一次给完的。 */
    private fun message(it: Map<String, Any?>) {
        if (it["error"] != null) return event(it)
        list(it["content"]).map(::map).forEachIndexed { at, block ->
            blocks[at] = block
            say(if (block["type"] == "text") block.words("text") else "")
            think(if (block["type"] == "thinking") block.words("thinking") else "")
            shut(at)
        }
        map(it["usage"]).let { usage(read(it), number(it["output_tokens"])) }
        stop = it["stop_reason"] as? String
    }

    private fun read(usage: Map<String, Any?>): Int? =
        listOf("input_tokens", "cache_read_input_tokens", "cache_creation_input_tokens").mapNotNull { number(usage[it]) }.let { if (it.isEmpty()) null else it.sum() }

    // endregion

    // region 另一种说法

    /** 正攒着的一个工具。 */
    private class Slot(var id: String = "", var name: String = "", val words: StringBuilder = StringBuilder(), var extra: Map<String, Any?> = emptyMap())
    private val slots = java.util.TreeMap<Int, Slot>()
    private var last = -1
    private val details = ArrayList<Map<String, Any?>>()

    private fun openai(it: Map<String, Any?>) {
        val choice = map(list(it["choices"]).firstOrNull())
        // 有的家把用量写在这一条里面。
        (it["usage"] ?: choice["usage"]).let(::map).let { usage(number(it["prompt_tokens"]), number(it["completion_tokens"])) }
        val delta = map(choice["delta"] ?: choice["message"])
        (delta["reasoning_content"] as? String)?.let(reasoning::append)
        think(delta["reasoning_content"] as? String ?: delta["reasoning"] as? String ?: "")
        for (one in list(delta["reasoning_details"])) detail(map(one))
        when (val content = delta["content"]) {
            is String -> spoken(content)
            is List<*> -> for (part in content.map(::map)) if (part["type"] == "thinking") think(list(part["thinking"]).joinToString("") { map(it).words("text") }) else spoken(part.words("text"))
        }
        (delta["refusal"] as? String)?.let { say(it); if (it.isNotEmpty()) stop = "refusal" }
        for (one in list(delta["tool_calls"])) tool(map(one))
        if (choice["message"] != null) isDone = true
        val why = choice["finish_reason"] as? String ?: return
        if (stop != "refusal") stop = why.ifEmpty { "stop" }
    }

    private fun tool(it: Map<String, Any?>) {
        val id = it.words("id")
        val own = map(it["function"])
        var at = number(it["index"]) ?: if (id.isNotEmpty() && slots.values.none { it.id == id } || last < 0) last + 1 else slots.entries.firstOrNull { it.value.id == id }?.key ?: last
        // 有的家几个工具都说自己是第零个，只有编号不一样。
        slots[at]?.let { if (id.isNotEmpty() && it.id.isNotEmpty() && it.id != id && own.words("name").isNotEmpty()) at = slots.lastKey() + 1 }
        last = at
        val slot = slots.getOrPut(at, ::Slot)
        if (id.isNotEmpty()) slot.id = id
        if (slot.name.isEmpty()) slot.name = own.words("name")
        when (val words = own["arguments"]) { is String -> slot.words.append(words); is Map<*, *> -> slot.words.append(Json.write(words)) }
        slot.extra += it.filterKeys { key -> key !in OWN }
    }

    /** 想的过程一截截来，同一个序号的拼到一起。 */
    private fun detail(it: Map<String, Any?>) {
        val at = if (it["index"] == null) -1 else details.indexOfFirst { old -> old["index"] == it["index"] && old["type"] == it["type"] }
        if (at < 0) { details += it; return }
        val old = details[at]
        details[at] = old + it.filterValues { it != null }.mapValues { (key, value) -> if (key == "text" || key == "summary") old.words(key) + value else value }
    }

    /** 要用工具的那一轮，有的家要把想的原样还给它，不然不接着做。 */
    private val reasoning = StringBuilder()
    private fun keep(how: How): Map<String, Any?> = buildMap {
        if (details.isNotEmpty()) put("reasoning_details", details.toList())
        if (how == How.TOOL && reasoning.isNotEmpty()) put(REASONING, reasoning.toString())
    }

    /** 说完了，攒着的都给出去。 */
    private fun close() {
        flush()
        if (stop == null && isDone) stop = "stop"
        // 没说停就断了，攒着的多半是半截。
        if (stop != null) for ((at, slot) in slots) {
            val input = if (slot.words.isBlank()) emptyMap<String, Any?>() else Json.read(slot.words.toString(), isExact = true) as? Map<*, *> ?: continue
            if (slot.name.isNotEmpty() && stop != "length") calls += Call(slot.id.ifEmpty { "call_$at" }, slot.name, map(input), slot.extra)
        }
        slots.clear()
    }

    /** 本机的模型把想的写在正文开头。 */
    private enum class Part { START, THINK, GAP, TEXT }
    private var part = Part.START
    private val held = StringBuilder()

    private fun spoken(new: String) {
        if (new.isEmpty()) return
        if (part == Part.TEXT) return say(new)
        held.append(new)
        if (part == Part.START) {
            val words = held.trimStart()
            if (words.isEmpty() || words.length < OPEN.length && OPEN.startsWith(words)) return
            if (!words.startsWith(OPEN)) { part = Part.TEXT; return say(held.toString()).also { held.clear() } }
            val rest = words.substring(OPEN.length)
            held.clear()
            held.append(rest)
            part = Part.THINK
        }
        if (part == Part.THINK) {
            // 刚开头的空行不要。
            if (!hasThought) while (held.isNotEmpty() && held[0].isWhitespace()) held.deleteCharAt(0)
            val end = held.indexOf(SHUT)
            if (end < 0) {
                val safe = held.length - (minOf(SHUT.length - 1, held.length) downTo 1).firstOrNull { SHUT.startsWith(held.substring(held.length - it)) }.let { it ?: 0 }
                if (safe > 0) { hasThought = true; think(held.substring(0, safe)); held.delete(0, safe) }
                return
            }
            think(held.substring(0, end))
            held.delete(0, end + SHUT.length)
            part = Part.GAP
        }
        val rest = held.trimStart().toString()
        if (rest.isEmpty()) return
        held.clear()
        part = Part.TEXT
        say(rest)
    }
    private var hasThought = false

    /** 手里还捏着的半截，不是记号就是字。 */
    private fun flush() {
        if (held.isEmpty()) return
        if (part == Part.START) say(held.toString()) else if (part == Part.THINK) think(held.toString())
        held.clear()
    }

    // endregion

    private fun number(value: Any?): Int? = (value as? Number)?.toInt()

    companion object {
        /** 只在一轮工具里带回去的那一样。 */
        const val REASONING = "reasoning_content"
        private val FIELDS = setOf("event", "id", "retry")
        private val OWN = setOf("id", "index", "type", "function")
        private const val OPEN = "<think>"
        private const val SHUT = "</think>"
    }
}
