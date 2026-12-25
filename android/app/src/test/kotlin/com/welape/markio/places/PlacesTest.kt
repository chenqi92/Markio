package com.welape.markio.places

import android.Manifest
import android.app.Activity
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import com.welape.markio.MemoryLibrary
import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.library.LocalNetwork
import com.welape.markio.library.Overlap
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID
import com.welape.markio.library.PlaceStatus
import com.welape.markio.library.Progress
import com.welape.markio.library.Rescue
import com.welape.markio.library.Trouble
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.PlaceTask
import com.welape.markio.model.disconnect
import java.time.Instant
import java.util.UUID
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.util.ReflectionHelpers

/** 来源坏了怎么说、怎么修，改名、断开、换文件夹、搬家。 */
@RunWith(RobolectricTestRunner::class)
class PlacesTest : OnScreen() {
    private val library = MemoryLibrary()
    private val nas = Place(UUID(0, 2), "家里", Place.Origin.WebDAV("https://203.0.113.5/dav/%E7%AC%94%E8%AE%B0", "tea"))
    private val card = Place(UUID(0, 3), "存储卡", Place.Origin.Folder("content://com.android.externalstorage.documents/tree/old"))

    private fun stage(vararg places: Place): Stagehand {
        library.places += places
        return Stagehand(shelf = library).also { it.put("茶.md", "茶") }
    }

    // 需要你

    @Test fun troublesStandOnTheShelfInOrder() {
        library.places += nas
        library.statuses[nas.id] = PlaceStatus(trouble = "密码不对", kind = Trouble.Code.BadCredentials)
        val doc = library.put("茶.md", "茶").card
        library.asides[doc.id] = Rescue(doc, "茶水", "茶", "1")
        library.refusal = "没有空间了"
        val stage = Stagehand(shelf = library)
        val said = stage.said()
        assertTrue(said.indexOf("“茶”还没存进去") in 0 until said.indexOf("家里：密码不对"), "$said")

        stage.tap("“茶”还没存进去")
        assertEquals("茶水", stage.page.text.toString())
        assertTrue(stage.isShowing("没存进去"))
    }

    /** 原来那一篇已经没有了的底稿。 */
    private fun orphan() = Rescue(UUID(9, 9), UUID(9, 0), "会议/纪要.md", "纪要", "开场", "", "1", Instant.now()).also { library.asides[it.id] = it }

    @Test fun tappingTwiceWritesOnlyOne() {
        val one = orphan()
        val stage = stage()
        repeat(2) { stage.model.resume(one) }
        stage.pass(600)
        assertEquals("开场", stage.page.text.toString())
        assertEquals(1, library.files.values.count { it.text == "开场" })
        assertTrue(stage.model.rescues.isEmpty())
    }

    @Test fun wordsStillInHandAreNewerThanTheKeptOnes() {
        val stage = stage()
        val doc = stage.put("酒.md", "酒")
        stage.model.show(doc.id); stage.pass(600)
        library.refusal = "没有空间了"
        stage.page.requestFocus(); stage.page.editableText.append("水"); stage.pass(1_200)
        assertEquals("酒水", library.asides[doc.id]?.text)
        // 接着写的连底稿都留不下，退出来以后还在手上。
        library.hasNoRoom = true
        stage.page.editableText.append("花")
        stage.model.back(); stage.pass(600)
        stage.model.trouble = null
        library.files.remove(doc.id)
        stage.model.resume(library.asides.getValue(doc.id)); stage.pass(600)
        assertEquals("酒水花", stage.page.text.toString())
        assertTrue(library.files.values.none { it.text == "酒水" }, "旧的那份不用再写一篇")
    }

    @Test fun offlineForAWhileIsNotATrouble() {
        val stage = stage(nas)
        library.say(nas.id, PlaceStatus(trouble = "连不上", kind = Trouble.Code.Offline, lastSynced = Instant.now()))
        stage.pass(200)
        assertFalse(stage.isShowing("家里：连不上"))
    }

    // 改地址和密码

    @Test fun wrongPasswordIsMendedInPlace() {
        val stage = stage(nas)
        library.say(nas.id, PlaceStatus(trouble = "“家里”密码不对", kind = Trouble.Code.BadCredentials))
        stage.pass(200)
        stage.tap("“家里”密码不对")
        assertEquals("https://203.0.113.5/dav/笔记", stage.filled(ADDRESS))
        assertEquals("tea", stage.filled("用户名"))
        assertFalse(stage.canTap("连接"), "知道不对了，要重新填")
        stage.fill("密码", "新的")
        stage.tap("连接")
        assertTrue("重连 新的" in library.calls)
        assertEquals(nas.origin, library.places[1].origin, "地址没动过，转回去还是原样")
        assertFalse(stage.isShowing("“家里”密码不对"))
        assertNull(stage.model.placing)
    }

