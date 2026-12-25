package com.welape.markio

import android.app.Application
import android.os.Build
import com.welape.markio.ai.Assistant
import com.welape.markio.design.CoverArt
import com.welape.markio.drawing.WebArtist
import com.welape.markio.design.Skin
import com.welape.markio.library.FileLibrary
import com.welape.markio.model.AppModel
import com.welape.markio.platform.KeystoreSecrets
import com.welape.markio.platform.LocalAccess
import com.welape.markio.platform.SavedMemory
import com.welape.markio.platform.TreeOpener
import com.welape.markio.platform.watchNetwork
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob

/** 资料库跟着进程活着，转屏、折叠屏开合都不重来。 */
class MarkioApp : Application() {
    val memory by lazy { SavedMemory(this) }
    val skins by lazy { assets.list("themes").orEmpty().map { Skin.parse(read("themes/$it")) }.sortedBy(Skin::order) }
    val covers by lazy { CoverArt(read("covers.json")) }

    val model by lazy { makeModel() }

    fun makeWindowModel(): AppModel = makeModel()

    private fun makeModel(): AppModel {
        val home = filesDir.resolve("home")
        val secrets = KeystoreSecrets(this)
        val library = if (::sharedLibrary.isInitialized) sharedLibrary else FileLibrary(
            home = home,
            // 用数据线拿得到，不锁在应用里面。
            files = getExternalFilesDir(null) ?: filesDir.resolve("files"),
            device = Build.MODEL, secrets = secrets, trees = TreeOpener(this),
            mayReachLocal = { LocalAccess.isAllowed(this) },
        ).also { sharedLibrary = it }
        return AppModel(library, memory, CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate), Assistant(home, secrets) { LocalAccess.isAllowed(this) }, WebArtist(this)).also { watchNetwork(it::online) }
    }

    private lateinit var sharedLibrary: FileLibrary

    private fun read(path: String) = assets.open(path).bufferedReader().use { it.readText() }
}
