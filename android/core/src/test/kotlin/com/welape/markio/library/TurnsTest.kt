package com.welape.markio.library

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertSame
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.yield

class TurnsTest : Bench() {
    @Test
    fun 正做着的时候又要的合用下一趟() = test {
        val turns = Turns(this)
        val gate = CompletableDeferred<Unit>()
        val done = ArrayList<Int>()
        val first = turns.join {
            gate.await()
            done.add(1)
        }
        yield()
        val second = turns.join { done.add(2) }
        assertSame(second, turns.join { done.add(3) }, "后来的看到的一定是要之后的样子，一趟就够")
        gate.complete(Unit)
        second.await()
        first.await()
        assertEquals(listOf(1, 2), done)
        turns.join { done.add(4) }.await()
        assertEquals(listOf(1, 2, 4), done)
    }

    @Test
    fun 停下来以后还能再来() = test {
        val turns = Turns(this)
        repeat(3) { round ->
            val held = turns.join { CompletableDeferred<Unit>().await() }
            if (round > 0) yield()
            val waiting = turns.join { }
            turns.stop()
            for (one in listOf(held, waiting)) throws<CancellationException> { one.await() }
        }
        var isDone = false
        turns.join { isDone = true }.await()
        assertEquals(true, isDone)
    }

    @Test
    fun 前一趟出错不耽误后一趟() = test {
        val scope = kotlinx.coroutines.CoroutineScope(kotlinx.coroutines.SupervisorJob())
        val turns = Turns(scope)
        val bad = turns.join { throw Trouble(Trouble.Code.Offline, "断了") }
        throws<Trouble> { bad.await() }
        var isDone = false
        turns.join { isDone = true }.await()
        assertEquals(true, isDone)
    }
}
