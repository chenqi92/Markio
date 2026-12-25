package com.welape.markio.library

import com.welape.markio.text.byCode
import com.welape.markio.text.canon
import java.util.Locale
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/** 往哪边同步。只管的这一台设备，别的设备照旧。 */
enum class Direction(val code: String) {
    Both("both"),
    Receive("receive"),
    Send("send");

    companion object {
        fun of(code: String?): Direction = entries.firstOrNull { it.code == code } ?: Both
    }
}

/** 附件什么时候取到这台设备上。文档总是一来就取。 */
enum class Attaching(val code: String) {
    /** 超过 [Habits.BIG] 的等不按流量算钱的网，到了再自己取。 */
    Thrifty("thrifty"),
    All("all"),
    /** 点开那个附件或者文档里那张图才取。 */
    Asked("asked");

    companion object {
        fun of(code: String?): Attaching = entries.firstOrNull { it.code == code } ?: Thrifty
    }
}

/** 多久自己看一次对面。 */
enum class SyncRhythm(val code: String) {
    Steady("steady"),
    /** 只在人点了同步的时候。应用里改了字也不自己往外传。 */
    Asked("asked");

    companion object {
        fun of(code: String?): SyncRhythm = entries.firstOrNull { it.code == code } ?: Steady
    }
}

/** 一处来源在这台设备上的脾气。不跟着同步。 */
data class Habits(
    val direction: Direction = Direction.Both,
    val folders: FolderTicks = FolderTicks.all,
    /** 不同步哪些，写法和 `.gitignore` 一样，一行一条。 */
    val ignored: String = "",
    val attachments: Attaching = Attaching.Thrifty,
    val rhythm: SyncRhythm = SyncRhythm.Steady,
) {
    fun toJson(): String {
        val map = LinkedHashMap<String, Any?>()
        if (direction != Direction.Both) map["direction"] = direction.code
        if (!folders.isAll) map["folders"] = folders.toStrings()
        if (ignored.isNotEmpty()) map["ignored"] = ignored
        if (attachments != Attaching.Thrifty) map["attachments"] = attachments.code
        if (rhythm != SyncRhythm.Steady) map["rhythm"] = rhythm.code
        return if (map.isEmpty()) "" else Json.write(map)
    }

    companion object {
        /** 超过这么大的算大附件（5 MiB）。 */
        const val BIG: Long = 5L shl 20

        fun fromJson(text: String?): Habits {
            if (text.isNullOrBlank()) return Habits()
            val map = Json.read(text) as? Map<*, *> ?: return Habits()
            val rawFolders = (map["folders"] as? List<*>)?.mapNotNull { it as? String }
            return Habits(
                direction = Direction.of(map["direction"] as? String),
                folders = if (rawFolders == null) FolderTicks.all else FolderTicks.fromStrings(rawFolders),
                ignored = (map["ignored"] as? String).orEmpty(),
                attachments = Attaching.of(map["attachments"] as? String),
                rhythm = SyncRhythm.of(map["rhythm"] as? String),
            )
        }
    }
}

/**
 * 点着勾出来的文件夹。外面的怎么定了，里面的默认跟着；里面单独勾过、去掉过的，按里面自己的算。
 *
 * 存下来是一串 `"-"`、`"+茶"`、`"-工作/旧"` 这样的字，没有一条就是全部都要。
 */
class FolderTicks private constructor(val marks: List<Mark>) {
    data class Mark(val folder: String, val isOn: Boolean)

    enum class Tick {
        On,
        Off,
        /** 自己没要、里面有挑出来要的；或者自己要了、里面有去掉的。 */
        Some,
    }

    val isAll: Boolean get() = marks.isEmpty()

    /** 这个文件夹自己要不要。 */
    fun holds(folder: String): Boolean = nearest(marks, folder.canon())

    /** 勾上或者去掉这一夹，里面以前单独勾过的都不算了。 */
    fun with(folder: String, isOn: Boolean): FolderTicks {
        val norm = folder.canon()
        return of(marks.filter { !isAbove(norm, it.folder) } + Mark(norm, isOn))
    }

    fun state(folder: String): Tick {
        val norm = folder.canon()
        val isOn = holds(norm)
        if (marks.any { isAbove(norm, it.folder) && it.isOn != isOn }) return Tick.Some
        return if (isOn) Tick.On else Tick.Off
    }

    /** 文件夹改了名、挪了地方：勾过、去掉过的还是它。去掉的那几处不会跟着到对面去改名，原来的名字也接着不要。 */
    internal fun moved(old: String, now: String, isBlind: Boolean = false): FolderTicks {
        val nowNorm = now.canon()
        val oldNorm = old.canon()
        fun spelled(path: String): String = path.canon().let { if (isBlind) it.uppercase(Locale.ROOT) else it }
        val from = spelled(oldNorm)
        fun isIt(mark: Mark): Boolean {
            if (mark.folder.isEmpty()) return false
            val folder = spelled(mark.folder)
            return folder.startsWith(from) && (folder.length == from.length || folder[from.length] == '/')
        }
        if (marks.none(::isIt)) return this
        val shifted = ArrayList<Mark>()
        for (mark in marks) {
            if (!isIt(mark) || !mark.isOn) shifted += mark
            if (isIt(mark)) {
                val suffix = mark.folder.canon().substring(oldNorm.length)
                shifted += Mark(nowNorm + suffix, mark.isOn)
            }
        }
        return of(shifted)
    }

    internal fun toStrings(): List<String> = marks.map { (if (it.isOn) "+" else "-") + it.folder }

