package com.welape.markio.library

import java.util.Collections

/** 一台设备对着一个假服务器。`gap` 是两次推送至少隔多少毫秒，`isBlind` 是磁盘不分大小写。 */
internal class Rig(bench: Bench, val server: FakeServer, private val name: String = "书房", private val width: Int = 1, private val gap: Long = 0, isBlind: Boolean = false) {
    val disk = bench.scratch()
    private val books = bench.scratch()
    val clock = Clock()

    /** 换下来之前留过底的。 */
    val kept: MutableList<String> = Collections.synchronizedList(ArrayList())

    /** 报过的进度。 */
    val steps: MutableList<Pair<Int, Int>> = Collections.synchronizedList(ArrayList())

    /** 歇过几次、各歇多少毫秒，不真的等。 */
    val rests: MutableList<Long> = Collections.synchronizedList(ArrayList())
    var habits: Habits = Habits()
    var isMetered: Boolean = false
    val folder = Folder(if (isBlind) BlindTree(disk.root) else DiskTree(disk.root.toPath()), isCaseBlind = isBlind)

    suspend fun sync(remote: Remote? = null, over: Transport = server, isApproving: Boolean = false, isHolding: Boolean = false, pause: Long = 0): Engine.Report {
        val engine = engine(remote ?: server.remote(over))
        return engine.ledger.use {
            engine.run(isHolding, pause).also { if (isApproving) engine.approve(it.held) }
        }
    }

    /** 不管成不成。 */
    suspend fun trySync(over: Transport = server): Engine.Report? = try {
        sync(over = over)
    } catch (_: Trouble) {
        null
    } catch (_: Refused) {
        null
    } catch (_: Closed) {
        null
    }

    private fun engine(remote: Remote): Engine {
        val ledger = Ledger(books.file("同步.sqlite"))
        val journal = Journal(ledger, now = { clock.now })
        return Engine(
            folder, remote, ledger, name, width = width, now = { clock.now }, keep = { _, old -> kept.add(String(old)) },
            progress = { done, all -> steps.add(done to all) }, gap = gap,
            rest = { time ->
                rests += time
                clock.skip(time / 1_000.0)
            },
            habits = habits,
            rechoose = { habits = it },
            isMetered = { isMetered },
            journal = journal,
        )
    }

    fun laters(): List<String> = Ledger(books.file("同步.sqlite")).use { l -> l.laters().map { it.path } }

    suspend fun bring(path: String, over: Transport = server): String {
        val engine = engine(server.remote(over))
        return engine.ledger.use { engine.bring(path) }
    }

    /** 账本这会儿在磁盘上的样子。进程这时候没了，剩下的就是它。 */
    fun snapshot(): Map<String, ByteArray> = books.root.listFiles()!!.filter { !it.name.endsWith("-shm") }.associate { it.name to it.readBytes() }

    /** 退回到那时候的账本。 */
    fun rewind(books: Map<String, ByteArray>) {
        this.books.root.listFiles()!!.forEach { it.delete() }
        for ((name, data) in books) this.books.put(data, name)
    }

    fun loseBooks() = Database.delete(books.file("同步.sqlite"))

    /** 直接翻账本。 */
    fun books(work: (Ledger) -> Unit) = Ledger(books.file("同步.sqlite")).use(work)

    fun put(vararg files: Pair<String, String>) = put(files.toMap())

    fun put(files: Map<String, String>) {
        for ((path, text) in files) disk.put(text, path)
    }
}

/** 整个应用被关掉了，谁也接不住，也别接着往下走。 */
class Closed : Error("应用被关掉了")

/** 送出这么多个请求以后就关掉。 */
internal class Kill(private val server: Transport, private var left: Int) : Transport {
    override suspend fun send(request: HttpRequest): HttpReply {
        synchronized(this) { if (--left < 0) throw Closed() }
        return server.send(request)
    }
}

/** 几句话，每句都不一样。 */
fun words(range: IntRange): String = range.joinToString("\n") { "第〔$it〕段\n" }
