package com.welape.markio.library

import com.welape.markio.text.FrontMatter
import com.welape.markio.text.Links
import com.welape.markio.text.byCode
import com.welape.markio.text.canon
import java.io.File
import java.nio.ByteBuffer
import java.time.Instant
import java.util.UUID
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/**
 * 有哪些文档，各自叫什么、在哪里。
 *
 * 都放在内存里，另存一份在盘上，下次打开不用重读每个文件。存不进去不算错：下次多读几个文件就补回来了。
 * 按位置查的名单，键都过了 `canon()`。
 */
internal class Catalog(file: File) : AutoCloseable {
    data class Row(
        val id: DocID,
        val place: PlaceID,
        val path: String,
        /** 文件的大小和时间，没变就不用重读。空的是内容还没下载到这台设备上。 */
        val stamp: String = "",
        val hash: String = "",
        val title: String? = null,
        val excerpt: String = "",
        val words: Int = 0,
        val aliases: List<String> = emptyList(),
        val modified: Instant = Instant.now(),
        val opened: Instant? = null,
        /** 什么时候不见的。留着这一行，回来的时候还认得是同一篇。 */
        val gone: Instant? = null,
        val order: Int? = null,
        val isPinned: Boolean = false,
        val color: DocColor? = null,
        val props: Map<String, FrontMatter.Value> = emptyMap(),
    ) {
        /** 索引里的那一份是不是这个样子。 */
        val state: String get() = "$hash $path"
    }

    /** 有编号的一个：文档，或者打开过的文字文件。[isGone] 是不见了，还在等它回来。 */
    class Known(val id: DocID, val place: PlaceID, val path: String, val hash: String, val isGone: Boolean)

    /** 打开过的、不是文档的文字文件。编号由位置算出来，记下来是为了改名以后还是它。 */
    data class Paper(
        val id: DocID,
        val place: PlaceID,
        val path: String,
        val stamp: String = "",
        /** 上次看的时候是哪一版。只在内存里，重新打开应用以后要再读一次才知道。 */
        val hash: String = "",
    )

    /** 在盘上看到的一篇。没下载的没有内容。 */
    class Seen(val item: Folder.Item, val reading: Reading? = null)

    /** 真的记下的一篇。`isIncoming` 是在别处改过内容。 */
    class Taken(val row: Row, val reading: Reading?, val isIncoming: Boolean)

    private data class Spot(val place: PlaceID, val name: String)

    /** 上次看磁盘是什么样，和里面的依赖和产物。没变就不用再算一遍。 */
    private class Seeing(val listing: Folder.Listing, val aside: Set<String>)

    private val db = Database.precious(file, layout = CURRENT_LAYOUT, schema = listOf(SCHEMA), migrate = ::migrate).also {
        it.run("CREATE TABLE IF NOT EXISTS papers (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT)")
    }
    private val lock = ReentrantLock()
    private var isLoaded = false
    private val rows = HashMap<DocID, Row>()
    private val paths = HashMap<PlaceID, HashMap<String, DocID>>()

    /** 不见了的，按原来的位置和内容找。 */
    private val lostPaths = HashMap<Spot, DocID>()
    private val lostHashes = HashMap<Spot, DocID>()

    /** 冲突副本，和它原来那一篇的位置。 */
    private val copies = HashMap<DocID, String>()
    private val papers = HashMap<DocID, Paper>()
    private val paperSpots = HashMap<Spot, DocID>()
    private val files = HashMap<PlaceID, Files>()
    private val seeings = HashMap<PlaceID, Seeing>()

    /** 正看着磁盘的这会儿，应用自己动过什么。 */
    private val steps = HashMap<PlaceID, ArrayList<(Files) -> Unit>>()
    private val names = HashMap<PlaceID, Links.Catalog>()
    private var sorted: List<DocCard>? = null

    override fun close() = db.close()

    /** 第一次用到才读，打开应用时不等它。 */
    private inline fun <T> use(work: () -> T): T = lock.withLock {
        if (!isLoaded) load()
        work()
    }

