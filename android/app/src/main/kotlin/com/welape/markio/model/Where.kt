package com.welape.markio.model

import com.welape.markio.library.PlaceID
import com.welape.markio.library.Session

/** 一个文件或者文件夹在哪里。`path` 空的就是整个来源。 */
typealias Where = Session.Side.Folder

val Where.folder get() = path.substringBeforeLast('/', "")
val Where.name get() = path.substringAfterLast('/')

/** 外面一层。来源自己没有。 */
val Where.above get() = if (path.isEmpty()) null else Where(place, folder)

operator fun Where.div(name: String) = Where(place, if (path.isEmpty()) name else "$path/$name")

/** 在不在这个文件夹里面，不管隔几层。自己不算。 */
fun Where.isInside(other: Where) = place == other.place && path != other.path && (other.path.isEmpty() || path.startsWith(other.path + "/"))

/** 记下来时的写法。 */
val Where.key get() = "$place/$path"
fun whereOf(key: String) = Where(PlaceID.fromString(key.substringBefore('/')), key.substringAfter('/'))
