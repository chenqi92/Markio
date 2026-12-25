import Foundation
import Testing
@testable import MarkioLibrary

@Suite("同步记录与服务端实时通知")
struct SyncLogAndNewsTests {
    private func readLog(_ device: Rig) throws -> [(pass: SyncPass, steps: [SyncStep])] {
        let ledger = try device.ledger()
        defer { ledger.close() }
        return try ledger.passes(most: 10_000).map { ($0, try ledger.steps(in: $0.id)) }
    }

    @Test func 做了什么都记下来且空趟不写() async throws {
        let server = FakeDAV()
        let one = Rig(server), two = Rig(server, name: "手机")
        try two.put(["茶/一.md": words(10..<15), "茶/二.md": words(20..<25), "工作/会议.md": words(30..<35), "工作/旧/存.md": words(40..<45)])
        _ = try await two.sync()
        _ = try await one.sync()

        let initial = try readLog(one)
        #expect(initial.last?.pass.taken == 4)
        #expect(initial.last?.pass.why == nil)
        let countBefore = initial.count
        for _ in 0..<3 { _ = try await one.sync() }
        #expect(try readLog(one).count == countBefore)

        try one.put(["茶/一.md": words(10..<15) + "\n书房写的"])
        try FileManager.default.removeItem(at: one.disk.file("工作/会议.md"))
        try FileManager.default.removeItem(at: two.disk.file("茶/二.md"))
        try two.move("工作/旧/存.md", "工作/存.md")
        _ = try await two.sync()
        _ = try await two.sync()
        _ = try await one.sync()
        _ = try await one.sync()

        let recent = try readLog(one).dropLast(countBefore).flatMap(\.steps)
        #expect(recent.contains(SyncStep(kind: .sent, path: "茶/一.md")))
        #expect(recent.contains(SyncStep(kind: .trashed, path: "茶/二.md")))
        #expect(recent.contains(SyncStep(kind: .removed, path: "工作/会议.md")))
        #expect(recent.contains(SyncStep(kind: .moved, path: "工作/旧/存.md", why: "工作/存.md")))
    }

    @Test func 重复失败只记一行并脱敏导出() async throws {
        let server = FakeDAV()
        server.password = "密码密码"
        server.put("不能出现在记录里的正文\n", "茶/一.md")
        let home = Scratch(), files = Scratch(), secrets = Secrets()
        let lib = try Library(home: home.url, files: files.url, device: "书房", secrets: secrets, transport: server)
        let place = try await lib.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码密码").id
        try await lib.refresh(place)
        _ = try await lib.create(in: place, folder: "茶", name: "二", text: "也是正文\n")

        let meddler = Meddler(server: server) { ask in
            if ask.method == "PUT" {
                throw Trouble(.badServer, "服务器说：https://小陈:密码密码@nas/ 不行，Bearer abcdefghijk，用的是 ghp_abc123 和 小陈")
            }
        }
        let lib2 = try Library(home: home.url, files: files.url, device: "书房", secrets: secrets, transport: meddler)
        for _ in 0..<3 { _ = await trouble { try await lib2.refresh(place) } }
        let passesAfterFail = try await lib2.syncLog(for: place)
        #expect(passesAfterFail.count == 2)
        await lib2.stop()

        try await lib.refresh(place)
        let passes = try await lib.syncLog(for: place)
        #expect(passes.count == 3)
        #expect(passes[1].until != nil)

        let text = try await lib.syncLogText(for: place)
        #expect(text.hasPrefix("家里 的同步记录\n"))
        #expect(text.contains("收  茶/一.md\n"))
        #expect(!text.contains("正文"))
        for secretWord in ["密码密码", "abcdefghijk", "ghp_abc123", "@nas", "小陈"] {
            #expect(!text.contains(secretWord), "泄露了 \(secretWord)：\(text)")
        }

        // 30 天与 2000 趟上限
        let diaryDir = Scratch()
        let l = try Ledger(diaryDir.file("日记.sqlite"))
        defer { l.close() }
        let now = Box(Date(timeIntervalSince1970: 1_800_000_000))
        func once(_ path: String) {
            let j = Journal(l, now: { now.value })
            j.add(.sent, path)
            j.end(why: nil)
        }
        once("很久以前.md")
        now.change { $0 += 29 * 86_400 }
        once("二十九天前.md")
        now.change { $0 += 2 * 86_400 }
        once("今天.md")
        #expect(try l.passes(most: 10).map { try l.steps(in: $0.id)[0].path } == ["今天.md", "二十九天前.md"])
        for i in 0..<2_050 { once("\(i).md") }
        #expect(try l.passes(most: 9_999).count == 2_000)
    }

