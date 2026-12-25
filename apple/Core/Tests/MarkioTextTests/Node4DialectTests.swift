import Foundation
import Testing
@testable import MarkioText

@Suite struct 第四节点方言用例 {
    private static func loadJSON(_ name: String) throws -> [String: JSON] {
        let data = try Data(contentsOf: Cases.folder.appending(path: name))
        guard case .fields(let file) = try JSONDecoder().decode(JSON.self, from: data) else {
            throw Problem(text: "\(name) 不是 JSON 对象")
        }
        return file
    }

    @Test func 顶层方言用例文件一个没漏() throws {
        let found = try FileManager.default.contentsOfDirectory(atPath: Cases.folder.path)
            .filter { $0.hasSuffix(".json") }
            .sorted()
        let expected = [
            "anchors.json", "carets.json", "compare.json", "dates.json", "edit.json", "encoding.json",
            "find.json", "handoff.json", "heading.json", "history.json", "lines.json", "mention.json",
            "paste.json", "quick.json", "rename.json", "resolve.json", "retag.json", "skipped.json",
            "spacing.json", "table.json", "template.json", "tree.json", "typing.json", "view.json",
        ]
        #expect(found == expected)
    }

    @Test func 表格加删挪对齐() throws {
        for item in try Cases("table.json", ["text", "at", "do", "result", "to"]).all {
            let text = try item.text("text")
            guard case .list(let atList)? = item["at"], atList.count == 2,
                  let row = atList[0].int, let col = atList[1].int,
                  case .fields(let actionMap)? = item["do"], actionMap.count == 1,
                  let (verb, arg) = actionMap.first
            else {
                throw Problem(text: "“\(item.name)”字段格式不对")
            }
            let action: TableEdit.Action = switch verb {
            case "insert_row": .insertRow(TableEdit.Direction(rawValue: arg.string ?? "")!)
            case "remove_row": .removeRow
            case "move_row": .moveRow(TableEdit.Direction(rawValue: arg.string ?? "")!)
            case "insert_column": .insertColumn(TableEdit.Direction(rawValue: arg.string ?? "")!)
            case "remove_column": .removeColumn
            case "move_column": .moveColumn(TableEdit.Direction(rawValue: arg.string ?? "")!)
            case "align": .align(TableEdit.Alignment(rawValue: arg.string ?? "")!)
            default: throw Problem(text: "不认识的表格动作 \(verb)")
            }
            let got = TableEdit.apply(action, at: TableEdit.CellPos(row: row, column: col), in: text)
            if let wantResult = item["result"]?.string {
                #expect(got?.text == wantResult, "\(item.name)：得到 \(got?.text.debugDescription ?? "nil")")
                if case .list(let toList)? = item["to"], toList.count == 2 {
                    #expect(got?.to == TableEdit.CellPos(row: toList[0].int!, column: toList[1].int!), "\(item.name)：光标位置不对")
                }
            } else {
                #expect(got == nil, "\(item.name)：应该不动，却改成了 \(got?.text.debugDescription ?? "")")
            }
        }
    }

    @Test func 排版打字配对与弯引号() throws {
        for item in try Cases("typing.json", ["text", "do", "result", "quotes"]).all {
            let raw = try item.text("text")
            let (plain, sel) = Self.parseTypingCursor(raw)
            let quotes = item["quotes"]?.flag ?? false
            guard case .fields(let job)? = item["do"] else { throw Problem(text: "\(item.name) 缺少 do") }
            let got: PageTyping.Outcome?
            if let ch = job["type"]?.string {
                got = PageTyping.type(ch, in: plain, selection: sel, smartQuotes: quotes)
            } else if job["delete"]?.flag == true {
                got = PageTyping.backspace(in: plain, selection: sel)
            } else {
                throw Problem(text: "\(item.name) 未知动作")
            }
            if let want = item["result"]?.string {
                let formatted = got.map { Self.formatTypingCursor($0.text, selection: $0.selection) }
                #expect(formatted == want, "\(item.name)：得到 \(formatted ?? "nil")，期望 \(want)")
            } else {
                #expect(got == nil, "\(item.name)：应不帮忙，却得到 \(got.map { Self.formatTypingCursor($0.text, selection: $0.selection) } ?? "")")
            }
        }
    }

