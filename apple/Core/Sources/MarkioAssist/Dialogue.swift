import Foundation
import MarkioLibrary

/// 做到了哪一步，写在界面上的一行。
public struct Step: Hashable, Sendable, Codable, Identifiable {
    public var id: String
    public var say: String
    public var isDone = false
    public var isError = false
}

/// 模型提议的一处改动。只是一张单子，人点了才写。
public struct Proposal: Hashable, Sendable, Codable, Identifiable {
    /// `writing` 是点过了、正往笔记里写。写之前先存下，中途没了也不会再写一遍。
    public enum State: Hashable, Sendable, Codable { case waiting, writing, written, dropped, failed(String) }

    public var id: UUID
    /// 给人看的路径。
    public var label: String
    public var change: Suggestion
    public var state = State.waiting

    public init(id: UUID = UUID(), label: String, change: Suggestion) { (self.id, self.label, self.change) = (id, label, change) }
}

/// 会做那几样工具的。
public protocol ToolDesk: Sendable {
    /// `tell` 是做到哪一步了。
    func run(_ call: Call, _ tell: @Sendable (Step) -> Void) async -> (outcome: Outcome, proposal: Proposal?)
}

/// 一问一答的全过程：问，做它要的工具，再问，直到它说完。
public struct Dialogue: Sendable {
    /// 一次最多这么多轮。
    public static let rounds = 16

    public enum Heard: Sendable {
        case text(String)
        case thinking(String)
        case step(Step)
        case proposal(Proposal)
        /// 到这里为止一共用了多少。
        case usage(Usage)
        /// 说完了。`said` 是这一次新添的几句，要接在前面的话后面留着。
        case over(End, Fault?, said: [Message])
    }

    /// 正在说的一次。
    public struct Call: Sendable {
        public let heard: AsyncStream<Heard>
        fileprivate let brake: Brake
        /// 随时能停，停下来已经出来的字留着。
        public func stop() { brake.pull() }
    }

    fileprivate final class Brake: @unchecked Sendable {
        private let lock = NSLock()
        private var isPulled = false
        private var stops: [@Sendable () -> Void] = []

        var isOn: Bool { lock.withLock { isPulled } }

        func pull() {
            let all = lock.withLock {
                isPulled = true
                defer { stops = [] }
                return stops
            }
            all.forEach { $0() }
        }

        /// 停的时候叫一声。已经停了的马上叫。
        func attach(_ stop: @escaping @Sendable () -> Void) {
            let isLate = lock.withLock {
                if !isPulled { stops = [stop] }
                return isPulled
            }
            if isLate { stop() }
        }
    }

    let phone: Phone
    let key: String?

    public init(_ phone: Phone, key: String?) { (self.phone, self.key) = (phone, key) }

    /// `ask.messages` 是到这一句为止的全部。
    public func run(_ ask: Ask, desk: (any ToolDesk)? = nil) -> Call {
        let (stream, tell) = AsyncStream.makeStream(of: Heard.self), brake = Brake()
        Task {
            var (ask, said, usage, hasPaused) = (ask, [Message](), Usage(), false)
            func add(_ message: Message) {
                said.append(message)
                ask.messages.append(message)
            }
            for round in 1... {
                let call = phone.ask(ask, key: key), before = usage
                brake.attach { call.stop() }
                var (end, fault, reply) = (End.cut, Fault?.none, Reply?.none)
                for await heard in call.heard {
                    switch heard {
                    case let .event(.text(words)): tell.yield(.text(words))
                    case let .event(.thinking(words)): tell.yield(.thinking(words))
                    case let .event(.usage(now)):
                        usage = before + now
                        tell.yield(.usage(usage))
                    case .event: break
                    case let .over(why, what, whole, _): (end, fault, reply) = (why, what, whole)
                    }
                }
                if let reply, !reply.isEmpty { add(.assistant(reply)) }
                if brake.isOn { end = .stopped }
                switch end {
                case .pause where !hasPaused:
                    hasPaused = true
                    continue
                case .tool:
                    guard let calls = reply?.calls, !calls.isEmpty else {
                        end = .done
                        break
                    }
                    // 说了不许用还要用的，不算说完了。
                    guard let desk else {
                        (end, fault) = (.long, Fault("没说完，停在这里"))
                        break
                    }
                    let work = Task {
                        var out: [(outcome: Outcome, proposal: Proposal?)] = []
                        for call in calls where !Task.isCancelled { out.append(await desk.run(call) { tell.yield(.step($0)) }) }
                        return out
                    }
                    brake.attach { work.cancel() }
                    let done = await work.value
                    for one in done { if let proposal = one.proposal { tell.yield(.proposal(proposal)) } }
                    add(.outcomes(done.map(\.outcome)))
                    if brake.isOn { end = .stopped } else if round < Self.rounds { continue } else { (end, fault) = (.long, Fault("翻了 \(Self.rounds) 轮还没说完，先停在这里")) }
                default: break
                }
                tell.yield(.over(end, fault, said: said))
                return tell.finish()
            }
        }
        tell.onTermination = { _ in brake.pull() }
        return Call(heard: stream, brake: brake)
    }
}
