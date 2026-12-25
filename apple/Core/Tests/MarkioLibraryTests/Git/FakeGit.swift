import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
@testable import MarkioLibrary
import Testing
#if canImport(Glibc)
import Glibc
#endif

/// 几端共用的假服务（`sync/fake`），里面是真的 `git http-backend`。只听 127.0.0.1，这次测试自己开、自己关。
///
/// 程序由 `MARKIO_FAKE` 给，没给的测试写明跳过。
enum FakeHost {
    static let missing: Comment = "没有给 MARKIO_FAKE（sync/fake 编出来的程序），跳过"

    static let program: String? = {
        #if os(macOS) || os(Linux)
        ProcessInfo.processInfo.environment["MARKIO_FAKE"].flatMap { FileManager.default.isExecutableFile(atPath: $0) ? $0 : nil }
        #else
        nil
        #endif
    }()

    static var isHere: Bool { program != nil }

    #if os(macOS) || os(Linux)
    /// 子进程用系统自己的库，不用测试带来的那一套。
    static let environment: [String: String] = ProcessInfo.processInfo.environment.filter { $0.key != "LD_LIBRARY_PATH" && !$0.key.hasPrefix("GIT_") }

    private static let host: (at: String, root: URL) = {
        let root = Scratch.base.appending(path: "markio-fake-\(UUID().uuidString)")
        try! FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let (process, output) = (Process(), Pipe())
        process.executableURL = URL(filePath: "/bin/sh")
        // 跑测试的一没，它跟着停，自己的东西也收走。
        process.arguments = [
            "-c",
            "\"$0\" -at 127.0.0.1:0 -root \"$1\" 2>/dev/null & p=$!; while ( [ -e /proc/$2/status ] && grep -q \"^State:.[^ZX]\" /proc/$2/status 2>/dev/null ) || ( [ ! -e /proc ] && kill -0 \"$2\" 2>/dev/null ); do sleep 1; done; kill $p 2>/dev/null; wait $p 2>/dev/null; rm -rf \"$1\"",
            program!, root.path, "\(getpid())",
        ]
        // 输出都不能跟着测试的走，不然外面等着读完的人一直等不到头。
        (process.environment, process.standardInput, process.standardOutput, process.standardError) = (environment, FileHandle.nullDevice, output, FileHandle.nullDevice)
        try! process.run()
        var line = Data()
        while !line.contains(10) { line.append(output.fileHandleForReading.availableData) }
        let first = try! JSONSerialization.jsonObject(with: line) as! [String: Any]
        return (first["at"] as! String, root)
    }()

    static var at: String { host.at }
    static var root: URL { host.root }

    /// 不占着并发用的那几个线程等：回应由系统自己的队列送来。
    static func post(_ address: String, _ body: Data = Data()) -> Data {
        var request = URLRequest(url: URL(string: address)!)
        (request.httpMethod, request.httpBody) = ("POST", body)
        let (done, answer) = (DispatchSemaphore(value: 0), Box(Data()))
        URLSession.shared.dataTask(with: request) { data, _, _ in
            answer.change { $0 = data ?? Data() }
            done.signal()
        }.resume()
        done.wait()
        return answer.value
    }
    #endif
}

/// 对着真的 git 的几组。一次只跑一条：每一步都要起几个进程，几十条一起上，别的测试会等到超时。
@Suite(.serialized, .enabled(if: FakeHost.isHere, FakeHost.missing)) enum RealGit {}

/// 对着假的 OneDrive、Dropbox（`sync/fake`）的几组。
@Suite(.serialized, .enabled(if: FakeHost.isHere, FakeHost.missing)) enum RealCloud {}

/// 没写明的时候，仓库用哪种散列。
enum GitFormats { @TaskLocal static var now = "sha1" }

/// 每一条走两遍，两种散列的仓库各一遍。
struct BothFormats: TestTrait, SuiteTrait, TestScoping {
    var isRecursive: Bool { true }

