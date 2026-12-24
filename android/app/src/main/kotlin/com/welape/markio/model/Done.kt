package com.welape.markio.model

import com.welape.markio.library.ReplaceReport

/** 改完好几个文件，底下说一声：改了多少，哪些没改，能撤销。 */
class Done(
    val report: ReplaceReport,
    /** 这是撤销以后说的。 */
    val isBack: Boolean = false,
    /** 撤销、重做过以后还要做什么。给的是这一次的结果，和是不是改回去了。 */
    internal val after: (suspend (ReplaceReport, Boolean) -> Unit)? = null,
) {
    val words get() = if (report.changed.isEmpty()) "一处也没改" else (if (isBack) "改回去了：" else "改了 ") + "${report.changed.size} 个文件里的 ${report.count} 处"
    val left get() = report.skipped.map { "${it.path.substringAfterLast('/')}：${it.why}" }
}

/** 撤销刚才那一次。后来又改过的跳过，说出来。 */
fun AppModel.undo(done: Done) = act {
    this.done = null
    keeping.saveAll()
    val next = library.undo(done.report)
    // 新建的那几篇撤掉就没有了，开着的跟着让开。
    val gone = next.changed.map { it.doc }.filter { library.card(it) == null }
    if (gone.isNotEmpty()) leave { it.id in gone }
    // 重做过的就是改了，还能再撤销。
    done.after?.invoke(next, !done.isBack)
    this.done = Done(next, !done.isBack, done.after)
    refresh()
}
