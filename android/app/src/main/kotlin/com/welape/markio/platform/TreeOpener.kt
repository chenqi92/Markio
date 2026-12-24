package com.welape.markio.platform

import android.content.Context
import android.net.Uri
import com.welape.markio.library.LoneFile
import com.welape.markio.library.Tree
import com.welape.markio.library.Trees

/** 打开用户用系统选择器挑过的文件夹，和单独交过来的文件。 */
class TreeOpener(private val context: Context) : Trees {
    override fun open(tree: String): Tree = PickedTree(context.contentResolver, Uri.parse(tree))
    override fun file(address: String): LoneFile = PickedFile(context, Uri.parse(address))
}
