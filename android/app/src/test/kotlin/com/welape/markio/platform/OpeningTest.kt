package com.welape.markio.platform

import android.content.Intent
import android.content.IntentFilter
import android.net.Uri
import android.os.PatternMatcher
import android.provider.DocumentsContract
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.editor.Editor
import java.io.File
import javax.xml.parsers.DocumentBuilderFactory
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.w3c.dom.Element

/** 从文件管理器、别的应用、系统选择器里打开一个文件。 */
@RunWith(RobolectricTestRunner::class)
class OpeningTest : OnScreen() {
    @get:Rule val folder = TemporaryFolder()
    private val app = RuntimeEnvironment.getApplication()
    private val shed by lazy { Shed(TreeOpener(app)) }
    private val resolver get() = app.contentResolver

    @Before fun install() = FakeDocuments.install(folder.root)
    @AfterTest fun clean() = shed.close()

    private fun address(path: String): Uri = DocumentsContract.buildDocumentUri(FakeDocuments.PHONE, "primary:$path")
    private fun put(path: String, text: String) = folder.root.resolve(path).apply { parentFile.mkdirs(); writeText(text) }
    private fun give(uri: Uri) = app.grantUriPermission(app.packageName, uri, Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION)
    private val Stagehand.editor get() = model.doc?.let(model.keeping::find) as? Editor
    private fun Stagehand.open(uri: Uri, isVisit: Boolean = true) {
        give(uri)
        model.open(uri, resolver, isVisit)
        wait("打开 $uri") { editor != null }
    }

    @Test fun looseFileOpensSavesAndLeavesNothingBeside() {
        val file = put("下载/会议 纪要（终稿）.md", "一\n")
        val stage = shed.stage()
        val uri = address("下载/会议 纪要（终稿）.md")
        stage.open(uri)
        assertEquals("一\n", stage.page.text.toString())
        assertEquals("会议 纪要（终稿）.md", stage.model.find(stage.model.doc!!)?.file)
        assertTrue(stage.editor!!.card.isLoose)
        stage.wait("能写") { !stage.editor!!.isLocked }
        stage.page.requestFocus(); stage.page.editableText.append("二")
        stage.wait("存回去") { file.readText() == "一\n二" }
        assertEquals(listOf("会议 纪要（终稿）.md"), file.parentFile.list()!!.toList(), "旁边什么都没多")
        assertEquals(listOf("会议 纪要（终稿）"), stage.model.files.recents.filter { it.place == null }.map { it.name })

        // 没有地方放图，也不管它叫什么。
        stage.tap("更多")
        assertFalse(stage.isShowing("插入图片")); assertFalse(stage.isShowing("改名")); assertTrue(stage.isShowing("另存为…"))
    }

    @Test fun permissionIsKeptAndGivenBackLater() {
        put("下载/一.md", "一")
        val stage = shed.stage()
        stage.open(address("下载/一.md"))
        assertEquals(listOf(address("下载/一.md")), resolver.persistedUriPermissions.map { it.uri })
        stage.model.files.forgetRecent(stage.model.doc!!); stage.pass(300)
        resolver.tidy(stage.model)
        assertTrue(resolver.persistedUriPermissions.isEmpty())
    }

    @Test fun fileInsideAnOpenSourceIsThatVeryDoc() {
        put("笔记/茶/水.md", "# 水\n")
        val stage = shed.stage()
        val tree = DocumentsContract.buildTreeDocumentUri(FakeDocuments.PHONE, "primary:笔记")
        runBlocking { shed.library.addFolder("$tree", "笔记") }
        stage.wait("列出来") { stage.model.docs.any { it.name == "水" } }
        stage.open(address("笔记/茶/水.md"))
        assertEquals(stage.model.docs.first { it.name == "水" }.id, stage.model.doc)
        assertFalse(stage.editor!!.card.isLoose)
        assertEquals(1, stage.model.files.recents.size)
    }

