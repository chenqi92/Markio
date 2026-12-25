import Foundation
@testable import MarkioAssist
@testable import MarkioText
import Testing

struct CleanTests {
    private let block = "甲\n\n```server\nname: 家里\nhost: 10.0.0.2\npassword: s3cret\n```\n\n乙\n"

    @Test func 只选了半个账号块也认得出来() throws {
        let start = try #require(block.range(of: "host")), range = start.lowerBound.utf16Offset(in: block)..<block.utf16.count
        #expect(Cleaned(cleaning: block, range).text == "［这里有一段账号信息，没有发送］\n\n乙\n")
        // 光把选中的几个字拿来看，是认不出来的。
        #expect(Cleaned(cleaning: String(block[start.lowerBound...])).text.contains("10.0.0.2"))
    }

    @Test func 选在密码中间也不发() {
        let text = "记一下，密码：abcd1234，别忘了", at = text.range(of: "1234")!.lowerBound.utf16Offset(in: text)
        #expect(Cleaned(cleaning: text, at..<text.utf16.count).text == "［像是密钥，没有发送］，别忘了")
    }

    @Test func 改好了没发的放回原处() {
        let text = "先开机。\n\n密码：abcd1234\n\n再登陆，口令 = \"x y\"。"
        let held = Held(text, 0..<text.utf16.count, isNumbered: true)
        #expect(held.cleaned.count == 2)
        #expect(held.restored(held.cleaned.text.replacingOccurrences(of: "登陆", with: "登录")) == text.replacingOccurrences(of: "登陆", with: "登录"))
        // 少了一处，就说不清了。
        #expect(held.restored("先开机。再登录。") == nil)
        #expect(held.restored(held.cleaned.text + Cleaned.secret) == nil)
        #expect(Held("没有密码").restored("还是没有") == "还是没有")
        // 放在后面的，没写到的那几处不要紧，写到了的照样放回去。
        #expect(held.restored("要点：开机", isWhole: false) == "要点：开机")
        #expect(held.restored("口令是［像是密钥 2，没有发送］", isWhole: false) == "口令是\"x y\"")
        #expect(held.restored("［像是密钥 3，没有发送］", isWhole: false) == nil)
    }

    /// 只给它看了一截的，留下的那几处编号不变，还放得回去。
    @Test func 切短了的编号还对得上() {
        let text = "密码：aaa1111\n" + String(repeating: "喝茶。\n", count: 400) + "密码：bbb2222\n再说一句。"
        var room = Room(context: 1430)
        let (held, missing) = Held(text, 0..<text.utf16.count, isNumbered: true).fitted(in: &room, isTail: true)
        #expect(missing > 0 && held.cleaned.count == 1 && held.cleaned.text.contains("［像是密钥 2，没有发送］"))
        #expect(held.restored("还是［像是密钥 2，没有发送］") == "还是bbb2222")
        #expect(held.restored("还是［像是密钥 1，没有发送］") == nil)
    }

    @Test func 平常说话不算密码() {
        for text in ["密码学入门", "密码：先问小林", "task-1234567890abcdefgh 是编号", "sk-learn-something-long-name", "tokens: 1200", "第 3 章：令牌环网络", "max_tokens = 16000"] {
            #expect(Cleaned(cleaning: text) == Cleaned(cleaning: Cleaned(cleaning: text).text))
            #expect(Cleaned(cleaning: text).count == 0, "\(text)")
        }
    }

    @Test func 写成别的样子的密码也认得() {
        for text in ["\"password\": \"hunter2zz\"", "**密码**：abc12345", "DB_PASSWORD=hunter2zz", "api_key: abcdefgh", "密码：`abc12345`", "Authorization: Bearer abcdefghijklmnop1234"] {
            #expect(Cleaned(cleaning: text).count == 1, "\(text)")
            #expect(!Cleaned(cleaning: text).text.contains("abc"), "\(text)")
            #expect(!Cleaned(cleaning: text).text.contains("hunter"), "\(text)")
        }
    }

    @Test func 存下来再读还是干净的() throws {
        let saved = Data("[\"密码：abcd1234\"]".utf8), read = try JSONDecoder().decode([Cleaned].self, from: saved)
        #expect(read[0].text == "密码：［像是密钥，没有发送］")
        #expect(String(decoding: try JSONEncoder().encode(read), as: UTF8.self).contains("abcd") == false)
    }

    /// 这条线程自己算了多久。别的测试抢着处理器的时候，墙上的钟走得快，量出来的不是它慢。
    private static func spent(_ work: () -> Void) -> Duration {
        func now() -> Duration {
            var at = timespec()
            clock_gettime(CLOCK_THREAD_CPUTIME_ID, &at)
            return .seconds(at.tv_sec) + .nanoseconds(at.tv_nsec)
        }
        let start = now()
        work()
        return now() - start
    }

    @Test func 几十万字的一行不会卡住() {
        let long = String(repeating: "abcdefghij", count: 60_000) + " 密码：abcd1234"
        var count = 0
        let took = Self.spent { count = Cleaned(cleaning: long).count }
        #expect(count == 1)
        #expect(took < .seconds(4))
    }

