package com.welape.markio.library

import com.welape.markio.text.Block
import com.welape.markio.text.Finder
import com.welape.markio.text.Glob
import com.welape.markio.text.Hit
import com.welape.markio.text.Query
import com.welape.markio.text.Span
import com.welape.markio.text.TextCodec
import com.welape.markio.text.Units
import com.welape.markio.text.analyze
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.flow

/** 在哪些文件里找。 */
sealed interface Scope {
    data object All : Scope
    data class OfPlace(val place: PlaceID) : Scope

    /** 一个文件夹，连里面几层。 */
    data class OfFolder(val path: String, val place: PlaceID) : Scope

    /** 几个开着的标签。 */
    data class OfDocs(val docs: List<DocID>) : Scope {
        internal val all by lazy(docs::toHashSet)
    }
}

/** 这一篇在不在里面。 */
internal fun Scope.holds(card: DocCard): Boolean = when (this) {
    Scope.All -> true
    is Scope.OfPlace -> card.place == place
    is Scope.OfFolder -> card.place == place && (path.isEmpty() || card.path.startsWith("$path/"))
    is Scope.OfDocs -> card.id in all
}

/** 一个文件里找到的。 */
data class FileHits(
    val place: PlaceID,
    val path: String,
    /** 是哪一篇文档，或者以前打开过的文字文件。没打开过的没有编号，照位置打开。 */
    val doc: DocID?,
    val hits: List<Found>,
    /** 没能找成的，说为什么：没下载到这台设备上、太大。 */
    val skipped: String? = null,
) {
    data class Found(
        /** 在整篇里的位置。 */
        val range: Span,
        /** 在第几行、这一行的第几个字，都从 1 数起。 */
        val line: Int,
        val column: Int,
        /** 命中的那一行。太长的只有前后一段，断掉的那头是 `…`。 */
        val text: String,
        /** 命中的字在 [text] 里的哪里。 */
        val mark: Span,
        /** 正则里的 `$0`、`$1`……各是什么。没有组的是空的。 */
        internal val parts: List<String?> = emptyList(),
    ) {
        /** 换完是什么样，给“全部替换”之前看的。 */
        fun replaced(query: Query, words: String): String {
            if (!query.isRegex) return words
            val all = StringBuilder()
            val groups = parts.ifEmpty { listOf(text.substring(mark.start, mark.end)) }.map { part -> part?.let { Span(all.length, all.append(it).length) } }
            return Finder(query).replacement(Hit(groups[0] ?: Span.at(0), groups.drop(1)), Units(all.toString()), words)
        }
    }
}

/** 要找的一个文件。[lone] 是单独打开的，不在哪个来源里。 */
internal class Aim(val place: PlaceID, val path: String, val doc: DocID?, val size: Long, val isAway: Boolean, val folder: Folder, val isLone: Boolean = false) {
    private val isText: Boolean get() = FileNode.Kind.of(path).let { it == FileNode.Kind.DOC || it == FileNode.Kind.TEXT }

    private fun skipped(why: String) = FileHits(place, path, doc, emptyList(), why)

    /** 会等磁盘，也算得久。不是文字的、没找到的是空的。 */
    fun find(finder: Finder, check: () -> Unit): FileHits? {
        if (isAway) return skipped("还没下载到这台设备上")
        val data = try {
            // 只在开头看一眼就知道不是文字的，不用整个读进来。
            if ((!isText || size > 1 shl 20) && TextCodec.isBinary(folder.glance(path, PEEK))) return null
            if (Docs.isTooLarge(size)) return skipped("太大了")
            folder.glance(path)
        } catch (trouble: Trouble) {
            return if (trouble.code == Trouble.Code.NotFound) null else skipped(trouble.message)
        }
        check()
        val text = plain(data) ?: try {
            TextCodec.decode(data).text
        } catch (error: TextCodec.Failure) {
            return if (error.reason == TextCodec.Failure.Reason.UNKNOWN_ENCODING && isText) skipped("认不出是什么编码") else null
        }
        val units = Units(text)
        val hits = open(finder.all(units, check = check), text, units, path)
        if (hits.isEmpty() || TextCodec.isBinary(data)) return null
        return FileHits(place, path, doc, show(hits, units))
    }

    companion object {
        private const val PEEK = 8_000

        /** 前后各留这么多字。 */
        private const val SIDE = 120

        /** 多数是没有标记的 UTF-8，直接读，不去问换行、像不像别的文件：几万个里只有几个找得到，那几个再问。 */
        private fun plain(data: ByteArray): String? {
            if (data.isNotEmpty() && data[0] in 0xEF.toByte()..0xFF.toByte() || (0 until minOf(data.size, PEEK)).any { data[it].toInt() == 0 }) return null
            return TextCodec.strictly(data, Charsets.UTF_8)
        }

        /** 账号块不进搜索，这里也一样，去掉落在里面的。没有围栏的不用分析。 */
        fun open(hits: List<Hit>, text: String, units: Units, path: String): List<Hit> {
            if (hits.isEmpty() || !Paths.isDoc(path) || units.count > Reading.MOST_BYTES || "```" !in text && "~~~" !in text) return hits
            val secrets = analyze(text).blocks.filter { it.kind == Block.Kind.CREDENTIAL }.map { it.range }
            return if (secrets.isEmpty()) hits else hits.filter { hit -> secrets.none { hit.range.start < it.end && it.start < hit.range.end } }
        }

        /** 命中的地方各在哪一行。从前往后只数一遍。 */
        fun show(hits: List<Hit>, text: Units): List<FileHits.Found> {
            var line = 1
            var start = 0
            var at = 0
            return hits.map { hit ->
                val (first, stop) = hit.range
                while (at < first) {
                    val unit = text[at++]
                    if (unit != '\n' && unit != '\r' || unit == '\r' && at < text.count && text[at] == '\n') continue
                    line++
                    start = at
                }
                var end = first
                while (end < text.count && end < stop + SIDE && text[end] != '\n' && text[end] != '\r') end++
                val isCutBehind = end < text.count && text[end] != '\n' && text[end] != '\r'
                var from = maxOf(start, first - SIDE)
                // 别把一个字从中间切开。
                if (from > start && text[from].isLowSurrogate()) from++
                if (isCutBehind && text[end].isLowSurrogate()) end--
                val lead = if (from > start) "…" else ""
                val last = maxOf(end, first)
                FileHits.Found(
                    hit.range, line, first - start + 1, lead + text.string(from, last) + if (isCutBehind) "…" else "",
                    Span(first, minOf(stop, last)).shifted(lead.length - from),
                    if (hit.groups.isEmpty()) emptyList() else (listOf(hit.range) + hit.groups).map { it?.let(text::string) },
                )
            }
        }
    }
}

