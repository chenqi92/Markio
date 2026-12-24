package com.welape.markio.ai

import com.welape.markio.library.Json
import com.welape.markio.library.encoded

/** 一个能挑的模型。`room` 是上下文多长，没说的是空的。 */
data class Model(val id: String, val name: String, val room: Int? = null)

/** 名单怎么要、怎么读。 */
internal object Models {
    class Page(val models: List<Model>, /** 还有下一页，接着要的地址。 */ val next: String?)

    fun first(wire: Wire, base: String): String = base.trimEnd('/') + if (wire == Wire.ANTHROPIC) "/v1/models?limit=1000" else "/models"

    /** 看不懂的是空的。 */
    fun read(wire: Wire, url: String, body: String, isTalking: Boolean = true): Page? {
        val all = Json.read(body)
        val rows = all as? List<*> ?: map(all)["data"] as? List<*> ?: map(all)["models"] as? List<*> ?: return null
        val models = rows.map(::map).filter { if (isTalking) talks(it) else measures(it) }
        // 对面自己排好的照它的；说了什么时候出的，新的在前。
        val sorted = if (wire == Wire.ANTHROPIC) models else models.sortedByDescending { (it["created"] as? Double) ?: 0.0 }
        val last = map(all).words("last_id")
        val next = if (map(all)["has_more"] == true && last.isNotEmpty()) url.substringBefore("&after_id=") + "&after_id=" + encoded(last) else null
        return Page(sorted.map(::model).distinctBy { it.id }, next)
    }

    private fun model(row: Map<String, Any?>): Model {
        val id = id(row)
        val name = row.words("display_name").ifEmpty { row.words("name") }.removePrefix("models/").ifEmpty { id }
        return Model(id, name, ROOMS.firstNotNullOfOrNull { (row[it] as? Double)?.toInt()?.takeIf { room -> room > 0 } })
    }

    private fun id(row: Map<String, Any?>) = row.words("id").ifEmpty { row.words("name") }.removePrefix("models/")

    /** 是拿来说话的，不是画图、配音、算向量的。 */
    private fun talks(row: Map<String, Any?>): Boolean {
        val about = (id(row) + " " + row.words("type")).lowercase()
        return id(row).isNotEmpty() && Shared.hides.none { it in about }
    }

    /** 是拿来把一段话换算成一串数的。 */
    private fun measures(row: Map<String, Any?>) = "embed" in (id(row) + " " + row.words("type")).lowercase()

    private val ROOMS = listOf("context_length", "max_input_tokens", "context_window", "max_context_length", "max_model_len")
}
