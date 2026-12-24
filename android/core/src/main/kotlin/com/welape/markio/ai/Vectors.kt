package com.welape.markio.ai

import com.welape.markio.library.Database
import com.welape.markio.library.DocID
import com.welape.markio.library.Trouble
import com.welape.markio.library.uuid
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.roundToInt
import kotlin.math.sqrt

/** 每一段的意思算成的一串数，存在 `home/vectors.db`。都能重新算，坏了就扔掉重来。照内容记：改名、挪地方、撤销回来的都不用再算。 */
internal class Vectors(private val file: File) : AutoCloseable {
    private var db: Database? = null

    @Synchronized private fun <T> use(work: (Database) -> T): T = try {
        try {
            work(db ?: open())
        } catch (failure: Database.Failure) {
            if (failure.isPassing) throw failure
            close()
            Database.delete(file)
            work(open())
        }
    } catch (failure: Database.Failure) {
        // 外面只认得这一种，漏出去应用就崩了，还会一开就崩。
        throw Trouble(Trouble.Code.Other, if (failure.isFull) "没有空间了，算好的存不下" else "算好的存不下：${failure.message}", failure)
    }

    private fun open() = Database.disposable(file, 1, SCHEMA).also { db = it }

    @Synchronized override fun close() {
        db?.close()
        db = null
    }

    /** 全扔掉，文件也不留。 */
    @Synchronized fun clear() {
        close()
        Database.delete(file)
    }

    /** 这些数是谁算的。换了模型，以前的和现在的没法比，都不要了。 */
    fun belong(key: String) = use { db ->
        if (owner(db) != key) db.transaction {
            for (table in listOf("about", "docs", "parts", "vectors")) db.run("DELETE FROM $table")
            db.run("INSERT INTO about VALUES (?)", key)
        }
    }

    private fun owner(db: Database) = db.rows("SELECT key FROM about") { it.text(0) }.firstOrNull()

    /** 算好了的几篇，各是哪一版。 */
    fun states(): Map<DocID, String> = use { db -> db.rows("SELECT doc, state FROM docs") { row -> uuid(row.text(0))?.let { it to row.text(1) } }.filterNotNull().toMap() }

    /** 这几段里还没算过的。 */
    fun missing(marks: Collection<Long>): Set<Long> = use { db -> marks.filterTo(LinkedHashSet()) { mark -> db.rows("SELECT 1 FROM vectors WHERE mark = ?", mark) { }.isEmpty() } }

    /** 一段都还没算成过。 */
    val isBlank: Boolean get() = use { db -> db.rows("SELECT 1 FROM vectors WHERE length(data) > 0 LIMIT 1") { }.isEmpty() }

    /** 空的一串是对面不肯算的那一段，记着，不一直去问。 */
    fun put(all: List<Pair<Long, FloatArray>>) = use { db -> db.transaction { for ((mark, vector) in all) db.run("INSERT OR REPLACE INTO vectors VALUES (?, ?)", mark, small(vector)) } }

    /** 这一篇的几段都算好了。 */
    fun settle(doc: DocID, state: String, marks: Collection<Long>) = use { db ->
        db.transaction {
            drop(db, doc)
            for (mark in marks.toSet()) db.run("INSERT INTO parts VALUES (?, ?)", doc, mark)
            db.run("INSERT INTO docs VALUES (?, ?)", doc, state)
        }
    }

    fun forget(docs: Collection<DocID>) = use { db -> db.transaction { for (doc in docs) drop(db, doc) } }

    private fun drop(db: Database, doc: DocID) {
        db.run("DELETE FROM parts WHERE doc = ?", doc)
        db.run("DELETE FROM docs WHERE doc = ?", doc)
    }

    /** 哪一篇都不再写着的那些不留。[keep] 是还没定下来的几篇写着的。 */
    fun sweep(keep: Collection<Long>) = use { db ->
        val some = keep.toHashSet()
        db.transaction { for (mark in db.rows("SELECT mark FROM vectors WHERE mark NOT IN (SELECT mark FROM parts)") { it.long(0) }) if (mark !in some) db.run("DELETE FROM vectors WHERE mark = ?", mark) }
    }