/** 照字面一个个文件找。 */
internal class Grep(private val sites: Sites) {
    private val catalog get() = sites.records.catalog

    /**
     * 照树里从上到下给出来。取一个找一点，停下不取就停在那里，接着取就接着找；取的那个协程取消了马上停。
     *
     * 正则写错了在这里就抛 [Finder.Failure]，说清楚错在哪里。
     */
    suspend fun run(query: Query, scope: Scope, glob: Glob): Flow<FileHits> {
        val finder = Finder(query)
        val away = ArrayList<FileHits>()
        val aims = aims(scope, glob, away)
        return flow {
            // 够不着的来源，先说出来。
            away.forEach { emit(it) }
            coroutineScope {
                val running = ArrayDeque<Running>()
                while (true) {
                    // 几批一起找，但不会跑到取的人前面太远；几个大文件也不同时读进来，会把应用撑垮。
                    while (running.isEmpty() || running.size < WIDTH && running.sumOf { it.size } < flying) {
                        val batch = batch(aims)
                        if (batch.isEmpty()) break
                        running.addLast(Running(batch.sumOf { it.size }, async(Dispatchers.IO) { batch.mapNotNull { aim -> aim.find(finder) { ensureActive() }.also { ensureActive() } } }))
                    }
                    for (one in (running.removeFirstOrNull() ?: break).found.await()) emit(if (one.doc != null) one else one.copy(doc = catalog.id(one.path, one.place)))
                }
            }
        }
    }

    /** 正在找的一批，一共多大。 */
    private class Running(val size: Long, val found: Deferred<List<FileHits>>)

    private fun batch(aims: Iterator<Aim>): List<Aim> {
        val out = ArrayList<Aim>()
        var size = 0L
        while (out.size < MOST && size < HEAVY && aims.hasNext()) out.add(aims.next().also { size += it.size })
        return out
    }

    /** 要找的都有哪些，用到才往下走。够不着的放进 `away`。 */
    private suspend fun aims(scope: Scope, glob: Glob, away: MutableList<FileHits>): Iterator<Aim> = when (scope) {
        Scope.All -> {
            val trees = sites.places.mapNotNull { place ->
                // 有一处够不着，别处的照样找。
                try {
                    tree(place.id) to sites.folder(place.id)
                } catch (trouble: Trouble) {
                    null.also { away.add(FileHits(place.id, "", null, emptyList(), trouble.message)) }
                }
            }
            iterator { for ((tree, folder) in trees) yieldAll(walk(tree, folder, "", glob, seesAside = false)) }
        }
        is Scope.OfPlace -> walk(tree(scope.place), sites.folder(scope.place), "", glob, seesAside = false)
        is Scope.OfFolder -> tree(scope.place).let { walk(it, sites.folder(scope.place), if (scope.path.isEmpty()) "" else Paths.check(scope.path), glob, it.isAside(scope.path)) }
        is Scope.OfDocs -> scope.docs.distinct().mapNotNull(::aim).filter { glob.holds(it.path) }.iterator()
    }

    private fun aim(id: DocID): Aim? {
        val lone = sites.lones.find(id)
        if (lone != null) return Aim(id, lone.name, id, 0, isAway = false, lone.folder, isLone = true)
        val known = catalog.known(id)?.takeIf { !it.isGone && sites.find(it.place) != null } ?: return null
        val node = catalog.node(known.path, known.place)
        return Aim(known.place, known.path, id, node?.size ?: 0, node?.isAway ?: false, sites.folder(known.place))
    }

    /** 代码工程里的依赖和产物平时不找，指明了就在那里面找才找。 */
    private fun walk(tree: FileTree, folder: Folder, start: String, glob: Glob, seesAside: Boolean): Iterator<Aim> = iterator {
        for (node in tree.walk(start)) {
            if (node.kind == FileNode.Kind.PICTURE || node.isAside && !seesAside || !glob.holds(node.path)) continue
            yield(Aim(tree.place, node.path, node.doc, node.size, node.isAway, folder))
        }
    }

    private suspend fun tree(place: PlaceID): FileTree {
        val folder = sites.folder(place)
        val known = away { catalog.tree(place) }
        // 刚打开应用时名单不全，自己列一遍，不等每一篇都读完。
        return if (known.isPartial) folder.run { catalog.tree(it.list(), place) } else known
    }

    private companion object {
        val WIDTH = Runtime.getRuntime().availableProcessors().coerceIn(2, 6)
        const val MOST = 32
        const val HEAVY = 4L shl 20

        /** 同时读着的加起来最多这么大。 */
        val flying = minOf(32L shl 20, Runtime.getRuntime().maxMemory() / 32)
    }
}
