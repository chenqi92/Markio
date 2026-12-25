package com.welape.markio.library

import com.welape.markio.text.byCode
import com.welape.markio.text.canon

/**
 * 挪到仓库不收的地方去的，不是删了。
 *
 * 认得出还是原来那一篇的，跟着改名；认不准的、根本推不上去的，对面原来那份留着，说出来。
 */
internal class Straying(private val engine: Engine, private val batch: Batching?, private val pass: Engine.Pass) {
    private val ledger = engine.ledger

    /** 写明了不要的，早就在里面的、从里面挪过去的除外。 */
    fun isIgnored(item: Engine.Item): Boolean = item.local?.let { batch?.ignores(it.canon()) == true } == true && item.path !in pass.moved

    /**
     * 本地少了的 `gone` 里，哪些是挪到不推或者不管的地方去了。这一趟新冒出来的才算：早就在那里的一份一样的，不能因此推上去。
     */
    suspend fun follow(
        gone: List<Engine.Item>,
        there: List<Engine.Item>,
        found: List<Engine.Item>,
        rename: suspend (Engine.Item, Engine.Item) -> Boolean,
        carry: suspend (Engine.Item, Engine.Item) -> Boolean = { _, _ -> false },
    ) {
        val known = ledger.strays()
        if (pass.strays.isEmpty() && pass.unread.isEmpty() && known.isEmpty()) return
        val waiting = pass.strays.filter { it.path !in pass.moved }.associateByTo(LinkedHashMap()) { it.path }
        val moves = if (waiting.isEmpty()) emptyMap() else ledger.moves()
        fun isOldOutside(item: Engine.Item): Boolean =
            item.isOutside && (item.path in pass.released || pass.beforeHashes[item.path]?.stamp == item.stamp && item.stamp.isNotEmpty())
        fun leave(old: Engine.Item, now: Engine.Item) {
            waiting -= now.path
            pass.kept[old.path] = now.path
            pass.renamed += old.path
        }
        suspend fun take(old: Engine.Item, now: Engine.Item) {
            waiting -= now.path
            if (now.hash == old.base!!.hash && rename(old, now)) return
            if (now.isOutside && carry(old, now)) return
            leave(old, now)
        }
        if (engine.isSending && gone.isNotEmpty() && waiting.isNotEmpty()) {
            // 不管的地方只看了 stamp 没算散列的，先给候选文件补算散列
            val candidates = pass.strays.filter { !isOldOutside(it) && known[it.path] != (it.hash ?: it.stamp) }
            for (cand in candidates) {
                if (cand.hash == null && cand.isOutside && cand.local != null) {
                    val mightMatch = gone.any { old ->
                        val sz = old.base?.version?.size ?: -1L
                        sz < 0 || sz == cand.size || Paths.same(Paths.name(old.path), Paths.name(cand.path)) || moves[old.path] == cand.path
                    }
                    if (mightMatch) {
                        val bytes = runCatching { engine.folder.run { it.read(cand.local!!) } }.getOrNull()
                        if (bytes != null) cand.hash = Digest.version(bytes)
                    }
                }
            }
            val fresh = candidates.filter { it.hash != null && known[it.path] != it.hash }
            val left = ArrayList<Engine.Item>()
            // 应用里挪的说得准，不用猜。
            for (old in gone) {
                val now = moves[old.path]?.let(waiting::get)
                val isSame = now?.hash != null && now.hash == old.base!!.hash
                when {
                    now == null || now.hash == null || (!now.isOutside && now.isUnclear) || !isSame && engine.remote.objection(now.local!!.canon(), now.size) != null -> left += old
                    isSame || now.isOutside -> take(old, now)
                    else -> {
                        // 挪的时候里面的链接改过了：新的照推，旧的照删，一起过去。
                        waiting -= now.path
                        pass.moved += now.path
                        pass.renamed += old.path
                    }
                }
            }
            for ((old, now) in alike(left, fresh.filter { (!it.isUnclear || it.isOutside) && it.path in waiting })) take(old, now)
            val others = found.groupBy { Paths.name(it.path) }
            val names = fresh.filter { it.path !in known }.groupBy { Paths.name(it.path) }
            for (old in left) {
                if (old.path in pass.renamed) continue
                val name = Paths.name(old.path)
                val now = moves[old.path]?.let(waiting::get)
                    ?: fresh.firstOrNull { it.hash == old.base!!.hash && it.hash != Renames.EMPTY && it.path in waiting }
                    // 推得上去的地方有一篇更像是它的，就是挪到那里去了。光名字一样的不算。
                    ?: if (others[name].orEmpty().any { isLike(old, it) }) null else names[name].orEmpty().firstOrNull { it.path in waiting && isLike(old, it) }
                if (now != null) {
                    if (now.isOutside) take(old, now) else leave(old, now)
                }
            }
        }
        // 应用里挪走以后，老地方又写了一篇：原来那一篇照样过去，不能悄悄被新的盖掉。
        if (engine.isSending && moves.isNotEmpty()) for (old in there) {
            val now = moves[old.path]?.let(waiting::get)?.takeIf { !it.isUnclear && !it.isOutside } ?: continue
            waiting -= now.path
            pass.moved += now.path
            if (now.hash == old.base!!.hash) pass.carried += now.path
        }
        // 推过、没听到回音，本地又不在了的，也许下一趟才知道对面其实有它。新冒出来的先不记成“早就在那里”。
        val isUnsure = pass.sent.any { (path, all) -> path !in pass.hashes && all.any { !it.isHeard } }
        // 认出来是挪过去的先不记，没推成的下一趟还要认得。
        ledger.setStrays(
            known,
            waiting.filterValues { (!isUnsure || known[it.path] == (it.hash ?: it.stamp)) && (it.hash ?: it.stamp).isNotEmpty() }
                .mapValues { it.value.hash ?: it.value.stamp },
        )
    }

