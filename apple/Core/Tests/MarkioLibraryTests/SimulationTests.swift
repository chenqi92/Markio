import Foundation
@testable import MarkioLibrary
import Testing

/// 跑更多种子：`MARKIO_SEEDS=500 MARKIO_FROM=100 swift test --filter 随机模拟`，重放一个再加 `MARKIO_LOG=1`。
@Suite("随机模拟") struct SimulationTests {
    static let environment = ProcessInfo.processInfo.environment
    static let from = UInt64(environment["MARKIO_FROM"] ?? "") ?? 0
    static let seeds = from..<(from + (UInt64(environment["MARKIO_SEEDS"] ?? "") ?? 2))

    /// 对着真的 git 走一遍要慢得多，平时只走一个。
    static let few = environment["MARKIO_SEEDS"] == nil ? seeds.prefix(1) : seeds

    static func play(losesBooks: Bool = false, days: Int = 30, isMixed: Bool = false, seeds: Range<UInt64> = SimulationTests.seeds, _ server: @escaping (@escaping @Sendable () -> Date) -> any FakeServer) async {
        var (holds, cuts, deaths, isBatched) = (0, 0, 0, false)
        for seed in seeds {
            let world = World(seed, losesBooks: losesBooks, isMixed: isMixed, server)
            do { try await world.play(days) } catch {
                Issue.record("种子 \(seed)：\(error)")
                if Self.environment["MARKIO_LOG"] != nil { print(world.log.joined(separator: "\n")) }
            }
            let counts = world.counts
            (holds, cuts, deaths, isBatched) = (holds + counts.holds, cuts + counts.cuts, deaths + counts.deaths, world.server.isBatched)
        }
        if isBatched { print("只收不推 \(holds) 趟，半路关掉 \(cuts) 次，动过文件以后被杀掉 \(deaths) 次") }
        #expect(!isBatched || holds > 0 && cuts > 0 && deaths > 0, "只收不推 \(holds) 趟，半路关掉 \(cuts) 次，动过文件以后被杀掉 \(deaths) 次：没测到")
    }

    #if os(Linux)
    /// 装成 Mac 的磁盘，别的来源也走一遍。
    @Test func 有的磁盘不分大小写() async { await Self.play(isMixed: true) { FakeDAV(now: $0) } }
    #endif

    @Test func 样样都会的服务器() async { await Self.play(losesBooks: true) { FakeDAV(now: $0) } }

    @Test func 只有写的时候认版本() async {
        await Self.play { FakeDAV(.init(guardsDelete: false, guardsMove: false, tears: true, tellsTag: false), now: $0) }
    }

    @Test func 不认版本但能换名字() async { await Self.play { FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false), now: $0) } }

    @Test func 什么都不会的服务器() async {
        await Self.play { FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false, canMove: false, tears: true), now: $0) }
    }

    @Test func 认条件的S3() async { await Self.play(losesBooks: true) { FakeS3(now: $0) } }

    @Test func 不认条件的S3() async { await Self.play { FakeS3(.init(guardsPut: false, guardsDelete: false), now: $0) } }

    @Test func 连标记都不给的服务器() async {
        await Self.play { FakeDAV(.init(tag: nil, guardsPut: false, guardsDelete: false, guardsMove: false, tears: true, tellsTag: false), now: $0) }
    }
}

#if os(macOS) || os(Linux)
extension RealCloud { @Suite("随机模拟") struct CloudSimulationTests {
    @Test(arguments: [true, false]) func 网盘三台设备随机同步(_ isOne: Bool) async {
        await SimulationTests.play(losesBooks: true, days: 30, seeds: SimulationTests.few) { _ in FakeCloud(isOne: isOne) }
    }

    @Test(arguments: [true, false]) func 网盘记录没坏过(_ isOne: Bool) async {
        await SimulationTests.play(days: 30, seeds: SimulationTests.few) { _ in FakeCloud(isOne: isOne) }
    }
}}
#endif

#if os(Linux)
extension RealGit { @Suite("随机模拟") struct GitSimulationTests {
    /// 三台设备，四十轮，对面是真的 git。
    @Test(arguments: ["sha1", "sha256"]) func Git仓库(_ format: String) async { await SimulationTests.play(losesBooks: true, days: 40, seeds: SimulationTests.few) { FakeGit(format, now: $0) } }

    /// 记录一直都在的，还要看有没有哪一句写成了两句。
    @Test(arguments: ["sha1", "sha256"]) func Git仓库记录没坏过(_ format: String) async { await SimulationTests.play(days: 40, seeds: SimulationTests.few) { FakeGit(format, now: $0) } }

    @Test func Git仓库有的磁盘不分大小写() async { await SimulationTests.play(days: 40, isMixed: true, seeds: SimulationTests.few) { FakeGit(now: $0) } }
}}
#endif