    override fun equals(other: Any?): Boolean = other is FolderTicks && marks == other.marks
    override fun hashCode(): Int = marks.hashCode()
    override fun toString(): String = if (marks.isEmpty()) "全部" else toStrings().joinToString("\n")

    companion object {
        val all = FolderTicks(emptyList())

        fun of(marks: Iterable<Mark>): FolderTicks {
            val ordered = marks.sortedWith(
                compareBy<Mark> { mark -> if (mark.folder.isEmpty()) 0 else mark.folder.count { it == '/' } + 1 }
                    .thenComparator { a, b -> byCode.compare(a.folder.canon(), b.folder.canon()) },
            )
            val kept = ArrayList<Mark>()
            for (mark in ordered) {
                val norm = mark.folder.canon()
                if (kept.any { it.folder == norm } || nearest(kept, norm) == mark.isOn) continue
                kept += Mark(norm, mark.isOn)
            }
            return if (kept.isEmpty()) all else FolderTicks(kept)
        }

        internal fun fromStrings(raw: List<String>): FolderTicks = of(
            raw.mapNotNull { line ->
                when {
                    line.startsWith("+") -> Mark(line.drop(1).trim('/'), true)
                    line.startsWith("-") -> Mark(line.drop(1).trim('/'), false)
                    else -> null
                }
            },
        )

        private fun nearest(marks: List<Mark>, folder: String): Boolean =
            marks.filter { isAbove(it.folder, folder) }.maxByOrNull { it.folder.length }?.isOn ?: true

        private fun isAbove(outer: String, folder: String): Boolean =
            outer.isEmpty() || Paths.isInside(folder, outer)
    }
}

/** 设置页上给人点着勾的一行文件夹。 */
data class FolderChoice(
    val path: String,
    val name: String,
    val depth: Int,
    val tick: FolderTicks.Tick,
    /** 被“不同步的”那几行挡住了，勾着也不会同步。 */
    val isIgnored: Boolean,
)

object FolderChoices {
    /** 本地记得的、账本里见过的、以前勾过的合在一起排成一棵树。 */
    fun of(known: Iterable<String>, habits: Habits, isBlind: Boolean = false): List<FolderChoice> {
        val seen = LinkedHashMap<String, String>()
        fun add(raw: String) {
            var at = raw.trim('/').canon()
            while (at.isNotEmpty()) {
                val key = if (isBlind) at.uppercase(Locale.ROOT) else at
                seen.putIfAbsent(key, at)
                at = Paths.folder(at)
            }
        }
        for (one in known) add(one)
        for (mark in habits.folders.marks) add(mark.folder)
        val ignoring = Ignoring(habits.ignored)
        return seen.values.sortedWith(byCode).map { path ->
            FolderChoice(
                path = path,
                name = Paths.name(path),
                depth = path.count { it == '/' },
                tick = habits.folders.state(path),
                isIgnored = ignoring.isFolderIgnored(path),
            )
        }
    }
}

/** 这一处来源管哪些文件：勾的文件夹，加上 `.gitignore` 写法的规矩。一趟里问几万次，问过的文件夹记着。 */
internal class Realm(habits: Habits, private val isBlind: Boolean = false) {
    private val marks: Map<String, Boolean>
    private val ignoring = Ignoring(habits.ignored)
    private val lock = ReentrantLock()
    private val known = HashMap<String, Boolean>()
    private val outFolders = HashMap<String, Boolean>()

    val isWhole: Boolean

    init {
        marks = habits.folders.marks.associate { spelled(it.folder) to it.isOn }
        isWhole = marks.isEmpty() && !ignoring.hasRules
    }

    private fun spelled(path: String): String = path.canon().let { if (isBlind) it.uppercase(Locale.ROOT) else it }

    fun holds(path: String): Boolean {
        if (isWhole) return true
        val norm = path.canon()
        val inFolder = lock.withLock { chosen(spelled(Paths.folder(norm))) }
        return inFolder && !ignoring.holds(norm)
    }

    /** 这一夹整夹都不要了，列目录时不用往里走。 */
    fun shuts(folder: String): Boolean {
        if (isWhole) return false
        val norm = folder.canon()
        return lock.withLock { !staysIn(spelled(norm)) || isOut(norm) }
    }

    private fun staysIn(folder: String): Boolean =
        chosen(folder) || marks.any { (key, isOn) -> isOn && key.startsWith("$folder/") }

    private fun isOut(folder: String): Boolean {
        if (folder.isEmpty()) return false
        outFolders[folder]?.let { return it }
        val hit = isOut(Paths.folder(folder)) || ignoring.isFolderIgnored(folder)
        outFolders[folder] = hit
        return hit
    }

    private fun chosen(folder: String): Boolean {
        known[folder]?.let { return it }
        val value = marks[folder] ?: (folder.isEmpty() || chosen(Paths.folder(folder)))
        known[folder] = value
        return value
    }

    /** 这个位置所在的、因为它自己才不管的那个文件夹：去掉了勾的，或者规矩里写明的。管着的、单独一个文件不要的，是空的。 */
    fun root(path: String): String? {
        val folders = ArrayList<String>()
        var at = Paths.folder(path.canon())
        while (at.isNotEmpty()) {
            folders.add(0, at)
            at = Paths.folder(at)
        }
        val ruledOut = lock.withLock { folders.firstOrNull { isOut(it) } }
        if (ruledOut != null) return ruledOut
        val own = folders.lastOrNull { spelled(it) in marks }
        if (own != null && marks[spelled(own)] == false) return own
        return null
    }
}
