package com.welape.markio.library

import com.welape.markio.text.Dice
import kotlin.test.Test
import kotlin.test.assertTrue
import kotlin.test.fail
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/**
 * 两台设备，仓库里写明不要一个文件夹、有一种文件要放进大文件。文件在里外挪来挪去（应用里挪的、别的程序挪的）、边挪边改、抄几份、删掉，
 * 网也时断时续，有时一断就断到下一次：
 * 没有被人亲手删掉的话，一句都不能没了；进过仓库的，也不能从仓库里没了。两种编号轮着来，种子和 [SimulationTest] 一样给。
 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitWanderTest : GitBench() {
    private val names = listOf("一.md", "二.md", "读书/一.md", "读书/二.md", "草稿/一.md", "草稿/二.md", "草稿/深/一.md", "大/图.psd", "图.psd", "图.png")

    private fun isOut(path: String) = path.startsWith("草稿/") || path.startsWith("大/")

    @Test
    fun 挪来挪去一句也不丢() {
        val failures = (SimulationTest.from until SimulationTest.from + SimulationTest.seeds.count() * 2).mapNotNull { seed ->
            val log = ArrayList<String>()
            try {
                test { wander(git(formats[seed % 2]), Dice(seed + 77), log) }
                null
            } catch (error: Throwable) {
                "种子 $seed：${error.message}\n${log.joinToString("\n")}"
            } finally {
                tidy()
            }
        }
        if (failures.isNotEmpty()) fail("${failures.size} 个没过\n" + failures.joinToString("\n\n"))
    }

    private suspend fun wander(server: FakeGit, dice: Dice, log: MutableList<String>) {
        fun shape(all: Map<String, String>) = all.toSortedMap().entries.joinToString(" ") { "${it.key}=${World.tokens(it.value).joinToString(",")}" }
        server.commit(".gitignore" to "草稿/\n", ".gitattributes" to "大/*.psd filter=lfs\n", "底.md" to "一直在\n")
        val devices = mapOf("书房" to rig(server), "手机" to rig(server, "手机"))
        val alive = HashSet<Int>()
        val pushed = HashSet<Int>()
        var count = 0
        // 挪走以后老地方又写了别的：仓库里那一处换成新的，是人自己盖掉的。
        val moved = HashSet<Pair<String, String>>()
        val covered = HashSet<Int>()
        // 在应用外面挪到不推的地方、又换了名字、又改了内容，三样一起就认不出来了，照删除算。
        val renamed = HashSet<Pair<String, String>>()
        // 应用里挪过去的，原来在哪里。应用自己记着，不管换没换名字、改没改内容，都该认得出。
        val origins = HashMap<Pair<String, String>, String>()
        for (device in devices.values) fine(device)

        fun whole(at: String) {
            val there = server.all.values.flatMap(World::tokens).toSet()
            pushed += there
            val lost = alive - devices.values.flatMap { it.disk.all().values }.flatMap(World::tokens).toSet() - there
            assertTrue(lost.isEmpty(), "${at}丢了 $lost")
            // 只看哪里还有一份是不够的：挪走的那台自己总还有，别的设备上却没了。
            val gone = pushed.intersect(alive) - covered - there
            assertTrue(gone.isEmpty(), "${at}仓库里没了 $gone")
        }

        for (step in 0 until 40) {
            val (who, device) = devices.entries.elementAt(dice.roll(0..1))
            val here = device.disk.all() - "底.md"
            val name = names[dice.roll(names.indices)]
            val roll = dice.roll(0..99)
            val from = here.keys.sorted().let { if (it.isEmpty()) null else it[dice.roll(it.indices)] }
            fun cover() {
                if (moved.remove(who to name)) covered += World.tokens(server.all[name].orEmpty())
            }
            if (roll < 35) {
                alive += ++count
                log += "$who：写 $name 〔$count〕"
                cover()
                if (isOut(name) && (who to name) in renamed) covered += World.tokens(here[name].orEmpty())
                // 要放进大文件的，改了就推不上去，说过了。
                if (name.startsWith("大/") && (who to name) in origins) covered += World.tokens(here[name].orEmpty())
                device.put(name to "${here[name].orEmpty()}\n〔$count〕\n")
            } else if (roll < 45 && from != null && name !in here && (who to from) !in moved && (who to from) !in renamed) {
                val isLinked = dice.roll(0..2) == 0 && !name.startsWith("大/")
                log += "$who：应用里挪 $from → $name${if (isLinked) "，链接改了" else ""}"
                cover()
                origins[who to name] = origins.remove(who to from) ?: from
                device.disk.move(from, name)
                device.books {
                    it.allow(listOf(from))
                    it.move(listOf(from to name))
                }
                if (isLinked) device.put(name to here.getValue(from) + "[链接](../$count.md)\n")
            } else if (roll < 55 && from != null && name !in here) {
                log += "$who：挪 $from → $name"
                cover()
                moved += who to from
                val origin = origins.remove(who to from)?.also { moved += who to it }
                if (renamed.remove(who to from) || Paths.name(origin ?: from) != Paths.name(name) || Paths.name(from) != Paths.name(name)) renamed += who to name
                if (isOut(name) && (who to name) in renamed && server.all[from] != here[from]) covered += World.tokens(here.getValue(from))
                device.disk.move(from, name)
            } else if (roll in 55 until 60 && from != null && name !in here) {
                log += "$who：抄 $from → $name"
                cover()
                device.put(name to here.getValue(from))
            } else if (roll in 60 until 65 && from != null) {
                log += "$who：删 $from ${World.tokens(here.getValue(from))}"
                alive -= World.tokens(here.getValue(from))
                renamed -= who to from
                origins -= who to from
                device.disk.file(from).delete()
            } else {
                val kind = dice.roll(0..9)
                val isHolding = dice.roll(0..9) < 2
                val isPausing = dice.roll(0..9) < 2
                var left = dice.roll(1..6)
                log += "$who：同步 ${if (kind > 5) "" else if (kind > 3) "推的时候起一直断 $kind" else "第 $left 个请求${if (kind == 3) "起一直断" else "出岔子"} $kind"}${if (isHolding) " 只收" else ""}${if (isPausing) " 等停笔" else ""}"
                var isDown = false
                server.fail(
                    if (kind > 5) null else { ask ->
                        when {
                            isDown -> Fault.Lost
                            // 推的那一下、和它以后的都没有回音：离开应用的那一刻常常这样。
                            kind > 3 -> if (!ask.isPush) null else (if (kind == 4) Fault.ReplyLost else Fault.Lost).also { isDown = true }
                            --left != 0 -> null
                            else -> listOf(Fault.Lost, Fault.ReplyLost, Fault.Status(500), Fault.Lost)[kind].also { isDown = kind == 3 }
                        }
                    },
                )
                val before = server.all
                try {
                    // 人不一定马上答；答的都说不是真删的，这样谁少了都看得出来。
                    device.sync(isHolding = isHolding, pause = if (isPausing) 600_000 else 0)
                } catch (trouble: Trouble) {
                    log += "    ${trouble.message}"
                }
                server.fail(null)
                val after = server.all
                for (path in (before.keys + after.keys).sorted()) if (before[path] != after[path]) {
                    log += "    仓库 $path：${before[path]?.let(World::tokens) ?: "没有"} → ${after[path]?.let(World::tokens) ?: "没了"}"
                }
            }
            whole("第 $step 步")
        }
        log += "—— 网好了 ——"
        val stuck = HashSet<String>()
        var round = 0
        while (true) {
            var isQuiet = true
            stuck.clear()
            for ((who, device) in devices) {
                device.clock.skip(700)
                val report = device.sync(isApproving = true)
                assertTrue(report.stopped == null && report.refused == null, "${report.stopped?.message}${report.refused}")
                log += "$who：同步，仓库 ${shape(server.all)}；这里 ${shape(device.disk.all())}；问 ${report.held}；冲突 ${report.clashes}"
                for ((path, why) in report.troubles) {
                    log += "    $who $path：$why"
                    assertTrue("LFS" in why || "推不上去" in why || "只在这台设备上" in why, "$path：$why")
                }
                stuck += report.troubles.keys
                isQuiet = isQuiet && !report.didWork && report.held.isEmpty() && report.pulled.isEmpty()
            }
            if (isQuiet) break
            assertTrue(round++ < 12, "停不下来")
        }
        whole("最后")
        val there = server.all
        for ((who, device) in devices) {
            val here = device.disk.all()
            for (path in here.keys + there.keys) {
                // 照规矩不推的只在自己这里；推不上去的说过了。
                if (path in stuck || isOut(path) && path !in there) continue
                assertTrue(here[path] == there[path], "$who $path：这里 ${here[path]}，对面 ${there[path]}")
            }
        }
        server.check()
    }
}
