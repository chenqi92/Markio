package com.welape.markio.library

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 一次只做一趟。正做着的时候又有人要，后来的合用下一趟，看到的一定是要之后的样子。 */
internal class Turns(private val scope: CoroutineScope) {
    private var running: Deferred<Unit>? = null
    private var next: Deferred<Unit>? = null

    /** 就算马上被叫停也要跑起来，不然 `next` 没人清，后面的全都白等。 */
    @OptIn(ExperimentalCoroutinesApi::class)
    @Synchronized
    fun join(work: suspend () -> Unit): Deferred<Unit> = next ?: run {
        val before = running
        scope.async(start = CoroutineStart.ATOMIC) {
            withContext(NonCancellable) { before?.join() }
            step()
            ensureActive()
            work()
        }.also { next = it }
    }

    @Synchronized
    private fun step() {
        running = next
        next = null
    }

    @Synchronized
    private fun all(): List<Deferred<Unit>> = listOfNotNull(running, next)

    /** 停下来，等手上的收好尾。 */
    suspend fun stop() {
        val all = all()
        all.forEach { it.cancel() }
        all.forEach { it.join() }
    }
}

/** 把发生的事告诉每一个在听的人。 */
internal class Hub(private val scope: CoroutineScope) {
    private val flow = MutableSharedFlow<LibraryEvent>(extraBufferCapacity = 1024, onBufferOverflow = BufferOverflow.DROP_OLDEST)
    val events = flow.asSharedFlow()

    /** 列表一下子变很多次时，合成一次说。 */
    private val saved = HashSet<PlaceID>()

    fun tell(event: LibraryEvent) {
        flow.tryEmit(event)
    }

    fun docsChanged(place: PlaceID) {
        if (!synchronized(saved) { saved.add(place) }) return
        scope.launch {
            delay(150)
            synchronized(saved) { saved.remove(place) }
            tell(LibraryEvent.Docs(place))
        }
    }
}
