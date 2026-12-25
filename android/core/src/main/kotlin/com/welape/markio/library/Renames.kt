package com.welape.markio.library

import com.welape.markio.text.byCode
import com.welape.markio.text.canon

/**
 * 认出改名：少了一个、多了一个，内容一样，而且都只有一个候选。
 *
 * 认不出也不会丢，只是当成一删一增；认出来了，别的设备同时改的字才能并到新名字上。
 */
internal class Renames(private val engine: Engine, private val pass: Engine.Pass, private val straying: Straying?, private val report: Engine.Report) {
    private val folder = engine.folder
    private val remote = engine.remote
    private val ledger = engine.ledger
    private val batch = engine.batch

    /** 返回动过、还要再看一趟的。它们和先放着的，都从 `items` 里拿掉。 */
    suspend fun follow(items: MutableList<Engine.Item>): Set<String> {
        val again = HashSet<String>()
        val settled = HashSet<String>()
        suspend fun there(old: Engine.Item, new: Engine.Item, isSame: Boolean = true, work: (suspend () -> Boolean)? = null): Boolean {
            pass.renamed.add(old.path)
            if (!engine.isSending) return false
            val both = listOf(old.path, new.path)
            if (pass.isHolding || engine.isFresh(new, pass)) {
                report.isWaiting = true
                return settled.addAll(both)
            }
            val staged = pass.basket.size
            try {
                val ok = if (work != null) work() else renameThere(old, new, isSame)
                if (!ok) return false
            } catch (refused: Refused) {
                settled.addAll(both)
                if (refused is Refused.Changed) {
                    again.add(new.path)
                } else {
                    report.troubles[new.path] = Engine.trouble(refused).message
                }
                return true
            } catch (trouble: Trouble) {
                if (trouble.code == Trouble.Code.BadCredentials || trouble.code == Trouble.Code.Untrusted) throw trouble
                settled.addAll(both)
                report.troubles[new.path] = trouble.message
                if (trouble.code == Trouble.Code.Busy) report.stopped = trouble
                return true
            }
            (if (pass.basket.size > staged) settled else again).addAll(both)
            return true
        }
        val goneHere = items.filter { it.base != null && it.local == null && it.remote != null }
        val strays = pass.strays.toSet()
        val found = items.filter { it.base == null && it.local != null && it.remote == null && it !in strays }
        for ((old, new) in matches(goneHere, found) { it.hash }) {
            if (report.stopped != null) break
            there(old, new)
        }
        if (report.stopped == null) {
            straying?.follow(
                gone = goneHere.filter { it.path !in pass.renamed },
                there = items.filter { it.base != null && it.local != null && it.remote != null },
                found = found,
                rename = { old, new -> there(old, new, isSame = true) },
                carry = { old, now ->
                    var carried = false
                    there(old, now, isSame = false) {
                        carried = straying.carry(old, now)
                        carried
                    }
                    carried
                },
            )
        }
        for ((old, new) in twins(goneHere, found)) {
            if (report.stopped != null) break
            there(old, new, isSame = false)
        }
        if (report.stopped == null) {
            engine.moveLaters(items, pass, report, again)
        }
        if (pass.basket.isNotEmpty()) report.didWork = true
        if (report.stopped != null) {
            items.removeAll { it.path in again || it.path in settled }
            return again
        }
        if (!engine.isTaking) {
            items.removeAll { it.path in again || it.path in settled }
            return again
        }

        val lost = items.filter { it.base != null && it.local != null && it.remote == null }
        val fresh = if (lost.isEmpty()) emptyList() else items.filter { it.base == null && it.local == null && it.remote != null }
        val hashes = recognize(lost, fresh)
        for ((old, new) in matches(lost, fresh.filter { it.path in hashes }) { hashes[it.path] }) {
            pass.renamed.add(old.path)
            if (renameHere(old, new, isSame = true)) again += listOf(old.path, new.path)
        }
        for ((old, new) in twins(lost, fresh)) {
            pass.renamed.add(old.path)
            if (renameHere(old, new, isSame = false)) again += listOf(old.path, new.path)
        }
        items.removeAll { it.path in again || it.path in settled }
        return again
    }

