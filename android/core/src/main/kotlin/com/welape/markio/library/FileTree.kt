package com.welape.markio.library

import com.welape.markio.text.Natural

/** 一处来源的全部文件，按文件夹分好，不排序。用到哪个文件夹才排哪个，排过的记着。给出来的不会再变，哪个线程上都能看。 */
class FileTree internal constructor(
    val place: PlaceID,
    /** 还没看过磁盘，只有上次记得的文档。看完了会报一次 [LibraryEvent.Docs]，再来要一份就全了。 */
    val isPartial: Boolean,
    private val folders: Map<String, Group>,
) {
    /** `code` 是用例里的写法。 */
    enum class Order(val code: String) {
        NAME("name"), NAME_DOWN("name_down"),

        /** 新改的在前。文件夹还照名字。 */
        MODIFIED("modified"),
    }

    /** 一个文件夹里依次显示什么，最外层是空的。`showsExtras` 是连附件一起。 */
    fun children(folder: String = "", order: Order = Order.NAME, showsExtras: Boolean = false): List<FileNode> {
        val all = folders[folder]?.sorted(order) ?: return emptyList()
        return if (showsExtras) all else all.filter(::isPlain)
    }

    /** 在不在，是什么。 */
    fun node(path: String): FileNode? = folders[Paths.folder(path)]?.nodes?.get(Paths.name(path))

    /** 一个文件夹下面的全部文件，不管多深，先后不定。 */
    fun files(folder: String = ""): List<FileNode> {
        val out = ArrayList<FileNode>()
        val rest = arrayListOf(folder)
        while (rest.isNotEmpty()) for (node in folders[rest.removeAt(rest.size - 1)]?.nodes?.values.orEmpty()) if (node.isFolder) rest.add(node.path) else out.add(node)
        return out
    }

    /** 一个文件夹里全是代码工程的依赖和产物。 */
    internal fun isAside(folder: String): Boolean = folder.isNotEmpty() && files(folder).let { all -> all.isNotEmpty() && all.all { it.isAside } }

    /** 不看附件的时候要不要显示。文件夹要往下看：一层层下去有能看的，或者什么都没有，才显示。 */
    private fun isPlain(node: FileNode): Boolean = when (node.kind) {
        FileNode.Kind.DOC, FileNode.Kind.TEXT -> true
        FileNode.Kind.PICTURE, FileNode.Kind.OTHER -> false
        FileNode.Kind.FOLDER -> folders[node.path]?.let { it.hasWords || it.nodes.isEmpty() || it.folders.any(::isPlain) } ?: true
    }

    /** 照从上到下的样子一个个给出文件，附件也在里面。走到哪个文件夹才排哪个。 */
    internal fun walk(folder: String = ""): Iterator<FileNode> = iterator {
        for (node in children(folder, showsExtras = true)) if (node.isFolder) yieldAll(walk(node.path)) else yield(node)
    }

    /** 一个文件夹里的，按文件名放着。`old` 是变之前的：只变了几个的话，原来排好的接着用，不从头排。 */
    internal class Group(val nodes: Map<String, FileNode>, old: Group? = null) {
        val folders = nodes.values.filter { it.isFolder }
        val hasWords = nodes.values.any { it.kind == FileNode.Kind.DOC || it.kind == FileNode.Kind.TEXT }
        private val ready = HashMap<Order, List<FileNode>>()

        init {
            if (old != null) synchronized(old.ready) { HashMap(old.ready) }.takeIf { it.isNotEmpty() }?.let { patch(old, it) }
        }

        private fun patch(old: Group, sorted: Map<Order, List<FileNode>>) {
            val new = nodes.filter { (name, node) -> old.nodes[name] != node }.values
            val gone = old.nodes.filter { (name, node) -> nodes[name] != node }.keys
            if (new.size + gone.size > 64) return
            for ((order, list) in sorted) {
                val out = ArrayList<FileNode>(nodes.size)
                list.filterTo(out) { Paths.name(it.path) !in gone }
                val compare = comparator(order)
                for (node in new) out.add(-1 - out.binarySearch(node, compare), node)
                ready[order] = out
            }
        }

        fun sorted(order: Order): List<FileNode> = synchronized(ready) { ready.getOrPut(order) { sort(order) } }

        private fun sort(order: Order): List<FileNode> {
            // 名字分不出先后的看路径，每次都一样。
            val files = Natural.sorted(nodes.values.filter { !it.isFolder }.sortedBy { it.path }) { it.name }
            val heads = Natural.sorted(folders.sortedBy { it.path }) { it.name }
            return when (order) {
                Order.NAME -> heads + files
                Order.NAME_DOWN -> heads.asReversed() + files.asReversed()
                Order.MODIFIED -> heads + files.sortedByDescending { it.modified }
            }
        }
    }

    private companion object {
        val byName = Comparator<FileNode> { a, b -> Natural.compare(a.name, b.name) }.thenBy { it.path }

        /** 和 [Group.sort] 排出来的先后一样。 */
        fun comparator(order: Order): Comparator<FileNode> {
            val folderFirst = compareBy<FileNode> { !it.isFolder }
            return when (order) {
                Order.NAME -> folderFirst.then(byName)
                Order.NAME_DOWN -> folderFirst.then(byName.reversed())
                Order.MODIFIED -> folderFirst.thenComparator { a, b -> if (a.isFolder) 0 else b.modified.compareTo(a.modified) }.then(byName)
            }
        }
    }
}

