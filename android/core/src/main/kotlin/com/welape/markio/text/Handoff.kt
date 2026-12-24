package com.welape.markio.text

/**
 * 带走几篇：抄出去的有哪些文件、各放在哪里、链接怎么写，离开这个资料库也看得到。规则和用例在 `dialect/handoff.json`，几端一样。
 *
 * 只算，不碰磁盘。原来的一个字都不动，改的都是抄出去的那份。
 *
 * `docs` 是选中的几篇。嵌在里面的文档总是一起带，`withLinked` 是它们链接到的也带上，只带一层。
 * `read` 给一篇的全文，读不到就是空的，当作没有。
 */
class Handoff(docs: List<String>, withLinked: Boolean, private val files: Links.Catalog, read: (String) -> String?) {
    /** `code` 是用例里的写法。 */
    enum class Why(val code: String) {
        /** 找不到这个文件。 */
        MISSING("missing"),

        /** 网上的图片，不去下载。 */
        NETWORK("network"),

        /** 指着一篇没有一起带走的。 */
        DOC("doc"),

        /** 新的写法写进去就不成链接了，留着原样。 */
        UNWRITABLE("unwritable"),
    }

    /** 没带上的一处：写在哪一篇里，原文怎么写的，为什么。 */
    data class Left(val path: String, val link: String, val why: Why)

    /** 要抄的一个文件。 */
    data class Copy(val from: String, val to: String, val isDoc: Boolean)

    private class Doc(val text: String) {
        val headings = analyze(text).headings
        val index = HeadingIndex(headings)
    }

    /** 抄出去的一篇写成什么样，和没带上的。 */
    private class Written(val text: String, val left: List<Left>)

    private val texts = LinkedHashMap<String, Doc>()
    private val goals = HashMap<String, String>()

    /** 文档在前，照给出来的次序；然后是附件。 */
    val copies: List<Copy>
    val left: List<Left>

    /** 去掉了几块账号。 */
    val secrets: Int

    init {
        val assets = LinkedHashSet<String>()
        val rest = ArrayDeque(docs.map { it to true })
        while (rest.isNotEmpty()) {
            val (path, isChosen) = rest.removeFirst()
            if (path in texts) continue
            val text = read(path) ?: continue
            texts[path] = Doc(text)
            val next = ArrayList<Pair<String, Boolean>>()
            for (link in analyze(text).links) {
                if (link.isExternal || link.target.isEmpty()) continue
                val goal = goal(link, path) ?: continue
                val isEmbedded = link.kind == Link.Kind.EMBED
                if (!Links.isDoc(goal)) assets.add(goal) else if (isEmbedded || withLinked && isChosen) next.add(goal to (isEmbedded && isChosen))
            }
            rest.addAll(0, next)
        }
        copies = place(texts.keys.toList(), assets.toList())
        left = texts.keys.flatMap { rewrite(it, emptySet()).left }
        secrets = texts.values.sumOf { doc -> analyze(doc.text).blocks.count { it.kind == Block.Kind.CREDENTIAL } }
    }

    /** 抄出去的这一篇写成什么样。`without` 是去掉不带的附件，指着它的留着原样。 */
    fun text(path: String, without: Set<String> = emptySet()): String = rewrite(path, without).text

    /** 有几个同名的，带走眼前看到的那一个。 */
    private fun goal(link: Link, path: String): String? = Links.resolve(link.target, path, files).firstOrNull()

    // region 放在哪里

    /** 选中的几篇共同的那一层往下照原样放，外面的附件放进一个文件夹。 */
    private fun place(docs: List<String>, assets: List<String>): List<Copy> {
        var top = docs.firstOrNull()?.let(Links::folder).orEmpty()
        for (path in docs) while (top.isNotEmpty() && !path.startsWith("$top/")) top = Links.folder(top)
        val out = ArrayList<Copy>()
        val used = HashSet<String>()
        fun put(path: String, goal: String, isDoc: Boolean) {
            val folder = Links.folder(goal)
            val name = Links.name(goal)
            val dot = name.lastIndexOf('.').let { if (it < 0) name.length else it }
            var now = goal
            var serial = 1
            while (!used.add(Links.key(now))) {
                val next = "${name.take(dot)} ${++serial}${name.drop(dot)}"
                now = if (folder.isEmpty()) next else "$folder/$next"
            }
            goals[path] = now
            out.add(Copy(path, now, isDoc))
        }
        fun inside(path: String): String? = if (top.isEmpty()) path else if (path.startsWith("$top/")) path.substring(top.length + 1) else null
        for (path in docs) put(path, inside(path) ?: path, isDoc = true)
        // 照原样放得下的先放，外面来的再去找空名字。
        for (path in assets) inside(path)?.let { put(path, it, isDoc = false) }
        for (path in assets) if (inside(path) == null) put(path, "附件/" + Links.name(path), isDoc = false)
        return out
    }