    private fun load() {
        isLoaded = true
        val (known, all) = try {
            db.rows("SELECT id, place, path, stamp FROM papers") { row -> Paper(row.id(0) ?: return@rows null, row.id(1) ?: return@rows null, row.text(2), row.text(3)) } to
                db.rows("SELECT $COLUMNS FROM docs") { row ->
                    Row(
                        row.id(0) ?: return@rows null, row.id(1) ?: return@rows null, row.text(2), row.text(3), row.text(4), row.maybe(5), row.text(6), row.int(7),
                        row.text(8).split('\n').filter { it.isNotEmpty() }, row.date(9) ?: Instant.EPOCH, row.date(10), row.date(11),
                        order = if (row.isNull(12)) null else row.int(12),
                        isPinned = row.int(13) != 0,
                        color = DocColor.fromTag(row.maybe(14)),
                        props = PropsCodec.decode(row.text(15)),
                    )
                }
        } catch (_: Database.Failure) {
            return
        }
        known.filterNotNull().forEach(::insert)
        val oldest = Instant.now().minusSeconds(PATIENCE)
        for (row in all.filterNotNull()) {
            if (row.gone != null && row.gone < oldest) passing { db.run("DELETE FROM docs WHERE id = ?", row.id) } else insert(row)
        }
    }

    // 取

    fun row(id: DocID): Row? = last(id)?.takeIf { it.gone == null }

    /** 不见了的也算，还在等它回来。 */
    fun last(id: DocID): Row? = use { rows[id] }

    fun row(path: String, place: PlaceID): Row? = use { at(path, place) }

    fun known(id: DocID): Known? = use {
        papers[id]?.let { Known(id, it.place, it.path, it.hash, isGone = false) } ?: rows[id]?.let { Known(id, it.place, it.path, it.hash, it.gone != null) }
    }

    private fun at(path: String, place: PlaceID): Row? = paths[place]?.get(path.canon())?.let { rows[it] }

    fun rows(place: PlaceID): Map<String, Row> = use { paths[place].orEmpty().mapValues { rows.getValue(it.value) } }

    fun card(id: DocID): DocCard? = use { row(id)?.let(::card) }

    /** 最近改的在前。 */
    fun cards(): List<DocCard> = use {
        sorted ?: paths.values.flatMap { it.values }.map { card(rows.getValue(it)) }
            .sortedWith(compareByDescending<DocCard> { it.modified }.thenBy(byCode) { it.path })
            .also { sorted = it }
    }

    private fun card(row: Row) = DocCard(
        row.id, row.place, row.path, row.title ?: Paths.stem(row.path), row.excerpt, row.modified, row.opened, row.words,
        copies[row.id]?.let { paths[row.place]?.get(it) },
        order = row.order, isPinned = row.isPinned, color = row.color, props = row.props,
    )

    /** 找链接用的名单：文档、附件和别名都在里面。拿去只查不改。 */
    fun links(place: PlaceID): Links.Catalog = use {
        names.getOrPut(place) {
            val docs = paths[place].orEmpty().values.map { rows.getValue(it) }
            val others = files[place]?.all().orEmpty().filter { !it.isFolder && it.kind != FileNode.Kind.DOC && !it.isAside }
            val out = Links.Catalog(docs.map { it.path } + others.map { it.path })
            for (doc in docs) for (alias in doc.aliases) out.addAlias(alias, doc.path)
            out
        }
    }

    // 记

    /**
     * 看过一遍磁盘以后记下来。`known` 是看之前的样子：这期间又变过的不动，那是更新的。
     *
     * `missing` 是没看到的那些，按内容分好，内容一样的就是它改了名。
     */
    fun record(seen: List<Seen>, place: PlaceID, known: Map<String, Row>, missing: Map<String, MutableList<Row>>): List<Taken> = use {
        val out = ArrayList<Taken>()
        for (one in seen) {
            val hash = one.reading?.hash.orEmpty()
            val now = at(one.item.path, place)
            val before = known[one.item.path.canon()]
            if (now?.stamp != before?.stamp || now?.id != before?.id) continue
            var old = now
            if (old == null && one.item.size > 0) {
                val match = missing[hash]?.removeLastOrNull()
                // 这期间在应用里动过的，已经不是没看到的那一篇了。
                old = match?.let { rows[it.id] }?.takeIf { it.gone == null && it.path == match.path && it.stamp == match.stamp }
            }
            val row = put(one, place, old)
            out.add(Taken(row, one.reading, now != null && now.hash.isNotEmpty() && hash.isNotEmpty() && now.hash != hash))
        }
        store(out.map { it.row })
        out
    }

