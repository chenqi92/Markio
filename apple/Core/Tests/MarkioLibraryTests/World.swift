import Foundation
@testable import MarkioLibrary

struct Dice: RandomNumberGenerator {
    var state: UInt64
    init(_ seed: UInt64) {
        state = seed
        // 挨着的种子，走出来的不能只差一步。
        state = next() ^ next() &* 31
    }

    mutating func next() -> UInt64 {
        state &+= 0x9e37_79b9_7f4a_7c15
        var z = state
        z = (z ^ (z >> 30)) &* 0xbf58_476d_1ce4_e5b9
        z = (z ^ (z >> 27)) &* 0x94d0_49bb_1331_11eb
        return z ^ (z >> 31)
    }

    mutating func roll(_ range: Range<Int>) -> Int { Int.random(in: range, using: &self) }
    mutating func percent(_ n: Int) -> Bool { roll(0..<100) < n }
}

/// 几台设备轮着走：都停在请求前面时，照种子挑一台放行。线程怎么排都不影响结果，失败能原样重放。
final class Stage: @unchecked Sendable {
    private let lock = NSLock()
    private var active = 0
    private var parked: [(who: Int, go: CheckedContinuation<Void, Never>)] = []
    private let choose: @Sendable (Int) -> Int

    init(_ count: Int, choose: @escaping @Sendable (Int) -> Int) { (active, self.choose) = (count, choose) }

    func enter(_ who: Int) async {
        await withCheckedContinuation { go in
            lock.withLock { parked.append((who, go)) }
            advance()
        }
    }

    func leave() {
        lock.withLock { active -= 1 }
        advance()
    }

    private func advance() {
        let next: CheckedContinuation<Void, Never>? = lock.withLock {
            guard active > 0, parked.count == active else { return nil }
            parked.sort { $0.who < $1.who }
            return parked.remove(at: choose(parked.count)).go
        }
        next?.resume()
    }
}

/// 一台设备连着服务器的那根线。
struct Line: Transport {
    let who: Int
    let stage: Stage
    let server: any Transport
    let trace: @Sendable (HTTPRequest, String) -> Void

    func send(_ request: HTTPRequest) async throws -> HTTPReply {
        await stage.enter(who)
        do {
            let reply = try await server.send(request)
            trace(request, "\(reply.status)")
            return reply
        } catch {
            trace(request, "\(error)")
            throw error
        }
    }
}

/// 对面的服务器，模拟只需要知道这些。
protocol FakeServer: Transport {
    var all: [String: String] { get }
    var requests: [HTTPRequest] { get }
    func fail(_ plan: (@Sendable (HTTPRequest) -> Fault?)?)
    func remote(over transport: any Transport) -> any Remote
    /// 这一个是不是在列目录。
    static func isList(_ request: HTTPRequest) -> Bool
    /// 写的先攒着，最后一起推的。
    var isBatched: Bool { get }
    /// 这一个是不是在推。
    static func isPush(_ request: HTTPRequest) -> Bool
}

extension FakeServer {
    var isBatched: Bool { false }
    static func isPush(_: HTTPRequest) -> Bool { false }
}

extension FakeS3: FakeServer {}

extension FakeDAV: FakeServer {
    func remote(over transport: any Transport) -> any Remote { remote(transport, width: 1) }
    static func isList(_ request: HTTPRequest) -> Bool { request.method == "PROPFIND" }
}

/// 三台设备各写各的，网络时断时续，应用随时被关掉。
///
/// 每次写进去的字都带一个独一无二的记号，“第〔1〕段”和“第〔9〕段”只差一个字。没有被人亲手删掉的，最后必须还在。
final class World: @unchecked Sendable {
    static let names = ["茶.md", "读书/水经注.md", "网络/旁路由.md", "日记/12-22.md", "图/草图.bin", "清单.md", "读书/a & b # 100% c.md", "Cafe\u{301}.md"]

    struct Device {
        let name: String
        /// 装成 Mac 的磁盘，不分大小写。
        let isBlind: Bool
        let disk = Scratch()
        let books = Scratch()
        var folder: Folder { Folder(disk.url, actsBlind: isBlind) }
    }

    struct Failure: Error, CustomStringConvertible { var description: String }

