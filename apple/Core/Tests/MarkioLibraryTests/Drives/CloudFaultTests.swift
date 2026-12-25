import Foundation
@testable import MarkioLibrary
import Testing

#if os(macOS) || os(Linux)
extension RealCloud {
    @Suite struct CloudFaultTests {
        private static func stir(_ device: Rig) throws -> [String: String] {
            try device.put(["新.md": "新的一篇\n", "0.md": "写在前面\n\n" + words(0..<6)])
            try FileManager.default.removeItem(at: device.disk.file("1.md"))
            try device.move("2.md", "二.md")
            return [
                "新.md": "新的一篇\n",
                "0.md": "写在前面\n\n" + words(0..<6),
                "二.md": words(20..<26),
                "3.md": words(30..<36),
                "4.md": words(40..<46),
            ]
        }

        private func everyStep(_ isOne: Bool, _ fault: Fault) async throws {
            var broken = 0
            while true {
                let (server, one, two) = try await fiveCloud(isOne)
                let want = try Self.stir(one)
                let target = broken
                let asked = Box(0)
                server.fail { _ in
                    let cur = asked.change { defer { $0 += 1 }; return $0 }
                    return cur == target ? fault : nil
                }
                _ = try? await one.sync()
                server.fail(nil)
                let isOver = asked.value <= broken
                #expect(one.disk.all() == want)
                for _ in 0..<3 { _ = try? await one.sync() }
                try await one.fine()
                try await two.fine()
                sameCloud(server, one, two)
                #expect(server.all == want)
                #expect(try await !one.sync().didWork, "第 \(broken) 个请求断了以后停不下来")
                if isOver { return }
                broken += 1
            }
        }

        @Test(arguments: [true, false]) func 哪一步丢了回音都只算一次(_ isOne: Bool) async throws {
            try await everyStep(isOne, .replyLost)
        }

        @Test(arguments: [true, false]) func 哪一步没送到都再来一次(_ isOne: Bool) async throws {
            try await everyStep(isOne, .lost)
        }

        @Test(arguments: [true, false]) func 哪一步回了登录页都不当真(_ isOne: Bool) async throws {
            try await everyStep(isOne, .login)
        }

        @Test(arguments: [true, false]) func 哪一步服务器出错都再来一次(_ isOne: Bool) async throws {
            try await everyStep(isOne, .status(500))
        }

        @Test(arguments: [true, false], [true, false]) func 没等到回音又都接着写(_ isOne: Bool, _ isWritten: Bool) async throws {
            let (server, one, two) = try await fiveCloud(isOne)
            try one.put(["0.md": "改过了\n\n" + (one.disk.text("0.md") ?? ""), "新.md": "新的一篇\n"])
            let isOut = Box(false)
            server.fail { ask in
                if isOut.value { return .lost }
                guard FakeCloud.isWrite(ask) else { return nil }
                isOut.change { $0 = true }
                return isWritten ? .replyLost : .lost
            }
            #expect(try await !one.sync().troubles.isEmpty)
            try one.put(["0.md": (one.disk.text("0.md") ?? "") + "\n书房接着写的\n"])
            server.fail(nil)
            try await two.fine()
            try two.put(["0.md": "手机写在最前面\n\n" + (two.disk.text("0.md") ?? "")])
            try await two.fine()
            for _ in 0..<2 {
                try await one.fine()
                try await two.fine()
            }
            sameCloud(server, one, two)
            #expect(server.all.count == 6)
            let merged = server.all["0.md"] ?? ""
            for said in ["手机写在最前面", "改过了", words(0..<6), "书房接着写的"] {
                #expect(merged.components(separatedBy: said).count == 2)
            }
        }

