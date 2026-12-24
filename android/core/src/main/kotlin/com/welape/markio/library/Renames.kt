package com.welape.markio.library

import com.welape.markio.text.byCode
import com.welape.markio.text.canon

/**
 * 认出改名：少了一个、多了一个，内容一样，而且都只有一个候选。
 *
 * 认不出也不会丢，只是当成一删一增；认出来了，别的设备同时改的字才能并到新名字上。
 */
internal class Renames(private val engine: Engine, private val pass: Engine.Pass) {
    private val folder = engine.folder
    private val remote = engine.remote
    private val ledger = engine.ledger

    /** 返回动过的，它们这一趟不再处理。 */
    suspend fun follow(items: List<Engine.Item>): Set<String> {
        val again = HashSet<String>()
        val goneHere = items.filter { it.base != null && it.local == null && it.remote != null }
        for ((old, new) in matches(goneHere, items.filter { it.base == null && it.local != null && it.remote == null }) { it.hash }) {
            pass.renamed.add(old.path)
            if (engine.writes && renameThere(old, new)) again += listOf(old.path, new.path)
        }
        val lost = items.filter { it.base != null && it.local != null && it.remote == null }
        val sizes = lost.mapNotNullTo(HashSet()) { it.base?.version?.size }
        val hashes = HashMap<String, String>()
        for (item in items) {
            val file = item.remote
            if (item.base != null || item.local != null || file == null || file.version.size <= 0 || file.version.size !in sizes) continue
            // 反正是新文件，迟早要读。读不出来的留给后面去报。
            hashes[item.path] = try {
                Digest.version(remote.read(file.path, file.version).data)
            } catch (_: Trouble) {
                continue
            } catch (_: Refused) {
                continue
            }
        }
        for ((old, new) in matches(lost, items.filter { it.path in hashes }) { hashes[it.path] }) {
            pass.renamed.add(old.path)
            if (renameHere(old, new)) again += listOf(old.path, new.path)
        }
        return again
    }

    private fun matches(lost: List<Engine.Item>, found: List<Engine.Item>, hash: (Engine.Item) -> String?): List<Pair<Engine.Item, Engine.Item>> {
        val new = found.groupBy(hash)
        return lost.groupBy { it.base?.hash }.mapNotNull { (hash, items) ->
            val match = new[hash]
            // 空文件都长一样，认不出谁是谁。
            if (hash == null || hash == empty || items.size != 1 || match?.size != 1) null else items[0] to match[0]
        }.sortedWith(compareBy(byCode) { it.first.path })
    }

    /** 本地改了名，对面跟着改。 */
    private suspend fun renameThere(old: Engine.Item, new: Engine.Item): Boolean {
        val base = old.base ?: return false
        val file = old.remote ?: return false
        val local = new.local ?: return false
        return try {
            if (base.version.isSame(file.version) && base.version.isSettled) moveThere(base, file, local, new.path) else catchUp(base, file, local, old.path, new.path)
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
    private suspend fun catchUp(base: Ledger.Base, file: RemoteFile, local: String, old: String, new: String): Boolean {
        val (theirs, version) = remote.read(file.path, file.version)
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
        ledger.agree(Ledger.Base(new.path, file.path, base.hash, RemoteVersion.unknown), null)
        ledger.forget(old.path)
        return true
    }

    private companion object {
        val empty = Digest.version(ByteArray(0))
    }
}
