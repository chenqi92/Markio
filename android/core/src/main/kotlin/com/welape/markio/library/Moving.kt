package com.welape.markio.library

import com.welape.markio.text.Links
import com.welape.markio.text.TextCodec
import com.welape.markio.text.byCode

/** 改名、挪地方。引用它的链接一起改，编号和以前的版本都不变。 */
internal class Moving(private val sites: Sites) {
    private val records get() = sites.records

    /** 一篇，返回改了几篇里的链接。 */
    suspend fun run(id: DocID, path: String): Int {
        val place = records.catalog.known(id)?.place ?: throw Docs.gone()
        sites.writable(place)
        // 名单不全，会把有歧义的链接当成没有歧义。
        sites.keeper.surveyed(place)
        val known = records.catalog.known(id)?.takeIf { !it.isGone } ?: throw Docs.gone()
        return shift(known.path, goal(path, known.path), isFolder = false, place)
    }

    /** 任何一个文件都行，不只文档。 */
    suspend fun run(path: String, goal: String, place: PlaceID): Moved {
        val real = goal(goal, Paths.check(path))
        return Moved(real, shift(path, real, isFolder = false, place))
    }

    /** 整个文件夹，不管在第几层。里面互相指的不用动，外面指进来的、里面指出去的跟着改。返回真正用的位置。 */
    suspend fun folder(old: String, new: String, place: PlaceID): String {
        Paths.check(old)
        val goal = folderPath(new)
        val folder = sites.writable(place)
        if (goal.startsWith("$old/") || folder.run { it.isAlias(goal.take(old.length), old) } && goal.getOrNull(old.length) == '/') {
            throw Trouble(Trouble.Code.InvalidName, "不能把“${Paths.name(old)}”放进它自己里面")
        }
        shift(old, goal, isFolder = true, place)
        return goal
    }

    // 里面

    private suspend fun shift(old: String, new: String, isFolder: Boolean, place: PlaceID): Int {
        val folder = sites.writable(place)
        if (new == old) return 0
        sites.keeper.surveyed(place)
        val ledger = sites.ledger(place)
        if (ledger?.laterAt(new) != null || (isFolder && ledger?.latersIn(new).orEmpty().isNotEmpty() && !Paths.isInside(new, old))) {
            val isDoc = !isFolder && Paths.isDoc(new)
            throw Trouble(Trouble.Code.Exists, "已经有一${if (isDoc) "篇" else "个"}叫“${if (isDoc) Paths.stem(new) else Paths.name(new)}”的了")
        }
        val laters = if (ledger == null) emptyList() else if (isFolder) ledger.latersIn(old).filter { it.path != old } else listOfNotNull(ledger.laterAt(old))
        val isVirtual = laters.isNotEmpty() && folder.run { if (isFolder) !it.isFolder(old) else it.item(old) == null }
        if (isVirtual) {
            val clash = folder.run {
                it.item(new) != null || (!isFolder && it.isFolder(new)) || (isFolder && it.isFolder(new) && it.names(new).isNotEmpty())
            }
            if (clash) {
                val isDoc = !isFolder && Paths.isDoc(new)
                throw Trouble(Trouble.Code.Exists, "已经有一${if (isDoc) "篇" else "个"}叫“${if (isDoc) Paths.stem(new) else Paths.name(new)}”的了")
            }
        }
        val catalog = records.catalog
        val names = catalog.links(place)
        val files = if (isFolder) catalog.files(old, place) else listOf(old)
        val known = files.mapNotNull { catalog.id(it, place) }
        val moved = catalog.rows(place).values.filter { Links.moved(it.path, old, new) != it.path }
        // 新名字也要查：原来指着别的同名文档的，可能会被它抢过来。
        val tails = (files + new + moved.flatMap { it.aliases }).mapTo(HashSet(), Index::tail)
        val mentions = Lookup(sites).ask(isWaiting = true) { it.mentions(tails, place) }.mapTo(HashSet()) { it.doc }
        // 应用里改的名，旧名字不见了不用再问。
        sites.allow(files, place)
        if (isFolder) {
            moveFolderMarks(old, new, place, laters, ledger)
        } else if (laters.isNotEmpty()) {
            ledger?.moveLaters(listOf(old to new))
        }
        val moves = sites.moves(place)
        folder.run {
            if (isVirtual) {
                catalog.shift(old, new, isFolder, place)
                return@run
            }
            try {
                if (isFolder) it.moveFolder(old, new) else it.move(old, new)
            } catch (_: Folder.Changed) {
                val isDoc = !isFolder && Paths.isDoc(new)
                throw Trouble(Trouble.Code.Exists, "已经有一${if (isDoc) "篇" else "个"}叫“${if (isDoc) Paths.stem(new) else Paths.name(new)}”的了")
            }
            // 真的挪成了才记。没挪成的记了，那里本来就有的一篇会被当成它推上去。
            passing { moves?.move(files.map { file -> file to Links.moved(file, old, new) }) }
            try {
                records.moved(old, new, isFolder, place, it)
            } catch (_: Trouble) {
                // 名字已经改好了，这里没记上的下一遍看磁盘会补上。
            }
        }
        sites.marks.follow(old, new, place)

        val before = moved.associate { it.id to it.path }
        // 自己写的相对路径也要跟着变。整个文件夹只换了名字的，里面到外面的走法没变。
        val own = if (isFolder && Paths.folder(old) == Paths.folder(new)) emptySet() else before.keys
        val failed = ArrayList<String>()
        val count = folder.run {
            val work = Relink(old, new, names, place, it)
            (mentions + own).mapNotNull(catalog::row).sortedWith(compareBy(byCode) { row -> row.path }).count { row ->
                try {
                    val isDone = work.run(row.id, before[row.id] ?: row.path, row.path)
                    // 也许正在哪个窗口里开着。
                    if (isDone) sites.hub.tell(LibraryEvent.Incoming(row.id))
                    isDone && row.id !in before
                } catch (_: Trouble) {
                    failed.add(Paths.stem(row.path))
                    false
                }
            }
        }
        for (id in known) sites.hub.tell(LibraryEvent.Incoming(id))
        sites.hub.docsChanged(place)
        sites.keeper.syncSoon(place)
        if (failed.isNotEmpty()) {
            val more = if (failed.size > 1) "等 ${failed.size} 篇" else ""
            throw Trouble(Trouble.Code.Other, "名字改好了，但“${failed[0]}”${more}里的链接没改成，还指着旧名字")
        }
        return count
    }

