package com.welape.markio.library

import java.time.Instant
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 跟上磁盘和远端的变化。 */
internal class Keeper(private val sites: Sites) {
    private var isStarted = false

    /** 应用在后台，先不看着了。 */
    private var isAway = false
    private var isFront = true

    /** 上次叫醒是什么时候。 */
    private var woken: Long? = null

    fun start() {
        if (isStarted) return
        isStarted = true
        isAway = false
        for (place in sites.places) mind(place.id)
    }

    suspend fun stop() {
        isStarted = false
        sites.rest()
    }

    /** 有窗口看得见，就挂着等对面说变了；都看不见了就不挂，隔一会儿看一次的照旧。 */
    fun front(isFront: Boolean) {
        this.isFront = isFront
        for (place in sites.places) {
            if (isFront) hark(place.id) else deafen(place.id)
        }
    }

    /** 应用到后台去了：不再隔一会儿看一眼。手上的同步照样做完。 */
    fun pause() {
        isAway = true
        for (place in sites.places) sites.find(place.id)?.doze()
    }

    /** 回到前台了、网又通了：不管等到了哪里，马上看一遍，同步一趟。刚叫过的，只是接着看。 */
    fun wake() {
        val now = now()
        val isFresh = woken?.let { now - it < sites.pace.doze } ?: false
        if (!isStarted || isFresh && !isAway) return
        isAway = false
        if (!isFresh) woken = now
        for (place in sites.places) {
            sites.find(place.id)?.doze()
            mind(place.id, isEager = !isFresh)
        }
    }

    private fun isAsked(place: PlaceID): Boolean =
        sites.find(place) != null && sites.place(place).habits.rhythm == SyncRhythm.Asked

    /** 写过还没传出去的，不等了，现在就传一趟。没传成的原因在状态里，下次接着来。 */
    suspend fun flush() = coroutineScope {
        for (place in sites.places) {
            val site = sites.find(place.id) ?: continue
            if (site.isDirty && !site.isStuck && !isAsked(place.id)) launch { isDone { hurry(place.id) } }
        }
    }

    /** 不再等停笔，马上传一趟。 */
    private suspend fun hurry(place: PlaceID) {
        val site = sites.site(place)
        site.waiting?.cancel()
        site.waiting = null
        site.isUrgent = true
        sync(place)
    }

    fun triggerHabitsSync(place: PlaceID) {
        val site = sites.find(place) ?: return
        if (!isStarted || isAway || site.isStuck || isAsked(place) || !sites.isRemote(place)) return
        sites.scope.launch { isDone { sync(place) } }
    }

    /** 离开了这一处的一篇。写过就推的早就在传了，攒着的这时候推，不等它传完。 */
    fun depart(place: PlaceID) {
        val site = sites.find(place) ?: return
        if (!isStarted || !site.isDirty || site.isStuck || isAsked(place) || !sites.isBatched(place)) return
        site.waiting?.cancel()
        site.isUrgent = true
        // 也算“等着的”：这一下就关掉应用的，跟着停，下次打开再推。
        site.waiting = sites.scope.launch {
            site.waiting = null
            isDone { sync(place) }
        }
    }

    /** 看一遍磁盘，远端的再同步一次。 */
    suspend fun refresh(place: PlaceID) {
        survey(place)
        if (!sites.isRemote(place)) return
        // 太大没收的、放不下的，人点了就再试一次。
        sites.site(place).isRetrying = true
        hurry(place)
    }

    /** 确认那一批是真删了，还是要从还有的那一边补回来。 */
    suspend fun answerHeld(place: PlaceID, isGone: Boolean) {
        val held = sites.site(place).status.held
        if (held.isEmpty()) return
        val engine = sites.engine(place)
        if (isGone) engine.approve(held) else engine.putBack(held)
        sites.update(place) { it.copy(held = emptyList()) }
        hurry(place)
    }

    // 看一遍

    suspend fun survey(place: PlaceID) = sites.site(place).surveys.join { look(place) }.finish()

