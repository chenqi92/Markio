import Foundation

/// 源码那一面怎么上色。只算看得见的几屏，不管整篇。
public enum SourceInk {
    /// 照文件名认语言，认不出来就是空的，不上色。
    public static func language(of file: String) -> String? {
        let name = file.split(separator: "/").last.map { $0.lowercased() } ?? "", parts = name.split(separator: ".")
        let guess = parts.count > 1 ? String(parts[parts.count - 1]) : name
        return CodeLanguage.named(guess) == nil ? nil : guess
    }

    /// 从头认一遍，位置从 `text` 的开头数起。
    public static func runs(in text: String, as language: String) -> [PaintRun] {
        guard let language = CodeLanguage.named(language) else { return [] }
        return Document.read(text.units) { units in language.tokens(of: units).map { PaintRun(range: $0.range, kind: .ink($0.ink)) } }
    }
}

extension Draft {
    /// `range` 碰到的几行是什么。和屏幕上涂到哪一次没有关系，随时能问。
    public func looks(in range: Range<Int>) -> [PaintLine] {
        let screen = Screen(document, ticket: 0, select: nil)
        return document.read { screen.lines(within: range.clamped(to: 0..<$0.count), in: $0) }
    }
}
