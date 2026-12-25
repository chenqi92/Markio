package com.welape.markio.library

import com.welape.markio.library.drives.Thing
import com.welape.markio.text.canon
import java.io.File
import java.time.Instant

/** 一处来源的同步记录。边同步边存，断在哪一步都能接着来。这里的位置都过了 `canon()`。 */
internal class Ledger(file: File) : AutoCloseable {
    /** 两边上次说好的一篇。对面的 `version` 那一版就是 `hash` 这份内容，而且本地已经包含它。 */
    data class Base(
        val path: String,
        /** 对面的名字。只有重音字母的拼法可能和 `path` 不同。 */
        val there: String,
        val hash: String,
        val version: RemoteVersion,
    ) {
        /** 对面还是说好的那一版，不用再读。 */
        fun isAt(file: RemoteFile): Boolean = version.isSame(file.version) && version.isSettled && there == file.path
    }

    /** 写过去、还没把握的一次。 */
    data class Sent(
        val path: String,
        /** 写之前对面的内容，新建的没有。 */
        val before: String?,
        val mine: String,
        /** 写好的时候。 */
        val at: Instant,
        /** 对面说写好了。没说的可能写成了，也可能没有。 */
        val isHeard: Boolean = false,
    )

    /** 一次推过去的里面的一样。`version` 空的是删掉；`old` 不空的是从那里改名来的。 */
    class Pushed(val path: String, val there: String, val hash: String, val version: RemoteVersion?, val old: String? = null)

    /** 推过、没听到回音的一次：做成了哪个提交、接着哪一个、里面都有什么。 */
    class Push(val id: String, val since: String?, val at: Instant, val files: List<Pushed>)

    class Hash(val stamp: String, val hash: String)

    internal val db = Database.precious(file, layout = 1, schema = SCHEMA).also { db ->
        // 后来才有的。不改结构的版本号：旧版本的应用照样打得开。合在一个事务里，免得每张表单独落一次盘。
        db.transaction { for (one in LATER) db.run(one) }
    }

    /** 落过几次盘。 */
    val commits: Int get() = db.commits

    override fun close() = db.close()

    /** 几样一起记，要么都记下，要么都没记。 */
    fun together(work: () -> Unit) = db.transaction(work)

    /** 也是一起记，只是不等磁盘。应用被收走了也还在，[settle] 以后才不怕断电。 */
    fun lightly(work: () -> Unit) = db.lightly(work)

    /** 前面轻轻记下的，都落到磁盘上。 */
    fun settle() = setFact("settled", null)

    // 说好的

    /** 换了服务器、桶或账号，以前的记录一条都不能用：拿它去对，会以为文件全被删了。 */
    fun belong(identity: String) {
        if (fact("identity") == identity) return
        db.transaction {
            for (table in listOf("bases", "sent", "texts", "allowed", "leaving", "facts", "trees", "strays", "moves", "heavy", "wanted", "pushes", "things", "laters", "shadows", "passed", "folders")) db.run("DELETE FROM $table")
            setFact("identity", identity)
        }
    }

    fun fact(name: String): String? = db.rows("SELECT value FROM facts WHERE name = ?", name) { it.maybe(0) }.firstOrNull()

    fun setFact(name: String, value: String?) = db.run("INSERT OR REPLACE INTO facts VALUES (?, ?)", name, value)

    fun traits(): RemoteTraits? = fact("traits")?.let(RemoteTraits::read)

    fun setTraits(traits: RemoteTraits?) = setFact("traits", traits?.code)

    fun bases(): Map<String, Base> = db.rows("SELECT path, there, hash, tag, weak, size, modified, settled FROM bases") { row ->
        Base(row.text(0), row.text(1), row.text(2), RemoteVersion(row.maybe(3), row.int(4) != 0, row.long(5), row.date(6), row.int(7) != 0))
    }.associateBy { it.path }