    private(set) var dice: Dice
    private let clock: Box<Date>
    let server: any FakeServer
    let devices: [Device]
    /// 真的有字没推、也真的没去推的有几趟；好好地收了尾关掉的有几次；动过文件以后被一下子杀掉的又有几次。
    private let held = Box(0), cuts = Box(0), deaths = Box(0)
    var counts: (holds: Int, cuts: Int, deaths: Int) { (held.value, cuts.value, deaths.value) }
    /// 说好只收的那一趟却推了。
    private let broken = Box([String]())
    /// 写过、没被人删掉的记号。
    private(set) var alive: Set<Int> = []
    private var count = 0
    private(set) var log: [String] = []
    /// 同步记录偶尔会坏掉、从头再来。挡不住同时写的服务器上，丢了记录就看不出谁盖了谁，不测这个。
    let losesBooks: Bool

    init(_ seed: UInt64, losesBooks: Bool = false, isMixed: Bool = false, _ server: (@escaping @Sendable () -> Date) -> any FakeServer) {
        devices = ["手机", "电脑", "平板"].enumerated().map { Device(name: $1, isBlind: isMixed && $0 > 0) }
        let clock = Box(Date(timeIntervalSince1970: (Date.now.timeIntervalSince1970 + 100).rounded()))
        (dice, self.clock, self.server, self.losesBooks) = (Dice(seed), clock, server { clock.value }, losesBooks)
    }

    // MARK: 追一个记号

    /// 只为查错：盯着这个记号在哪几个地方的哪几篇里，变了就记一笔。
    private static let watched = ProcessInfo.processInfo.environment["MARKIO_TOKEN"].flatMap { Int($0) }
    private var spots: [String] = []

    private func watch(_ what: String) {
        guard let token = Self.watched else { return }
        let mark = "〔\(token)〕"
        var now = server.all.filter { $0.value.contains(mark) }.keys.map { "对面:\($0)" }
        for device in devices { now += device.disk.all().filter { $0.value.contains(mark) }.keys.map { "\(device.name):\($0)" } }
        if Set(now) != Set(spots) {
            log.append("    ★\(token) \(what)：\(now.sorted())")
            for path in Set((now + spots).map { String($0.drop { $0 != ":" }.dropFirst()) }) {
                let texts = [("对面", server.all[path])] + devices.map { ($0.name, $0.disk.all()[path]) }
                log += texts.map { "      \($0) \(path) \(($1 ?? "没有").debugDescription)" }
            }
            spots = now
        }
    }

    private func trace(_ who: Int, _ request: HTTPRequest, _ result: String) {
        guard Self.watched != nil else { return }
        let path = request.url.path(percentEncoded: false), goal = request.headers["Destination"].flatMap { URL(string: $0)?.lastPathComponent } ?? ""
        log.append("    \(devices[who].name) \(request.method) \(path) \(goal) \(result) \(request.body.map { Self.tokens(String(decoding: $0, as: UTF8.self)).sorted() } ?? [])")
        watch("\(devices[who].name) \(request.method) \(path)")
    }

    // MARK: 人在改

    private func token() -> String {
        count += 1
        alive.insert(count)
        return "〔\(count)〕"
    }

    static func tokens(_ text: String) -> Set<Int> { Set(text.matches(of: /〔(\d+)〕/).compactMap { Int($0.1) }) }

    private func write(_ text: String, _ path: String, over old: String, _ who: Int) {
        // 重复的两句，两个人各删一句，就是真的都删了，所以少一处就算删过。
        alive.subtract(Self.tokens(old).filter { text.ranges(of: "〔\($0)〕").count < old.ranges(of: "〔\($0)〕").count })
        do { _ = try devices[who].folder.overwrite(Data(text.utf8), at: path) } catch { log.append("写不进 \(path)：\(error)") }
    }

