import Foundation
@testable import MarkioAssist
@testable import MarkioLibrary
@testable import MarkioText
import Testing

/// `ai/` 里几端共用的数据和用例。多出来的字段多半是名字写错了，其实没检查，所以要报错。
struct AI {
    static let folder = (0..<5).reduce(URL(filePath: #filePath)) { path, _ in path.deletingLastPathComponent() }.appending(path: "ai")

    static func file(_ name: String) throws -> JSON { try #require(JSON(Data(contentsOf: folder.appending(path: name))), "\(name) 读不懂") }

    static func check(_ value: JSON, _ keys: String, _ where_: String) throws {
        let strange = Set(try #require(value.fields, "\(where_) 不是一组字段").keys).subtracting(keys.split(separator: " ").map(String.init))
        #expect(strange.isEmpty, "\(where_) 里有不认识的 \(strange.sorted())")
    }

    static func cases(_ name: String, _ keys: String) throws -> [(name: String, all: JSON)] {
        let file = try file("cases/\(name)")
        try check(file, "about cases", name)
        return try #require(file["cases"]?.list).map { one in
            let title = try #require(one["name"]?.string, "\(name) 里有一条没有名字")
            try check(one, "name " + keys, "\(name) 的“\(title)”")
            return (title, one)
        }
    }

    static let catalogue: Catalogue = {
        let data = { (name: String) in try! Data(contentsOf: folder.appending(path: name)) }
        return try! Catalogue(providers: data("providers.json"), tasks: data("tasks.json"), tools: data("tools.json"))
    }()

    static func provider(_ id: String?) throws -> Provider { try #require(catalogue.provider(id)) }
}

struct CaseTests {
    /// 用例多了一份，这里没跑，就是不对。
    @Test func 每一份用例都跑到了() throws {
        let files = try FileManager.default.contentsOfDirectory(atPath: AI.folder.appending(path: "cases").path(percentEncoded: false)).filter { $0.hasSuffix(".json") }
        #expect(Set(files) == ["clean.json", "errors.json", "models.json", "request.json", "stream.json", "tidy.json", "find.json", "held.json", "place.json", "after.json"])
        #expect(Set(try FileManager.default.contentsOfDirectory(atPath: AI.folder.path(percentEncoded: false)).filter { !$0.hasSuffix(".md") }) == ["cases", "providers.json", "secrets.json", "tasks.json", "tools.json"])
    }

    @Test func 三份数据没有不认识的字段() throws {
        let providers = try AI.file("providers.json"), tasks = try AI.file("tasks.json"), tools = try AI.file("tools.json")
        try AI.check(providers, "about providers hides", "providers.json")
        for one in try #require(providers["providers"]?.list) { try AI.check(one, "id name wire base keys cn limitKey usage keyless local", "providers.json") }
        try AI.check(tasks, "about system languages tasks", "tasks.json")
        for one in try #require(tasks["tasks"]?.list) { try AI.check(one, "id name keys on put say", "tasks.json") }
        try AI.check(tools, "about system tools", "tools.json")
        for one in try #require(tools["tools"]?.list) { try AI.check(one, "name writes description input", "tools.json") }
        let all = AI.catalogue
        #expect(all.providers.count == providers["providers"]?.list?.count)
        #expect(Set(all.providers.map(\.id)).count == all.providers.count)
        #expect(all.tools.filter(\.writes).map(\.name) == ["edit_note", "append_note", "create_note"])
        for one in all.providers where !one.isLocal { #expect(one.complaint == nil, "\(one.id)") }
    }

    /// 核心里抄了一份什么算密钥，两份要一个字不差。
    @Test func 密钥的那张表是同一份() throws {
        let own = try String(contentsOf: AI.folder.appending(path: "secrets.json"), encoding: .utf8)
        #expect(Withheld.table == own.trimmingCharacters(in: .newlines))
        let file = try AI.file("secrets.json")
        try AI.check(file, "about rules columns", "secrets.json")
        for one in try #require(file["rules"]?.list) {
            try AI.check(one, "name pattern hide needs stop", "secrets.json 的一条")
            if let needs = one["needs"] { try AI.check(needs, "digit upper lower", "secrets.json 的 needs") }
        }
    }

    private func words(_ one: JSON?) -> String? { one?.string ?? one?.list?.compactMap(\.string).joined() }

    @Test func 只发一段和放回原处() throws {
        for (name, one) in try AI.cases("held.json", "text part out replies") {
            let text = try #require(words(one["text"])), part = try words(one["part"]).map { try #require(text.range(of: $0), "\(name)") } ?? text.startIndex..<text.endIndex
            let held = Held(text, part.lowerBound.utf16Offset(in: text)..<part.upperBound.utf16Offset(in: text), isNumbered: true)
            #expect(held.cleaned.text == one["out"]?.string, "\(name)")
            for reply in try #require(one["replies"]?.list) {
                try AI.check(reply, "text out", "held.json 的“\(name)”")
                #expect(held.restored(try #require(reply["text"]?.string)) == reply["out"]?.string, "\(name)：\(reply["text"]?.string ?? "")")
            }
        }
    }

    /// 【】括着的是选的，去掉它，剩下的是正文和位置。
    private func picked(_ text: String) -> (text: String, range: Range<Int>?) {
        let plain = text.replacingOccurrences(of: "【", with: "").replacingOccurrences(of: "】", with: "")
        guard let open = text.range(of: "【"), let close = text.range(of: "】") else { return (plain, nil) }
        return (plain, open.lowerBound.utf16Offset(in: text)..<close.lowerBound.utf16Offset(in: text) - 1)
    }

    @Test func 原来那一段现在在哪里() throws {
        for (name, one) in try AI.cases("place.json", "was now") {
            let (was, range) = picked(try #require(one["was"]?.string)), (now, found) = picked(try #require(one["now"]?.string))
            #expect(Edits.place(of: try #require(range), in: was, now: now) == found, "\(name)")
        }
    }

    @Test func 放在后面放在哪一行后面() throws {
        for (name, one) in try AI.cases("after.json", "text line") {
            let (text, range) = picked(try #require(one["text"]?.string)), own = try #require(range), document = Document(text)
            #expect(document.read { Page(document, $0).line(after: own) } + 1 == one["line"]?.int, "\(name)")
            // 真的放进去也在那一行后面，选中的一个字不动。
            let done = try #require(Draft(text).press(.place(block: "新的"), select: own)), line = try #require(one["line"]?.int)
            let now = try Edits.apply(done.edits, to: text).components(separatedBy: "\n")
            #expect(Array(now.prefix(line + 2)) == text.components(separatedBy: "\n").prefix(line) + ["", "新的"], "\(name)")
        }
    }

    @Test func 清洗() throws {
        for (name, one) in try AI.cases("clean.json", "text out count") {
            let text = try #require(words(one["text"])), clean = Cleaned(cleaning: text)
            #expect(clean.text == one["out"]?.string, "\(name)")
            #expect(clean.count == one["count"]?.int, "\(name)")
            // 再洗一遍还是它，换下来的放得回去。
            #expect(Cleaned(cleaning: clean.text) == Cleaned(cleaning: Cleaned(cleaning: clean.text).text), "\(name)")
            #expect(Cleaned(cleaning: clean.text).text == clean.text, "\(name)")
            let held = Held(text, 0..<text.utf16.count, isNumbered: true)
            if Cleaned.withheld(in: text) == 0 { #expect(held.restored(held.cleaned.text) == text, "\(name)") }
        }
    }

    @Test func 没成的时候怎么说() throws {
        for (name, one) in try AI.cases("errors.json", "status body after tries say more retry wait") {
            let fault = Fault(status: try #require(one["status"]?.int), body: Data((one["body"]?.string ?? "").utf8), after: one["after"]?.string, tries: one["tries"]?.int ?? 0)
            #expect(fault.say == one["say"]?.string, "\(name)")
            #expect(fault.more == one["more"]?.string, "\(name)")
            #expect((fault.wait != nil) == (one["retry"]?.flag ?? false), "\(name)")
            #expect(fault.wait == one["wait"]?.int.map(Double.init), "\(name)")
        }
    }

    @Test func 名单() throws {
        for (name, one) in try AI.cases("models.json", "provider url body out next") {
            let provider = try AI.provider(one["provider"]?.string)
            #expect((try? Roll.url(provider))?.absoluteString == one["url"]?.string, "\(name)")
            let page = Roll.read(try #require(one["body"]), provider, hides: AI.catalogue.hides)
            let got = page.models.map { JSON.list([.text($0.id), .text($0.name), $0.context.map(JSON.int) ?? .null]) }
            #expect(got == one["out"]?.list, "\(name)")
            #expect(page.next?.absoluteString == one["next"]?.string, "\(name)")
        }
    }

    @Test func 多说的去掉() throws {
        for (name, one) in try AI.cases("tidy.json", "before text out isAfter") {
            #expect(Tidy.run(try #require(one["text"]?.string), before: try #require(one["before"]?.string), isAfter: one["isAfter"]?.flag ?? false) == one["out"]?.string, "\(name)")
        }
    }

    @Test func 变成什么样的请求() throws {
        for (name, one) in try AI.cases("request.json", "provider model system messages tools key base url headers body") {
            var provider = try AI.provider(one["provider"]?.string)
            if let base = one["base"]?.string { provider = provider.at(base) }
            let tools = try (one["tools"]?.list ?? []).map { try JSONDecoder().decode(Tool.self, from: $0.data) }
            let ask = Ask(provider, model: try #require(one["model"]?.string), system: one["system"]?.string.map(Cleaned.init(cleaning:)), tools: tools, messages: try (one["messages"]?.list ?? []).map(message))
            let request = try Speaker.request(ask, key: one["key"]?.string ?? "K")
            #expect(request.method == "POST", "\(name)")
            #expect(request.url.absoluteString == one["url"]?.string, "\(name)")
            #expect(JSON.fields(request.headers.mapValues(JSON.text)) == one["headers"], "\(name)")
            #expect(JSON(try #require(request.body)) == one["body"], "\(name)")
        }
    }

    private func message(_ one: JSON) throws -> Message {
        try AI.check(one, "role text from content calls results", "request.json 的一句")
        switch one["role"]?.string {
        case "user": return .user(Cleaned(cleaning: try #require(one["text"]?.string)))
        case "tool":
            return .outcomes(try #require(one["results"]?.list).map { result in
                try AI.check(result, "id text isError", "request.json 的一个结果")
                return Outcome(id: try #require(result["id"]?.string), said: Cleaned(cleaning: try #require(result["text"]?.string)), isError: result["isError"]?.flag ?? false)
            })
        default:
            let from = (one["from"]?.list ?? []).compactMap(\.string)
            var reply = Reply(provider: from[0], model: from[1])
            reply.text = one["text"]?.string ?? ""
            for call in one["calls"]?.list ?? [] {
                try AI.check(call, "id name input extra", "request.json 的一件")
                var own = Call(id: try #require(call["id"]?.string), name: try #require(call["name"]?.string), input: try #require(call["input"]))
                own.extra = call["extra"]?.fields
                reply.calls.append(own)
            }
            if let content = one["content"]?.list {
                reply.content = content
                reply.text = content.filter { $0["type"] == "text" }.compactMap { $0["text"]?.string }.joined()
                reply.calls = content.filter { $0["type"] == "tool_use" }.map { Call(id: $0["id"]!.string!, name: $0["name"]!.string!, input: $0["input"]!) }
            }
            return .assistant(reply)
        }
    }

    @Test func 读出来的东西() throws {
        for (name, one) in try AI.cases("stream.json", "wire stream thinking text tools usage end error content keep") {
            let provider = try AI.provider(one["wire"] == "anthropic" ? "anthropic" : "openai"), bytes = Array(try #require(one["stream"]?.string).utf8)
            // 整个喂一遍，再一个字节一个字节地喂。
            for step in [bytes.count, 1, 7] {
                var listener = Listener(provider, model: "m"), events: [Event] = []
                for at in stride(from: 0, to: bytes.count, by: step) { events += listener.feed(bytes[at..<min(bytes.count, at + step)]) }
                events += listener.finish()
                let label: Comment = "\(name)，一次 \(step) 个"
                var (text, thinking, tools, usage, end, fault) = ("", "", [Call](), Usage?.none, End?.none, Fault?.none)
                for event in events {
                    #expect(end == nil, label)
                    switch event {
                    case let .text(words): text += words
                    case let .thinking(words): thinking += words
                    case let .tool(call): tools.append(call)
                    case let .usage(now): usage = now
                    case let .end(why, what): (end, fault) = (why, what)
                    }
                }
                #expect(text == one["text"]?.string ?? "", label)
                #expect(thinking == one["thinking"]?.string ?? "", label)
                #expect(tools.map(json) == one["tools"]?.list ?? [], label)
                #expect(usage.map { [.int($0.read), .int($0.wrote)] } == one["usage"]?.list, label)
                #expect(end?.rawValue == one["end"]?.string, label)
                #expect((listener.reply.text, listener.reply.thinking, listener.reply.calls, listener.usage) == (text, thinking, tools, usage), label)
                if let content = one["content"]?.list { #expect(listener.reply.content == content, label) }
                #expect(listener.reply.keep.map(JSON.fields) == one["keep"], label)
                if let error = one["error"] {
                    try AI.check(error, "code message", name)
                    #expect(fault == Fault(code: try #require(error["code"]?.string), message: try #require(error["message"]?.string)), label)
                } else { #expect(fault == nil, label) }
            }
        }
    }

    private func json(_ call: Call) -> JSON {
        var out: [String: JSON] = ["id": .text(call.id), "name": .text(call.name), "input": call.input]
        if let extra = call.extra { out["extra"] = .fields(extra) }
        return .fields(out)
    }

    @Test func 找段落() throws {
        let file = try AI.file("cases/find.json")
        try AI.check(file, "about solid terms passages asks quotes", "find.json")
        #expect(Set(try #require(file["solid"]?.list).compactMap(\.string)) == Terms.solid)
        for one in try #require(file["terms"]?.list) {
            try AI.check(one, "text out", "find.json 的词")
            #expect(Terms.of(try #require(one["text"]?.string)).sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) } == one["out"]?.list?.compactMap(\.string), "\(one["text"]?.string ?? "")")
        }
        let passages = try #require(file["passages"]?.list).map { one in
            try AI.check(one, "title section text", "find.json 的段落")
            return Passage(title: one["title"]?.string ?? "", section: one["section"]?.string ?? "", text: one["text"]?.string ?? "")
        }
        for one in try #require(file["asks"]?.list) {
            try AI.check(one, "question match found", "find.json 的问题")
            let question = try #require(one["question"]?.string), found = Brute(passages).find(question, most: 3)
            let round = { (value: Double) in (value * 10_000).rounded() / 10_000 }
            #expect(found.map { [Double($0.at), round($0.score), round($0.cover)] } == one["found"]?.list?.map { row in (row.list ?? []).map(\.real) }, "\(question)")
            #expect(Sureness(found.map(\.cover)).rawValue == one["match"]?.string, "\(question)")
        }
        for one in try #require(file["quotes"]?.list) {
            try AI.check(one, "passage question most out", "find.json 的引文")
            let quote = Quote(passages[try #require(one["passage"]?.int)].text, for: try #require(one["question"]?.string), most: try #require(one["most"]?.int))
            #expect(quote.parts.map { $0.isHit ? "[\($0.text)]" : $0.text }.joined() == one["out"]?.string)
        }
    }
}

extension JSON {
    var real: Double {
        switch self {
        case let .int(value): Double(value)
        case let .number(value): value
        default: .nan
        }
    }
}

/// 全摊开来一段段算的那种，拿它和索引里算的对。
struct Brute {
    let passages: [Passage]
    init(_ passages: [Passage]) { self.passages = passages }

    func find(_ question: String, most: Int) -> [(at: Int, score: Double, cover: Double)] {
        let asked = Terms.of(question), all = passages.map { ($0.weights(), $0.length) }
        var places: [String: Int] = [:]
        for (weights, _) in all { for word in asked where weights[word] != nil { places[word, default: 0] += 1 } }
        let scale = Scale(asked, places: places, count: all.count, length: all.reduce(0) { $0 + $1.1 })
        return Array(all.enumerated().compactMap { at, one in scale.score(one.0, length: one.1).map { (at, $0.score, $0.cover) } }.sorted { ($1.1, $0.0) < ($0.1, $1.0) }.prefix(most))
    }
}
