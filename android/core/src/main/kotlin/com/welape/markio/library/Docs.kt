package com.welape.markio.library

import com.welape.markio.text.Links
import com.welape.markio.text.TextCodec
import java.time.Instant

/** 文档和附件。每一步都先动文件，再记账。 */
internal class Docs(private val sites: Sites) {
    private val records get() = sites.records

    /** 这次打开以后扔进回收站的。编辑器收尾时可能还有几个字要存。 */
    private val binned = HashSet<DocID>()

    private fun card(id: DocID): DocCard = records.catalog.card(id) ?: throw gone()

    /** 名字撞了自动加编号。`folder` 不在就建。 */
    suspend fun create(place: PlaceID, folder: String, name: String, text: String): DocCard {
        val goal = Paths.check(Paths.join(folder, Paths.clean(name).ifEmpty { Paths.UNNAMED } + ".md"))
        val data = utf8(text)
        val id = sites.writable(place).run { records.note(it.add(data, goal), data, place, null, it).id }
        binned.remove(id)
        wrote(place)
        return card(id)
    }

    suspend fun setAside(id: DocID, text: String): DocCard {
        val row = records.catalog.last(id) ?: throw gone()
        return create(row.place, Paths.folder(row.path), Paths.clashName(row.path, sites.device), text)
    }

    suspend fun open(id: DocID): OpenedDoc {
        val row = records.catalog.last(id) ?: throw gone()
        val folder = sites.folder(row.place)
        return try {
            open(row, folder)
        } catch (trouble: Trouble) {
            if (trouble.code != Trouble.Code.NotFound) throw trouble
            // 也许刚在别处改了名，也许整个文件夹改了名。
            sites.keeper.survey(row.place)
            val now = records.catalog.row(id) ?: throw gone()
            if (now.path == row.path && sites.folder(row.place) === folder) throw gone()
            open(now, sites.folder(row.place))
        }
    }

    private suspend fun open(row: Catalog.Row, folder: Folder): OpenedDoc = folder.run {
        val data = folder.read(row.path)
        val version = Digest.version(data)
        val text = text(data, row.path)
        if (version != row.hash) {
            records.note(row.path, data, row.place, row.id, folder)
            sites.hub.docsChanged(row.place)
            // 别的窗口也许正开着它。
            if (row.hash.isNotEmpty()) sites.hub.tell(LibraryEvent.Incoming(row.id))
        }
        records.catalog.open(row.id)
        OpenedDoc(card(row.id), text, version)
    }

    /** `version` 是打开或上次存完时的那一版，磁盘上已经不是它就不写。 */
    suspend fun save(id: DocID, text: String, version: String): SaveResult {
        var row = records.catalog.last(id) ?: throw gone()
        val folder = sites.writable(row.place)
        if (id in binned) {
            // 刚被扔掉，手上还有几个字没存：跟着放进回收站。
            val data = utf8(text)
            folder.run { it.trash(data, row.path) }
            return SaveResult.Written(Digest.version(data))
        }
        var done = folder.run { write(text, version, row, it) }
        if (done == null) {
            // 文件不见了。看看是不是改了名，真没了就照原来的位置重新写一份，字不能丢。
            sites.keeper.survey(row.place)
            row = records.catalog.last(id) ?: row
            done = sites.writable(row.place).run { again ->
                (if (row.gone == null) write(text, version, row, again) else null) ?: utf8(text).let { data ->
                    records.note(again.add(data, row.path), data, row.place, id, again)
                    SaveResult.Written(Digest.version(data))
                }
            }
        }
        if (done is SaveResult.Written) wrote(row.place)
        return done
    }

    /** 文件不见了时返回空的。 */
    private fun write(text: String, version: String, row: Catalog.Row, folder: Folder): SaveResult? {
        if (folder.item(row.path) == null) return null
        val old = folder.read(row.path)
        if (Digest.version(old) != version) return changed(old, row.path)
        // 原来是什么编码还写成什么编码。有字写不进去的，改用 UTF-8。
        val data = encoded(text, decoded(old)?.encoding ?: TextCodec.Encoding.UTF8)
        if (data.contentEquals(old)) return SaveResult.Written(version)
        records.keep(old, row.id)
        try {
            folder.write(data, row.path, version)
        } catch (error: Folder.Changed) {
            return error.now?.let { changed(it, row.path) }
        }
        records.note(row.path, data, row.place, row.id, folder)
        return SaveResult.Written(Digest.version(data))
    }

    private fun changed(now: ByteArray, path: String) = SaveResult.ChangedOnDisk(text(now, path), Digest.version(now))

    private fun encoded(text: String, encoding: TextCodec.Encoding): ByteArray = try {
        TextCodec.encode(text, encoding)
    } catch (_: TextCodec.Failure) {
        utf8(text)
    }

    /** 写完离开时收拾一下还叫“未命名”的：一个字都没写过就不留，写了的拿开头那句当名字。 */
    suspend fun tidy(id: DocID) {
        val row = records.catalog.row(id)?.takeIf { Paths.isUnnamed(it.path) } ?: return
        val folder = sites.writable(row.place)
        val data = folder.run { it.read(row.path) }
        val text = decoded(data)?.text ?: return
        if (text.isBlank()) {
            // 写过又清空的留着，以前的字还找得回来。
            if (!history(id).all { it.text.isBlank() }) return
            sites.allow(row.path, row.place)
            folder.run {
                try {
                    it.remove(row.path, Digest.version(data))
                    records.forget(id)
                } catch (_: Folder.Changed) {
                }
            }
            return wrote(row.place)
        }
        val name = Paths.clean(Reading.opener(text) ?: return).ifEmpty { return }
        val path = Paths.join(Paths.folder(row.path), "$name.${Paths.ext(row.path)}")
        for (goal in Paths.numbered(path).take(99)) {
            try {
                Moving(sites, id).run(goal)
                return
            } catch (trouble: Trouble) {
                if (trouble.code != Trouble.Code.Exists) throw trouble
            }
        }
    }