    /// 一行上百万字，图写在字里的就是这样。认的时候地方用完了是不作声的，后面的密码就漏了。
    @Test(arguments: [("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJ", 1_000_000), ("password=", 400_000), ("密码 a ", 400_000), ("token:\"", 400_000)]) func 一百万字的一行后面的密码也认得(_ piece: String, _ count: Int) {
        let long = String(repeating: piece, count: count / piece.count)
        var text = ""
        let took = Self.spent { text = Cleaned(cleaning: long + " 密码：def67890\n密码：abc12345\n").text }
        #expect(!text.contains("abc12345") && !text.contains("def67890"))
        #expect(took < .seconds(20), "\(piece) 用了 \(took)")
        if ProcessInfo.processInfo.environment["MEASURE"] != nil { print("用时 洗一行 \(long.count) 字的 \(piece.prefix(12))：\(took)") }
    }

    @Test func 没收尾的和一大片空白很快就认完() {
        let long = String(repeating: "Ab1", count: 100_000)
        for (text, kept) in [
            ("password: \"\(long)\n密码：abc12345\n", "password: ［像是密钥"), ("密码" + String(repeating: " ", count: 20_000) + "\n密码：abc12345\n", "密码" + String(repeating: " ", count: 20_000)),
            ("password: a" + String(repeating: " ", count: 20_000) + "b" + String(repeating: " ", count: 20_000) + "c\n密码：abc12345\n", "password: a"),
            ("-----BEGIN PRIVATE KEY-----\n\(long)\n密码：abc12345\n", "［像是密钥"),
        ] {
            var out = ""
            let took = Self.spent { out = Cleaned(cleaning: text).text }
            #expect(!out.contains("abc12345") && !out.contains(long))
            #expect(out.contains(kept), "\(text.prefix(12)) 成了 \(out.replacing("  ", with: "").prefix(60).debugDescription)")
            #expect(took < .seconds(10), "\(text.prefix(12)) 用了 \(took)")
            if ProcessInfo.processInfo.environment["MEASURE"] != nil { print("用时 洗 \(text.prefix(12)) \(text.count) 字：\(took)") }
        }
    }

    /// 真的用完了地方的，从那里往后都不发。
    @Test func 认到一半停下的往后都不发() throws {
        let old = try NSRegularExpression(pattern: "密码：([!-~](?:[ \\t]*[!-~]){3,})"), long = String(repeating: "a", count: 1_000_000)
        let text = "密码：abc12345\n密码：\(long)\n密码：abc67890", (places, broken) = Withheld.places(old, hide: 1, in: text, text.utf16.count)
        #expect(places.first == 3..<11)
        #expect(broken.map { $0 <= 12 } ?? (places.count == 3))
        if ProcessInfo.processInfo.environment["MEASURE"] != nil { print("用时 旧写法停在 \(broken.map(String.init) ?? "没有停")，认出 \(places.count) 处") }
    }

    @Test func 放得下多少() {
        var room = Room(context: nil)
        #expect(room.left == 60_000)
        #expect(Room(context: 100_000).left == 70_000)
        #expect(Room.size("水温 85 度") == 3 + 1)
        let text = Cleaned(cleaning: (1...4000).map { "第 \($0) 行有十几个字，说的都是水温。\n" }.joined())
        let (kept, missing) = room.fit(text)
        #expect(kept.text.hasSuffix("\n"))
        #expect(text.text.hasPrefix(kept.text))
        #expect(missing == Room.count(text.text) - Room.count(kept.text))
        #expect(missing > 0)
        #expect(room.left == 0)
        #expect(room.fit(text).kept.isEmpty)
        var tail = Room(context: 10_000)
        let (last, before) = tail.fitTail(text)
        #expect(text.text.hasSuffix(last.text) && last.text.hasPrefix("第 ") && before > 0)
        var big = Room(context: 1_000_000)
        #expect(big.fit(text).missing == 0)
    }

    /// 正要发出去的，叫停了就整段都不发；要存下来的、读回来的，叫停了也还是原样，不然以后重来的就是一片“没有发送”。
    @Test func 叫停的时候存下来的还是原样() async throws {
        let text = "水温八十度，密码：abcd1234", data = try JSONEncoder().encode(["水温八十度"])
        let work = Task {
            while !Task.isCancelled { await Task.yield() }
            return (Cleaned(cleaning: text), Cleaned(keeping: text), Cleaned(keeping: text, 0..<5), try JSONDecoder().decode([Cleaned].self, from: data))
        }
        work.cancel()
        let (sent, kept, part, read) = try await work.value
        #expect(!sent.text.contains("水温") && !sent.text.contains("abcd1234"))
        #expect(kept.text == "水温八十度，密码：［像是密钥，没有发送］" && kept.count == 1)
        #expect(part.text == "水温八十度" && read.map(\.text) == ["水温八十度"])
    }

    @Test func 地址能不能用() throws {
        let own = try AI.provider("custom")
        #expect(own.complaint == "要填地址")
        for near in ["http://127.0.0.1:11434/v1", "http://192.168.1.9:8000/v1/", "http://nas:8000", "http://box.local/v1", "http://[::1]:8000", "https://example.com/v1", "http://100.80.1.2:8000"] { #expect(own.at(near).complaint == nil, "\(near)") }
        #expect(own.at("http://example.com/v1").complaint == "这个地址要用 https")
        #expect(own.at("http://8.8.8.8/v1").complaint == "这个地址要用 https")
        #expect(own.at("example.com/v1").complaint != nil)
        #expect(own.at("http://127.0.0.1:11434/v1").host == "127.0.0.1:11434")
    }

    @Test func 还没说完时先收着客气话() {
        #expect(Tidy.partial("好的，以下是改写后的内容：") == "")
        #expect(Tidy.partial("好的，以下是改写后的内容：\n\n水温") == "水温")
        #expect(Tidy.partial("```markdown\n水") == "水")
        #expect(Tidy.partial("水温八十") == "水温八十")
    }
}
