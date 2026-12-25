package com.welape.markio.shell

import android.app.Activity
import android.view.KeyEvent
import android.view.KeyboardShortcutGroup
import android.view.KeyboardShortcutInfo
import com.welape.markio.ai.Shared
import com.welape.markio.editor.Editor
import com.welape.markio.editor.FormatItem
import com.welape.markio.editor.LINE_TOOLS
import com.welape.markio.editor.PagePrinter
import com.welape.markio.editor.ViewMode
import com.welape.markio.editor.copyAsFormat
import com.welape.markio.editor.formatCjkSpacing
import com.welape.markio.editor.pasteSmart
import com.welape.markio.library.CopyFormat
import com.welape.markio.library.Session.Side.View
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.Tabs
import com.welape.markio.model.Where
import com.welape.markio.model.closeTabs
import com.welape.markio.model.cycle
import com.welape.markio.model.editor
import com.welape.markio.model.look
import com.welape.markio.model.newDocFromClipboard
import com.welape.markio.model.nth
import com.welape.markio.model.reopenTab
import com.welape.markio.model.step
import com.welape.markio.model.travel
import com.welape.markio.text.LineTool

/** 一个快捷键。 */
data class Chord(val code: Int, val isCtrl: Boolean = false, val isShift: Boolean = false, val isAlt: Boolean = false) {
    fun matches(event: KeyEvent): Boolean {
        // 右边那个 Alt 在有的键盘上是拿来打字的，不算。
        val hasAlt = event.isAltPressed && event.metaState and KeyEvent.META_ALT_RIGHT_ON == 0
        return event.keyCode == code && event.isCtrlPressed == isCtrl && event.isShiftPressed == isShift && hasAlt == isAlt && !event.isMetaPressed
    }

    /** 给人看的写法。 */
    val label get() = listOfNotNull("Ctrl".takeIf { isCtrl }, "Alt".takeIf { isAlt }, "Shift".takeIf { isShift }, letter).joinToString("+")

    private val letter get() = NAMES[code] ?: when (code) {
        in KeyEvent.KEYCODE_A..KeyEvent.KEYCODE_Z -> "${'A' + (code - KeyEvent.KEYCODE_A)}"
        in KeyEvent.KEYCODE_0..KeyEvent.KEYCODE_9 -> "${code - KeyEvent.KEYCODE_0}"
        in KeyEvent.KEYCODE_F1..KeyEvent.KEYCODE_F12 -> "F${code - KeyEvent.KEYCODE_F1 + 1}"
        else -> "?"
    }

    val meta get() = (if (isCtrl) KeyEvent.META_CTRL_ON else 0) or (if (isShift) KeyEvent.META_SHIFT_ON else 0) or (if (isAlt) KeyEvent.META_ALT_ON else 0)

    private companion object {
        val NAMES = mapOf(
            KeyEvent.KEYCODE_TAB to "Tab", KeyEvent.KEYCODE_DPAD_UP to "↑", KeyEvent.KEYCODE_DPAD_DOWN to "↓", KeyEvent.KEYCODE_DPAD_LEFT to "←", KeyEvent.KEYCODE_DPAD_RIGHT to "→", KeyEvent.KEYCODE_LEFT_BRACKET to "[",
            KeyEvent.KEYCODE_RIGHT_BRACKET to "]", KeyEvent.KEYCODE_SLASH to "/", KeyEvent.KEYCODE_EQUALS to "+", KeyEvent.KEYCODE_MINUS to "-", KeyEvent.KEYCODE_COMMA to ",", KeyEvent.KEYCODE_PERIOD to ".", KeyEvent.KEYCODE_APOSTROPHE to "'",
        )
    }
}

/** 能做的一件事。快捷键、快速打开、系统的快捷键一览用的是同一份。 */
class Act(val name: String, val key: Chord? = null, val need: Need = Need.Always, val isOn: ((AppModel) -> Boolean)? = null, val run: (Hands) -> Unit) {
    /** 做的时候手边有什么。 */
    class Hands(val model: AppModel, val activity: Activity?, private val own: Editor? = null) { val editor: Editor? get() = own ?: model.editor }