    /** 应用自己刚写好的一篇。 */
    fun note(item: Folder.Item, reading: Reading, place: PlaceID, id: DocID? = null): Row = use {
        val known = id?.let { rows[it] } ?: at(item.path, place)
        if (id != null) forgetPaper(id)
        put(Seen(item, reading), place, known ?: id?.let { Row(it, place, item.path) }).also { store(listOf(it)) }
    }

    fun rename(id: DocID, item: Folder.Item): Unit = use {
        val paper = papers[id]
        if (paper != null) {
            drop(paper.path, paper.place)
            put(item, paper.place)
            return keep(paper.copy(path = item.path, stamp = item.stamp))
        }
        val row = rows[id]?.copy(path = item.path, stamp = item.stamp, gone = null) ?: return
        insert(row)
        store(listOf(row))
    }

    /** 一个文件挪过去了，有没有编号都行。 */
    fun rename(old: String, item: Folder.Item, place: PlaceID): Unit = use {
        val id = id(old, place)
        if (id != null) return rename(id, item)
        drop(old, place)
        put(item, place)
    }

    /** 整个文件夹挪过去了。`there` 是挪完以后里面有什么。 */
    fun renameFolder(old: String, new: String, there: Folder.Listing, place: PlaceID): Unit = use {
        val items = there.items.associateBy { it.path }
        val all = shelf(place).all(old)
        put(FileNode(new, FileNode.Kind.FOLDER), place)
        // 文件夹先放好，里面空着的才不会漏。
        for (node in all.sortedBy { !it.isFolder }) put(node.copy(path = Links.moved(node.path, old, new)), place)
        for ((id, path) in paths[place].orEmpty().values.map { it to rows.getValue(it).path } + papers.values.filter { it.place == place }.map { it.id to it.path }) {
            val goal = Links.moved(path, old, new)
            if (goal != path) items[goal]?.let { rename(id, it) }
        }
        drop(old, place)
    }

    /** 不在了。`known` 给了的，这期间又变过的不算。 */
    fun lose(ids: Collection<DocID>, known: Map<DocID, Row> = emptyMap()) = use {
        val lost = ids.mapNotNull { id ->
            val row = rows[id]?.takeIf { it.gone == null } ?: return@mapNotNull null
            val before = known[id]
            if (before != null && (before.path != row.path || before.stamp != row.stamp)) null else row.copy(gone = Instant.now())
        }
        lost.forEach(::insert)
        store(lost)
    }

    fun open(id: DocID, date: Instant = Instant.now()): Unit = use {
        val row = row(id)?.copy(opened = date) ?: return
        rows[id] = row
        sorted = null
        store(listOf(row))
    }

    /** 断开了一处。行还留着，再连上时认得。 */
    fun close(place: PlaceID) = use {
        lose(paths[place].orEmpty().values.toList())
        paths.remove(place)
        files.remove(place)
        names.remove(place)
        seeings.remove(place)
        steps.remove(place)
    }

    // 文件树

    fun tree(place: PlaceID): FileTree = use { shelf(place).tree(place) }

    /** 刚打开应用、还没看完磁盘时，拿刚列出来的摆一份，不记下来。 */
    fun tree(listing: Folder.Listing, place: PlaceID): FileTree {
        val aside = Skipped.aside(listing.items.map { it.path })
        return use { lay(listing, aside, place).tree(place) }
    }

    /** 要去看磁盘了。从这时起应用自己动过的，都以应用的为准：看到的可能是动之前的样子。 */
    fun look(place: PlaceID) = use { steps[place] = ArrayList() }

    /** 看过一遍磁盘。[aside] 是里面的依赖和产物，[isNew] 是有没有哪里和上次不一样。 */
    class Settled(val aside: Set<String>, val isNew: Boolean)

