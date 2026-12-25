import Foundation

/// 半路让给了后面那一趟，不算没做成。
struct Yielded: Error {}

/// 一次只做一趟。正做着的时候又有人要，后来的合用下一趟，看到的一定是要之后的样子。
final class Turns<Value: Sendable>: @unchecked Sendable {
    private let lock = NSLock()
    /// 正做着的那一趟在让路。
    private var isYielding = false
    private var running: Task<Value, any Error>?
    private var next: Task<Value, any Error>?

    func join(_ work: @escaping @Sendable () async throws -> Value) -> Task<Value, any Error> {
        lock.withLock {
            if let next { return next }
            let before = running
            let turn = Task { [self] in
                _ = await before?.result
                lock.withLock { (running, next, isYielding) = (next, nil, false) }
                try Task.checkCancellation()
                do { return try await work() } catch is CancellationError where lock.withLock({ isYielding }) { throw Yielded() }
            }
            next = turn
            return turn
        }
    }

    /// 正做着的先停下，后面那一趟接着来。等着它的人会听到 `Yielded`。
    func yield() {
        lock.withLock {
            guard let running else { return }
            isYielding = true
            running.cancel()
        }
    }

    /// 停下来，等手上的收好尾。
    func stop() async {
        let all = lock.withLock {
            isYielding = false
            return [running, next]
        }
        for turn in all { turn?.cancel() }
        for turn in all { _ = await turn?.result }
    }
}

/// 把发生的事告诉每一个在听的人。
final class Hub: @unchecked Sendable {
    private let lock = NSLock()
    private var ears: [UUID: AsyncStream<LibraryEvent>.Continuation] = [:]
    /// 列表一下子变很多次时，合成一次说。
    private var saved: Set<Place.ID> = []

    func listen() -> AsyncStream<LibraryEvent> {
        let (stream, ear) = AsyncStream.makeStream(of: LibraryEvent.self)
        let id = UUID()
        ear.onTermination = { [weak self] _ in self?.lock.withLock { _ = self?.ears.removeValue(forKey: id) } }
        lock.withLock { ears[id] = ear }
        return stream
    }

    func tell(_ event: LibraryEvent) {
        // 出了锁再说，听的人可能马上又来问。
        for ear in lock.withLock({ Array(ears.values) }) { ear.yield(event) }
    }

    func docsChanged(_ place: Place.ID) {
        guard lock.withLock({ saved.insert(place).inserted }) else { return }
        Task {
            try? await Task.sleep(for: .milliseconds(150))
            lock.withLock { _ = saved.remove(place) }
            tell(.docs(place: place))
        }
    }

    deinit { ears.values.forEach { $0.finish() } }
}
