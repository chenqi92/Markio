package com.welape.markio.library

import com.welape.markio.text.Dice
import com.welape.markio.text.canon
import java.util.concurrent.atomic.AtomicInteger
import kotlin.coroutines.Continuation
import kotlin.coroutines.resume
import kotlin.coroutines.suspendCoroutine
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch

/** 几台设备轮着走：都停在请求前面时，照种子挑一台放行。线程怎么排都不影响结果，失败能原样重放。 */
internal class Stage(private var active: Int, private val choose: (Int) -> Int) {
    private val parked = ArrayList<Pair<Int, Continuation<Unit>>>()

    suspend fun enter(who: Int) = suspendCoroutine { go ->
        advance { parked.add(who to go) }
    }

    fun leave() = advance { active -= 1 }

    private fun advance(change: () -> Unit) {
        val next = synchronized(this) {
            change()
            if (active == 0 || parked.size != active) return
            parked.sortBy { it.first }
            parked.removeAt(choose(parked.size)).second
        }
        next.resume(Unit)
    }
}

/**
 * 三台设备各写各的，网络时断时续，应用随时被关掉。
 *
 * 每次写进去的字都带一个独一无二的记号，“第〔1〕段”和“第〔9〕段”只差一个字。没有被人亲手删掉的，最后必须还在。
 */