    @Test func 中英文之间加空格() throws {
        for item in try Cases("spacing.json", ["text", "out"]).all {
            let text = try item.text("text")
            let got = CjkSpacing.format(text)
            #expect(got == item["out"]?.string, "\(item.name)：得到 \(got.debugDescription)")
        }
    }

    @Test func 粘贴HTML转Markdown() throws {
        for item in try Cases("paste.json", ["html", "out"]).all {
            let html = try item.text("html")
            let want = try item.text("out")
            let got = HtmlPaste.toMarkdown(html)
            #expect(got == want, "\(item.name)：得到 \(got.debugDescription)，期望 \(want.debugDescription)")
        }
    }

    @Test func 没连上的提及与连上() throws {
        let file = try Self.loadJSON("mention.json")
        guard case .list(let findCases)? = file["cases"], case .list(let linkCases)? = file["link"] else {
            throw Problem(text: "mention.json 结构不全")
        }
        for item in findCases {
            let title = try item.text("title")
            let text = try item.text("text")
            let aliases = item["aliases"]?.strings ?? []
            let want = item["out"]?.strings ?? []
            let got = Mentions.find(in: text, title: title, aliases: aliases).map(\.markedLine)
            #expect(got == want, "\(item.name)：得到 \(got)，期望 \(want)")
        }
        for item in linkCases {
            let title = try item.text("title")
            let text = try item.text("text")
            let at = item["at"]?.int ?? 0
            let aliases = item["aliases"]?.strings ?? []
            let want = try item.text("result")
            let got = Mentions.link(in: text, at: at, title: title, aliases: aliases)
            #expect(got == want, "\(item.name)：得到 \(got ?? "nil")，期望 \(want)")
        }
    }

    @Test func 按属性查询() throws {
        let file = try Self.loadJSON("view.json")
        guard let now = file["now"]?.string,
              case .list(let rawDocs)? = file["docs"],
              case .list(let cases)? = file["cases"]
        else { throw Problem(text: "view.json 结构不全") }

        let docs: [PropQuery.DocEntry] = try rawDocs.map { d in
            let path = try d.text("path")
            var props: [String: FrontMatter.Value] = [:]
            if case .fields(let pMap)? = d["props"] {
                for (k, v) in pMap {
                    props[k] = Self.frontValue(v)
                }
            }
            return PropQuery.DocEntry(path: path, props: props)
        }

        for item in cases {
            let query = try item.text("text")
            let eval = PropQuery.run(query, docs: docs, today: now)
            if let wantErr = item["error"]?.int {
                #expect(eval.errorLine == wantErr, "\(item.name)：错误行号得到 \(String(describing: eval.errorLine))，期望 \(wantErr)")
                continue
            }
            #expect(eval.errorLine == nil, "\(item.name)：不应报错，却报第 \(eval.errorLine ?? 0) 行")
            #expect(eval.paths == (item["out"]?.strings ?? []), "\(item.name)：结果 \(eval.paths)")
            if let wantAs = item["as"]?.string {
                #expect(eval.layout.rawValue == wantAs, "\(item.name)：看法 \(eval.layout.rawValue)")
            }
            if let wantCols = item["columns"]?.strings {
                #expect(eval.columns == wantCols, "\(item.name)：列 \(eval.columns)")
            }
            if let wantBy = item["by"]?.string {
                #expect(eval.groupBy == wantBy, "\(item.name)：分组字段 \(eval.groupBy ?? "")")
            }
            if case .list(let wantGroups)? = item["groups"] {
                let parsedWant: [PropQuery.BoardGroup] = wantGroups.compactMap { g in
                    guard case .list(let pair) = g, pair.count == 2,
                          let key = pair[0].string, let paths = pair[1].strings
                    else { return nil }
                    return PropQuery.BoardGroup(key: key, paths: paths)
                }
                #expect(eval.groups == parsedWant, "\(item.name)：看板分组 \(eval.groups)")
            }
        }
    }

