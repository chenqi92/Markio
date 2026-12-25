#if os(macOS)
import Foundation
import MarkioAssist
import MarkioLibrary
import Network
import Observation

/// 本机别的软件来查笔记的那个口子：开着没有、在哪个端口。开关、端口存在 `Mind` 里，令牌只在钥匙串里。
@MainActor @Observable
final class Hall {
    enum State: Equatable { case closed, opening, open(Int), failed(String) }

    private(set) var state = State.closed
    /// 给人拷的那一段。令牌打开以后才有。
    private(set) var setup: String?
    @ObservationIgnored private let library: Library
    @ObservationIgnored private let mind: Mind
    @ObservationIgnored private var ear: Ear?
    @ObservationIgnored private var turn = 0
    @ObservationIgnored private var closing: Task<Void, Never>?

    nonisolated static let secret = "ai:gate"
    static let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "2"

    init(_ library: Library, _ mind: Mind) { (self.library, self.mind) = (library, mind) }

    /// 上次开着的，这次接着开。
    func resume() async { if mind.saved.isGateOpen { await open() } }

    func open() async {
        guard ear == nil else { return }
        turn += 1
        let own = turn
        state = .opening
        // 刚关的那个还没放手，同一个端口就接不回来。
        await closing?.value
        do {
            let token = try await token(), gate = Gate(library, mind.catalogue, token: token, version: Self.version)
            let (ear, port) = try await Ear.open(gate, at: mind.saved.port)
            // 等的时候又关掉了，或者又开了一次。
            guard own == turn else { return await ear.close() }
            self.ear = ear
            // 端口记下来，别的软件里填过的地址下次还能用。
            mind.change { ($0.isGateOpen, $0.port) = (true, port) }
            (state, setup) = (.open(port), Gate.setup(port: port, token: token))
        } catch { if own == turn { state = .failed(error.localizedDescription) } }
    }

    func close() {
        turn += 1
        if let ear { closing = Task { await ear.close() } }
        (ear, state, setup) = (nil, .closed, nil)
        mind.change { $0.isGateOpen = false }
    }

    /// 里面有能读全部笔记的令牌，拷出去也只留在这台电脑上。
    func copySetup() { if let setup { Clipboard.putSecret(setup) } }

    /// 换一个令牌，填过旧的那些就进不来了。
    func renew() async {
        close()
        do { try await write(Gate.token()) } catch { return state = .failed(error.localizedDescription) }
        await open()
    }

    private func token() async throws -> String {
        let secrets = mind.secrets
        if let old = try await Task.detached(operation: { try secrets.secret(for: Self.secret) }).value, !old.isEmpty { return old }
        let new = Gate.token()
        try await write(new)
        return new
    }

    private func write(_ token: String) async throws {
        let secrets = mind.secrets
        try await Task.detached { try secrets.set(token, for: Self.secret) }.value
    }
}

/// 听着一个端口，来一个请求答一个。只听本机自己。
private final class Ear: Sendable {
    private let listener: NWListener
    private let gate: Gate
    private let lines = Lines()
    private let (gone, end) = AsyncStream<Never>.makeStream()
    private static let queue = DispatchQueue(label: "markio.gate")

    /// 端口没指定，或者被别人占着，就让系统给一个空的。
    static func open(_ gate: Gate, at port: Int?) async throws -> (Ear, Int) {
        if let port, let own = NWEndpoint.Port(rawValue: UInt16(clamping: port)), let ear = try? Ear(gate, own), let real = try? await ear.start() { return (ear, real) }
        let ear = try Ear(gate, .any)
        return (ear, try await ear.start())
    }

    private init(_ gate: Gate, _ port: NWEndpoint.Port) throws {
        let rules = NWParameters.tcp
        rules.requiredLocalEndpoint = .hostPort(host: .ipv4(.loopback), port: port)
        rules.acceptLocalOnly = true
        rules.allowLocalEndpointReuse = true
        (listener, self.gate) = (try NWListener(using: rules), gate)
        listener.newConnectionLimit = 200
    }

    private func start() async throws -> Int {
        listener.newConnectionHandler = { [weak self] line in self?.take(line) }
        return try await withCheckedThrowingContinuation { (done: CheckedContinuation<Int, any Error>) in
            let once = Once(done)
            listener.stateUpdateHandler = { [listener, end] state in
                switch state {
                case .ready: once.finish(.success(Int(listener.port?.rawValue ?? 0)))
                case let .failed(error), let .waiting(error):
                    listener.cancel()
                    once.finish(.failure(Trouble(.other, "本机的口子开不了：\(error.localizedDescription)")))
                case .cancelled:
                    once.finish(.failure(CancellationError()))
                    end.finish()
                default: break
                }
            }
            listener.start(queue: Self.queue)
        }
    }

    /// 端口真的放开了才回来。
    func close() async {
        listener.cancel()
        lines.closeAll()
        for await _ in gone {}
    }

    private func take(_ line: NWConnection) {
        // 系统已经只放本机的进来，这里再看一眼。
        guard case let .hostPort(host, _) = line.endpoint, case let .ipv4(address) = host, address.isLoopback, lines.add(line) else { return line.cancel() }
        line.start(queue: Self.queue)
        Task { [gate, lines] in
            await Self.serve(line, gate)
            line.cancel()
            lines.remove(line)
        }
    }

    /// 一条线上一个接一个地答，没话说一分钟就挂。
    private static func serve(_ line: NWConnection, _ gate: Gate) async {
        var reader = Gate.Reader()
        while let more = await receive(line) {
            do {
                for request in try reader.feed(more) {
                    guard await send(line, await gate.answer(request).data(isLast: request.isLast)), !request.isLast else { return }
                }
            } catch {
                _ = await send(line, error.answer.data(isLast: true))
                return
            }
        }
    }

    private static func receive(_ line: NWConnection) async -> Data? {
        let late = DispatchWorkItem { line.cancel() }
        queue.asyncAfter(deadline: .now() + 60, execute: late)
        defer { late.cancel() }
        return await withCheckedContinuation { done in
            line.receive(minimumIncompleteLength: 1, maximumLength: 64 << 10) { data, _, _, _ in done.resume(returning: data?.isEmpty == false ? data : nil) }
        }
    }

    private static func send(_ line: NWConnection, _ data: Data) async -> Bool {
        await withCheckedContinuation { done in line.send(content: data, completion: .contentProcessed { done.resume(returning: $0 == nil) }) }
    }

    /// 连着的几条线。太多了就不接。
    private final class Lines: @unchecked Sendable {
        private let lock = NSLock()
        private var all: [ObjectIdentifier: NWConnection] = [:]
        private var isClosed = false

        func add(_ line: NWConnection) -> Bool {
            lock.withLock {
                guard !isClosed, all.count < 16 else { return false }
                all[ObjectIdentifier(line)] = line
                return true
            }
        }

        func remove(_ line: NWConnection) { lock.withLock { _ = all.removeValue(forKey: ObjectIdentifier(line)) } }

        func closeAll() {
            lock.withLock {
                isClosed = true
                all.values.forEach { $0.cancel() }
                all = [:]
            }
        }
    }

    /// 只答一次。
    private final class Once: @unchecked Sendable {
        private let lock = NSLock()
        private var done: CheckedContinuation<Int, any Error>?
        init(_ done: CheckedContinuation<Int, any Error>) { self.done = done }

        func finish(_ result: Result<Int, any Error>) {
            lock.withLock {
                done?.resume(with: result)
                done = nil
            }
        }
    }
}
#endif
