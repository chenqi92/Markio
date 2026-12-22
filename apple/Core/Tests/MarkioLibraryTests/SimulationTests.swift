import Foundation
@testable import MarkioLibrary
import Testing

/// 跑更多种子：`MARKIO_SEEDS=500 MARKIO_FROM=100 swift test --filter 随机模拟`，重放一个再加 `MARKIO_LOG=1`。
@Suite("随机模拟") struct SimulationTests {
    static let environment = ProcessInfo.processInfo.environment
    static let from = UInt64(environment["MARKIO_FROM"] ?? "") ?? 0
    static let seeds = from..<(from + (UInt64(environment["MARKIO_SEEDS"] ?? "") ?? 2))

    private func play(losesBooks: Bool = false, _ server: @escaping (@escaping @Sendable () -> Date) -> any FakeServer) async {
        for seed in Self.seeds {
            let world = World(seed, losesBooks: losesBooks, server)
            do { try await world.play() } catch {
                Issue.record("种子 \(seed)：\(error)")
                if Self.environment["MARKIO_LOG"] != nil { print(world.log.joined(separator: "\n")) }
            }
        }
    }

    @Test func 样样都会的服务器() async { await play(losesBooks: true) { FakeDAV(now: $0) } }

    @Test func 只有写的时候认版本() async {
        await play { FakeDAV(.init(guardsDelete: false, guardsMove: false, tears: true, tellsTag: false), now: $0) }
    }

    @Test func 不认版本但能换名字() async { await play { FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false), now: $0) } }

    @Test func 什么都不会的服务器() async {
        await play { FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false, canMove: false, tears: true), now: $0) }
    }

    @Test func 认条件的S3() async { await play(losesBooks: true) { FakeS3(now: $0) } }

    @Test func 不认条件的S3() async { await play { FakeS3(.init(guardsPut: false, guardsDelete: false), now: $0) } }

    @Test func 连标记都不给的服务器() async {
        await play { FakeDAV(.init(tag: nil, guardsPut: false, guardsDelete: false, guardsMove: false, tears: true, tellsTag: false), now: $0) }
    }
}