    /// 模拟 `服务端接口.md` 第 7 节 `/api/v1/changes` 的假服务端。
    private final class PostServer: Transport, @unchecked Sendable {
        let dav: FakeDAV
        private let lock = NSLock()
        private var changes: [(path: String, by: String)] = []
        private var waiters: [UUID: CheckedContinuation<Void, Never>] = [:]
        var life = "k3f9"
        var asked: [HTTPRequest] = []
        var seen: [HTTPRequest] = []
        var trick: (@Sendable () throws -> HTTPReply?)?
        private var hangingCount = 0

        init(_ dav: FakeDAV) { self.dav = dav }

        var hanging: Int { lock.withLock { hangingCount } }
        var lists: Int { lock.withLock { seen.count { $0.method == "PROPFIND" && $0.header("Depth") == "1" } } }

        func forget() {
            lock.withLock {
                asked.removeAll()
                seen.removeAll()
            }
        }

        func tell(_ path: String, by: String = "别人") {
            let continuations = lock.withLock { () -> [CheckedContinuation<Void, Never>] in
                changes.append((path, by))
                let all = Array(waiters.values)
                waiters.removeAll()
                return all
            }
            for c in continuations { c.resume() }
        }

        func put(_ text: String, _ path: String) {
            dav.put(text, path)
            tell("笔记/\(path)")
        }

        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            if !request.url.path.hasPrefix("/api/") {
                lock.withLock { seen.append(request) }
                let reply = try await dav.send(request)
                if 200..<300 ~= reply.status, ["PUT", "DELETE", "MOVE"].contains(request.method) {
                    let rawPath = request.url.path.removingPercentEncoding ?? request.url.path
                    if rawPath.hasPrefix("/dav/") {
                        tell(String(rawPath.dropFirst("/dav/".count)), by: request.header("Markio-Client") ?? "")
                    }
                }
                return reply
            }
            lock.withLock { asked.append(request) }
            if let trick, let reply = try trick() { return reply }
            if request.header("Authorization") == nil {
                return HTTPReply(status: 401, headers: ["www-authenticate": "Basic realm=\"Markio\""])
            }
            let comps = URLComponents(url: request.url, resolvingAgainstBaseURL: false)
            let query = Dictionary((comps?.queryItems ?? []).map { ($0.name, $0.value ?? "") }) { $1 }
            let since = query["since"] ?? ""
            let waitSec = Int(query["wait"] ?? "0") ?? 0
            let client = request.header("Markio-Client") ?? ""
            let deadline = ContinuousClock.now + .seconds(waitSec)

            while true {
                try Task.checkCancellation()
                let immediate = lock.withLock { () -> HTTPReply? in
                    let parts = since.split(separator: "-").map(String.init)
                    guard parts.count == 2, parts[0] == life, let idx = Int(parts[1]), idx <= changes.count else {
                        return page(isAll: true, paths: [])
                    }
                    let paths = Array(Set(changes.dropFirst(idx).filter { $0.by.isEmpty || $0.by != client }.map(\.path))).sorted()
                    if !paths.isEmpty || ContinuousClock.now >= deadline {
                        return page(isAll: false, paths: paths)
                    }
                    return nil
                }
                if let immediate { return immediate }

                let id = UUID()
                lock.withLock { hangingCount += 1 }
                defer { lock.withLock { hangingCount -= 1 } }
                await withTaskCancellationHandler {
                    await withCheckedContinuation { (cont: CheckedContinuation<Void, Never>) in
                        lock.withLock { waiters[id] = cont }
                    }
                } onCancel: {
                    let c = lock.withLock { waiters.removeValue(forKey: id) }
                    c?.resume()
                }
            }
        }

