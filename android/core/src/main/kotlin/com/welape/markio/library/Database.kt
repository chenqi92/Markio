package com.welape.markio.library

import androidx.sqlite.SQLiteConnection
import androidx.sqlite.SQLiteStatement
import androidx.sqlite.driver.bundled.BundledSQLiteDriver
import java.io.File
import java.io.IOException
import java.time.Instant
import java.util.UUID
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/** 一个 SQLite 文件。一条一条地用，几个线程同时来就排队。 */
internal class Database private constructor(
    private val file: File,
    private val layout: Int,
    private val schema: List<String>,
    private val isPrecious: Boolean,
    private val migrate: ((Database, Int) -> Unit)? = null,
) : AutoCloseable {
    class Failure(val code: Int, override val message: String) : Exception(message) {
        /** 文件坏了，只能扔掉重来。 */
        val isBroken: Boolean get() = code and 0xff in setOf(CORRUPT, NOT_A_DATABASE)

        /** 过一会儿自己会好的，重新建也没用。 */
        val isPassing: Boolean get() = isFull || code and 0xff in setOf(BUSY, LOCKED, NO_MEMORY, INTERRUPTED)

        /** 这台设备上没有空间了。 */
        val isFull: Boolean get() = code and 0xff == FULL
    }

    private val lock = ReentrantLock()
    private var connection: SQLiteConnection? = null
    private val statements = HashMap<String, SQLiteStatement>()
    private var depth = 0

    /** 这会儿写进日志就算，不等磁盘。 */
    private var isLight = false

    /** 落过几次盘。真的磁盘上一次要好几毫秒，几千篇不能一篇一次。 */
    var commits = 0
        private set

    init {
        try {
            open()
        } catch (error: Exception) {
            close()
            throw error
        }
    }

    private fun open() {
        try {
            file.absoluteFile.parentFile?.mkdirs()
            connection = failing { BundledSQLiteDriver().open(file.path) }
        } catch (error: IOException) {
            throw Failure(CANNOT_OPEN, "打不开：${error.message}")
        }
        script("PRAGMA busy_timeout = 5000", "PRAGMA journal_mode = WAL", "PRAGMA synchronous = ${if (isPrecious) "FULL" else "NORMAL"}")
        isLight = false
        when (val found = all("PRAGMA user_version", emptyArray()) { it.int(0) }.first()) {
            layout -> Unit
            0 -> {
                script("BEGIN IMMEDIATE")
                try {
                    script(*schema.toTypedArray(), "PRAGMA user_version = $layout", "COMMIT")
                } catch (error: Failure) {
                    rollback()
                    throw error
                }
            }
            in 1 until layout -> {
                val migrator = migrate ?: throw Failure(WRONG, "结构是第 $found 版，这里只认第 $layout 版")
                for (step in (found + 1)..layout) {
                    script("BEGIN IMMEDIATE")
                    try {
                        migrator(this, step)
                        script("PRAGMA user_version = $step", "COMMIT")
                    } catch (error: Throwable) {
                        rollback()
                        throw error
                    }
                }
            }
            else -> throw Failure(WRONG, "结构是第 $found 版，这里只认第 $layout 版")
        }
    }

    /** 某张表现在有哪些列，供可重入的结构升级检查用。 */
    fun tableColumns(table: String): Set<String> = rows("PRAGMA table_info($table)") { it.text(1) }.toSet()

    /** 用着用着才发现坏了的，这一次算失败，换上新的给下一次用。 */
    private fun <T> healing(work: () -> T): T = lock.withLock {
        try {
            work()
        } catch (failure: Failure) {
            if (failure.isBroken && isPrecious && depth == 0) {
                close()
                try {
                    setAside(file)
                    open()
                } catch (_: Exception) {
                    close()
                }
            }
            throw failure
        }
    }

    override fun close() = lock.withLock {
        statements.values.forEach { runCatching { it.close() } }
        statements.clear()
        connection?.let { runCatching { it.close() } }
        connection = null
    }

    private fun script(vararg lines: String) {
        for (line in lines) {
            val statement = failing { ready().prepare(line) }
            try {
                failing { while (statement.step()) Unit }
            } finally {
                statement.close()
            }
        }
    }

    private fun rollback() {
        try {
            script("ROLLBACK")
        } catch (_: Failure) {
            // 出错的时候它可能已经自己撤掉了。
        }
    }

    fun run(sql: String, vararg values: Any?) {
        healing {
            if (depth == 0) weigh(isLight = false)
            all(sql, values) {}
            if (depth == 0) commits += 1
        }
    }

    fun <T> rows(sql: String, vararg values: Any?, map: (Row) -> T): List<T> = healing { all(sql, values, map) }

    val lastID: Long get() = rows("SELECT last_insert_rowid()") { it.long(0) }.first()

    private fun <T> all(sql: String, values: Array<out Any?>, map: (Row) -> T): List<T> = lock.withLock {
        val statement = statements.getOrPut(sql) { failing { ready().prepare(sql) } }
        try {
            failing { values.forEachIndexed { at, value -> bind(statement, at + 1, value) } }
            val row = Row(statement)
            val out = ArrayList<T>()
            while (failing { statement.step() }) out.add(map(row))
            out
        } finally {
            // 上一步出的错，重置时会再报一遍。
            runCatching { statement.reset() }
            runCatching { statement.clearBindings() }
        }
    }

    private fun ready(): SQLiteConnection = connection ?: throw Failure(CANNOT_OPEN, "已经关上了")

    /** 要么都成，要么都不算。套着用时只算最外面那一层。 */
    fun <T> transaction(work: () -> T): T = committing(isLight = false, work)

    /** 一样要么都成要么都不算，只是写进日志就算，不等磁盘：进程没了也还在，怕的只有断电。下一次照常写的时候一起落盘。 */
    fun <T> lightly(work: () -> T): T = committing(isLight = true, work)

    private fun weigh(isLight: Boolean) {
        if (!isPrecious || this.isLight == isLight) return
        script("PRAGMA synchronous = ${if (isLight) "NORMAL" else "FULL"}")
        this.isLight = isLight
    }

    private fun <T> committing(isLight: Boolean, work: () -> T): T = healing {
        depth += 1
        try {
            if (depth > 1) return@healing work()
            weigh(isLight)
            script("BEGIN IMMEDIATE")
            try {
                work().also { script("COMMIT") }.also { if (!isLight) commits += 1 }
            } catch (error: Throwable) {
                rollback()
                throw error
            }
        } finally {
            depth -= 1
        }
    }

    class Row(private val statement: SQLiteStatement) {
        fun isNull(at: Int): Boolean = statement.isNull(at)
        fun long(at: Int): Long = if (isNull(at)) 0 else statement.getLong(at)
        fun int(at: Int): Int = long(at).toInt()
        fun text(at: Int): String = maybe(at) ?: ""
        fun maybe(at: Int): String? = if (isNull(at)) null else statement.getText(at)
        fun data(at: Int): ByteArray = if (isNull(at)) ByteArray(0) else statement.getBlob(at)
        fun date(at: Int): Instant? = if (isNull(at)) null else long(at).let { Instant.ofEpochSecond(Math.floorDiv(it, NANOS), Math.floorMod(it, NANOS)) }
        fun id(at: Int): UUID? = maybe(at)?.let(::uuid)
    }

    companion object {
        private const val WRONG = 1
        private const val BUSY = 5
        private const val LOCKED = 6
        private const val NO_MEMORY = 7
        private const val INTERRUPTED = 9
        private const val CORRUPT = 11
        private const val FULL = 13
        private const val CANNOT_OPEN = 14
        private const val NOT_A_DATABASE = 26
        private const val NANOS = 1_000_000_000L
        private val code = Regex("Error code: (\\d+)(?:, message: )?")

        /** 里面的都能重新算出来：打不开、坏了、结构变了，一律扔掉重来。 */
        fun disposable(file: File, layout: Int, schema: List<String>): Database = try {
            Database(file, layout, schema, false)
        } catch (_: Failure) {
            delete(file)
            Database(file, layout, schema, false)
        }

        /** 里面的东西别处没有：坏了先挪到一边留着，再开一个新的。 */
        fun precious(file: File, layout: Int, schema: List<String>, migrate: ((Database, Int) -> Unit)? = null): Database = try {
            Database(file, layout, schema, true, migrate)
        } catch (failure: Failure) {
            if (!failure.isBroken) throw failure
            setAside(file)
            Database(file, layout, schema, true, migrate)
        }

        private fun setAside(file: File) {
            val mark = UUID.randomUUID().toString().take(8)
            for (suffix in listOf("", "-wal", "-shm")) {
                val old = File(file.path + suffix)
                if (old.exists() && !old.renameTo(File("${file.path}.坏的-$mark$suffix"))) throw Failure(CANNOT_OPEN, "坏了的“${file.name}”挪不开")
            }
        }

        fun delete(file: File) {
            for (suffix in listOf("", "-wal", "-shm")) File(file.path + suffix).delete()
        }

        /** 不能写它自己的错误类型：安卓上那个名字指的是另一个类，写了一到手机上就崩。 */
        private inline fun <T> failing(work: () -> T): T = try {
            work()
        } catch (error: RuntimeException) {
            val text = error.message.orEmpty()
            val found = code.find(text) ?: throw error
            throw Failure(found.groupValues[1].toInt(), text.removePrefix(found.value))
        }

        private fun bind(statement: SQLiteStatement, at: Int, value: Any?) = when (value) {
            null -> statement.bindNull(at)
            is Boolean -> statement.bindLong(at, if (value) 1 else 0)
            is Int -> statement.bindLong(at, value.toLong())
            is Long -> statement.bindLong(at, value)
            is String -> statement.bindText(at, value)
            is UUID -> statement.bindText(at, value.toString())
            is Instant -> statement.bindLong(at, nanos(value))
            is ByteArray -> statement.bindBlob(at, value)
            else -> error("存不了 ${value.javaClass}")
        }

        /** 时间存成纳秒，存取一遍还是同一个。离现在几百年的没有意义，压到边上。 */
        fun nanos(date: Instant): Long = try {
            Math.addExact(Math.multiplyExact(date.epochSecond, NANOS), date.nano.toLong())
        } catch (_: ArithmeticException) {
            if (date.epochSecond < 0) Long.MIN_VALUE else Long.MAX_VALUE
        }
    }
}

/** 不是编号的就是空的，不抛。 */
internal fun uuid(text: String): UUID? = try {
    UUID.fromString(text.trim())
} catch (_: IllegalArgumentException) {
    null
}
