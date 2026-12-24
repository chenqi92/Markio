package com.welape.markio.library

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

class RhythmTest {
    /** 每隔 `gap` 毫秒打一个字，打 `count` 个，看哪几个时刻存了。 */
    private fun saves(rhythm: Rhythm, gap: Long, count: Int, isComposing: (Int) -> Boolean = { false }): List<Long> {
        val out = ArrayList<Long>()
        var due = Long.MAX_VALUE
        for (at in 0 until count) {
            val now = at * gap
            if (due <= now) {
                out.add(due)
                rhythm.saved()
            }
            due = now + rhythm.typed(now, isComposing(at))
        }
        return out + due
    }

    @Test
    fun 停笔一会儿就存() {
        assertEquals(listOf(800L), saves(Rhythm(), 100, 1))
        assertEquals(listOf(800L, 1_800L, 2_800L), saves(Rhythm(), 1_000, 3))
        assertEquals(listOf(1_700L), saves(Rhythm(), 100, 10))
    }

    @Test
    fun 一直不停笔最多五秒也存一次() {
        val times = saves(Rhythm(), 100, 200)
        assertEquals(5_000, times.first())
        assertTrue(times.zipWithNext().all { (a, b) -> b - a <= 5_100 }, "$times")
        assertTrue(times.size in 4..5, "也不用存得更勤：$times")
    }

    @Test
    fun 组着字的时候不存组完马上存() {
        val rhythm = Rhythm()
        for (at in 0..80) assertTrue(rhythm.typed(at * 100L, isComposing = true) > 800)
        assertEquals(0, rhythm.typed(8_100, isComposing = false), "早就过了五秒，字一定下来就存")
        rhythm.saved()
        assertEquals(800, rhythm.typed(8_200, isComposing = false))
        // 组到一半放下不管的，过一会儿也要存。
        rhythm.saved()
        assertTrue(rhythm.typed(9_000, isComposing = true) in 801..2_000)
    }

    @Test
    fun 没存成的从头算起() {
        val rhythm = Rhythm()
        rhythm.typed(0, isComposing = false)
        assertEquals(0, rhythm.typed(6_000, isComposing = false))
        rhythm.saved()
        // 存不进去的时候接着打字，不会每打一个字都去存一遍。
        assertEquals(800, rhythm.typed(6_100, isComposing = false))
    }
}
