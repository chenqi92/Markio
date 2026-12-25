package com.welape.markio.library

import com.welape.markio.text.Merge
import com.welape.markio.text.TextCodec
import com.welape.markio.text.canon

/** 处理单独一篇，做了什么记在 `out` 里。 */
internal class Settling(internal val engine: Engine, internal val pass: Engine.Pass, internal val item: Engine.Item, internal val out: Engine.Outcome) {
    private val folder = engine.folder
    private val remote = engine.remote
    internal val ledger = engine.ledger
    private val batch = engine.batch
    private val traits = pass.traits
    private val path = item.path
    private val canSend: Boolean get() = engine.isSending

    /** 写过去、还没把握的那几次。 */
    private val sent = pass.sent[path].orEmpty()

    suspend fun run() {
        if (!engine.isTaking) return hand()
        val base = item.base
        val local = item.local
        val file = item.remote
        when {
            local != null && file != null -> if (base != null) follow(base, local, file) else meet(local, file)
            local != null -> if (base != null) goneThere(base, local) else offer(local)
            file != null -> if (base != null) goneHere(base, file) else take(file)
            else -> ledger.forget(path)
        }
    }

    /** 两边都在：先并入对面的，再写回去。 */
    private suspend fun follow(old: Ledger.Base, local: String, file: RemoteFile) {
        var base = old
        var hash = item.hash
        if (!old.isAt(file)) {
            val (theirs, version) = engine.fetch(item, file, pass)
            base = Ledger.Base(path, file.path, Digest.version(theirs), version)
            hash = absorb(base, local, theirs)
        } else if (sent.any(::isOver)) {
            // 过了这么久还是我写的那一版，没有被谁盖掉。
            ledger.agree(base, null, sent.filter { !isOver(it) })
        } else if (remote.isExact && sent.any { engine.since(it.at) > Engine.HALF_SENT }) {
            // 那一次没有回音，过了这么久对面还是老样子，不会再来了。
            ledger.agree(base, null)
        }
        if (!canSend || hash == base.hash) return
        if (isWaiting()) return
        push(local, file.path, base)
        out.didWork = true
    }

    /** 还不到推的时候：正写着的、刚写过多半还没写完的，这一趟先不传。时间写在以后的说不准，不等它。 */
    private fun isWaiting(): Boolean = (pass.isHolding || engine.isFresh(item, pass)).also { if (it) out.isWaiting = true }

    internal fun isWaitingForSend(): Boolean = isWaiting()

    internal suspend fun pushFromSendOnly(local: String, there: String, base: Ledger.Base?) {
        push(local, there, base)
        out.didWork = true
    }

    internal suspend fun deleteRemoteFromSendOnly(base: Ledger.Base, file: RemoteFile) {
        val old = ledger.text(base.hash)
        val isOld = path in pass.leaving
        if (batch != null) {
            remote.remove(file.path, file.version, traits)
            val staged = Engine.Staged(
                Ledger.Pushed(path, file.path, "", null),
                {
                    old?.let { engine.keep(path, it) }
                    ledger.leave(path)
                },
                {
                    ledger.forget(path)
                    engine.journal?.add(StepKind.Removed, path)
                },
                { if (!isOld) ledger.stay(path) },
            )
            synchronized(pass.basket) { pass.basket += staged }
            out.didWork = true
            return
        }
        old?.let { engine.keep(path, it) }
        ledger.leave(path)
        try {
            remote.remove(file.path, file.version, traits)
        } catch (refused: Refused) {
            if (!isOld) ledger.stay(path)
            throw refused
        }
        ledger.forget(path)
        engine.journal?.add(StepKind.Removed, path)
        out.didWork = true
    }

