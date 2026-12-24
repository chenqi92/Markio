package com.welape.markio.text

/** 源码那一面怎么上色。只算看得见的几屏，不管整篇。 */
object SourceInk {
    /** 照文件名认语言，认不出来就是空的，不上色。 */
    fun language(file: String): String? {
        val name = file.substringAfterLast('/').lowered()
        val guess = name.split('.').filter { it.isNotEmpty() }.let { if (it.size > 1) it.last() else name }
        return guess.takeIf { CodeLanguage.named(it) != null }
    }

    /** 从头认一遍，位置从 `text` 的开头数起。 */
    fun runs(text: Units, language: String): List<PaintRun> =
        CodeLanguage.named(language)?.tokens(text).orEmpty().map { PaintRun(it.range, PaintRun.Kind.Ink(it.ink)) }

    /** `text` 里的一段，位置还照整篇数。 */
    fun runs(text: Units, range: Span, language: String): List<PaintRun> =
        runs(text.part(range.start, range.length), language).map { PaintRun(it.range.shifted(range.start), it.kind) }
}
