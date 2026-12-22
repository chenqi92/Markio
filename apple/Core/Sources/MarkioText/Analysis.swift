import Foundation

/// 一篇文档里除了排版以外，别处要用到的一切。位置按 UTF-16 算。
public struct Analysis: Equatable, Sendable {
    /// 属性里的 `title`，没有就取第一个一级标题，再没有是空的，由调用方用文件名。
    public var title: String?
    public var front: FrontMatter?
    public var headings: [Heading] = []
    public var links: [Link] = []
    public var tags: [Tag] = []
    public var tasks: [TaskItem] = []
    /// 按出现顺序排好的内容块。搜索和引用出处都以块为单位。
    public var blocks: [Block] = []

    public init() {}
}

/// 解析一篇文档。账号块只留下位置，内容不会出现在结果的任何地方。
public func analyze(_ text: String) -> Analysis { fatalError("待写") }

/// 文档开头的 YAML 属性。
public struct FrontMatter: Equatable, Sendable {
    /// 含上下两条 `---`。
    public var range: Range<Int>
    public var fields: [Field]

    public init(range: Range<Int>, fields: [Field]) { (self.range, self.fields) = (range, fields) }

    public struct Field: Equatable, Sendable {
        public var key: String
        public var value: Value
        /// 整个字段，从键名到值的末尾，不含行尾换行。
        public var range: Range<Int>

        public init(key: String, value: Value, range: Range<Int>) { (self.key, self.value, self.range) = (key, value, range) }
    }

    public enum Value: Equatable, Sendable {
        case bool(Bool), number(Double), text(String), list([String])
        /// 看不懂的写法原样留着，既不丢也不改。
        case raw(String)
    }

    public subscript(key: String) -> Value? { fields.first { $0.key == key }?.value }
}

public struct Heading: Equatable, Sendable {
    public var level: Int
    /// 去掉标记以后的文字。
    public var text: String
    /// 跳转用的锚点，同一篇里不重复。
    public var anchor: String
    public var range: Range<Int>

    public init(level: Int, text: String, anchor: String, range: Range<Int>) {
        (self.level, self.text, self.anchor, self.range) = (level, text, anchor, range)
    }
}

public struct Link: Equatable, Sendable {
    public enum Kind: String, Equatable, Sendable {
        /// `[[目标#标题|显示]]`
        case wiki
        /// `![[目标]]`
        case embed
        /// `[显示](目标)` 以及引用式链接
        case markdown
        /// `![说明](目标)`
        case image
        /// `<https://…>` 或裸网址
        case auto
    }

    public var kind: Kind
    /// 解码后的目标，不含 `#` 后面的部分。同一篇内的 `[[#标题]]` 这里是空的。
    public var target: String
    public var anchor: String?
    /// 显示出来的文字。
    public var label: String?
    public var range: Range<Int>
    /// 原文里目标那几个字的位置，改链接只替换这一段。引用式链接指向定义处。
    public var targetRange: Range<Int>
    /// 网址、邮箱这些站外地址，不归链接规则管。
    public var isExternal: Bool

    public init(
        kind: Kind, target: String, anchor: String?, label: String?, range: Range<Int>, targetRange: Range<Int>, isExternal: Bool
    ) {
        (self.kind, self.target, self.anchor, self.label) = (kind, target, anchor, label)
        (self.range, self.targetRange, self.isExternal) = (range, targetRange, isExternal)
    }
}

public struct Tag: Equatable, Sendable {
    /// 不带 `#`，层级用 `/` 分隔。
    public var name: String
    public var range: Range<Int>

    public init(name: String, range: Range<Int>) { (self.name, self.range) = (name, range) }
}

public struct TaskItem: Equatable, Sendable {
    public var isDone: Bool
    public var text: String
    public var range: Range<Int>
    /// 方括号里那一个字的位置，勾选只改它。
    public var mark: Range<Int>

    public init(isDone: Bool, text: String, range: Range<Int>, mark: Range<Int>) {
        (self.isDone, self.text, self.range, self.mark) = (isDone, text, range, mark)
    }
}

public struct Block: Equatable, Sendable {
    public enum Kind: String, Equatable, Sendable {
        case heading, paragraph, listItem = "list_item", quote, callout, code, table, math, diagram, html, footnote
        /// 含账号密码的块。绝不进搜索、分享和发布。
        case credential
    }

    public var kind: Kind
    /// 去掉标记以后的纯文字，给搜索和引用用。
    public var text: String
    /// 所在小节：`headings` 里的下标。第一个标题之前是空的。
    public var section: Int?
    public var range: Range<Int>

    public init(kind: Kind, text: String, section: Int?, range: Range<Int>) {
        (self.kind, self.text, self.section, self.range) = (kind, text, section, range)
    }
}