    func provideScope(for test: Test, testCase: Test.Case?, performing function: @Sendable () async throws -> Void) async throws {
        for format in ["sha1", "sha256"] {
            try await GitFormats.$now.withValue(format) {
                do { try await function() } catch {
                    Issue.record("\(format)：\(error)")
                    throw error
                }
            }
        }
    }
}

extension Trait where Self == BothFormats { static var bothFormats: Self { Self() } }

#if os(macOS) || os(Linux)
/// 一个新的仓库，对面是真的 git。里面有什么，直接去它的文件夹里用 git 看。
final class FakeGit: FakeServer, @unchecked Sendable {
    static let token = "T1"

    let format: String
    let address: String
    let repo: URL
    private let room: String
    private let web: Web
    private let lock = NSRecursiveLock()
    private var seen: [HTTPRequest] = []
    private var plan: (@Sendable (HTTPRequest) -> Fault?)?
    private var last: (head: String, all: [String: String])?
    /// 换一个文件夹、换一条分支。
    private let change: @Sendable (Place.Git) -> Place.Git
    private let time: (@Sendable () -> Date)?

    /// `patience` 是等回音等多久：对面不吭声就断开的时候，Linux 上的网络层要等到点才说。
    init(_ format: String = GitFormats.now, patience: TimeInterval = 60, now: (@Sendable () -> Date)? = nil, as change: @escaping @Sendable (Place.Git) -> Place.Git = { $0 }) {
        let made = try! JSONSerialization.jsonObject(with: Self.post("\(FakeHost.at)/new?kind=git&format=\(format)")) as! [String: Any]
        (self.format, self.change, time, room) = (format, change, now, made["at"] as! String)
        address = "\(room)/notes.git"
        web = Web(timeout: patience)
        repo = FakeHost.root.appending(path: made["name"] as! String).appending(path: "notes.git")
    }

    deinit { web.close() }

    /// 不占着并发用的那几个线程等：回应由系统自己的队列送来。
    private static func post(_ address: String, _ body: Data = Data()) -> Data {
        var request = URLRequest(url: URL(string: address)!)
        (request.httpMethod, request.httpBody) = ("POST", body)
        let (done, answer) = (DispatchSemaphore(value: 0), Box(Data()))
        URLSession.shared.dataTask(with: request) { data, _, _ in
            answer.change { $0 = data ?? Data() }
            done.signal()
        }.resume()
        done.wait()
        return answer.value
    }

    var origin: Place.Git { change(Place.Git(address, branch: "main", user: "chen")) }
    var isBatched: Bool { true }

    func fail(_ plan: (@Sendable (HTTPRequest) -> Fault?)?) { lock.withLock { self.plan = plan } }
    var requests: [HTTPRequest] { lock.withLock { seen } }
    func forgetRequests() { lock.withLock { seen = [] } }

    func remote(over transport: any Transport) -> any Remote { link(over: transport) }
    func link(over transport: (any Transport)? = nil, largest: Int = GitRemote.largest) -> GitRemote {
        GitRemote(origin, Key(Self.token, SignIn(transport: transport ?? self)), transport ?? self, largest: largest, now: time ?? { .now })
    }

    // MARK: 看请求

    static func said(_ request: HTTPRequest) -> String { request.body.map { String(decoding: $0.prefix(4_000), as: UTF8.self) } ?? "" }
    static func isPush(_ request: HTTPRequest) -> Bool { request.method == "POST" && request.url.path().hasSuffix("/git-receive-pack") }
    static func isRefs(_ request: HTTPRequest) -> Bool { !isPush(request) && said(request).contains("command=ls-refs") }
    static func isFetch(_ request: HTTPRequest) -> Bool { !isPush(request) && said(request).contains("command=fetch") }
    /// 问分支、问目录的。单独要几个文件的不算。
    static func isList(_ request: HTTPRequest) -> Bool { isRefs(request) || isFetch(request) && request.body?.range(of: Data("deepen 1".utf8)) != nil }
    static func isBlobs(_ request: HTTPRequest) -> Bool { isFetch(request) && !isList(request) }
    /// 推之前打的那一次招呼。
    static func isGreeting(_ request: HTTPRequest) -> Bool { request.method == "GET" && request.url.query()?.contains("git-receive-pack") == true }