    /** 写着其中哪一段的文档。 */
    fun holding(marks: Collection<Long>): List<DocID> = use { db -> marks.flatMap { mark -> db.rows("SELECT doc FROM parts WHERE mark = ?", mark) { uuid(it.text(0)) }.filterNotNull() }.distinct() }

    /**
     * 和这一串最像的几段，各像几成。`key` 是这一串是谁算的，和存着的不是同一个就没法比；`docs` 是只在这几篇里找。
     *
     * 都不怎么像的不给：总有一段是最像的，可是没写过就是没写过。
     */
    fun near(key: String, vector: FloatArray, most: Int, docs: Set<DocID>? = null): Map<Long, Double> {
        val goal = large(small(vector))
        if (goal.isEmpty()) return emptyMap()
        val marks = ArrayList<Long>()
        val likes = ArrayList<Double>()
        use { db -> if (owner(db) == key) db.rows("SELECT mark, data FROM vectors") { row -> like(goal, row.data(1))?.let { marks += row.long(0); likes += it } } }
        if (likes.isEmpty()) return emptyMap()
        val middle = likes.average()
        // 各家算出来的高低不一样，和别的段比才看得出来；段太少的没得比，只看高低。
        val least = if (likes.size >= FEW) max(0.25, middle + 2 * sqrt(likes.sumOf { (it - middle) * (it - middle) } / likes.size)) else 0.45
        val within = docs?.let { some -> use { db -> db.rows("SELECT doc, mark FROM parts") { row -> if (uuid(row.text(0)) in some) row.long(1) else null }.filterNotNullTo(HashSet()) } }
        return marks.indices.filter { likes[it] >= least && within?.contains(marks[it]) != false }.sortedByDescending { likes[it] }.take(most).associate { marks[it] to likes[it] }
    }

    internal companion object {
        private const val FEW = 30
        private val SCHEMA = listOf(
            "CREATE TABLE about (key TEXT)", "CREATE TABLE docs (doc TEXT PRIMARY KEY, state TEXT) WITHOUT ROWID", "CREATE TABLE parts (doc TEXT, mark INTEGER, PRIMARY KEY (doc, mark)) WITHOUT ROWID",
            "CREATE INDEX parts_mark ON parts (mark)", "CREATE TABLE vectors (mark INTEGER PRIMARY KEY, data BLOB)",
        )

        /** 四个字节一个数压成一个字节，大小只剩四分之一，先后几乎不变。长短也去掉，只留方向。 */
        fun small(vector: FloatArray): ByteArray {
            val length = sqrt(vector.sumOf { it.toDouble() * it })
            if (vector.isEmpty() || length == 0.0 || !length.isFinite()) return ByteArray(0)
            val step = vector.maxOf { abs(it) } / length / 127
            val out = ByteBuffer.allocate(4 + vector.size).order(ByteOrder.LITTLE_ENDIAN).putFloat(step.toFloat())
            for (one in vector) out.put((one / length / step).roundToInt().coerceIn(-127, 127).toByte())
            return out.array()
        }

        private fun step(data: ByteArray) = ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN).getFloat()
        fun large(data: ByteArray): FloatArray = if (data.size <= 4) FloatArray(0) else step(data).let { step -> FloatArray(data.size - 4) { data[it + 4] * step } }

        /** 空的是没法比。 */
        fun like(goal: FloatArray, data: ByteArray): Double? {
            if (goal.isEmpty() || data.size != goal.size + 4) return null
            // 一次加四个，不用一个等一个。
            var (one, two, three, four) = FloatArray(4)
            var at = 0
            while (at + 3 < goal.size) {
                one += goal[at] * data[at + 4]
                two += goal[at + 1] * data[at + 5]
                three += goal[at + 2] * data[at + 6]
                four += goal[at + 3] * data[at + 7]
                at += 4
            }
            while (at < goal.size) { one += goal[at] * data[at + 4]; at++ }
            return (one + two + three + four).toDouble() * step(data)
        }
    }
}
