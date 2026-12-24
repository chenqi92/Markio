package com.welape.markio.library

import com.welape.markio.text.Units
import com.welape.markio.text.YamlScalar
import com.welape.markio.text.byCode
import java.io.File
import java.time.Instant
import java.time.format.DateTimeParseException
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** 没存进去的一篇：盘拔了、满了、不让写。先放在应用自己这里，下次打开它时接着写。 */
data class Rescue(
    val id: DocID,
    val place: PlaceID,
    val path: String,
    val name: String,
    val text: String,
    /** 从哪一版开始写的，和那一版的文字。磁盘上的后来又变过，靠它合到一起。 */
    val base: String,
    val version: String,
    val date: Instant,
) {
    constructor(card: DocCard, text: String, base: String, version: String, date: Instant = Instant.now()) :
        this(card.id, card.place, card.path, card.name, text, base, version, date)

    internal fun written(): String = listOf("id" to "$id", "place" to "$place", "path" to path, "name" to name, "text" to text, "base" to base, "version" to version, "date" to "$date")
        .joinToString(",\n", "{\n", "\n}\n") { (key, value) -> "  ${quoted(key)}: ${quoted(value)}" }

    internal companion object {
        private fun quoted(text: String) = buildString(text.length + 2) {
            append('"')
            for (unit in text) when {
                unit == '"' || unit == '\\' -> append('\\').append(unit)
                unit < ' ' -> append("\\u00").append("%02x".format(unit.code))
                else -> append(unit)
            }
            append('"')
        }

        /** 看不懂的是空的。 */
        fun read(text: String): Rescue? {
            val all = fields(text) ?: return null
            return try {
                Rescue(
                    uuid(all["id"].orEmpty()) ?: return null, uuid(all["place"].orEmpty()) ?: return null, all["path"] ?: return null, all["name"] ?: return null,
                    all["text"] ?: return null, all["base"] ?: return null, all["version"] ?: return null, Instant.parse(all["date"].orEmpty()),
                )
            } catch (_: DateTimeParseException) {
                null
            }
        }

        /** 自己写的只有一层，值都是带引号的字。引号里的写法 YAML 照收，借它来读。 */
        private fun fields(text: String): Map<String, String>? {
            val units = Units(text)
            fun next(from: Int) = text.indexOf('"', from).let { if (it < 0) null else YamlScalar.unquote(units, it, units.count) }
            val out = HashMap<String, String>()
            var key = next(0)
            while (key != null) {
                val value = next(key.end) ?: return null
                out[key.text] = value.text
                key = next(value.end)
            }
            return out
        }
    }
}

/** 存着的底稿，一篇一个文件，名字是文档的编号。 */
internal class Rescues(folder: File) {
    private val tree = DiskTree(folder.toPath())
    private val turn = Mutex()
    private var all: HashMap<DocID, Rescue>? = null

    private suspend fun <T> use(work: suspend (HashMap<DocID, Rescue>) -> T): T = turn.withLock { work(all ?: away(::load).also { all = it }) }

    private fun load(): HashMap<DocID, Rescue> {
        val names = try {
            tree.list("").map { it.name }
        } catch (_: Trouble) {
            // 还没有留过。
            return HashMap()
        }
        return names.filter { it.endsWith(".json") }.mapNotNull {
            try {
                Rescue.read(String(tree.read(it)))
            } catch (_: Trouble) {
                null
            }
        }.associateByTo(HashMap()) { it.id }
    }

    /** 最近写的在前。 */
    suspend fun list(): List<Rescue> = use { all -> all.values.sortedWith(compareByDescending<Rescue> { it.date }.thenBy(byCode) { it.path }) }

    suspend fun find(id: DocID): Rescue? = use { it[id] }

    /** 返回是不是头一回留它。 */
    suspend fun keep(one: Rescue): Boolean = use { all ->
        try {
            away { tree.replace(name(one.id), one.written().toByteArray()) }
        } catch (trouble: Trouble) {
            throw Trouble(trouble.code, "这台设备上也没存下来，先别关掉这一篇", trouble)
        }
        all.put(one.id, one) == null
    }

    /** 比 `last` 还新的不删，那些字还没有别的地方放着。没有删的是空的。 */
    suspend fun drop(id: DocID, last: Instant): Rescue? = use { all ->
        val old = all[id]?.takeIf { it.date <= last } ?: return@use null
        away { if (tree.look(name(id)) != null) tree.remove(name(id)) }
        all.remove(id)
        old
    }

    private fun name(id: DocID) = "$id.json"
}
