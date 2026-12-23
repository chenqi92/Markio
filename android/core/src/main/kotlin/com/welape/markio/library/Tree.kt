package com.welape.markio.library

import java.time.Instant

/**
 * 一棵文件夹树。普通文件夹是一个实现（[DiskTree]），用户用系统选择器挑的是另一个。
 *
 * 路径用 `/` 隔开，开头没有斜杠，最外面是空的。中间的文件夹没有就建。
 * 都会等磁盘或网络，库会放到别的线程上叫，同一棵树一次只有一个在写，读和列可能几个一起来。
 * 没弄成就抛 [Trouble]：不在了是 `NotFound`，那里已经有东西是 `Exists`，没有权限是 `NoPermission`，
 * 只能看是 `ReadOnly`，别的是 `Other`。`message` 会直接给人看，写成一句中文。
 */
interface Tree {
    data class Entry(
        val name: String,
        val isFolder: Boolean,
        val size: Long,
        val modified: Instant,
        /** 没变就不用重读。大小、时间、编号有什么拼什么；没法知道变没变就给空的，每次都会重读。 */
        val stamp: String,
        /** 云盘里的，还没下载到这台设备上。这样的只列出来，不主动去读。 */
        val isAway: Boolean = false,
    )

    /**
     * 换内容的时候断了，原来的还是不是完整的。
     * 不是的话库会先在自己那里留一份要写的，下次打开接着写完。
     */
    val isSteady: Boolean

    /**
     * 这一层里的，点开头的也要。软链接不要列，可能指到外面去。
     * 只要没看全就得抛，不能少给：少了的会被当成删了。
     */
    fun list(folder: String): List<Entry>

    /** 没有就是空的，不抛。问不到（没权限、断网）要抛。 */
    fun look(path: String): Entry?

    fun read(path: String): ByteArray

    /** 放一个新的。那里已经有东西就抛 `Exists`，绝不盖掉。没放成就别留下半截。 */
    fun create(path: String, data: ByteArray)

    /** 换掉那里的内容，文件还是那个文件。 */
    fun replace(path: String, data: ByteArray)

    /** 改名、挪地方。那里已经有东西就抛 `Exists`；只改大小写的不算。系统不会挪的，先抄过去、抄全了再删原来的。 */
    fun move(from: String, to: String)

    /** 真的删掉一个文件；是文件夹就连里面的一起。软链接只删链接自己。 */
    fun remove(path: String)

    companion object {
        /** 写到一半的文件用这个开头。被关掉留下来的，放了一天库会清掉。 */
        const val DRAFT = ".markio-tmp-"
    }
}

/** 从系统给的地址打开一棵树。权限已经没了的也先给一棵，用到时再抛 `NoPermission`。 */
fun interface Trees {
    fun open(tree: String): Tree
}
