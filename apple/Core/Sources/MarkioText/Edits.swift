import Foundation

/// 最小改动的编辑：只给出“把哪一段换成什么”，没提到的字一个不动。
///
/// 返回的几处从后往前、互不重叠，和 `TextChange.edits` 一样。已经是那个样子就是空的。
public enum Edits {
    public enum Failure: Error, Equatable, Sendable {
        /// 文字已经变了，手里的结果是旧的，要重新解析。
        case stale
        /// 要写的内容不合规矩，例如空的属性名、写进去就读不回来的值。
        case invalid
        /// 这种地方不能这么改，例如把裸网址换成站内链接。
        case unsupported
    }

    /// 改一个属性，没有就加上；整篇没有属性时在最前面加一块。
    public static func setField(_ key: String, to value: FrontMatter.Value, in text: String) throws(Failure) -> [TextEdit] {
        fatalError("待写")
    }

    /// 删一个属性，连同那几行。删完什么都不剩时，把整块属性也去掉。
    public static func removeField(_ key: String, in text: String) throws(Failure) -> [TextEdit] { fatalError("待写") }

    public static func setTask(_ task: TaskItem, done: Bool, in text: String) throws(Failure) -> [TextEdit] { fatalError("待写") }

    /// 改一个链接的目标，`#标题`、显示文字和其余写法都留着。`target` 是没有编码的路径或完整网址。
    ///
    /// 换成网址时原来的 `#标题` 不留。引用式链接改的是定义，用同一个定义的会一起变。
    public static func setTarget(of link: Link, to target: String, in text: String) throws(Failure) -> [TextEdit] {
        fatalError("待写")
    }

    /// 几处一起改完。顺序不限，位置都按改之前的算；出界、切在字中间、互相重叠的一处也不改，报 `invalid`。
    public static func apply(_ edits: [TextEdit], to text: String) throws(Failure) -> String { fatalError("待写") }
}