/** 一处来源里有哪些文件。应用自己动了哪个就改哪个，看过磁盘再整个换上。 */
internal class Files {
    /** 看过磁盘了，是全的。 */
    var isWhole = false
    private var folders: HashMap<String, HashMap<String, FileNode>> = hashMapOf("" to HashMap())

    /** 上次给出去的，和那以后变过的文件夹。 */
    private var given: Map<String, FileTree.Group> = emptyMap()
    private val stale = hashSetOf("")

    /** 上面几层没有的也补上。原来就有的文件夹不动。 */
    fun put(node: FileNode) {
        val above = Paths.folder(node.path)
        if (above !in folders) put(FileNode(above, FileNode.Kind.FOLDER))
        if (node.isFolder) {
            if (node.path in folders) return
            folders[node.path] = HashMap()
            stale.add(node.path)
        }
        folders.getValue(above)[Paths.name(node.path)] = node
        stale.add(above)
    }

    /** 一个文件，或者整个文件夹。 */
    fun drop(path: String) {
        val above = Paths.folder(path)
        val node = folders[above]?.remove(Paths.name(path)) ?: return
        stale.add(above)
        if (!node.isFolder) return
        val rest = arrayListOf(path)
        while (rest.isNotEmpty()) {
            val next = rest.removeAt(rest.size - 1)
            stale.add(next)
            folders.remove(next)?.values?.forEach { if (it.isFolder) rest.add(it.path) }
        }
    }

    fun node(path: String): FileNode? = folders[Paths.folder(path)]?.get(Paths.name(path))

    /** 下面的全部，文件夹也在里面，外面的在前。 */
    fun all(folder: String = ""): List<FileNode> {
        val out = ArrayList<FileNode>()
        val rest = arrayListOf(folder)
        while (rest.isNotEmpty()) for (node in folders[rest.removeAt(rest.size - 1)]?.values.orEmpty()) {
            out.add(node)
            if (node.isFolder) rest.add(node.path)
        }
        return out
    }

    /** 换成新看到的，返回有没有哪里变了。和原来一样的文件夹不算变过。 */
    fun replace(new: Files): Boolean {
        val changed = new.folders.filter { (path, nodes) -> folders[path] != nodes }.keys + folders.keys.filter { it !in new.folders }
        val isNew = changed.isNotEmpty() || isWhole != new.isWhole
        stale.addAll(changed)
        folders = new.folders
        isWhole = new.isWhole
        return isNew
    }

    fun tree(place: PlaceID): FileTree {
        if (stale.isNotEmpty()) {
            val next = HashMap(given)
            // 给出去的不能再跟着变，所以另抄一份。
            for (path in stale) folders[path]?.let { next[path] = FileTree.Group(HashMap(it), given[path]) } ?: next.remove(path)
            given = next
            stale.clear()
        }
        return FileTree(place, !isWhole, given)
    }
}
