package com.welape.markio.library

import com.welape.markio.library.git.GitEntry
import com.welape.markio.library.git.GitRemote
import java.io.RandomAccessFile
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 一台、两台设备对着真的 git（[FakeGit]）：推上去、取下来、对面有我们不碰的东西。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitTest : GitBench() {
    @Test
    fun 推上去是一个提交再取下来一个字不差() = test {
        for (format in formats) {
            val server = git(format)
            val files = mapOf(
                "首页.md" to "# 首页\n", "日记/12-24.md" to lines(1, 200), "图/草图.bin" to "\u0000\u0001\u0002", "空.md" to "", "读书/a & b # 100% c.md" to "茶", "读书/深/更深/一.md" to "一",
                "怪/'单' \"双\" <尖> a:b ? 😀.md" to "怪", "反\\斜杠 R&D.md" to "反", "长".repeat(80) + ".md" to "长",
            )
            val (one, two) = rig(server) to rig(server, "手机")
            one.put(files)
            fine(one)
            assertEquals(files, server.all)
            assertEquals(1, server.count())
            assertEquals("更新 9 个文件\nchen <chen@127.0.0.1>", server.git("log", "-1", "--format=%s%n%an <%ae>"))
            server.check()
            fine(two)
            assertEquals(files, two.disk.all())
            // 没有变化的一趟，只问一句分支在哪里。
            for (device in listOf(one, two)) {
                server.forgetRequests()
                assertFalse(fine(device).didWork)
                assertEquals(1, server.requests.size, server.requests.joinToString("\n") { it.words })
            }
            two.put("日记/12-24.md" to files.getValue("日记/12-24.md") + "\n晚上喝了一壶。\n")
            fine(two)
            assertEquals("更新 12-24", server.git("log", "-1", "--format=%s"))
            fine(one)
            assertEquals(two.disk.all(), one.disk.all())
            server.check()
        }
    }

    /** 真的一起写、一起推，谁先谁后由机器定。 */
    @Test
    fun 两台同时写同一篇十二轮一个字不丢() = test {
        for (format in formats) {
            val server = git(format)
            val (one, two) = rig(server) to rig(server, "手机")
            one.put("茶.md" to lines(1, 6))
            fine(one)
            fine(two)
            val marks = ArrayList<String>()
            for (round in 1..12) {
                for ((device, who, at) in listOf(Triple(one, "甲", 0), Triple(two, "乙", if (round % 3 == 0) 0 else 3))) {
                    // 三轮里有一轮，两个人挤在同一段里写。
                    val parts = device.disk.text("茶.md")!!.split("\n\n").toMutableList()
                    parts[at] += "，$who〔$round〕"
                    parts.add(at + 1, "${who}又写了一段〔$round〕")
                    marks += listOf("$who〔$round〕", "${who}又写了一段〔$round〕")
                    device.put("茶.md" to parts.joinToString("\n\n"))
                }
                listOf(one, two).map { async(Dispatchers.Default) { it.sync() } }.awaitAll()
            }
            repeat(6) { for (device in listOf(one, two)) fine(device) }
            assertEquals(server.all, one.disk.all())
            assertEquals(server.all, two.disk.all())
            val all = server.all.values.joinToString("")
            for (mark in marks) assertContains(all, mark, message = "丢了 $mark")
            // 一条直线，没有合并的提交，也没有谁把谁的历史盖掉。
            assertEquals("0", server.git("rev-list", "--count", "--min-parents=2", "main"))
            val told = server.git("log", "-p", "main")
            for (mark in marks) assertContains(told, mark)
            server.check()
        }
    }

    @Test
    fun 几台一起推只有一个写得进去别的重看一趟() = test {
        val server = git()
        val all = List(4) { rig(server, "第 $it 台") }
        for ((at, device) in all.withIndex()) for (file in 0 until 5) device.put("$at/$file.md" to "第 $at 台写的 $file")
        all.map { async(Dispatchers.Default) { it.sync() } }.awaitAll()
        repeat(2) { for (device in all) fine(device) }
        assertEquals(20, server.all.size)
        for (device in all) assertEquals(server.all, device.disk.all())
        assertEquals(4, server.count())
        server.check()
    }

    @Test
    fun 两边本来就一样的一个文件都不用取() = test {
        val server = git()
        val (one, two) = rig(server) to rig(server, "手机")
        for (at in 0 until 30) for (device in listOf(one, two)) device.put("$at.md" to "第 $at 篇")
        fine(one)
        server.forgetRequests()
        fine(two)
        assertEquals(0 to 0, server.blobs to server.pushes)
        assertEquals(1, server.count())
    }

    @Test
    fun 改名认得出来不用再传一遍也不用再取一遍() = test {
        val server = git()
        val (one, two) = rig(server) to rig(server, "手机")
        one.put("茶.md" to lines(1, 9), "酒.md" to "黄酒")
        fine(one)
        fine(two)
        one.disk.move("茶.md", "读书/岩茶.md")
        // 另一台同时在旧名字上接着写。
        two.put("茶.md" to lines(1, 9) + "手机上加的\n")
        fine(one)
        assertEquals(2, server.count())
        assertEquals("R100\t茶.md\t读书/岩茶.md", server.git("show", "--format=", "--name-status", "-M", "main"))
        server.forgetRequests()
        fine(two)
        assertEquals(0, server.blobs)
        assertEquals(lines(1, 9) + "手机上加的\n", two.disk.text("读书/岩茶.md"))
        fine(one)
        assertEquals(server.all, one.disk.all())
        assertEquals(mapOf("读书/岩茶.md" to lines(1, 9) + "手机上加的\n", "酒.md" to "黄酒"), server.all)
    }

    @Test
    fun 删了进回收站空了的文件夹也不留() = test {
        val server = git()
        val (one, two) = rig(server) to rig(server, "手机")
        for (name in listOf("一.md", "二.md", "三.md", "旧的/四.md")) one.put(name to name)
        fine(one)
        fine(two)
        one.disk.file("旧的/四.md").delete()
        fine(one)
        assertFalse("旧的/四.md" in server.tree())
        assertEquals("删除 四", server.git("log", "-1", "--format=%s"))
        fine(two)
        assertFalse(two.disk.file("旧的").exists())
        assertEquals(listOf("旧的/四.md"), two.folder.trashed().map { it.path })
    }

    /** 子模块、链接、大文件的条子、看不懂的名字、点开头的：我们不碰，提交的时候原样带回去。 */
    @Test
    fun 不碰的东西原样带回去() = test {
        val pointer = "version https://git-lfs.github.com/spec/v1\noid sha256:4d7a214614ab2935c943f9e0ff69d22eadbb8f32b1258daaa5e2ca24d17e2393\nsize 12345\n"
        for (format in formats) {
            val server = git(format)
            server.commit(
                listOf(
                    FakeGit.Item("首页.md", "# 首页\n"), FakeGit.Item("别名.md", "首页.md", GitEntry.LINK), FakeGit.Item("子仓库", "1".repeat(if (format == "sha1") 40 else 64), GitEntry.MODULE),
                    FakeGit.Item("图/大.psd", pointer), FakeGit.Item("脚本/跑.sh", "#!/bin/sh\necho 好\n", "100755"), FakeGit.Item(".github/workflows/a.yml", "on: push\n"), FakeGit.Item("脚本/搬.sh", "搬", "100755"),
                ),
            )
            // 名字不是 UTF-8 的，用真的 git 放进去一个。
            server.point(server.plant(server.raw("ls-tree", "-z", "main") + "100644 blob ${server.blob("怪")}\t".toByteArray() + byteArrayOf(-1, -2, 'a'.code.toByte(), 0), "-z"))
            fun raw() = String(server.raw("ls-tree", "-r", "-z", "main"), Charsets.ISO_8859_1).split('\u0000').filter { it.isNotEmpty() }
                .associate { line -> line.split('\t').let { String(it[1].toByteArray(Charsets.ISO_8859_1)) to it[0] } }

            val device = rig(server)
            val report = fine(device)
            // 说不清的不落地，也不当成出了错，但是说得出有哪几个。
            assertEquals(setOf("\ufffd\ufffda", "别名.md", "图/大.psd", "子仓库"), report.untouched.map { it.path }.toSet())
            assertEquals("名字不是 UTF-8，没有动它", report.untouched.single { it.path[0] == '\ufffd' }.why)
            assertEquals(mapOf("首页.md" to "# 首页\n", "脚本/跑.sh" to "#!/bin/sh\necho 好\n", "脚本/搬.sh" to "搬"), device.disk.all())
            val before = raw().toMutableMap()
            device.put("首页.md" to "# 首页\n\n改过了\n", "脚本/跑.sh" to "#!/bin/sh\necho 改过了\n", "新.md" to "新的")
            device.disk.move("脚本/搬.sh", "脚本/搬过.sh")
            fine(device)
            val after = raw()
            for (name in listOf("首页.md", "脚本/跑.sh", "脚本/搬.sh")) before -= name
            for ((name, was) in before) assertEquals(was, after[name], name)
            assertEquals(before.size + 4, after.size)
            // 可执行的还是可执行的，改名也跟着走。
            assertEquals("100755" to "100755", server.tree().getValue("脚本/跑.sh").mode to server.tree().getValue("脚本/搬过.sh").mode)
            server.check()
            // 条子只取过一次，认得以后不再取。
            server.forgetRequests()
            fine(device)
            assertEquals(1, server.requests.size)
        }
    }

    /** 整个文件夹的名字都不是 UTF-8 的（从老 Windows 上来的）：里面的说不出，旁边的照常，也不会挡着本地同名的。 */
    @Test
    fun 名字是旧编码的文件夹说得出来() = test {
        val server = git()
        val inside = server.plant("100644 blob ${server.blob("旧")}\ta.md\n".toByteArray())
        // “笔记”和“日记”写成 GBK。
        fun gbk(vararg name: Int) = "040000 tree $inside\t".toByteArray() + name.map { it.toByte() }.toByteArray() + 0
        server.point(server.plant(gbk(0xb1, 0xca, 0xbc, 0xc7) + gbk(0xc8, 0xd5, 0xbc, 0xc7), "-z"))
        val device = rig(server)
        val report = fine(device)
        assertEquals(2, report.untouched.map { it.path }.distinct().size)
        for (one in report.untouched) assertContains(one.why, "UTF-8")
        assertEquals(emptyMap(), device.disk.all())
        device.put("笔记/新的.md" to "新的")
        fine(device)
        assertEquals("新的", server.all["笔记/新的.md"])
        assertEquals(2, String(server.raw("ls-tree", "main"), Charsets.ISO_8859_1).lines().count { inside in it })
        server.check()
    }

    @Test
    fun 本地正好有个同名的不能把对面的链接和子模块盖掉() = test {
        val server = git()
        server.commit(listOf(FakeGit.Item("首页.md", "首页"), FakeGit.Item("别名.md", "首页.md", GitEntry.LINK), FakeGit.Item("子仓库", "1".repeat(40), GitEntry.MODULE)))
        val device = rig(server)
        device.put("别名.md" to "我自己写的", "子仓库/一.md" to "也是我写的", "二.md" to "这一篇没事")
        val before = server.tree()
        val report = device.sync()
        assertEquals(setOf("别名.md", "子仓库/一.md"), report.troubles.keys)
        assertContains(report.troubles.getValue("别名.md"), "链接")
        val after = server.tree()
        assertEquals(listOf(before["别名.md"], before["子仓库"]), listOf(after["别名.md"], after["子仓库"]))
        assertEquals("这一篇没事", server.all["二.md"])
        assertEquals("我自己写的" to "也是我写的", device.disk.text("别名.md") to device.disk.text("子仓库/一.md"))
    }

    @Test
    fun 仓库里写明不要的新文件不推早就在里面的照常() = test {
        val server = git()
        server.commit(".gitignore" to "草稿/\n*.tmp\n", "草稿/早就在的.md" to "旧", "首页.md" to "首页")
        val device = rig(server)
        fine(device)
        device.put("草稿/新的.md" to "不推", "a.tmp" to "不推", "草稿/早就在的.md" to "改过了", "茶.md" to "推")
        fine(device)
        assertEquals(setOf(".gitignore", "茶.md", "草稿/早就在的.md", "首页.md"), server.tree().keys)
        assertEquals("改过了", server.all["草稿/早就在的.md"])
        assertEquals("不推", device.disk.text("草稿/新的.md"))
        // 不要的也不算“还没传的”。
        device.books { assertEquals(0, Engine.unsent(device.folder, it)) }
        // 规矩改了，下一趟就照新的来。
        server.commit(".gitignore" to "*.tmp\n")
        fine(device)
        assertEquals("不推", server.all["草稿/新的.md"])
        assertFalse("a.tmp" in server.tree())
    }

    @Test
    fun 只同步仓库里的一个文件夹() = test {
        val server = git { it.copy(path = "笔记/我的") }
        server.commit(".gitignore" to "笔记/我的/草稿/\n", "README.md" to "别的", "笔记/我的/一.md" to "一", "笔记/别人的.md" to "别人")
        val device = rig(server)
        fine(device)
        assertEquals(mapOf("一.md" to "一"), device.disk.all())
        device.put("二.md" to "二", "草稿/三.md" to "不推")
        device.disk.file("一.md").delete()
        device.sync(isApproving = true)
        fine(device)
        assertEquals(setOf(".gitignore", "README.md", "笔记/别人的.md", "笔记/我的/二.md"), server.tree().keys)
        device.books { assertEquals(0, Engine.unsent(device.folder, it)) }
    }

    @Test
    fun 要放进大文件的和太大的不推别的照推() = test {
        val server = git()
        server.commit(".gitattributes" to "*.psd filter=lfs diff=lfs merge=lfs -text\n")
        val device = rig(server)
        device.put("图/大.psd" to "原图", "一.md" to "照推")
        RandomAccessFile(device.disk.file("录像.mp4"), "rw").use { it.setLength(GitRemote.LARGEST + 1) }
        val report = device.sync()
        assertEquals(setOf("图/大.psd", "录像.mp4"), report.troubles.keys)
        assertContains(report.troubles.getValue("图/大.psd"), "LFS")
        assertContains(report.troubles.getValue("录像.mp4"), "50 MB")
        assertEquals(mapOf("一.md" to "照推"), server.all)
        assertTrue(device.disk.file("录像.mp4").exists())
    }

    @Test
    fun 一次攒不下的分几个提交中间隔够时间() = test {
        val server = git()
        val device = rig(server, gap = 15_000)
        for (at in 0 until 5) device.disk.put(noise(9 shl 20, at), "图/$at.png")
        device.put("一.md" to "![](图/0.png)")
        fine(device)
        assertEquals(2, server.count())
        assertEquals(6, server.tree().size)
        // 图在前面那个提交里，提到它们的那一篇在后面。
        assertFalse("一.md" in server.git("ls-tree", "-r", "--name-only", "main~1"))
        assertEquals(listOf(15_000L), device.rests.toList())
        server.check()
        val two = rig(server, "手机", width = 4)
        fine(two)
        assertEquals(device.disk.all(), two.disk.all())
    }

    @Test
    fun 挡在前面的收不了那么大就分小一点() = test {
        val server = git()
        val device = rig(server)
        for (at in 0 until 8) device.put("$at.bin" to (0 until 200).joinToString("") { version("$at $it") })
        // 前面的代理只收得下几千个字节。
        var refused = 0
        server.fail { if (it.isPush && it.size > 20_000 && ++refused > 0) Fault.Status(413) else null }
        fine(device)
        assertTrue(refused > 0 && server.count() > 1, "退回 $refused 次，${server.count()} 个提交")
        assertEquals(8, server.all.size)
        // 连一个文件都收不下的，说出来，不一直推。
        server.fail { if (it.isPush) Fault.Status(413) else null }
        device.put("大.bin" to "大")
        server.forgetRequests()
        val report = device.sync()
        assertContains(report.troubles.getValue("大.bin"), "太大")
        assertEquals(1, server.pushes)
        assertEquals("大", device.disk.text("大.bin"))
    }

    /** 名字太长的、带控制符的放不进任何文件夹，只差大小写的在有的盘上放不下两个：说出来，不删对面的，也不反复取。 */
    @Test
    fun 这台设备放不下的名字说出来不删对面的也不反复取() = test {
        val server = git()
        val long = "长".repeat(90) + ".md"
        server.commit(long to "太长", "a\u0001b.md" to "怪字", "Tea.md" to "大写", "tea.md" to "小写", "好的.md" to "好的")
        val device = rig(server, isBlind = true)
        val report = device.sync()
        assertContains(report.troubles.entries.single().value, "只差大小写")
        assertEquals("tea.md", report.troubles.keys.single().lowercase())
        assertEquals(setOf(long, "a\u0001b.md"), report.untouched.map { it.path }.toSet())
        assertEquals("好的", device.disk.text("好的.md"))
        assertEquals(2, device.disk.all().size)
        server.forgetRequests()
        assertEquals(1, device.sync().troubles.size)
        assertEquals(1, server.requests.size)
        // 别的照样推，放不下的都还在对面。
        device.put("好的.md" to "改过了")
        device.sync()
        assertEquals(listOf(5, "改过了", "太长"), listOf(server.all.size, server.all["好的.md"], server.all[long]))
    }

    /** 名字看起来一样、编码不同的两篇，仓库里放得下。只落一篇，说出来，另一篇原样在对面。 */
    @Test
    fun 两个名字看起来一样的都不丢() = test {
        val (composed, apart) = "R\u00e9sum\u00e9.md" to "Re\u0301sume\u0301.md"
        val server = git()
        server.commit(composed to "甲写的", apart to "乙写的")
        val device = rig(server)
        assertContains(device.sync().troubles.values.single(), "看起来一样")
        val (name, text) = device.disk.all().entries.single()
        val before = server.tree()
        device.put(name to "$text，又改了")
        device.sync()
        val after = server.tree()
        assertEquals(2, after.size)
        val other = if (text == "甲写的") apart else composed
        assertEquals(before[other], after[other])
        assertEquals("$text，又改了", server.git("show", "main:${if (other == apart) composed else apart}"))
        // 本地删掉的只是自己的那一篇。
        device.disk.file(device.disk.all().keys.single()).delete()
        device.sync(isApproving = true)
        assertTrue(other in server.tree())
    }

    /** 同一秒里改的、大小也一样，看编号就知道变了。 */
    @Test
    fun 大小一样的改动也看得到() = test {
        val server = git()
        val (one, two) = rig(server) to rig(server, "手机")
        one.put("清单.md" to "买 1 斤苹果\n\n买 1 斤梨\n")
        fine(one)
        fine(two)
        two.put("清单.md" to "买 9 斤苹果\n\n买 1 斤梨\n")
        fine(two)
        one.put("清单.md" to "买 1 斤苹果\n\n买 5 斤梨\n")
        fine(one)
        fine(two)
        assertEquals("买 9 斤苹果\n\n买 5 斤梨\n", server.all["清单.md"])
        assertEquals(one.disk.all(), two.disk.all())
    }

    @Test
    fun 对面不会只给目录也同步得了() = test {
        val server = git()
        server.git("config", "uploadpack.allowFilter", "false")
        val (one, two) = rig(server) to rig(server, "手机")
        for (at in 0 until 12) one.put("$at.md" to "第 $at 篇")
        fine(one)
        server.forgetRequests()
        fine(two)
        // 文件跟着目录一起来了，不用再要一遍。
        assertEquals(0, server.blobs)
        assertEquals(server.all, two.disk.all())
        two.put("3.md" to "手机改的")
        fine(two)
        fine(one)
        assertEquals("手机改的", one.disk.text("3.md"))
    }

    @Test
    fun 还没到推的时候只取不传本地的一样不动() = test {
        val server = git()
        val (one, two) = rig(server) to rig(server, "手机")
        for (name in listOf("一.md", "二.md", "三.md", "四.md", "五.md")) one.put(name to lines(1, 5) + name)
        fine(one)
        fine(two)
        two.put("一.md" to "手机写在前面\n\n" + two.disk.text("一.md"), "六.md" to "手机的新的一篇")
        fine(two)
        val before = server.head()

        one.put("一.md" to one.disk.text("一.md") + "\n\n书房写在后面", "七.md" to "书房的新的一篇")
        one.disk.file("二.md").delete()
        one.disk.move("三.md", "新三.md")
        server.forgetRequests()
        assertTrue(fine(one.sync(isHolding = true)).isWaiting)
        assertEquals(before to 0, server.head() to server.pushes)
        // 对面的进来了，本地删的、改名的没有被补回来。
        assertEquals(
            mapOf(
                "一.md" to "手机写在前面\n\n" + lines(1, 5) + "一.md\n\n书房写在后面", "四.md" to lines(1, 5) + "四.md", "五.md" to lines(1, 5) + "五.md",
                "六.md" to "手机的新的一篇", "七.md" to "书房的新的一篇", "新三.md" to lines(1, 5) + "三.md",
            ),
            one.disk.all(),
        )
        fine(one)
        assertEquals(one.disk.all(), server.all)
        // 攒着的一次推完。
        assertEquals(1, server.pushes)
        assertFalse(one.sync(isHolding = true).isWaiting)
    }

    /** 两千篇，四十个文件夹。次数是死的，时间印出来看。 */
    @Test
    fun 两千篇问几次() = test {
        for (format in formats) {
            val server = git(format)
            val (one, two) = rig(server, width = 4) to rig(server, "手机", width = 4)
            for (at in 0 until 2_000) one.put("第 ${at % 40} 夹/$at.md" to "# 第 $at 篇\n\n${lines(at, at + 20)}")
            suspend fun turn(what: String, device: Rig, asks: Int) {
                server.forgetRequests()
                val began = System.nanoTime()
                fine(device)
                val used = (System.nanoTime() - began) / 1_000_000
                println("## $format $what：$used 毫秒，${server.requests.size} 次请求，发出 ${server.requests.sumOf { it.size } / 1024} KB")
                assertTrue(server.requests.size <= asks, "$what：${server.requests.size} 次")
            }
            // 碰一次壁、打两次招呼、看三次分支、推一次。
            turn("第一次推", one, asks = 8)
            assertEquals(2_000 to 1, server.tree().size to server.count())
            // 前面那几次以外，目录一次，内容每次两百篇。
            turn("第一次取", two, asks = 16)
            assertEquals(one.disk.all(), two.disk.all())
            turn("没有变化", one, asks = 1)
            turn("没有变化", two, asks = 1)
            one.put("第 7 夹/7.md" to "改了一篇")
            turn("推一篇", one, asks = 4)
            turn("取一篇", two, asks = 3)
            assertEquals("改了一篇", two.disk.text("第 7 夹/7.md"))
            server.check()
            println("## 放在 ${java.nio.file.Files.getFileStore(one.disk.root.toPath()).type()} 上")
        }
    }
}
