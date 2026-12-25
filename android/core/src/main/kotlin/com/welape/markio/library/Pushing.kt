package com.welape.markio.library

import com.welape.markio.library.git.GitVerdict
import java.time.Duration
import java.time.Instant

/** 篮子里的一次推过去，和推不过去的时候怎么办。一处来源一直用同一个：试出来的大小、隔够没有都要记着。 */
internal class Pushing(private val engine: Engine, private val batch: Batching) {
    private val ledger = engine.ledger

    /** 上次推成是什么时候。 */
    private var pushed: Instant? = null

    /** 有的服务器收不了这么大的，被退回来就减下去，推成了再慢慢加回来。 */
    private var most = MOST

    /** 对面明说收不了的里面，最小的有多大。 */
    private var tooMuch = Long.MAX_VALUE

    /** 传到一半断过的里面，最小的有多大。换个地方网可能就好了，传成几次就慢慢放宽。 */
    private var frail = Long.MAX_VALUE

    /** 大的连着几次没传成，歇到什么时候再传。 */
    private var failures = 0
    private var rested: Instant? = null

    /** 在哪个提交上被拒了几次。同一处连着被拒，就不是碰巧撞上了。 */
    private var refused: Pair<String, Int>? = null

    /** 在哪个提交上推了没有回音。看过还是老样子的，再推一次。又没有，就下次再说，别把几十 MB 传来传去。 */
    private var unheard: String? = null

    /** 离下一次能推还要多久。钟往回拨过的，也最多等说好的这么久。 */
    private val wait: Long get() = pushed?.let { engine.gap - Duration.between(it, engine.now()).toMillis() }?.coerceIn(0, engine.gap) ?: 0

    /** 再放 `more` 这么多就超了。`going` 是正在往里放的。太大的单独推，不连累别的。 */
    fun isFull(more: Long, going: Long = 0): Boolean = (batch.load + going).let { load -> load >= most || load > 0 && load + more > most }

    /** 一个就超过一次该传的那么多。 */
    fun isLarge(size: Long): Boolean = size > most

    /** 上行老是断。 */
    val isShaky: Boolean get() = frail != Long.MAX_VALUE

    /** 钟往回拨过的，也最多歇说好的这么久。 */
    val isResting: Boolean get() = rested?.let { Duration.between(engine.now(), it).toMillis() in 1..engine.patience * LONGEST } == true

    /** 应用重开过，接着上次试出来的。 */
    fun recall() {
        val all = ledger.fact(ROOM)?.split(' ')?.mapNotNull { it.toLongOrNull() }?.takeIf { it.size == 3 } ?: listOf(MOST, Long.MAX_VALUE, Long.MAX_VALUE)
        most = all[0].coerceIn(1, MOST)
        tooMuch = all[1]
        frail = all[2]
    }

    private fun save(most: Long = this.most, frail: Long = this.frail) {
        val room = "$most $tooMuch $frail"
        if (room != ledger.fact(ROOM)) ledger.setFact(ROOM, room)
    }

    /** 人点了再试，不歇了。一次传多少照旧：不然点一下就又从最大的断起。 */
    fun relax() {
        failures = 0
        rested = null
    }

    /** 传到一半断在 `load` 这么大的，以后一次传多少、断过的最小有多大。 */
    private fun narrowed(load: Long): Pair<Long, Long> = if (load <= LEAST) most to frail else minOf(frail, load).let { minOf(most, maxOf(LEAST, it / 2)) to it }

    /** 没传成。大的歇一会儿，一次比一次久：不能每停一次笔就把几十兆重传一遍。 */
    private fun tire(load: Long) {
        if (load <= SMALL) return
        rested = engine.now().plusMillis(engine.patience * minOf(LONGEST, 1L shl minOf(failures, 10)))
        failures += 1
    }

    private fun cut(load: Long) {
        narrowed(load).let { (most, frail) ->
            this.most = most
            this.frail = frail
        }
        tire(load)
    }

    /** 传成了这么大的，放宽一点。 */
    private fun widen(load: Long) {
        if (load > SMALL) relax()
        if (frail != Long.MAX_VALUE && load >= most / 2) frail = (frail + frail / 8).let { if (it >= MOST * 2) Long.MAX_VALUE else it }
        if (load > 0) most = maxOf(most, load).times(2).coerceAtMost(minOf(tooMuch, frail) / 2).coerceIn(load.coerceIn(1, MOST), MOST)
    }

    /** 推过去。返回要不要接着做这一趟剩下的。 */
    suspend fun submit(pass: Engine.Pass, report: Engine.Report, again: MutableSet<String>): Boolean {
        // 账本先落了盘再推：推成了，这边却忘了取过什么，下次对不上。
        engine.record(pass)
        if (pass.basket.isEmpty()) return true
        if (wait > 0) engine.rest(wait)
        return send(pass, report, again).also { save() }
    }

