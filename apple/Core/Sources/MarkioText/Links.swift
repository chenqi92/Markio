import Foundation

/// 链接指到哪里，改名以后怎么写。
///
/// 路径都是来源里的相对路径，`/` 分隔，开头没有斜杠。网址不归这里管，先用 `Link.isExternal` 分开。
public enum Links {
    /// 全部文件的名单。文档和附件都要放进来才找得到。
    public struct Catalog: Sendable {
        public init() {}
        public init(_ paths: some Sequence<String>) { fatalError("待写") }
        public mutating func add(_ path: String) { fatalError("待写") }
        /// 给已经在名单里的一篇加一个别名，来自 `FrontMatter.aliases`。
        public mutating func add(alias: String, for path: String) { fatalError("待写") }
        /// 连同它的别名一起拿掉。
        public mutating func remove(_ path: String) { fatalError("待写") }
    }

    /// 目标对应哪几个文件：一个是唯一，几个是有歧义（近的在前），空的是找不到。
    ///
    /// `target` 是解码后的目标，不含 `#` 后面的部分；空的就是本文。`from` 是链接所在的文档。
    public static func resolve(_ target: String, from path: String, in files: Catalog) -> [String] { fatalError("待写") }

    /// 光看写法就知道要去的几个位置，在前的优先。不用名单，直接去磁盘上看一眼时用。
    public static func places(_ target: String, from path: String) -> [String] { fatalError("待写") }

    /// 一个文件或文件夹从 `old` 挪到 `new` 以后，原来在 `path` 的这一篇要改成什么样。不用改就是空的。
    ///
    /// `text`、`path`、`files` 都是挪之前的。被挪的那篇自己写的相对路径会变，别人指过来的也会变，
    /// 两种都用它。没受影响的也可以问，结果是空的。
    public static func retarget(_ text: String, at path: String, moving old: String, to new: String, in files: Catalog) -> String? {
        fatalError("待写")
    }

    /// `path` 在 `old` 挪到 `new` 以后去了哪里。没受影响的原样返回。
    public static func moved(_ path: String, moving old: String, to new: String) -> String { fatalError("待写") }

    /// 从 `path` 这一篇走到 `goal` 怎么写，没有转义。
    public static func relative(to goal: String, from path: String) -> String { fatalError("待写") }

    /// 放进 `[…](…)` 里的写法：空格、括号这些转义过，中文照写。
    public static func destination(to goal: String, from path: String) -> String { fatalError("待写") }

    /// 一张图片的引用：`![说明](相对路径)`。
    public static func picture(_ goal: String, from path: String, label: String = "") -> String { fatalError("待写") }

    /// 比较名字用的键：不分大小写，也不分重音的合写与拆写。
    public static func key(_ name: String) -> String { fatalError("待写") }

    /// `#` 后面的部分指哪个标题，返回下标。锚点和标题的原文都认，`二章#小结` 是“二章”后面的“小结”。
    public static func heading(_ anchor: String, in headings: [Heading]) -> Int? { fatalError("待写") }
}

extension FrontMatter {
    /// `aliases` 或 `alias` 里写的别名，可以是列表，也可以是逗号隔开的一行。
    public var aliases: [String] { fatalError("待写") }
}
