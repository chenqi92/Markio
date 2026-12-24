package com.welape.markio.ai

/** 放回笔记之前，把模型多说的去掉：头尾的空行，开场白，包在外面的围栏和引号。 */
object Tidy {
    /** [before] 是原来那一段。`isAfter` 是放在后面、不换掉它的，那就不用照它补两头的空白。 */
    fun of(text: String, before: String, isAfter: Boolean = false): String {
        var out = trim(text.replace("\r\n", "\n"))
        val first = out.substringBefore('\n').trim()
        // 原文自己就有引导句的，分不清是谁说的，留着一句客套话好过丢一行原文。
        val own = before.trim().substringBefore('\n').trim()
        if ('\n' in out && first.length <= 60 && OPENING.containsMatchIn(first) && !own.endsWith(':') && !own.endsWith('：')) out = trim(out.substringAfter('\n'))
        if (!before.trimStart().let { it.startsWith("```") || it.startsWith("~~~") }) unfenced(out)?.let { out = trim(it) }
        val start = before.trim().firstOrNull()
        for ((open, close) in QUOTES) {
            if (start != open && out.length > 2 && out.first() == open && out.last() == close && out.substring(1, out.length - 1).none { it == open || it == close }) { out = out.substring(1, out.length - 1); break }
        }
        if (isAfter || out.isEmpty()) return out
        val lead = before.takeWhile { it.isWhitespace() }
        // 原来是空白的，两头是同一处，别补两遍。
        val tail = before.substring(lead.length).takeLastWhile { it.isWhitespace() }
        val body = if (lead.isEmpty()) out else out.trimStart()
        return lead + (if ("\r\n" in before) body.replace("\n", "\r\n") else body) + tail
    }

    /** 去掉头尾的空行，第一行的缩进留着。 */
    private fun trim(text: String): String {
        val end = text.trimEnd()
        val lead = end.length - end.trimStart().length
        return end.substring(end.lastIndexOf('\n', maxOf(0, lead - 1)).let { if (lead == 0 || it < 0) 0 else it + 1 })
    }

    /** 整个包在一对围栏里的，拿出里面的。里面还有围栏的分不清，不动。 */
    private fun unfenced(text: String): String? {
        val fence = Regex("^(`{3,}|~{3,})[^\\n`]*\\n").find(text) ?: return null
        val inside = text.substring(fence.range.last + 1)
        val end = inside.lastIndexOf('\n')
        val (body, last) = if (end < 0) "" to inside else inside.substring(0, end) to inside.substring(end + 1)
        if (last.trim() != fence.groupValues[1] || body.lineSequence().any { it.trimStart().startsWith(fence.groupValues[1]) }) return null
        return body
    }

    /** 答应一声的，或者说到“改写”“译文”这些的才算开场白。别的像“以下三种茶：”，是正文。 */
    private val OPENING = Regex(
        "(?i)^(?:(?:好的|好[，,]|当然|没问题|可以[，,]|sure\\b|certainly\\b|of course\\b).*" +
            "|(?:以下|下面是|这是|here (?:is|are)\\b|here['’]s\\b|below (?:is|are)\\b).*(?:改写|改好|修改|润色|重写|扩写|续写|翻译|译文|校对|订正|整理|总结|摘要|要点|待办|结果|版本|revised|rewritten|polished|edited|corrected|proofread|translat|summar|version|result).*" +
            "|改[写好]后.*|译文如下)[:：]$",
    )
    private val QUOTES = listOf('“' to '”', '"' to '"', '「' to '」')
}
