import Foundation
@testable import MarkioLibrary
import Testing

#if os(Linux)
/// 两台设备，仓库里写明不要一个文件夹、有一种文件要放进大文件。文件在里外挪来挪去、边挪边改、抄几份、删掉，网也时断时续：
/// 没有被人亲手删掉的话，一句都不能没了；进过仓库的，也不能从仓库里没了。
///
/// 放过的只有两样，都是在应用外面做的：挪走以后老地方又写了别的，和抄一份、盖掉原来的分不清；不是 Markdown 的换了名字又改了内容，
/// 没有字可以比。应用里挪的都记着，一样都不放过，除非挪到了根本推不上去的地方。
///
/// 种子和 `SimulationTests` 一样给。
extension RealGit { @Suite struct GitWanderTests {
    private static let names = ["一.md", "二.md", "读书/一.md", "读书/二.md", "草稿/一.md", "草稿/二.md", "草稿/深/一.md", "大/图.psd", "图.psd", "图.png"]

    @Test func 挪来挪去一句也不丢() async {
        let from = SimulationTests.from * 2, seeds = from..<from + UInt64(SimulationTests.seeds.count * 2), deaths = Box(0)
        for seed in seeds {
            let log = Box([String]())
            do { try await wander(Dice(seed + 77), log, deaths) } catch {
                Issue.record("种子 \(seed)：\(error)")
                if SimulationTests.environment["MARKIO_LOG"] != nil { print(log.value.joined(separator: "\n")) }
            }
        }
        #expect(deaths.value > 0, "一次都没有被杀掉：没测到")
    }

    private static func isLarge(_ path: String) -> Bool { path.hasPrefix("大/") }
    private static func isOut(_ path: String) -> Bool { path.hasPrefix("草稿/") || isLarge(path) }
    private static func shape(_ all: [String: String]) -> String { all.sorted { $0.key < $1.key }.map { "\($0.key)=\(World.tokens($0.value).sorted())" }.joined(separator: " ") }

    private struct Move: Hashable { var who: String, path: String }

    /// 照应用里挪一篇那样记，里面指到外面的链接跟着改。返回它是从哪里挪起的，仓库里没有过的是空的。
    private func shift(_ device: Rig, _ from: String, _ to: String) throws -> String? {
        let ledger = try device.ledger(), link = { (path: String) in "](" + String(repeating: "../", count: path.split(separator: "/").count - 1) + "底.md)" }
        defer { ledger.close() }
        try ledger.allow([from])
        try device.folder.move(from, to: to)
        try ledger.move([(from, to)])
        if let text = device.disk.text(to), text.contains(link(from)), link(from) != link(to) { try device.put([to: text.replacing(link(from), with: link(to))]) }
        return try ledger.moves().first { $0.value == to }?.key
    }

