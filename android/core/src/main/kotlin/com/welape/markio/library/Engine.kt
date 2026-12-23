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
        val isRemoval: Boolean get() = base != null && (local == null || remote == null)
    }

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

        // 先传附件，再传引用它们的文档，最后才删。
        val stages = items.groupBy { if (it.isRemoval) 2 else if (Paths.isDoc(it.path)) 1 else 0 }
        for (stage in 0..2) work(stages[stage].orEmpty(), pass, report, again)
        return again
    }

    private suspend fun work(items: List<Item>, pass: Pass, report: Report, again: MutableSet<String>) = coroutineScope {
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
                                if (trouble.code == Trouble.Code.Offline) offline += 1
                                // 连着几次连不上，继续下去只会更糟。
                                if (trouble.code == Trouble.Code.BadCredentials || offline >= 3) report.stopped = trouble
                            }
                        }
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

    /** 本地每个文件的内容。大小、时间和编号都没变的用上次算好的。 */
    private suspend fun hash(local: Folder.Listing, report: Report): Map<String, String> = folder.run { folder ->
        val known = ledger.hashes()
        val out = HashMap<String, String>()
        val new = HashMap<String, Ledger.Hash>()
        for (item in local.items) {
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
                // 列完以后又没了的、读不出来的，这一趟先不管。
                if (trouble.code == Trouble.Code.TooLarge) report.troubles[path] = trouble.message
                continue
            }
            val hash = Digest.version(data)
            out[path] = hash
            // 刚写的这一刻还可能再变一次而看不出来，下趟再记。
            if (since(item.modified) > 2) new[path] = Ledger.Hash(item.stamp, hash)
        }
        ledger.setHashes(new, known.keys.filter { it !in out })
        out
    }

    /** 把说好的、本地、对面三份名单里同一篇放到一起。有一边没看清楚的不管。 */
    private fun pair(bases: Map<String, Ledger.Base>, local: Folder.Listing, there: RemoteListing, pass: Pass, report: Report): MutableList<Item> {
        val items = HashMap<String, Item>()
        fun item(path: String) = path.canon().let { key -> items.getOrPut(key) { Item(key) } }
        for ((path, base) in bases) item(path).base = base
        for (one in local.items.sortedWith(compareBy(byCode.thenBy { it }) { it.path })) {
            val item = item(one.path)
            if (item.local != null) {
                report.troubles[item.path] = "这台设备上有两个名字看起来一样的文件，只同步了一个"
                continue
            }
            item.local = one.path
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

        fun trouble(error: Exception): Trouble = when (error) {
            is Trouble -> error
            is Refused -> error.trouble
            is Database.Failure -> Trouble(Trouble.Code.Other, "同步记录用不了：${error.message}", error)
            else -> Trouble(Trouble.Code.Other, "没弄成：${error.message}", error)
        }
    }
}