    /** 说好了新的一版。以前写过去没回音的，到这里都有了结果。 */
    fun agree(base: Base, text: ByteArray?, sent: List<Sent> = emptyList()) = db.transaction {
        val path = base.path.canon()
        val version = base.version
        db.run(
            "INSERT OR REPLACE INTO bases VALUES (?, ?, ?, ?, ?, ?, ?, ?)", path, base.there, base.hash, version.tag, version.isWeak, version.size,
            version.modified, version.isSettled,
        )
        keep(text, base.hash)
        for (table in listOf("allowed", "leaving", "sent", "wanted")) db.run("DELETE FROM $table WHERE path = ?", path)
        // 挪过来的到了对面，这一次就算完了。留着的话，以后同一个名字上的另一篇会被当成它。
        db.run("DELETE FROM moves WHERE now = ?", path)
        sent.forEach(::insert)
    }

    fun forget(path: String) = db.transaction {
        for (table in listOf("bases", "sent", "allowed", "leaving", "moves", "wanted", "passed")) db.run("DELETE FROM $table WHERE path = ?", path.canon())
    }

    /** 名字只改了大小写写法的，记录还是原来那一份。 */
    fun respell(all: List<Triple<String, String, String>>) = db.transaction {
        for ((old, now, there) in all) {
            val (oldKey, nowKey) = old.canon() to now.canon()
            db.run("UPDATE OR REPLACE bases SET path = ?, there = ? WHERE path = ?", nowKey, there, oldKey)
            db.run("UPDATE OR REPLACE laters SET path = ?, there = ? WHERE path = ?", nowKey, there, oldKey)
            for (table in listOf("sent", "allowed", "leaving", "moves", "wanted", "shadows", "passed")) {
                db.run("UPDATE OR REPLACE $table SET path = ? WHERE path = ?", nowKey, oldKey)
            }
        }
    }

    // 写过去的

    fun sent(): Map<String, List<Sent>> = db.rows("SELECT path, before, mine, at, heard FROM sent ORDER BY id", map = ::sent).groupBy { it.path }

    fun sent(path: String): List<Sent> = db.rows("SELECT path, before, mine, at, heard FROM sent WHERE path = ? ORDER BY id", path.canon(), map = ::sent)

    private fun sent(row: Database.Row) = Sent(row.text(0), row.maybe(1), row.text(2), row.date(3) ?: Instant.EPOCH, row.int(4) != 0)

    /** 哪几篇还没核实过，过一会儿要再看一眼。 */
    fun waiting(): Set<String> = db.rows("SELECT DISTINCT path FROM sent") { it.text(0) }.toSet()
    fun isWaiting(): Boolean = waiting().isNotEmpty()

    /** 写之前先记下打算写什么。 */
    fun intend(sent: Sent, text: ByteArray?) = db.transaction {
        keep(text, sent.mine)
        withdraw(sent)
        insert(sent)
    }

    /** 对面明说没收。 */
    fun withdraw(sent: Sent) = db.run("DELETE FROM sent WHERE path = ? AND mine = ? AND before IS ? AND heard = 0", sent.path.canon(), sent.mine, sent.before)

    /** 人说了是真删的，写过去的那几次不用再盯着。 */
    fun unsend(path: String) = db.run("DELETE FROM sent WHERE path = ?", path.canon())

    private fun insert(sent: Sent) =
        db.run("INSERT INTO sent (path, before, mine, at, heard) VALUES (?, ?, ?, ?, ?)", sent.path.canon(), sent.before, sent.mine, sent.at, sent.isHeard)

    // 原文

    private fun keep(text: ByteArray?, hash: String) {
        if (text != null && text.size <= History.MOST_MERGED) db.run("INSERT OR IGNORE INTO texts VALUES (?, ?)", hash, text)
    }

    fun text(hash: String): ByteArray? = db.rows("SELECT text FROM texts WHERE hash = ?", hash) { it.data(0) }.firstOrNull()