    @Test fun addressChangesWithoutThePassword() {
        val stage = stage(nas)
        stage.model.placing = PlaceTask.Mend(nas); stage.pass(600)
        assertFalse(stage.isShowing("名字"))
        assertTrue(stage.canTap("连接"))
        stage.fill(ADDRESS, "203.0.113.6/dav")
        stage.tap("连接")
        assertTrue("重连 " in library.calls)
        assertEquals(Place.Origin.WebDAV("https://203.0.113.6/dav", "tea"), library.places[1].origin)
    }

    // 菜单

    @Test @Config(qualifiers = WIDE) fun menuSaysWhatIsGoingOn() {
        val stage = stage(nas)
        library.unsent = 3
        library.say(nas.id, PlaceStatus(isSyncing = true, progress = Progress(12, 4000)))
        stage.pass(200)
        assertTrue(stage.isShowing("正在同步，12 / 4000"))
        stage.hold("家里")
        for (one in listOf("正在同步，12 / 4000", "现在同步", "改地址和密码…", "改名", "只看不改", "断开")) assertTrue(stage.isShowing(one), one)
        assertFalse(stage.isShowing("搬到手机的文件夹里…"))
        stage.tap("改名")
        stage.fill("家里", "公司")
        stage.tap("改名")
        assertEquals("公司", stage.model.places[1].name)
    }

    @Test fun leavingAsksOnlyWhenSomethingIsNotSent() {
        val stage = stage(nas, card)
        val doc = library.put("酒.md", "酒", nas.id).card
        stage.model.show(doc.id); stage.pass(600)
        library.unsent = 2
        stage.model.disconnect(nas); stage.pass(600)
        assertTrue(stage.isShowing("有 2 个文件还没传上去，断开后只留在这台设备里。"))
        stage.tap("取消")
        assertEquals(3, library.places.size)
        stage.model.disconnect(nas); stage.pass(600)
        stage.tap("断开")
        assertEquals(listOf("随手记", "存储卡"), stage.model.places.map { it.name })
        assertNull(stage.model.doc, "开着的是那里面的，一起退出来")

        library.unsent = 0
        stage.model.disconnect(card); stage.pass(600)
        assertEquals(listOf("随手记"), stage.model.places.map { it.name })
    }

    // 换文件夹、搬家

    private fun Stagehand.pickFolder(tree: String) {
        val asked = shadowOf(activity).nextStartedActivityForResult
        assertEquals(Intent.ACTION_OPEN_DOCUMENT_TREE, asked.intent.action)
        shadowOf(activity).receiveResult(asked.intent, Activity.RESULT_OK, Intent().setData(Uri.parse(tree)))
        pass(600)
    }
    private val held get() = RuntimeEnvironment.getApplication().contentResolver.persistedUriPermissions.map { it.uri.toString() }

    @Test fun wrongFolderIsAskedAboutFirst() {
        val stage = stage(card)
        library.overlap = Overlap(3, 120)
        library.say(card.id, PlaceStatus(trouble = "“存储卡”这个文件夹不在了", kind = Trouble.Code.NotFound))
        stage.pass(200)
        stage.tap("“存储卡”这个文件夹不在了")
        stage.pickFolder(NEW)
        assertTrue(stage.isShowing("这里只找得到 120 篇里的 3 篇，还用这个文件夹吗？"))
        stage.tap("取消")
        assertTrue(library.calls.none { it.startsWith("换到") })
        assertTrue(NEW !in held, "没用上的权限还回去")

        stage.model.placing = PlaceTask.Mend(card); stage.pass(300)
        stage.pickFolder(NEW)
        stage.tap("就用这个")
        assertTrue("换到 $NEW" in library.calls)
        assertTrue(NEW in held)

        library.unsent = 0
        stage.model.disconnect(stage.model.places[1]); stage.pass(600)
        assertTrue(NEW !in held, "断开了就不再占着")
    }

    @Test fun ownFolderMovesIntoThePhone() {
        val stage = stage()
        stage.model.placing = PlaceTask.Rehome(library.place); stage.pass(300)
        stage.pickFolder(NEW)
        assertTrue("搬到 $NEW" in library.calls)
        assertTrue(stage.model.moving.isEmpty())
        assertEquals(Place.Origin.Folder(NEW), stage.model.places[0].origin)
        assertTrue(NEW in held)
    }

    @Test fun folderAlreadyMovedIntoIsNotGivenUp() {
        val library = object : MemoryLibrary() {
            override suspend fun rehome(place: PlaceID, tree: String) = super.rehome(place, tree).also { throw Trouble(Trouble.Code.Other, "旧的没清完") }
        }
        val stage = Stagehand(shelf = library)
        stage.model.placing = PlaceTask.Rehome(library.place); stage.pass(300)
        stage.pickFolder(NEW)
        assertEquals("旧的没清完", stage.model.trouble)
        assertTrue(NEW in held, "已经换过去了，权限还了就什么都打不开")
    }

    // 本地网络

