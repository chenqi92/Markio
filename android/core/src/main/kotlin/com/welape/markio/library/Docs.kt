package com.welape.markio.library

import com.welape.markio.text.TextCodec
import java.time.Instant

/** 文档、别的文字文件和附件。每一步都先动文件，再记账。 */
internal class Docs(private val sites: Sites) {
    private val records get() = sites.records

    /** 人指定过照什么编码读的，存过一次就不用再记。 */
    val codings = HashMap<DocID, TextCodec.Encoding>()

    suspend fun card(id: DocID): DocCard {
        val lone = sites.lones.find(id)
        if (lone != null) return lone.folder.run { lone.card(Coding.read(it.read(lone.name), lone.name).text) }
        return shown(id)
    }

    /** 只看记着的，不读文件。不在了的、来源断开了的是空的。 */
    fun known(id: DocID): DocCard? {
        sites.marks.lone(id)?.let { return DocCard(id, id, it.name, FileNode(it.name).name, "", it.date) }
        val known = records.catalog.known(id)?.takeIf { !it.isGone && sites.find(it.place) != null } ?: return null
        return if (records.catalog.isMissing(known.path, known.place)) null else shown(id)
    }

    /** 来源里的一篇，不用去看磁盘。 */
    private fun shown(id: DocID): DocCard = records.catalog.paper(id)?.let(::card) ?: records.catalog.card(id) ?: throw gone()

    private fun card(paper: Catalog.Paper): DocCard {
        val original = Paths.clashOriginal(paper.path)?.takeIf { !records.catalog.isMissing(it, paper.place) }?.let { records.catalog.paper(it, paper.place).id }
        val modified = records.catalog.node(paper.path, paper.place)?.modified ?: Instant.now()
        return DocCard(paper.id, paper.place, paper.path, FileNode(paper.path).name, "", modified, original = original)
    }

    /** 名字撞了自动加编号。`folder` 不在就建。 */
    suspend fun create(place: PlaceID, folder: String, name: String, text: String): DocCard {
        val goal = Paths.check(Paths.join(folder, Paths.clean(name).ifEmpty { Paths.UNNAMED } + ".md"))
        val data = utf8(text)
        val id = sites.writable(place).run { records.note(it.add(data, goal), data, place, null, it).id } ?: throw gone()
        sites.binned.remove(id)
        wrote(place)
        // 同一个位置从前有过一篇的，编号还是它。手上也许还留着那时候的字，让它跟上。
        sites.hub.tell(LibraryEvent.Incoming(id))
        return shown(id)
    }

    suspend fun setAside(id: DocID, text: String): DocCard {
        val lone = sites.lones.find(id)
        if (lone != null) {
            // 旁边写不了东西，合不上的另一份留在以前的版本里。
            away { records.keep(utf8(text), id, isAlways = true) }
            return lone.card(text)
        }
        val known = records.catalog.known(id) ?: throw gone()
        val name = Paths.clashName(known.path, sites.device)
        if (Paths.isDoc(known.path)) return create(known.place, Paths.folder(known.path), name, text)
        // 配置、日志这些，另一份还是原来那种文件。
        val ext = Paths.ext(known.path).let { if (it.isEmpty()) "" else ".$it" }
        return shown(id(attach(utf8(text), name + ext, Paths.folder(known.path), known.place), known.place))
    }

    suspend fun isWritable(id: DocID): Boolean {
        sites.lones.find(id)?.let { return away(it.file::isWritable) }
        val place = records.catalog.known(id)?.place
        return sites.places.any { it.id == place && !it.isReadOnly }
    }

    /** 一个文件的编号。同一个文件每次都一样，改了名也还是它。 */
    suspend fun id(path: String, place: PlaceID): DocID {
        Paths.check(path)
        val folder = sites.folder(place)
        records.catalog.id(path, place)?.let { return it }
        if (sites.lones.find(place) == null && sites.ledger(place)?.laterAt(path) != null) {
            return records.catalog.paper(path, place).id
        }
        return folder.run {
            val item = it.item(path) ?: throw Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”不在了")
            // 刚冒出来、还没读到的文档。代码工程里的依赖不进书架，当文字文件看。
            val isShelved = Paths.isDoc(path) && records.catalog.node(path, place)?.isAside != true
            if (isShelved) records.shelve(item, it.read(path), place, null).id else records.catalog.paper(path, place).id
        }
    }

