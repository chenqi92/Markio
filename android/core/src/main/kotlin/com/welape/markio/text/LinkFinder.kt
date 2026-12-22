package com.welape.markio.text

/** 按名字找文件。参数都是 [Links.key] 算出来的。 */
internal interface LinkLookup {
    /** 整条路径是它的。 */
    fun at(key: String): List<String>

    /** 文件名是它的。 */
    fun named(key: String): List<String>

    /** 别名是它的。 */
    fun aliased(key: String): List<String>
}

/**
 * 目标按下面的顺序找，前一步找到了就不看后面的：
 *
 * 1. 空的就是本文，例如 `[[#标题]]`。
 * 2. 以 `/` 开头的，只从根算起。
 * 3. 以 `./` 或 `../` 开头的，只按相对路径算，越过根就是找不到。
 * 4. 其余的，包括只写一个名字的：先当相对路径，再当从根算起的路径，再到全库里找结尾和它一样的路径，
 *    最后找别名。
 *
 * 每一步都先按写明的名字找，再试着补 Markdown 的扩展名。名字先要求一字不差，再放宽到重音的合写与拆写，
 * 最后才不分大小写。
 */
internal class LinkFinder(private val files: LinkLookup) {
    /** 是在哪一步找到的。排在前面的更可靠，别的软件也更可能认得。 */
    enum class Route { RELATIVE, ROOT, TAIL, ALIAS }

    /** 名字差多少。 */
    enum class Spelling { EXACT, ACCENTS, LETTER_CASE }

    /** 一步里找到的，至少有一个。 */
    class Hits(val paths: List<String>, val route: Route, val spelling: Spelling) {
        val only: String? get() = paths.singleOrNull()
    }

    fun find(target: String, from: String): Hits? {
        val name = target.trimmed()
        if (name.isEmpty()) return Hits(listOf(from), Route.RELATIVE, Spelling.EXACT)
        findAsWritten(name, from)?.let { return it }
        // 双链不解码，但名字里有 `#`、`|` 时只能这样写。真有文件叫 `100%25` 的，上面已经找到。
        val decoded = Target.decode(name)
        return if (decoded == name) null else findAsWritten(decoded, from)
    }

    private fun findAsWritten(target: String, from: String): Hits? {
        // 来源里的路径不会有反斜杠，写成这样的都是 Windows 上的习惯。
        val place = target.replace('\\', '/')
        if (place.startsWith("/")) return find(place.substring(1), "", Route.ROOT)
        val folder = Links.folder(from)
        if (Links.isExplicitlyRelative(place)) return find(place, folder, Route.RELATIVE)
        (find(place, folder, Route.RELATIVE) ?: find(place, "", Route.ROOT) ?: findTail(place))?.let { return it }
        val paths = files.aliased(Links.key(target)).sortedWith(byCode).distinct()
        return if (paths.isEmpty()) null else Hits(paths, Route.ALIAS, Spelling.EXACT)
    }

    private fun find(place: String, folder: String, route: Route): Hits? {
        val path = Links.join(folder, place) ?: return null
        return withExtensions(path).firstNotNullOfOrNull { closest(files.at(Links.key(it)), it, route) }
    }

    private fun findTail(place: String): Hits? {
        if (".." in place.steps()) return null
        val tail = Links.join("", place) ?: return null
        return withExtensions(tail).firstNotNullOfOrNull { closest(files.named(Links.key(Links.name(it))), it, Route.TAIL) }
    }

    /** 从名字相同的文件里挑写法最接近的一档。`written` 可以只是路径的结尾。 */
    private fun closest(found: List<String>, written: String, route: Route): Hits? {
        val count = written.steps().size
        val tails = found.map { it to it.steps() }.filter { it.second.size >= count }.map { it.first to it.second.takeLast(count).joinToString("/") }
        for (spelling in Spelling.entries) {
            val paths = tails.filter { (_, tail) ->
                when (spelling) {
                    Spelling.EXACT -> tail == written
                    Spelling.ACCENTS -> isSameText(tail, written)
                    Spelling.LETTER_CASE -> Links.key(tail) == Links.key(written)
                }
            }
            if (paths.isNotEmpty()) return Hits(paths.map { it.first }, route, spelling)
        }
        return null
    }

    companion object {
        val extensions = listOf("md", "markdown", "mdown", "mkd")

        private fun withExtensions(path: String): List<String> =
            listOf(path) + if (Links.isDoc(path)) emptyList() else extensions.map { "$path.$it" }
    }
}