    var pushes: Int { requests.count(where: Self.isPush) }
    var blobs: Int { requests.count(where: Self.isBlobs) }

    // MARK: 接请求

    func send(_ request: HTTPRequest) async throws -> HTTPReply { try await answer(request, nil) }
    func pour(_ request: HTTPRequest, _ take: @escaping @Sendable (Data) throws -> Void) async throws -> HTTPReply { try await answer(request, take) }

    private func answer(_ request: HTTPRequest, _ take: (@Sendable (Data) throws -> Void)?) async throws -> HTTPReply {
        let plan = lock.withLock { () -> (@Sendable (HTTPRequest) -> Fault?)? in
            seen.append(request)
            return self.plan
        }
        // 做的事里也许要跑 git，不能拿着锁。
        let fault = plan?(request)
        guard fault != nil || take == nil else { return try await web.pour(request, take!) }
        func give(_ reply: HTTPReply) throws -> HTTPReply {
            guard let take, reply.isDone else { return reply }
            var reply = reply
            try take(reply.body)
            reply.body = Data()
            return reply
        }
        switch fault {
        case nil: return try await web.send(request)
        case .lost: throw Trouble(.offline, "断了")
        case .replyLost:
            _ = try await web.send(request)
            throw Trouble(.offline, "断了")
        case .login: return try give(HTTPReply(status: 200, headers: ["content-type": "text/html"], body: Data("<html><body>请登录</body></html>".utf8)))
        case .cut:
            var half = request
            half.body = request.body.map { Data($0.prefix($0.count / 2)) }
            _ = try await web.send(half)
            throw Trouble(.offline, "断了")
        case .halfList:
            var whole = try await web.send(request)
            whole.body = Data(whole.body.prefix(whole.body.count / 2))
            return try give(whole)
        case .emptyList: return try give(HTTPReply(status: 200, headers: [:], body: Data("0000".utf8)))
        case let .status(code): return HTTPReply(status: code, headers: [:])
        case let .slow(seconds, code): return HTTPReply(status: code, headers: ["retry-after": "\(seconds)"])
        }
    }

    /// 让真的服务出一次岔子，写法见 `sync/fake/README.md`。
    func breaks(_ fault: [String: Any]) { _ = Self.post("\(room)/fault", try! JSONSerialization.data(withJSONObject: fault)) }

    // MARK: 用真的 git 看、改

    struct Odd: Error, CustomStringConvertible { var description: String }

    /// 在仓库里跑一句 git，拿它的输出。
    @discardableResult
    func raw(_ words: [String], input: Data = Data()) throws -> Data {
        let (process, feed, output, errors) = (Process(), Pipe(), Pipe(), Pipe())
        process.executableURL = URL(filePath: "/usr/bin/git")
        process.arguments = ["-C", repo.path, "-c", "core.quotePath=false"] + words
        process.environment = FakeHost.environment.merging([
            "GIT_AUTHOR_NAME": "别人", "GIT_AUTHOR_EMAIL": "other@example.com", "GIT_COMMITTER_NAME": "别人", "GIT_COMMITTER_EMAIL": "other@example.com", "GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": "/dev/null",
        ]) { $1 }
        (process.standardInput, process.standardOutput, process.standardError) = (feed, output, errors)
        let ended = DispatchSemaphore(value: 0)
        process.terminationHandler = { _ in ended.signal() }
        try process.run()
        let writing = Thread {
            try? feed.fileHandleForWriting.write(contentsOf: input)
            try? feed.fileHandleForWriting.close()
        }
        writing.start()
        let out = output.fileHandleForReading.readDataToEndOfFile(), why = errors.fileHandleForReading.readDataToEndOfFile()
        ended.wait()
        guard process.terminationStatus == 0 else { throw Odd(description: "git \(words.joined(separator: " "))：\(String(decoding: why, as: UTF8.self))") }
        return out
    }