    /** 把挪到不管的地方去的文件送到对面的对应位置，并从这边账本忘掉（不能直接 MOVE 或改过字时用）。 */
    suspend fun carry(old: Engine.Item, now: Engine.Item): Boolean {
        val agreed = old.base ?: return false
        val file = old.remote ?: return false
        val local = now.local ?: return false
        val there = engine.placeOf(now, local)
        if (!agreed.isAt(file) || engine.remote.objection(there, now.size) != null) return false
        val data = engine.folder.run { it.read(local) }
        val hash = now.hash ?: Digest.version(data)
        if (batch != null) {
            val writtenVersion = engine.remote.write(data, there, null, pass.traits)
            engine.remote.remove(file.path, file.version, pass.traits)
            val oldPath = old.path
            val nowPath = now.path
            synchronized(pass.basket) {
                pass.basket += Engine.Staged(
                    Ledger.Pushed(oldPath, there, hash, writtenVersion),
                    intend = {},
                    agree = {
                        ledger.forget(oldPath)
                        engine.journal?.add(StepKind.Moved, oldPath, nowPath)
                    },
                    undo = {},
                )
            }
            return true
        }
        try {
            engine.remote.write(data, there, null, pass.traits)
        } catch (refused: Refused) {
            if (refused is Refused.Changed && engine.mayFetch(there, now.size)) {
                val (existing, _) = engine.remote.read(there, null)
                if (Digest.version(existing) != hash) return false
            } else {
                throw refused
            }
        }
        try {
            engine.remote.remove(file.path, file.version, pass.traits)
        } catch (_: Refused.Changed) {
            // 对面刚改了就不删对面的旧件
            return false
        }
        ledger.forget(old.path)
        engine.journal?.add(StepKind.Moved, old.path, now.path)
        return true
    }

    /** 内容一样的配成对。几个都一样的，挑位置最像的：一整夹挪过去，后半截的路是一样的。 */
    private fun alike(gone: List<Engine.Item>, fresh: List<Engine.Item>): List<Pair<Engine.Item, Engine.Item>> {
        val pairs = ArrayList<Pair<Engine.Item, Engine.Item>>()
        val now = fresh.groupBy { it.hash }
        for ((hash, same) in gone.groupBy { it.base!!.hash }) {
            val used = HashSet<Engine.Item>()
            // 空文件都长一样，名字也一样才算。
            same.flatMap { old -> now[hash].orEmpty().map { Triple(old, it, tail(old.path, it.path)) } }.filter { it.third > 0 || hash != Renames.EMPTY }
                .sortedWith(compareByDescending<Triple<Engine.Item, Engine.Item, Int>> { it.third }.thenBy(byCode) { it.first.path }.thenBy(byCode) { it.second.path })
                .forEach { (old, one, _) -> if (old !in used && one !in used) pairs += old to one.also { used += listOf(old, one) } }
        }
        return pairs
    }

    /** 从后往前数，有几层是一样的。 */
    private fun tail(one: String, other: String): Int = one.split('/').asReversed().zip(other.split('/').asReversed()).takeWhile { it.first == it.second }.size

