package com.welape.markio.model

import com.welape.markio.library.ReplaceReport

/** 改完好几个文件，底下说一声：改了多少，哪些没改，能撤销。 */
class Done(val report: ReplaceReport, /** 这是撤销以后说的。 */ val isBack: Boolean = false) {
    val words get() = if (report.changed.isEmpty()) "一处也没改" else (if (isBack) "改回去了：" else "改了 ") + "${report.changed.size} 个文件里的 ${report.count} 处"
    val left get() = report.skipped.map { "${it.path.substringAfterLast('/')}：${it.why}" }
}

/** 撤销刚才那一次。后来又改过的跳过，说出来。 */
fun AppModel.undo(done: Done) = act {
    this.done = null
    keeping.saveAll()
    this.done = Done(library.undo(done.report), isBack = true)
    refresh()
}
