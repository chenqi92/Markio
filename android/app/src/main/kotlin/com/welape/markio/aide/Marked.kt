package com.welape.markio.aide

import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.withStyle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.Proposal
import com.welape.markio.text.Compare
import com.welape.markio.text.Compare.Piece

/** 旧的新的并在一起，拆成一行一条：再长也只摆看得见的几行。 */
object Marked {
    /** 换行写法不一样的不算改过。 */
    fun rows(old: String, new: String): List<List<Piece>> = rows(Compare.merged(old.replace("\r\n", "\n"), new.replace("\r\n", "\n")))

    fun of(change: Proposal): List<List<Piece>> = when (change) {
        is Proposal.Edit -> rows(change.old, change.new)
        is Proposal.Append -> rows(listOf(Piece(change.text.trim('\n'), Piece.Kind.NEW)))
        is Proposal.Create -> rows(listOf(Piece(change.text.trim('\n'), Piece.Kind.NEW)))
    }

    private fun rows(pieces: List<Piece>): List<List<Piece>> {
        val out = arrayListOf(ArrayList<Piece>())
        for (piece in pieces) piece.text.split('\n').forEachIndexed { at, line ->
            if (at > 0) out += ArrayList<Piece>()
            if (line.isNotEmpty()) out.last() += piece.copy(text = line)
        }
        return out
    }
}

/** 念出来的样子。颜色和划线听不出来，去掉的、新添的都要说。 */
internal fun spoken(row: List<Piece>): String = row.joinToString("") { piece ->
    when (piece.kind) {
        Piece.Kind.SAME -> piece.text
        Piece.Kind.GONE -> "，去掉“${piece.text}”，"
        Piece.Kind.NEW -> "，新添“${piece.text}”，"
    }
}.replace("，，", "，").trim('，')

/** 去掉的划掉，新添的垫着荧光。 */
@Composable
internal fun MarkedRow(row: List<Piece>, modifier: Modifier = Modifier) {
    val now = look
    val words = buildAnnotatedString {
        for (piece in row) when (piece.kind) {
            Piece.Kind.SAME -> append(piece.text)
            Piece.Kind.GONE -> withStyle(SpanStyle(now[Use.Bad], textDecoration = TextDecoration.LineThrough)) { append(piece.text) }
            Piece.Kind.NEW -> withStyle(SpanStyle(now[Use.Ink], background = now[Use.Mark])) { append(piece.text) }
        }
    }
    BasicText(words, if (row.all { it.kind == Piece.Kind.SAME }) modifier else modifier.semantics { contentDescription = spoken(row) }, style(Voice.Text, 15f, leading = 1.6f))
}