    /** 没人再用的原文清掉。 */
    fun sweep() = db.run(
        "DELETE FROM texts WHERE hash NOT IN (SELECT hash FROM bases) AND hash NOT IN (SELECT mine FROM sent) " +
            "AND hash NOT IN (SELECT before FROM sent WHERE before IS NOT NULL) AND hash NOT IN (SELECT hash FROM pushes)",
    )

    // 推过、没听到回音的

    /** 送出去之前记下。同一个提交又送一次的，还算原来那一次；返回是不是头一次。 */
    fun push(push: Push): Boolean {
        if (db.rows("SELECT id FROM pushes WHERE id = ? LIMIT 1", push.id) { it.text(0) }.isNotEmpty()) return false
        for (one in push.files) {
            db.run(
                "INSERT INTO pushes VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)", push.id, push.since, push.at, one.path, one.there, one.hash, one.version?.tag, one.version?.size, one.old,
            )
        }
        return true
    }

    fun pushes(): List<Push> = db.rows("SELECT id, since, at, path, there, hash, tag, size, old FROM pushes") { row ->
        val version = row.maybe(6)?.let { RemoteVersion(it, size = row.long(7), isSettled = true) }
        Push(row.text(0), row.maybe(1), row.date(2) ?: Instant.EPOCH, listOf(Pushed(row.text(3), row.text(4), row.text(5), version, row.maybe(8))))
    }.groupBy { it.id }.values.map { all -> all.first().let { Push(it.id, it.since, it.at, all.flatMap { one -> one.files }) } }

    /** 有结果了。不说是哪一个就是全部。 */
    fun unpush(id: String? = null) = if (id == null) db.run("DELETE FROM pushes") else db.run("DELETE FROM pushes WHERE id = ?", id)

    // 准许删的

    fun allowed(): Set<String> = db.rows("SELECT path FROM allowed") { it.text(0) }.toSet()

    fun allow(paths: List<String>) = db.transaction { for (path in paths) db.run("INSERT OR IGNORE INTO allowed VALUES (?)", path.canon()) }

    /** 又放回来了，以后再不见就不是这一次准许的。 */
    fun disallow(path: String) = db.run("DELETE FROM allowed WHERE path = ?", path.canon())

    // 正要从对面删的

    /** 删之前先记下。没等到回音时多半已经删成了，之后同一个名字上再有别的内容，就不是原来那一篇了。 */
    fun leaving(): Set<String> = db.rows("SELECT path FROM leaving") { it.text(0) }.toSet()

    fun leave(path: String) = db.run("INSERT OR IGNORE INTO leaving VALUES (?)", path.canon())

    /** 对面明说没删。 */
    fun stay(path: String) = db.run("DELETE FROM leaving WHERE path = ?", path.canon())

    // 挪了地方、推不上去的

    /** 早就看见过、照规矩不推的那些，和当时的内容。以后新冒出来的、换了内容的，才可能是刚挪过去的。 */
    fun strays(): Map<String, String> = pairs("SELECT path, hash FROM strays")

    /** `known` 是原来记着的，只动变了的。 */
    fun setStrays(known: Map<String, String>, now: Map<String, String>) {
        val gone = known.keys - now.keys
        val changed = now.filter { (path, hash) -> known[path] != hash }
        if (gone.isEmpty() && changed.isEmpty()) return
        db.transaction {
            for (path in gone) db.run("DELETE FROM strays WHERE path = ?", path)
            for ((path, hash) in changed) db.run("INSERT OR REPLACE INTO strays VALUES (?, ?)", path, hash)
        }
    }

    /** 应用里挪过、还没告诉对面的：原来在哪里，现在在哪里。 */
    fun moves(): Map<String, String> = pairs("SELECT path, now FROM moves")

