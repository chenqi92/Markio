package com.welape.markio.editor

import android.text.Spanned
import com.welape.markio.text.Span

/** 账号块收着的时候屏幕上看不到，念给读屏的、交给系统的也不能有。字数不变，光标的位置才对得上，长短又看不出来。 */
internal object Cloak {
    /** 收着的账号块在哪几段。 */
    fun folded(text: Spanned): List<Span> = text.getSpans(0, text.length, Row::class.java).filter { it.look.block == LineLook.Block.Credential && it.look.isFolded }
        .map { Span(text.getSpanStart(it), text.getSpanEnd(it)) }.sortedBy { it.start }

    /** 把 `secrets` 里的换掉：每一块头上八个点，其余是不占地方的字，换行照旧。 */
    fun cover(text: CharSequence, secrets: List<Span>): CharSequence {
        if (secrets.isEmpty()) return text
        val out = StringBuilder(text)
        var last = -1
        var shown = 0
        for (secret in secrets) {
            // 连着的几行是同一块。
            if (secret.start != last) shown = 0
            last = secret.end
            for (at in secret.start.coerceAtLeast(0) until secret.end.coerceAtMost(out.length)) if (out[at] != '\n') out[at] = if (shown++ < 8) '•' else '\u200B'
        }
        return out
    }
}
