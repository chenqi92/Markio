package com.welape.markio.docs

import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.text.Compare
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** 一份原文，和 `other` 不一样的字垫着荧光。 */
@Composable
fun Compared(text: String, other: String, modifier: Modifier = Modifier) {
    val now = look
    val marked by produceState(AnnotatedString(text), text, other, now) {
        val marks = withContext(Dispatchers.Default) { Compare.marks(other, text) }
        value = buildAnnotatedString {
            append(text)
            for (mark in marks) addStyle(SpanStyle(now[Use.Ink], background = now[Use.Mark]), mark.start, mark.end)
        }
    }
    BasicText(marked, modifier, style(Voice.Text, 15f, leading = 1.7f))
}
