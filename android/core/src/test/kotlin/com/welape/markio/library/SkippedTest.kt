package com.welape.markio.library

import com.welape.markio.text.cases
import java.time.Instant
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** 不归我们管的：系统和 NAS 留下的，代码工程里的依赖和产物。 */
class SkippedTest : Bench() {
    @Test
    fun 哪些不管几端说得一样() {
        val cases = cases("skipped.json", setOf("paths", "hidden", "aside"))
        assertTrue(cases.size >= 8)
        for (case in cases) {
            val paths = case.strings("paths")
            assertEquals(case.strings("hidden"), paths.filter(Skipped::hidesPath), case.name)
            assertEquals(case.strings("aside").toSet(), Skipped.aside(paths), case.name)
        }
    }

    @Test
    fun 系统留下的不进书架也不传() = test {
        for (server in listOf(FakeDAV(), FakeS3())) {
            val rig = Rig(this@SkippedTest, server)
            for (path in listOf("读书/@eaDir/茶.md", "#recycle/旧.md", "图/Thumbs.db", "desktop.ini")) {
                rig.put(path to "这台的")
                server.put("对面的", path)
            }
            rig.put("读书/茶.md" to "春茶")
            server.put("黄酒", "酒.md")
            val report = rig.sync()
            assertEquals(emptyMap<String, String>(), report.troubles)
            assertEquals(mapOf("读书/茶.md" to "春茶", "酒.md" to "黄酒"), rig.disk.all())
            assertEquals("这台的", rig.disk.text("读书/@eaDir/茶.md"))
            assertEquals("对面的", server.all["读书/@eaDir/茶.md"])
        }
    }

    @Test
    fun 以前同步过的两边都留着() = test {
        for (server in listOf(FakeDAV(), FakeS3())) {
            val rig = Rig(this@SkippedTest, server)
            rig.put("茶.md" to "春茶", "a.md" to "旧的")
            server.put("旧的", "a.md")
            rig.sync()
            // 从前的版本把这些也同步了下来，记着是说好的。
            rig.books { ledger ->
                val old = ledger.bases().getValue("a.md")
                ledger.agree(old.copy(path = "#recycle/a.md", there = "#recycle/a.md"), null)
                ledger.leave("#recycle/a.md")
            }
            rig.put("#recycle/a.md" to "旧的")
            server.put("旧的", "#recycle/a.md")
            server.forgetRequests()
            repeat(2) { assertEquals(emptyList(), rig.sync().held) }
            assertEquals("旧的", rig.disk.text("#recycle/a.md"))
            assertEquals("旧的", server.all["#recycle/a.md"])
            assertTrue(server.requests.none { it.method == "DELETE" })
            rig.books { assertEquals(setOf("茶.md", "a.md"), it.bases().keys) }
            // 本地那份后来不见了，也不跟着去删对面的。
            rig.disk.file("#recycle/a.md").delete()
            rig.sync()
            assertEquals("旧的", server.all["#recycle/a.md"])
        }
    }

    @Test
    fun 工程里的产物照样同步只是不进书架() = test {
        val server = FakeDAV()
        val library = library(scratch().root, transport = server)
        for ((path, text) in site) server.put(text, path)
        val place = library.addRemote("家里", Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈"), "密码").id
        library.refresh(place)
        assertEquals(setOf("站点/说明.md", "生活/build/健身计划.md"), library.docs().map { it.path }.toSet())
        assertEquals("- [ ] 装依赖 #包\n", String(library.read("站点/node_modules/甲/README.md", place)))
        assertEquals(emptyList(), library.search("装依赖"))
        assertEquals(listOf("跑步"), library.todos().map { it.text })
        assertEquals(emptyList(), library.docs("包"))
        library.save(library.docs().first { it.path == "站点/说明.md" }.id, "改过 [[README]]", version(site.getValue("站点/说明.md")))
        assertEquals(emptyList(), library.follow("README", library.docs().first { it.path == "站点/说明.md" }.id))
        library.refresh(place)
        assertEquals("改过 [[README]]", server.all["站点/说明.md"])
    }

    @Test
    fun 已经进了书架的要拿下来() = test {
        val desk = desk(*(site - "站点/package.json" - "站点/node_modules/甲/README.md").toList().toTypedArray())
        assertEquals(listOf("生活/build/健身计划.md", "站点/dist/首页.md", "站点/说明.md"), desk.paths())
        val id = desk.card("站点/dist/首页.md").id
        // 放进工程文件，旁边的产物就不算文档了。文件一直都在。
        desk.folder.put("{}", "站点/package.json")
        desk.library.refresh(desk.place)
        assertEquals(listOf("生活/build/健身计划.md", "站点/说明.md"), desk.paths())
        assertEquals(emptyList(), desk.library.search("首页"))
        assertEquals("首页", desk.folder.text("站点/dist/首页.md"))
        desk.folder.file("站点/package.json").delete()
        desk.library.refresh(desk.place)
        assertEquals(id, desk.card("站点/dist/首页.md").id, "回来了还是原来那一篇")
    }

    @Test
    fun 从前进了书架的回收站也拿下来() = test {
        val desk = desk("茶.md" to "春茶", "#recycle/旧.md" to "旧的")
        val catalog = desk.library.sites.records.catalog
        catalog.note(Folder.Item("#recycle/旧.md", 6, "旧的样子", Instant.now()), Reading("旧的".toByteArray()), desk.place)
        assertEquals(2, desk.paths().size)
        desk.library.refresh(desk.place)
        assertEquals(listOf("茶.md"), desk.paths())
        assertEquals("旧的", desk.folder.text("#recycle/旧.md"))
        assertEquals(Trouble.Code.InvalidName, throws<Trouble> { desk.library.create(desk.place, "#recycle", "新的", "") }.code, "放进去就看不见了，不让放")
    }

    private companion object {
        val site = mapOf(
            "站点/package.json" to "{}", "站点/说明.md" to "怎么装", "站点/dist/首页.md" to "首页", "站点/node_modules/甲/README.md" to "- [ ] 装依赖 #包\n",
            "生活/build/健身计划.md" to "- [ ] 跑步\n",
        )
    }
}
