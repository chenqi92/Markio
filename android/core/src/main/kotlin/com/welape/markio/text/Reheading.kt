package com.welape.markio.text

/**
 * 一篇里有个标题换了说法，指着它的链接怎么跟着写。规则和用例在 `dialect/heading.json`，几端一样。
 *
 * 原来写标题原文的还写原文，写锚点的还写锚点。同名的几个标题会重新编号，指着没改的那几个的也跟着对。
 * 原来就断着、有歧义的不动，猜错了比断着更糟。
 */
class Reheading private constructor(private val path: String, private val before: List<Heading>, private val after: List<Heading>, files: Links.Catalog) {
    /** 一篇里改哪几处，从后往前排。[left] 是该改却写不进去的，位置是整个链接。 */
    class Change(val edits: List<TextEdit>, val left: List<Span>)

    private val old = HeadingIndex(before)
    private val new = HeadingIndex(after)
    private val finder = LinkFinder(files)

    /** `text` 是 `place` 这一篇的全文，标题在这一篇里的话，要是已经改过的样子。 */
    fun change(text: String, place: String): Change {
        val links = analyze(text).links
        val wanted = LinkedHashMap<Span, String>()
        val holders = HashMap<Span, Span>()
        val left = ArrayList<Span>()
        for (link in links) {
            val at = link.anchor?.takeIf { !link.isExternal }?.let(old::find) ?: continue
            if (new.find(link.anchor) == at || !points(link, place)) continue
            val range = anchorRange(link, text)
            // 几个引用式链接共用一处定义，只改一次。
            if (range != null && range in wanted) continue
            val fresh = range?.let { rename(link.anchor, at, link, text, it) }
            if (range == null || fresh == null) {
                left.add(link.range)
                continue
            }
            wanted[range] = fresh
            holders[range] = link.range
        }
        var edits = wanted.map { (range, words) -> TextEdit(range, words) }.sortedByDescending { it.range.start }
        if (edits.isNotEmpty() && !readsBack(Edits.put(edits, text), links)) {
            // 有一处写进去就不成链接了，那就一处处来，能改的都改。
            edits = edits.filter { edit -> readsBack(Edits.put(listOf(edit), text), links).also { if (!it) left.add(holders.getValue(edit.range)) } }
        }
        return Change(edits, left.sortedBy { it.start })
    }

    private fun points(link: Link, place: String): Boolean =
        if (link.target.isEmpty()) isSameText(place, path) else finder.find(link.target, place)?.only?.let { isSameText(it, path) } ?: false

    /** 井号后面到哪里为止，两头的空格不算。写成 `&#35;` 这样的不认。 */
    private fun anchorRange(link: Link, text: String): Span? {
        // 双链里井号前面可以空着。
        val hash = (link.targetRange.end until text.length).firstOrNull { !text[it].isSpace } ?: return null
        if (text[hash] != '#') return null
        var from = hash + 1
        var to = LinkPlace.of(link, text).anchorEnd(text, hash)
        while (from < to && text[from].isSpace) from++
        while (to > from && text[to - 1].isSpace) to--
        return if (from < to) Span(from, to) else null
    }

    /** 新的锚点怎么写。写不了就是空的。 */
    private fun rename(anchor: String, at: Int, link: Link, text: String, range: Span): String? {
        val place = LinkPlace.of(link, text)
        for (name in names(anchor, at, isWiki = place == LinkPlace.WIKI)) {
            if (new.find(name) != at) continue
            if (place != LinkPlace.WIKI) return place.write(name, text.cut(range), isCareful = false)
            // 双链里这几个字没法直接写。
            if (name.none { it in "|[]" || isControl(it.code) }) return name
        }
        return null
    }

    /** 可以写成什么，最像原来的在前面。 */
    private fun names(anchor: String, at: Int, isWiki: Boolean): List<String> {
        val was = before[at]
        val now = after[at]
        val wanted = anchor.trimmed()
        val chain = old.chain(wanted)
        // `二章#小结` 这样一层层写的，只换变了的那一层。
        val nested = if (chain.size > 1) chain.joinToString("#") { if (before[it.at].text == after[it.at].text) it.part else after[it.at].text.trimmed() } else null
        val isText = Links.key(wanted) == Links.key(was.text.trimmed())
        val prefersText = if (isText && isSameText(wanted, was.anchor)) isWiki else isText
        return listOfNotNull(nested) + if (prefersText) listOf(now.text.trimmed(), now.anchor) else listOf(now.anchor, now.text.trimmed())
    }

    /** 改完重新解析一遍：链接一个不多一个不少，该指哪个标题的指到了，别的没变。 */
    private fun readsBack(text: String, links: List<Link>): Boolean {
        val now = analyze(text).links
        return now.size == links.size && links.indices.all { index ->
            val was = links[index]
            val link = now[index]
            if (link.kind != was.kind || link.target != was.target || was.label != null && link.label != was.label) return@all false
            if (link.anchor == was.anchor) return@all true
            val at = was.anchor?.let(old::find)
            at != null && link.anchor != null && new.find(link.anchor) == at
        }
    }

    companion object {
        /** `path` 是标题在哪一篇。前后要一个对一个、只换了一个，多了少了就认不出谁是谁，返回空的。 */
        fun of(path: String, before: List<Heading>, after: List<Heading>, files: Links.Catalog): Reheading? {
            if (before.size != after.size || before.indices.count { !isSameText(before[it].text, after[it].text) } != 1) return null
            return Reheading(path, before, after, files)
        }
    }
}
