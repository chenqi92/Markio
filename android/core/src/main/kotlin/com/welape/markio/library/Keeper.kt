package com.welape.markio.library

import java.time.Instant
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 跟上磁盘和远端的变化。 */
internal class Keeper(private val sites: Sites) {
    private var isStarted = false

    fun start() {
        if (isStarted) return
        isStarted = true
        for (place in sites.places) mind(place.id)
    }

    suspend fun stop() {
        isStarted = false
        sites.rest()
    }

    /** 看一遍磁盘，远端的再同步一次。 */
    suspend fun refresh(place: PlaceID) {
        survey(place)
        if (sites.isRemote(place)) sync(place)
    }

    /** 确认那一批是真删了，还是要从还有的那一边补回来。 */
    suspend fun answerHeld(place: PlaceID, isGone: Boolean) {
        val held = sites.site(place).status.held
        if (held.isEmpty()) return
        val engine = sites.engine(place)
        if (isGone) engine.approve(held) else engine.putBack(held)
        sites.update(place) { it.copy(held = emptyList()) }
        sync(place)
    }

    // 看一遍

    suspend fun survey(place: PlaceID) = sites.site(place).surveys.join { look(place) }.finish()

    /** 名单要全才说得准的时候用：刚打开应用，第一遍还没看完就等一等。 */
    suspend fun surveyed(place: PlaceID) {
        if (!sites.site(place).isSurveyed) survey(place)
    }

    /** 被叫停的是那一趟，不是等它的人：等的人要知道没看成，不能悄悄跟着停。 */
    private suspend fun Deferred<Unit>.finish() = try {
        await()
    } catch (_: CancellationException) {
        currentCoroutineContext().ensureActive()
        throw Trouble(Trouble.Code.Other, "刚好停下来了，再试一次")
    }

    private suspend fun look(place: PlaceID) {
        // 多数时候一眨眼就看完了，不用让界面跟着闪。
        val slow = sites.scope.launch {
            delay(400)
            sites.update(place) { it.copy(isIndexing = true) }
        }
        try {
            val incoming = try {
                walk(place)
            } catch (trouble: Trouble) {
                val site = sites.find(place)
                if (trouble.code != Trouble.Code.NotFound || site?.folder == null) throw trouble
                // 自己建的文件夹被改了名：重新找一遍。
                site.folder = null
                walk(place)
            }
            sites.find(place)?.isSurveyed = true
            if (sites.find(place) != null && !sites.isRemote(place)) sites.update(place) { it.copy(trouble = null) }
            incoming.forEach { sites.hub.tell(LibraryEvent.Incoming(it)) }
        } catch (error: Exception) {
            throw noted(error, place)
        } finally {
            slow.cancel()
            sites.update(place) { it.copy(isIndexing = false) }
        }
    }

    private suspend fun walk(place: PlaceID): List<DocID> = Survey(place, sites.folder(place), sites.records) { sites.hub.docsChanged(place) }.run()

    private fun noted(error: Exception, place: PlaceID): Exception {
        if (error is CancellationException) return error
        val trouble = Engine.trouble(error)
        sites.update(place) { it.copy(trouble = trouble.message) }
        return trouble
    }

    // 同步

    suspend fun sync(place: PlaceID) = sites.site(place).syncs.join { exchange(place) }.finish()

    private suspend fun exchange(place: PlaceID) {
        sites.update(place) { it.copy(isSyncing = true) }
        try {
            val engine = sites.engine(place)
            val report = withContext(Dispatchers.Default) { engine.run() }
            if (report.didWork || report.pulled.isNotEmpty() || report.clashes.isNotEmpty()) survey(place)
            val stopped = report.stopped
            sites.update(place) { it.copy(held = report.held, trouble = words(report), lastSynced = if (stopped == null) Instant.now() else it.lastSynced) }
            if (stopped != null) throw stopped
            passing { engine.ledger.setFact(SYNCED, "${Instant.now().toEpochMilli()}") }
            recheck(place)
        } catch (error: Exception) {
            throw noted(error, place)
        } finally {
            sites.update(place) { it.copy(isSyncing = false) }
        }
    }

    private fun words(report: Engine.Report): String? {
        report.stopped?.let { return it.message }
        val (path, why) = report.troubles.minByOrNull { it.key } ?: return null
        val more = if (report.troubles.size > 1) "等 ${report.troubles.size} 个文件" else ""
        return "“${Paths.name(path)}”${more}没同步成：$why"
    }

    // 一直看着

    fun mind(place: PlaceID) {
        if (!isStarted) return
        val site = sites.site(place)
        site.minding += sites.scope.launch {
            while (isActive) {
                val began = System.nanoTime()
                // 没看成的原因已经写在状态里。
                isDone { survey(place) }
                // 看一遍很慢的（别家网盘的文件夹），隔久一点，别一直占着。
                delay(maxOf(sites.pace.look, (System.nanoTime() - began) / 1_000_000 * 10))
            }
        }
        if (!sites.isRemote(place)) return
        site.minding += sites.scope.launch {
            var pause = sites.pace.sync
            while (isActive) {
                // 连不上就越等越久，别一直敲门。
                pause = if (isDone { sync(place) }) sites.pace.sync else minOf(pause * 2, sites.pace.sync * 15)
                delay(pause)
            }
        }
    }

    private suspend fun isDone(work: suspend () -> Unit): Boolean = try {
        work()
        true
    } catch (_: Trouble) {
        false
    }

    /** 刚写过去的还没把握，过一会儿再看一眼。早点看清楚，别处的改动才不会被当成是没看见我写的。 */
    private fun recheck(place: PlaceID) {
        val site = sites.find(place) ?: return
        if (!isStarted || site.recheck != null || site.ledger?.isWaiting() != true) return
        site.recheck = sites.scope.launch {
            delay(sites.pace.recheck)
            site.recheck = null
            isDone { sync(place) }
        }
    }

    /** 应用里刚写过，过一会儿同步出去。 */
    fun syncSoon(place: PlaceID) {
        val site = sites.find(place) ?: return
        if (!isStarted || !sites.isRemote(place)) return
        site.waiting?.cancel()
        site.waiting = sites.scope.launch {
            delay(sites.pace.settle)
            // 从这里起就不再是“等着的”了，接着写不能把正传着的那一趟叫停。
            site.waiting = null
            isDone { sync(place) }
        }
    }

    companion object {
        const val SYNCED = "synced"
    }
}
