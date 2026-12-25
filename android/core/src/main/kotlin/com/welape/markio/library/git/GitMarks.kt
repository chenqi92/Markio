package com.welape.markio.library.git

import com.welape.markio.library.Ignoring

/** 大文件换成的那张条子：真的内容在 LFS 里，仓库里只有它的编号和大小。 */
internal object GitPointer {
    private const val HEAD = "version https://git-lfs.github.com/spec/v1\n"

    /** 条子上写的大小。不是条子就是空的。 */
    fun size(data: ByteArray): Long? {
        if (data.size >= 1_024 || data.size < HEAD.length || !HEAD.indices.all { data[it].toInt() == HEAD[it].code }) return null
        val lines = String(data).substring(HEAD.length).split('\n')
        if (lines.none { it.startsWith("oid sha256:") }) return null
        return lines.firstOrNull { it.startsWith("size ") }?.substring(5)?.takeIf { text -> text.isNotEmpty() && text.all { it in '0'..'9' } }?.toLongOrNull()
    }
}

/** `.gitattributes` 里只看一样：哪些文件要放进 LFS。直接推原文会绕过它。 */
internal class GitMarks(text: String) {
    private val rules = ArrayList<Pair<Ignoring.Rule, Boolean>>()

    init {
        for (line in text.removePrefix("\uFEFF").split('\n')) {
            val words = words(line.trim())
            if (words.size < 2 || words[0].startsWith("#") || words[0].startsWith("[")) continue
            // 后写的说了算，`-filter`、`!filter` 是又不要了。
            val filter = words.drop(1).lastOrNull { it.trimStart('-', '!') == "filter" || it.startsWith("filter=") } ?: continue
            val rule = Ignoring.Rule.of(words[0]) ?: continue
            if (!rule.isBack) rules += rule to (filter == "filter=lfs")
        }
    }

    /** 名字里有空格的写在双引号里。 */
    private fun words(line: String): List<String> {
        val end = if (line.startsWith("\"")) line.indexOf('"', 1) else -1
        val rest = (if (end > 0) line.substring(end + 1) else line).split(' ', '\t').filter { it.isNotEmpty() }
        return if (end > 0) listOf(line.substring(1, end)) + rest else rest
    }

    fun isLfs(path: String): Boolean {
        if (rules.isEmpty()) return false
        val levels = Ignoring.levels(path)
        return rules.lastOrNull { it.first.holds(levels) }?.second == true
    }
}
