package com.welape.markio

import android.app.Application
import android.os.Build
import com.welape.markio.design.CoverArt
import com.welape.markio.design.Skin
import com.welape.markio.model.AppModel
import com.welape.markio.platform.KeystoreSecrets
import com.welape.markio.platform.SavedMemory
import com.welape.markio.platform.TreeOpener
import com.welape.markio.library.FileLibrary
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob

/** 资料库跟着进程活着，转屏、折叠屏开合都不重来。 */
class MarkioApp : Application() {
    val memory by lazy { SavedMemory(this) }
    val skins by lazy { assets.list("themes").orEmpty().map { Skin.parse(read("themes/$it")) }.sortedBy(Skin::order) }
    val covers by lazy { CoverArt(read("covers.json")) }

    val model by lazy {
        val library = FileLibrary(
            home = filesDir.resolve("home"),
            // 用数据线拿得到，不锁在应用里面。
            files = getExternalFilesDir(null) ?: filesDir.resolve("files"),
            device = Build.MODEL, secrets = KeystoreSecrets(this), trees = TreeOpener(this),
        )
        AppModel(library, memory, CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate))
    }

    private fun read(path: String) = assets.open(path).bufferedReader().use { it.readText() }
}
