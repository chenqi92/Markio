package com.welape.markio.text

/**
 * 改名、移动以后，一篇里的链接要跟着怎么改。
 *
 * 新写法照原来的风格：相对还是从根算起、带不带扩展名、有没有编码。照原来的风格会指错时，才加长路径，
 * 最后退到 `/` 开头的完整路径。
 */
internal class Retarget(private val files: Links.Catalog, private val old: String, private val new: String) {
    fun rewrite(text: String, at: String): String? {
        val links = analyze(text).links
        val before = LinkFinder(files)
        val after = LinkFinder(Moved())
        val wanted = LinkedHashMap<Span, String>()
        for (link in links) {
            if (link.isExternal || link.targetRange.isEmpty || link.targetRange in wanted) continue
            val hits = before.find(link.target, at) ?: continue
            val goal = hits.only ?: continue
            val job = Job(link, hits, goal, want = moved(goal), from = moved(at), after)
            if (!job.reaches(link.target)) wanted[link.targetRange] = job.rewrite()
        }
        if (wanted.isEmpty()) return null
        LinkWriter.edits(text, links, wanted)?.let { return if (it.isEmpty()) null else Edits.put(it, text) }
        // 有一处写进去就不成链接了，那就从后往前一处处来，能改的都改。
        var now = text
        for ((range, target) in wanted.entries.sortedByDescending { it.key.start }) {
            LinkWriter.edits(now, analyze(now).links, mapOf(range to target))?.let { now = Edits.put(it, now) }
        }
        return now.takeIf { it != text }
    }

    private fun moved(path: String): String = Links.moved(path, old, new)

    /** 改名以后的文件名单，从改名之前的推出来。 */
    private inner class Moved : LinkLookup {
        override fun at(key: String): List<String> {
            val stayed = files.at(key).filter { moved(it) == it }
            // 新位置上的文件，要到老位置去查。
            val place = Links.key(new)
            if (key != place && !key.startsWith("$place/")) return stayed
            val from = Links.key(old) + key.substring(place.length)
            return (stayed + files.at(from).filter { moved(it) != it }.map(::moved)).distinct()
        }

        override fun named(key: String): List<String> {
            // 文件自己改了名字：按老名字查到的已经不叫这个，按新名字查又查不到。
            val found = files.named(key).map(::moved).filter { Links.key(Links.name(it)) == key }
            val isNew = Links.key(Links.name(new)) == key && old in files.at(Links.key(old))
            return (if (isNew) found + new else found).distinct()
        }

        override fun aliased(key: String): List<String> = files.aliased(key).map(::moved)
    }
}

/** 一个链接怎么改。 */
private class Job(
    private val link: Link,
    /** 改名之前是怎么找到的。 */
    private val old: LinkFinder.Hits,
    private val path: String,
    /** 改名以后应当指向这里。 */
    private val want: String,
    /** 链接所在的文档改名以后的位置。 */
    private val from: String,
    private val files: LinkFinder,
) {
    private val isWiki = link.kind == Link.Kind.WIKI || link.kind == Link.Kind.EMBED

    /**
     * 改名以后写成 `target` 还能不能找到同一个文件，而且不比原来找得更勉强。
     *
     * `[文字](图/1.png)` 是按相对路径找到的，文档搬走以后靠全库搜索也许还找得到，但别的软件里图已经断了，
     * 所以要改。双链本来就是按名字找，不计较这个。
     */
    fun reaches(target: String): Boolean {
        val hits = files.find(target, from) ?: return false
        return hits.only == want && hits.spelling <= old.spelling && (isWiki || hits.route <= old.route)
    }

    /** `[x](说明:1.md)` 会被当成网址，不能这样写。 */
    fun rewrite(): String =
        places().flatMap(::withOrWithoutExtension).firstOrNull { (isWiki || !Target.hasScheme(it)) && reaches(it) } ?: "/$want"

    /** 照原来的风格可以写成什么，最像的在前面。 */
    private fun places(): List<String> {
        val written = link.target.replace('\\', '/')
        if (written.startsWith("/")) return listOf("/$want")
        val relative = Links.relative(want, from)
        if (Links.isExplicitlyRelative(written)) {
            return listOf(if (written.startsWith("./") && !relative.startsWith("../")) "./$relative" else relative)
        }
        val count = written.split('/').size
        if (old.route == LinkFinder.Route.RELATIVE) {
            if (!isWiki) return listOf(relative)
            // 双链里的 `../` 别的软件不认，写成从根算起的。
            if (count > 1 && !relative.startsWith("../")) return listOf(relative, want)
        }
        if (old.route <= LinkFinder.Route.ROOT && (count > 1 || !isWiki)) return listOf(want)
        val parts = want.steps()
        return (minOf(count, parts.size)..parts.size).map { parts.takeLast(it).joinToString("/") }
    }

    private fun withOrWithoutExtension(place: String): List<String> {
        val written = link.target.split('/', '\\').lastOrNull { it.isNotEmpty() } ?: ""
        val isShort = Links.isDoc(want) && Links.key(written) != Links.key(Links.name(path)) && '.' in place
        return if (isShort) listOf(place.substringBeforeLast('.'), place) else listOf(place)
    }
}
