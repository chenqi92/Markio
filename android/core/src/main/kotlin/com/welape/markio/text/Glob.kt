package com.welape.markio.text

/**
 * 只看哪些文件：`*.md, 日记, !归档`。
 *
 * 用逗号隔开，`!` 开头的是不要。`*` 和 `?` 不跨文件夹，两个星号是随便几层。不带斜杠的管每一层，带了就从最外层算起；
 * 对上一个文件夹就是它里面的全部。不分大小写。
 */
class Glob(words: String) {
    /** 每一层一段。写着 `归档/` 的只能是文件夹。 */
    private class Rule(val parts: List<String>, val isFolder: Boolean)

    private val wanted = ArrayList<Rule>()
    private val unwanted = ArrayList<Rule>()

    init {
        for (word in words.split(',', '，', '\n').map { it.trimmed() }) {
            if (word.isEmpty()) continue
            val isUnwanted = word[0] == '!' || word[0] == '！'
            val path = (if (isUnwanted) word.substring(1) else word).trimmed()
            var parts = path.steps().map(::small)
            if (parts.isEmpty()) continue
            // 只有末尾一个斜杠的也算不带。
            if (parts.size == 1 && !path.startsWith("/")) parts = listOf(ANY) + parts
            (if (isUnwanted) unwanted else wanted).add(Rule(parts, path.endsWith("/")))
        }
    }

    /** 什么都没写就是全部。 */
    val isEmpty: Boolean get() = wanted.isEmpty() && unwanted.isEmpty()

    /** `path` 是从来源的最外层算起的路径，用斜杠隔开。 */
    fun holds(path: String): Boolean {
        if (isEmpty) return true
        val parts = path.steps().map(::small)
        fun isHeld(rule: Rule) = matches(rule, 0, parts, 0)
        return (wanted.isEmpty() || wanted.any(::isHeld)) && unwanted.none(::isHeld)
    }

    private fun small(text: String): String = String(CharArray(text.length) { LetterCase.small[text[it].code] })

    /** `rule` 对完了，`path` 还剩几层，对上的就是一个文件夹。 */
    private fun matches(rule: Rule, at: Int, path: List<String>, to: Int): Boolean {
        if (at == rule.parts.size) return !rule.isFolder || to < path.size
        val part = rule.parts[at]
        if (part == ANY) {
            // 末尾的两个星号是里面的东西，文件夹自己不算。
            if (at == rule.parts.size - 1) return to < path.size
            return (to until path.size).any { matches(rule, at + 1, path, it) }
        }
        return to < path.size && matches(part, path[to]) && matches(rule, at + 1, path, to + 1)
    }

    private fun matches(part: String, name: String): Boolean {
        var at = 0
        var to = 0
        // 最近一个星号后面是哪里，和它吞到了哪里。对不上就让它多吞一个字。
        var star = -1
        var eaten = 0
        while (to < name.length) {
            if (at < part.length && part[at] == '*') {
                star = ++at
                eaten = to
            } else if (at < part.length && (part[at] == '?' || part[at] == name[to])) {
                // 问号是一个字，占两个位置的也是。
                val isPair = part[at] == '?' && name[to].isHighSurrogate() && to + 1 < name.length
                at++
                to += if (isPair) 2 else 1
            } else if (star >= 0) {
                at = star
                to = ++eaten
            } else {
                return false
            }
        }
        return (at until part.length).all { part[it] == '*' }
    }

    private companion object {
        const val ANY = "**"
    }
}