    private func wander(_ start: Dice, _ log: Box<[String]>, _ deaths: Box<Int>) async throws {
        var dice = start
        let server = FakeGit(), devices = [Rig(server), Rig(server, name: "手机")]
        server.commit([".gitignore": "草稿/\n", ".gitattributes": "大/*.psd filter=lfs\n", "底.md": "一直在\n"])
        var (alive, pushed, count) = (Set<Int>(), Set<Int>(), 0)
        // 在应用外面挪走以后老地方又写了别的：仓库里那一处换成新的，是人自己盖掉的。
        var (moved, covered) = (Set<Move>(), Set<Int>())
        // 在应用外面挪到不推的地方、又换了名字、又改了内容，还看不到字，三样一起就认不出来了，照删除算。
        var renamed = Set<Move>()
        func say(_ text: String) { log.change { $0.append(text) } }
        /// 没有哪里记着的一次挪动：换了名字、又看不到字的，再改了内容就认不出来了。
        func blur(_ last: Move, _ own: Move, _ text: String?) {
            if renamed.remove(last) != nil || Paths.name(last.path) != Paths.name(own.path) && !(Paths.isDoc(last.path) && Paths.isDoc(own.path)) { renamed.insert(own) }
            if Self.isOut(own.path), renamed.contains(own), server.all[last.path] != text { covered.formUnion(World.tokens(text ?? "")) }
        }
        func whole(_ when: String) throws {
            let there = server.all.values.reduce(into: Set<Int>()) { $0.formUnion(World.tokens($1)) }
            pushed.formUnion(there)
            let here = devices.flatMap { $0.disk.all().values }.reduce(into: Set<Int>()) { $0.formUnion(World.tokens($1)) }
            let lost = alive.subtracting(here).subtracting(there)
            if !lost.isEmpty { throw World.Failure(description: "\(when)丢了 \(lost.sorted())") }
            // 只看哪里还有一份是不够的：挪走的那台自己总还有，别的设备上却没了。
            let gone = pushed.intersection(alive).subtracting(covered).subtracting(there)
            if !gone.isEmpty { throw World.Failure(description: "\(when)仓库里没了 \(gone.sorted())") }
        }
        for device in devices { try await device.fine() }
        for step in 0..<40 {
            let device = devices[dice.roll(0..<2)]
            var here = device.disk.all()
            here["底.md"] = nil
            let name = Self.names[dice.roll(0..<Self.names.count)], roll = dice.roll(0..<100), own = Move(who: device.name, path: name)
            let from = here.isEmpty ? nil : here.keys.sorted()[dice.roll(0..<here.count)]
            func cover() { if moved.remove(own) != nil { covered.formUnion(World.tokens(server.all[name] ?? "")) } }
            if roll < 35 {
                count += 1
                alive.insert(count)
                say("\(device.name)：写 \(name) 〔\(count)〕")
                cover()
                if Self.isOut(name), renamed.contains(own) { covered.formUnion(World.tokens(here[name] ?? "")) }
                // 有的带着链接，在应用里挪的时候会跟着改。
                let link = here[name] == nil && dice.percent(50) ? "[底](\(String(repeating: "../", count: name.split(separator: "/").count - 1))底.md)\n" : ""
                try device.put([name: "\(here[name] ?? link)\n〔\(count)〕\n"])
            } else if roll < 55, let from, here[name] == nil, dice.percent(50) {
                cover()
                let last = Move(who: device.name, path: from), root = try shift(device, from, name)
                say("\(device.name)：应用里挪 \(from) → \(name)\(root.map { "，从 \($0) 起" } ?? "，仓库里没有过")")
                if let root {
                    // 挪到根本推不上去的地方，只能说一声。
                    if Self.isLarge(name) { moved.insert(Move(who: device.name, path: root)) }
                    renamed.remove(last)
                } else {
                    moved.insert(last)
                    blur(last, own, here[from])
                }
            } else if roll < 55, let from, here[name] == nil {
                say("\(device.name)：挪 \(from) → \(name)")
                cover()
                let last = Move(who: device.name, path: from)
                moved.insert(last)
                blur(last, own, here[from])
                try device.move(from, name)
            } else if roll < 60, let from, here[name] == nil {
                say("\(device.name)：抄 \(from) → \(name)")
                cover()
                try device.put([name: here[from] ?? ""])
            } else if roll < 65, let from {
                say("\(device.name)：删 \(from) \(World.tokens(here[from] ?? "").sorted())")
                alive.subtract(World.tokens(here[from] ?? ""))
                renamed.remove(Move(who: device.name, path: from))
                // 一半是在应用里删的。
                if dice.percent(50) {
                    let ledger = try device.ledger()
                    try ledger.allow([from])
                    try ledger.unmove([from])
                    ledger.close()
                }
                try FileManager.default.removeItem(at: device.disk.file(from))
            } else {
                let kind = dice.roll(0..<10), isHolding = dice.percent(20), isPausing = dice.percent(20), first = dice.roll(1..<7), left = Box(first)
                let faults: [Fault] = [.lost, .replyLost, .status(500)], isDead = kind > 7
                if kind < 3 { server.fail { _ in left.change { $0 -= 1; return $0 } == 0 ? faults[kind] : nil } }
                say("\(device.name)：同步 \(isDead ? "第 \(first) 个请求被杀掉 \(kind)" : kind > 2 ? "" : "第 \(first) 个请求出岔子 \(kind)")\(isHolding ? " 只收" : "")\(isPausing ? " 等停笔" : "")")
                let before = server.all
                // 人不一定马上答；答的都说不是真删的，这样谁少了都看得出来。
                do {
                    if isDead { if try await device.killed(after: first - 1, isAfter: kind == 8, isHolding: isHolding) { deaths.change { $0 += 1 } } } else { try await device.sync(isHolding: isHolding, pause: isPausing ? 600 : 0) }
                } catch { say("    \(error)") }
                server.fail(nil)
                let after = server.all
                for path in Set(before.keys).union(after.keys).sorted() where before[path] != after[path] {
                    say("    仓库 \(path)：\(World.tokens(before[path] ?? "").sorted()) → \(after[path].map { "\(World.tokens($0).sorted())" } ?? "没了")")
                }
            }
            try whole("第 \(step) 步")
        }
        say("—— 网好了 ——")
        var stuck = Set<String>()
        for round in 0... {
            var isQuiet = true
            stuck = []
            for device in devices {
                device.clock.change { $0 += 700 }
                let report = try await device.sync(approving: true)
                if report.stopped != nil || report.refused != nil { throw World.Failure(description: "\(report.stopped?.message ?? "")\(report.refused ?? "")") }
                say("\(device.name)：同步，仓库 \(Self.shape(server.all))；这里 \(Self.shape(device.disk.all()))\(report.held.isEmpty ? "" : "；问 \(report.held)")\(report.clashes.isEmpty ? "" : "；冲突 \(report.clashes)")")
                for (path, why) in report.troubles {
                    say("    \(device.name) \(path)：\(why)")
                    if !why.contains("LFS"), !why.contains("推不上去") { throw World.Failure(description: "\(path)：\(why)") }
                }
                stuck.formUnion(report.troubles.keys)
                if report.didWork || !report.held.isEmpty || !report.pulled.isEmpty { isQuiet = false }
            }
            if isQuiet { break }
            if round >= 12 { throw World.Failure(description: "停不下来") }
        }
        try whole("最后")
        let there = server.all
        for device in devices {
            let here = device.disk.all()
            // 照规矩不推的只在自己这里；推不上去的说过了。
            for path in Set(here.keys).union(there.keys) where !stuck.contains(path) && !(Self.isOut(path) && there[path] == nil) && here[path] != there[path] {
                throw World.Failure(description: "\(device.name) \(path)：这里 \(here[path] ?? "没有")，对面 \(there[path] ?? "没有")")
            }
        }
        server.check()
    }
}}
#endif