    @discardableResult
    func git(_ words: String...) throws -> String { String(decoding: try raw(words), as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines) }

    func head(_ branch: String = "main") -> String? {
        if let text = try? String(contentsOf: repo.appending(path: "refs/heads/\(branch)"), encoding: .utf8) { return text.trimmingCharacters(in: .whitespacesAndNewlines) }
        let text = (try? git("for-each-ref", "--format=%(objectname)", "refs/heads/\(branch)")) ?? ""
        return text.isEmpty ? nil : text
    }

    /// 这条分支上一共几个提交。
    func count(_ branch: String = "main") -> Int { head(branch) == nil ? 0 : (try? git("rev-list", "--count", branch)).flatMap(Int.init) ?? -1 }

    /// 每一项的模式和编号，照原样的名字放。
    func tree(_ branch: String = "main") -> [Exact: (mode: String, id: String)] {
        guard head(branch) != nil, let out = try? raw(["ls-tree", "-r", "-z", branch]) else { return [:] }
        return Dictionary(uniqueKeysWithValues: out.split(separator: 0).map { line in
            let end = line.firstIndex(of: 9)!, words = String(decoding: line[..<end], as: UTF8.self).split(separator: " ")
            return (Exact(String(decoding: line[line.index(after: end)...], as: UTF8.self)), (String(words[0]), String(words[2])))
        })
    }

    var names: [String] { tree().keys.map(\.text).sorted() }

    var all: [String: String] {
        let (branch, folder) = (origin.branch, origin.folder)
        guard let head = head(branch) else { return [:] }
        if let last = lock.withLock({ last }), last.head == head { return last.all }
        let files = tree(branch).filter { $0.value.mode.hasPrefix("100") && (folder.isEmpty || $0.key.text.hasPrefix(folder + "/")) }
        let out = try! raw(["cat-file", "--batch"], input: Data(files.map { $0.value.id + "\n" }.joined().utf8))
        var (all, at) = ([String: String](), out.startIndex)
        for path in files.keys {
            let end = out[at...].firstIndex(of: 10)!, size = Int(String(decoding: out[at..<end], as: UTF8.self).split(separator: " ")[2])!
            let name = folder.isEmpty ? path.text : String(path.text.dropFirst(folder.count + 1))
            if !Skipped.hides(path: name) { all[name] = all[name] == nil ? String(decoding: out[(end + 1)..<(end + 1 + size)], as: UTF8.self) : "两个名字看起来一样" }
            at = end + 1 + size + 1
        }
        lock.withLock { last = (head, all) }
        return all
    }

    /// 别人推的一处改动。
    struct Edit {
        var path: String
        var data: Data?
        var mode = GitEntry.plain
    }

    /// 别人在别处推了一个提交：放上几个、拿掉几个，空值是拿掉。
    @discardableResult
    func commit(_ files: [String: String?], on branch: String = "main") -> String { commit(files.sorted { $0.key < $1.key }.map { Edit(path: $0.key, data: $0.value.map { Data($0.utf8) }) }, on: branch) }

