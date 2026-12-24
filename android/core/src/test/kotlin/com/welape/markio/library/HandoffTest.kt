package com.welape.markio.library

import com.welape.markio.text.Handoff
import com.welape.markio.text.TextCodec
import java.io.ByteArrayOutputStream
import java.nio.file.Files
import java.util.zip.ZipInputStream
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.async

/** 带走几篇：抄出去的离开资料库也用得了，原来的一个字节都不动。 */
class HandoffTest : Bench() {
    private val files = mapOf(
        "项目/周报.md" to "# 周报\n\n![图](图/1.png) ![[1.png]] [[计划#目标]]\n\n```server\npassword: NOPE7391\n```\n\n完\n", "项目/计划.md" to "# 计划\r\n\r\n## 目标\r\n\r\n![](/公用/1.png) [[没带的]]\r\n",
        "项目/图/1.png" to "\u0001\u0002\u0003", "公用/1.png" to "\u0004\u0005\u0006", "没带的.md" to "无关 NOPE", "项目/没用到.png" to "\u0007",
    )

    private suspend fun start() = desk(*files.toList().toTypedArray())
    private suspend fun Desk.plan(vararg paths: String) = library.outgoing(paths.map { card(it).id })

    /** 里面有什么，藏着的也算。 */
    private fun Scratch.names(): List<String> = root.list()!!.sorted()

    @Test
    fun 离开原来的文件夹也看得到() = test {
        val desk = start()
        val out = scratch()
        val plan = desk.plan("项目/周报.md", "项目/计划.md")
        assertEquals(listOf("周报.md", "计划.md", "图/1.png", "附件/1.png"), plan.files.map { it.goal })
        assertEquals(1, plan.secrets)
        assertEquals(listOf(Handoff.Left("项目/计划.md", "[[没带的]]", Handoff.Why.DOC)), plan.left)
        assertEquals(emptyList(), out.names(), "只是看，什么都没写")
        val steps = ArrayList<Int>()
        assertEquals("给同事", desk.library.handOff(plan, out.root.path, "给同事") { done, _ -> steps.add(done) })
        assertEquals(files, desk.folder.all())
        assertEquals(listOf(1, 2, 3, 4), steps)
        assertEquals("# 周报\n\n![图](图/1.png) ![](图/1.png) [计划#目标](计划.md#目标)\n\n完\n", out.text("给同事/周报.md"))
        assertEquals("# 计划\r\n\r\n## 目标\r\n\r\n![](附件/1.png) [[没带的]]\r\n", out.text("给同事/计划.md"))
        assertEquals("\u0001\u0002\u0003" to "\u0004\u0005\u0006", out.text("给同事/图/1.png") to out.text("给同事/附件/1.png"))
        assertTrue(out.all().values.none { "NOPE" in it })
        // 原来的整个搬走，另一台设备当一个新的资料库打开，链接和图都找得到。
        desk.folder.root.renameTo(out.file("搬走了"))
        val other = library(scratch().root)
        val place = other.addFolder(out.file("给同事").path, "给同事").id
        other.refresh(place)
        val report = other.docs().first { it.path == "周报.md" }.id
        assertEquals(listOf("计划.md"), other.follow("计划.md", report).map { it.path })
        assertEquals("图/1.png", other.locate("图/1.png", report))
    }

    @Test
    fun 压缩包里也是一样的() = test {
        val desk = start()
        val bytes = ByteArrayOutputStream()
        assertEquals("给同事", desk.library.handOff(desk.plan("项目/周报.md", "项目/计划.md"), bytes, "给同事"))
        val found = HashMap<String, String>()
        ZipInputStream(bytes.toByteArray().inputStream()).use { zip -> while (true) found[(zip.nextEntry ?: break).name] = String(zip.readBytes()) }
        assertEquals(setOf("给同事/周报.md", "给同事/计划.md", "给同事/图/1.png", "给同事/附件/1.png"), found.keys)
        assertEquals("# 周报\n\n![图](图/1.png) ![](图/1.png) [计划#目标](计划.md#目标)\n\n完\n", found["给同事/周报.md"])
        assertEquals("\u0001\u0002\u0003", found["给同事/图/1.png"])
        assertEquals(files, desk.folder.all())
    }