    fun settle(listing: Folder.Listing, place: PlaceID): Settled {
        use {
            val last = seeings[place]
            if (last != null && steps[place]?.isEmpty() == true && files[place]?.isWhole == true && last.listing.isSame(listing)) {
                steps.remove(place)
                return Settled(last.aside, isNew = false)
            }
        }
        val aside = Skipped.aside(listing.items.map { it.path })
        return use {
            val new = lay(listing, aside, place)
            steps.remove(place)?.forEach { it(new) }
            names.remove(place)
            seeings[place] = Seeing(listing, aside)
            val isNew = files.getOrPut(place, ::Files).replace(new)
            follow(listing, place)
            Settled(aside, isNew)
        }
    }

    private fun lay(listing: Folder.Listing, aside: Set<String>, place: PlaceID): Files {
        val new = Files()
        new.isWhole = true
        for (path in listing.folders) new.put(FileNode(path, FileNode.Kind.FOLDER))
        // 没列成的文件夹，还照上次记得的摆。
        for (path in listing.unseen) shelf(place).all(path).forEach(new::put)
        val known = paths[place].orEmpty()
        val seen = HashSet<String>()
        for (item in listing.items) {
            // 两个名字只差重音字母拼法的，只认前一个。
            if (!seen.add(item.path.canon())) continue
            val node = FileNode(item).copy(isAside = item.path in aside)
            val row = if (node.kind == FileNode.Kind.DOC && !node.isAside) known[item.path.canon()]?.let(rows::getValue) else null
            // 书架上记的日子是真写过它的那天，树里也照它。
            new.put(if (row == null) node else node.copy(doc = row.id, modified = if (row.stamp == item.stamp) row.modified else item.modified))
        }
        return new
    }

    /** 一个文件夹下面的全部文件，依赖和产物也算。 */
    fun files(folder: String, place: PlaceID): List<String> = use { shelf(place).all(folder).filter { !it.isFolder }.map { it.path } }

    /** 看过磁盘，确实没有。 */
    fun isMissing(path: String, place: PlaceID): Boolean = use { files[place]?.let { it.isWhole && it.node(path) == null } ?: false }

    fun node(path: String, place: PlaceID): FileNode? = use { shelf(place).node(path) }

    /** 刚放进来、刚改过的一个，文档以外的。 */
    fun put(item: Folder.Item, place: PlaceID) = use { put(FileNode(item).copy(isAside = shelf(place).node(item.path)?.isAside ?: false), place) }

    fun putFolder(path: String, place: PlaceID) = use { put(FileNode(path, FileNode.Kind.FOLDER), place) }

    /** 盘上还没有文件的条目（按需没取下来的附件）在应用里改了名或挪了夹：树上的位置当场跟着搬。 */
    fun shift(old: String, now: String, isFolder: Boolean, place: PlaceID): Unit = use {
        val shelf = shelf(place)
        if (!isFolder) {
            val existing = shelf.node(old) ?: return
            drop(old, place)
            put(existing.copy(path = now), place)
            return
        }
        val all = shelf.all(old)
        put(FileNode(now, FileNode.Kind.FOLDER), place)
        for (node in all.sortedBy { !it.isFolder }) {
            put(node.copy(path = Links.moved(node.path, old, now)), place)
        }
        drop(old, place)
    }

    /** 拿走一个文件，或者整个文件夹。文档另外用 [lose]。 */
    fun drop(path: String, place: PlaceID): Unit = use {
        val shelf = shelf(place)
        if (shelf.node(path) == null) return
        shelf.drop(path)
        steps[place]?.add { it.drop(path) }
        names.remove(place)
    }

    private fun put(node: FileNode, place: PlaceID) {
        val shelf = shelf(place)
        val isNew = shelf.node(node.path) == null
        shelf.put(node)
        steps[place]?.add { it.put(node) }
        if (!isNew || node.isFolder || node.kind == FileNode.Kind.DOC) return
        // 给出去的那一份可能正有人在查，不能动它。
        names[place]?.let { names[place] = it.copy().apply { add(node.path) } }
    }

