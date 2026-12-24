package com.welape.markio.library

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

    class Hash(val stamp: String, val hash: String)

    private val db = Database.precious(file, layout = 1, schema = SCHEMA)

    override fun close() = db.close()

    // 说好的

    /** 换了服务器、桶或账号，以前的记录一条都不能用：拿它去对，会以为文件全被删了。 */
    fun belong(identity: String) {
        if (fact("identity") == identity) return
        db.transaction {
            for (table in listOf("bases", "sent", "texts", "allowed", "leaving", "facts")) db.run("DELETE FROM $table")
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
        for (table in listOf("allowed", "leaving", "sent")) db.run("DELETE FROM $table WHERE path = ?", path)
        sent.forEach(::insert)
    }

    fun forget(path: String) = db.transaction {
        for (table in listOf("bases", "sent", "allowed", "leaving")) db.run("DELETE FROM $table WHERE path = ?", path.canon())
    }

    // 写过去的

    fun sent(): Map<String, List<Sent>> = db.rows("SELECT path, before, mine, at, heard FROM sent ORDER BY id", map = ::sent).groupBy { it.path }

    fun sent(path: String): List<Sent> = db.rows("SELECT path, before, mine, at, heard FROM sent WHERE path = ? ORDER BY id", path.canon(), map = ::sent)

    private fun sent(row: Database.Row) = Sent(row.text(0), row.maybe(1), row.text(2), row.date(3) ?: Instant.EPOCH, row.int(4) != 0)

    /** 还有没核实过的，过一会儿要再看一眼。 */
    fun isWaiting(): Boolean = db.rows("SELECT id FROM sent LIMIT 1") { it.long(0) }.isNotEmpty()

    /** 写之前先记下打算写什么。 */
    fun intend(sent: Sent, text: ByteArray?) = db.transaction {
        keep(text, sent.mine)
        withdraw(sent)
        insert(sent)
    }

    /** 对面明说没收。 */
    fun withdraw(sent: Sent) = db.run("DELETE FROM sent WHERE path = ? AND mine = ? AND before IS ? AND heard = 0", sent.path.canon(), sent.mine, sent.before)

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
            "AND hash NOT IN (SELECT before FROM sent WHERE before IS NOT NULL)",
    )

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

    // 本地内容

    fun hashes(): Map<String, Hash> = db.rows("SELECT path, stamp, hash FROM hashes") { it.text(0) to Hash(it.text(1), it.text(2)) }.toMap()

    fun setHashes(new: Map<String, Hash>, gone: List<String>) {
        if (new.isEmpty() && gone.isEmpty()) return
        db.transaction {
            for (path in gone) db.run("DELETE FROM hashes WHERE path = ?", path)
            for ((path, one) in new) db.run("INSERT OR REPLACE INTO hashes VALUES (?, ?, ?)", path, one.stamp, one.hash)
        }
    }

    private companion object {
        val SCHEMA = listOf(
            "CREATE TABLE bases (path TEXT PRIMARY KEY, there TEXT, hash TEXT, tag TEXT, weak INTEGER, size INTEGER, modified INTEGER, settled INTEGER)",
            "CREATE TABLE sent (id INTEGER PRIMARY KEY, path TEXT, before TEXT, mine TEXT, at INTEGER, heard INTEGER)",
            "CREATE INDEX sent_path ON sent (path)",
            "CREATE TABLE texts (hash TEXT PRIMARY KEY, text BLOB)",
            "CREATE TABLE allowed (path TEXT PRIMARY KEY)",
            "CREATE TABLE leaving (path TEXT PRIMARY KEY)",
            "CREATE TABLE hashes (path TEXT PRIMARY KEY, stamp TEXT, hash TEXT)",
            "CREATE TABLE facts (name TEXT PRIMARY KEY, value TEXT)",
        )
    }
}
