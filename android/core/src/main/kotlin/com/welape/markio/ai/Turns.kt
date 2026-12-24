package com.welape.markio.ai

import com.welape.markio.library.Json

/** 一家的一个模型。它想的那些只带回给同一家同一个。 */
data class Source(val provider: String, val model: String)

/** 它要用的一样工具。`extra` 是跟着来的、要原样带回去的。 */
data class Call(val id: String, val name: String, val input: Map<String, Any?>, val extra: Map<String, Any?> = emptyMap())

/** 一来一回里的一句。人说的、工具给回去的都是洗过的；它自己说过的照原样还给它。 */
sealed interface Turn {
    class Asked(val text: Cleaned) : Turn

    /** `content` 是它那边一块块的原样，`keep` 是要原样带回去的别的东西。 */
    class Said(val from: Source, val text: String, val calls: List<Call> = emptyList(), val content: List<Map<String, Any?>> = emptyList(), val keep: Map<String, Any?> = emptyMap()) : Turn {
        companion object {
            /** 只有原样的那几块时，字和工具从里面拿。 */
            fun of(from: Source, content: List<Map<String, Any?>>) = Said(
                from, content.filter { it["type"] == "text" }.joinToString("") { it.words("text") },
                content.filter { it["type"] == "tool_use" }.map { Call(it.words("id"), it.words("name"), map(it["input"])) }, content,
            )
        }
    }

    class Did(val results: List<Result>) : Turn
}

class Result(val id: String, val text: Cleaned, val isError: Boolean = false)

/** 里面有没有用工具的记录。 */
internal val List<Turn>.hasTools: Boolean get() = any { it is Turn.Did || it is Turn.Said && it.calls.isNotEmpty() }

/** 要发出去的一次。`isMute` 是工具只列着、不许用：前面用过，记录还在，单子就不能少。 */
class Ask(val model: String, val turns: List<Turn>, val system: Cleaned? = null, val tools: List<Tool> = emptyList(), val most: Int = 16_000, val isMute: Boolean = false)