    private fun Stagehand.answer(isAllowed: Boolean) {
        val app = shadowOf(RuntimeEnvironment.getApplication())
        if (isAllowed) app.grantPermissions(Manifest.permission.ACCESS_LOCAL_NETWORK)
        val asked = shadowOf(activity).lastRequestedPermission
        assertEquals(listOf(Manifest.permission.ACCESS_LOCAL_NETWORK), asked.requestedPermissions.toList())
        // 系统弹的那个框收了，才能再问下一次。
        ReflectionHelpers.setField(activity, "mHasCurrentPermissionsRequest", false)
        activity.onRequestPermissionsResult(asked.requestCode, asked.requestedPermissions, intArrayOf(if (isAllowed) 0 else -1))
        pass(600)
    }

    @Test fun homeServerNeedsANod() {
        val stage = stage()
        stage.tap("更多"); stage.tap("添加来源"); stage.tap("WebDAV")
        stage.fill(ADDRESS, "https://192.168.1.8/dav"); stage.fill("用户名", "tea"); stage.fill("密码", "x")
        stage.tap("连接")
        stage.answer(false)
        assertTrue(stage.isShowing(LocalNetwork.BARRED))
        assertEquals(1, library.places.size, "没点头就不去连")
        stage.tap("去设置")
        assertEquals(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, shadowOf(stage.activity).nextStartedActivity.action)

        stage.tap("连接")
        stage.answer(true)
        assertEquals(2, library.places.size)
    }

    @Test fun serverOutsideIsNotAskedAbout() {
        val stage = stage()
        stage.model.placing = PlaceTask.Mend(nas.also(library.places::add)); stage.pass(600)
        stage.tap("连接")
        assertNull(shadowOf(stage.activity).lastRequestedPermission)
        assertTrue("重连 " in library.calls)
    }

    /** 仓库不让写了，点那一行再试一次；家里自己搭的，系统没让连本地网络也一样会问。 */
    @Test fun refusedRepositoryIsTriedAgain() {
        val home = nas.copy(origin = Place.Origin.Git("http://git.local/tea/notes.git", "main"))
        val stage = stage(home)
        val why = "服务器不让写，改成只收了：protected branch hook declined"
        library.say(home.id, PlaceStatus(trouble = why, kind = Trouble.Code.NoPermission, refused = "protected branch hook declined"))
        stage.pass(300)
        stage.tap("家里：$why")
        assertTrue("再试" in library.calls, "${library.calls}")
        assertFalse(stage.isShowing(ADDRESS))

        library.say(home.id, PlaceStatus(trouble = LocalNetwork.BARRED, kind = Trouble.Code.NoPermission))
        stage.pass(300)
        stage.answer(true)
        assertTrue("同步" in library.calls)
    }

    @Test fun connectedBeforeTheUpgradeIsAskedOnce() {
        val home = nas.copy(origin = Place.Origin.WebDAV("http://nas.local/dav", "tea"))
        val stage = stage(home)
        library.say(home.id, PlaceStatus(trouble = LocalNetwork.BARRED, kind = Trouble.Code.NoPermission))
        stage.pass(300)
        stage.answer(false)
        assertTrue(stage.isShowing("家里：${LocalNetwork.BARRED}"))
        library.calls.clear()

        // 自己来点的，再问；点了头马上同步。
        stage.tap("家里：${LocalNetwork.BARRED}")
        stage.answer(true)
        assertTrue("同步" in library.calls)
    }

    // 只看不改

    @Test fun readOnlyPlaceTakesNothing() {
        val stage = stage(nas.copy(isReadOnly = true))
        val doc = library.put("酒/酒.md", "酒", nas.id).card
        stage.put("水.md", "水")
        stage.hold("酒"); assertFalse(stage.isShowing("改名")); assertFalse(stage.isShowing("删除")); stage.back()
        stage.hold("水"); assertTrue(stage.isShowing("改名")); stage.back()
        stage.model.section = Section.OfPlace(nas.id); stage.pass(600)
        assertFalse(stage.canTap("新建"))
        stage.model.show(doc.id); stage.pass(600)
        stage.tap("只看不改")
        stage.tap("改成可以写")
        assertFalse(stage.model.places[1].isReadOnly)
        assertFalse(stage.isShowing("只看不改"))
    }

    @Test fun lockedDocIsCopiedElsewhere() {
        val stage = stage(nas.copy(isReadOnly = true))
        val doc = library.put("酒.md", "酒", nas.id).card
        stage.put("水.md", "水")
        stage.model.show(doc.id); stage.pass(600)
        stage.tap("只看不改"); stage.tap("另存一份"); stage.tap("随手记")
        assertEquals(library.place.id, stage.model.card(stage.model.doc!!)?.place)
        assertEquals("酒", stage.page.text.toString())
        assertFalse(stage.isShowing("只看不改"))
    }

    private companion object {
        const val WIDE = "w1280dp-h800dp-land-hdpi"
        const val NEW = "content://com.android.externalstorage.documents/tree/primary%3A%E7%AC%94%E8%AE%B0"
        const val ADDRESS = "地址，如 https://nas.local/dav/笔记"
    }
}
