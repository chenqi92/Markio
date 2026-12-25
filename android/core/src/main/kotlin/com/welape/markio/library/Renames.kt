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
        // 放进篮子的、先放着的，这一趟也不再处理，但是不用为它们再来一趟。
        val again = HashSet<String>()
        val settled = HashSet<String>()
        suspend fun there(old: Engine.Item, new: Engine.Item): Boolean {
            pass.renamed.add(old.path)
            if (!engine.writes) return false
            val both = listOf(old.path, new.path)
            if (pass.isHolding || engine.isFresh(new, pass)) {
                report.isWaiting = true
                return settled.addAll(both)
            }
            val staged = pass.basket.size
            if (!renameThere(old, new)) return false
            (if (pass.basket.size > staged) settled else again).addAll(both)
            return true
        }
        val goneHere = items.filter { it.base != null && it.local == null && it.remote != null }
        val strays = pass.strays.toSet()
        val found = items.filter { it.base == null && it.local != null && it.remote == null && it !in strays }
        for ((old, new) in matches(goneHere, found) { it.hash }) there(old, new)
        straying?.follow(goneHere.filter { it.path !in pass.renamed }, items.filter { it.base != null && it.local != null && it.remote != null }, found, ::there)
        if (pass.basket.isNotEmpty()) report.didWork = true

        val lost = items.filter { it.base != null && it.local != null && it.remote == null }
        val hashes = recognize(items, lost)
        for ((old, new) in matches(lost, items.filter { it.path in hashes }) { hashes[it.path] }) {
            pass.renamed.add(old.path)
            if (renameHere(old, new)) again += listOf(old.path, new.path)
        }
        items.removeAll { it.path in again || it.path in settled }
        return again
    }

    /** 对面新冒出来的里面，和 `lost` 一样大的都是什么内容。 */
    private suspend fun recognize(items: List<Engine.Item>, lost: List<Engine.Item>): Map<String, String> {
        val hashes = HashMap<String, String>()
        val sizes = lost.mapNotNullTo(HashSet()) { it.base?.version?.size }
        // 标记一样内容就一样，不用读。
        val tags = if (remote.hasOwnTags) lost.mapNotNull { item -> item.base?.let { base -> base.version.tag?.let { it to base.hash } } }.toMap() else null
        for (item in items) {
            val file = item.remote
            if (item.base != null || item.local != null || file == null) continue
            if (tags != null) {
                tags[file.version.tag]?.let { hashes[item.path] = it }
                continue
            }
            if (file.version.size <= 0 || file.version.size !in sizes) continue
            // 反正是新文件，迟早要读。读不出来的留给后面去报。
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

    private fun matches(lost: List<Engine.Item>, found: List<Engine.Item>, hash: (Engine.Item) -> String?): List<Pair<Engine.Item, Engine.Item>> {
        val new = found.groupBy(hash)
        return lost.groupBy { it.base?.hash }.mapNotNull { (hash, items) ->
            val match = new[hash]
            // 空文件都长一样，认不出谁是谁。
            if (hash == null || hash == EMPTY || items.size != 1 || match?.size != 1) null else items[0] to match[0]
        }.sortedWith(compareBy(byCode) { it.first.path })
    }

    /** 本地改了名，对面跟着改。 */
    private suspend fun renameThere(old: Engine.Item, new: Engine.Item): Boolean {
        val base = old.base ?: return false
        val file = old.remote ?: return false
        val local = new.local ?: return false
        return try {
            if (base.version.isSame(file.version) && base.version.isSettled) moveThere(base, file, local, new.path) else catchUp(old, base, file, local, new.path)
        } catch (trouble: Trouble) {
            if (trouble.code == Trouble.Code.BadCredentials) throw trouble
            false
        } catch (_: Refused) {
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
        // 原来那一篇上次已经删掉了，这是后来的人在同一个名字上新写的。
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

    private suspend fun moveThere(base: Ledger.Base, file: RemoteFile, local: String, new: String): Boolean {
        // 不能直接改名的，照一增一删做就好。
        if (!pass.traits.canMove) return false
        val there = local.canon()
        remote.move(file.path, there, file.version, pass.traits)
        if (batch != null) {
            val plan = Ledger.Sent(new, null, base.hash, engine.now())
            val next = Ledger.Base(new, there, base.hash, file.version.copy(hash = null))
            pass.basket += Engine.Staged(Ledger.Pushed(new, there, base.hash, next.version, old = base.path), { ledger.intend(plan, null) }, {
                ledger.agree(next, null)
                ledger.forget(base.path)
            }, engine.withdrawing(plan, pass))
            return true
        }
        val sent = Ledger.Sent(new, null, base.hash, engine.now(), isHeard = true)
        val isSure = pass.traits.guardsNewMove && pass.traits.protects(file.version)
        // 换名字以后的版本不好问准，下一趟读出来比过再记。
        ledger.agree(Ledger.Base(new, there, base.hash, RemoteVersion.unknown), null, if (isSure) emptyList() else listOf(sent))
        ledger.forget(base.path)
        return true
    }

    /** 对面改了名，本地跟着改。本地没存上去的改动跟着一起走。 */
    private suspend fun renameHere(old: Engine.Item, new: Engine.Item): Boolean {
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
        val version = if (remote.isExact) file.version.copy(hash = null) else RemoteVersion.unknown
        val record = {
            ledger.agree(Ledger.Base(new.path, file.path, base.hash, version), null)
            ledger.forget(old.path)
        }
        // 这边改过的马上记：断了以后没有原来的可比，一句会写成两句。
        if (old.hash == base.hash) engine.note(pass, record) else ledger.together(record)
        return true
    }

    companion object {
        /** 空文件都长一样，认不出谁是谁。 */
        val EMPTY = Digest.version(ByteArray(0))
    }
}