    /** 还没看过磁盘的，先照记得的文档摆一份。 */
    private fun shelf(place: PlaceID): Files = files.getOrPut(place) { Files().also { new -> for (id in paths[place].orEmpty().values) new.put(node(rows.getValue(id))) } }

    private fun node(row: Row) = FileNode(row.path, FileNode.Kind.DOC, row.stamp.substringBefore('-').toLongOrNull() ?: 0, row.modified, row.id, isAway = row.stamp.isEmpty() && row.hash.isEmpty())

    // 文档以外的文字文件

    fun paper(id: DocID): Paper? = use { papers[id] }

    fun papers(place: PlaceID): List<Paper> = use { papers.values.filter { it.place == place } }

    /** 这个位置上的有没有编号。 */
    fun id(path: String, place: PlaceID): DocID? = use { paths[place]?.get(path.canon()) ?: paperSpots[Spot(place, path.canon())] }

    /** 第一次打开的给它一个编号，以后一直是它。 */
    fun paper(path: String, place: PlaceID): Paper = use {
        paperSpots[Spot(place, path.canon())]?.let { papers[it] } ?: Paper(fresh(path, place), place, path).also(::keep)
    }

    /** 读过、写过一次。`hash` 是那时的内容。 */
    fun note(item: Folder.Item, hash: String, id: DocID): Unit = use {
        val paper = papers[id] ?: return
        keep(paper.copy(path = item.path, stamp = item.stamp, hash = hash))
        put(item, paper.place)
    }

    private fun keep(paper: Paper) {
        insert(paper)
        passing { db.run("INSERT OR REPLACE INTO papers VALUES (?, ?, ?, ?)", paper.id, paper.place, paper.path, paper.stamp) }
    }

    private fun insert(paper: Paper) {
        papers[paper.id]?.let { paperSpots.remove(Spot(it.place, it.path.canon()), it.id) }
        papers[paper.id] = paper
        paperSpots[Spot(paper.place, paper.path.canon())] = paper.id
    }

    private fun forgetPaper(id: DocID) {
        val paper = papers.remove(id) ?: return
        paperSpots.remove(Spot(paper.place, paper.path.canon()), id)
        passing { db.run("DELETE FROM papers WHERE id = ?", id) }
    }

    /** 在别处改了名的：大小、时间和文件编号都没变，那就还是它。说不出文件编号的不猜。 */
    private fun follow(listing: Folder.Listing, place: PlaceID) {
        val lost = papers(place).filter { files[place]?.node(it.path) == null && Folder.lasting(it.stamp) != null }
        if (lost.isEmpty()) return
        val items = listing.items.groupBy { Folder.lasting(it.stamp) }
        for (paper in lost) {
            val found = items[Folder.lasting(paper.stamp)]?.singleOrNull() ?: continue
            if (Spot(place, found.path.canon()) !in paperSpots) rename(paper.id, found)
        }
    }

    // 里面

    private fun put(seen: Seen, place: PlaceID, old: Row?): Row {
        val item = seen.item
        val base = old ?: found(item, seen.reading?.hash.orEmpty(), place) ?: adopted(item.path, place) ?: Row(fresh(item.path, place), place, item.path)
        // 内容没变，只是文件被抄了一份、搬了地方，写它的日子还是原来那天。
        val isSame = old != null && (seen.reading == null || seen.reading.hash == old.hash)
        var row = base.copy(path = item.path, gone = null, modified = if (isSame) base.modified else item.modified)
        seen.reading?.let {
            row = row.copy(
                stamp = item.stamp, hash = it.hash, title = it.title, excerpt = it.excerpt, words = it.words, aliases = it.aliases,
                order = it.order, isPinned = it.isPinned, color = it.color, props = it.props,
            )
        }
        insert(row)
        return row
    }

    /** 以前在这里待过的。先看位置，再看内容。 */
    private fun found(item: Folder.Item, hash: String, place: PlaceID): Row? {
        val id = lostPaths[Spot(place, item.path.canon())] ?: if (item.size > 0) lostHashes[Spot(place, hash)] else null
        return id?.let { rows[it] }
    }

