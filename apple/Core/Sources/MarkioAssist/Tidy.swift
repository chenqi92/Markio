import Foundation

/// 换掉原文之前，把模型多说的去掉：头尾的围栏、“好的，以下是……”这类开场白。规则在 `ai/cases/tidy.json`。
public enum Tidy {
    /// `before` 是原来那一段。原来就有的围栏、引号都留着，两头的空白、换行的写法照它的。
    ///
    /// `isAfter` 是放在后面、不换掉原文的，两头的空白不补。
    public static func run(_ text: String, before: String = "", isAfter: Bool = false) -> String {
        let was = trimmed(before)
        var out = trimmed(text)
        out = unfenced(opened(out, was), was)
        out = unquoted(opened(out, was), was)
        if !isAfter, !was.isEmpty {
            out = out.trimmingCharacters(in: .whitespacesAndNewlines)
            out = String(before.prefix(while: \.isWhitespace)) + out + String(before.reversed().prefix(while: \.isWhitespace).reversed())
        }
        // 先都换成一种，再照原文的写。
        let plain = out.contains("\r\n") ? out.replacingOccurrences(of: "\r\n", with: "\n") : out
        return before.contains("\r\n") ? plain.replacingOccurrences(of: "\n", with: "\r\n") : plain
    }

    /// 还没说完的时候给人看的：开场白和开头的围栏先收起来，省得一会儿又没了。
    public static func partial(_ text: String, before: String = "") -> String {
        let was = trimmed(before), out = opened(trimmed(text), was)
        guard !was.hasPrefix("```"), out.hasPrefix("```") else { return isOpener(Substring(out), was) ? "" : out }
        return out.firstIndex(where: \.isNewline).map { String(out[out.index(after: $0)...]) } ?? ""
    }

    /// 它一开口就换了行，或者整个包在围栏里：不是接着上一行说的。
    public static func isBroken(_ text: String) -> Bool { text.prefix(while: \.isWhitespace).contains(where: \.isNewline) || trimmed(text) != unfenced(trimmed(text), "") }

    private static func trimmed(_ text: String) -> String {
        // 开头只去掉空行，头一行自己的缩进留着。
        var rest = text[...]
        while let end = rest.firstIndex(where: \.isNewline), rest[..<end].allSatisfy(\.isWhitespace) { rest = rest[rest.index(after: end)...] }
        while let last = rest.last, last.isWhitespace { rest.removeLast() }
        return String(rest)
    }

    private static let openers = [
        "好的", "当然", "没问题", "以下是", "下面是", "这是", "这里是", "改写后", "修改后", "翻译如下", "译文如下", "sure", "certainly", "of course", "okay", "ok,", "here is", "here's", "here are", "below is",
    ]

    /// 头一行只是客气话。
    private static func isOpener(_ line: Substring, _ was: String) -> Bool {
        let line = line.trimmingCharacters(in: .whitespaces)
        guard let last = line.last, "：:".contains(last), line.count <= 60, openers.contains(where: line.lowercased().hasPrefix) else { return false }
        // 原文的头一行就是引导句，改过几个字、翻成了别的话也还是它，拿不准就留着。
        return was.split(whereSeparator: \.isNewline).first?.last { !$0.isWhitespace }.map { !"：:".contains($0) } ?? true
    }

    private static func opened(_ text: String, _ was: String) -> String {
        guard let end = text.firstIndex(where: \.isNewline), isOpener(text[..<end], was) else { return text }
        let rest = trimmed(String(text[text.index(after: end)...]))
        return rest.isEmpty ? text : rest
    }

    private static func unfenced(_ text: String, _ was: String) -> String {
        guard !was.hasPrefix("```"), !was.hasPrefix("~~~") else { return text }
        let lines = text.split(omittingEmptySubsequences: false, whereSeparator: \.isNewline)
        guard lines.count >= 2, let first = lines.first, let last = lines.last else { return text }
        let fence = first.prefix { $0 == "`" || $0 == "~" }
        guard fence.count >= 3, Set(fence).count == 1, last == fence, !first.dropFirst(fence.count).contains(fence.first!) else { return text }
        // 中间还有别的围栏，就不是一整个包着的。
        guard !lines.dropFirst().dropLast().contains(where: { $0.hasPrefix(fence) }) else { return text }
        return trimmed(lines.dropFirst().dropLast().joined(separator: "\n"))
    }

    private static func unquoted(_ text: String, _ was: String) -> String {
        for (open, close) in [("“", "”"), ("\"", "\""), ("「", "」")] as [(Character, Character)] {
            guard text.count > 2, text.first == open, text.last == close, was.first != open else { continue }
            let inside = text.dropFirst().dropLast()
            if !inside.contains(open), !inside.contains(close) { return String(inside) }
        }
        return text
    }
}
