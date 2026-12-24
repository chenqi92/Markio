package com.welape.markio

import com.welape.markio.library.FileLibrary
import com.welape.markio.library.SecretStore
import com.welape.markio.library.Trees
import java.io.File
import kotlin.io.path.createTempDirectory
import kotlinx.coroutines.runBlocking

/** 真的资料库，放在一个临时的文件夹里：写下的字真的到了磁盘上。用完要 [close]。 */
class Shed(private val trees: Trees = Trees { error("没有挑过文件夹") }) {
    private val base = createTempDirectory("markio").toFile()
    var library = open()
        private set

    /** 头一处来源在磁盘上的位置。 */
    val room: File = runBlocking { library.addOwn("随手记"); base.resolve("files/随手记") }
    val place get() = runBlocking { library.places().first().id }

    private fun open() = FileLibrary(base.resolve("home"), base.resolve("files"), "手机", PlainSecrets(), trees)

    fun put(path: String, data: ByteArray) = room.resolve(path).apply { parentFile.mkdirs() }.writeBytes(data)
    fun put(path: String, text: String) = put(path, text.toByteArray())

    /** 磁盘上放好了，请资料库看一遍。 */
    fun look() = runBlocking { library.refresh(place) }
    fun stage(isDark: Boolean = false, skin: String = "native") = Stagehand(skin, isDark, shelf = library).also { stage ->
        look()
        stage.wait("载入") { stage.model.isLoaded }
    }

    /** 应用整个重来。 */
    fun again() {
        runBlocking { library.stop() }
        library = open()
    }

    fun close() {
        runBlocking { library.stop() }
        base.deleteRecursively()
    }
}

class PlainSecrets : SecretStore {
    private val kept = HashMap<String, String>()
    override fun secret(name: String) = kept[name]
    override fun set(secret: String?, name: String) { if (secret == null) kept.remove(name) else kept[name] = secret }
}