/** 一次请求写成什么样。 */
internal class Letter(val url: String, val headers: Map<String, String>, val body: Map<String, Any?>) {
    companion object {
        fun of(provider: Provider, base: String, key: String?, ask: Ask): Letter {
            val home = base.trimEnd('/')
            val from = Source(provider.id, ask.model)
            val turns = settled(ask.turns)
            return if (provider.wire == Wire.ANTHROPIC) Letter("$home/v1/messages", headers(provider, key), anthropic(ask, turns, from)) else Letter("$home/chat/completions", headers(provider, key), openai(provider, ask, turns, from))
        }

        /** 名字都用小写。没填密钥就不带。 */
        fun headers(provider: Provider, key: String?): Map<String, String> {
            // 贴进来的密钥常常带着换行，写进头里会出错。
            val clean = key.orEmpty().filter { it in '!'..'~' }
            return if (provider.wire == Wire.ANTHROPIC) mapOf("anthropic-version" to "2026-10-21", "content-type" to "application/json") + if (clean.isEmpty()) emptyMap() else mapOf("x-api-key" to clean)
            else mapOf("content-type" to "application/json") + if (clean.isEmpty()) emptyMap() else mapOf("authorization" to "Bearer $clean")
        }

        /** 说到一半停下来的，工具要过了没有结果。对面要求一一对上，缺的替它补一句；一个字都没说的不带。 */
        private fun settled(turns: List<Turn>): List<Turn> {
            val out = ArrayList<Turn>()
            for ((at, turn) in turns.withIndex()) {
                if (turn is Turn.Said && turn.text.isBlank() && turn.calls.isEmpty()) continue
                if (turn is Turn.Did && (out.lastOrNull() as? Turn.Said)?.calls.isNullOrEmpty()) continue
                out += turn
                if (turn is Turn.Said && turn.calls.isNotEmpty() && turns.getOrNull(at + 1) !is Turn.Did) out += Turn.Did(turn.calls.map { Result(it.id, Cleaned.of("没有做"), isError = true) })
            }
            return out
        }

        private fun anthropic(ask: Ask, turns: List<Turn>, from: Source) = buildMap<String, Any?> {
            put("model", ask.model)
            put("max_tokens", ask.most)
            put("stream", true)
            ask.system?.let { put("system", listOf(mapOf("type" to "text", "text" to it.text, "cache_control" to mapOf("type" to "ephemeral")))) }
            if (ask.tools.isNotEmpty()) put("tools", ask.tools.map { mapOf("name" to it.name, "description" to it.description, "input_schema" to it.input) })
            if (ask.isMute) put("tool_choice", mapOf("type" to "none"))
            val names = Names()
            put("messages", turns.map { turn ->
                when (turn) {
                    is Turn.Asked -> mapOf("role" to "user", "content" to turn.text.text)
                    is Turn.Said -> mapOf("role" to "assistant", "content" to blocks(turn, from, names))
                    is Turn.Did -> mapOf("role" to "user", "content" to turn.results.map { one ->
                        mapOf("type" to "tool_result", "tool_use_id" to names[one.id], "content" to one.text.text) + if (one.isError) mapOf("is_error" to true) else emptyMap()
                    })
                }
            })
        }

        private fun blocks(turn: Turn.Said, from: Source, names: Names): List<Map<String, Any?>> {
            // 原来就是这种说法的照原样，只是换了模型就不带思考。
            val own = turn.content.filter { (it["type"] != "text" || it.words("text").isNotBlank()) && (turn.from == from || it["type"] == "text" || it["type"] == "tool_use") }
            if (own.isNotEmpty()) return own.map { if (it["type"] == "tool_use") it + ("id" to names.add(it.words("id"))) else it }
            return listOfNotNull(turn.text.ifBlank { null }?.let { mapOf("type" to "text", "text" to it) }) + turn.calls.map { mapOf("type" to "tool_use", "id" to names.add(it.id), "name" to it.name, "input" to it.input) }
        }

        /** 工具的编号在整串话里不能重，也只许用字母数字。别家给的常常每次都从头数。 */
        private class Names {
            private val now = HashMap<String, String>()
            private val used = HashSet<String>()

            fun add(id: String): String {
                val plain = id.map { if (it in 'a'..'z' || it in 'A'..'Z' || it in '0'..'9' || it == '_' || it == '-') it else '_' }.joinToString("").ifEmpty { "call" }
                var name = plain
                var at = 1
                while (!used.add(name)) name = "${plain}_${at++}"
                now[id] = name
                return name
            }

            operator fun get(id: String) = now[id] ?: id
        }

        private fun openai(provider: Provider, ask: Ask, turns: List<Turn>, from: Source) = buildMap<String, Any?> {
            put("model", ask.model)
            put(provider.limitKey, ask.most)
            put("stream", true)
            if (provider.tellsUsage) put("stream_options", mapOf("include_usage" to true))
            if (ask.tools.isNotEmpty()) put("tools", ask.tools.map { mapOf("type" to "function", "function" to mapOf("name" to it.name, "description" to it.description, "parameters" to it.input)) })
            if (ask.isMute) put("tool_choice", "none")
            // 上一问里想的不用再带，只有正做着工具的这一轮要。
            val now = turns.indexOfLast { it is Turn.Asked }
            put("messages", listOfNotNull(ask.system?.let { mapOf("role" to "system", "content" to it.text) }) + turns.withIndex().flatMap { (at, turn) ->
                when (turn) {
                    is Turn.Asked -> listOf(mapOf("role" to "user", "content" to turn.text.text))
                    is Turn.Said -> listOf(said(turn, isOwn = turn.from == from, isNow = at > now))
                    is Turn.Did -> turn.results.map { mapOf("role" to "tool", "tool_call_id" to it.id, "content" to it.text.text) }
                }
            })
        }

        private fun said(turn: Turn.Said, isOwn: Boolean, isNow: Boolean) = buildMap<String, Any?> {
            put("role", "assistant")
            // 只叫了工具、没说话的，写成空的，少了这一项有的家不收。
            put("content", turn.text.ifEmpty { null })
            if (isOwn) putAll(if (isNow) turn.keep else turn.keep - Reader.REASONING)
            if (turn.calls.isNotEmpty()) put("tool_calls", turn.calls.map { call ->
                mapOf("id" to call.id, "type" to "function", "function" to mapOf("name" to call.name, "arguments" to Json.write(call.input))) + if (isOwn) call.extra else emptyMap()
            })
        }
    }
}
