package com.welape.markio.library

import java.io.File
import java.util.UUID

/** 连着哪些来源。 */
internal class Roster(private val home: File, private val files: File, private val trees: Trees) : AutoCloseable {
    data class Entry(
        val place: Place,
        /** 应用自己建的，在 `files` 下面叫什么。只记名字：应用重装、搬家，前面那一截都会变。 */
        val name: String? = null,
    )

    private val db = Database.precious(File(home, "places.sqlite"), layout = 1, schema = listOf(SCHEMA))
    var entries: List<Entry> = emptyList()
        private set

    /** 断开了的。文件还在原处，再连上时接着用，没同步出去的字也就回来了。 */
    var left: List<Entry> = emptyList()
        private set

    /** 远端来源在这台设备上的那一份，按编号放在这下面。 */
    private val copies = File(home, "Files")

    init {
        if (db.rows("PRAGMA table_info(places)") { it.text(1) }.none { it == "habits" }) {
            db.run("ALTER TABLE places ADD COLUMN habits TEXT")
        }
        val all = db.rows("SELECT id, name, kind, address, account, region, bucket, prefix, readonly, folder, isleft, habits FROM places ORDER BY at") { row ->
            val origin = when (row.text(2)) {
                "folder" -> Place.Origin.Folder(row.text(3))
                "webdav" -> Place.Origin.WebDAV(row.text(3), row.text(4))
                "s3" -> Place.Origin.S3(row.text(3), row.text(5), row.text(6), row.text(7), row.text(4))
                "git" -> row.text(6).split('\n').let { Place.Origin.Git(row.text(3), row.text(5), row.text(7), row.text(4), it[0], it.getOrElse(1) { "" }) }
                "onedrive" -> Place.Origin.OneDrive(row.text(3), row.text(7), row.text(5) == "cn")
                "dropbox" -> Place.Origin.Dropbox(row.text(7), row.text(4))
                "baidu" -> Place.Origin.Baidu(row.text(7), row.text(4))
                "alipan" -> Place.Origin.Alipan(row.text(3), row.text(7), row.text(6))
                "peer" -> Place.Origin.Peer(row.text(3), row.text(4), row.text(5))
                else -> Place.Origin.Own
            }
            val habits = Habits.fromJson(row.maybe(11)).let {
                if (origin.isAlwaysReadOnly && it.direction != Direction.Receive) it.copy(direction = Direction.Receive) else it
            }
            val readOnly = origin.isAlwaysReadOnly || row.int(8) == 1
            row.id(0)?.let { Entry(Place(it, row.text(1), origin, readOnly, habits), row.maybe(9)) to (row.int(10) == 1) }
        }.filterNotNull()
        entries = all.filter { !it.second }.map { it.first }
        left = all.filter { it.second }.map { it.first }
        if (all.isEmpty()) recover()
    }

    override fun close() = db.close()

    /** 名单没了，写过的东西还在：把剩下的文件夹都找回来。 */
    private fun recover() {
        val copies = names(copies).mapNotNull(::uuid).map { Entry(Place(it, "找回来的资料", Place.Origin.Own)) }
        val seen = copies.mapTo(HashSet()) { it.place.id }
        // 没有编号的是用户自己的文件夹，不去碰它。整个复制过一份的会有两个一样的编号，只认一个。
        val own = names(files).mapNotNull { name -> mark(File(files, name))?.takeIf(seen::add)?.let { Entry(Place(it, name, Place.Origin.Own), name) } }
        if (own.size + copies.size > 0) save(own + copies, emptyList())
    }

    fun add(entry: Entry) = save(entries + entry, left.filter { it.place.id != entry.place.id })

    fun change(entry: Entry) = save(entries.map { if (it.place.id == entry.place.id) entry else it }, left)

    fun drop(place: PlaceID) = save(entries.filter { it.place.id != place }, left + entries.filter { it.place.id == place })