    @discardableResult
    func commit(_ files: [Edit], on branch: String = "main") -> String {
        let said = "别人改的"
        var feed = Data("commit refs/heads/\(branch)\ncommitter 别人 <other@example.com> \(Int(Date.now.timeIntervalSince1970)) +0800\ndata \(said.utf8.count)\n\(said)\n".utf8)
        if let old = head(branch) { feed += Data("from \(old)\n".utf8) }
        for file in files {
            guard let data = file.data else { feed += Data("D \(file.path)\n".utf8); continue }
            if file.mode == GitEntry.module { feed += Data("M 160000 \(String(decoding: data, as: UTF8.self)) \(file.path)\n".utf8) } else {
                feed += Data("M \(file.mode) inline \(file.path)\ndata \(data.count)\n".utf8) + data + Data("\n".utf8)
            }
        }
        try! raw(["fast-import", "--quiet", "--date-format=raw"], input: feed)
        return head(branch)!
    }

    /// 仓库是不是完好的，真的 git 说了算。
    func check(_ at: SourceLocation = #_sourceLocation) { #expect(throws: Never.self, sourceLocation: at) { try git("fsck", "--strict", "--no-dangling") } }

    /// 推之前要跑的一段，拒收用。
    func hook(_ name: String, _ script: String?) throws {
        let file = repo.appending(path: "hooks/\(name)")
        try? FileManager.default.removeItem(at: file)
        guard let script else { return }
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data("#!/bin/sh\n\(script)\n".utf8).write(to: file)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: file.path)
    }
}

/// 两台都有同样的五篇，对面也是。
func five(_ format: String = GitFormats.now, patience: TimeInterval = 60) async throws -> (server: FakeGit, one: Rig, two: Rig) {
    let server = FakeGit(format, patience: patience), one = Rig(server), two = Rig(server, name: "手机")
    try one.put(Dictionary(uniqueKeysWithValues: (0..<5).map { ("\($0).md", words($0 * 10..<$0 * 10 + 7)) }))
    try await one.fine()
    try await two.fine()
    server.forgetRequests()
    return (server, one, two)
}

func same(_ server: FakeGit, _ devices: Rig..., at: SourceLocation = #_sourceLocation) {
    for device in devices { #expect(device.disk.all() == server.all, sourceLocation: at) }
    server.check(at)
}
#endif

/// 中间插一手的那根线。
struct Meddler: Transport {
    let server: any Transport
    var before: @Sendable (HTTPRequest) async throws -> Void = { _ in }
    var change: @Sendable (HTTPRequest, HTTPReply) throws -> HTTPReply = { $1 }

    func send(_ request: HTTPRequest) async throws -> HTTPReply {
        try await before(request)
        return try change(request, try await server.send(request))
    }
}

/// 只在头一回是真，之后都是假。
func once() -> @Sendable () -> Bool {
    let isDone = Box(false)
    return { isDone.change { defer { $0 = true }; return !$0 } }
}

/// 压不下去多少的一段。都是看得见的字：乱七八糟的字节当成文字来比，慢得没法看。
func noise(_ size: Int, _ seed: UInt64 = 1) -> Data {
    let signs = Array("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/".utf8)
    var dice = Dice(seed), out = [UInt8]()
    out.reserveCapacity(size + 8)
    while out.count < size {
        let roll = dice.next()
        for turn in 0..<8 { out.append(signs[Int(roll >> (turn * 6) & 63)]) }
    }
    return Data(out.prefix(size))
}

/// 没有麻烦的一趟。
func fine(_ report: Engine.Report, _ at: SourceLocation = #_sourceLocation) {
    #expect(report.stopped == nil && report.refused == nil && report.troubles.isEmpty && report.held.isEmpty,
            "\(report.stopped?.message ?? "")\(report.refused ?? "")\(report.troubles)\(report.held)", sourceLocation: at)
}

extension Rig {
    @discardableResult
    func fine(_ remote: (any Remote)? = nil, over transport: (any Transport)? = nil, _ at: SourceLocation = #_sourceLocation) async throws -> Engine.Report {
        let report = try await sync(remote, over: transport)
        MarkioLibraryTests.fine(report, at)
        return report
    }

    func ledger() throws -> Ledger { try Ledger(books.file("同步.sqlite")) }
}