    /** 要有什么才做得了。用不上的在快速打开里不出现。 */
    enum class Need(val holds: (AppModel) -> Boolean) {
        Always({ true }), Desk({ it.isDesk }), Doc({ it.doc != null }), Tab({ it.isDesk && it.doc != null }), Tabs({ it.tabs.list.isNotEmpty() && it.isDesk }), Closed({ it.isDesk && it.tabs.closed.isNotEmpty() }),
        Editor({ it.editor != null }), Writing({ it.editor?.isLocked == false }), Page({ it.editor?.run { !isLocked && modes.size > 1 } == true }), Modes({ (it.editor?.modes?.size ?: 0) > 1 }), Title({ it.editor?.run { !isLocked && heading >= 0 } == true }),

        /** 光标就在源码里。 */
        Code({ it.editor?.isTyping == true }),

        /** 键盘在正文里，不在查找那一条、不在起名字的那一格。 */
        Here({ it.editor?.run { isActive && !isLocked } == true }),
        /** 选好了模型，手上也有一篇。 */
        Aided({ it.aide.isReady && it.editor != null }),
        Flagged({ it.editor?.hasFlags == true }), Dropping({ it.editor?.run { hasFlags && !isLocked } == true }),
    }

    companion object {
        private fun ctrl(code: Int, isShift: Boolean = false, isAlt: Boolean = false) = Chord(code, true, isShift, isAlt)
        private fun alt(code: Int) = Chord(code, isAlt = true)

        private val desk = listOf(
            Act("快速打开", ctrl(KeyEvent.KEYCODE_K)) { it.model.quick = "" },
            Act("命令", ctrl(KeyEvent.KEYCODE_P, isShift = true)) { it.model.quick = ">" },
            Act("新建文档", ctrl(KeyEvent.KEYCODE_N)) { it.model.newDoc() },
            Act("从模板新建…") { it.model.showTemplatePicker = true },
            Act("从剪贴板新建", ctrl(KeyEvent.KEYCODE_N, isShift = true)) { hands -> hands.activity?.let(hands.model::newDocFromClipboard) },
            Act("随手记", ctrl(KeyEvent.KEYCODE_U, isShift = true)) { it.model.showQuickNote = true },
            Act("新建文件夹") { it.model.newFolder() },
            Act("今日笔记", ctrl(KeyEvent.KEYCODE_D, isShift = true)) { it.model.today() },
            Act("日记月历…") { it.model.showCalendar = true },
            Act("写作统计…") { it.model.showLibraryStats = true },
            Act("导入笔记…") { it.model.showImportSheet = true },
            Act("剪藏网页…") { it.model.webClipInitialUrl = "" },
            Act("订阅…") { hands ->
                if (hands.model.isDesk && hands.model.hasFeedSubscriptions) hands.model.side.showFeeds()
                else hands.model.showFeedsSheet = true
            },
            Act("关系图…") { it.model.graphScope = com.welape.markio.docs.GraphScope.Full },
            Act("打开文件…", ctrl(KeyEvent.KEYCODE_O)) { it.model.picking = "" },
            Act("打开文件夹…", ctrl(KeyEvent.KEYCODE_O, isShift = true)) { it.model.isPickingFolder = true },
            Act("关掉标签", ctrl(KeyEvent.KEYCODE_W), Need.Doc) { hands -> with(hands.model) { val now = doc; if (isDesk && now != null) closeTabs(setOf(now)) else back() } },
            Act("恢复关掉的标签", ctrl(KeyEvent.KEYCODE_T, isShift = true), Need.Closed) { it.model.reopenTab() },
            Act("关掉别的标签", need = Need.Tab) { it.model.closeTabs(it.model.tabs.ids(Tabs.Others.Rest, it.model.doc)) },
            Act("全部关掉", need = Need.Tabs) { it.model.closeTabs(it.model.tabs.ids(Tabs.Others.All)) },
            Act("上一个用过的标签", ctrl(KeyEvent.KEYCODE_TAB), Need.Tabs) { it.model.cycle(1) },
            Act("倒着换标签", ctrl(KeyEvent.KEYCODE_TAB, isShift = true), Need.Tabs) { it.model.cycle(-1) },
            Act("左边的标签", ctrl(KeyEvent.KEYCODE_LEFT_BRACKET, isShift = true), Need.Tabs) { it.model.step(-1) },
            Act("右边的标签", ctrl(KeyEvent.KEYCODE_RIGHT_BRACKET, isShift = true), Need.Tabs) { it.model.step(1) },
            Act("后退", alt(KeyEvent.KEYCODE_DPAD_LEFT)) { it.model.travel(isBack = true) },
            Act("前进", alt(KeyEvent.KEYCODE_DPAD_RIGHT)) { it.model.travel(isBack = false) },
            Act("侧栏", ctrl(KeyEvent.KEYCODE_L, isShift = true), Need.Desk, { it.side.isOut }) { it.model.side.run { put(!isOut) } },
            Act("书架") { it.model.go(Section.Shelf) },
            Act("文件树", ctrl(KeyEvent.KEYCODE_E, isShift = true)) { it.model.look(View.FILES) },
            Act("在全部文件里查找", ctrl(KeyEvent.KEYCODE_F, isShift = true)) { it.model.look(View.SEARCH) },
            Act("全部标签") { it.model.look(View.TAGS) },
            Act("全部待办") { it.model.look(View.TODOS) },
            Act("回收站") { it.model.go(Section.Bin) },
            Act("问", ctrl(KeyEvent.KEYCODE_J), isOn = { it.aide.isOpen }) { it.model.aide.toggle() },
        )

        private val doc = listOf(
            Act("存", ctrl(KeyEvent.KEYCODE_S), Need.Editor) { hands -> hands.editor?.let { hands.model.finish(it::save) } },
            Act("另存为…", ctrl(KeyEvent.KEYCODE_S, isShift = true), Need.Editor) { hands -> hands.model.savingAs = hands.editor?.card?.file },
            Act("打印或存成 PDF", ctrl(KeyEvent.KEYCODE_E), Need.Modes) { hands -> hands.activity?.let { PagePrinter(hands.editor!!).print(it) } },
            Act("导出 PDF…", need = Need.Modes) { it.editor?.let { one -> it.model.exportingPdf = one.doc } },
            Act("导出 Word (.docx)…", need = Need.Modes) { it.editor?.let { one -> it.model.exportingDocx = one.doc } },
            Act("导出电子书 (.epub)…", need = Need.Modes) { it.editor?.let { one -> it.model.exportingEpub = one.doc } },
            Act("导出网页…", need = Need.Modes) { it.editor?.let { one -> it.model.exporting = one.doc } },
            Act("发布预览…", need = Need.Modes) { it.editor?.let { one -> it.model.publishingDoc = one.doc } },
            Act("这一篇附近的关系图…", need = Need.Modes) { it.editor?.let { one -> it.model.graphScope = com.welape.markio.docs.GraphScope.Neighborhood(one.doc) } },
            Act("中英文之间加空格", need = Need.Writing) { it.editor?.formatCjkSpacing() },
            Act("纯文字粘贴", ctrl(KeyEvent.KEYCODE_V, isShift = true), Need.Here) { hands ->
                val act = hands.activity ?: return@Act
                hands.editor?.pasteSmart(act, plainOnly = true)
            },
            Act("拷贝微信公众号样式", need = Need.Editor) { hands -> hands.activity?.let { act -> hands.editor?.copyAsFormat(act, CopyFormat.WeChat) } },
            Act("字数与阅读时间…", need = Need.Editor) { it.model.ask = AppModel.Ask.Stats },
            Act("以前的版本", ctrl(KeyEvent.KEYCODE_Y, isShift = true), Need.Editor) { it.model.ask = AppModel.Ask.History },
            Act("查找", ctrl(KeyEvent.KEYCODE_F), Need.Editor) { it.editor?.finding?.open(isReplacing = false) },
            Act("查找和替换", ctrl(KeyEvent.KEYCODE_F, isAlt = true), Need.Writing) { it.editor?.finding?.open(isReplacing = true) },
            Act("下一处", Chord(KeyEvent.KEYCODE_F3), Need.Editor) { it.editor?.finding?.run { if (isShown) go(false) else open(false) } },
            Act("上一处", Chord(KeyEvent.KEYCODE_F3, isShift = true), Need.Editor) { it.editor?.finding?.run { if (isShown) go(true) else open(false) } },
            Act("跳到第几行…", ctrl(KeyEvent.KEYCODE_G), Need.Editor) { it.model.quick = ":" },
            Act("改标题，链接跟着改…", need = Need.Title) { it.model.ask = AppModel.Ask.Retitle },
            Act("带走一份…", need = Need.Editor) { hands -> hands.editor?.card?.takeIf { it.isDoc && !it.isLoose }?.let { hands.model.handOff(listOf(Where(it.place, it.path))) } },
            Act("跳到哪一节…", need = Need.Modes) { it.model.quick = "#" },
            Act("源码", ctrl(KeyEvent.KEYCODE_1), Need.Modes, { it.editor?.mode == ViewMode.Code }) { it.editor?.turn(ViewMode.Code) },
            Act("对照", ctrl(KeyEvent.KEYCODE_2), Need.Modes, { it.editor?.mode == ViewMode.Both }) { it.editor?.turn(ViewMode.Both) },
            Act("排版", ctrl(KeyEvent.KEYCODE_3), Need.Modes, { it.editor?.mode == ViewMode.Page }) { it.editor?.turn(ViewMode.Page) },
            Act("大纲和链接", ctrl(KeyEvent.KEYCODE_R, isShift = true), Need.Editor, { if (it.isDesk) it.showsOutline else it.showsPhoneOutline }) { hands -> hands.model.toggleOutline(!hands.model.isDesk) },
            Act("专注", ctrl(KeyEvent.KEYCODE_PERIOD), Need.Modes, { it.sight.isFocusing }) { it.model.focus() },
            Act("自动换行", alt(KeyEvent.KEYCODE_Z), Need.Editor, { it.sight.isWrapped }) { it.model.sight.run { isWrapped = !isWrapped } },
            Act("空格和制表符", need = Need.Editor, isOn = { it.sight.showsBlanks }) { it.model.sight.run { showsBlanks = !showsBlanks } },
            Act("放大", ctrl(KeyEvent.KEYCODE_EQUALS)) { it.model.sight.step(1) },
            Act("缩小", ctrl(KeyEvent.KEYCODE_MINUS)) { it.model.sight.step(-1) },
            Act("实际大小", ctrl(KeyEvent.KEYCODE_0)) { it.model.sight.zoom = 1f },
            Act("折起或打开这一节", alt(KeyEvent.KEYCODE_LEFT_BRACKET), Need.Code) { it.editor?.code?.toggleHere() },
            Act("全部折起", need = Need.Editor) { it.editor?.code?.foldAll(true) },
            Act("全部打开", need = Need.Editor) { it.editor?.code?.foldAll(false) },
        )

        private val steps = listOf(
            Act("撤销", ctrl(KeyEvent.KEYCODE_Z), Need.Here) { it.editor?.undo() },
            Act("重做", ctrl(KeyEvent.KEYCODE_Y), Need.Here) { it.editor?.redoStep() },
        )

        /** 光标不在源码里也去得了：翻到那里，两面都跟着。 */
        val flags = listOf(
            Act("加上或去掉书签", ctrl(KeyEvent.KEYCODE_F2), Need.Editor) { it.editor?.toggleFlag() },
            Act("下一个书签", Chord(KeyEvent.KEYCODE_F2), Need.Flagged) { it.editor?.goFlag(isBack = false) },
            Act("上一个书签", Chord(KeyEvent.KEYCODE_F2, isShift = true), Need.Flagged) { it.editor?.goFlag(isBack = true) },
            Act("删掉带书签的行", need = Need.Dropping) { it.editor?.runOnFlags(LineTool.DELETE) },
            Act("只留带书签的行", need = Need.Dropping) { it.editor?.runOnFlags(LineTool.KEEP) },
            Act("去掉全部书签", need = Need.Flagged) { it.editor?.forgetFlags() },
        )

        /** 带快捷键的只管光标在的那一行，键盘得在源码里；别的在哪种看法里都能用。 */
        private val lineKeys = mapOf(
            LineTool.MOVE_UP to alt(KeyEvent.KEYCODE_DPAD_UP), LineTool.MOVE_DOWN to alt(KeyEvent.KEYCODE_DPAD_DOWN), LineTool.DUPLICATE to Chord(KeyEvent.KEYCODE_D, isShift = true, isAlt = true),
            LineTool.DELETE to ctrl(KeyEvent.KEYCODE_K, isShift = true), LineTool.JOIN to alt(KeyEvent.KEYCODE_J), LineTool.COMMENT to ctrl(KeyEvent.KEYCODE_SLASH),
        )
        private val lines = LINE_TOOLS.flatten().map { (tool, name) -> Act(name, lineKeys[tool], if (tool in lineKeys) Need.Code else Need.Writing) { it.editor?.run(tool) } }
        private val formats = FormatItem.all.map { item -> Act(item.name, item.chord, Need.Page) { it.editor?.choosing?.take(item) } }

        private val tasks = Shared.tasks.map { task -> Act(task.name, need = Need.Aided) { hands -> hands.editor?.let { hands.model.aide.start(task, it) } } }

        val all = desk + steps + doc + lines + flags + formats + tasks

        /** 列表里写不下第二个的那几个快捷键。 */
        private val also = listOf(
            Act("快速打开", ctrl(KeyEvent.KEYCODE_P)) { it.model.quick = "" },
            Act("查找和替换", ctrl(KeyEvent.KEYCODE_H), Need.Writing) { it.editor?.finding?.open(isReplacing = true) },
            Act("重做", ctrl(KeyEvent.KEYCODE_Z, isShift = true), Need.Here) { it.editor?.redoStep() },
        ) +
            (0..8).map { at -> Act("第 ${at + 1} 个标签", alt(KeyEvent.KEYCODE_1 + at), Need.Tabs) { it.model.nth(at) } }

        /** 带快捷键的全部，一个键只管一件事。 */
        internal val keyed get() = (all + also).filter { it.key != null }

        /** 按下去的是哪一件，做了就返回真。格式的那些由正文自己收。 */
        fun press(model: AppModel, activity: Activity?, event: KeyEvent): Boolean {
            if (event.action != KeyEvent.ACTION_DOWN || !model.isLoaded) return false
            if (model.quick != null && event.keyCode != KeyEvent.KEYCODE_K) return false
            // F2 在树里是改名。
            if (event.keyCode == KeyEvent.KEYCODE_F2 && model.isInTree) return false
            val act = (desk + steps + doc + lines + flags + also).firstOrNull { it.key?.matches(event) == true && it.need.holds(model) } ?: return false
            // 开关按住不放的只算一下，不然一直闪。
            if (event.repeatCount == 0 || act.isOn == null) act.run(Hands(model, activity))
            return true
        }

        /** 键盘在正文里，按到正文自己手上的：撤销、重做、格式。返回假就照系统平常的来。 */
        fun typed(editor: Editor, event: KeyEvent): Boolean {
            val act = (steps + also + if (editor.modes.size > 1) formats else emptyList()).firstOrNull { (it.need == Need.Here || it.need == Need.Page) && it.key?.matches(event) == true } ?: return false
            act.run(Hands(editor.model, null, editor))
            return true
        }

        /** 按住搜索键加斜杠，系统列出来的一览。 */
        fun shortcuts(model: AppModel): List<KeyboardShortcutGroup> = listOf("标签和侧栏" to desk, "这一篇" to steps + doc, "行" to lines + flags, "格式" to formats).mapNotNull { (title, some) ->
            val keys = some.filter { it.key != null && it.need.holds(model) }.map { KeyboardShortcutInfo(it.name, it.key!!.code, it.key.meta) }
            if (keys.isEmpty()) null else KeyboardShortcutGroup(title, keys)
        }
    }
}

private val FormatItem.chord get() = if (key == 0) null else Chord(key, true, isShift, isAlt)