    // endregion
    // region 链接怎么写

    private fun rewrite(path: String, without: Set<String>): Written {
        val text = texts.getValue(path).text
        val found = analyze(text)
        val here = goals.getValue(path)
        val left = ArrayList<Left>()
        val wanted = LinkedHashMap<Int, String>()
        found.links.forEachIndexed { at, link ->
            fun leave(why: Why) {
                left.add(Left(path, text.cut(link.range), why))
            }
            val isShown = link.kind == Link.Kind.EMBED
            if (link.isExternal) return@forEachIndexed if (link.kind == Link.Kind.IMAGE || isShown) leave(Why.NETWORK) else Unit
            if (link.target.isEmpty()) {
                if (link.kind == Link.Kind.WIKI || isShown) wanted[at] = path
                return@forEachIndexed
            }
            val goal = goal(link, path) ?: return@forEachIndexed leave(Why.MISSING)
            if (goal !in goals) return@forEachIndexed leave(if (Links.isDoc(goal)) Why.DOC else Why.MISSING)
            if (goal !in without) wanted[at] = goal
        }
        val cuts = Secrets.cuts(found, text)

        /** 只改 `only` 这几处的样子。 */
        fun written(isCareful: Boolean, only: Set<Int>): String {
            val edits = HashMap<Span, TextEdit>()
            for ((at, goal) in wanted) if (at in only) edit(found.links[at], goal, here, text, isCareful).let { edits[it.range] = it }
            return Edits.put((edits.values + cuts).sortedByDescending { it.range.start }, text)
        }

        /** 该指到的都指到了，别的一个没变。 */
        fun isRight(now: String, only: Set<Int>): Boolean {
            val links = analyze(now).links
            return links.size == found.links.size && links.indices.all { at ->
                val link = links[at]
                val goal = wanted[at]?.takeIf { at in only } ?: return@all link.target == found.links[at].target && link.anchor == found.links[at].anchor
                goal == path && link.target.isEmpty() || Links.join(Links.folder(here), Target.decode(link.target))?.let { isSameText(it, goals.getValue(goal)) } ?: false
            }
        }
        for (isCareful in listOf(false, true)) written(isCareful, wanted.keys).let { if (isRight(it, wanted.keys)) return Written(it, left) }
        // 有一处写进去就不成链接了，那就一处处来，写不了的留着原样。
        var good = emptySet<Int>()
        for (at in wanted.keys) {
            val more = good + at
            if (isRight(written(true, more), more)) good = more else left.add(Left(path, text.cut(found.links[at].range), Why.UNWRITABLE))
        }
        return Written(written(true, good), left)
    }

    private fun edit(link: Link, goal: String, here: String, text: String, isCareful: Boolean): TextEdit {
        val place = LinkPlace.of(link, text)
        val safe = Links.relative(goals.getValue(goal), here).let { if (Target.hasScheme(it)) "./$it" else it }
        if (place != LinkPlace.WIKI) return TextEdit(link.targetRange, place.write(safe, text.cut(link.targetRange), isCareful))
        // 双链别的软件不一定认，写成普通的链接。
        val isPicture = link.kind == Link.Kind.EMBED && !Links.isDoc(goal)
        val isSelf = link.target.isEmpty()
        val shown = link.label ?: if (isPicture) "" else if (isSelf) link.anchor.orEmpty() else link.target + (link.anchor?.let { "#$it" } ?: "")
        // `|300` 是多宽，不是说明。
        val label = if (isPicture && shown.all { it.isAsciiDigit || it == 'x' }) "" else shown
        var to = if (isSelf) "" else LinkPlace.BARE.write(safe, "", isCareful)
        val anchor = link.anchor?.takeIf { !isPicture && !it.startsWith("^") }
        if (anchor != null) {
            val doc = texts[goal]
            val known = doc?.index?.find(anchor)?.let { doc.headings[it].anchor }
            to += "#" + LinkPlace.BARE.write(known ?: Anchors.slug(anchor), "", isCareful)
        }
        return TextEdit(link.range, "${if (isPicture) "!" else ""}[${Links.caption(label)}]($to)")
    }

    // endregion
}
