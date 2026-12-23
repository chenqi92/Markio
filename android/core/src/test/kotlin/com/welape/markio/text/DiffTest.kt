package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals

class DiffTest {
    private fun letters(text: String) = text.map { "$it" }

    /** 一样短的改法有好几种，每台设备要挑同一种，不然合出来的不一样。这几组和苹果端的用例一样。 */
    @Test fun 一样短的改法总挑同一种() {
        val cases = listOf(
            Triple("aaba", "bba", "0-2:0-1"), Triple("ba", "aaa", "0-1:0-2"), Triple("b", "cbeab", "0-0:0-4"), Triple("fcc", "bbc", "0-2:0-2"),
            Triple("bbea", "eea", "0-2:0-1"),
        )
        for ((old, new, spot) in cases) {
            assertEquals(listOf(spot), Diff.changes(letters(old), letters(new)).map { (a, b) -> "${a.start}-${a.end}:${b.start}-${b.end}" }, "$old → $new")
        }
    }

    @Test fun 照着改得到新的那一份() {
        val dice = Dice(13)
        repeat(3_000) {
            val (old, new) = List(2) { List(dice.roll(0..12)) { "${dice.roll(0..3)}" } }
            val out = ArrayList<String>()
            var at = 0
            for ((from, to) in Diff.changes(old, new)) {
                out += old.subList(at, from.start) + new.subList(to.start, to.end)
                at = from.end
            }
            assertEquals(new, out + old.subList(at, old.size))
        }
    }
}