    private fun checkHere(path: String, place: PlaceID) {
        if (sites.lones.find(place) == null && sites.find(place) != null && sites.ledger(place)?.laterAt(path) != null) {
            throw Trouble(Trouble.Code.Away, "“${Paths.name(path)}”还没取到这台设备上")
        }
    }

    /** 打开来源里的任何一个文字文件，文档也行。`encoding` 是认不出来的时候人指定的。 */
    suspend fun open(path: String, place: PlaceID, encoding: TextCodec.Encoding?): OpenedDoc {
        val id = id(path, place)
        return if (encoding == null) open(id) else reopen(id, encoding).also { visit(it.card) }
    }

    /** 从系统来的一个文件。在哪个来源里的，就是那里的那一篇。 */
    suspend fun openLone(address: String): OpenedDoc {
        for (place in sites.places) {
            val tree = (place.origin as? Place.Origin.Folder)?.tree ?: continue
            val path = Lones.inside(address, tree) ?: continue
            try {
                if (sites.folder(place.id).run { it.item(path) } != null) return open(path, place.id, null)
            } catch (trouble: Trouble) {
                // 那一处这会儿够不着，或者名字是藏着的，就单独打开。
                if (trouble.code == Trouble.Code.Unreadable || trouble.code == Trouble.Code.TooLarge) throw trouble
            }
        }
        val lone = sites.lones.open(address)
        // 打得开才记下来，重新打开应用以后还找得到它。
        return open(lone.id, isQuiet = true).also { sites.marks.visit(lone.id, null, address, lone.name) }
    }

    private suspend fun open(lone: Lone, encoding: TextCodec.Encoding?): OpenedDoc = lone.folder.run {
        val data = readable(lone.name, it)
        val read = read(data, lone.name, lone.id, encoding)
        lone.version = Digest.version(data)
        OpenedDoc(lone.card(read.text), read.text, lone.version, coding = read.coding)
    }

    private fun visit(card: DocCard) {
        if (card.isLoose) return sites.marks.lone(card.id)?.let { sites.marks.visit(it.id, null, it.path, it.name) } ?: Unit
        records.catalog.open(card.id)
        sites.marks.visit(card.id, card.place, card.path, card.stem)
    }

    /** 照人指定的读，没有就照上次指定的，再没有就自己认。 */
    private fun read(data: ByteArray, path: String, id: DocID, encoding: TextCodec.Encoding?): Coding.Read =
        if (encoding != null) Coding.readAs(encoding, data, path) else Coding.readHinted(codings[id], data, path)

    // 底稿

    suspend fun rescue(one: Rescue) {
        // 边写边留的，名单上早就有它了，不用回回都让界面重取一遍。
        if (sites.rescues.keep(one)) sites.hub.docsChanged(one.place)
    }

    suspend fun forgetRescue(id: DocID, last: Instant = Instant.MAX) {
        sites.rescues.drop(id, last)?.let { sites.hub.docsChanged(it.place) }
    }

    /** 照原来的名字另写一篇。没说放在哪里，就挨个试能写的来源，有的可能这会儿够不着。 */
    suspend fun rebuild(one: Rescue, place: PlaceID?): DocCard {
        var why = Trouble(Trouble.Code.ReadOnly, "没有能写的来源，先添加一个文件夹")
        for (goal in if (place == null) sites.places.filter { !it.isReadOnly }.map { it.id } else listOf(place)) {
            val card = try {
                // 盘拔了的，写进去也只是凭空多出一个文件夹。
                sites.writable(goal).run { it.peek() }
                // 配置、日志这些还是原来那种文件。
                if (Paths.isDoc(one.path)) create(goal, "", Paths.stem(one.path), one.text) else shown(id(attach(utf8(one.text), Paths.name(one.path), "", goal), goal))
            } catch (trouble: Trouble) {
                why = trouble
                continue
            }
            forgetRescue(one.id, one.date)
            return card
        }
        throw why
    }

