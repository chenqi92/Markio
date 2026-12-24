package com.welape.markio.library

/**
 * 编辑器什么时候存。停笔一会儿就存；一直不停笔，从第一处没存的改动算起，到时候也存一次。
 *
 * 时间都是毫秒，从哪里算起都行，只要一直往前走。
 */
class Rhythm(private val rest: Long = 800, private val longest: Long = 5_000) {
    /** 第一处没存的改动是什么时候。 */
    private var since: Long? = null

    /** 刚改了一处。返回再等多久去存，前一次说的不算了。`isComposing` 是输入法里的字还没定下来，等它定；一直没有下文的也不能不存。 */
    fun typed(now: Long, isComposing: Boolean): Long {
        val first = since ?: now.also { since = it }
        return if (isComposing) COMPOSING else minOf(rest, maxOf(0, first + longest - now))
    }

    /** 存过一次了，成没成都从头算起。 */
    fun saved() {
        since = null
    }

    private companion object {
        const val COMPOSING = 1_500L
    }
}