    /** 本地的写过去。先记下打算写什么，没等到回音时才说得清成没成。 */
    private suspend fun push(local: String, there: String, base: Ledger.Base?) {
        if (path !in pass.carried) remote.objection(there, item.size)?.let { throw final(it) }
        if (engine.isResting && !Paths.isDoc(path) && pass.heavy[path] != item.hash) {
            out.isWaiting = true
            throw Trouble(Trouble.Code.Other, Pushing.RESTING)
        }
        val mine = folder.run { it.read(local) }
        val hash = Digest.version(mine)
        if (hash == base?.hash) return
        if (pass.heavy[path] == hash) throw final(Trouble(Trouble.Code.TooLarge, Pushing.HEAVY))
        engine.crowded(mine.size.toLong())?.let { throw it }
        val plan = Ledger.Sent(path, base?.hash, hash, engine.now())
        val undo = engine.withdrawing(plan, pass)
        if (batch != null) return stage(mine, there, base, plan)
        ledger.intend(plan, kept(mine))
        val version = try {
            remote.write(mine, there, base?.version, traits)
        } catch (refused: Refused) {
            undo()
            if (refused.trouble.code == Trouble.Code.TooLarge) ledger.setHeavy(path, hash)
            if (refused.trouble.code == Trouble.Code.Full) engine.noteFull(mine.size.toLong(), refused.trouble)
            throw refused
        }
        engine.clearFull(mine.size.toLong())
        // 对面挡得住同时写的，说写好就是写好了。挡不住的，过一会儿再看一眼才算。
        val isSure = traits.guards(base?.version) && traits.protects(version)
        val before = ledger.sent(path).filter { it.isHeard }
        ledger.agree(
            Ledger.Base(path, there, hash, version), kept(mine), if (isSure) emptyList() else before + plan.copy(isHeard = true, at = engine.now()),
        )
        engine.journal?.add(StepKind.Sent, path)
    }

    /** 放进篮子，等一趟做完一起推。 */
    private suspend fun stage(mine: ByteArray, there: String, base: Ledger.Base?, plan: Ledger.Sent) {
        if (pass.heavy[path] == plan.mine) throw final(Trouble(Trouble.Code.TooLarge, Pushing.HEAVY))
        val next = Ledger.Base(path, there, plan.mine, remote.write(mine, there, base?.version, traits))
        val text = kept(mine)
        val staged = Engine.Staged(
            Ledger.Pushed(path, there, plan.mine, next.version),
            { ledger.intend(plan, text) },
            {
                ledger.agree(next, text)
                engine.journal?.add(StepKind.Sent, path)
            },
            engine.withdrawing(plan, pass),
        )
        synchronized(pass.basket) { pass.basket += staged }
    }

    /** 再来几趟也一样的。 */
    private fun final(trouble: Trouble) = trouble.also { out.isFinal = true }

    /** 本地的新文件。 */
    private suspend fun offer(local: String) {
        if (!canSend || batch?.ignores(local.canon()) == true && path !in pass.moved) return
        if (isWaiting()) return
        push(local, engine.placeOf(item, local), null)
        out.didWork = true
    }

    /** 对面的新文件。 */
    private suspend fun take(file: RemoteFile) {
        checkRoom(file.path)
        val (theirs, version) = engine.fetch(item, file, pass)
        val base = Ledger.Base(path, file.path, Digest.version(theirs), version)
        if (sent.any { it.mine == base.hash }) {
            // 是我传上去的，没等到回音，后来本地又删了或改了名。记下来，下一趟按删除处理。
            ledger.agree(base, kept(theirs))
            out.again += path
            return
        }
        waitForRest(file.path, null, theirs, version)
        land(theirs, file.path)
        val text = kept(theirs)
        engine.note(pass) { ledger.agree(base, text) }
        engine.journal?.add(StepKind.Taken, file.path)
        pulled()
    }

    private suspend fun land(theirs: ByteArray, target: String) = landing { folder ->
        try {
            folder.write(theirs, target, null)
        } catch (error: Folder.Changed) {
            // 不分大小写的磁盘上，`Tea.md` 和 `tea.md` 只放得下一个。
            throw if (Paths.name(target) !in folder.names(Paths.folder(target))) twin() else error
        }
    }

    private fun twin() = final(Trouble(Trouble.Code.Exists, "和另一个文件只差大小写，这台设备上放不下"))