    /** 不管为什么打不开，都先让人拿到自己写的字。书架上的那一份可能旧了，照最后留下的写。 */
    suspend fun resume(one: Rescue): OpenedDoc = try {
        open(one.id)
    } catch (_: Trouble) {
        open(rebuild(sites.rescues.find(one.id) ?: one, null).id)
    }

    /** `isQuiet` 是不算“最近打开过”，换掉正开着的那一份时用。 */
    suspend fun open(id: DocID, isQuiet: Boolean = false): OpenedDoc {
        val opened = fetch(id, null)
        if (!isQuiet) visit(opened.card)
        val rescue = sites.rescues.find(id)
        if (rescue?.text != opened.text) return opened.copy(rescue = rescue)
        // 其实写进去了，或者别处已经有了。
        forgetRescue(id, rescue.date)
        return opened
    }

    /** 用别的编码重新读。这次打开应用期间都照它读。 */
    suspend fun reopen(id: DocID, encoding: TextCodec.Encoding): OpenedDoc {
        val opened = fetch(id, encoding).copy(rescue = sites.rescues.find(id))
        codings[id] = encoding
        return opened
    }

    private suspend fun fetch(id: DocID, encoding: TextCodec.Encoding?): OpenedDoc {
        sites.lones.find(id)?.let { return open(it, encoding) }
        val known = records.catalog.known(id) ?: throw gone()
        val folder = sites.folder(known.place)
        return try {
            open(known, folder, encoding)
        } catch (trouble: Trouble) {
            if (trouble.code != Trouble.Code.NotFound) throw trouble
            // 也许刚在别处改了名，也许整个文件夹改了名。
            sites.keeper.survey(known.place)
            val now = records.catalog.known(id)?.takeIf { !it.isGone } ?: throw gone()
            if (now.path == known.path && sites.folder(known.place) === folder) throw gone()
            open(now, sites.folder(known.place), encoding)
        }
    }

    private suspend fun open(known: Catalog.Known, folder: Folder, encoding: TextCodec.Encoding?): OpenedDoc {
        checkHere(known.path, known.place)
        return folder.run {
            val data = readable(known.path, folder)
            val version = Digest.version(data)
            val read = read(data, known.path, known.id, encoding)
            if (version != known.hash) {
                records.note(known.path, data, known.place, known.id, folder)
                if (Paths.isDoc(known.path)) sites.hub.docsChanged(known.place)
                // 别的窗口也许正开着它。
                if (known.hash.isNotEmpty()) sites.hub.tell(LibraryEvent.Incoming(known.id))
            }
            OpenedDoc(shown(known.id), read.text, version, coding = read.coding)
        }
    }

    private fun readable(path: String, folder: Folder): ByteArray {
        checkSize(folder.item(path)?.size ?: 0)
        return try {
            folder.read(path)
        } catch (trouble: Trouble) {
            throw if (trouble.code == Trouble.Code.TooLarge) Trouble(Trouble.Code.TooLarge, TOO_LARGE, trouble) else trouble
        }
    }

    /** 要存的一份。[version] 是从哪一版改来的，[coding] 是人选的，[reading] 是人指定过照什么编码读。 */
    private class Saving(val text: String, val version: String, val coding: Coding?, val reading: TextCodec.Encoding?) {
        /** 原来那份已经没有了的时候写成什么。 */
        fun fresh(): ByteArray = coding?.data(text) ?: utf8(text)

        /** 原来是什么编码还写成什么编码。没有指定、又有字写不进去的，改用 UTF-8。 */
        fun over(old: ByteArray, path: String): ByteArray {
            if (coding != null) return coding.data(text)
            return try {
                TextCodec.encode(text, Coding.readHinted(reading, old, path).coding.encoding)
            } catch (_: TextCodec.Failure) {
                utf8(text)
            } catch (_: Trouble) {
                utf8(text)
            }
        }
    }