    @Test
    fun 名字有人用了就编号不并进去() = test {
        val desk = start()
        val out = scratch().also { it.put("别人的", "周报/别人的.txt") }
        val plan = desk.plan("项目/周报.md")
        assertEquals("周报 2", desk.library.handOff(plan, out.root.path, "周报"))
        assertEquals("周报 3", desk.library.handOff(plan, out.root.path, "周报", setOf("项目/图/1.png")))
        assertEquals(setOf("别人的.txt"), out.file("周报").list()!!.toSet())
        assertEquals(files, desk.folder.all())
        assertTrue(out.text("周报 3/图/1.png") == null && "![图](图/1.png)" in out.text("周报 3/周报.md")!!)
    }

    @Test
    fun 出了错和停下来都不留半个() = test {
        val desk = start()
        val out = scratch()
        val plan = desk.plan("项目/周报.md")
        // 看完以后图没了。
        desk.folder.file("项目/图/1.png").delete()
        assertEquals(Trouble.Code.NotFound, reason { desk.library.handOff(plan, out.root.path, "周报") }.code)
        assertEquals(emptyList(), out.names())
        // 抄到一半取消。
        val many = desk("目录.md" to (0 until 300).joinToString("") { "![](图/$it.png)\n" }, *Array(300) { "图/$it.png" to "x".repeat(2000) })
        val whole = many.plan("目录.md")
        assertEquals(301, whole.files.size)
        val job = CompletableDeferred<Job>()
        val work = async(Dispatchers.Default) { many.library.handOff(whole, out.root.path, "一堆") { done, _ -> if (done == 5) kotlinx.coroutines.runBlocking { job.await() }.cancel() } }
        job.complete(work)
        throws<CancellationException> { work.await() }
        until { out.names().isEmpty() }
        assertEquals(301, many.folder.all().size)
    }

    @Test
    fun 不能放进自己的来源里() = test {
        val desk = start()
        val plan = desk.plan("项目/周报.md")
        for (tree in listOf(desk.folder.file("项目").path, desk.folder.root.path)) assertEquals("放到“资料”外面去，不然会当成新的文档", reason { desk.library.handOff(plan, tree, "周报") }.message)
        val own = desk.library.addOwn("随手记")
        assertEquals("放到“随手记”外面去，不然会当成新的文档", reason { desk.library.handOff(plan, desk.home.file("随手记们/随手记").path, "周报") }.message)
        val one = desk.library.create(own.id, "", "甲", "甲").id
        assertEquals("一次只能带同一个来源里的", reason { desk.library.outgoing(listOf(one, desk.card("项目/周报.md").id)) }.message)
        assertEquals(files, desk.folder.all())
    }

    @Test
    fun 编码照旧指到外面去的链接不跟() = test {
        val outside = scratch().also { it.put("外面的", "a.png") }
        val text = TextCodec.encode("甲 ![](图/a.png) ![](b.png)\r\n", TextCodec.Encoding.GB18030)
        val desk = desk()
        desk.folder.put(text, "甲.md")
        desk.folder.put(byteArrayOf(9), "b.png")
        Files.createSymbolicLink(desk.folder.file("图").toPath(), outside.root.toPath())
        desk.library.refresh(desk.place)
        val plan = desk.plan("甲.md")
        assertEquals(listOf("甲.md", "b.png"), plan.files.map { it.path })
        assertEquals(listOf("![](图/a.png)"), plan.left.map { it.link })
        val out = scratch()
        desk.library.handOff(plan, out.root.path, "甲")
        assertEquals(text.toList(), out.file("甲/甲.md").readBytes().toList())
    }
}
