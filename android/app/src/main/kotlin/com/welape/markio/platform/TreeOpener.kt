package com.welape.markio.platform

import android.content.ContentResolver
import android.content.Context
import android.net.Uri
import com.welape.markio.library.Tree
import com.welape.markio.library.Trees

/** 打开用户用系统选择器挑过的文件夹。 */
class TreeOpener(private val context: Context) : Trees {
    override fun open(tree: String): Tree {
        val resolver: ContentResolver = context.contentResolver
        return PickedTree(resolver, Uri.parse(tree))
    }
}