    /** 名字一样，是不是就是那一篇改过的。看得到原文的，要有三分之一的话还在；看不到的，宁可当成是。 */
    private suspend fun isLike(old: Engine.Item, now: Engine.Item): Boolean {
        val before = ledger.text(old.base!!.hash)?.let(::words)
        if (before == null || now.hash == null) return true
        val after = try {
            engine.folder.run { it.read(now.local!!) }
        } catch (_: Trouble) {
            return true
        }
        fun lines(text: String) = text.split('\n').map { it.trim() }.filterTo(HashSet()) { it.isNotEmpty() }
        val were = lines(before)
        val are = lines(words(after).orEmpty())
        return were.isNotEmpty() && were.count { it in are } * 3 >= were.size
    }

    private fun words(data: ByteArray): String? = decoded(data)?.text

    /** 新的那一份没推上去的，原来那份先不删。 */
    suspend fun keepUnsent(leaving: List<Engine.Item>, items: List<Engine.Item>, report: Engine.Report, again: MutableSet<String>) =
        keepUnsent(engine, leaving, items, pass, report, again)

    /** 对面和本地都是说好的那一版的，内容就在手边：对面抄了一份、挪了一夹，不用再取。 */
    fun findTwins(items: List<Engine.Item>) {
        for (item in items) {
            val base = item.base ?: continue
            val local = item.local ?: continue
            if (item.hash == base.hash) base.version.tag?.let { pass.twins.putIfAbsent(it, local) }
        }
    }

    companion object {
        /** 本地新冒出来、照规矩不推或不在管辖范围内的。 */
        fun isStray(item: Engine.Item, batch: Batching?): Boolean {
            val there = item.local?.canon() ?: return false
            if (item.base != null || item.remote != null) return false
            if (item.isOutside) return true
            if (batch == null || item.hash == null) return false
            return item.isUnclear || batch.ignores(there) || batch.objection(there, item.size) != null
        }

        private suspend fun isLike(engine: Engine, old: Engine.Item, now: Engine.Item): Boolean {
            val before = engine.ledger.text(old.base!!.hash)?.let { decoded(it)?.text }
            if (before == null || now.hash == null) return true
            val after = try {
                engine.folder.run { it.read(now.local!!) }
            } catch (_: Trouble) {
                return true
            }
            fun lines(text: String) = text.split('\n').map { it.trim() }.filterTo(HashSet()) { it.isNotEmpty() }
            val were = lines(before)
            val are = lines(decoded(after)?.text.orEmpty())
            return were.isNotEmpty() && were.count { it in are } * 3 >= were.size
        }

        /** 新的那一份没推上去的，原来那份先不删。 */
        suspend fun keepUnsent(
            engine: Engine,
            leaving: List<Engine.Item>,
            items: List<Engine.Item>,
            pass: Engine.Pass,
            report: Engine.Report,
            again: MutableSet<String>,
        ) {
            val stuck = items.filter { it.local != null && it.hash != it.base?.hash && (it.path in report.troubles || it.path in again) } + pass.unread
            val moves = engine.ledger.moves()
            if (stuck.isEmpty() && moves.isEmpty()) return
            val fresh = stuck.filter { it.base == null }
            val known = ArrayList<Pair<String, String>>()
            for (old in leaving) {
                val base = old.base
                if (base == null || old.local != null || old.remote == null || old.path in pass.kept) continue
                val movedTo = moves[old.path]
                if (movedTo != null && pass.hides(movedTo)) {
                    pass.kept[old.path] = movedTo
                    continue
                }
                val now = movedTo?.let { there -> stuck.firstOrNull { it.path == there } }
                    ?: stuck.firstOrNull { it.hash == base.hash && it.hash != Renames.EMPTY }
                    ?: fresh.firstOrNull { Paths.name(it.path) == Paths.name(old.path) && isLike(engine, old, it) }
                    // 连名字也换了的，看得到两边的字才比。
                    ?: fresh.firstOrNull { it.hash != null && Paths.isDoc(it.path) && engine.ledger.text(base.hash) != null && isLike(engine, old, it) }
                    ?: fresh.firstOrNull { it.hash == null && it.size > 0 && it.size == base.version.size }
                    ?: continue
                if (engine.batch == null && old.path !in moves) known += old.path to now.path
                // 对面不分大小写，名字只差大小写的挡着新的那一份：先删才放得进去，删完马上再来一趟。
                if (engine.batch == null && now.base == null && Engine.blind(old.path) == Engine.blind(now.path) && (engine.remote.isCaseBlind || now.path in again)) {
                    again += now.path
                    continue
                }
                pass.kept.putIfAbsent(old.path, now.path)
            }
            if (known.isNotEmpty()) engine.ledger.move(known)
        }
    }
}