    /** 没人在看磁盘的话，去看一遍，不等它。 */
    fun lookOnce(place: PlaceID) {
        if (!isStarted) sites.scope.launch { isDone { survey(place) } }
    }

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
        if (sites.site(place).isSwapping) throw CancellationException()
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
            if (sites.find(place) != null && !sites.isRemote(place)) sites.update(place) { it.copy(trouble = null, kind = null) }
            incoming.forEach { sites.hub.tell(LibraryEvent.Incoming(it)) }
        } catch (error: Exception) {
            throw noted(error, place)
        } finally {
            slow.cancel()
            sites.update(place) { it.copy(isIndexing = false) }
        }
    }

    private suspend fun walk(place: PlaceID): List<DocID> =
        Survey(place, sites.folder(place), sites.records, { sites.hub.docsChanged(place) }, sites.ledger(place)).run()

    private fun noted(error: Exception, place: PlaceID): Exception {
        if (error is CancellationException) return error
        val trouble = Engine.trouble(error)
        // 别家网盘的文件夹一时没取完，它不同步，说不上多久没成了。等等就好，不用人管。
        val kind = if (trouble.isAway && sites.find(place) != null && !sites.isRemote(place)) Trouble.Code.Other else trouble.code
        sites.update(place) { it.copy(trouble = trouble.message, kind = kind, certificate = trouble.certificate) }
        return trouble
    }

    // 点开了才取

    suspend fun fetch(paths: List<String>, place: PlaceID, progress: (Fetched) -> Unit) {
        val site = sites.site(place)
        val about = sites.place(place)
        if (site.isSwapping) throw Trouble(Trouble.Code.Other, "“${about.name}”正在换，稍等一下")
        val ledger = sites.ledger(place) ?: return
        val wanted = paths.mapNotNull { ledger.laterAt(it) }
        if (wanted.isEmpty()) return
        val allBytes: Long? = if (wanted.any { it.version.size < 0 }) null else wanted.sumOf { it.version.size }
        var doneBytes = 0L
        for (one in wanted) {
            currentCoroutineContext().ensureActive()
            val bringing = site.bringing[one.path]?.takeIf { !it.isOver } ?: run {
                val engine = sites.engine(place)
                val targetPath = one.path
                Bringing(sites.scope) { tell ->
                    withContext(ArrivingContext(tell)) {
                        engine.bring(targetPath)
                    }
                }.also { site.bringing[one.path] = it }
            }
            val before = doneBytes
            val count = wanted.size
            try {
                withContext(Dispatchers.Default) {
                    bringing.join { size, whole ->
                        progress(Fetched(done = before + size, all = allBytes ?: if (count == 1) whole else null))
                    }
                }
                doneBytes = before + maxOf(0L, one.version.size)
            } catch (refused: Refused) {
                if (bringing.isOver && site.bringing[one.path] === bringing) site.bringing.remove(one.path)
                throw refused.trouble
            } catch (err: Throwable) {
                if (bringing.isOver && site.bringing[one.path] === bringing) site.bringing.remove(one.path)
                throw err
            }
            if (bringing.isOver && site.bringing[one.path] === bringing) site.bringing.remove(one.path)
            sites.hub.tell(LibraryEvent.Arrived(place, one.path))
        }
        if (allBytes != null) progress(Fetched(allBytes, allBytes))
        val remaining = runCatching { ledger.laters().size }.getOrDefault(0)
        sites.update(place) { it.copy(later = remaining) }
        survey(place)
    }

    suspend fun reclaim(prefix: String, place: PlaceID): Int {
        val site = sites.site(place)
        if (site.isSwapping) throw Trouble(Trouble.Code.Other, "“${sites.place(place).name}”正在换，稍等一下")
        if (!sites.isRemote(place)) return 0
        val engine = sites.engine(place)
        val count = engine.reclaim(prefix)
        if (count > 0) survey(place)
        return count
    }

    // 同步

    suspend fun sync(place: PlaceID) = sites.site(place).syncs.join { exchange(place) }.finish()

    private suspend fun exchange(place: PlaceID) {
        val site = sites.site(place)
        if (site.isSwapping) throw CancellationException()
        // 传着的时候又写的，算下一趟的。
        val written = site.written
        // 正写着的先不推，只把对面的取进来。攒着的来源才这样。
        val isPatient = sites.isBatched(place) && !site.isUrgent
        val isHolding = isPatient && site.lastWrite?.let { now() - it < sites.pace.pause } == true
        val isRetrying = site.isRetrying
        site.isUrgent = false
        site.isRetrying = false
        site.isOverfull = false
        sites.update(place) { it.copy(isSyncing = true) }
        try {
            val engine = sites.engine(place)
            val report = withContext(Dispatchers.Default) {
                if (isRetrying) engine.retry()
                engine.run(isHolding, if (isPatient) sites.pace.pause else 0)
            }
            if (report.didWork || report.pulled.isNotEmpty() || report.clashes.isNotEmpty()) survey(place)
            val stopped = report.stopped
            sites.update(place) {
                it.copy(
                    held = report.held,
                    trouble = words(report),
                    kind = stopped?.code ?: if (report.refused == null) null else Trouble.Code.NoPermission,
                    refused = report.refused,
                    untouched = report.untouched,
                    unfollowed = report.left,
                    later = report.later,
                    certificate = stopped?.certificate,
                    lastSynced = if (stopped == null) Instant.now() else it.lastSynced,
                    until = if (stopped == null) null else it.until,
                    left = if (stopped == null) null else it.left,
                )
            }
            if (stopped != null) throw stopped
            site.ticking?.cancel()
            site.ticking = null
            // 再来几趟也一样的那些不算没传完：不然每离开一篇、每切走一次，都要为它白跑一趟。
            if (report.troubles.keys.all { it in report.final } && (report.refused != null || !report.isWaiting)) site.sent = written
            passing { engine.ledger.setFact(SYNCED, "${Instant.now().toEpochMilli()}") }
            recheck(place)
        } catch (error: Exception) {
            val notedError = noted(error, place)
            val trouble = notedError as? Trouble
            site.isOverfull = trouble?.code == Trouble.Code.TooLarge && sites.find(place) === site && sites.isBatched(place)
            val waitSec = trouble?.wait
            val until = waitSec?.let { Instant.now().plusMillis((it * 1_000).toLong()) }
            sites.update(place) {
                it.copy(until = until, left = if (until == null) null else it.left)
            }
            if (waitSec != null) {
                tick(place)
                resume(place, waitSec)
            }
            throw notedError
        } finally {
            sites.update(place) { it.copy(isSyncing = false, progress = null) }
        }
    }

    /** 做到第几件了。几千件的时候，一件说一次也太吵。 */
    fun told(done: Int, all: Int, place: PlaceID) {
        if (all < 10 || done % maxOf(1, all / 100) != 0 && done != all) return
        sites.update(place) { it.copy(progress = Progress(done, all)) }
    }

    /** 这台设备上写过、还没传出去的有几个。 */
    suspend fun unsent(place: PlaceID): Int {
        val ledger = sites.ledger(place)
        val about = sites.place(place)
        if (ledger == null || about.isReadOnly) return 0
        return sites.folder(place).run { Engine.unsent(it, ledger, about.habits) }
    }

    private fun words(report: Engine.Report): String? {
        report.stopped?.let { return it.message }
        report.refused?.let { return if (it.isEmpty()) "服务器不让写，改成只收了" else "服务器不让写，改成只收了：$it" }
        val (path, why) = report.troubles.minByOrNull { it.key } ?: return null
        val more = if (report.troubles.size > 1) "等 ${report.troubles.size} 个文件" else ""
        return "“${Paths.name(path)}”${more}没同步成：$why"
    }

    // 一直看着

    /** `isEager` 是马上就看第一遍，不是的话先等一会儿。 */
    fun mind(place: PlaceID, isEager: Boolean = true) {
        if (!isStarted || isAway) return
        val site = sites.site(place)
        site.minding += sites.scope.launch {
            if (!isEager) delay(sites.pace.look)
            while (isActive) {
                val began = System.nanoTime()
                // 没看成的原因已经写在状态里。
                isDone { survey(place) }
                // 看一遍很慢的（别家网盘的文件夹），隔久一点，别一直占着。
                delay(maxOf(sites.pace.look, (System.nanoTime() - began) / 1_000_000 * 10))
            }
        }
        if (!sites.isRemote(place) || isAsked(place)) return
        site.minding += sites.scope.launch {
            var pause = sites.pace.sync
            if (!isEager) delay(pause)
            while (isActive) {
                val longest = sites.pace.sync * 15
                val isBusy = site.status.kind == Trouble.Code.Busy
                if (isBusy) {
                    delay(sites.pace.sync)
                    continue
                }
                // 连不上就越等越久，别一直敲门。密码不对的，敲多了会被对面拉黑，等人来填。
                val basePause = if (site.isHearing) sites.pace.whole else sites.pace.sync
                pause = if (site.isOverfull || isDone { sync(place) }) basePause else if (site.isLockedOut) longest else minOf(maxOf(pause * 2, basePause), longest)
                delay(pause)
            }
        }
        hark(place)
    }

    private fun tick(place: PlaceID) {
        val site = sites.find(place) ?: return
        site.ticking?.cancel()
        site.ticking = sites.scope.launch {
            while (isActive) {
                val left = sites.find(place)?.status?.seconds() ?: return@launch
                if (isFront && !isAway) sites.update(place) { it.copy(left = left) }
                if (left == 0) return@launch
                delay(1_000)
            }
        }
    }

    private fun resume(place: PlaceID, waitSeconds: Double) {
        if (!isStarted) return
        val site = sites.find(place) ?: return
        site.resume?.cancel()
        site.resume = sites.scope.launch {
            delay((waitSeconds * 1_000).toLong() + 50L)
            sites.find(place)?.resume = null
            isDone { sync(place) }
        }
    }

    private fun deafen(place: PlaceID) {
        val site = sites.find(place) ?: return
        site.listening?.cancel()
        site.listening = null
        site.isHearing = false
    }

    private fun hark(place: PlaceID) {
        val site = sites.find(place) ?: return
        if (!isStarted || !isFront || isAway || isAsked(place) || site.listening != null) return
        val origin = sites.places.firstOrNull { it.id == place }?.origin ?: return
        if (origin !is Place.Origin.Dropbox && origin !is Place.Origin.WebDAV && origin !is Place.Origin.Peer) return
        val longest = sites.pace.sync * 5
        val shortest = 500L
        site.listening = sites.scope.launch {
            var pause = 0L
            site.listenAgain?.let { untilMs ->
                val left = untilMs - now()
                if (left > 0) delay(left)
            }
            while (isActive) {
                val began = now()
                try {
                    val current = sites.find(place) ?: return@launch
                    val engine = if (!current.isStuck) (current.engine ?: runCatching { sites.engine(place) }.getOrNull()) else null
                    val ear = engine?.ear
                    if ((ear as? WebDAV)?.news?.isDeaf == true) {
                        current.isHearing = false
                        current.listening = null
                        return@launch
                    }
                    val readyEar = ear?.takeIf { it.isReady }
                    if (readyEar == null) {
                        pause = maxOf(sites.pace.settle, shortest)
                        delay(pause)
                        continue
                    }
                    val (hasChanged, restSec) = withContext(Dispatchers.Default) { readyEar.listen() }
                    if ((readyEar as? WebDAV)?.news?.isDeaf == true) {
                        current.isHearing = false
                        current.listening = null
                        return@launch
                    }
                    val restMs = (restSec * 1_000).toLong()
                    current.listenAgain = now() + restMs
                    current.isHearing = true
                    val isSteady = now() - began > sites.pace.steady
                    val done = if (hasChanged) isDone { sync(place) } else true
                    pause = if (done && (!hasChanged || isSteady)) 0L else maxOf(pause * 2, shortest)
                    pause = maxOf(minOf(pause, if (done) sites.pace.sync else longest), restMs)
                } catch (cancel: CancellationException) {
                    throw cancel
                } catch (trouble: Trouble) {
                    sites.find(place)?.isHearing = false
                    pause = trouble.wait?.let { (it * 1_000).toLong() } ?: minOf(maxOf(pause * 2, maxOf(sites.pace.settle, shortest)), longest)
                } catch (_: Exception) {
                    sites.find(place)?.isHearing = false
                    pause = minOf(maxOf(pause * 2, maxOf(sites.pace.settle, shortest)), longest)
                }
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

    /** 拨钟也不会变的钟，毫秒。 */
    private fun now() = System.nanoTime() / 1_000_000

    /** 刚写过去的还没把握，过一会儿再看一眼。早点看清楚，别处的改动才不会被当成是没看见我写的。 */
    private fun recheck(place: PlaceID) {
        val site = sites.find(place) ?: return
        // 攒着的那种，对面收了就是收了，没有要回头核实的；没有回音的照平常的节奏来。
        if (!isStarted || site.recheck != null || sites.isBatched(place)) return
        // 正问着人的，答了自然会再来一趟。
        val held = site.status.held.toSet()
        if (site.ledger?.waiting()?.any { it !in held } != true) return
        site.recheck = sites.scope.launch {
            delay(sites.pace.recheck)
            site.recheck = null
            isDone { sync(place) }
        }
    }

    /** 应用里刚写过，过一会儿同步出去。 */
    fun syncSoon(place: PlaceID) {
        sites.peerServers[place]?.noteLocalChange()
        val site = sites.find(place) ?: return
        if (!sites.isRemote(place)) return
        site.written += 1
        site.lastWrite = now()
        val isBatched = sites.isBatched(place)
        if (!isStarted || site.isStuck || isAsked(place)) return
        site.waiting?.cancel()
        site.waiting = sites.scope.launch {
            delay(if (isBatched) sites.pace.pause else sites.pace.settle)
            // 时候到了就是到了，不用再比一遍钟。
            if (isBatched) site.isUrgent = true
            // 从这里起就不再是“等着的”了，接着写不能把正传着的那一趟叫停。
            site.waiting = null
            isDone { sync(place) }
        }
    }

    companion object {
        private const val SYNCED = "synced"

        /** 上次同步成是什么时候。 */
        fun synced(ledger: Ledger): Instant? = ledger.fact(SYNCED)?.toLongOrNull()?.let(Instant::ofEpochMilli)
    }
}
