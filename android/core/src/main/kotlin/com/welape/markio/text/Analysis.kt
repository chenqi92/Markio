package com.welape.markio.text

/** 一篇文档里除了排版以外，别处要用到的一切。位置按 UTF-16 算。 */
data class Analysis(
    /** 属性里的 `title`，没有就取第一个一级标题，再没有是空的，由调用方用文件名。 */
    val title: String? = null,
    val front: FrontMatter? = null,
    val headings: List<Heading> = emptyList(),
    val links: List<Link> = emptyList(),
    val tags: List<Tag> = emptyList(),
    val tasks: List<TaskItem> = emptyList(),
    /** 按出现顺序排好的内容块。搜索和引用出处都以块为单位。 */
    val blocks: List<Block> = emptyList(),
)

/** 文档开头的 YAML 属性。`range` 含上下两条 `---`。 */
data class FrontMatter(val range: Span, val fields: List<Field>) {
    /** `range` 是整个字段，从键名到值的末尾，不含行尾换行。 */
    data class Field(val key: String, val value: Value, val range: Span)

    sealed interface Value {
        data class Bool(val value: Boolean) : Value
        data class Number(val value: Double) : Value
        data class Text(val value: String) : Value
        data class Items(val values: List<String>) : Value

        /** 看不懂的写法原样留着，既不丢也不改。 */
        data class Raw(val value: String) : Value
    }

    operator fun get(key: String): Value? = fields.firstOrNull { isSameText(it.key, key) }?.value

    /** `aliases` 或 `alias` 里写的别名，可以是列表，也可以是逗号隔开的一行。 */
    val aliases: List<String>
        get() = fields.filter { it.key.lowered() in setOf("aliases", "alias") }.flatMap { field ->
            when (val value = field.value) {
                is Value.Items -> value.values
                is Value.Text -> value.value.split(',', '，')
                else -> emptyList()
            }
        }.map { it.trimmed() }.filter { it.isNotEmpty() }
}

data class Heading(
    val level: Int,
    /** 去掉标记以后的文字。 */
    val text: String,
    /** 跳转用的锚点，同一篇里不重复。 */
    val anchor: String,
    val range: Span,
)

data class Link(
    val kind: Kind,
    /** 解码后的目标，不含 `#` 后面的部分。同一篇内的 `[[#标题]]` 这里是空的。 */
    val target: String,
    val anchor: String?,
    /** 显示出来的文字。 */
    val label: String?,
    val range: Span,
    /** 原文里目标那几个字的位置，改链接只替换这一段。引用式链接指向定义处。 */
    val targetRange: Span,
    /** 网址、邮箱这些站外地址，不归链接规则管。 */
    val isExternal: Boolean,
) {
    /** `code` 是几端共用的叫法。 */
    enum class Kind(val code: String) {
        /** `[[目标#标题|显示]]` */
        WIKI("wiki"),

        /** `![[目标]]` */
        EMBED("embed"),

        /** `[显示](目标)` 以及引用式链接 */
        MARKDOWN("markdown"),

        /** `![说明](目标)` */
        IMAGE("image"),

        /** `<https://…>` 或裸网址 */
        AUTO("auto"),
    }
}

/** `name` 不带 `#`，层级用 `/` 分隔。 */
data class Tag(val name: String, val range: Span)

data class TaskItem(
    val isDone: Boolean,
    val text: String,
    val range: Span,
    /** 方括号里那一个字的位置，勾选只改它。 */
    val mark: Span,
)

data class Block(
    val kind: Kind,
    /** 去掉标记以后的纯文字，给搜索和引用用。 */
    val text: String,
    /** 所在小节：`headings` 里的下标。第一个标题之前是空的。 */
    val section: Int?,
    val range: Span,
    val id: String? = null,
) {
    /** `code` 是几端共用的叫法。 */
    enum class Kind(val code: String) {
        HEADING("heading"), PARAGRAPH("paragraph"), LIST_ITEM("list_item"), QUOTE("quote"), CALLOUT("callout"), CODE("code"),
        TABLE("table"), MATH("math"), DIAGRAM("diagram"), HTML("html"), FOOTNOTE("footnote"),

        /** 含账号密码的块。绝不进搜索、分享和发布。 */
        CREDENTIAL("credential"),
    }
}
