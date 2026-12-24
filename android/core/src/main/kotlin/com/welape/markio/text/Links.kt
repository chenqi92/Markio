package com.welape.markio.text

/**
 * 链接指到哪里，改名以后怎么写。
 *
 * 路径都是来源里的相对路径，`/` 分隔，开头没有斜杠。网址不归这里管，先用 `Link.isExternal` 分开。
 */
object Links {
    /** 全部文件的名单。文档和附件都要放进来才找得到。 */
    class Catalog(paths: Iterable<String> = emptyList()) : LinkLookup {
        private val paths = HashMap<String, List<String>>()
        private val names = HashMap<String, List<String>>()
        private val aliases = HashMap<String, List<String>>()

        init {
            paths.forEach(::add)
        }

        fun add(path: String) {
            val key = key(path)
            if (path in at(key)) return
            paths[key] = at(key) + path
            val name = key(name(path))
            names[name] = named(name) + path
        }

        /** 给已经在名单里的一篇加一个别名，来自 [FrontMatter.aliases]。 */
        fun addAlias(alias: String, path: String) {
            val key = key(alias.trimmed())
            aliases[key] = aliased(key) + path
        }

        /** 连同它的别名一起拿掉。 */
        fun remove(path: String) {
            drop(paths, key(path), path)
            drop(names, key(name(path)), path)
            for (key in aliases.keys.toList()) drop(aliases, key, path)
        }

        private fun drop(from: HashMap<String, List<String>>, key: String, path: String) {
            val rest = from[key].orEmpty() - setOf(path)
            if (rest.isEmpty()) from.remove(key) else from[key] = rest
        }

        fun copy(): Catalog = Catalog().also {
            it.paths.putAll(paths)
            it.names.putAll(names)
            it.aliases.putAll(aliases)
        }

        override fun at(key: String): List<String> = paths[key].orEmpty()
        override fun named(key: String): List<String> = names[key].orEmpty()
        override fun aliased(key: String): List<String> = aliases[key].orEmpty()
    }

    /**
     * 目标对应哪几个文件：一个是唯一，几个是有歧义（近的在前），空的是找不到。
     *
     * `target` 是解码后的目标，不含 `#` 后面的部分；空的就是本文。`from` 是链接所在的文档。
     */
    fun resolve(target: String, from: String, files: Catalog): List<String> {
        val paths = LinkFinder(files).find(target, from)?.paths.orEmpty()
        return if (paths.size > 1) paths.sortedWith(compareBy<String> { distance(from, it) }.then(byCode)) else paths
    }

    /** 从一篇走到另一篇要进出几层文件夹。 */
    private fun distance(path: String, other: String): Int {
        val from = path.steps()
        val to = other.steps()
        return from.size + to.size - 2 * shared(from, to)
    }

    private fun shared(a: List<String>, b: List<String>): Int = a.zip(b).takeWhile { isSameText(it.first, it.second) }.size

    /** 光看写法就知道要去的几个位置，在前的优先。不用名单，直接去磁盘上看一眼时用。 */
    fun places(target: String, from: String): List<String> {
        val folder = folder(from)
        val name = target.trimmed()
        return listOf(name, Target.decode(name)).flatMap { written ->
            val place = written.replace('\\', '/')
            when {
                place.startsWith("/") -> listOf(join("", place))
                isExplicitlyRelative(place) -> listOf(join(folder, place))
                else -> listOf(join(folder, place), join("", place))
            }
        }.filterNotNull().distinct()
    }

    /**
     * 一个文件或文件夹从 `old` 挪到 `new` 以后，原来在 `at` 的这一篇要改成什么样。不用改就是空的。
     *
     * `text`、`at`、`files` 都是挪之前的。被挪的那篇自己写的相对路径会变，别人指过来的也会变，
     * 两种都用它。没受影响的也可以问，结果是空的。
     *
     * 原来就找不到或有歧义的不动，猜错了比断着更糟。
     */
    fun retarget(text: String, at: String, old: String, new: String, files: Catalog): String? = Retarget(files, old, new).rewrite(text, at)

    /** `path` 在 `old` 挪到 `new` 以后去了哪里。没受影响的原样返回。 */
    fun moved(path: String, old: String, new: String): String =
        if (path == old || path.startsWith("$old/")) new + path.substring(old.length) else path

    /** 从 `from` 这一篇走到 `goal` 怎么写，没有转义。 */
    fun relative(goal: String, from: String): String {
        val folder = from.steps().dropLast(1)
        val steps = goal.steps()
        val shared = shared(folder, steps.dropLast(1))
        return (List(folder.size - shared) { ".." } + steps.drop(shared)).joinToString("/")
    }

    /** 放进 `[…](…)` 里的写法：空格、括号这些转义过，中文照写。 */
    fun destination(goal: String, from: String): String {
        val place = relative(goal, from)
        // `说明:1.md` 会被当成网址。
        return LinkPlace.BARE.write(if (Target.hasScheme(place)) "./$place" else place, like = "", isCareful = false)
    }

    /** 一张图片的引用：`![说明](相对路径)`。 */
    fun picture(goal: String, from: String, label: String = ""): String = "![${caption(label)}](${destination(goal, from)})"

    /** 一个文件的引用：`[名字](相对路径)`。 */
    fun file(goal: String, from: String): String = "[${caption(goal.substringAfterLast('/'))}](${destination(goal, from)})"

    /** 放进 `[…]` 里的说明：会被当成记号的转义过，换行写成空格。 */
    internal fun caption(label: String): String {
        val out = StringBuilder()
        for (letter in label.trimmed().replace("\r\n", "\n")) {
            if (letter in "\\[]`*_$<") out.append('\\')
            out.append(if (letter in newlines) ' ' else letter)
        }
        return out.toString()
    }

    private const val newlines = "\n\u000B\u000C\r\u0085\u2028\u2029"

    /** 比较名字用的键：不分大小写，也不分重音的合写与拆写。 */
    fun key(name: String): String = name.canon().lowered().canon()

    /** `#` 后面的部分指哪个标题，返回下标。锚点和标题的原文都认，`二章#小结` 是“二章”后面的“小结”。 */
    fun heading(anchor: String, headings: List<Heading>): Int? = HeadingIndex(headings).find(anchor)

    /** `#` 后面说的那一节，在 `text` 的哪里。没有就是空的，停在开头。刚打开、大纲还没算好时用它。 */
    fun section(anchor: String, text: String): Span? = analyze(text).headings.let { all -> heading(anchor, all)?.let { all[it].range } }

    // region 路径

    internal fun isExplicitlyRelative(place: String): Boolean = place.startsWith("./") || place.startsWith("../")

    internal fun name(path: String): String = path.steps().lastOrNull() ?: path

    internal fun folder(path: String): String = path.steps().dropLast(1).joinToString("/")

    internal fun isDoc(path: String): Boolean = '.' in path && path.substringAfterLast('.').lowered() in LinkFinder.extensions

    /** 去掉 `.` 和 `..`。越过了根、指的是文件夹、什么都不剩，都是空的。 */
    internal fun join(folder: String, place: String): String? {
        val steps = place.split('/')
        if (steps.last() in setOf("", ".", "..")) return null
        val parts = ArrayList(folder.steps())
        for (step in steps) {
            if (step.isEmpty() || step == ".") continue
            if (step != "..") parts.add(step) else parts.removeAt(parts.lastIndex.also { if (it < 0) return null })
        }
        return parts.joinToString("/")
    }

    // endregion
}