        private func page(isAll: Bool, paths: [String]) -> HTTPReply {
            let obj: [String: Any] = [
                "mark": "\(life)-\(changes.count)",
                "all": isAll,
                "paths": paths,
                "later": 1,
            ]
            let body = (try? JSONSerialization.data(withJSONObject: obj)) ?? Data()
            return HTTPReply(status: 200, headers: ["content-type": "application/json"], body: body)
        }
    }

    @Test func 自己的服务端一有变化马上增量取来且不会回声() async throws {
        let dav = FakeDAV()
        for at in 0..<6 { dav.put("第 \(at) 篇\n", "\(at % 3)/深/\(at).md") }
        let post = PostServer(dav)
        let home = Scratch(), files = Scratch()
        let pace = Library.Pace(
            look: .seconds(3600), sync: .seconds(3600), settle: .milliseconds(20),
            doze: .zero, whole: .seconds(3600)
        )
        let lib = try Library(home: home.url, files: files.url, device: "书房", secrets: Secrets(), transport: post, pace: pace)
        let place = try await lib.addRemote(name: "家里", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码").id
        await lib.start()
        defer { Task { await lib.stop() } }

        try await until("挂好长轮询") {
            let syncing = await lib.status(of: place).isSyncing
            let count = try await lib.docs().count
            return post.hanging == 1 && !syncing && count == 6
        }
        post.forget()
        post.put("别处改的\n", "1/深/1.md")
        try await until("增量取来") {
            let text = (try? await lib.read("1/深/1.md", in: place)).map { String(decoding: $0, as: UTF8.self) }
            let syncing = await lib.status(of: place).isSyncing
            return text == "别处改的\n" && post.hanging == 1 && !syncing
        }
        // 只重新列了变过的那一夹
        #expect(post.lists == 1)

        // 自己写的不触发回声重列
        _ = try await lib.create(in: place, folder: "2/深", name: "新", text: "书房写的\n")
        try await until("传上去") {
            let syncing = await lib.status(of: place).isSyncing
            return dav.all["2/深/新.md"] == "书房写的\n" && post.hanging == 1 && !syncing
        }
        post.forget()
        try await Task.sleep(for: .milliseconds(150))
        #expect(post.lists == 0)
        await lib.stop()
    }

    @Test func 不支持长轮询的WebDAV只问一次便退回普通轮询() async throws {
        let dav = FakeDAV()
        dav.put("初版\n", "1.md")
        let post = PostServer(dav)
        post.trick = { HTTPReply(status: 404, headers: [:]) }
        let home = Scratch(), files = Scratch()
        let pace = Library.Pace(look: .seconds(3600), sync: .milliseconds(40), settle: .milliseconds(10), whole: .seconds(3600))
        let lib = try Library(home: home.url, files: files.url, device: "书房", secrets: Secrets(), transport: post, pace: pace)
        let place = try await lib.addRemote(name: "普通DAV", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码").id
        await lib.start()
        try await until("问过一次") {
            let count = try await lib.docs().count
            return !post.asked.isEmpty && count == 1
        }
        dav.put("别处改的\n", "1.md")
        try await until("普通轮询看到") {
            let text = (try? await lib.read("1.md", in: place)).map { String(decoding: $0, as: UTF8.self) }
            return text == "别处改的\n"
        }
        try await Task.sleep(for: .milliseconds(120))
        #expect(post.asked.count == 1)
        await lib.stop()
    }
}