    /** 原来是文字文件，改名成了文档：编号跟着过来，以前的版本才接得上。 */
    private fun adopted(path: String, place: PlaceID): Row? {
        val id = paperSpots[Spot(place, path.canon())] ?: return null
        forgetPaper(id)
        return Row(id, place, path)
    }

    /** 从位置算出来：目录万一没了，重新建的还是同一个，历史也还对得上。 */
    private fun fresh(path: String, place: PlaceID): DocID {
        val bytes = ByteBuffer.wrap(Digest.sha256("$place ${path.canon()}".toByteArray()))
        val id = UUID(bytes.getLong(), bytes.getLong())
        return if (id in rows || id in papers) UUID.randomUUID() else id
    }

    /** 放进内存里的几份名单。 */
    private fun insert(row: Row) {
        val old = rows[row.id]
        if (old != null) {
            val wasHere = paths[old.place]?.remove(old.path.canon(), old.id) == true
            if (wasHere && old.place in files && (row.gone != null || row.path != old.path)) drop(old.path, old.place)
            lostPaths.remove(Spot(old.place, old.path.canon()), old.id)
            lostHashes.remove(Spot(old.place, old.hash), old.id)
        }
        rows[row.id] = row
        sorted = null
        if (row.gone != null) {
            lostPaths[Spot(row.place, row.path.canon())] = row.id
            if (row.hash.isNotEmpty()) lostHashes[Spot(row.place, row.hash)] = row.id
        } else {
            // 这个位置上原来记着别的一篇，它已经被盖掉了。
            paths[row.place]?.get(row.path.canon())?.let { if (it != row.id) lose(listOf(it)) }
            paths.getOrPut(row.place) { HashMap() }[row.path.canon()] = row.id
            files[row.place]?.let { shelf ->
                val seen = shelf.node(row.path)
                // 没下载的、说不清变没变的，大小只有看磁盘时才知道。
                put(if (seen != null && row.stamp.isEmpty()) seen.copy(doc = row.id) else node(row), row.place)
            }
        }
        val original = Paths.clashOriginal(row.path)
        if (original == null) copies.remove(row.id) else copies[row.id] = original.canon()
        if (old?.path != row.path || old.aliases != row.aliases || old.gone != row.gone) names.remove(row.place)
    }

    private fun store(changed: List<Row>) {
        if (changed.isEmpty()) return
        passing {
            db.transaction {
                for (row in changed) {
                    db.run(
                        "INSERT OR REPLACE INTO docs ($COLUMNS) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)", row.id, row.place, row.path, row.stamp,
                        row.hash, row.title, row.excerpt, row.words, row.aliases.joinToString("\n"), row.modified, row.opened, row.gone,
                        row.order, row.isPinned, row.color?.tag, PropsCodec.encode(row.props),
                    )
                }
            }
        }
    }

    internal companion object {
        /** 不见了这么久就不再等它回来。 */
        const val PATIENCE = 90 * 86_400L
        const val CURRENT_LAYOUT = 2
        const val COLUMNS = "id, place, path, stamp, hash, title, excerpt, words, aliases, modified, opened, gone, sort_order, pinned, color, props"
        const val SCHEMA = "CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, " +
            "words INTEGER, aliases TEXT, modified INTEGER, opened INTEGER, gone INTEGER, " +
            "sort_order INTEGER, pinned INTEGER NOT NULL DEFAULT 0, color TEXT, props TEXT NOT NULL DEFAULT '{}')"

        /** 目录库结构升级（可重入：断在升级中间、部分列已加上时也不会报重复列错误）。 */
        fun migrate(db: Database, step: Int) {
            if (step == 2) {
                val existing = db.tableColumns("docs")
                val additions = listOf(
                    "sort_order" to "ALTER TABLE docs ADD COLUMN sort_order INTEGER",
                    "pinned" to "ALTER TABLE docs ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0",
                    "color" to "ALTER TABLE docs ADD COLUMN color TEXT",
                    "props" to "ALTER TABLE docs ADD COLUMN props TEXT NOT NULL DEFAULT '{}'",
                )
                for ((name, ddl) in additions) {
                    if (name !in existing) db.run(ddl)
                }
            }
        }
    }
}
