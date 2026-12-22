package com.welape.markio.text

/** 文字里的一段，含头不含尾，位置按 UTF-16 算。 */
data class Span(val start: Int, val end: Int) {
    init {
        require(start <= end) { "头在尾的后面：$start..<$end" }
    }

    val length: Int get() = end - start
    val isEmpty: Boolean get() = start == end

    operator fun contains(at: Int): Boolean = at in start until end

    fun shifted(by: Int): Span = if (by == 0) this else Span(start + by, end + by)

    companion object {
        /** 光标停在 `at`。 */
        fun at(at: Int): Span = Span(at, at)
    }
}

internal fun String.cut(span: Span): String = substring(span.start, span.end)
