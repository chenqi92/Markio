package com.welape.markio.editor

import android.content.Intent
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.LocalContext
import com.welape.markio.design.Glyph
import com.welape.markio.design.Use
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Split

@Composable
internal fun EditorMenu(editor: Editor, isOpen: Boolean, close: () -> Unit, pick: () -> Unit, ink: () -> Unit, history: () -> Unit, rename: () -> Unit) {
    val context = LocalContext.current
    fun then(act: () -> Unit): () -> Unit = { close(); act() }
    DropdownMenu(isOpen, close) {
        Choice("手写", Glyph.Pen, act = then(ink))
        Choice("插入图片", Glyph.Image, act = then(pick))
        Split()
        Choice("分享原文", Glyph.Share, act = then {
            val send = Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, editor.draft.text).putExtra(Intent.EXTRA_SUBJECT, editor.card.name)
            context.startActivity(Intent.createChooser(send, null))
        })
        Choice("打印或存成 PDF", Glyph.Print, act = then { PagePrinter(editor).print(context) })
        Choice("以前的版本", Glyph.History, act = then(history))
        Choice("改名", Glyph.Edit, act = then(rename))
        Split()
        Choice("删除", Glyph.Bin, Use.Bad, act = then { editor.model.trash(editor.card) })
    }
}
