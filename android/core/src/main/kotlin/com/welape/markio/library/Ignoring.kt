package com.welape.markio.library

/**
 * 不同步哪些：写法和 `.gitignore` 一样，照真的 git 的答案。
 *
 * git 是一个字节一个字节比的，一个汉字算三个，这里也一样，免得两边说的不同。
 */
internal class Ignoring(text: String) {
    /** 一行规矩。 */
    class Rule private constructor(
        /** 一层一段，空的是随便几层。 */
        private val parts: List<ByteArray>,
        /** 只管文件夹。 */
        val isOnly: Boolean,
        /** 前面不要的，这一条挑回来。 */
        val isBack: Boolean,
    ) {
        /** `path` 一层一段，只看前 `depth` 层。 */
        fun holds(path: List<ByteArray>, depth: Int = path.size): Boolean {
            var at = 0
            var to = 0
            // 最近一个“随便几层”后面是哪里，和它吞到了哪一层。对不上就让它多吞一层。
            var star = -1
            var eaten = 0
            while (to < depth) {
                if (at < parts.size && parts[at].isEmpty()) {
                    // 写在最后的是里面的全部，文件夹自己不算。
                    if (++at == parts.size) return true
                    star = at
                    eaten = to
                } else if (at < parts.size && matches(parts[at], path[to])) {
                    at++
                    to++
                } else if (star >= 0) {
                    at = star
                    to = ++eaten
                } else {
                    return false
                }
            }
            return at == parts.size
        }

        companion object {
            private val ANY = ByteArray(0)

            /** 没写成的、只有说明的是空的。 */
            fun of(written: String): Rule? {
                var line = written.trimEnd('\r')
                if (line.startsWith("#")) return null
                // 行尾的空格不算，前面加了反斜杠的才算。
                while (line.endsWith(" ") && line.dropLast(1).takeLastWhile { it == '\\' }.length % 2 == 0) line = line.dropLast(1)
                val isBack = line.startsWith("!")
                if (isBack) line = line.drop(1)
                val isOnly = line.endsWith("/")
                if (isOnly) line = line.dropLast(1)
                val parts = line.split('/').filter { it.isNotEmpty() }.map { if (it == "**") ANY else it.toByteArray() }
                if (parts.isEmpty()) return null
                // 中间、开头有斜杠的，从最上面一层算起。
                return Rule(if ('/' in line) parts else listOf(ANY) + parts, isOnly, isBack)
            }

            /** 一层里的名字：`*`、`?`、`[…]`，反斜杠后面的照字面。 */
            private fun matches(rule: ByteArray, name: ByteArray): Boolean {
                var at = 0
                var to = 0
                var star = -1
                var eaten = 0
                while (to < name.size) {
                    if (at < rule.size && rule[at] == STAR) {
                        if (++at == rule.size) return true
                        star = at
                        eaten = to
                        continue
                    }
                    val next = if (at < rule.size) one(rule, at, name[to]) else 0
                    if (next > 0) {
                        at = next
                        to++
                    } else if (star >= 0) {
                        at = star
                        to = ++eaten
                    } else {
                        return false
                    }
                }
                return (at until rule.size).all { rule[it] == STAR }
            }

            /** 从 `at` 起的那一个记号对不对得上这个字节。返回它后面是哪里，对不上是 0。 */
            private fun one(rule: ByteArray, at: Int, unit: Byte): Int = when (rule[at]) {
                '?'.code.toByte() -> at + 1
                '['.code.toByte() -> choice(rule, at, unit.toInt() and 0xff)
                SLASH -> if (at + 1 == rule.size) literal(rule, at, unit) else literal(rule, at + 1, unit)
                else -> literal(rule, at, unit)
            }

            private fun literal(rule: ByteArray, at: Int, unit: Byte) = if (rule[at] == unit) at + 1 else 0

            /** 方括号里挑一个。没有收尾的，什么都对不上。 */
            private fun choice(rule: ByteArray, start: Int, unit: Int): Int {
                fun sign(at: Int) = if (at < rule.size) rule[at].toInt() and 0xff else -1
                var at = start + 1
                val isNot = sign(at) == '!'.code || sign(at) == '^'.code
                if (isNot) at++
                val first = at
                var isIn = false
                while (at < rule.size) {
                    if (sign(at) == ']'.code && at > first) return if (isIn != isNot) at + 1 else 0
                    if (sign(at) == '['.code && sign(at + 1) == ':'.code) {
                        val end = (at + 2 until rule.size - 1).firstOrNull { sign(it) == ':'.code && sign(it + 1) == ']'.code }
                        if (end != null) {
                            isIn = isIn || isKind(String(rule, at + 2, end - at - 2, Charsets.ISO_8859_1), unit)
                            at = end + 2
                            continue
                        }
                    }
                    if (rule[at] == SLASH && at + 1 < rule.size) at++
                    val from = sign(at++)
                    var to = from
                    if (sign(at) == '-'.code && at + 1 < rule.size && sign(at + 1) != ']'.code) {
                        at++
                        if (rule[at] == SLASH && at + 1 < rule.size) at++
                        to = sign(at++)
                    }
                    isIn = isIn || unit in from..to
                }
                return 0
            }

            private fun isKind(kind: String, unit: Int): Boolean {
                val sign = unit.toChar()
                val isLetter = sign in 'a'..'z' || sign in 'A'..'Z'
                val isDigit = sign in '0'..'9'
                return when (kind) {
                    "alnum" -> isLetter || isDigit
                    "alpha" -> isLetter
                    "digit" -> isDigit
                    "xdigit" -> isDigit || sign in 'a'..'f' || sign in 'A'..'F'
                    "lower" -> sign in 'a'..'z'
                    "upper" -> sign in 'A'..'Z'
                    "space" -> sign == ' ' || sign in '\t'..'\r'
                    "blank" -> sign == ' ' || sign == '\t'
                    "punct" -> sign in '!'..'~' && !isLetter && !isDigit
                    "cntrl" -> unit < 32 || unit == 127
                    "print" -> sign in ' '..'~'
                    "graph" -> sign in '!'..'~'
                    else -> false
                }
            }

            private const val STAR = '*'.code.toByte()
            private const val SLASH = '\\'.code.toByte()
        }
    }

    private val rules = text.removePrefix("\uFEFF").split('\n').mapNotNull(Rule::of)

    val hasRules: Boolean get() = rules.isNotEmpty()

    /** 这一个文件夹自己是不是整夹不要的。 */
    fun isFolderIgnored(folder: String): Boolean {
        if (rules.isEmpty() || folder.isEmpty()) return false
        val levels = levels(folder)
        return (1..levels.size).any { depth ->
            rules.lastOrNull { it.holds(levels, depth) }?.isBack == false
        }
    }

    /** 这个文件是不是不要的。后写的说了算；上面的文件夹不要了，里面的挑不回来。 */
    fun holds(path: String): Boolean {
        if (rules.isEmpty()) return false
        val levels = levels(path)
        return (1..levels.size).any { depth ->
            val isFolder = depth < levels.size
            rules.lastOrNull { (isFolder || !it.isOnly) && it.holds(levels, depth) }?.isBack == false
        }
    }

    companion object {
        val nothing = Ignoring("")

        fun levels(path: String): List<ByteArray> = path.split('/').map(String::toByteArray)
    }
}