    /** 接着挪的，还从最早的那里算起；挪回来的就不算挪过。对面从来没有的不用记。 */
    fun move(all: List<Pair<String, String>>) = db.transaction {
        for ((from, to) in all) {
            val (old, now) = from.canon() to to.canon()
            val isKnown = db.rows("SELECT path FROM moves WHERE now = ?", old) { it.text(0) }.isNotEmpty()
            db.run("DELETE FROM moves WHERE now = ? AND path = ?", old, now)
            db.run("UPDATE moves SET now = ? WHERE now = ?", now, old)
            db.run("UPDATE OR REPLACE wanted SET path = ? WHERE path = ?", now, old)
            // 推过、没听到回音的，也许已经在对面了：改名推到一半又挪走的，两处都要记。
            db.run(
                "INSERT OR IGNORE INTO moves SELECT ?, ? WHERE EXISTS (SELECT 1 FROM sent WHERE path = ?) OR ? AND EXISTS (SELECT 1 FROM bases WHERE path = ?)", old, now, old, !isKnown, old,
            )
        }
    }

    /** 挪过去的那几个又不在了：以后同一个名字上的是另一篇。 */
    fun unmove(paths: Collection<String>) = db.transaction { for (path in paths) for (table in listOf("moves WHERE now", "wanted WHERE path")) db.run("DELETE FROM $table = ?", path.canon()) }

    /** 只在还是这么挪的时候才算。 */
    fun unmove(from: String, now: String) = db.run("DELETE FROM moves WHERE path = ? AND now = ?", from, now)

    /** 人说了要放回对面去的：那里照规矩不推也推，到了为止。 */
    fun wanted(): Set<String> = db.rows("SELECT path FROM wanted") { it.text(0) }.toSet()

    fun want(path: String) = db.run("INSERT OR IGNORE INTO wanted VALUES (?)", path.canon())

    /** 单独推也太大、服务器不收的，和当时的内容。 */
    fun heavy(): Map<String, String> = pairs("SELECT path, hash FROM heavy")

    fun setHeavy(path: String, hash: String) = db.run("INSERT OR REPLACE INTO heavy VALUES (?, ?)", path.canon(), hash)

    /** 人说再试一次，也许服务器肯收了。 */
    fun lighten() = db.run("DELETE FROM heavy")

    private fun pairs(sql: String): Map<String, String> = db.rows(sql) { it.text(0) to it.text(1) }.toMap()

    // 对面的目录

    /** Git 仓库里每一级目录的原样字节，照编号放。没变过的下次不用再取。 */
    fun trees(): Map<String, ByteArray> = db.rows("SELECT id, data FROM trees") { it.text(0) to it.data(1) }.toMap()

    /** 换成这些，不在里面的不留。 */
    fun setTrees(all: Map<String, ByteArray>) = db.transaction {
        val known = db.rows("SELECT id FROM trees") { it.text(0) }.toSet()
        for (id in known) if (id !in all) db.run("DELETE FROM trees WHERE id = ?", id)
        for ((id, data) in all) if (id !in known) db.run("INSERT INTO trees VALUES (?, ?)", id, data)
    }

    /** 网盘上那个文件夹里有什么，照编号放。 */
    fun things(): Map<String, Thing> = db.rows("SELECT id, up, name, kind, etag, ctag, hash, size, modified, why FROM things") { row ->
        Thing(
            id = row.text(0),
            up = row.maybe(1),
            name = row.text(2),
            kind = Thing.Sort.of(row.int(3)),
            eTag = row.maybe(4),
            cTag = row.maybe(5),
            hash = row.maybe(6),
            size = row.long(7),
            modified = row.date(8),
            why = row.maybe(9),
        )
    }.associateBy { it.id }

    fun setThings(changed: List<Thing>, gone: List<String>, marker: String) = db.transaction {
        for (id in gone) db.run("DELETE FROM things WHERE id = ?", id)
        for (one in changed) {
            db.run(
                "INSERT OR REPLACE INTO things VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                one.id, one.up, one.name, one.kind.code, one.eTag, one.cTag, one.hash, one.size, one.modified, one.why,
            )
        }
        setFact(MARKER_FACT, marker)
    }