    private fun moveFolderMarks(old: String, new: String, place: PlaceID, laters: List<LaterFile>, ledger: Ledger?) {
        if (laters.isNotEmpty()) {
            ledger?.moveLaters(laters.map { it.path to Links.moved(it.path, old, new) })
        }
        val about = sites.find(place)?.let { sites.place(place) } ?: return
        val nextTicks = about.habits.folders.moved(old, new)
        if (nextTicks != about.habits.folders) {
            val nextHabits = about.habits.copy(folders = nextTicks)
            sites.change(about.copy(habits = nextHabits))
            sites.find(place)?.engine?.setHabits(nextHabits)
        }
    }

    /** `old`、`new` 是挪走的那一个的旧位置和新位置。 */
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
                    throw Trouble(Trouble.Code.Unencodable, "“${Paths.stem(now)}”的编码写不下新名字", error)
                }
                records.keep(data, id)
                try {
                    folder.write(next, now, Digest.version(data))
                } catch (_: Folder.Changed) {
                    return@repeat
                }
                records.note(now, next, place, id, folder)
                return true
            }
            throw Trouble(Trouble.Code.Other, "“${Paths.stem(now)}”一直有人在改")
        }
    }

    companion object {
        /** 新名字按哪里都放得下的写。文档的扩展名没写就用原来的，别的文件写什么是什么。 */
        private fun goal(path: String, old: String): String {
            val name = Paths.name(path)
            if (name == Paths.name(old)) return Paths.check(path)
            val whole = if (Paths.isDoc(name) || !Paths.isDoc(old)) name else "$name.${Paths.ext(old)}"
            val stem = Paths.clean(Paths.stem(whole))
            val ext = Paths.clean(Paths.ext(whole))
            if (stem.isEmpty()) throw Trouble(Trouble.Code.InvalidName, "要有个名字")
            return Paths.check(Paths.join(Paths.folder(path), if (ext.isEmpty()) stem else "$stem.$ext"))
        }

        /** 上面几层照写，最后一层按哪里都放得下的写。 */
        fun folderPath(path: String): String {
            val name = Paths.clean(Paths.name(path)).ifEmpty { throw Trouble(Trouble.Code.InvalidName, "要有个名字") }
            return Paths.check(Paths.join(Paths.folder(path), name))
        }
    }
}

/** 整个文件夹的事，不管在第几层。 */
internal class Folders(private val sites: Sites, private val docs: Docs) {
    private val records get() = sites.records

    /** 上面几层没有的一起建。返回真正用的位置。 */
    suspend fun make(path: String, place: PlaceID): String {
        val goal = Moving.folderPath(path)
        sites.writable(place).run {
            try {
                it.makeFolder(goal)
            } catch (_: Folder.Changed) {
                throw Trouble(Trouble.Code.Exists, "已经有一个叫“${Paths.name(goal)}”的了")
            }
            records.catalog.putFolder(goal, place)
        }
        sites.hub.docsChanged(place)
        return goal
    }

    /** 连里面的附件一起进回收站，都能还原。 */
    suspend fun trash(path: String, place: PlaceID) {
        Paths.check(path)
        val folder = sites.writable(place)
        val laters = sites.ledger(place)?.latersIn(path).orEmpty()
        if (laters.isNotEmpty()) sites.keeper.fetch(laters.map { it.path }, place) {}
        sites.keeper.surveyed(place)
        val inside = records.catalog.files(path, place)
        val known = inside.mapNotNull { records.catalog.id(it, place) }
        sites.allow(inside, place)
        sites.binned.addAll(known)
        val rest = try {
            folder.run { files ->
                val date = java.time.Instant.now()
                for (item in files.list(path).items) files.trash(item.path, date = date)
                files.sweep(path)
                records.forget(known.filter { records.catalog.row(it) != null })
                records.catalog.drop(path, place)
                // 网盘上收不掉的空文件夹就留着，里面真有东西的才要说。
                if (!files.isFolder(path)) return@run null
                records.catalog.putFolder(path, place)
                files.hidden(path)
            }
        } catch (error: Exception) {
            sites.binned.removeAll(known.toSet())
            try {
                sites.keeper.survey(place)
            } catch (_: Trouble) {
                // 原因已经写在状态里。
            }
            throw error
        }
        sites.dropped(inside, place)
        docs.wrote(place)
        // 看不见的不替人删，也不能装作删干净了。
        rest?.let { throw Trouble(Trouble.Code.Other, "看得见的都进了回收站，“${Paths.name(path)}”里还有藏着的文件（$it），文件夹留着了") }
    }
}