    /**
     * `version` 是打开或上次存完时的那一版，磁盘上已经不是它就不写。
     *
     * `coding` 平常不用给，原来是什么编码还是什么编码；人选了别的才给，换行也照它统一。有字存不进去就报 `Unencodable`，一个字也不写。
     */
    suspend fun save(id: DocID, text: String, version: String, coding: Coding? = null): SaveResult {
        val done = put(id, Saving(text, version, coding, codings[id]))
        if (done is SaveResult.Written && coding != null) codings[id] = coding.encoding
        return done
    }

    private suspend fun put(id: DocID, job: Saving): SaveResult {
        val lone = sites.lones.find(id)
        if (lone != null) {
            val done = lone.folder.run { write(job, id, lone.name, it) { data -> lone.version = Digest.version(data) } }
            return done ?: throw Trouble(Trouble.Code.NotFound, "“${lone.name}”不在了")
        }
        var known = records.catalog.known(id) ?: throw gone()
        val folder = sites.writable(known.place)
        if (id in sites.binned) {
            // 刚被扔掉，手上还有几个字没存：跟着放进回收站。
            return folder.run { bin -> job.fresh().let { bin.trash(it, known.path); SaveResult.Written(Digest.version(it)) } }
        }
        var done = folder.run { write(job, known, it) }
        if (done == null) {
            // 文件不见了。看看是不是改了名，真没了就照原来的位置重新写一份，字不能丢。
            sites.keeper.survey(known.place)
            known = records.catalog.known(id) ?: known
            done = sites.writable(known.place).run { again ->
                (if (known.isGone) null else write(job, known, again)) ?: job.fresh().let { data ->
                    records.note(again.add(data, known.path), data, known.place, id, again)
                    SaveResult.Written(Digest.version(data))
                }
            }
        }
        if (done is SaveResult.Written) wrote(known.place)
        return done
    }

    private fun write(job: Saving, known: Catalog.Known, folder: Folder): SaveResult? =
        write(job, known.id, known.path, folder) { records.note(known.path, it, known.place, known.id, folder) }

