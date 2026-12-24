/// 位置在这一行的第几列。汉字占两列，制表符到下一个 4 的倍数，选一列的时候照它对齐。
public enum Columns {
    /// `start` 是这一行的开头。
    public static func of(_ place: Int, from start: Int, in text: [UInt16]) -> Int { Document.read(text) { $0.column(of: place, from: start) } }
}