    @Test func 模板变量与日期展开() throws {
        let file = try Self.loadJSON("template.json")
        guard let nowStr = file["now"]?.string,
              let now = Templates.Moment.parse(nowStr),
              let title = file["title"]?.string,
              let folder = file["folder"]?.string,
              case .list(let cases)? = file["cases"]
        else { throw Problem(text: "template.json 结构不全") }

        for item in cases {
            let tpl = try item.text("text")
            let want = try item.text("out")
            let expanded = Templates.expand(tpl, title: title, folder: folder, now: now)
            let formatted: String
            if let caret = expanded.cursor {
                var units = Array(expanded.text.utf16)
                units.insert(contentsOf: "‸".utf16, at: caret)
                formatted = String(decoding: units, as: UTF16.self)
            } else {
                formatted = expanded.text
            }
            #expect(formatted == want, "\(item.name)：得到 \(formatted.debugDescription)，期望 \(want.debugDescription)")
        }
    }

    @Test func 待办的日子解析补全分组与写回() throws {
        let file = try Self.loadJSON("dates.json")
        guard let nowStr = file["now"]?.string,
              let now = Templates.Moment.parse(nowStr),
              case .list(let tasks)? = file["tasks"],
              case .list(let types)? = file["type"],
              case .list(let groups)? = file["group"],
              case .list(let sets)? = file["set"]
        else { throw Problem(text: "dates.json 结构不全") }

        for item in tasks {
            let line = try item.text("text")
            let parsed = TaskDates.parse(line)
            #expect(parsed.day?.formatted == item["day"]?.string, "tasks \(line)：day 得到 \(parsed.day?.formatted ?? "nil")")
            #expect(parsed.at == item["at"]?.string, "tasks \(line)：at 得到 \(parsed.at ?? "nil")")
            #expect(parsed.show == item["show"]?.string, "tasks \(line)：show 得到 \(parsed.show)")
        }

        for item in types {
            let word = try item.text("word")
            let got = TaskDates.complete(word, now: now)
            #expect(got == item["out"]?.string, "type \(word)：得到 \(got ?? "nil")，期望 \(item["out"]?.string ?? "nil")")
        }

        for item in groups {
            let day = item["day"]?.string.flatMap(CalendarDay.parse)
            let at = item["at"]?.string
            let want = try item.text("out")
            let got = TaskDates.group(day: day, at: at, now: now).rawValue
            #expect(got == want, "group \(day?.formatted ?? "null") \(at ?? "")：得到 \(got)")
        }

        for item in sets {
            let text = try item.text("text")
            let day = item["day"]?.string.flatMap(CalendarDay.parse)
            let at = item["at"]?.string
            let got = TaskDates.setDate(in: text, day: day, at: at)
            #expect(got == item["result"]?.string, "set \(item.name)：得到 \(got.debugDescription)")
        }
    }

    // MARK: 辅助

    private static func parseTypingCursor(_ marked: String) -> (String, Range<Int>) {
        var units: [UInt16] = []
        var caret: Int?
        var selStart: Int?
        var selEnd: Int?
        for scalar in marked.unicodeScalars {
            switch scalar {
            case "‸":
                caret = units.count
            case "‹":
                selStart = units.count
            case "›":
                selEnd = units.count
            default:
                units += String(scalar).utf16
            }
        }
        if let s = selStart, let e = selEnd {
            return (String(decoding: units, as: UTF16.self), s..<e)
        }
        let c = caret ?? units.count
        return (String(decoding: units, as: UTF16.self), c..<c)
    }

    private static func formatTypingCursor(_ text: String, selection: Range<Int>) -> String {
        var units = Array(text.utf16)
        if selection.isEmpty {
            units.insert(contentsOf: "‸".utf16, at: selection.lowerBound)
        } else {
            units.insert(contentsOf: "›".utf16, at: selection.upperBound)
            units.insert(contentsOf: "‹".utf16, at: selection.lowerBound)
        }
        return String(decoding: units, as: UTF16.self)
    }

    private static func frontValue(_ j: JSON) -> FrontMatter.Value {
        switch j {
        case .bool(let b): .bool(b)
        case .number(let n): .number(n)
        case .text(let s): .text(s)
        case .list: .list(j.strings ?? [])
        default: .raw("")
        }
    }
}