    /** 把取来的写进本地。写不进去的说一声：不是这一个的毛病，别的取来也一样。 */
    private suspend fun landing(work: (Folder) -> Unit) = try {
        folder.run(work)
    } catch (trouble: Trouble) {
        out.isBlocked = trouble.code != Trouble.Code.InvalidName && trouble.code != Trouble.Code.Exists
        if (batch != null && trouble.code != Trouble.Code.Exists) engine.clog(item, trouble)
        throw trouble
    }

    /** 放不下的别每一趟都白取一遍。 */
    private suspend fun checkRoom(there: String) {
        if (!folder.run { engine.hasRoom(there) }) throw twin()
    }

    /** 两边各有一个同名的，没有说好过。 */
    private suspend fun meet(local: String, file: RemoteFile) {
        val (theirs, version) = engine.fetch(item, file, pass)
        val base = Ledger.Base(path, file.path, Digest.version(theirs), version)
        val hash = absorb(base, local, theirs)
        // 登记好了，合出来的下一趟再写过去。本地接着改过的也别等到下次。
        if (out.didWork || remote.isExact && canSend && hash != base.hash) out.again += path
    }

    /** 对面删了。本地没动过就跟着删，动过的重新传上去。 */
    private suspend fun goneThere(base: Ledger.Base, local: String) {
        // 刚写过去就不见了，多半是删的人没看见我写的。
        if (item.hash != base.hash || sent.isNotEmpty()) {
            if (!canSend) return
            // 整个都没了还在问人的，先记着它原来是有的。
            if (path in pass.held) out.isWaiting = true
            if (path in pass.held || isWaiting()) return
            // 对面删了，仓库里又写明了不要：不替人推回去，也不能装作已经同步过。
            if (batch?.ignores(local.canon()) == true && path !in pass.moved) throw final(Trouble(Trouble.Code.Other, "对面删了，仓库里又写明了不要，改过的只在这台设备上"))
            // 等对面收下了再换：没传成就忘了的话，对面又放回来时没有原来的可比，一句会写成两句。
            return offer(local)
        }
        if (path in pass.held) return
        if (remote.look(base.there) != null) throw Refused.Changed()
        // 先忘掉再扔。反过来的话断在中间，后来同名的新文件会被当成是从这一篇改出来的。
        ledger.forget(path)
        folder.run {
            it.trash(local, base.hash)
            it.tidy(Paths.folder(local))
        }
        engine.journal?.add(StepKind.Trashed, path)
        pulled()
    }

    /** 本地删了。对面没动过就跟着删，动过的拿回来。 */
    private suspend fun goneHere(base: Ledger.Base, file: RemoteFile) {
        if (path in pass.held) return
        if (!canSend) {
            // 只读的来源是对面的样子，少了就补回来。
            ledger.forget(path)
            return take(file)
        }
        if (pass.isHolding || pass.isPausing) {
            out.isWaiting = true
            return
        }
        var version = file.version
        if (!base.version.isSame(version) || !base.version.isSettled) {
            if (remote.isExact) checkRoom(file.path)
            val read = engine.fetch(item, file, pass)
            version = read.version
            val hash = Digest.version(read.data)
            if (hash != base.hash && sent.none { it.mine == hash }) {
                waitForRest(file.path, ledger.text(base.hash), read.data, version)
                land(read.data, file.path)
                ledger.agree(Ledger.Base(path, file.path, hash, version), kept(read.data))
                engine.journal?.add(StepKind.Taken, file.path)
                return pulled()
            }
        }
        // 只看大小写也一样的：改名只改了大小写时，旧名字问起来还是“在”。
        if (folder.run { it.has(path) }) throw Refused.Changed()
        pass.kept[path]?.let {
            val whereKept = if (!pass.holds(it)) "不同步，对面" else if (batch == null) "没传上去，对面" else "推不上去，仓库里"
            throw final(Trouble(Trouble.Code.Other, "挪到了“$it”，那里${whereKept}原来那份还留着"))
        }
        val old = ledger.text(base.hash)
        val isOld = path in pass.leaving
        if (batch != null) {
            remote.remove(file.path, version, traits)
            val staged = Engine.Staged(Ledger.Pushed(path, file.path, "", null), {
                old?.let { engine.keep(path, it) }
                ledger.leave(path)
            }, {
                ledger.forget(path)
                engine.journal?.add(StepKind.Removed, path)
            }, { if (!isOld) ledger.stay(path) })
            synchronized(pass.basket) { pass.basket += staged }
            out.didWork = true
            return
        }
        old?.let { engine.keep(path, it) }
        ledger.leave(path)
        try {
            remote.remove(file.path, version, traits)
        } catch (refused: Refused) {
            if (!isOld) ledger.stay(path)
            throw refused
        }
        ledger.forget(path)
        engine.journal?.add(StepKind.Removed, path)
        out.didWork = true
    }