    /// 随手改点什么。
    func edit(_ who: Int) {
        clock.change { $0 += Double(dice.roll(1..<5_000)) / 1_000 }
        let files = devices[who].disk.all(), wanted = Self.names[dice.roll(0..<Self.names.count)], roll = dice.roll(0..<100)
        // 磁盘上可能是另一种拼法。
        let name = files.keys.first { $0 == wanted } ?? wanted
        guard let old = files[name] else {
            let sorted = files.keys.sorted()
            if roll < 30, !sorted.isEmpty {
                let from = sorted[dice.roll(0..<sorted.count)]
                log.append("\(devices[who].name)：改名 \(from) → \(name)")
                try? devices[who].folder.move(from, to: name)
                return
            }
            var text = "# 标题\n"
            for _ in 0..<dice.roll(1..<6) { text += "\n第\(token())段\n" }
            if name.hasSuffix(".bin") { text += "\0" }
            log.append("\(devices[who].name)：新建 \(name) \(Self.tokens(text).sorted())")
            return write(text, name, over: "", who)
        }
        if roll < 7 {
            log.append("\(devices[who].name)：删除 \(name) \(Self.tokens(old).sorted())")
            alive.subtract(Self.tokens(old))
            try? devices[who].folder.trash(name)
            return
        }
        var lines = old.components(separatedBy: "\n")
        let at = dice.roll(0..<lines.count)
        let what: String
        switch roll {
        case ..<55:
            lines.insert("第\(token())段", at: at)
            what = "加一行"
        case ..<70:
            lines[at] = "第\(token())段"
            what = "换一行"
        case ..<82 where !lines[at].isEmpty:
            lines[at] += "，又\(token())"
            what = "接着写"
        case ..<92:
            lines.remove(at: at)
            what = "删一行"
        default:
            lines.append("末尾\(token())")
            what = "加在最后"
        }
        let text = lines.joined(separator: "\n")
        log.append("\(devices[who].name)：\(name) 第 \(at) 行\(what) +\(Self.tokens(text).subtracting(Self.tokens(old)).sorted()) -\(Self.tokens(old).subtracting(Self.tokens(text)).sorted())")
        write(text, name, over: old, who)
    }

    // MARK: 同步

    private func engine(_ who: Int, _ transport: any Transport) throws -> Engine {
        let ledger = try Ledger(devices[who].books.file("同步.sqlite"))
        return Engine(folder: devices[who].folder, remote: server.remote(over: transport), ledger: ledger, device: devices[who].name, width: 1, now: { [clock] in clock.value }, rest: { _ in })
    }

    private func breakNetwork(_ percent: Int) {
        let dice = Box(Dice(self.dice.next()))
        server.fail { [server] request in
            dice.change { dice in
                guard dice.percent(percent) else { return nil }
                switch (type(of: server).isList(request) ? "LIST" : request.method, dice.roll(0..<6)) {
                case ("LIST", 0): return .halfList
                case ("LIST", 1): return .emptyList
                case ("LIST", 2): return .login
                case ("GET", 0): return .login
                case ("PUT", 0), ("PUT", 1): return .cut
                case (_, 3): return .status(500)
                case (_, 4): return .lost
                default: return .replyLost
                }
            }
        }
    }

    /// 几台设备同时同步，有的半路被关掉，有的同步到一半人又在改。
    private func syncSome() async throws {
        let going = devices.indices.filter { _ in dice.percent(66) }
        if going.isEmpty { return }
        var limits = [Int](), holding = [Bool](), falls = [(isDead: Bool, isAfter: Bool)]()
        for who in going {
            // Git 一趟也就几个请求，数到几十就碰不上了。
            limits.append(dice.percent(server.isBatched ? 50 : 33) ? dice.roll(server.isBatched ? 1..<7 : 1..<40) : .max)
            holding.append(server.isBatched && dice.percent(40))
            falls.append(server.isBatched && limits.last != .max && dice.percent(60) ? (true, dice.percent(50)) : (false, false))
            let isLost = losesBooks && dice.percent(5)
            if isLost { Database.delete(devices[who].books.file("同步.sqlite")) }
            log.append("\(devices[who].name)：\(isLost ? "记录坏了，从头" : "")\(holding.last == true ? "只收不推" : "同步")\(limits.last == .max ? "" : falls.last?.isDead == true ? "，会被杀掉" : "，会被关掉")")
        }
        let stage = Stage(going.count) { [self] count in
            watch("在本地")
            if dice.percent(3) { edit(dice.roll(0..<devices.count)) }
            return dice.roll(0..<count)
        }
        try await withThrowingTaskGroup(of: Void.self) { group in
            for (at, who) in going.enumerated() {
                let isHolding = holding[at], fall = falls[at], books = devices[who].books.file("同步.sqlite"), here = devices[who].disk.all()
                let frozen = Box<Frozen?>(nil), pushed = Box(false), hasMoved = Box(false)
                // 排到了再看是不是到点了：杀掉的那一刻，别人都停着。
                let doomed = Doomed(server: server, left: Box(limits[at]), isAfter: fall.isAfter) { [devices] in
                    guard fall.isDead else { return }
                    frozen.change { $0 = Frozen(books) }
                    hasMoved.change { $0 = devices[who].disk.all() != here }
                }
                let engine = try engine(who, Line(who: who, stage: stage, server: doomed) { [self] request, result in
                    if type(of: server).isPush(request) { pushed.change { $0 = true } }
                    trace(who, request, result)
                })
                group.addTask { [held, cuts, deaths, broken] in
                    defer {
                        engine.ledger.close()
                        if let frozen = frozen.value { frozen.thaw() }
                        stage.leave()
                    }
                    // 走到这里就算“开始了”，第一个请求之前的活儿也要排队。
                    do {
                        // 只看真的有字先放着的那几趟：掷出来是只收，不等于引擎真的照做了。
                        if try await engine.run(isHolding: isHolding).isWaiting, isHolding { held.change { $0 += 1 } }
                    } catch is CancellationError {
                        if frozen.value == nil { cuts.change { $0 += 1 } } else if hasMoved.value { deaths.change { $0 += 1 } }
                    } catch {}
                    if isHolding, pushed.value { broken.change { $0.append(engine.device) } }
                }
            }
            try await group.waitForAll()
        }
        if let first = broken.value.first { throw Failure(description: "\(first)说好只收，却推了") }
    }

