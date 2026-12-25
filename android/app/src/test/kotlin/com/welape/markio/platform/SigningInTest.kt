package com.welape.markio.platform

import android.content.ContextWrapper
import android.content.Intent
import android.content.SharedPreferences
import android.net.Uri
import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.library.Trouble
import com.welape.markio.library.signin.Services
import java.io.File
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf

/** 去浏览器里登录，再从网页上回来。 */
@RunWith(RobolectricTestRunner::class)
class SigningInTest : OnScreen() {
    private fun back(address: String) = Intent(Intent.ACTION_VIEW, Uri.parse(address))

    @Test fun onlyTheRegisteredAddressesComeBack() {
        for (one in listOf("com.welape.markio://gitlab?code=a&state=b", "msauth://com.welape.markio/abc%3D?code=a", "db-key://oauth?code=a")) assertEquals(one, back(one).toSignIn())
        for (one in listOf("content://media/1", "https://gitlab.com/?code=a", "file:///a.md")) assertNull(back(one).toSignIn(), one)
        assertNull(Intent(Intent.ACTION_SEND, Uri.parse("com.welape.markio://gitlab?code=a")).toSignIn())
        // 从最近任务里翻出来的旧请求，授权码早就用过了。
        assertNull(back("com.welape.markio://gitlab?code=a").addFlags(Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY).toSignIn())
        // 名单里要回来的地址，都认得出，清单里也都写了。协议名里带着应用编号的，登记了编号才写得进清单。
        val manifest = File("src/main/AndroidManifest.xml").readText()
        for (address in Services.all.mapNotNull { it.redirect }) {
            assertNotNull(back("${address.replace("APP", "key")}?code=a").toSignIn(), address)
            if ("APP" !in address) assertContains(manifest, "<data android:scheme=\"${address.substringBefore(':')}\"")
        }
    }

    @Test fun comingBackReachesTheLibraryAndTheBrowserGetsThePage() {
        val stage = Stagehand()
        stage.model.signedIn("com.welape.markio://gitlab?code=a&state=b")
        stage.pass(200)
        assertEquals(listOf("回来 com.welape.markio://gitlab?code=a&state=b"), stage.library.calls.filter { it.startsWith("回来") })
        // 不是这一次发起的，什么都不说。
        assertNull(stage.model.grant)
        assertNull(stage.model.trouble)

        stage.model.act { stage.model.signIn(Services.find("gitlab")!!, "我的", stage.activity) }
        stage.pass(200)
        val page = assertNotNull(shadowOf(RuntimeEnvironment.getApplication()).nextStartedActivity)
        assertEquals(Intent.ACTION_VIEW, page.action)
        assertTrue("${page.data}".startsWith("https://gitlab.com/oauth/authorize"), "${page.data}")
    }

    /** 没有浏览器的设备（公司管着的、工作资料里的）：说人话，也不留着一次等不到的登录。 */
    @Test fun noBrowserIsSaidInWords() {
        val stage = Stagehand()
        shadowOf(RuntimeEnvironment.getApplication()).checkActivities(true)
        stage.model.act { stage.model.signIn(Services.find("gitlab")!!, "我的", stage.activity) }
        stage.pass(200)
        assertEquals("这台设备上没有能打开网页的浏览器", stage.model.trouble)
        assertEquals(listOf("登录 gitlab", "不登了"), stage.library.calls.filter { "登" in it })
    }

    /** 没存进去却不说，换来的新令牌就丢了，旧的又已经作废。 */
    @Test fun secretsNotWrittenAreNotSilent() {
        val app = RuntimeEnvironment.getApplication()
        // 电脑上没有系统的密钥库。
        assertEquals("系统的密钥库这会儿用不了", assertFailsWith<Trouble> { KeystoreSecrets(app).set("令牌", "一处") }.message)
        val full = object : ContextWrapper(app) {
            override fun getSharedPreferences(name: String, mode: Int): SharedPreferences {
                val real = super.getSharedPreferences(name, mode)
                return object : SharedPreferences by real {
                    override fun edit(): SharedPreferences.Editor = object : SharedPreferences.Editor by real.edit() {
                        override fun commit() = false
                    }
                }
            }
        }
        assertContains(assertFailsWith<Trouble> { KeystoreSecrets(full).set(null, "一处") }.message, "没存下来")
        KeystoreSecrets(app).set(null, "一处")
        assertNull(KeystoreSecrets(app).secret("一处"))
    }
}
