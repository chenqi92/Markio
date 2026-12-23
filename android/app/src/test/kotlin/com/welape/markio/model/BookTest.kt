package com.welape.markio.model

import com.welape.markio.library.PlaceID
import kotlin.test.assertEquals
import org.junit.Test

class BookTest {
    @Test
    fun `封面上的书名几行差不多长`() {
        val wants = mapOf("帮助中心" to "帮助\n中心", "茶与水" to "茶与水", "家里的网络" to "家里的\n网络", "Travel notes" to "Travel\nnotes", "" to "")
        for ((name, want) in wants) assertEquals(want, Book("a", PlaceID.randomUUID(), "", name, 1, 0).lines(74.0 / 19))
    }
}