    private fun pulled() {
        out.pulled += path
        out.didWork = true
    }

    // 并进来

    /** 把对面这一版并进本地，然后记成说好的。返回本地现在的内容。 */
    private suspend fun absorb(base: Ledger.Base, local: String, theirs: ByteArray): String? {
        var hash = item.hash
        val isMine = base.hash == hash || base.hash == item.base?.hash || sent.any { it.mine == base.hash || isHalf(it, theirs) }
        if (!isMine) {
            // 没有说好的那一版可比，就拿本地的比。
            val before = item.base?.let { ledger.text(it.hash) } ?: folder.run { it.read(local) }
            waitForRest(base.there, before, theirs, base.version)
            hash = weave(local, theirs, start(theirs))
            out.didWork = true
        }
        val text = kept(theirs)
        val rest = remaining(base.version)
        // 本地没有动过的轻轻记一笔就行：断了电记的没了，再看一遍还是一样。
        if (isMine) engine.note(pass) { ledger.agree(base, text, rest) } else ledger.agree(base, text, rest)
        return hash
    }

    /** 断在半路的那一次，对面留下了前半截。有的来源不会有一半：短了就是真的有人删了。 */
    private fun isHalf(sent: Ledger.Sent, theirs: ByteArray): Boolean {
        if (remote.isExact || sent.isHeard) return false
        val mine = ledger.text(sent.mine) ?: return false
        return mine.size > theirs.size && theirs.indices.all { theirs[it] == mine[it] }
    }

    /** 挡不住同时写的服务器上，还得继续盯着的那几次。 */
    private fun remaining(version: RemoteVersion): List<Ledger.Sent> {
        val isGuarded = traits.protects(version)
        return sent.mapNotNull {
            when {
                it.isHeard -> if (isOver(it)) null else it
                // 没有回音，也许写成了：从现在起也要防着被盖掉。
                isGuarded -> null
                else -> it.copy(isHeard = true, at = engine.now())
            }
        }
    }

    /** 写完够久了，和我同时写的早该写完了。 */
    private fun isOver(sent: Ledger.Sent): Boolean = sent.isHeard && engine.since(sent.at) >= Engine.CROSSING

    /** 合并从哪一版算起。 */
    private fun start(theirs: ByteArray): Traces.Start {
        val new = words(theirs)
        fun old(hash: String?): String? = if (hash == null) "" else ledger.text(hash)?.let(::words)
        for (one in sent.filter { it.isHeard }) {
            val before = old(one.before)
            val mine = old(one.mine)
            // 看不懂的没法逐字比，宁可多留一份。
            if (before == null || mine == null || new == null) return Traces.Start.Overrun(one.before)
            if (Traces.missing(before, mine, new).isNotEmpty()) return Traces.Start.Overrun(one.before)
        }
        val unheard = sent.filter { !it.isHeard }
        for (one in unheard.asReversed()) {
            val before = old(one.before) ?: continue
            val mine = old(one.mine) ?: continue
            if (new == null) continue
            // 可能只传了一半，又被别人接着改过：少掉的分不清是没传到还是被删了，要整篇都在才算写成了。
            if (traits.mayTear && Traces.missing("", mine, new).isNotEmpty()) continue
            if (Traces.landed(before, mine, new)) return Traces.Start.Agreed(one.mine)
        }
        if (unheard.isNotEmpty() && traits.mayTear) return Traces.Start.Unfinished(item.base?.hash)
        return item.base?.let { Traces.Start.Agreed(it.hash) } ?: Traces.Start.Nowhere
    }