    /** 文件不见了时返回空的。`noted` 是写好以后记账。 */
    private fun write(job: Saving, id: DocID, path: String, folder: Folder, noted: (ByteArray) -> Unit): SaveResult? {
        if (folder.item(path) == null) return null
        fun changed(now: ByteArray) = SaveResult.ChangedOnDisk(Coding.readHinted(job.reading, now, path).text, Digest.version(now))
        // 刚看过还在，这会儿也可能被别的程序拿走了。
        val old = folder.calmly(path) ?: return null
        if (Digest.version(old) != job.version) return changed(old)
        val data = job.over(old, path)
        if (data.contentEquals(old)) return SaveResult.Written(job.version)
        records.keep(old, id)
        try {
            folder.write(data, path, job.version)
        } catch (error: Folder.Changed) {
            return error.now?.let(::changed)
        }
        try {
            noted(data)
        } catch (trouble: Trouble) {
            // 字已经写好了，记账前被搬走的，下次盘点认得出来，不能说成没存上。
            if (trouble.code != Trouble.Code.NotFound) throw trouble
        }
        return SaveResult.Written(Digest.version(data))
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
                    records.forget(row.path, row.place)
                } catch (_: Folder.Changed) {
                }
            }
            sites.dropped(listOf(row.path), row.place)
            return wrote(row.place)
        }
        val name = Paths.clean(Reading.opener(text) ?: return).ifEmpty { return }
        val path = Paths.join(Paths.folder(row.path), "$name.${Paths.ext(row.path)}")
        for (goal in Paths.numbered(path).take(99)) {
            try {
                Moving(sites).run(id, goal)
                return
            } catch (trouble: Trouble) {
                if (trouble.code != Trouble.Code.Exists) throw trouble
            }
        }
    }

    // 回收站和历史

    /** 进这个来源的回收站，能还原。 */
    suspend fun trash(id: DocID) {
        val known = records.catalog.known(id)?.takeIf { !it.isGone } ?: throw gone()
        trash(known.path, id, known.place)
    }

    /** 任何一个文件都行，不只文档。 */
    suspend fun trash(path: String, place: PlaceID) = trash(Paths.check(path), records.catalog.id(path, place), place)

    private suspend fun trash(path: String, id: DocID?, place: PlaceID) {
        val folder = sites.writable(place)
        // 没取下来的先取：回收站里要真的有它，才找得回来。取不来的就不删。
        sites.keeper.fetch(listOf(path), place) {}
        sites.allow(path, place)
        id?.let(sites.binned::add)
        try {
            folder.run {
                if (id == null && it.item(path) == null) throw Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”不在了")
                it.trash(path)
                records.forget(path, place)
            }
        } catch (error: Exception) {
            id?.let(sites.binned::remove)
            throw error
        }
        sites.dropped(listOf(path), place)
        wrote(place)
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
            records.note(goal, if (Paths.isDoc(goal)) folder.read(goal) else ByteArray(0), place, null, folder).id ?: records.catalog.id(goal, place)
        }
        id?.let(sites.binned::remove)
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
            records.forget(row.path, row.place)
            records.note(original.path, new, row.place, original.id, folder)
        }
        sites.dropped(listOf(row.path), row.place)
        sites.hub.tell(LibraryEvent.Incoming(original.id))
        wrote(row.place)
    }

    // 附件

    /** 放进去，返回在来源里的位置。名字撞了自动加编号。 */
    suspend fun attach(data: ByteArray, name: String, folder: String, place: PlaceID): String {
        if (sites.lones.find(place) != null) throw Trouble(Trouble.Code.NoPermission, "图片没有地方放：先把这个文件所在的文件夹添加进来")
        val goal = Paths.check(Paths.join(folder, Paths.clean(name).ifEmpty { "附件" }))
        val path = sites.writable(place).run { files -> files.add(data, goal).also { records.note(it, data, place, null, files) } }
        wrote(place)
        return path
    }

    suspend fun write(data: ByteArray, path: String, place: PlaceID) {
        Paths.check(path)
        checkHere(path, place)
        val isNew = sites.writable(place).run { files ->
            val old = files.overwrite(data, path)
            if (old != null) records.keep(old, path, place)
            records.note(path, data, place, records.catalog.id(path, place), files)
            old == null
        }
        // 一笔一笔地重画同一张图，列表没有变。
        if (isNew || Paths.isDoc(path)) wrote(place) else sites.keeper.syncSoon(place)
    }

    suspend fun read(path: String, place: PlaceID): ByteArray {
        val checked = Paths.check(path)
        checkHere(checked, place)
        return sites.folder(place).run { it.read(checked) }
    }

    /** 再来一份，放在旁边，名字往后编号。返回放在了哪里。 */
    suspend fun duplicate(path: String, place: PlaceID): String {
        Paths.check(path)
        sites.keeper.fetch(listOf(path), place) {}
        val copy = sites.writable(place).run { folder ->
            val data = folder.read(path)
            folder.add(data, path).also { records.note(it, data, place, null, folder) }
        }
        wrote(place)
        return copy
    }

    /** 列表变了，也该同步出去了。 */
    fun wrote(place: PlaceID) {
        sites.hub.docsChanged(place)
        sites.keeper.syncSoon(place)
    }

    companion object {
        fun gone() = Trouble(Trouble.Code.NotFound, "这一篇不在了，可能在别处被删掉或挪走了")

        private const val TOO_LARGE = "这个文件太大，用别的软件打开"

        /** 一个文字文件读进来，字节、文字、排版各要一份。装不下的不硬读，读了会把应用撑垮。 */
        private val most = minOf(History.MOST.toLong(), Runtime.getRuntime().maxMemory() / 10)

        fun isTooLarge(size: Long): Boolean = size > most

        fun checkSize(size: Long) {
            if (isTooLarge(size)) throw Trouble(Trouble.Code.TooLarge, TOO_LARGE)
        }

        private fun utf8(text: String): ByteArray = TextCodec.encode(text, TextCodec.Encoding.UTF8)
    }
}