    /** 对面新冒出来的 `fresh` 里，和 `lost` 一样大的都是什么内容。能不取就不取。 */
    private suspend fun recognize(lost: List<Engine.Item>, fresh: List<Engine.Item>): Map<String, String> {
        val hashes = HashMap<String, String>()
        if (lost.isEmpty() || fresh.isEmpty()) return hashes
        if (remote.hasOwnTags) {
            val tags = lost.mapNotNull { item -> item.base?.let { base -> base.version.tag?.let { it to base.hash } } }.toMap()
            for (item in fresh) {
                item.remote?.version?.tag?.let { tag -> tags[tag]?.let { hashes[item.path] = it } }
            }
        }
        if (batch != null) return hashes
        val bySize = lost.groupBy { it.base?.version?.size ?: -1L }
        val computed = HashMap<String, String?>()
        suspend fun remoteHash(old: Engine.Item): String? {
            if (old.path in computed) return computed[old.path]
            val base = old.base ?: return null
            val data = if (old.hash == base.hash && old.local != null) {
                try {
                    folder.run { it.read(old.local!!) }
                } catch (_: Trouble) {
                    null
                }
            } else {
                ledger.text(base.hash)
            }
            return data?.let(remote::hashOf).also { computed[old.path] = it }
        }
        for (item in fresh) {
            if (item.path in hashes) continue
            val file = item.remote ?: continue
            if (file.version.size <= 0) continue
            val sameSize = bySize[file.version.size] ?: continue
            val wanted = file.version.hash
            if (wanted != null) {
                for (old in sameSize) {
                    if (remoteHash(old) == wanted) {
                        old.base?.hash?.let { hashes[item.path] = it }
                        break
                    }
                }
                continue
            }
            if (!engine.mayFetch(file.path, file.version.size)) continue
            hashes[item.path] = try {
                Digest.version(remote.read(file.path, file.version).data)
            } catch (_: Trouble) {
                continue
            } catch (_: Refused) {
                continue
            }
        }
        return hashes
    }

    /** 对面不分大小写的时候，只差大小写的两个不能都在，那就是改了名，内容改过也是。 */
    private fun twins(lost: List<Engine.Item>, found: List<Engine.Item>): List<Pair<Engine.Item, Engine.Item>> {
        if (!remote.isCaseBlind) return emptyList()
        val now = found.groupBy { Engine.blind(it.path) }
        return lost.filter { it.path !in pass.renamed }.mapNotNull { old ->
            now[Engine.blind(old.path)]?.firstOrNull()?.let { old to it }
        }
    }

    private fun isTwin(old: Engine.Item, now: Engine.Item): Boolean =
        remote.isCaseBlind && Engine.blind(old.path) == Engine.blind(now.path)

    private fun matches(lost: List<Engine.Item>, found: List<Engine.Item>, hash: (Engine.Item) -> String?): List<Pair<Engine.Item, Engine.Item>> {
        val new = found.groupBy(hash)
        return lost.groupBy { it.base?.hash }.mapNotNull { (hash, items) ->
            val match = new[hash]
            if (hash == null || hash == EMPTY || items.size != 1 || match?.size != 1) null else items[0] to match[0]
        }.sortedWith(compareBy(byCode) { it.first.path })
    }

    /** 本地改了名，对面跟着改。`isSame` 是挪过以后一个字没改；改过的先只换名字，内容下一趟再对。 */
    private suspend fun renameThere(old: Engine.Item, new: Engine.Item, isSame: Boolean): Boolean {
        val base = old.base ?: return false
        val file = old.remote ?: return false
        val local = new.local ?: return false
        val twin = isTwin(old, new)
        return try {
            if (isSame && (!base.version.isSame(file.version) || !base.version.isSettled)) {
                catchUp(old, base, file, local, new.path)
            } else {
                moveThere(old, new, base, file, local, isSame)
            }
        } catch (trouble: Trouble) {
            if (twin || trouble.code == Trouble.Code.BadCredentials || trouble.code == Trouble.Code.Untrusted || trouble.code == Trouble.Code.Busy) throw trouble
            false
        } catch (refused: Refused) {
            if (twin) throw refused
            false
        } catch (_: Folder.Changed) {
            true
        }
    }

