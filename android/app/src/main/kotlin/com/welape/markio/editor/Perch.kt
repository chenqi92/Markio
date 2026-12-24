package com.welape.markio.editor

/** 停在哪里：最上面露着的是哪一段，这一段有几成已经翻过去了。两面高矮不一样，按段落才对得齐。`place` 是这一段从哪个字开始。 */
data class Perch(val place: Int = 0, val part: Float = 0f)

/** 源码那一面，排好的那一面。 */
enum class Side { Code, Page }

/** 看排好的、看源码，还是两边对照着看。 */
enum class ViewMode(val title: String) { Code("源码"), Both("对照"), Page("排版") }