        @Test(arguments: [true, false], [0, 1, 2, 3, 4, 5]) func 传的前一刻别人先动了(_ isOne: Bool, _ how: Int) async throws {
            let (server, one, two) = try await fiveCloud(isOne)
            let theirs = "别人写在最前面\n\n" + words(0..<6)
            switch how {
            case 0, 1: try one.put(["0.md": words(0..<6) + "书房加的\n"])
            case 2: try one.put(["新.md": "书房的\n"])
            case 3: try FileManager.default.removeItem(at: one.disk.file("0.md"))
            default: try one.move("0.md", "新.md")
            }
            let first = once()
            server.fail { ask in
                if server.isList(ask) || FakeCloud.isRead(ask) || ask.method == "GET" || !first() { return nil }
                if how == 1 { server.delete("0.md") }
                else if how == 2 || how == 4 { server.put("别人的\n", "新.md") }
                else { server.put(theirs, "0.md") }
                return nil
            }
            _ = try await one.sync()
            server.fail(nil)
            for _ in 0..<2 {
                try await one.fine()
                try await two.fine()
            }
            sameCloud(server, one, two)
            let combined = server.all.values.joined()
            switch how {
            case 0: #expect(server.all["0.md"] == theirs + "书房加的\n")
            case 1: #expect(server.all["0.md"] == words(0..<6) + "书房加的\n")
            case 2: #expect(combined.contains("书房的\n") && combined.contains("别人的\n"))
            case 3: #expect(server.all["0.md"] == theirs)
            case 4: #expect(combined.contains(words(0..<6)) && combined.contains("别人的\n"))
            default: #expect(combined.contains("别人写在最前面"))
            }
        }

        @Test(arguments: [0, 1, 2], [false, true]) func 标记自己长了不当成别人改过(_ how: Int, _ isMute: Bool) async throws {
            let server = FakeCloud(isOne: true, isWork: true, isMute: isMute)
            let one = Rig(server), two = Rig(server, name: "手机")
            for at in 0..<5 { server.put(words(at * 10..<(at * 10 + 6)), "\(at).md") }
            try await one.fine()
            try await two.fine()
            if how == 0 { try one.put(["0.md": "改过了\n"]) }
            else if how == 1 { try FileManager.default.removeItem(at: one.disk.file("0.md")) }
            else { try one.move("0.md", "新.md") }

            let first = once()
            server.forgetRequests()
            server.fail { ask in
                let hasIfMatch = ask.headers.keys.contains { $0.lowercased() == "if-match" }
                if hasIfMatch, first() { server.bump() }
                return nil
            }
            try await one.fine()
            #expect(server.requests.count(where: FakeCloud.isRead) <= (isMute ? 5 : 0))
            for _ in 0..<2 {
                try await one.fine()
                try await two.fine()
            }
            if !isMute {
                #expect(server.requests.count(where: FakeCloud.isRead) == (how == 0 ? 1 : 0))
            }
            #expect(!first())
            sameCloud(server, one, two)
            #expect(server.all.count == (how == 1 ? 4 : 5))
            #expect(!server.all.keys.contains { $0.contains("（") })
        }

        @Test(arguments: [true, false], ["list 429", "read 429", "write 429", "remove 429", "move 429", "list 503"])
        func 说太快了整处都歇(_ isOne: Bool, _ how: String) async throws {
            let parts = how.split(separator: " ")
            let (step, status) = (String(parts[0]), Int(parts[1])!)
            let (server, one, two) = try await fiveCloud(isOne)
            for at in 0..<5 { try two.disk.put("手机写的 \(at)\n", "手机\(at).md") }
            try await two.fine()
            let want = try Self.stir(one)
            @Sendable func matches(_ ask: HTTPRequest) -> Bool {
                switch step {
                case "list": server.isList(ask)
                case "read": FakeCloud.isRead(ask)
                case "write": FakeCloud.isWrite(ask)
                case "remove": FakeCloud.isRemoval(ask)
                default: FakeCloud.isMove(ask)
                }
            }
            let now = Box<Double>(1)
            let ledger = try one.ledger()
            defer { ledger.close() }
            let remote = server.remote(over: server)
            DriveCases.pace(remote) { now.value }
            let engine = Engine(folder: one.folder, remote: remote, ledger: ledger, device: "书房", width: 1, now: { one.clock.value })
            server.forgetRequests()
            server.fail { ask in matches(ask) ? .slow(7, status) : nil }

            let caught: Trouble?
            if step == "list" {
                caught = await trouble { _ = try await engine.run() }
            } else {
                caught = try await engine.run().stopped
            }
            #expect(caught?.code == .busy && caught?.wait == 7)
            #expect(caught?.message == "\(isOne ? "OneDrive" : "Dropbox") 让歇一会儿，过 7 秒再试")
            #expect(server.requests.count(where: matches) == 1)

            server.fail(nil)
            server.forgetRequests()
            now.change { $0 += 5 }
            let stillBusy = await trouble { _ = try await engine.run() }
            #expect(stillBusy?.wait == 2 && server.requests.isEmpty)

            now.change { $0 += 2.1 }
            for _ in 0..<2 { MarkioLibraryTests.fine(try await engine.run()) }
            try await two.fine()
            sameCloud(server, one, two)
            #expect(server.all.count == want.count + 5)
        }

