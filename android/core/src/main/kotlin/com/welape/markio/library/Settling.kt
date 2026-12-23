package com.welape.markio.library

import com.welape.markio.text.Merge
import com.welape.markio.text.TextCodec
import com.welape.markio.text.canon

/** 处理单独一篇，做了什么记在 `out` 里。 */
internal class Settling(private val engine: Engine, private val pass: Engine.Pass, private val item: Engine.Item, private val out: Engine.Outcome) {
    private val folder = engine.folder
    private val remote = engine.remote
    private val ledger = engine.ledger
    private val traits = pass.traits
    private val path = item.path

    /** 写过去、还没把握的那几次。 */
    private val sent = pass.sent[path].orEmpty()

    suspend fun run() {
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
        if (!old.version.isSame(file.version) || !old.version.isSettled || old.there != file.path) {
            val (theirs, version) = remote.read(file.path, file.version)
            base = Ledger.Base(path, file.path, Digest.version(theirs), version)
            hash = absorb(base, local, theirs)
        } else if (sent.any(::isOver)) {
            // 过了这么久还是我写的那一版，没有被谁盖掉。
            ledger.agree(base, null, sent.filter { !isOver(it) })
        }
        if (!engine.writes || hash == base.hash) return
        push(local, file.path, base)
        out.didWork = true
    }

    /** 本地的写过去。先记下打算写什么，没等到回音时才说得清成没成。 */
    private suspend fun push(local: String, there: String, base: Ledger.Base?) {
        val mine = folder.run { it.read(local) }
        val hash = Digest.version(mine)
        if (hash == base?.hash) return
        val plan = Ledger.Sent(path, base?.hash, hash, engine.now())
        ledger.intend(plan, kept(mine))
        val version = try {
            remote.write(mine, there, base?.version, traits)
        } catch (refused: Refused) {
            ledger.withdraw(plan)
            throw refused
        }
        // 对面挡得住同时写的，说写好就是写好了。挡不住的，过一会儿再看一眼才算。
        val isSure = traits.guards(base?.version) && traits.protects(version)
        val before = ledger.sent(path).filter { it.isHeard }
        ledger.agree(
            Ledger.Base(path, there, hash, version), kept(mine), if (isSure) emptyList() else before + plan.copy(isHeard = true, at = engine.now()),
        )
    }

    /** 本地的新文件。 */
    private suspend fun offer(local: String) {
        if (!engine.writes) return
        push(local, local.canon(), null)
        out.didWork = true
    }

    /** 对面的新文件。 */
    private suspend fun take(file: RemoteFile) {
        val (theirs, version) = remote.read(file.path, file.version)
        val base = Ledger.Base(path, file.path, Digest.version(theirs), version)
        if (sent.any { it.mine == base.hash }) {
            // 是我传上去的，没等到回音，后来本地又删了或改了名。记下来，下一趟按删除处理。
            ledger.agree(base, kept(theirs))
            out.again += path
            return
        }
        waitForRest(file.path, null, theirs, version)
        folder.run { folder ->
            try {
                folder.write(theirs, file.path, null)
            } catch (error: Folder.Changed) {
                // 不分大小写的磁盘上，`Tea.md` 和 `tea.md` 只放得下一个。
                if (Paths.name(file.path) !in folder.names(Paths.folder(file.path))) {
                    throw Trouble(Trouble.Code.Exists, "和另一个文件只差大小写，这台设备上放不下")
                }
                throw error
            }
        }
        ledger.agree(base, kept(theirs))
        pulled()
    }

    /** 两边各有一个同名的，没有说好过。 */
    private suspend fun meet(local: String, file: RemoteFile) {
        val (theirs, version) = remote.read(file.path, file.version)
        absorb(Ledger.Base(path, file.path, Digest.version(theirs), version), local, theirs)
        // 登记好了，合出来的下一趟再写过去。
        if (out.didWork) out.again += path
    }

    /** 对面删了。本地没动过就跟着删，动过的重新传上去。 */
    private suspend fun goneThere(base: Ledger.Base, local: String) {
        // 刚写过去就不见了，多半是删的人没看见我写的。
        if (item.hash != base.hash || sent.isNotEmpty()) {
            if (!engine.writes) return
            ledger.forget(path)
            return offer(local)
        }
        if (path in pass.held) return
        if (remote.look(base.there) != null) throw Refused.Changed()
        // 先忘掉再扔。反过来的话断在中间，后来同名的新文件会被当成是从这一篇改出来的。
        ledger.forget(path)
        folder.run { it.trash(local, base.hash) }
        pulled()
    }

    /** 本地删了。对面没动过就跟着删，动过的拿回来。 */
    private suspend fun goneHere(base: Ledger.Base, file: RemoteFile) {
        if (path in pass.held) return
        if (!engine.writes) {
            // 只读的来源是对面的样子，少了就补回来。
            ledger.forget(path)
            return take(file)
        }
        var version = file.version
        if (!base.version.isSame(version) || !base.version.isSettled) {
            val read = remote.read(file.path, file.version)
            version = read.version
            val hash = Digest.version(read.data)
            if (hash != base.hash && sent.none { it.mine == hash }) {
                waitForRest(file.path, ledger.text(base.hash), read.data, version)
                folder.run { it.write(read.data, file.path, null) }
                ledger.agree(Ledger.Base(path, file.path, hash, version), kept(read.data))
                return pulled()
            }
        }
        // 只看大小写也一样的：改名只改了大小写时，旧名字问起来还是“在”。
        if (folder.run { it.has(path) }) throw Refused.Changed()
        ledger.text(base.hash)?.let { engine.keep(path, it) }
        ledger.leave(path)
        try {
            remote.remove(file.path, version, traits)
        } catch (refused: Refused) {
            ledger.stay(path)
            throw refused
        }
        ledger.forget(path)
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
        ledger.agree(base, kept(theirs), remaining(base.version))
        return hash
    }

    /** 断在半路的那一次，对面留下了前半截。 */
    private fun isHalf(sent: Ledger.Sent, theirs: ByteArray): Boolean {
        if (sent.isHeard) return false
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
                out.clashes += setAside(local, mine)
                out.again += path
            }
        }
        if (!result.contentEquals(mine)) {
            engine.keep(path, mine)
            folder.run { it.write(result, local, hash) }
            out.pulled += path
        }
        return Digest.version(result)
    }

    private fun merged(mine: ByteArray, theirs: ByteArray, start: Traces.Start): ByteArray? {
        if (!Paths.isDoc(path) || maxOf(mine.size, theirs.size) > History.MOST_TEXT) return null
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
        if (!traits.mayTear && engine.writes || !Paths.isDoc(there) || !Traces.looksCut(before, theirs)) return
        // 对面的钟可能快，那样永远显得刚写不久，所以也从第一次看见时算起。
        val first = engine.suspected("$path ${Digest.version(theirs)}")
        if (engine.since(first) < Engine.HALF_SENT && engine.since(version.modified ?: first) < Engine.HALF_SENT) {
            throw Trouble(Trouble.Code.Other, "对面那份像是只传了一半，等传完再取")
        }
    }

    // 文字

    /** 要留原文的才给。别的合不了，留着没用。 */
    private fun kept(data: ByteArray): ByteArray? = data.takeIf { Paths.isDoc(path) && data.size <= History.MOST_TEXT }

    private fun words(data: ByteArray): String? = decoded(data)?.text
}
