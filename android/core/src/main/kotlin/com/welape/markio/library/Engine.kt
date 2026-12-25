package com.welape.markio.library

import com.welape.markio.library.drives.Listening
import com.welape.markio.library.git.GitRemote
import com.welape.markio.text.byCode
import com.welape.markio.text.canon
import java.time.Duration
import java.time.Instant
import java.util.Locale
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * 让一个文件夹和远端保持一致。
 *
 * 每一篇都先**并进来**再**写回去**：对面有新的，先并进本地，记下“说好的这一版”；本地和它不一样，
 * 再带着它的版本写给对面。说好的那一版因此永远是对面真有过、而且本地已经包含的，断在哪一步都只是重来。
 */
internal class Engine(
    val folder: Folder, val remote: Remote, val ledger: Ledger, val device: String,
    /** 只读的来源只取不传。 */
    val writes: Boolean = true,
    /** 同时处理几篇。 */
    private val width: Int = 4,
    val now: () -> Instant = Instant::now,
    /** 覆盖、删除之前留一份底。 */
    val keep: (path: String, old: ByteArray) -> Unit = { _, _ -> },
    /** 这一趟要动手的有多少件，做完了多少件。 */
    private val progress: (done: Int, all: Int) -> Unit = { _, _ -> },
    /** 两次推送至少隔这么久，毫秒。 */
    val gap: Long = 0,
    /** 歇多少毫秒。测试里不真的等。 */
    val rest: suspend (Long) -> Unit = { delay(it) },
    /** 大的没传成，歇这么多毫秒再传，再没成就加倍。零是不歇。 */
    val patience: Long = 0,
    habits: Habits = Habits(),
    val rechoose: suspend (Habits) -> Unit = {},
    val isMetered: () -> Boolean = { false },
    val journal: Journal? = null,
) {
    /** 攒着写的那一种，别的是空的。 */
    val batch = remote as? Batching
    private val pushing = batch?.let { Pushing(this, it) }
    val ear: Listening? get() = remote as? Listening

    @Volatile var currentHabits: Habits = habits
        private set

    fun setHabits(next: Habits) {
        currentHabits = next
    }

    val isSending: Boolean get() = writes && currentHabits.direction != Direction.Receive
    val isTaking: Boolean get() = currentHabits.direction != Direction.Send

    private class Fullness(val size: Long, val turn: Int, val atNano: Long, val times: Int, val why: Trouble) {
        val waitNanos: Long
            get() = if (times < 2) 0L else 60_000_000_000L * minOf(RAREST_MINUTES, 1L shl minOf(times - 1, 10))
    }

    private val fullLock = Any()
    private var turn = 0
    private var full: Fullness? = null

    fun crowded(size: Long): Trouble? = synchronized(fullLock) {
        val current = full ?: return null
        if (size < current.size) return null
        if (current.turn == turn || System.nanoTime() - current.atNano < current.waitNanos) current.why else null
    }

    fun noteFull(size: Long, why: Trouble) {
        if (size < BULKY) return
        synchronized(fullLock) {
            val prev = full
            val nextTimes = if (prev == null) 1 else if (prev.turn == turn) prev.times else prev.times + 1
            val minSize = minOf(size, prev?.size ?: Long.MAX_VALUE)
            full = Fullness(minSize, turn, System.nanoTime(), nextTimes, why)
        }
    }

    fun clearFull(size: Long) = synchronized(fullLock) {
        val prev = full
        if (prev != null && size >= prev.size) full = null
    }

    /** 写到对面的哪里。对面不分大小写的，文件夹照它已经有的写。 */
    fun placeOf(item: Item, local: String): String = (if (remote.isCaseBlind) item.path else local).canon()

    class Report {
        /** 本地内容被换过的。 */
        val pulled = HashSet<String>()
        val clashes = ArrayList<String>()

        /** 没同步成的，和原因。 */
        val troubles = HashMap<String, String>()

        /** 其中再来几趟也一样的：文件变了、人来管了才有用。攒着的来源才分。 */
        val final = HashSet<String>()

        /** 少了一大批，等人确认的。 */
        var held: List<String> = emptyList()

        /** 登录失效、断网这些，剩下的都没做。 */
        var stopped: Trouble? = null

        /** 这一趟动过东西。 */
        var didWork = false

        /** 对面有、这里不碰的，和原因。不算没同步成。 */
        var untouched: List<Untouched> = emptyList()

        /** 只发模式下，对面多出来或改过、没有跟的。 */
        var left: List<Untouched> = emptyList()

        /** 还有几个按需附件没取到这台设备上。 */
        var later: Int = 0

        /** 对面不让写了，它的原话。 */
        var refused: String? = null

        /** 本地有要传的，这一趟说好了先不传。 */
        var isWaiting = false
    }

    /** 两边都说得清的一篇。`path` 过了 `canon()`，`local` 和 `remote` 里是各自原来的写法。 */
    class Item(val path: String, var base: Ledger.Base? = null) {
        var local: String? = null
        var hash: String? = null
        var stamp: String = ""
        var remote: RemoteFile? = null
        var isUnclear = false
        var isOutside = false

        /** 本地有多少字节。 */
        var size = 0L

        /** 本地什么时候写的。 */
        var written: Instant? = null
        val isRemoval: Boolean get() = base != null && (local == null || remote == null)

        /** 只是把对面的取进来，本地没有要传的。 */
        private val isTaking: Boolean get() = remote != null && (local == null || base != null && hash == base?.hash)

        /** 附件先传出去，再传引用它们的文档，别处看到时图已经在了。取进来的反过来，先看得到字，大文件慢慢来。最后才删。 */
        val stage: Stage get() = if (isRemoval) Stage.Removing else if (Paths.isDoc(path)) Stage.Docs else if (isTaking) Stage.Taking else Stage.Sending

        /** 两边哪一份更新，按那一份的时间。 */
        val touched: Instant get() = maxOf(written ?: Instant.MIN, remote?.version?.modified ?: Instant.MIN)
    }

    enum class Stage { Sending, Docs, Taking, Removing }

    /** 一趟里大家共用的。 */
    class Pass(
        val traits: RemoteTraits,
        val sent: Map<String, List<Ledger.Sent>>,
        /** 上次去删、没等到回音的。 */
        val leaving: Set<String>,
        /** 本地每个文件的内容。 */
        val hashes: Map<String, String>,
        /** 人说了要放回去的，照规矩不推也推。应用里从仓库里挪过去的，一会儿也放在这里。 */
        val moved: HashSet<String> = HashSet(),
        /** 只取不传：还没到推的时候，或者对面不让写了。本地删的、改名的也都先放着。 */
        val isHolding: Boolean = false,
        /** 这么多毫秒之内刚写过的先放着，多半是别的程序正写着。 */
        val pause: Long = 0,
    ) {
        var held: Set<String> = emptySet()

        /** 换了名字的，旧名字不算丢了。 */
        val renamed = HashSet<String>()

        /** 有说好的、这一趟没看清楚的。 */
        val unsure = HashSet<String>()

        /** 本地没列成的文件夹。 */
        var unseen: List<String> = emptyList()
        var holds: (String) -> Boolean = { true }
        var beforeHashes: Map<String, Ledger.Hash> = emptyMap()
        val released = HashSet<String>()

        fun hides(path: String): Boolean = unseen.any { it.isEmpty() || path == it || path.startsWith("$it/") }

        // 下面这些攒着的来源才用得上。

        /** 取来的写不进这台设备：满了、没有权限。这一趟不再取了，取来也是白取。 */
        @Volatile var blocked: Trouble? = null

        /** 有刚写过的在等，删的也跟着等：可能是同一篇挪了地方，不能旧的先没了，新的还没到。 */
        var isPausing = false

        /** 攒着还没推的。 */
        val basket = ArrayList<Staged>()

        /** 取来的只轻轻记了一笔，还没落到磁盘上。 */
        @Volatile var isLight = false

        /** 本地新冒出来、照规矩不推的。 */
        val strays = ArrayList<Item>()

        /** 本地新冒出来、这会儿读不出来的，也就还没传。 */
        val unread = ArrayList<Item>()

        /** 其中一个字没改过的，就是仓库里原来那一份，放到哪里都行。 */
        val carried = HashSet<String>()

        /** 挪到了推不上去的地方，对面原来那份先不删：原来在哪里，现在在哪里。 */
        val kept = HashMap<String, String>()

        /** 本地哪一个文件正好是对面的这一份内容。 */
        val twins = HashMap<String, String>()

        /** 单独推也太大的，和当时的内容。 */
        var heavy: Map<String, String> = emptyMap()

        /** 这一份以前打算写过，还没有回音。 */
        fun isOld(plan: Ledger.Sent): Boolean = sent[plan.path].orEmpty().any { !it.isHeard && it.mine == plan.mine && it.before == plan.before }
    }

    /** 篮子里一样东西在账本上要做的。 */
    class Staged(
        /** 做的是什么。 */
        val what: Ledger.Pushed,
        /** 推之前记下打算写什么。 */
        val intend: () -> Unit,
        /** 收了，说好的换成这一版。 */
        val agree: () -> Unit,
        /** 没收，打算写的撤回。 */
        val undo: () -> Unit,
    ) {
        val path: String get() = what.path
    }

    class Outcome {
        val pulled = ArrayList<String>()
        val clashes = ArrayList<String>()

        /** 还要再来一趟的。 */
        val again = ArrayList<String>()
        var didWork = false

        /** 有要传的，先放着。 */
        var isWaiting = false

        /** 没成，再来几趟也一样。 */
        var isFinal = false

        /** 没成，是这台设备上写不进去。 */
        var isBlocked = false
    }

    /** 像是只传了一半的，第一次看见是什么时候。 */
    private val suspects = HashMap<String, Instant>()

    fun suspected(name: String): Instant = synchronized(suspects) { suspects.getOrPut(name, now) }

    /** 刚写过，多半还没写完。时间写在以后的说不准，不等它。 */
    fun isFresh(item: Item, pass: Pass): Boolean = pass.pause > 0 && item.written?.let { Duration.between(it, now()).toMillis() in 0 until pass.pause } == true

    /** 撤回这一次打算写的。上一次没有回音的也写过这一份，就留着：这一次没收，不等于那一次没写成。 */
    fun withdrawing(plan: Ledger.Sent, pass: Pass): () -> Unit {
        val isOld = pass.isOld(plan)
        return { if (!isOld) ledger.withdraw(plan) }
    }

    /** 大的刚没传成过，附件先歇一会儿，字照传。 */
    val isResting: Boolean get() = pushing?.isResting == true

    /** 从那时到现在过了多少秒。 */
    fun since(date: Instant): Double = Duration.between(date, now()).toMillis() / 1000.0

    /**
     * 同步到没有事可做。连目录都列不出来才报错，单个文件的失败记在结果里。
     *
     * `isHolding` 是这一趟只把对面的取进来，本地的先不动对面；`pause` 是这么多毫秒之内刚写过的先不传。攒着的来源才用得上。
     */
    suspend fun run(isHolding: Boolean = false, pause: Long = 0): Report {
        return try {
            val report = goRun(isHolding, pause)
            journal?.end(report.stopped?.let(::plainly), report.troubles)
            report
        } catch (cancel: CancellationException) {
            journal?.close()
            throw cancel
        } catch (err: Exception) {
            journal?.end(plainly(trouble(err)))
            throw err
        }
    }

    private suspend fun goRun(isHolding: Boolean, pause: Long): Report {
        ledger.belong(remote.identity)
        remote.use(ledger, isSending)
        synchronized(fullLock) { turn += 1 }
        pushing?.recall()
        val traits = connect()
        val report = Report()
        report.refused = if (batch == null) null else ledger.fact(REFUSED)
        try {
            for (round in 1..ROUNDS) {
                report.troubles.clear()
                report.final.clear()
                val again = pass(traits, report, isHolding && batch != null, if (batch == null) 0 else pause, isLast = round == ROUNDS)
                if (again.isEmpty() || report.stopped != null) break
                // 正好在最后一趟知道对面不让写的，不用再等谁。
                if (round == ROUNDS && report.refused == null) {
                    for (path in again) report.troubles[path] = "一直有人在改，先放一放"
                    // 也可能是服务器换了脾气，下次重新试一遍它会什么。
                    ledger.setTraits(null)
                }
            }
        } finally {
            batch?.tidy()
        }
        ledger.sweep()
        return report
    }

    private fun plainly(t: Trouble): String =
        if (t.code == Trouble.Code.Busy) "让歇一会儿" else t.message

    /** 人点了再试一次：太大没收的，也许服务器肯收了；放不下的，再取一遍看看。 */
    fun retry() {
        synchronized(fullLock) { full = null }
        ledger.belong(remote.identity)
        remote.use(ledger, isSending)
        ledger.lighten()
        batch?.lighten()
        pushing?.relax()
        synchronized(clogs) { clogs.clear() }
        (remote as? WebDAV)?.lookWhole()
    }

    /** 那一批确实不要了，下一趟照删。刚写过去、还没核实的也算：人看过才答的。 */
    fun approve(paths: List<String>) = ledger.together {
        ledger.allow(paths)
        paths.forEach(ledger::unsend)
    }

    /** 不是真删的：忘掉以前说好的，下一趟从还有的那一边补齐。仓库里后来写明了不要的，人说了要，也放回去。 */
    fun putBack(paths: List<String>) = ledger.together {
        for (path in paths) {
            ledger.forget(path)
            if (batch != null) ledger.want(path)
        }
    }

    @Volatile private var looked: RemoteTraits? = null

    private suspend fun connect(): RemoteTraits {
        looked?.let { return it }
        ledger.traits()?.let {
            remote.recall(it)
            return it
        }
        val traits = remote.probe(isSending)
        // 只读时没试过写，以后能写了要重新试。Git 会什么是定好的，不用。
        if (isSending || batch != null) ledger.setTraits(traits) else if (remote.isExact) looked = traits
        return traits
    }

    // 一趟

    private suspend fun pass(traits: RemoteTraits, report: Report, isHolding: Boolean, pause: Long, isLast: Boolean): Set<String> {
        // 先看记着的，再看磁盘：正好这时候挪的，不会被当成又不在了。
        val moves = ledger.moves()
        val wanted = if (batch == null) HashSet() else ledger.wanted().toHashSet()
        remote.setRealm(Realm(currentHabits, isBlind = remote.isCaseBlind || folder.isCaseBlind))
        val local = folder.run { it.list() }
        val there = remote.list()
        val pending = batch?.let { recount(it) }.orEmpty()
        val bases = respelled(ledger.bases(), local, there)
        val knownHashes = ledger.hashes()
        val aliases = folder.run { aliases(it, local, bases, there) }
        val followed = followFolders(bases, knownHashes, local, there)
        val reach = Realm(currentHabits, isBlind = remote.isCaseBlind || folder.isCaseBlind)
        val holds: (String) -> Boolean = { path ->
            reach.holds(path) || (followed.isNotEmpty() && path in bases && followed.any { Paths.isInside(path, it) })
        }
        val managedItems = if (reach.isWhole) local.items else local.items.filter { holds((aliases[it.path] ?: it.path).canon()) }
        val hashes = hash(managedItems, report, isPeek = !reach.isWhole)
        turn(there, hashes)
        val refreshedBases = ledger.bases()
        val pass = Pass(traits, ledger.sent(), ledger.leaving(), hashes, wanted, isHolding || report.refused != null, pause)
        pass.holds = holds
        pass.beforeHashes = knownHashes
        pass.heavy = ledger.heavy()
        pass.unseen = local.unseen
        report.untouched = if (there.isWhole || batch != null) {
            there.unseen.filter { reach.holds(it.key) }.map { Untouched(it.key, it.value) }.sortedWith(compareBy(byCode) { it.path })
        } else {
            emptyList()
        }
        val items = pair(refreshedBases, local, there, aliases, pass, report, pending, reach.isWhole)
        remember(there, reach)
        settleLaters(items, pass, there)
        if (moves.isNotEmpty()) {
            // 挪过去的那一个又不在了（在别的软件里删的、又挪走的）：以后那个名字上的是另一篇。
            val latersNow = ledger.laters().mapTo(HashSet()) { it.path }
            val here = local.items.mapTo(HashSet()) { (aliases[it.path] ?: it.path).canon() } + latersNow
            for ((from, now) in moves) if (now !in here && !local.hides(now)) {
                ledger.unmove(from, now)
                ledger.disallow(from)
            }
        }
        return try {
            val again = settle(items, pass, report, isLast)
            tellSendOnly(items)
            if (!isTaking) {
                report.left = unfollowedItems(items)
            } else {
                report.left = emptyList()
            }
            report.later = ledger.laters().size
            again
        } finally {
            record(pass)
            journal?.flush()
        }
    }

    private fun unfollowedItems(items: List<Item>): List<Untouched> {
        val out = ArrayList<Untouched>()
        for (item in items) {
            val file = item.remote ?: continue
            if (item.base == null && item.local == null) {
                out += Untouched(file.path, "对面多出来的，只发模式没有取")
            } else if (item.local != null && (item.base == null || !item.base!!.isAt(file))) {
                val agreed = ledger.bases()[item.path]
                if (agreed == null || !agreed.isAt(file)) {
                    out += Untouched(file.path, "对面改过了，只发模式没有盖掉")
                }
            }
        }
        return out.sortedWith(compareBy(byCode) { it.path })
    }

    /**
     * 推过、没听到回音的那几次，到底推成了没有。对面的历史说得准，照着字去猜说不准：别处接着同一句写过的，会写成两句。
     *
     * 推成了的，从那一版接着算。返回还说不准的那几次里有哪几篇：也许还在路上，别急着忘掉。
     */
    private suspend fun recount(batch: Batching): Set<String> {
        val pushes = ledger.pushes()
        val since = pushes.firstOrNull()?.since
        if (pushes.isEmpty()) return emptySet()
        if (batch.head == since) {
            // 对面还是老样子。过了这么久的，不会再来了。
            val fresh = pushes.filter { since(it.at) <= HALF_SENT }
            if (fresh.isEmpty()) ledger.unpush()
            return fresh.flatMapTo(HashSet()) { push -> push.files.map { it.path } }
        }
        val there = batch.landed(pushes.mapTo(HashSet()) { it.id }, since)
        ledger.together {
            val allowed = ledger.allowed()
            for (push in pushes) if (push.id in there) for (one in push.files) landed(one, one.path in allowed)
            ledger.unpush()
        }
        return emptySet()
    }

    /** 那一次其实推成了，照推成了记。以后本地又改过、又放回来的，都是在这一版上做的。 */
    private fun landed(one: Ledger.Pushed, isAllowed: Boolean) {
        one.old?.let(ledger::forget)
        if (one.version == null) return ledger.forget(one.path)
        ledger.agree(Ledger.Base(one.path, one.there, one.hash, one.version), null)
        // 后来在应用里删的，不用再问。
        if (isAllowed) ledger.allow(listOf(one.path))
    }

    private suspend fun settle(items: MutableList<Item>, pass: Pass, report: Report, isLast: Boolean): Set<String> {
        val straying = if (batch != null || pass.strays.isNotEmpty()) Straying(this, batch, pass) else null
        val again = Renames(this, pass, straying, report).follow(items).toMutableSet()
        if (batch != null && straying != null) {
            // 仓库里写明了不要的，新的不传。早就在里面的、从里面挪过去的照常。
            items.removeAll { it.base == null && it.remote == null && straying.isIgnored(it) }
            straying.findTwins(items)
        } else {
            findTwins(items, pass)
        }
        report.later = putOff(items, pass)
        if (again.isNotEmpty()) report.didWork = true
        report.held = holdBack(items, pass)
        pass.held = report.held.toSet()

        val busy = items.filterTo(HashSet()) { isBusy(it, pass) }
        val stages = items.sortedByDescending { it.touched }.groupBy { it.stage }.toMutableMap()
        // 上行老是断的：字先走，附件从小的开始，一个传不完的不能挡着别的。
        val isShaky = pushing?.isShaky == true
        if (isShaky) stages[Stage.Sending]?.let { stages[Stage.Sending] = it.sortedBy { item -> pushing!!.isLarge(item.size) } }
        val order = if (isShaky) listOf(Stage.Docs, Stage.Sending, Stage.Taking, Stage.Removing) else Stage.entries
        batch?.expect(wanted(order.flatMap { stages[it].orEmpty() }, pass))
        var done = 0
        val tell = { item: Item -> if (item in busy) progress(++done, busy.size) }
        for (stage in order) {
            val some = stages[stage].orEmpty()
            if (stage == Stage.Removing) {
                Straying.keepUnsent(this, some, items, pass, report, again)
                if (straying != null) pass.isPausing = (pass.pause > 0 || isResting) && report.isWaiting
            }
            // 推不上去的，剩下的重看一趟再说。
            if (!work(some, pass, report, again, tell)) return again
            if (isShaky && stage == Stage.Docs && report.stopped == null && !pushing!!.submit(pass, report, again)) return again
        }
        // 反正还要再来一趟的，到时候一起推，少一个提交。
        if (report.stopped != null || again.isNotEmpty() && !isLast || pushing?.submit(pass, report, again) == false) return again
        // 对面的写不进来，不耽误这边的推过去。推完了才说。
        report.stopped = report.stopped ?: pass.blocked
        return again
    }

    /** 接下来要从对面取的，照要取的先后。 */
    private suspend fun wanted(items: List<Item>, pass: Pass): List<RemoteFile> = folder.run {
        items.mapNotNull { item ->
            val file = item.remote
            if (file == null || item.base?.isAt(file) == true || item.path in pass.held || clogged(item, file) != null || item.local == null && !hasRoom(file.path)) return@mapNotNull null
            file.takeIf { pass.twins[file.version.hash.orEmpty()] == null && ready(item, file, pass) == null }
        }
    }

    /** 对面那一版的内容。本地、账本里正好有一样的，就不用去取。 */
    suspend fun fetch(item: Item, file: RemoteFile, pass: Pass): Remote.Read {
        val same = if (file.version.hash == null) null else folder.run { ready(item, file, pass) }
        if (same != null) {
            val isVerified = batch != null || item.base == null || remote.look(file.path)?.isSame(file.version) == true
            if (isVerified) return Remote.Read(same, file.version.copy(size = same.size.toLong(), hash = null))
        }
        pass.blocked?.let { throw it }
        clogged(item, file)?.let { throw it }
        return remote.read(file.path, file.version)
    }

    private suspend fun findTwins(items: List<Item>, pass: Pass) {
        val sizes = items.mapNotNullTo(HashSet()) { item ->
            if (item.base == null && item.local == null && item.remote?.version?.hash != null) item.remote?.version?.size else null
        }
        if (sizes.isEmpty()) return
        for (item in items) {
            val base = item.base ?: continue
            val local = item.local ?: continue
            if (item.hash != base.hash || item.size !in sizes) continue
            val hash = item.remote?.takeIf { base.isAt(it) }?.version?.hash ?: folder.run { quietly(local) }?.let(remote::hashOf)
            if (hash != null) pass.twins.putIfAbsent(hash, local)
        }
    }

    /** 取来了写不进这台设备的一份：是哪一版、为什么、连着几次、什么时候再试。 */
    private class Clog(val tag: String?, val why: Trouble, val times: Int, val until: Instant)

    private val clogs = HashMap<String, Clog>()

    private fun clogged(item: Item, file: RemoteFile): Trouble? = synchronized(clogs) { clogs[item.path] }?.takeIf { it.tag == file.version.tag && Duration.between(now(), it.until).toMillis() in 1..patience * 64 }?.why

    /** 这一份写不进来：隔久一点再取，一次比一次久。盘满着的时候，不能一分钟把同样的几十兆取一遍。 */
    fun clog(item: Item, why: Trouble) = synchronized(clogs) {
        val tag = item.remote?.version?.tag
        val times = clogs[item.path]?.takeIf { it.tag == tag }?.times ?: 0
        clogs[item.path] = Clog(tag, why, times + 1, now().plusMillis(patience * (1L shl minOf(times, 6))))
    }

    internal fun ready(item: Item, file: RemoteFile, pass: Pass): ByteArray? {
        val wanted = file.version.hash ?: return null
        return sequence {
            // 本地没动过的就是说好的那一版，对面既然不是它，不用再算。
            if (item.local != null && item.hash != null && item.hash != item.base?.hash) yield(quietly(item.local!!))
            for (one in pass.sent[item.path].orEmpty()) yield(ledger.text(one.mine))
            pass.twins[wanted]?.let { yield(quietly(it)) }
        }.firstOrNull { it != null && (file.version.size < 0 || it.size.toLong() == file.version.size) && remote.hashOf(it) == wanted }
    }

    private fun quietly(local: String): ByteArray? = try {
        folder.read(local)
    } catch (_: Trouble) {
        null
    }

    /** 这台设备上放不放得下这个名字。放不下的别每一趟都白取一遍。 */
    fun hasRoom(path: String): Boolean = folder.item(path) == null || folder.has(path)

    /**
     * 取来一篇记一篇，只是不等磁盘：真的磁盘上落一次盘要好几毫秒，几千篇不能一篇一次。
     *
     * 不能攒着以后再记：手机上应用随时会被收走，文件已经换了、账本还不知道，接着改过的一句就会写成两句。
     */
    fun note(pass: Pass, record: () -> Unit) {
        if (!remote.isExact) return record()
        ledger.lightly(record)
        pass.isLight = true
    }

    /** 前面记的都落到磁盘上。 */
    fun record(pass: Pass) {
        if (!pass.isLight) return
        pass.isLight = false
        ledger.settle()
    }

    /** 真要取、要写、要删的，不是看一眼就过去的。 */
    private fun isBusy(item: Item, pass: Pass): Boolean {
        val file = item.remote
        val base = item.base ?: return file != null || writes
        if (item.local == null || file == null) return item.path !in pass.held && (item.local != null || file != null)
        return !base.isAt(file) || writes && item.hash != base.hash
    }

    /** 返回要不要接着做后面的。攒满了，手上的都收好尾才停下来，先推一次。 */
    private suspend fun work(items: List<Item>, pass: Pass, report: Report, again: MutableSet<String>, tell: (Item) -> Unit): Boolean {
        val rest = ArrayDeque(items)
        while (true) {
            some(rest, pass, report, again, tell)
            if (report.stopped != null || pushing == null || rest.isEmpty() && !pushing.isFull(0)) return true
            if (!pushing.submit(pass, report, again)) return false
        }
    }

    /** 本地要传的有多大。只取不传的是零。 */
    private fun weight(item: Item): Long = if (item.local == null || item.hash == item.base?.hash) 0 else item.size

    private suspend fun some(rest: ArrayDeque<Item>, pass: Pass, report: Report, again: MutableSet<String>, tell: (Item) -> Unit) = coroutineScope {
        var offline = 0
        var blocked = 0
        // 附件一个一个地拿：几个几十兆的一起解开放在手上，手机的内存就满了。取是合在一起取的，不会慢多少。
        val width = if (batch != null && rest.firstOrNull()?.stage == Stage.Taking) 1 else width
        // 正在往篮子里放的有多大。
        var going = 0L
        fun next(): Item? = synchronized(report) {
            val item = rest.firstOrNull()?.takeIf { report.stopped == null && pushing?.isFull(weight(it), going) != true }
            item?.also {
                rest.removeFirst()
                going += weight(it)
            }
        }
        repeat(minOf(width, rest.size)) {
            launch {
                while (true) {
                    val item = next() ?: break
                    val done = Outcome()
                    val failure = attempt { Settling(this@Engine, pass, item, done).run() }
                    synchronized(report) {
                        going -= weight(item)
                        when (failure) {
                            null -> {
                                offline = 0
                                blocked = 0
                                report.pulled += done.pulled
                                report.clashes += done.clashes
                                again += done.again
                                if (done.didWork) report.didWork = true
                                if (done.isWaiting) report.isWaiting = true
                            }
                            // 列完目录以后又有人动过，再看一趟就好。
                            is Folder.Changed, is Refused.Changed -> again += item.path
                            else -> {
                                val trouble = trouble(failure)
                                report.troubles[item.path] = trouble.message
                                // 这台设备放不下的名字、对面已经给了别的东西的名字，也要人来管。
                                val isName = trouble.code == Trouble.Code.InvalidName || failure is Refused.No && trouble.code == Trouble.Code.Exists
                                if (batch != null && (done.isFinal || isName)) report.final += item.path
                                if (batch != null && done.isBlocked) blocked += 1
                                if (done.isWaiting) report.isWaiting = true
                                // 对面让整处都歇一会儿，接着问只会歇得更久。
                                if (trouble.code == Trouble.Code.Busy) report.stopped = trouble
                                // 一个大文件取太久，不等于网断了。
                                if (trouble.isAway && (trouble.code == Trouble.Code.Offline || item.stage != Stage.Taking)) offline += 1
                                if (blocked == 3) pass.blocked = trouble
                                // 连着几次连不上，继续下去只会更糟。
                                if (trouble.code == Trouble.Code.BadCredentials || trouble.code == Trouble.Code.Untrusted || offline >= 3) report.stopped = report.stopped ?: trouble
                            }
                        }
                        tell(item)
                    }
                }
            }
        }
    }

    /** 说得清的那几种错误交回来，别的（叫停、程序写错了）照样抛。 */
    private suspend fun attempt(work: suspend () -> Unit): Exception? = try {
        work()
        null
    } catch (error: Trouble) {
        error
    } catch (error: Refused) {
        error
    } catch (error: Folder.Changed) {
        error
    } catch (error: Database.Failure) {
        error
    }

    /** 列完以后又没了的、读不出来的，这一趟先不管。 */
    private suspend fun hash(localItems: List<Folder.Item>, report: Report, isPeek: Boolean = false): Map<String, String> = folder.run { folder ->
        hashes(folder, ledger, localItems, now(), keepAllKnown = isPeek) { path, trouble ->
            if (trouble.code == Trouble.Code.TooLarge) {
                report.troubles[path] = trouble.message
                if (batch != null) report.final += path
            }
        }
    }

    /** 把说好的、本地、对面三份名单里同一篇放到一起。有一边没看清楚的不管。 */
    private fun pair(
        bases: Map<String, Ledger.Base>,
        local: Folder.Listing,
        there: RemoteListing,
        aliases: Map<String, String>,
        pass: Pass,
        report: Report,
        pending: Set<String>,
        isWholeRealm: Boolean = true,
    ): MutableList<Item> {
        val items = HashMap<String, Item>()
        fun item(path: String) = path.canon().let { key -> items.getOrPut(key) { Item(key) } }
        fun tell(path: String, why: String) {
            report.troubles[path] = why
            // 攒着的来源目录总是列全的，这几样都要人来管。
            if (batch != null) report.final += path
        }
        for ((path, base) in bases) {
            // 从前同步过、现在不管了的：两边都看不见，不等于两边都删了。
            if (Skipped.hidesPath(path) || !pass.holds(path)) {
                ledger.forget(path)
                pass.released += path
            } else {
                item(path).base = base
            }
        }
        for (one in local.items.sortedWith(compareBy(byCode.thenBy { it }) { it.path })) {
            val mapped = aliases[one.path] ?: one.path
            val norm = mapped.canon()
            if (!pass.holds(norm)) {
                if (!isWholeRealm) {
                    val outside = Item(norm)
                    outside.local = one.path
                    outside.written = one.modified
                    outside.size = one.size
                    outside.stamp = one.stamp
                    outside.hash = pass.hashes[one.path.canon()]
                    outside.isOutside = true
                    pass.strays += outside
                }
                continue
            }
            val item = item(mapped)
            if (item.local != null) {
                tell(item.path, "这台设备上有两个名字看起来一样的文件，只同步了一个")
                continue
            }
            item.local = one.path
            item.written = one.modified
            item.size = one.size
            item.stamp = one.stamp
            item.hash = pass.hashes[one.path.canon()]
            // 没下载的、读不出来的，内容不知道，先不动它。
            if (item.hash == null) item.isUnclear = true
        }
        val known = bases.values.mapTo(HashSet()) { it.there }
        // 两个名字只差拼法时，以前同步过的那个优先。
        for (file in there.files.sortedByDescending { it.path in known }) {
            if (!pass.holds(file.path)) continue
            val item = item(file.path)
            if (item.remote != null) tell(item.path, "对面有两个名字看起来一样的文件，只同步了一个") else item.remote = file
        }
        for (item in items.values) {
            if (item.local == null && local.hides(item.path)) item.isUnclear = true
            val why = if (item.remote == null) there.why(item.path) else null
            if (why != null) {
                item.isUnclear = true
                if (item.local != null && item.hash != item.base?.hash) tell(item.path, why)
            }
            // 是我删掉的，不是别人：本地又有了就是新的，不能跟着再删一遍、改一遍。
            if (item.path in pass.leaving && (item.local != null || item.remote == null)) {
                val file = item.remote
                // 对面还是删之前的那一版，那一次就没有删成：说好的照样算数，接着改过的才有原来的可比。
                if (file != null && item.base?.isAt(file) == true) ledger.stay(item.path) else item.base = null
            }
        }
        for (path in pass.sent.keys + pass.moved) {
            // 两边都没有，也没说好过：那一次没写成，或者写完又删了。
            if (path !in items && path !in pending && there.why(path) == null && !local.hides(path)) ledger.forget(path)
        }
        pass.unsure += items.values.filter { it.base != null && it.isUnclear }.map { it.path }
        pass.unread += items.values.filter { it.base == null && it.remote == null && it.local != null && (it.hash == null || batch == null && it.isUnclear) }
        if (batch != null) {
            // 仓库里写明了不要的，太大、读不出来都和它没有关系。
            for (item in pass.unread) if (batch.ignores(item.local!!.canon()) && item.path !in pass.moved) report.troubles -= item.path
            pass.strays += items.values.filter { Straying.isStray(it, batch) }.sortedWith(compareBy(byCode) { it.path })
        }
        return items.values.filter { !it.isUnclear }.sortedWith(compareBy(byCode) { it.path }).toMutableList()
    }

    private fun aliases(folder: Folder, local: Folder.Listing, bases: Map<String, Ledger.Base>, there: RemoteListing): Map<String, String> {
        val here = local.items.mapTo(HashSet()) { it.path.canon() }
        val all = (bases.keys + there.files.map { it.path.canon() }).toHashSet()
        fun key(path: String): String = Paths.join(Paths.folder(path).uppercase(Locale.ROOT), Paths.name(path)).canon()
        val lost = all.filter { it !in here && '/' in it }.groupBy(::key).mapValues { (_, list) -> list.minWith(byCode) }
        val strangers = if (remote.isCaseBlind) {
            there.files.map { it.path }.filter { it.canon() !in here && it.canon() !in bases }.groupBy(::blind).mapValues { (_, list) -> list.minWith(byCode) }
        } else {
            emptyMap()
        }
        if (lost.isEmpty() && !remote.isCaseBlind) return emptyMap()
        val out = HashMap<String, String>()
        for (item in local.items) {
            val path = item.path
            val norm = path.canon()
            if (norm in all) continue
            val fromLost = if ('/' in norm) {
                lost[key(norm)]?.takeIf { remote.isCaseBlind || (folder.isFolder(Paths.folder(it)) && folder.isAlias(Paths.folder(it), Paths.folder(path))) }
            } else {
                null
            }
            val known = fromLost ?: strangers[blind(norm)] ?: if (remote.isCaseBlind) remote.spell(path) else path
            if (known.canon() != norm) out[path] = known
        }
        return out
    }

    /** 对面改了大小写：说好的那些还是原来的，跟着它写，不能当成少了一篇、多了一篇。 */
    private fun respelled(bases: Map<String, Ledger.Base>, local: Folder.Listing, there: RemoteListing): Map<String, Ledger.Base> {
        if (!remote.isCaseBlind) return bases
        var current = bases
        val changed = current.values.map { it to remote.spell(it.path).canon() }
            .filter { (old, now) -> now != old.path && now !in current }
        if (changed.isNotEmpty()) {
            ledger.respell(changed.map { (old, now) -> Triple(old.path, now, remote.spell(old.there)) })
            current = ledger.bases()
        }
        val far = there.files.mapTo(HashSet()) { it.path.canon() }
        val late = current.values.filter { it.path !in far }
        if (late.isEmpty()) return current
        val here = local.items.mapTo(HashSet()) { remote.spell(it.path).canon() }
        val both = far.filter { it in here && it !in current }.groupBy(::blind)
        val found = late.filter { it.path !in here }.mapNotNull { old ->
            val now = both[blind(old.path)]?.firstOrNull() ?: return@mapNotNull null
            Triple(old.path, now, now)
        }
        if (found.isEmpty()) return current
        ledger.respell(found)
        return ledger.bases()
    }

    /**
     * 一下子少了一大批，或者全没了：先不删，等人确认。
     *
     * 一直问到人答了为止：全没了以后，中间改过一篇、别人补回来一篇，少的看着不多了，也不算答过。
     */
    private fun holdBack(items: List<Item>, pass: Pass): List<String> {
        val allowed = ledger.allowed()
        val asked = ledger.fact(HELD)
        val mark = { path: String -> if (remote.isCaseBlind) blind(path) else path }
        val open = asked?.split('\n')?.mapTo(HashSet(), mark).orEmpty()
        val known = items.filter { it.base != null && (it.local != null || it.remote != null) }
        val goneThere = if (isTaking) known.filter { it.remote == null } else emptyList()
        val goneHere = if (isSending) known.filter { it.local == null } else emptyList()
        val held = ArrayList<String>()
        for (missing in listOf(goneThere, goneHere)) {
            val paths = missing.map { it.path }.filter { it !in allowed && it !in pass.renamed }
            val isMany = paths.isNotEmpty() && (paths.size == known.size && pass.renamed.isEmpty() || paths.size >= 5 && paths.size * 10 > known.size)
            held += if (isMany) paths else paths.filter { mark(it) in open }
        }
        held += pass.unsure.filter { mark(it) in open && it !in allowed }
        held.sortWith(byCode)
        val asking = held.joinToString("\n").ifEmpty { null }
        if (asking != asked) ledger.setFact(HELD, asking)
        return held
    }

    companion object {
        private const val ROUNDS = 6
        private const val RAREST_MINUTES = 15L
        private const val BULKY = 1L shl 20

        /** 不看大小写的时候是哪一个。 */
        fun blind(path: String): String = path.canon().uppercase(Locale.ROOT)

        /** 对面不让写的那句话记在账本里，重新连上、人点了再试才去掉。 */
        const val REFUSED = "refused"

        /** 问了还没答的，一行一个。 */
        private const val HELD = "held"

        /** 再试一次能不能写。 */
        fun forgive(ledger: Ledger) {
            for (fact in listOf(REFUSED, GitRemote.OVERFULL, Pushing.ROOM)) ledger.setFact(fact, null)
            ledger.lighten()
        }

        /** 写完隔这么久（秒）再看还在，才算没被同时写的人盖掉。看过之前少了的都补回去，不去猜是谁删的。 */
        const val CROSSING = 30L

        /** 像是只传了一半的，最多等这么久（秒）。 */
        const val HALF_SENT = 600

        /** 本地每个文件的内容。大小、时间和编号都没变的用上次算好的。 */
        fun hashes(folder: Folder, ledger: Ledger, items: List<Folder.Item>, now: Instant, keepAllKnown: Boolean = false, missed: (String, Trouble) -> Unit): Map<String, String> {
            val known = ledger.hashes()
            val out = HashMap<String, String>()
            val new = HashMap<String, Ledger.Hash>()
            for (item in items) {
                if (item.isAway || item.isLater) continue
                val path = item.path.canon()
                val ready = known[path]
                if (ready != null && ready.stamp == item.stamp && item.stamp.isNotEmpty()) {
                    out[path] = ready.hash
                    continue
                }
                val data = try {
                    folder.read(item.path)
                } catch (trouble: Trouble) {
                    missed(path, trouble)
                    continue
                }
                val hash = Digest.version(data)
                out[path] = hash
                // 刚写的这一刻还可能再变一次而看不出来，下趟再记。
                if (Duration.between(item.modified, now).toMillis() > 2_000) new[path] = Ledger.Hash(item.stamp, hash)
            }
            val gone = if (keepAllKnown) emptyList() else known.keys.filter { it !in out }
            ledger.setHashes(new, gone)
            return out
        }

        /** 和说好的不一样的有几个。只看这台设备上的，不用问对面。 */
        fun unsent(folder: Folder, ledger: Ledger, habits: Habits = Habits()): Int {
            if (habits.direction == Direction.Receive) return 0
            val reach = Realm(habits, isBlind = folder.isCaseBlind)
            val bases = ledger.bases()
            val isIgnored = GitRemote.ignoring(ledger)
            // 从仓库里挪过去的、说了要放回去的，照规矩不推也要推。
            val going = ledger.wanted() + ledger.moves().values
            val localItems = folder.list().items.filter { reach.holds(it.path) }
            return hashes(folder, ledger, localItems, Instant.now(), keepAllKnown = !reach.isWhole) { _, _ -> }
                .count { (path, hash) -> bases[path]?.let { it.hash != hash } ?: (path in going || !isIgnored(path)) }
        }

        fun trouble(error: Exception): Trouble = when (error) {
            is Trouble -> error
            is Refused -> error.trouble
            is Database.Failure -> Trouble(Trouble.Code.Other, "同步记录用不了：${error.message}", error)
            else -> Trouble(Trouble.Code.Other, "没弄成：${error.message}", error)
        }
    }
}