internal class World(
    bench: Bench, seed: Int,
    /** 同步记录偶尔会坏掉、从头再来。挡不住同时写的服务器上，丢了记录就看不出谁盖了谁，不测这个。 */
    private val losesBooks: Boolean, server: (Clock) -> FakeServer,
) {
    private class Device(val name: String, bench: Bench) {
        val disk = bench.scratch()
        val books = bench.scratch()
        val folder = Folder(DiskTree(disk.root.toPath()))
    }

    private val dice = Dice(seed)
    private val clock = Clock()
    private val server = server(clock)
    private val devices = listOf("手机", "电脑", "平板").map { Device(it, bench) }

    /** 写过、没被人删掉的记号。 */
    private val alive = HashSet<Int>()
    private var count = 0
    val log = ArrayList<String>()

    /** 对面是攒着推的：还没停笔的时候只收不推。 */
    val isBatched = this.server is FakeGit

    /** 真的有东西压着没推的有几趟，半路被关掉的有几次：一次都没有，就等于没测到。只说了“只收”、其实没有东西可压的不算。 */
    private val held = AtomicInteger()
    val holds: Int get() = held.get()
    private val cut = AtomicInteger()
    val cuts: Int get() = cut.get()

    // 人在改

    private fun token(): String {
        count += 1
        alive.add(count)
        return "〔$count〕"
    }

    private fun write(text: String, path: String, over: String, who: Device) {
        // 重复的两句，两个人各删一句，就是真的都删了，所以少一处就算删过。
        val (now, before) = counts(text) to counts(over)
        alive.removeAll(before.keys.filter { (now[it] ?: 0) < before.getValue(it) }.toSet())
        attempt("写不进 $path") { who.folder.overwrite(text.toByteArray(), path) }
    }

    private fun attempt(what: String, work: () -> Unit) = try {
        work()
    } catch (error: Trouble) {
        log.add("$what：${error.message}").let {}
    } catch (_: Folder.Changed) {
        log.add("$what：撞上了").let {}
    }

    /** 随手改点什么。 */
    private fun edit(who: Device) {
        clock.skip(dice.roll(1..4_999) / 1_000.0)
        val files = who.disk.all()
        val wanted = NAMES[dice.roll(NAMES.indices)]
        // 磁盘上可能是另一种拼法。
        val name = files.keys.firstOrNull { it.canon() == wanted.canon() } ?: wanted
        val roll = dice.roll(0..99)
        val old = files[name]
        if (old == null) {
            val sorted = files.keys.sorted()
            if (roll < 30 && sorted.isNotEmpty()) {
                val from = sorted[dice.roll(sorted.indices)]
                log.add("${who.name}：改名 $from → $name")
                return attempt("没改成") { who.folder.move(from, name) }
            }
            val text = "# 标题\n" + (1..dice.roll(1..5)).joinToString("") { "\n第${token()}段\n" } + if (name.endsWith(".bin")) "\u0000" else ""
            log.add("${who.name}：新建 $name ${tokens(text)}")
            return write(text, name, "", who)
        }
        if (roll < 7) {
            log.add("${who.name}：删除 $name ${tokens(old)}")
            alive.removeAll(tokens(old))
            return attempt("没删成") { who.folder.trash(name) }
        }
        val lines = old.split('\n').toMutableList()
        val at = dice.roll(lines.indices)
        val what = when {
            roll < 55 -> "加一行".also { lines.add(at, "第${token()}段") }
            roll < 70 -> "换一行".also { lines[at] = "第${token()}段" }
            roll < 82 && lines[at].isNotEmpty() -> "接着写".also { lines[at] += "，又${token()}" }
            roll < 92 -> "删一行".also { lines.removeAt(at) }
            else -> "加在最后".also { lines.add("末尾${token()}") }
        }
        val text = lines.joinToString("\n")
        log.add("${who.name}：$name 第 $at 行$what +${tokens(text) - tokens(old)} -${tokens(old) - tokens(text)}")
        write(text, name, old, who)
    }

    // 同步

    private fun engine(who: Device, transport: Transport) =
        Engine(who.folder, server.remote(transport), Ledger(who.books.file("同步.sqlite")), who.name, width = 1, now = { clock.now }, rest = {})

    private fun breakNetwork(percent: Int) {
        val dice = Dice(dice.roll(0..Int.MAX_VALUE - 1))
        server.fail { request ->
            if (dice.roll(0..99) >= percent) return@fail null
            val kind = if (server.isList(request)) "LIST" else request.method
            when (val roll = dice.roll(0..5)) {
                3 -> Fault.Status(500)
                4 -> Fault.Lost
                else -> when {
                    kind == "LIST" && roll < 3 -> listOf(Fault.HalfList, Fault.EmptyList, Fault.Login)[roll]
                    kind == "GET" && roll == 0 -> Fault.Login
                    kind == "PUT" && roll < 2 -> Fault.Cut
                    else -> Fault.ReplyLost
                }
            }
        }
    }

    /** 几台设备同时同步，有的半路被关掉，有的同步到一半人又在改。 */
    private suspend fun syncSome() {
        val going = devices.indices.filter { dice.roll(0..99) < 66 }
        if (going.isEmpty()) return
        val holding = HashSet<Int>()
        val limits = going.map { who ->
            // Git 一趟也就几个请求，数到几十就碰不上了。
            val limit = if (dice.roll(0..99) < 33) dice.roll(1..if (isBatched) 8 else 39) else Int.MAX_VALUE
            if (isBatched && dice.roll(0..99) < 40) holding += who
            val isLost = losesBooks && dice.roll(0..99) < 5
            if (isLost) Database.delete(devices[who].books.file("同步.sqlite"))
            log.add("${devices[who].name}：${if (isLost) "记录坏了，从头" else ""}${if (who in holding) "只收不推" else "同步"}${if (limit == Int.MAX_VALUE) "" else "，会被关掉"}")
            limit
        }
        val stage = Stage(going.size) { count ->
            if (dice.roll(0..99) < 3) edit(devices[dice.roll(devices.indices)])
            dice.roll(0 until count)
        }
        coroutineScope {
            for ((at, who) in going.withIndex()) {
                val line = Kill(server, limits[at])
                val engine = engine(devices[who]) { request ->
                    stage.enter(who)
                    check(who !in holding || !request.isPush) { "说好了只收，还是推了" }
                    line.send(request)
                }
                launch(Dispatchers.Default) {
                    try {
                        val report = engine.ledger.use { engine.run(isHolding = who in holding) }
                        if (who in holding && report.isWaiting) held.incrementAndGet()
                    } catch (_: Trouble) {
                        // 断了就断了，下次再来。
                    } catch (_: Closed) {
                        cut.incrementAndGet()
                    } finally {
                        stage.leave()
                    }
                }
            }
        }
    }

    private fun engine(who: Device, send: suspend (HttpRequest) -> HttpReply) = engine(who, Transport { send(it) })

    /** 网络好了，也没人再改，轮流同步到没事可做。 */
    private suspend fun calm() {
        server.fail(null)
        log.add("—— 网络好了 ——")
        for (round in 0 until 40) {
            var isQuiet = true
            for (who in devices) {
                clock.skip(61)
                val engine = engine(who, server)
                val report = engine.ledger.use { engine.run().also { engine.approve(it.held) } }
                if (report.pulled.isNotEmpty() || report.held.isNotEmpty() || report.clashes.isNotEmpty()) {
                    log.add("${who.name}：取回 ${report.pulled.sorted()} 副本 ${report.clashes} 等确认 ${report.held}")
                }
                report.stopped?.let { error("网络正常时停了：${it.message}") }
                check(round <= 25 || report.troubles.isEmpty()) { "有文件一直同步不了：${report.troubles}" }
                if (report.didWork || report.held.isNotEmpty() || report.troubles.isNotEmpty()) isQuiet = false
            }
            if (isQuiet) return
        }
        error("同步停不下来")
    }

    private fun finish() {
        val there = canon(server.all)
        for (device in devices) {
            val here = canon(device.disk.all())
            check(here == there) { "${device.name}和对面不一样：${(here.keys + there.keys).filter { here[it] != there[it] }.sorted()}" }
        }
        val lost = alive - there.values.flatMap(::tokens).toSet()
        check(lost.isEmpty()) { "丢了 ${lost.sorted()}" }
    }

    suspend fun play(days: Int = 30) {
        repeat(days) {
            repeat(dice.roll(0..3)) { edit(devices[dice.roll(devices.indices)]) }
            if (dice.roll(0..1) == 0) breakNetwork(20) else server.fail(null)
            syncSome()
        }
        calm()
        finish()
    }

    companion object {
        private val NAMES = listOf("茶.md", "读书/水经注.md", "网络/旁路由.md", "日记/12-22.md", "图/草图.bin", "清单.md", "读书/a & b # 100% c.md", "Cafe\u0301.md")
        private val MARK = Regex("〔(\\d+)〕")

        private fun counts(text: String): Map<Int, Int> = MARK.findAll(text).groupingBy { it.groupValues[1].toInt() }.eachCount()
        fun tokens(text: String): Set<Int> = counts(text).keys.toSortedSet()
        fun canon(files: Map<String, String>): Map<String, String> = files.mapKeys { it.key.canon() }
    }
}