    // 回收站和历史

    /** 进这个来源的回收站，能还原。 */
    suspend fun trash(id: DocID) {
        val row = records.catalog.row(id) ?: throw gone()
        val folder = sites.writable(row.place)
        sites.allow(row.path, row.place)
        binned.add(id)
        try {
            folder.run {
                it.trash(row.path)
                records.forget(id)
            }
        } catch (error: Exception) {
            binned.remove(id)
            throw error
        }
        wrote(row.place)
    }

    suspend fun trashed(place: PlaceID): List<Folder.Trashed> = sites.folder(place).run { it.trashed() }

    /** 设成只看不改的来源放不回去，不列。 */
    suspend fun binned(): List<Binned> = sites.places.filter { !it.isReadOnly }.flatMap { place ->
        try {
            sites.folder(place.id).run { folder -> folder.trashed().map { Binned(place.id, it.path, it.date, folder.trashedTitle(it)) } }
        } catch (_: Trouble) {
            // 这一处暂时打不开，别处的照样看得见。
            emptyList()
        }
    }.sortedByDescending { it.date }

    suspend fun emptyBin() {
        for (place in sites.places) if (!place.isReadOnly) sites.folder(place.id).run { it.emptyTrash() }
    }

    suspend fun restore(path: String, place: PlaceID, date: Instant? = null) {
        val ledger = sites.ledger(place)
        val id = sites.writable(place).run { folder ->
            val goal = folder.restore(path, date)
            passing { ledger?.disallow(goal) }
            if (Paths.isDoc(goal)) records.note(goal, folder.read(goal), place, null, folder).id else null.also { records.catalog.addOther(goal, place) }
        }
        binned.remove(id)
        wrote(place)
    }

    suspend fun history(id: DocID): List<OldVersion> = away {
        try {
            records.history.versions(id)
        } catch (failure: Database.Failure) {
            throw Trouble(Trouble.Code.Unreadable, "以前的版本读不出来：${failure.message}", failure)
        }
    }

    /** 两份合不上的：留下一份的文字作原件，另一份进回收站。 */
    suspend fun settle(copy: DocID, keepCopy: Boolean) {
        val row = records.catalog.row(copy) ?: throw gone()
        val original = records.catalog.card(copy)?.original?.let { records.catalog.row(it) }
            ?: throw Trouble(Trouble.Code.NotFound, "“${Paths.stem(row.path)}”原来的那一篇不在了")
        if (!keepCopy) return trash(copy)
        sites.allow(row.path, row.place)
        sites.writable(row.place).run { folder ->
            val old = folder.read(original.path)
            val new = folder.read(row.path)
            try {
                if (!old.contentEquals(new)) {
                    records.keep(old, original.id)
                    // 先存好要换下来的，再换上去。副本最后才删，断在哪一步两份都还在。
                    folder.trash(old, original.path)
                    folder.write(new, original.path, Digest.version(old))
                }
                folder.remove(row.path, Digest.version(new))
            } catch (_: Folder.Changed) {
                throw Trouble(Trouble.Code.Other, "刚刚又被改过，请再看一眼")
            }
            records.forget(copy)
            records.note(original.path, new, row.place, original.id, folder)
        }
        sites.hub.tell(LibraryEvent.Incoming(original.id))
        wrote(row.place)
    }

    // 附件

    /** 放进去，返回在来源里的位置。名字撞了自动加编号。 */
    suspend fun attach(data: ByteArray, name: String, folder: String, place: PlaceID): String {
        val goal = Paths.check(Paths.join(folder, Paths.clean(name).ifEmpty { "附件" }))
        val path = sites.writable(place).run { files -> files.add(data, goal).also { put(it, data, place, files) } }
        settled(path, place)
        return path
    }

    suspend fun write(data: ByteArray, path: String, place: PlaceID) {
        Paths.check(path)
        sites.writable(place).run { files ->
            val old = files.overwrite(data, path)
            if (old != null && Paths.isDoc(path)) records.keep(old, path, place)
            put(path, data, place, files)
        }
        settled(path, place)
    }

    suspend fun read(path: String, place: PlaceID): ByteArray = sites.folder(place).run { it.read(Paths.check(path)) }

    private fun put(path: String, data: ByteArray, place: PlaceID, files: Folder) {
        if (Paths.isDoc(path)) records.note(path, data, place, null, files) else records.catalog.addOther(path, place)
    }

    private fun settled(path: String, place: PlaceID) = if (Paths.isDoc(path)) wrote(place) else sites.keeper.syncSoon(place)

    /** 列表变了，也该同步出去了。 */
    fun wrote(place: PlaceID) {
        sites.hub.docsChanged(place)
        sites.keeper.syncSoon(place)
    }

    companion object {
        fun gone() = Trouble(Trouble.Code.NotFound, "这一篇不在了，可能在别处被删掉或挪走了")

        private fun utf8(text: String): ByteArray = TextCodec.encode(text, TextCodec.Encoding.UTF8)

        private fun text(data: ByteArray, path: String): String = try {
            TextCodec.decode(data).text
        } catch (error: TextCodec.Failure) {
            val why = if (error.reason == TextCodec.Failure.Reason.BINARY) "不是文字文件" else "认不出是什么编码，硬打开会写坏"
            throw Trouble(Trouble.Code.Unreadable, "“${Paths.name(path)}”$why", error)
        }
    }
}