    private fun save(entries: List<Entry>, left: List<Entry>) {
        db.transaction {
            db.run("DELETE FROM places")
            (entries.map { it to false } + left.map { it to true }).forEachIndexed { at, (entry, isLeft) ->
                val place = entry.place
                val cells: List<String?> = when (val origin = place.origin) {
                    Place.Origin.Own -> listOf("own", null, null, null, null, null)
                    is Place.Origin.Folder -> listOf("folder", origin.tree, null, null, null, null)
                    is Place.Origin.WebDAV -> listOf("webdav", origin.address, origin.user, null, null, null)
                    is Place.Origin.S3 -> listOf("s3", origin.endpoint, origin.keyID, origin.region, origin.bucket, origin.prefix)
                    // 表里没有名字和邮箱的地方，两行写在一格里。
                    is Place.Origin.Git -> listOf("git", origin.address, origin.user, origin.branch, "${origin.author}\n${origin.mail}", origin.path)
                    is Place.Origin.OneDrive -> listOf("onedrive", origin.id, null, if (origin.isChina) "cn" else "", null, origin.path)
                    is Place.Origin.Dropbox -> listOf("dropbox", null, origin.account, null, null, origin.path)
                    is Place.Origin.Baidu -> listOf("baidu", null, origin.account, null, null, origin.path)
                    is Place.Origin.Alipan -> listOf("alipan", origin.id, null, null, origin.drive, origin.path)
                    is Place.Origin.Peer -> listOf("peer", origin.address, origin.spki, origin.device, null, null)
                }
                val habitsJson = place.habits.toJson().ifEmpty { null }
                db.run("INSERT INTO places VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)", at, place.id, place.name, *cells.toTypedArray(), place.isReadOnly, entry.name, isLeft, habitsJson)
            }
        }
        this.entries = entries
        this.left = left
    }

    // 文件夹在哪里

    /** 应用自己建的那个文件夹被改过名的，记下新名字。 */
    fun folder(entry: Entry, reserved: (String) -> Boolean = { false }): Folder {
        val id = entry.place.id
        if (entry.place.origin is Place.Origin.Folder) return Folder(trees.open(entry.place.origin.tree), Spare(DiskTree(File(home, "写到一半/$id").toPath())), reserved = reserved)
        if (entry.name == null) return Folder(DiskTree(File(copies, "$id").also { it.mkdirs() }.toPath()), reserved = reserved)
        val now = settle(entry.name, id)
        if (now != entry.name) change(entry.copy(name = now))
        return Folder(DiskTree(File(files, now).toPath()), reserved = reserved)
    }

    /** 自己建的那个文件夹现在叫什么，没有就建一个。 */
    private fun settle(name: String, id: UUID): String {
        if (mark(File(files, name)) == id) return name
        names(files).firstOrNull { mark(File(files, it)) == id }?.let { return it }
        files.mkdirs()
        for (step in 1..MOST) {
            val fresh = if (step == 1) name else "$name $step"
            val folder = File(files, fresh)
            if (folder.exists() || !folder.mkdir()) continue
            Folder(DiskTree(folder.toPath())).overwrite("$id".toByteArray(), MARK)
            return fresh
        }
        throw Trouble(Trouble.Code.NoPermission, "建不了“$name”这个文件夹")
    }

    private fun names(folder: File): List<String> = folder.list().orEmpty().filter { !it.startsWith(".") }.sorted()

    /** 应用自己建的文件夹里放着它的编号。用户给它改了名，也还认得是哪一处。 */
    private fun mark(folder: File): UUID? = File(folder, MARK).takeIf { it.isFile }?.let { uuid(it.readText()) }

    /** 搬走以后，旧的那份还在哪里。 */
    fun leftover(id: UUID): File? = File(copies, "$id").takeIf { it.isDirectory } ?: names(files).map { File(files, it) }.firstOrNull { mark(it) == id }

    companion object {
        const val MARK = ".markio/编号"
        private const val MOST = 1000
        private const val SCHEMA = "CREATE TABLE places (at INTEGER, id TEXT PRIMARY KEY, name TEXT, kind TEXT, address TEXT, account TEXT, region TEXT, bucket TEXT, " +
            "prefix TEXT, readonly INTEGER, folder TEXT, isleft INTEGER, habits TEXT)"
    }
}
