package com.welape.markio.library

/** 记在应用自己这里的几个小文件用的 JSON。对象是 `Map`，数组是 `List`，数一律是 `Double`。 */
internal object Json {
    fun write(value: Any?): String = StringBuilder().also { write(value, it) }.toString()

    private fun write(value: Any?, out: StringBuilder) {
        when (value) {
            is Map<*, *> -> value.entries.forEachIndexed { index, (key, inner) ->
                out.append(if (index == 0) "{" else ", ")
                quote("$key", out)
                out.append(": ")
                write(inner, out)
            }.also { out.append(if (value.isEmpty()) "{}" else "}") }
            is List<*> -> value.forEachIndexed { index, inner ->
                out.append(if (index == 0) "[" else ", ")
                write(inner, out)
            }.also { out.append(if (value.isEmpty()) "[]" else "]") }
            null, is Boolean, is Number -> out.append(value)
            else -> quote("$value", out)
        }
    }

    private fun quote(text: String, out: StringBuilder) {
        out.append('"')
        for (unit in text) when {
            unit == '"' || unit == '\\' -> out.append('\\').append(unit)
            unit == '\n' -> out.append("\\n")
            unit < ' ' || unit.isSurrogate() -> out.append("\\u").append("%04x".format(unit.code))
            else -> out.append(unit)
        }
        out.append('"')
    }

    /** 写坏了的是空的，和写着 `null` 一样。`isExact` 是数照原来的写法留着，送回去一个字不差。 */
    fun read(text: String, isExact: Boolean = false): Any? = try {
        val reader = Reader(text, isExact)
        reader.value().takeIf { reader.isOver }
    } catch (_: Broken) {
        null
    }

    /** 照原来写法留着的数。 */
    class Written(private val text: String) : Number() {
        override fun toDouble() = text.toDouble()
        override fun toFloat() = text.toFloat()
        override fun toLong() = toDouble().toLong()
        override fun toInt() = toDouble().toInt()
        override fun toShort() = toInt().toShort()
        override fun toByte() = toInt().toByte()
        override fun toString() = text
        override fun equals(other: Any?) = other is Number && other.toDouble() == toDouble()
        override fun hashCode() = toDouble().hashCode()
    }

    private class Broken : Exception()

    private class Reader(private val text: String, private val isExact: Boolean) {
        private var at = 0

        /** 一层套一层太深的不读，不然会把栈撑破。 */
        private var depth = 0
        val isOver: Boolean get() = peek() == END

        private fun peek(): Char {
            while (at < text.length && text[at] in " \t\r\n") at++
            return if (at < text.length) text[at] else END
        }

        private fun take(unit: Char): Boolean = (peek() == unit).also { if (it) at++ }

        private fun want(isFine: Boolean) {
            if (!isFine) throw Broken()
        }

        fun value(): Any? {
            want(++depth < DEEPEST)
            return read().also { depth-- }
        }

        private fun read(): Any? = when (peek()) {
            '{' -> LinkedHashMap<String, Any?>().also { out ->
                at++
                if (!take('}')) {
                    do {
                        want(peek() == '"')
                        val key = string()
                        want(take(':'))
                        out[key] = value()
                    } while (take(','))
                    want(take('}'))
                }
            }
            '[' -> ArrayList<Any?>().also { out ->
                at++
                if (!take(']')) {
                    do out.add(value()) while (take(','))
                    want(take(']'))
                }
            }
            '"' -> string()
            else -> {
                val start = at
                while (at < text.length && (text[at].isLetterOrDigit() || text[at] in "+-.")) at++
                when (val word = text.substring(start, at)) {
                    "true" -> true
                    "false" -> false
                    "null" -> null
                    else -> word.takeIf { it.lastOrNull()?.isDigit() == true }?.toDoubleOrNull()?.let { if (isExact) Written(word) else it } ?: throw Broken()
                }
            }
        }

        private fun string(): String {
            val out = StringBuilder()
            at++
            while (true) {
                want(at < text.length)
                val unit = text[at++]
                if (unit == '"') return out.toString()
                if (unit != '\\') {
                    out.append(unit)
                    continue
                }
                want(at < text.length)
                when (val sign = text[at++]) {
                    'n' -> out.append('\n')
                    't' -> out.append('\t')
                    'r' -> out.append('\r')
                    'b' -> out.append('\b')
                    'f' -> out.append('\u000c')
                    'u' -> {
                        want(at + 4 <= text.length)
                        out.append((text.substring(at, at + 4).toIntOrNull(16) ?: throw Broken()).toChar())
                        at += 4
                    }
                    else -> out.append(sign)
                }
            }
        }

        private companion object {
            const val END = '\u0000'
            const val DEEPEST = 200
        }
    }
}