    /** 合到一起，写进本地。合不上的，本地那份另存，原来的位置放对面的。返回本地现在的内容。 */
    private suspend fun weave(local: String, theirs: ByteArray, start: Traces.Start): String {
        val mine = folder.run { it.read(local) }
        val hash = Digest.version(mine)
        var result = theirs
        if (start != Traces.Start.Agreed(hash)) {
            val both = merged(mine, theirs, start)
            if (both != null) {
                result = both
            } else {
                val copyPath = setAside(local, mine)
                out.clashes += copyPath
                engine.journal?.add(StepKind.Split, copyPath)
                out.again += path
            }
        }
        if (!result.contentEquals(mine)) {
            engine.keep(path, mine)
            landing { it.write(result, local, hash) }
            engine.journal?.add(StepKind.Taken, local)
            out.pulled += path
        }
        return Digest.version(result)
    }

    private fun merged(mine: ByteArray, theirs: ByteArray, start: Traces.Start): ByteArray? {
        if (!Paths.isDoc(path) || maxOf(mine.size, theirs.size) > History.MOST_MERGED) return null
        val own = decoded(mine) ?: return null
        val their = decoded(theirs) ?: return null
        fun whole(hash: String?) = if (hash == null) "" else ledger.text(hash)?.let(::words)
        val before = when (start) {
            is Traces.Start.Agreed -> whole(start.hash)
            is Traces.Start.Overrun -> whole(start.hash)
            is Traces.Start.Unfinished -> whole(start.hash)
            Traces.Start.Nowhere -> null
        }
        // 起点本来该有，可是没留下原文，只能当各写各的。
        val result = Traces.merge(if (before == null) Traces.Start.Nowhere else start, before, own.text, their.text)
        if (result !is Merge.Result.Merged) return null
        return try {
            TextCodec.encode(result.text, own.encoding)
        } catch (_: TextCodec.Failure) {
            TextCodec.encode(result.text, TextCodec.Encoding.UTF8)
        }
    }

    /** 本地这份原样存在旁边。断了重来时认出已经存过的，不存两份。 */
    private suspend fun setAside(local: String, mine: ByteArray): String {
        val name = Paths.clashName(local, engine.device, engine.now())
        val end = Paths.ext(local).let { if (it.isEmpty()) "" else ".$it" }
        val original = (Paths.clashOriginal(local) ?: local).canon()
        return folder.run { folder ->
            val ready = folder.list().items.firstOrNull {
                it.path != local && it.size == mine.size.toLong() && Paths.clashOriginal(it.path)?.canon() == original && folder.holds(it.path, mine)
            }
            ready?.path ?: folder.add(mine, Paths.join(Paths.folder(local), name + end))
        }
    }

    /** 别的设备正传到一半，或者断在了半路。取了就会以为后半篇被删掉了，所以等一等。 */
    private fun waitForRest(there: String, before: ByteArray?, theirs: ByteArray, version: RemoteVersion) {
        if (remote.isExact || !traits.mayTear && engine.writes || !Paths.isDoc(there) || !Traces.looksCut(before, theirs)) return
        // 对面的钟可能快，那样永远显得刚写不久，所以也从第一次看见时算起。
        val first = engine.suspected("$path ${Digest.version(theirs)}")
        if (engine.since(first) < Engine.HALF_SENT && engine.since(version.modified ?: first) < Engine.HALF_SENT) {
            throw Trouble(Trouble.Code.Other, "对面那份像是只传了一半，等传完再取")
        }
    }

    // 文字

    /** 要留原文的才给。别的合不了，留着没用。 */
    private fun kept(data: ByteArray): ByteArray? = data.takeIf { Paths.isDoc(path) && data.size <= History.MOST_MERGED }

    private fun words(data: ByteArray): String? = decoded(data)?.text
}
