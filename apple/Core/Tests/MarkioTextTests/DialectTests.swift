import Foundation
import Testing
@testable import MarkioText

private let markdown = [
    "basics", "callouts", "cjk", "code", "credentials", "footnotes", "ignored", "links", "math", "properties", "public", "safety", "tags", "tasks",
]

@Suite struct 方言用例 {
    @Test func 文件一个没漏() throws {
        let found = try FileManager.default.contentsOfDirectory(atPath: Cases.folder.appending(path: "markdown").path)
        #expect(found.filter { $0.hasSuffix(".json") }.sorted() == markdown.map { "\($0).json" })
    }

    /// `html` 和 `public_html` 是渲染器的事，这里不看。
    @Test(arguments: markdown) func 分析(file: String) throws {
        for item in try Cases("markdown/\(file).json", ["text", "analysis", "aliases", "html", "public_html"]).all {
            let text = try item.text("text"), found = analyze(text)
            if let want = item["analysis"], let wrong = found.json(text).mismatch(want) { Issue.record("\(item.name)\(wrong)\n\(text.debugDescription)") }
            if let want = item["aliases"] { #expect(found.front?.aliases == want.strings, "\(item.name)") }
        }
    }

    @Test func 标题的锚点() throws {
        for item in try Cases("anchors.json", ["headings", "anchors"]).all {
            var anchors = Anchors()
            #expect(item["headings"]?.strings?.map { anchors.assign($0) } == item["anchors"]?.strings, "\(item.name)")
        }
    }

    @Test func 哪里不一样() throws {
        for item in try Cases("compare.json", ["old", "new", "marks"]).all {
            let new = try Array(item.text("new").utf16)
            #expect(try Compare.marks(from: item.text("old"), to: item.text("new")).map { String(decoding: new[$0], as: UTF16.self) } == item["marks"]?.strings, "\(item.name)")
        }
    }

    @Test func 链接指到哪里() throws {
        for item in try Cases("resolve.json", ["files", "aliases", "from", "targets"]).all {
            let files = try item.catalog(), from = try item.text("from")
            guard case .fields(let targets)? = item["targets"] else { throw Problem(text: "“\(item.name)”里没有 targets") }
            for (target, want) in targets {
                #expect(Links.resolve(target, from: from, in: files) == want.strings, "\(item.name)：\(target)")
            }
        }
    }

    @Test func 带走几篇怎么抄() throws {
        for item in try Cases("handoff.json", ["files", "aliases", "docs", "linked", "without", "out", "left", "secrets"]).all {
            guard case .fields(let texts)? = item["files"], case .fields(let out)? = item["out"], let docs = item["docs"]?.strings else { throw Problem(text: "“\(item.name)”写得不全") }
            var files = Links.Catalog(texts.keys.sorted())
            if case .fields(let aliases)? = item["aliases"] { for (path, names) in aliases { for alias in names.strings ?? [] { files.add(alias: alias, for: path) } } }
            func text(_ value: JSON?) -> String? { if case .text(let text)? = value { text } else { nil } }
            let job = Handoff(docs, withLinked: item["linked"] == .bool(true), in: files) { text(texts[$0]) }, without = Set(item["without"]?.strings ?? [])
            var found: [String: String] = [:]
            for copy in job.copies where !without.contains(copy.from) { found[copy.to] = copy.isDoc ? job.text(of: copy.from, without: without) : copy.from }
            for (path, want) in out { #expect(found[path] == text(want), "\(item.name)：\(path)") }
            #expect(found.keys.sorted() == out.keys.sorted(), "\(item.name)")
            var left: [[String]] = []
            if case .list(let all)? = item["left"] { left = all.map { $0.strings ?? [] } }
            #expect(job.left.map { [$0.path, $0.link, $0.why.rawValue] } == left, "\(item.name)")
            #expect(JSON.number(Double(job.secrets)) == item["secrets"] ?? .number(0), "\(item.name)")
            // 只看抄出去的这些，每个链接都找得到。
            for copy in job.copies where copy.isDoc {
                for link in analyze(found[copy.to]!).links where !link.isExternal && !link.target.isEmpty {
                    guard let goal = Links.join(Links.folder(of: copy.to), Target.decode(link.target)), found[goal] == nil else { continue }
                    let units = Array(found[copy.to]!.utf16), written = String(decoding: units[link.range], as: UTF16.self)
                    #expect(left.contains { $0[1] == written } || !without.isEmpty, "\(item.name)：\(copy.to) 里的 \(written)")
                }
            }
        }
    }

    @Test func 标题换了说法链接怎么跟() throws {
        for item in try Cases("heading.json", ["path", "files", "aliases", "heading", "to", "documents", "left", "error"]).all {
            let files = try item.catalog(), (path, to) = (try item.text("path"), try item.text("to"))
            guard case .fields(let documents)? = item["documents"], let own = documents[path]?.strings, own.count == 2, case .number(let at)? = item["heading"] else {
                throw Problem(text: "“\(item.name)”写得不全")
            }
            if item["error"] != nil {
                #expect(throws: Edits.Failure.invalid, "\(item.name)") { try Edits.setHeading(Int(at), to: to, in: own[0]) }
                continue
            }
            let edited = try Edits.apply(Edits.setHeading(Int(at), to: to, in: own[0]), to: own[0])
            let job = try #require(Reheading(path, from: analyze(own[0]).headings, to: analyze(edited).headings, in: files), "\(item.name)")
            for (place, texts) in documents {
                let pair = texts.strings ?? []
                try #require(pair.count == 2)
                let text = place == path ? edited : pair[0], change = job.change(text, at: place), units = Array(text.utf16)
                #expect(try Edits.apply(change.edits, to: text) == pair[1], "\(item.name)：\(place)")
                var want: [String] = []
                if case .fields(let left)? = item["left"] { want = left[place]?.strings ?? [] }
                #expect(change.left.map { String(decoding: units[$0], as: UTF16.self) } == want, "\(item.name)：\(place)")
            }
        }
    }

    @Test func 改名以后链接怎么写() throws {
        for item in try Cases("rename.json", ["files", "aliases", "from", "to", "documents"]).all {
            let files = try item.catalog(), (from, to) = (try item.text("from"), try item.text("to"))
            guard case .fields(let documents)? = item["documents"] else { throw Problem(text: "“\(item.name)”里没有 documents") }
            for (path, texts) in documents {
                let pair = texts.strings ?? []
                try #require(pair.count == 2)
                let changed = Links.retarget(pair[0], at: path, moving: from, to: to, in: files)
                #expect(changed == (pair[0] == pair[1] ? nil : pair[1]), "\(item.name)：\(path)")
            }
        }
    }

    @Test func 最小改动() throws {
        for item in try Cases("edit.json", ["text", "do", "result", "error"]).all {
            let text = try item.text("text")
            guard case .fields(let action)? = item["do"], action.count == 1, let (verb, job) = action.first else {
                throw Problem(text: "“\(item.name)”的 do 要正好一个动作")
            }
            var failure: Edits.Failure?, result: String?
            do throws(Edits.Failure) {
                result = try Edits.apply(edits(verb, job, text).get(), to: text)
            } catch { failure = error }
            #expect(result == item["result"]?.string, "\(item.name)")
            #expect(failure.map { "\($0)" } == item["error"]?.string, "\(item.name)")
        }
    }

    private func edits(_ verb: String, _ job: JSON, _ text: String) -> Result<[TextEdit], Edits.Failure> {
        let found = analyze(text)
        return Result { () throws(Edits.Failure) in
            switch verb {
            case "set_field": return try Edits.setField(job["key"]?.string ?? "", to: (try? job.value("value")) ?? .raw(""), in: text)
            case "remove_field": return try Edits.removeField(job["key"]?.string ?? "", in: text)
            case "set_task": return try Edits.setTask(found.tasks[job["task"]?.int ?? 0], done: job["done"]?.flag ?? false, in: text)
            case "set_link_target": return try Edits.setTarget(of: found.links[job["link"]?.int ?? 0], to: job["target"]?.string ?? "", in: text)
            default:
                Issue.record("不认识的动作 \(verb)")
                return []
            }
        }
    }

    @Test func 编码() throws {
        for item in try Cases("encoding.json", ["bytes", "text", "encoding", "newline", "error", "binary"]).all {
            let digits = Array(try item.text("bytes").utf8.filter { $0 != 32 })
            let bytes = Data(stride(from: 0, to: digits.count, by: 2).map { UInt8(String(decoding: digits[$0..<$0 + 2], as: UTF8.self), radix: 16)! })
            #expect(TextCodec.isBinary(bytes) == (item["binary"]?.flag ?? false), "\(item.name)")
            guard item["error"] == nil else {
                #expect(throws: TextCodec.Failure.self, "\(item.name)") { try TextCodec.decode(bytes) }
                continue
            }
            let read = try TextCodec.decode(bytes)
            #expect(read.text == (try item.text("text")), "\(item.name)")
            #expect(read.encoding.rawValue == (try item.text("encoding")), "\(item.name)")
            #expect(read.newline.rawValue == (try item.text("newline")), "\(item.name)")
            #expect(try TextCodec.encode(read.text, as: read.encoding) == bytes, "\(item.name)")
        }
    }
}

extension JSON {
    fileprivate func catalog() throws -> Links.Catalog {
        guard let paths = self["files"]?.strings else { throw Problem(text: "“\(name)”里没有 files") }
        var files = Links.Catalog(paths)
        if case .fields(let aliases)? = self["aliases"] {
            for (path, names) in aliases { for alias in names.strings ?? [] { files.add(alias: alias, for: path) } }
        }
        return files
    }
}

@Suite struct 用例的读法 {
    @Test func 对不上要说出来() {
        let mine = JSON.fields(["a": .list([.fields(["b": .number(1), "c": .null])])])
        #expect(mine.mismatch(.fields(["a": .list([.fields(["b": .number(1)])])])) == nil, "没写的不管")
        #expect(mine.mismatch(.fields(["a": .list([.fields(["b": .number(2)])])])) != nil)
        #expect(mine.mismatch(.fields(["a": .list([])])) != nil, "个数要一样")
        #expect(mine.mismatch(.fields(["d": .null])) != nil, "不认识的字段")
        #expect(throws: Problem.self) { try Cases("markdown/basics.json", ["text"]) }
    }
}
