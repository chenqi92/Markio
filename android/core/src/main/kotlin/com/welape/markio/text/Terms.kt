package com.welape.markio.text

/** 把一句话拆成可以比较的小块：汉字取相邻两个字，西文取整个词，数字连同它的单位。几端和服务端是同一套，改了要一起改。 */
object Terms {
    /** 一个小块，和它在文字里的位置，按字数。 */
    internal class Term(val word: String, val from: Int, val to: Int)

    /** 问到的小块，排好序，不重复。 */
    fun of(text: String): List<String> = set(text).sortedWith(byCode)

    internal fun set(text: String): Set<String> {
        var plain = fold(text.codes()).let { String(it, 0, it.size) }
        for (word in ASKING) plain = plain.replace(word, " ")
        return split(plain.codes()).mapTo(HashSet()) { it.word }
    }

    /** 像不像一句问话。搜索框里打的多半只是几个词，那时不用摆答案。 */
    fun isAsking(text: String): Boolean {
        val plain = text.trim()
        if (plain.length < 3) return false
        if (plain.last() in "?？吗呢") return true
        val codes = fold(plain.codes())
        val words = String(codes, 0, codes.size)
        return QUESTIONS.any { it in words } || words.substringBefore(' ') in OPENERS
    }

    internal fun split(chars: IntArray): List<Term> {
        val out = ArrayList<Term>()
        var i = 0
        while (i < chars.size) {
            val kind = kind(chars[i])
            var end = i + 1
            while (end < chars.size && (kind(chars[end]) == kind || joins(chars, end, kind))) end++
            when (kind) {
                HAN -> {
                    for (at in i until end - 1) {
                        val pair = String(chars, at, 2)
                        if (pair in SOLID || chars[at] !in EMPTY && chars[at + 1] !in EMPTY) out += Term(pair, at, at + 2)
                    }
                    if (end - i == 1 && chars[i] !in EMPTY) out += Term(String(chars, i, 1), i, end)
                }
                LETTER -> String(chars, i, end - i).let { if (it !in LITTLE) out += Term(stem(it), i, end) }
                DIGIT -> out += Term(String(chars, i, end - i) + unit(chars, end), i, end)
            }
            i = end
        }
        return out
    }

    /** 全角变半角，大写变小写。一个字还是一个字，位置对得回原文。 */
    internal fun fold(chars: IntArray) = IntArray(chars.size) {
        val code = when (val old = chars[it]) { in 0xFF01..0xFF5E -> old - 0xFEE0; 0x3000 -> 32; else -> old }
        Character.toLowerCase(code)
    }

    private const val OTHER = 0
    private const val HAN = 1
    private const val LETTER = 2
    private const val DIGIT = 3

    private fun kind(code: Int) = when {
        code in 0x30..0x39 -> DIGIT
        code in 0x3400..0x9FFF || code in 0xF900..0xFAFF || code in 0x20000..0x3FFFF || code in 0x3040..0x30FF || code in 0xAC00..0xD7AF -> HAN
        Character.isLetter(code) || Character.getType(code).toByte().let { it == Character.DECIMAL_DIGIT_NUMBER || it == Character.LETTER_NUMBER || it == Character.OTHER_NUMBER } -> LETTER
        else -> OTHER
    }

    /** 小数点、版本号里的点，连字符连着的词，算在一起。 */
    private fun joins(chars: IntArray, at: Int, kind: Int): Boolean {
        val next = if (at + 1 < chars.size) kind(chars[at + 1]) else OTHER
        return when (kind) {
            DIGIT -> (chars[at] == '.'.code || chars[at] == ','.code) && next == DIGIT
            LETTER -> kind(chars[at]) == DIGIT || chars[at] == '-'.code && next == LETTER
            else -> false
        }
    }

    /** 数字后面的单位：一两个汉字，或者一个西文词，或者百分号、度。 */
    private fun unit(chars: IntArray, end: Int): String {
        val at = if (end < chars.size && chars[end] == 32) end + 1 else end
        if (at >= chars.size) return ""
        return when (kind(chars[at])) {
            HAN -> if (at + 1 < chars.size) String(chars, at, 2).takeIf { it in UNITS } ?: String(chars, at, 1) else String(chars, at, 1)
            LETTER -> {
                var last = at + 1
                while (last < chars.size && kind(chars[last]) == LETTER) last++
                String(chars, at, last - at)
            }
            else -> if (chars[at] in SIGNS) String(chars, at, 1) else ""
        }
    }

    /** 英文的单复数、过去式当一个词。两边用同一种去法就行，不必是真的词。 */
    private fun stem(word: String): String {
        if (word.length < 4 || word.any { it !in 'a'..'z' }) return word
        var out = if (word.endsWith("ss")) word else word.removeSuffix("s")
        for (tail in listOf("ing", "ed")) if (out.endsWith(tail) && out.length - tail.length > 3) { out = out.removeSuffix(tail); break }
        return if (out.length > 4) out.removeSuffix("e") else out
    }

    /** 只说明这是一句问话，不说明问的是什么。先长后短，去掉时才不会剩半截。 */
    private val ASKING = listOf(
        "能不能够", "可不可以", "请问一下", "什么时候", "是不是", "能不能", "会不会", "有没有", "要不要", "为什么", "怎么样", "怎么办", "请问", "你好", "您好", "怎么", "如何",
        "哪一个", "哪个", "哪些", "怎样", "可以", "可否", "能否", "是否", "为何", "什么", "哪里", "哪儿", "多久", "多少", "谢谢", "麻烦", "一下", "这个", "那个", "我想", "想要", "想问",
        "how do i", "how to", "can i", "is there", "does it", "please",
    )

    /** 到处都有的虚字，带着它的两字组没有意义。 */
    private val EMPTY = "的了是在和与就都也还又很把被让给到吗呢吧啊呀么之其而且或但则因所以于这那我你他她它们个会能要有没不".codes().toHashSet()

    /** 带着虚字、却有实在意思的词。没有它们，“会议”“功能”一个都找不到。 */
    internal val SOLID = (
        "会议 开会 例会 周会 晨会 早会 晚会 年会 大会 聚会 会员 会计 会话 会诊 社会 协会 机会 约会 体会 领会 " +
            "能力 功能 性能 智能 技能 节能 能源 能量 职能 产能 要求 要点 要素 重要 主要 摘要 纪要 提要 有限 有效 " +
            "所有 拥有 有关 有氧 持有 个人 个性 个税 都市 成都 首都 在线 存在 所在 和平 总和 饱和 到期 到达 报到 " +
            "签到 到账 还款 归还 还原 还贷 供给 给水 补给 不同 不足 不锈 不良 是非 因素 原因 基因 被子 被告 棉被 " +
            "让步 转让 就业 成就 就诊 目的 的士 了解 没收 沉没 规则 原则 把手 把关 所得 场所 厕所"
        ).split(' ').toHashSet()

    /** 英文里的虚词。 */
    private val LITTLE = "a an the to of in on is are be it i my do and or for with can how what why when where this that".split(' ').toHashSet()
    private val UNITS = setOf("分钟", "小时", "个月")
    private val SIGNS = "%℃°".codes().toHashSet()

    /** 有这几个字的是在问。 */
    private val QUESTIONS = listOf("什么", "怎么", "如何", "哪个", "哪些", "哪里", "哪儿", "哪一", "怎样", "多久", "多少", "多大", "多长", "为何", "谁", "几点", "几号", "是不是", "能不能", "会不会", "有没有", "要不要", "可不可以", "是否", "能否")
    private val OPENERS = "how what why when where who which can does is are should".split(' ').toHashSet()
}
