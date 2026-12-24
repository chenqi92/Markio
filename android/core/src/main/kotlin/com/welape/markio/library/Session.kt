package com.welape.markio.library

import com.welape.markio.text.Span
import java.io.File
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** 上次开着什么：标签、光标、侧栏。存成 `session.json`，读到不认识的就当没有。 */
data class Session(
    val tabs: List<Tab> = emptyList(),
    /** 正看着哪一个，空的是停在书架。 */
    val current: DocID? = null,
    /** 刚关掉的，后关的在后。 */
    val closed: List<Tab> = emptyList(),
    val side: Side = Side(),
) {
    enum class View { SOURCE, BOTH, PAGE }

    data class Tab(
        val doc: DocID,
        /** 直接打开的文件没有。 */
        val place: PlaceID?,
        val path: String,
        val view: View = View.PAGE,
        /** 光标和选中的几段。 */
        val select: List<Span> = emptyList(),
        /** 最上面露出来的是第几个字。 */
        val top: Int = 0,
        /** 折叠着的几节，各从第几个字开始。 */
        val folded: List<Int> = emptyList(),
        /** 固定在最前面。 */
        val isPinned: Boolean = false,
        /** 点一下打开的，再点另一篇就换掉它。 */
        val isTemporary: Boolean = false,
    )

    data class Side(
        val view: View = View.FILES,
        val width: Double = 260.0,
        val isShown: Boolean = true,
        val open: Set<Folder> = emptySet(),
        /** 看的是哪一处，空的是全部来源。 */
        val place: PlaceID? = null,
    ) {
        enum class View { FILES, SEARCH, TAGS, TODOS }

        /** 展开着的一个文件夹。 */
        data class Folder(val place: PlaceID, val path: String)
    }

    internal fun written(): String = Json.write(
        mapOf(
            "tabs" to tabs.map(::write), "current" to current, "closed" to closed.map(::write),
            "side" to mapOf(
                "view" to side.view.name.lowercase(), "width" to side.width, "isShown" to side.isShown,
                "open" to side.open.map { mapOf("place" to it.place, "path" to it.path) }, "place" to side.place,
            ),
        ),
    )

    private fun write(tab: Tab) = mapOf(
        "doc" to tab.doc, "place" to tab.place, "path" to tab.path, "view" to tab.view.name.lowercase(), "select" to tab.select.map { listOf(it.start, it.end) },
        "top" to tab.top, "folded" to tab.folded, "isPinned" to tab.isPinned, "isTemporary" to tab.isTemporary,
    )

    internal companion object {
        /** 看不懂的是空的。多出来的字段不管。 */
        fun read(text: String): Session? = try {
            val all = Json.read(text) as Map<*, *>
            val side = all["side"] as Map<*, *>
            Session(
                tabs(all["tabs"]), all.id("current"), tabs(all["closed"]),
                Side(
                    Side.View.valueOf((side["view"] as String).uppercase()), side["width"] as Double, side["isShown"] as Boolean,
                    (side["open"] as List<*>).mapTo(LinkedHashSet()) { one -> (one as Map<*, *>).let { Side.Folder(it.id("place")!!, it["path"] as String) } }, side.id("place"),
                ),
            )
        } catch (_: RuntimeException) {
            // 少了的、种类不对的，都算读不懂。
            null
        }

        private fun tabs(value: Any?): List<Tab> = (value as List<*>).map { one ->
            one as Map<*, *>
            Tab(
                one.id("doc")!!, one.id("place"), one["path"] as String, View.valueOf((one["view"] as String).uppercase()),
                (one["select"] as List<*>).map { (it as List<*>).let { (start, end) -> Span((start as Double).toInt(), (end as Double).toInt()) } },
                (one["top"] as Double).toInt(), (one["folded"] as List<*>).map { (it as Double).toInt() }, one["isPinned"] as Boolean, one["isTemporary"] as Boolean,
            )
        }
    }
}

/** 记着现在开着什么，隔一会儿写一次。 */
internal class Seats(private val sites: Sites, private val home: File) {
    private var last: Session? = null
    private var writing: Job? = null
    private val file = File(home, NAME)

    /** 上次开着什么。改过名的换成现在的位置，不在了的去掉。 */
    suspend fun last(): Session? {
        val last = last ?: away { file.takeIf { it.isFile }?.readText() }?.let(Session::read) ?: return null
        val tabs = last.tabs.mapNotNull(::refresh)
        val isHere = last.current == null || tabs.any { it.doc == last.current }
        return last.copy(tabs = tabs, closed = last.closed.mapNotNull(::refresh), current = if (isHere) last.current else tabs.lastOrNull()?.doc)
    }

    private fun refresh(tab: Session.Tab): Session.Tab? {
        if (tab.place == null) return tab.takeIf { sites.marks.lone(it.doc) != null }
        val known = sites.records.catalog.known(tab.doc)?.takeIf { sites.find(tab.place) != null && !it.isGone } ?: return null
        return tab.copy(path = known.path)
    }

    /** 随便多勤都行，一秒里只写一次。 */
    fun remember(now: Session) {
        if (now == last) return
        last = now
        if (writing == null) writing = sites.scope.launch {
            delay(1_000)
            writing = null
            write(now = last ?: return@launch)
        }
    }

    /** 到后台去、停下来的时候，不等那一秒。 */
    suspend fun write() {
        val waiting = writing ?: return
        waiting.cancel()
        writing = null
        last?.let { write(it) }
    }

    private suspend fun write(now: Session) = try {
        away { DiskTree(home.toPath()).replace(NAME, now.written().toByteArray()) }
    } catch (_: Trouble) {
        // 记不下来，下次从头开始就是。
    }

    private companion object {
        const val NAME = "session.json"
    }
}
