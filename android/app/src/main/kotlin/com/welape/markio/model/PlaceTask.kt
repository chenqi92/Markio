package com.welape.markio.model

import com.welape.markio.library.Overlap
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceStatus

/** 来源的事，要弹窗才做得完的。 */
sealed interface PlaceTask {
    val place: Place

    /** 改地址和密码，或者重新选文件夹、重新登录、核对证书。 */
    data class Mend(override val place: Place) : PlaceTask
    data class Settings(override val place: Place) : PlaceTask
    data class Host(override val place: Place) : PlaceTask
    data class Rename(override val place: Place) : PlaceTask

    /** 还有几个文件没传上去。 */
    data class Leave(override val place: Place, val unsent: Int) : PlaceTask

    /** 新选的文件夹里，原来的文档没找到几篇。 */
    data class Doubt(override val place: Place, val tree: String, val overlap: Overlap) : PlaceTask

    /** 从应用自己这里搬到手机的文件夹里。 */
    data class Rehome(override val place: Place) : PlaceTask
}

/** 等多久都不会自己好的来源。 */
val AppModel.broken get() = places.filter { status[it.id]?.needsYou() == true }

/** 哪个来源、出了什么事，一句话。话里已经有名字的不再说一遍。 */
fun AppModel.complaint(place: Place): String {
    val why = status[place.id]?.trouble.orEmpty()
    return if ("“${place.name}”" in why) why else "${place.name}：$why"
}

/** 只看不改，还是能写。改成只看之前，手上写到一半的先存好；改成能写，没存进去的马上再存一次。 */
fun AppModel.setReadOnly(place: Place, isReadOnly: Boolean) = run {
    if (isReadOnly) keeping.saveAll()
    library.setReadOnly(place.id, isReadOnly)
    if (!isReadOnly) keeping.saveAll()
}

/** 断开。还有没传上去的，先问一句。 */
fun AppModel.disconnect(place: Place, isSure: Boolean = false) = run {
    keeping.saveAll()
    val unsent = if (isSure) 0 else library.unsent(place.id)
    if (unsent > 0) placing = PlaceTask.Leave(place, unsent) else {
        leave { it.place == place.id }
        if (placeOf(section)?.id == place.id) section = AppModel.Section.Shelf
        library.remove(place.id)
    }
}

/** 做到第几件了，一共几件。 */
val PlaceStatus.steps get() = progress?.let { "${it.done} / ${it.all}" }