    /// 网络好了，也没人再改，轮流同步到没事可做。
    private func calm() async throws {
        server.fail(nil)
        log.append("—— 网络好了 ——")
        for round in 0..<40 {
            var isQuiet = true
            for who in devices.indices {
                clock.change { $0 += 61 }
                let engine = try engine(who, server)
                defer { engine.ledger.close() }
                let before = server.requests.count, old = round > 35 ? server.all : [:]
                var report = try await engine.run()
                // 对面有两个只差大小写的，不分大小写的那台放不下，说出来就好。
                if devices[who].isBlind { for (path, why) in report.troubles where hasTwin(path) && why.contains("只差大小写") { report.troubles[path] = nil } }
                // 停不下来的，把最后一轮在忙什么记下来。
                if round > 35 { log += server.all.filter { old[$0.key] != $0.value }.map { "    \(devices[who].name) 写了 \($0.key)：\($0.value.debugDescription)" } }
                if round == 39 {
                    log += server.requests.dropFirst(before).map { "    \(devices[who].name) \($0.method) \($0.url.path(percentEncoded: false))" }
                    log.append("    \(devices[who].name) \(report)")
                }
                watch("\(devices[who].name) 同步完")
                try engine.approve(report.held)
                if !report.pulled.isEmpty || !report.held.isEmpty || !report.clashes.isEmpty {
                    log.append("\(devices[who].name)：取回 \(report.pulled.sorted()) 副本 \(report.clashes) 等确认 \(report.held)")
                }
                if let stopped = report.stopped { throw Failure(description: "网络正常时停了：\(stopped.message)") }
                if round > 25, !report.troubles.isEmpty { throw Failure(description: "有文件一直同步不了：\(report.troubles)") }
                if report.didWork || !report.held.isEmpty || !report.troubles.isEmpty { isQuiet = false }
            }
            if isQuiet { return }
        }
        throw Failure(description: "同步停不下来")
    }

    private func hasTwin(_ path: String) -> Bool { server.all.keys.contains { $0 != path && $0.uppercased() == path.uppercased() } }

    private func check() throws {
        let there = server.all
        for device in devices where device.disk.all() != there {
            let here = device.disk.all()
            // 文件夹的大小写跟着这台磁盘上先有的那个走。
            func find(_ path: String, _ all: [String: String]) -> String? {
                all[path] ?? (device.isBlind ? all.first { $0.key.uppercased() == path.uppercased() && Paths.name($0.key) == Paths.name(path) }?.value : nil)
            }
            let odd = Set(here.keys).union(there.keys).filter { !(device.isBlind && hasTwin($0)) && find($0, here) != find($0, there) }.sorted()
            if !odd.isEmpty { throw Failure(description: "\(device.name)和对面不一样：\(odd)") }
        }
        let lost = alive.subtracting(there.values.reduce(into: Set()) { $0.formUnion(Self.tokens($1)) })
        if !lost.isEmpty { throw Failure(description: "丢了 \(lost.sorted())") }
        // 记录没丢过的，同一句不能写成两句。
        guard server.isBatched, !losesBooks else { return }
        for (path, text) in there {
            let twice = Self.tokens(text).filter { text.ranges(of: "〔\($0)〕").count > 1 }
            if !twice.isEmpty { throw Failure(description: "\(path) 里写了两遍 \(twice.sorted())") }
        }
    }

    func play(_ days: Int = 30) async throws {
        for _ in 0..<days {
            for _ in 0..<dice.roll(0..<4) { edit(dice.roll(0..<devices.count)) }
            watch("人改的")
            if dice.percent(50) { breakNetwork(20) } else { server.fail(nil) }
            try await syncSome()
        }
        try await calm()
        try check()
    }
}
