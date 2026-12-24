package com.welape.markio.model

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.library.DocID
import com.welape.markio.library.Library
import com.welape.markio.library.Outgoing
import com.welape.markio.library.Progress
import com.welape.markio.library.Trouble
import com.welape.markio.text.Handoff
import java.io.File
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch

/** 带走一份：选中的几篇抄成一个普通的文件夹或者压缩包，离开这个资料库也看得到图、点得开链接。 */
@Stable
class Parcel(private val library: Library, private val docs: List<DocID>, val name: String, private val scope: CoroutineScope) {
    var plan by mutableStateOf<Outgoing?>(null); private set
    var withLinked by mutableStateOf(false); private set

    /** 去掉不带的附件。 */
    var leaving by mutableStateOf(emptySet<String>()); private set

    /** 抄到第几个了，空的是没在抄。 */
    var step by mutableStateOf<Progress?>(null); private set
    var trouble by mutableStateOf<String?>(null); private set
    private var work: Job? = null

    val files get() = plan?.files.orEmpty().filter { it.path !in leaving }
    val size get() = files.sumOf { it.size }

    /** 没带上的，一条一句。 */
    val left get() = plan?.run {
        left.map { "${it.link}　${why(it.why)}" } + away.map { "$it　还没下载到这台设备上" } + listOfNotNull(if (secrets > 0) "$secrets 块账号密码　去掉了" else null)
    }.orEmpty()

    private fun why(why: Handoff.Why) = when (why) {
        Handoff.Why.MISSING -> "找不到"
        Handoff.Why.NETWORK -> "在网上，不下载"
        Handoff.Why.DOC -> "没带上那一篇"
        Handoff.Why.UNWRITABLE -> "写不进新的链接"
    }

    /** 看看都有哪些，什么都不写。 */
    fun look(withLinked: Boolean) = start {
        this.withLinked = withLinked
        plan = null
        plan = library.outgoing(docs, withLinked)
        leaving = leaving.intersect(plan!!.files.mapTo(HashSet()) { it.path })
    }

    fun leave(path: String, isLeaving: Boolean) { leaving = if (isLeaving) leaving + path else leaving - path }

    /** 抄进系统选择器给的文件夹里。`done` 拿到的是里面那个新文件夹叫什么。 */
    fun toFolder(tree: String, done: (String) -> Unit) = make { plan, tell -> done(library.handOff(plan, tree, name, leaving, tell)) }

    /** 抄成一个压缩包，放在 `room` 里。没写完的不留着。 */
    fun toZip(room: File, done: (File) -> Unit) = make { plan, tell ->
        val file = room.resolve(name.replace('/', ' ').ifBlank { "文档" } + ".zip")
        try {
            file.outputStream().buffered().use { library.handOff(plan, it, name, leaving, tell) }
        } catch (error: Exception) {
            file.delete()
            throw error
        }
        done(file)
    }

    private fun make(work: suspend (Outgoing, (Int, Int) -> Unit) -> Unit) {
        val plan = plan ?: return
        if (step != null) return
        step = Progress(0, files.size)
        start {
            val job = currentCoroutineContext()
            // 在别的线程上叫，状态自己会送到界面上。
            work(plan) { done, all -> job.ensureActive(); step = Progress(done, all) }
        }
    }

    private fun start(work: suspend () -> Unit) {
        this.work?.cancel()
        trouble = null
        val job = scope.launch {
            try {
                work()
            } catch (stop: CancellationException) {
                throw stop
            } catch (error: Trouble) {
                trouble = error.message
            } catch (error: Exception) {
                trouble = "没抄成：${error.message.orEmpty()}"
            }
        }
        this.work = job
        // 还没开始就停了的也算完了。
        job.invokeOnCompletion { if (this.work === job) step = null }
    }

    /** 手上这一件做完了、停了，都要做的。 */
    fun afterwards(then: () -> Unit) { work?.invokeOnCompletion { scope.launch { then() } } }

    /** 停下来：没抄完的那一份会收掉，原来的一个都不动。 */
    fun stop() { work?.cancel() }
}

/** 给人看的大小。 */
fun weigh(size: Long) = when {
    size < 1024 -> "$size 字节"
    size < 1 shl 20 -> "${maxOf(1, (size + 512) / 1024)} KB"
    size < 1 shl 30 -> "%.1f MB".format(size / 1048576.0)
    else -> "%.2f GB".format(size / 1073741824.0)
}