        @Test(arguments: [true, false], [1, 2]) func 标记作废了从头列(_ isOne: Bool, _ times: Int) async throws {
            let (server, one, _) = try await fiveCloud(isOne)
            try await one.fine()
            server.delete("0.md")
            server.put("别人的\n", "别的.md")
            try one.put(["1.md": words(10..<16) + "书房加的\n"])
            do {
                let ledger = try one.ledger()
                defer { ledger.close() }
                try ledger.setFact(Ledger.markerFact, isOne ? "https://graph.microsoft.com/v1.0/me/drive/root/delta?token=999999" : "999999|1|/笔记")
            }
            let left = Box(times - 1)
            let line = Meddler(server: server, change: { ask, reply in
                guard server.isList(ask), reply.status == 200, isOne else { return reply }
                if ask.url.query()?.contains("token=p") == true, left.change({ defer { $0 -= 1 }; return $0 }) > 0 {
                    return HTTPReply(status: 410, headers: [:], body: Data("{\"error\":{\"code\":\"resyncChangesUploadDifferences\"}}".utf8))
                }
                guard var page = try? JSONSerialization.jsonObject(with: reply.body) as? [String: Any],
                      let list = page["value"] as? [[String: Any]]
                else { return reply }
                page["value"] = list.filter { $0["deleted"] == nil }
                return HTTPReply(status: reply.status, headers: reply.headers, body: try! JSONSerialization.data(withJSONObject: page))
            })
            try await one.fine(over: line)
            sameCloud(server, one)
            #expect(try one.folder.trashed().map(\.path) == ["0.md"])
            #expect(server.all.count == 5 && server.all["1.md"] == words(10..<16) + "书房加的\n")
        }

        @Test(arguments: [true, false], [true, false]) func 令牌过期换一次再问(_ isOne: Bool, _ isGood: Bool) async throws {
            let (server, one, two) = try await fiveCloud(isOne)
            let want = try Self.stir(one)
            server.token = "T2"
            let asked = Box<[String]>([])
            server.clerk = { form in
                asked.change { $0.append(form) }
                let body = "{\"access_token\":\"\(isGood ? "T2" : "T3")\",\"refresh_token\":\"R2\",\"expires_in\":3600}"
                return HTTPReply(status: 200, headers: [:], body: Data(body.utf8))
            }
            if isGood {
                try await one.fine()
                #expect(asked.value.count == 1 && asked.value[0].contains("refresh_token=R1"))
                server.token = "T1"
                try await two.fine()
                sameCloud(server, one, two)
                #expect(server.all == want)
            } else {
                let err = await trouble { _ = try await one.sync() }
                #expect(err?.code == .badCredentials && asked.value.count == 1)
                #expect(one.disk.all() == want && server.all.count == 5)
            }
        }

        @Test(arguments: [true, false]) func 要同步的那个文件夹没了(_ isOne: Bool) async throws {
            let (server, one, _) = try await fiveCloud(isOne)
            var here = one.disk.all()
            here["0.md"] = "改过了\n"
            try one.put(["0.md": "改过了\n"])
            server.delete("")
            for _ in 0..<2 {
                let err = await trouble { _ = try await one.sync() }
                #expect(err == Trouble(.notFound, "\(isOne ? "OneDrive" : "Dropbox") 里找不到这个文件夹了"))
                #expect(one.disk.all() == here)
            }
        }
    }
}
#endif
