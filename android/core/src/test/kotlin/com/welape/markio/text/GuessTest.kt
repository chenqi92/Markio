package com.welape.markio.text

import java.io.File
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import org.json.JSONObject

/** `dialect/quick.json`：快速打开时打的几个字和名字像不像。 */
class GuessTest {
    private val file = JSONObject(File(dialect, "quick.json").readText())

    @Test fun 对得上哪几段() {
        for (item in file.getJSONArray("match")) {
            item as JSONObject
            val guess = Guess.of(item.getString("words"), item.getString("file"), item.optString("path"))
            val want = if (item.isNull("marks")) null else item.getJSONArray("marks").map { (it as org.json.JSONArray).let { mark -> Span(mark.getInt(0), mark.getInt(1)) } }
            assertEquals(want, guess?.marks, item.getString("name"))
        }
    }

    @Test fun 谁排在前面() {
        for (item in file.getJSONArray("order")) {
            item as JSONObject
            val names = item.getJSONArray("names").map { it as String }
            val paths = item.optJSONArray("paths")?.map { it as String } ?: names
            val scores = names.indices.map { Guess.of(item.getString("words"), names[it], paths[it])!!.score }
            assertTrue(scores == scores.sortedDescending() && scores.toSet().size == scores.size, "${item.getString("name")}：$scores")
        }
    }
}