    @Test fun plainTextWithSpacesAndChineseOpensAsText() {
        put("下载/服务 日志.log", "# 不是标题\n")
        val stage = shed.stage()
        stage.open(address("下载/服务 日志.log"))
        assertTrue(stage.editor!!.draft.isPlain)
    }

    @Test fun revokedGrantAsksToPickAgain() {
        put("下载/一.md", "一")
        val stage = shed.stage()
        stage.open(address("下载/一.md"))
        val doc = stage.model.doc
        stage.model.back(); stage.pass(800)
        FakeDocuments.isShut = true
        stage.model.act { stage.model.reopen(stage.model.files.recents.first()) }
        stage.wait("说没有权限") { stage.canTap("重新选一次") }
        assertNull(stage.model.doc, "不留一张空白的纸")
        assertTrue("没有权限" in stage.model.trouble.orEmpty())
        stage.tap("重新选一次")
        val asked = shadowOf(stage.activity).nextStartedActivityForResult ?: error("没有去挑")
        assertEquals(Intent.ACTION_OPEN_DOCUMENT, asked.intent.action)
        assertEquals(address("下载/一.md"), asked.intent.getParcelableExtra(DocumentsContract.EXTRA_INITIAL_URI, Uri::class.java))
        // 再挑一次，还是那一篇。
        FakeDocuments.isShut = false
        shadowOf(stage.activity).receiveResult(asked.intent, android.app.Activity.RESULT_OK, Intent().setData(address("下载/一.md")))
        stage.wait("又打开了") { stage.model.doc == doc && stage.editor != null }
    }

    @Test fun missingFileSaysSo() {
        val stage = shed.stage()
        stage.model.open(address("下载/没有.md"), resolver)
        stage.wait("说一声") { stage.model.trouble != null }
        assertNull(stage.model.doc)
    }

    @Test fun saveAsWritesANewFileAndOpensIt() {
        val old = put("下载/一.md", "一")
        put("下载/二.md", "")
        val stage = shed.stage()
        stage.open(address("下载/一.md"))
        stage.page.requestFocus(); stage.page.editableText.append("新的")
        val goal = address("下载/二.md").also(::give)
        val first = stage.model.doc
        stage.model.saveAs(goal, stage.activity)
        stage.wait("写好并打开") { folder.root.resolve("下载/二.md").readText() == "一新的" && stage.model.doc != first && stage.editor?.card?.file == "二.md" }
        stage.pass(1_200)
        assertEquals("一新的", old.readText(), "原来那一篇照样存自己的")
    }

    @Test fun manifestMatchesTextAndMarkdownOnly() {
        fun offered(name: String, type: String?) = filters().any { filter ->
            val uri = Uri.parse("content://com.example.files/root/" + Uri.encode(name))
            filter.match(Intent.ACTION_VIEW, type, "content", uri, setOf(Intent.CATEGORY_DEFAULT), "测试") >= 0
        }
        for (name in listOf("茶.md", "会议 纪要.md", "a.b.c.markdown")) {
            assertTrue(offered(name, "text/markdown"), name)
            assertTrue(offered(name, "application/octet-stream"), name)
        }
        assertTrue(offered("日志 1.log", "text/plain")); assertTrue(offered("a.json", "application/json"))
        assertFalse(offered("图.png", "image/png")); assertFalse(offered("包.zip", "application/zip")); assertFalse(offered("包.zip", "application/octet-stream"))
    }

