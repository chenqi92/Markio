package com.welape.markio.model

import com.welape.markio.editor.Editor
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.library.FileNode
import com.welape.markio.library.Session
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.AppModel.Spot
import com.welape.markio.side.SideState
import com.welape.markio.text.Span

/** 平板上才有的：标签怎么换怎么关，前进后退，和重开时照原样放回来。 */

/** 正开着的那一篇的编辑器。图片没有。 */
val AppModel.editor get() = doc?.let(keeping::find) as? Editor

// region 标签

/** 换到这一个标签，空的是书架。 */
fun AppModel.turn(id: DocID?) {
    if (id == doc) return
    trail.leave(here)
    if (id != null) tabs.use(id)
    spot = null
    doc = id
    touched()
}

/** 关掉几个。`isForgetting` 是文件要没了，不留着让人恢复。最后几个字编辑器自己会存好。 */
fun AppModel.closeTabs(ids: Set<DocID>, isForgetting: Boolean = false, isSure: Boolean = false) {
    if (ids.isEmpty()) return
    val unsaved = if (isForgetting || isSure) emptyList() else ids.mapNotNull { (keeping.find(it) as? Editor)?.takeIf(Editor::isUnsaved) }
    if (unsaved.isNotEmpty()) return Unit.also { closing = Closing(unsaved) { closeTabs(ids, isSure = true) } }
    // 恢复的时候光标还在原处。
    for (id in ids) (keeping.find(id) as? Editor)?.let { stances[id] = it.stance }
    val isHere = doc in ids
    if (isForgetting) tabs.forget(ids) else tabs.close(ids)
    // 回到上一个看着的，都关完了就是书架。
    if (isHere) { spot = null; doc = tabs.used.firstOrNull() }
    touched()
}

/** 最近关掉的那一个开回来。文件已经没了的跳过去，恢复再前面的一个。 */
fun AppModel.reopenTab() = act {
    while (true) {
        val last = tabs.closed.lastOrNull()?.tab ?: return@act
        val card = find(last.id) ?: library.card(last.id)?.also(::note)
        // 问的时候又关了、又恢复了别的，从头看起。
        if (tabs.closed.lastOrNull()?.tab?.id != last.id) continue
        tabs.reopen(card)
        if (card == null) continue
        turn(last.id)
        return@act
    }
}

/** 按最近用过的先后换。按住 Ctrl 的时候接着往下数，松开才算定下来。 */
fun AppModel.cycle(step: Int) {
    if (!isDesk) return
    val next = tabs.cycle(step, doc) ?: return
    if (next != doc) { spot = null; doc = next }
}

/** 左右隔壁的那一个，和从左数第几个。 */
fun AppModel.step(step: Int) { if (isDesk) tabs.beside(doc, step)?.let(::turn) }
fun AppModel.nth(at: Int) { if (isDesk) (if (at >= 8) tabs.list.lastOrNull() else tabs.list.getOrNull(at))?.let { turn(it.id) } }

/** 从最外面到这个标签，经过的每一层。来源里的头一层是来源的名字。 */
fun AppModel.rooms(tab: Tabs.Tab): List<String> =
    if (tab.isLoose) listOf("单独打开的") else listOf(placeOf(tab.place)?.name.orEmpty()) + tab.path.split('/').dropLast(1)

/** 侧栏换到这一样看。窄的地方没有侧栏，去那一页。 */
fun AppModel.look(view: Session.Side.View) {
    if (isDesk) return side.show(view)
    doc = null
    section = when (view) { Session.Side.View.FILES -> Section.Files; Session.Side.View.TODOS -> Section.Todos; else -> Section.Search }
}

/** 树里那一行露出来，选中它。 */
fun AppModel.showInTree(own: Where) {
    if (!isDesk) return
    side.show(Session.Side.View.FILES)
    own.above?.let(side.tree::expose)
    side.tree.reveal(own)
}

// endregion

// region 前进后退

internal val AppModel.here get() = Trail.Step(doc, editor?.selection?.start ?: 0)

/** 退一步或者进一步，已经没了的跳过去。 */
fun AppModel.travel(isBack: Boolean) {
    val next = trail.go(isBack, here) { it.doc == null || find(it.doc) != null } ?: return
    val id = next.doc
    if (id == null) { doc = null; return }
    // 关掉了的重新开，还只是看一眼，不会越退标签越多。
    if (isDesk) find(id)?.let { tabs.open(it, doc, isPassing = tabs[id]?.isPassing ?: true) }
    spot = Spot.Words(Span.at(next.place))
    doc = id
}

// endregion

// region 重开

/** 上次开着的放回来。等的时候已经打开了别的，就排在后面，不把它顶掉。 */
internal suspend fun AppModel.restore() {
    val last = library.lastSession()
    if (last == null) {
        // 头一回用，来源不多就先展开。
        if (places.size <= 3) for (place in places) side.tree.set(Where(place.id, ""), true)
        return
    }
    for (one in last.closed + last.tabs) if (one.doc !in stances) stances[one.doc] = one
    side.view = last.side.view
    side.width = last.side.width.toFloat().coerceIn(SideState.LEAST, SideState.MOST)
    side.isShown = last.side.isShown
    side.tree.restore(last.side.open, last.side.place?.takeIf { placeOf(it) != null })
    val list = last.tabs.mapNotNull { one ->
        val card = find(one.doc) ?: library.card(one.doc)?.also(::note) ?: return@mapNotNull null
        Tabs.Tab(card, one.isTemporary).copy(isPinned = one.isPinned)
    }
    val mine = tabs.list.filter { own -> list.none { it.id == own.id } }
    val used = (listOfNotNull(last.current) + list.map { it.id }).distinct() + mine.map { it.id }
    tabs.restore(list + mine, used, last.closed.map { Tabs.Tab(it.doc, it.place ?: it.doc, it.path) })
    isRestored = true
    if (doc == null && section == Section.Shelf && isDesk) doc = last.current?.takeIf { tabs[it] != null }
}

/** 现在开着什么。没有标签页的手机上只记得看过的停在哪里。 */
internal fun AppModel.session(): Session {
    for (one in keeping.open) (one as? Editor)?.let { stances[it.doc] = it.stance }
    fun saved(tab: Tabs.Tab) = (stances[tab.id] ?: Session.Tab(tab.id, null, tab.path)).copy(place = if (tab.isLoose) null else tab.place, path = tab.path, isPinned = tab.isPinned, isTemporary = tab.isPassing)
    val closed = tabs.closed.map { saved(it.tab) }
    val seen = stances.values.filter { one -> tabs[one.doc] == null && closed.none { it.doc == one.doc } }.toList()
    return Session(
        tabs.list.map(::saved), doc?.takeIf { tabs[it] != null }, (seen + closed).takeLast(MOST),
        Session.Side(side.view, side.width.toDouble(), side.isShown, side.tree.open, side.tree.place),
    )
}

private const val MOST = 40

// endregion

/** 是图片，不是能写的。 */
val DocCard.isPicture get() = FileNode.Kind.of(path) == FileNode.Kind.PICTURE
