package com.welape.markio.library

import java.util.Collections

/** 一台设备对着一个假服务器。 */
internal class Rig(bench: Bench, val server: FakeServer) {
    val disk = bench.scratch()
    private val books = bench.scratch()
    val clock = Clock()

    /** 换下来之前留过底的。 */
    val kept: MutableList<String> = Collections.synchronizedList(ArrayList())

    /** 报过的进度。 */
    val steps: MutableList<Pair<Int, Int>> = Collections.synchronizedList(ArrayList())
    val folder = Folder(DiskTree(disk.root.toPath()))

    suspend fun sync(remote: Remote? = null, over: Transport = server, isApproving: Boolean = false): Engine.Report {
        val engine = engine(remote ?: server.remote(over))
        return engine.ledger.use {
            engine.run().also { if (isApproving) engine.approve(it.held) }
        }
    }

    /** 不管成不成。 */
    suspend fun trySync(over: Transport = server): Engine.Report? = try {
        sync(over = over)
    } catch (_: Trouble) {
        null
    } catch (_: Closed) {
        null
    }

    private fun engine(remote: Remote) =
        Engine(
            folder, remote, Ledger(books.file("同步.sqlite")), "书房", width = 1, now = { clock.now }, keep = { _, old -> kept.add(String(old)) },
            progress = { done, all -> steps.add(done to all) },
        )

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
