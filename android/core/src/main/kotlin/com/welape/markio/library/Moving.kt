package com.welape.markio.library

import com.welape.markio.text.Links
import com.welape.markio.text.TextCodec
import com.welape.markio.text.byCode

/** 改名或挪地方，别处指过来的链接一起改。 */
internal class Moving(private val sites: Sites, private val id: DocID) {
    private val records get() = sites.records

    /** 返回改了几篇。 */
    suspend fun run(path: String): Int {
        val place = records.catalog.row(id)?.place ?: throw Docs.gone()
        val folder = sites.writable(place)
        // 名单不全，会把有歧义的链接当成没有歧义。
        sites.keeper.surveyed(place)
        val row = records.catalog.row(id) ?: throw Docs.gone()
        val goal = goal(path, row.path)
        if (goal == row.path) return 0

        val names = records.catalog.links(place)
        // 新名字也要查：原来指着别的同名文档的，可能会被它抢过来。
        val tails = (listOf(row.path, goal) + row.aliases).mapTo(HashSet(), Index::tail)
        val others = Lookup(sites).ask(isWaiting = true) { it.mentions(tails, place) }.mapTo(HashSet()) { it.doc } - id
        // 应用里改的名，旧名字不见了不用再问。
        sites.allow(row.path, place)
        val failed = ArrayList<String>()
        val count = folder.run {
            try {
                folder.move(row.path, goal)
            } catch (_: Folder.Changed) {
                throw Trouble(Trouble.Code.Exists, "已经有一篇叫“${Paths.stem(goal)}”的了")
            }
            folder.item(goal)?.let { records.catalog.rename(id, it) }
            val work = Relink(row.path, goal, names, place, folder)
            // 自己写的相对路径也要跟着变。它的名字变了，索引总要重新记。
            quietly { work.run(id, row.path, goal) }
            quietly { records.note(goal, folder.read(goal), place, id, folder) }
            others.mapNotNull { records.catalog.row(it) }.sortedWith(compareBy(byCode) { it.path }).count { other ->
                try {
                    work.run(other.id, other.path, other.path)
                } catch (_: Trouble) {
                    failed.add(Paths.stem(other.path))
                    false
                }
            }
        }
        sites.hub.tell(LibraryEvent.Incoming(id))
        sites.hub.docsChanged(place)
        sites.keeper.syncSoon(place)
        if (failed.isNotEmpty()) {
            val more = if (failed.size > 1) "等 ${failed.size} 篇" else ""
            throw Trouble(Trouble.Code.Other, "名字改好了，但“${failed[0]}”${more}里的链接没改成，还指着旧名字")
        }
        return count
    }

    private inline fun quietly(work: () -> Unit) = try {
        work()
    } catch (_: Trouble) {
        // 名字已经改好了，这里没成的下一遍看磁盘会补上。
    }

    /** 新名字按哪里都放得下的写，扩展名没写就用原来的。 */
    private fun goal(path: String, old: String): String {
        val name = Paths.name(path)
        if (name == Paths.name(old)) return Paths.check(path)
        val whole = if (Paths.isDoc(name)) name else "$name.${Paths.ext(old)}"
        val stem = Paths.clean(Paths.stem(whole))
        if (stem.isEmpty()) throw Trouble(Trouble.Code.InvalidName, "要有个名字")
        return Paths.check(Paths.join(Paths.folder(path), "$stem.${Paths.ext(whole)}"))
    }

    /** `old`、`new` 是挪走的那一篇的旧位置和新位置。 */
    private inner class Relink(val old: String, val new: String, val names: Links.Catalog, val place: PlaceID, val folder: Folder) {
        /** 改一篇里的链接。`at` 是改名以前它在哪里，`now` 是现在在哪里。写之前又被别人改过，就按新的再算一遍。 */
        fun run(id: DocID, at: String, now: String): Boolean {
            repeat(4) {
                val data = folder.read(now)
                val before = decoded(data) ?: return false
                val text = Links.retarget(before.text, at, old, new, names) ?: return false
                val next = try {
                    TextCodec.encode(text, before.encoding)
                } catch (error: TextCodec.Failure) {
                    throw Trouble(Trouble.Code.Other, "“${Paths.stem(now)}”的编码写不下新名字", error)
                }
                records.keep(data, id)
                try {
                    folder.write(next, now, Digest.version(data))
                } catch (_: Folder.Changed) {
                    return@repeat
                }
                records.note(now, next, place, id, folder)
                // 也许正在哪个窗口里开着。
                if (at == now) sites.hub.tell(LibraryEvent.Incoming(id))
                return true
            }
            throw Trouble(Trouble.Code.Other, "“${Paths.stem(now)}”一直有人在改")
        }
    }
}
