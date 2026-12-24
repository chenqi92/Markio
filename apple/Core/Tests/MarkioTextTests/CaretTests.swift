import Foundation
import Testing
@testable import MarkioText

extension JSON {
    /// 一个动作。只有名字的写成文字，带内容的写成 `{"名字": 内容}`。
    fileprivate func caretAction() throws -> CaretAction {
        let plain: [String: CaretAction] = [
            "enter": .enter, "tab": .tab, "back_tab": .backTab, "add_above": .addAbove, "add_below": .addBelow, "next": .next, "all": .all,
            "split": .split, "single": .single, "everything": .everything,
        ]
        if let name = string {
            if let action = plain[name] ?? CaretStep(rawValue: name).map(CaretAction.move) { return action }
        } else if case .fields(let fields) = self, fields.count == 1, let (name, value) = fields.first {
            switch name {
            case "type": if let text = value.string { return .type(text) }
            case "paste": if let text = value.string { return .paste(text) }
            case "delete": if let step = value.string.flatMap(CaretStep.init) { return .delete(step) }
            case "select": if let step = value.string.flatMap(CaretStep.init) { return .select(step) }
            case "column":
                if case .list(let items) = value, items.count == 4 {
                    let at = items.compactMap(\.int)
                    return .column(line: at[0], column: at[1], toLine: at[2], toColumn: at[3])
                }
            default: break
            }
        }
        throw Problem(text: "不认识的动作 \(self)")
    }
}

@Suite struct 几个光标 {
    @Test func 每条用例() throws {
        for item in try Cases("carets.json", ["text", "language", "do", "result"]).all {
            let from = try Marked(carets: item.text("text")), language = item["language"]?.string
            var actions = [item["do"] ?? .null]
            if case .list(let list)? = item["do"] { actions = list }
            // Markdown 有没有语法树都一样。
            for isPlain in language == "markdown" ? [false, true] : [true] {
                if isPlain, item.name.contains("代码块") { continue }
                let draft = Draft(from.text, isPlain: isPlain, language: language)
                var carets = Carets(from.carets), screen = from.text.units, edits = 0
                for action in actions {
                    let change = try draft.act(action.caretAction(), &carets)
                    for edit in change.edits { screen.replaceSubrange(edit.range, with: edit.text.utf16) }
                    #expect(change.carets == carets.ranges, "\(item.name)")
                    edits += change.edits.isEmpty ? 0 : 1
                }
                #expect(Marked.put(carets.all, in: draft.text) == item["result"]?.string, "\(item.name)")
                #expect(screen == draft.units, "\(item.name)：给出去的改动和自己改的一样")
                #expect(draft.canUndo == (edits > 0), "\(item.name)：没有改字的不算一步")
                guard edits > 0 else { continue }
                // 撤销回到原来，重做回到做完，光标也都回去。
                var last: TextChange?
                while let change = draft.undo() { last = change }
                #expect(draft.text == from.text, "\(item.name)")
                if actions.count == 1 { #expect(last?.carets == Carets(from.carets).ranges, "\(item.name)") }
                while let change = draft.redo() { last = change }
                #expect(draft.units == screen, "\(item.name)")
                if actions.count == 1 { #expect(last?.carets == carets.ranges, "\(item.name)") }
            }
        }
    }
}