    /** 分享只收文字和图。收得了分享，不等于点开图片时也冒出来。 */
    @Test fun manifestTakesSharedTextAndPicturesOnly() {
        fun takes(action: String, type: String) = filters().any { it.match(action, type, null, null, setOf(Intent.CATEGORY_DEFAULT), "测试") >= 0 }
        for (action in listOf(Intent.ACTION_SEND, Intent.ACTION_SEND_MULTIPLE)) {
            for (type in listOf("text/plain", "text/markdown", "image/png", "image/heic", "image/*")) assertTrue(takes(action, type), "$action $type")
            for (type in listOf("application/pdf", "video/mp4", "text/x-vcard", "application/zip")) assertFalse(takes(action, type), "$action $type")
        }
        for (one in elements("intent-filter")) {
            val actions = one.children("action").map { it.getAttribute("android:name") }
            assertTrue(actions.none { it == Intent.ACTION_SEND } || actions.none { it == Intent.ACTION_VIEW || it == Intent.ACTION_EDIT }, "分开写，互不沾边")
            val categories = if (Intent.ACTION_MAIN in actions) listOf(Intent.CATEGORY_LAUNCHER) else if (one.isReturn) listOf(Intent.CATEGORY_DEFAULT, Intent.CATEGORY_BROWSABLE) else listOf(Intent.CATEGORY_DEFAULT)
            assertEquals(categories, one.children("category").map { it.getAttribute("android:name") })
        }
    }

    /** 清单里写了自己开得了什么，但不抢着当默认的。 */
    @Test fun manifestDoesNotGrabTheDefault() {
        for (one in elements("intent-filter")) {
            assertEquals("", one.getAttribute("android:priority")); assertEquals("", one.getAttribute("android:autoVerify"))
            val categories = one.children("category").map { it.getAttribute("android:name") }
            assertFalse("android.intent.category.HOME" in categories)
            // 网页只叫得动登录回来的那一下，不能让它打开文件、往里分享。
            assertEquals(one.isReturn, Intent.CATEGORY_BROWSABLE in categories)
        }
        assertEquals(2, elements("intent-filter").count { it.isReturn })
        // 从外面点开也还是这一个窗口，两边不会各拿着一份在写。
        assertEquals("singleTask", elements("activity").single().getAttribute("android:launchMode"))
        assertEquals("false", elements("provider").single().getAttribute("android:exported"))
    }

    @Test fun oldRequestsFromTheTaskListAreIgnored() {
        val intent = Intent(Intent.ACTION_VIEW, address("下载/一.md"))
        assertNotNull(intent.toOpen())
        assertNull(Intent(intent).addFlags(Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY).toOpen())
        assertNull(Intent(Intent.ACTION_VIEW, Uri.parse("https://example.com/a.md")).toOpen())
        assertNull(Intent(Intent.ACTION_MAIN).toOpen())
    }

    private fun elements(name: String): List<Element> {
        val root = DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(File("src/main/AndroidManifest.xml")).documentElement
        return root.getElementsByTagName(name).let { all -> List(all.length) { all.item(it) as Element } }
    }
    private fun Element.children(name: String) = getElementsByTagName(name).let { all -> List(all.length) { all.item(it) as Element } }

    /** 在网页上登录好了，回来的那一种：只认自己的协议名。 */
    private val Element.isReturn get() = children("action").map { it.getAttribute("android:name") } == listOf(Intent.ACTION_VIEW) && children("data").let { all ->
        all.isNotEmpty() && all.all { it.getAttribute("android:scheme") == "com.welape.markio" || it.getAttribute("android:scheme") == "msauth" && it.getAttribute("android:host") == "com.welape.markio" }
    }

    private fun filters() = elements("intent-filter").map { one ->
        IntentFilter().apply {
            one.children("action").forEach { addAction(it.getAttribute("android:name")) }
            one.children("category").forEach { addCategory(it.getAttribute("android:name")) }
            for (data in one.children("data")) {
                data.getAttribute("android:scheme").ifEmpty { null }?.let(::addDataScheme)
                data.getAttribute("android:mimeType").ifEmpty { null }?.let(::addDataType)
                data.getAttribute("android:host").ifEmpty { null }?.let { addDataAuthority(it, null) }
                data.getAttribute("android:pathPattern").ifEmpty { null }?.let { addDataPath(it.replace("\\\\", "\\"), PatternMatcher.PATTERN_SIMPLE_GLOB) }
            }
        }
    }
}
