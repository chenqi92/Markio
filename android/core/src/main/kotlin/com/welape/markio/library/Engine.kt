package com.welape.markio.library

import com.welape.markio.text.byCode
import com.welape.markio.text.canon
import java.time.Duration
import java.time.Instant
import kotlinx.coroutines.coroutineScope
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
) {
    class Report {
        /** 本地内容被换过的。 */
        val pulled = HashSet<String>()
        val clashes = ArrayList<String>()

        /** 没同步成的，和原因。 */
        val troubles = HashMap<String, String>()

        /** 少了一大批，等人确认的。 */
        var held: List<String> = emptyList()

        /** 登录失效、断网这些，剩下的都没做。 */
        var stopped: Trouble? = null

        /** 这一趟动过东西。 */
        var didWork = false
    }

    /** 两边都说得清的一篇。`path` 过了 `canon()`，`local` 和 `remote` 里是各自原来的写法。 */
    class Item(val path: String, var base: Ledger.Base? = null) {
        var local: String? = null
        var hash: String? = null
        var remote: RemoteFile? = null
        var isUnclear = false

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
    ) {
        var held: Set<String> = emptySet()

        /** 换了名字的，旧名字不算丢了。 */
        val renamed = HashSet<String>()
    }

    class Outcome {
        val pulled = ArrayList<String>()
        val clashes = ArrayList<String>()

        /** 还要再来一趟的。 */
        val again = ArrayList<String>()
        var didWork = false
    }

    /** 像是只传了一半的，第一次看见是什么时候。 */
    private val suspects = HashMap<String, Instant>()

    fun suspected(name: String): Instant = synchronized(suspects) { suspects.getOrPut(name, now) }

    /** 从那时到现在过了多少秒。 */
    fun since(date: Instant): Double = Duration.between(date, now()).toMillis() / 1000.0

    /** 同步到没有事可做。连目录都列不出来才报错，单个文件的失败记在结果里。 */
    suspend fun run(): Report {
        ledger.belong(remote.identity)
        val traits = connect()
        val report = Report()
        for (round in 1..ROUNDS) {
            report.troubles.clear()
            val again = pass(traits, report)
            if (again.isEmpty() || report.stopped != null) break
            if (round == ROUNDS) {
                for (path in again) report.troubles[path] = "一直有人在改，先放一放"
                // 也可能是服务器换了脾气，下次重新试一遍它会什么。
                ledger.setTraits(null)
            }
        }
        ledger.sweep()
        return report
    }

    /** 那一批确实不要了，下一趟照删。 */
    fun approve(paths: List<String>) = ledger.allow(paths)

    /** 不是真删的：忘掉以前说好的，下一趟从还有的那一边补齐。 */
    fun putBack(paths: List<String>) = paths.forEach(ledger::forget)

    private suspend fun connect(): RemoteTraits {
        ledger.traits()?.let {
            remote.recall(it)
            return it
        }
        val traits = remote.probe(writes)
        // 只读时没试过写，以后能写了要重新试。
        if (writes) ledger.setTraits(traits)
        return traits
    }

    // 一趟

    private suspend fun pass(traits: RemoteTraits, report: Report): Set<String> {
        val local = folder.run { it.list() }
        val there = remote.list()
        val hashes = hash(local, report)
        val pass = Pass(traits, ledger.sent(), ledger.leaving(), hashes)
        val items = pair(ledger.bases(), local, there, pass, report)
        val again = Renames(this, pass).follow(items).toMutableSet()
        if (again.isNotEmpty()) report.didWork = true
        items.removeAll { it.path in again }
        report.held = holdBack(items, pass)
        pass.held = report.held.toSet()

        val busy = items.filterTo(HashSet()) { isBusy(it, pass) }
        val stages = items.sortedByDescending { it.touched }.groupBy { it.stage }
        var done = 0
        for (stage in Stage.entries) work(stages[stage].orEmpty(), pass, report, again) { if (it in busy) progress(++done, busy.size) }
        return again
    }

    /** 真要取、要写、要删的，不是看一眼就过去的。 */
    private fun isBusy(item: Item, pass: Pass): Boolean {
        val file = item.remote
        val base = item.base ?: return file != null || writes
        if (item.local == null || file == null) return item.path !in pass.held && (item.local != null || file != null)
        return !base.isAt(file) || writes && item.hash != base.hash
    }

    private suspend fun work(items: List<Item>, pass: Pass, report: Report, again: MutableSet<String>, tell: (Item) -> Unit) = coroutineScope {
        val rest = items.iterator()
        var offline = 0
        repeat(minOf(width, items.size)) {
            launch {
                while (true) {
                    val item = synchronized(report) { if (report.stopped == null && rest.hasNext()) rest.next() else null } ?: break
                    val done = Outcome()
                    val failure = attempt { Settling(this@Engine, pass, item, done).run() }
                    synchronized(report) {
                        when (failure) {
                            null -> {
                                offline = 0
                                report.pulled += done.pulled
                                report.clashes += done.clashes
                                again += done.again
                                if (done.didWork) report.didWork = true
                            }
                            // 列完目录以后又有人动过，再看一趟就好。
                            is Folder.Changed, is Refused.Changed -> again += item.path
                            else -> {
                                val trouble = trouble(failure)
                                report.troubles[item.path] = trouble.message
                                // 一个大文件取太久，不等于网断了。
                                if (trouble.isAway && (trouble.code == Trouble.Code.Offline || item.stage != Stage.Taking)) offline += 1
                                // 连着几次连不上，继续下去只会更糟。
                                if (trouble.code == Trouble.Code.BadCredentials || offline >= 3) report.stopped = trouble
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
    private suspend fun hash(local: Folder.Listing, report: Report): Map<String, String> = folder.run { folder ->
        hashes(folder, ledger, local.items, now()) { path, trouble -> if (trouble.code == Trouble.Code.TooLarge) report.troubles[path] = trouble.message }
    }

    /** 把说好的、本地、对面三份名单里同一篇放到一起。有一边没看清楚的不管。 */
    private fun pair(bases: Map<String, Ledger.Base>, local: Folder.Listing, there: RemoteListing, pass: Pass, report: Report): MutableList<Item> {
        val items = HashMap<String, Item>()
        fun item(path: String) = path.canon().let { key -> items.getOrPut(key) { Item(key) } }
        for ((path, base) in bases) {
            // 从前同步过、现在不管了的：两边都看不见，不等于两边都删了。
            if (Skipped.hidesPath(path)) ledger.forget(path) else item(path).base = base
        }
        for (one in local.items.sortedWith(compareBy(byCode.thenBy { it }) { it.path })) {
            val item = item(one.path)
            if (item.local != null) {
                report.troubles[item.path] = "这台设备上有两个名字看起来一样的文件，只同步了一个"
                continue
            }
            item.local = one.path
            item.written = one.modified
            item.hash = pass.hashes[item.path]
            // 没下载的、读不出来的，内容不知道，先不动它。
            if (item.hash == null) item.isUnclear = true
        }
        val known = bases.values.mapTo(HashSet()) { it.there }
        // 两个名字只差拼法时，以前同步过的那个优先。
        for (file in there.files.sortedByDescending { it.path in known }) {
            val item = item(file.path)
            if (item.remote != null) report.troubles[item.path] = "对面有两个名字看起来一样的文件，只同步了一个" else item.remote = file
        }
        for (item in items.values) {
            if (item.local == null && local.hides(item.path)) item.isUnclear = true
            val why = if (item.remote == null) there.why(item.path) else null
            if (why != null) {
                item.isUnclear = true
                if (item.local != null && item.hash != item.base?.hash) report.troubles[item.path] = why
            }
            // 是我删掉的，不是别人：本地又有了就是新的，不能跟着再删一遍、改一遍。
            if (item.path in pass.leaving && (item.local != null || item.remote == null)) item.base = null
        }
        for (path in pass.sent.keys) {
            // 两边都没有，也没说好过：那一次没写成，或者写完又删了。
            if (path !in items && there.why(path) == null && !local.hides(path)) ledger.forget(path)
        }
        return items.values.filter { !it.isUnclear }.sortedWith(compareBy(byCode) { it.path }).toMutableList()
    }

    /** 一下子少了一大批，或者全没了：先不删，等人确认。 */
    private fun holdBack(items: List<Item>, pass: Pass): List<String> {
        val allowed = ledger.allowed()
        val known = items.filter { it.base != null && (it.local != null || it.remote != null) }
        val goneThere = known.filter { it.remote == null }
        val goneHere = if (writes) known.filter { it.local == null } else emptyList()
        return listOf(goneThere, goneHere).flatMap { missing ->
            val paths = missing.map { it.path }.filter { it !in allowed && it !in pass.renamed }
            if (paths.isNotEmpty() && (paths.size == known.size || paths.size >= 5 && paths.size * 10 > known.size)) paths else emptyList()
        }.sortedWith(byCode)
    }

    companion object {
        private const val ROUNDS = 6

        /** 写完隔这么久（秒）再看还在，才算没被同时写的人盖掉。看过之前少了的都补回去，不去猜是谁删的。 */
        const val CROSSING = 30L

        /** 像是只传了一半的，最多等这么久（秒）。 */
        const val HALF_SENT = 600

        /** 本地每个文件的内容。大小、时间和编号都没变的用上次算好的。 */
        fun hashes(folder: Folder, ledger: Ledger, items: List<Folder.Item>, now: Instant, missed: (String, Trouble) -> Unit): Map<String, String> {
            val known = ledger.hashes()
            val out = HashMap<String, String>()
            val new = HashMap<String, Ledger.Hash>()
            for (item in items) {
                if (item.isAway) continue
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
            ledger.setHashes(new, known.keys.filter { it !in out })
            return out
        }

        /** 和说好的不一样的有几个。只看这台设备上的，不用问对面。 */
        fun unsent(folder: Folder, ledger: Ledger): Int {
            val bases = ledger.bases()
            return hashes(folder, ledger, folder.list().items, Instant.now()) { _, _ -> }.count { (path, hash) -> bases[path]?.hash != hash }
        }

        fun trouble(error: Exception): Trouble = when (error) {
            is Trouble -> error
            is Refused -> error.trouble
            is Database.Failure -> Trouble(Trouble.Code.Other, "同步记录用不了：${error.message}", error)
            else -> Trouble(Trouble.Code.Other, "没弄成：${error.message}", error)
        }
    }
}