    private suspend fun send(pass: Engine.Pass, report: Engine.Report, again: MutableSet<String>): Boolean {
        val all = pass.basket.toList()
        pass.basket.clear()
        val load = batch.load
        var isSent = false
        // 头一次推这个提交。以前推过、没有回音的那一次，不能跟着这一次撤回。
        var fresh: String? = null
        fun undo() = ledger.together {
            all.forEach { it.undo() }
            fresh?.let(ledger::unpush)
        }
        val verdict = try {
            batch.submit { id ->
                ledger.together {
                    all.forEach { it.intend() }
                    if (ledger.push(Ledger.Push(id, batch.head, engine.now(), all.map { it.what }))) fresh = id
                    // 传到一半应用就被收走了的，下次打开从小的来。
                    narrowed(load).let { (most, frail) -> save(most, frail) }
                }
                isSent = true
            }
        } catch (no: Refused) {
            undo()
            val goods = all.filter { it.what.version != null }.map { it to batch.weight(it.what.there) }.filter { it.second > 0 }
            batch.drop()
            val trouble = no.trouble
            if (trouble.code == Trouble.Code.TooLarge && goods.isNotEmpty()) return lighter(all, goods, load, report, again)
            if (trouble.code == Trouble.Code.Exists) {
                for (one in all) report.troubles[one.path] = trouble.message
                return true
            }
            if (isSent) tire(load)
            // 整个请求都不收的（没有权限、让歇一会儿），后面的再传也是白传。
            report.stopped = if (trouble.code == Trouble.Code.TooLarge) Trouble(Trouble.Code.BadServer, trouble.message) else trouble
            return false
        } catch (trouble: Trouble) {
            // 说不清推成没有，打算写的留着，下次看到对面的样子就知道了。
            if (isSent) cut(load)
            batch.drop()
            report.stopped = trouble
            return false
        }
        if (verdict.isTaken == true) {
            // 要么一起记下，要么都没记。
            ledger.together {
                batch.accept()
                all.forEach { it.agree() }
                // 分支动过了，以前没有回音的那几次再也接不上来。
                if (isSent) ledger.unpush()
            }
            if (!isSent) return true
            pushed = engine.now()
            refused = null
            unheard = null
            widen(load)
            return true
        }
        batch.drop()
        all.mapTo(again) { it.path }
        if (verdict.isTaken == null) {
            cut(load)
            return silent(verdict, report)
        }
        undo()
        if (!verdict.isMoved) denied(verdict, report, load)
        return false
    }

    private fun silent(verdict: GitVerdict, report: Engine.Report): Boolean {
        val at = batch.head.orEmpty()
        if (unheard == at) {
            report.stopped = verdict.why ?: Trouble(Trouble.Code.BadServer, "推过去以后服务器的回应不完整")
            unheard = null
        } else {
            unheard = at
        }
        return false
    }

    private suspend fun denied(verdict: GitVerdict, report: Engine.Report, load: Long) {
        val at = batch.head.orEmpty()
        val times = (refused?.takeIf { it.first == at }?.second ?: 0) + 1
        refused = at to times
        // 头一次撞上别人的，多半再来就好。别的没收，附件先不跟着一遍一遍地传。
        if (!verdict.isRace || times > 1) tire(load)
        if (times < if (verdict.isRace) 5 else 2) {
            // 可能是正好和别人撞上，那一边还没写完，等一下再看。
            return engine.rest(times * 1_000L)
        }
        refused = null
        if (verdict.isPolicy) {
            report.refused = verdict.words
            ledger.setFact(Engine.REFUSED, verdict.words)
        } else {
            // 服务器自己出了岔子，好了还要接着推，不能等人来点。
            report.stopped = Trouble(Trouble.Code.BadServer, "服务器没收下：${verdict.words}")
        }
    }

    /** 前面挡着的代理收不了这么大的，分小一点再推。一个文件自己就太大的记下来，内容变了、人点了再试才再传，别的照推。 */
    private fun lighter(all: List<Engine.Staged>, goods: List<Pair<Engine.Staged, Long>>, load: Long, report: Engine.Report, again: MutableSet<String>): Boolean {
        tooMuch = minOf(tooMuch, load)
        val only = goods.singleOrNull()?.first
        if (only != null) {
            ledger.setHeavy(only.path, only.what.hash)
            report.troubles[only.path] = HEAVY
            report.final += only.path
            all.filter { it !== only }.mapTo(again) { it.path }
            return all.size == 1
        }
        most = (if (goods.size == 2) goods.minOf { it.second } else minOf(most, load) / 4).coerceAtLeast(1)
        all.mapTo(again) { it.path }
        return false
    }

    companion object {
        const val HEAVY = "文件太大，服务器不收"
        const val RESTING = "上次没有传成，过一会儿再试"

        /** 一次传多少，记在账本里。 */
        const val ROOM = "room"

        /** 一次最多攒这么多字节。 */
        private const val MOST = 32L shl 20

        /** 断了也不再往小里分。 */
        private const val LEAST = 256L shl 10

        /** 不到这么大的，几句话而已，每次都试。 */
        private const val SMALL = 64L shl 10

        /** 最多歇平常的这么多倍。 */
        private const val LONGEST = 64L
    }
}
