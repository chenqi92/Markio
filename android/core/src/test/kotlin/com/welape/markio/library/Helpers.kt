package com.welape.markio.library

import java.io.File
import java.nio.file.Files
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import kotlin.test.AfterTest
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.fail
import kotlin.time.Duration.Companion.minutes
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout

/** 用完就删的文件夹。 */
class Scratch : AutoCloseable {
    val root: File = Files.createTempDirectory(File("/dev/shm").takeIf { it.canWrite() }?.toPath() ?: File(System.getProperty("java.io.tmpdir")).toPath(), "markio-").toFile()

    fun file(path: String) = File(root, path)
    fun put(text: String, path: String) = put(text.toByteArray(), path)

    fun put(data: ByteArray, path: String) {
        file(path).parentFile.mkdirs()
        file(path).writeBytes(data)
    }

    fun text(path: String): String? = file(path).takeIf { it.isFile }?.readText()

    /** 看得见的文件，和它们的内容。 */
    fun all(): Map<String, String> = Folder(DiskTree(root.toPath())).list().items.associate { it.path to file(it.path).readText() }

    fun move(from: String, to: File) {
        to.parentFile.mkdirs()
        Files.move(file(from).toPath(), to.toPath())
    }

    fun move(from: String, to: String) = move(from, file(to))

    override fun close() {
        root.deleteRecursively()
    }
}

class Secrets : SecretStore {
    val all = ConcurrentHashMap<String, String>()
    override fun secret(name: String): String? = all[name]
    override fun set(secret: String?, name: String) {
        if (secret == null) all.remove(name) else all[name] = secret
    }
}

/** 普通文件夹；单独打开一个文件，也只碰那一个。 */
val disks = object : Trees {
    override fun open(tree: String) = DiskTree(File(tree).toPath())

    override fun file(address: String): LoneFile = object : LoneFile {
        private val file = File(address)
        private val folder = DiskTree(file.parentFile.toPath())
        override fun look() = folder.look(file.name)
        override fun read() = folder.read(file.name)
        override fun replace(data: ByteArray) = folder.replace(file.name, data)
    }
}

/** 哪也连不上。 */
internal val nowhere = Transport { throw Trouble(Trouble.Code.Offline, "没有连上网络") }

/** 测试用的东西都从这里借，用完一起收。 */
abstract class Bench {
    private val closing = ArrayList<suspend () -> Unit>()

    fun scratch() = Scratch().also { closing.add { it.close() } }

    /** 开着的文件不能先删，后借的先还。 */
    @AfterTest
    fun tidy() = runBlocking { for (one in closing.reversed()) one() }

    fun closeLater(work: suspend () -> Unit) {
        closing.add(work)
    }

    fun test(work: suspend CoroutineScope.() -> Unit) = runBlocking { withTimeout(2.minutes) { work() } }

    internal fun library(
        home: File, files: File? = null, secrets: SecretStore = Secrets(), trees: Trees = disks, transport: Transport = nowhere, pace: Pace = Pace(),
    ) = FileLibrary(home, files ?: File(home, "随手记们"), "书房", secrets, trees, transport, pace).also { closeLater { it.close() } }

    /** 说好要听到的那件事。先听上，再去做，做完等它。 */
    fun CoroutineScope.hearing(library: FileLibrary, event: LibraryEvent) = async(start = CoroutineStart.UNDISPATCHED) { library.events.first { it == event } }

    suspend fun desk(vararg files: Pair<String, String>, trees: Trees = disks): Desk {
        val (home, folder) = scratch() to scratch()
        for ((path, text) in files) folder.put(text, path)
        val library = library(home.root, trees = trees)
        val place = library.addFolder(folder.root.path, "资料").id
        library.refresh(place)
        return Desk(home, folder, library, place)
    }
}

/** 一个来源、一处资料库。 */
class Desk(val home: Scratch, val folder: Scratch, val library: FileLibrary, val place: PlaceID) {
    suspend fun card(path: String): DocCard = assertNotNull(library.docs().firstOrNull { it.path == path }, "没有 $path")
    suspend fun paths(): List<String> = library.docs().map { it.path }.sorted()

    /** 打开、改、存，像编辑器那样。 */
    suspend fun edit(path: String, text: String) {
        val id = card(path).id
        assertIs<SaveResult.Written>(library.save(id, text, library.open(id).version))
    }
}

/** 说好要抛的那种错。返回它，好接着看。 */
internal inline fun <reified T : Throwable> throws(work: () -> Unit): T {
    try {
        work()
    } catch (error: Throwable) {
        return error as? T ?: throw error
    }
    fail("该抛 ${T::class.simpleName}，没有抛")
}

/** 没做成的原因。对面明说不收的，和断了、看不懂的，都换成能给人看的那一种。 */
internal suspend fun reason(work: suspend () -> Unit): Trouble = try {
    work()
    fail("该不成，却成了")
} catch (trouble: Trouble) {
    trouble
} catch (refused: Refused) {
    refused.trouble
}

/** 等到成了为止。 */
internal suspend fun until(isDone: suspend () -> Boolean) {
    while (!isDone()) delay(10)
}

internal fun version(text: String) = Digest.version(text.toByteArray())
