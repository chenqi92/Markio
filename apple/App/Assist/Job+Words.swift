import MarkioAssist

extension Job {
    /// 用拼音首字母、英文也找得到。
    func matches(_ words: String) -> Bool {
        let words = words.lowercased()
        return words.isEmpty || name.contains(words) || name.pinyin.contains { $0.hasPrefix(words) } || keys.split(separator: " ").contains { $0.hasPrefix(words) }
    }

    /// 每一样的小图标。数据里新添的先用平常的那个。
    var symbol: String {
        switch id {
        case "polish": "wand.and.outline"
        case "shorten": "arrow.down.right.and.arrow.up.left"
        case "expand": "arrow.up.left.and.arrow.down.right"
        case "proof": "checkmark.circle"
        case "translate": "character.book.closed"
        case "continue": "text.append"
        case "points": "list.bullet"
        case "tasks": "checklist"
        case "summary": "text.alignleft"
        case "explain": "questionmark.circle"
        case "titles": "tag"
        default: "pencil.line"
        }
    }
}