    /** 对面又改过：先把新内容放进改了名的这一篇，下一趟名字就对得上了。 */
    private suspend fun catchUp(item: Engine.Item, base: Ledger.Base, file: RemoteFile, local: String, new: String): Boolean {
        val old = item.path
        val (theirs, version) = engine.fetch(item, file, pass)
        val hash = Digest.version(theirs)
        if (hash != base.hash && old in pass.leaving) return false
        if (hash == base.hash || pass.sent[old] != null) {
            ledger.agree(Ledger.Base(old, file.path, base.hash, if (hash == base.hash) version else base.version), null, pass.sent[old].orEmpty())
            return hash == base.hash && version.isSettled
        }
        folder.run {
            engine.keep(new, it.read(local))
            it.write(theirs, local, base.hash)
        }
        ledger.agree(Ledger.Base(old, file.path, hash, version), theirs.takeIf { Paths.isDoc(old) })
        return true
    }

    private suspend fun moveThere(old: Engine.Item, new: Engine.Item, base: Ledger.Base, file: RemoteFile, local: String, isSame: Boolean): Boolean {
        val there = engine.placeOf(new, local)
        if (!pass.traits.canMove || (batch == null && remote.objection(there, new.size) != null)) return false
        if (batch != null) {
            remote.move(file.path, there, file.version, pass.traits)
            val plan = Ledger.Sent(new.path, null, base.hash, engine.now())
            val next = Ledger.Base(new.path, there, base.hash, file.version.copy(hash = null))
            pass.basket += Engine.Staged(Ledger.Pushed(new.path, there, base.hash, next.version, old = base.path), { ledger.intend(plan, null) }, {
                if (pass.holds(new.path)) ledger.agree(next, null) else ledger.forget(new.path)
                ledger.forget(base.path)
                engine.journal?.add(StepKind.Moved, base.path, there)
            }, engine.withdrawing(plan, pass))
            return true
        }
        val preSent = Ledger.Sent(new.path, null, base.hash, engine.now())
        val undo = engine.withdrawing(preSent, pass)
        ledger.intend(preSent, null)
        val moved = try {
            remote.move(file.path, there, file.version, pass.traits)
        } catch (refused: Refused) {
            undo()
            throw refused
        }
        val isSure = pass.traits.guardsNewMove && pass.traits.protects(file.version)
        val sent = Ledger.Sent(new.path, null, base.hash, engine.now(), isHeard = true)
        val next = Ledger.Base(new.path, there, base.hash, if (isSame || base.isAt(file)) moved.copy(hash = null) else base.version)
        val keptSent = if (isSame) {
            if (isSure) emptyList() else listOf(sent)
        } else {
            pass.sent[old.path].orEmpty().map { it.copy(path = new.path) }
        }
        ledger.together {
            if (pass.holds(new.path)) ledger.agree(next, null, keptSent) else {
                undo()
                ledger.forget(new.path)
            }
            ledger.forget(old.path)
        }
        engine.journal?.add(StepKind.Moved, old.path, there)
        return true
    }

    /** 对面改了名，本地跟着改。本地没存上去的改动跟着一起走。 */
    private suspend fun renameHere(old: Engine.Item, new: Engine.Item, isSame: Boolean): Boolean {
        val base = old.base ?: return false
        val local = old.local ?: return false
        val file = new.remote ?: return false
        try {
            folder.run {
                it.move(local, file.path)
                it.tidy(Paths.folder(local))
            }
        } catch (_: Folder.Changed) {
            return false
        } catch (_: Trouble) {
            return false
        }
        val version = if (!isSame) base.version else if (remote.isExact) file.version.copy(hash = null) else RemoteVersion.unknown
        val keptSent = if (isSame) emptyList() else pass.sent[old.path].orEmpty().map { it.copy(path = new.path) }
        val record = {
            ledger.agree(Ledger.Base(new.path, file.path, base.hash, version), null, keptSent)
            ledger.forget(old.path)
        }
        if (old.hash == base.hash) engine.note(pass, record) else ledger.together(record)
        engine.journal?.add(StepKind.Moved, local, file.path)
        return true
    }

    companion object {
        /** 空文件都长一样，认不出谁是谁。 */
        val EMPTY = Digest.version(ByteArray(0))
    }
}