    // 本地内容

    fun hashes(): Map<String, Hash> = db.rows("SELECT path, stamp, hash FROM hashes") { it.text(0) to Hash(it.text(1), it.text(2)) }.toMap()

    fun setHashes(new: Map<String, Hash>, gone: List<String>) {
        if (new.isEmpty() && gone.isEmpty()) return
        db.transaction {
            for (path in gone) db.run("DELETE FROM hashes WHERE path = ?", path)
            for ((path, one) in new) db.run("INSERT OR REPLACE INTO hashes VALUES (?, ?, ?)", path, one.stamp, one.hash)
        }
    }

    companion object {
        const val MARKER_FACT = "marker"

        private val LATER = listOf(
            "CREATE TABLE IF NOT EXISTS trees (id TEXT PRIMARY KEY, data BLOB)",
            "CREATE TABLE IF NOT EXISTS strays (path TEXT PRIMARY KEY, hash TEXT)",
            "CREATE TABLE IF NOT EXISTS moves (path TEXT PRIMARY KEY, now TEXT)",
            // 挪一大夹的时候一篇一篇地找，没有它就要从头翻到尾。
            "CREATE INDEX IF NOT EXISTS moves_now ON moves (now)",
            "CREATE TABLE IF NOT EXISTS heavy (path TEXT PRIMARY KEY, hash TEXT)",
            "CREATE TABLE IF NOT EXISTS wanted (path TEXT PRIMARY KEY)",
            "CREATE TABLE IF NOT EXISTS pushes (id TEXT, since TEXT, at INTEGER, path TEXT, there TEXT, hash TEXT, tag TEXT, size INTEGER, old TEXT)",
            "CREATE TABLE IF NOT EXISTS things (id TEXT PRIMARY KEY, up TEXT, name TEXT, kind INTEGER, etag TEXT, ctag TEXT, hash TEXT, size INTEGER, modified INTEGER, why TEXT)",
            "CREATE TABLE IF NOT EXISTS passes (id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER, until INTEGER, taken INTEGER, sent INTEGER, removed INTEGER, moved INTEGER, failed INTEGER, why TEXT)",
            "CREATE TABLE IF NOT EXISTS steps (pass INTEGER, kind INTEGER, path TEXT, why TEXT)",
            "CREATE INDEX IF NOT EXISTS steps_pass ON steps (pass)",
            "CREATE TABLE IF NOT EXISTS laters (path TEXT PRIMARY KEY, there TEXT, tag TEXT, weak INTEGER, size INTEGER, modified INTEGER, settled INTEGER)",
            "CREATE TABLE IF NOT EXISTS shadows (path TEXT PRIMARY KEY)",
            "CREATE TABLE IF NOT EXISTS passed (path TEXT PRIMARY KEY, tag TEXT, size INTEGER, modified INTEGER)",
            "CREATE TABLE IF NOT EXISTS folders (path TEXT PRIMARY KEY, seen INTEGER)",
        )
        val SCHEMA = listOf(
            "CREATE TABLE bases (path TEXT PRIMARY KEY, there TEXT, hash TEXT, tag TEXT, weak INTEGER, size INTEGER, modified INTEGER, settled INTEGER)",
            "CREATE TABLE sent (id INTEGER PRIMARY KEY, path TEXT, before TEXT, mine TEXT, at INTEGER, heard INTEGER)",
            "CREATE INDEX sent_path ON sent (path)",
            "CREATE TABLE texts (hash TEXT PRIMARY KEY, text BLOB)",
            "CREATE TABLE allowed (path TEXT PRIMARY KEY)",
            "CREATE TABLE leaving (path TEXT PRIMARY KEY)",
            "CREATE TABLE hashes (path TEXT PRIMARY KEY, stamp TEXT, hash TEXT)",
            "CREATE TABLE facts (name TEXT PRIMARY KEY, value TEXT)",
        ) + LATER
    }
}
