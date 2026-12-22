import Foundation
import MarkioText

/// 一篇读出来以后，目录和索引要用的东西。账号块不在里面。
struct Reading: Sendable {
    struct Mention: Sendable {
        var target: String
        var label: String?
        var range: Range<Int>
    }

    /// 再大的只有名字，不进搜索。
    static let mostBytes = 8 << 20

    var hash: String
    var title: String?
    var excerpt = ""
    var words = 0
    var aliases: [String] = []
    var blocks: [Block] = []
    var links: [Mention] = []
    var tags: [String] = []
    var todos: [(text: String, mark: Int)] = []

    /// 不是文字的、太大的，只记下是哪一版。
    init(_ data: Data) {
        hash = Folder.version(data)
        if data.count <= Self.mostBytes, let text = try? TextCodec.decode(data).text { take(text) }
    }

    private mutating func take(_ text: String) {
        let about = analyze(text)
        title = about.title.flatMap { $0.allSatisfy(\.isWhitespace) ? nil : $0 }
        words = text.count { !$0.isWhitespace }
        aliases = about.front?.aliases ?? []
        blocks = about.blocks.filter { $0.kind != .credential && !$0.text.isEmpty }
        links = about.links.filter { !$0.isExternal && !$0.target.isEmpty }.map { Mention(target: $0.target, label: $0.label, range: $0.range) }
        tags = about.tags.map(\.name)
        todos = about.tasks.filter { !$0.isDone }.map { ($0.text, $0.mark.lowerBound) }
        excerpt = opening()
    }

    /// 正文的开头。标题在列表上已经有了，代码和表格当摘要看不懂。
    private func opening() -> String {
        var out = ""
        for block in blocks where [.paragraph, .listItem, .quote, .callout].contains(block.kind) {
            let text = block.text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
            if text.isEmpty { continue }
            out += out.isEmpty ? text : " " + text
            if out.count >= 160 { break }
        }
        return String(out.prefix(160))
    }
}
