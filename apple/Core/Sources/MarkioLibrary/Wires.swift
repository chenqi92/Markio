import Foundation
#if canImport(Network)
import Network
#endif

/// 这台设备现在用的网。由平台自己告诉。
public protocol NetworkMeter: Sendable {
    /// 按流量算钱：手机热点、蜂窝网络，或者人在系统里开了省流量模式。
    var isMetered: Bool { get }
    /// 换了网、或者算不算钱变了时叫一声。
    func observe(_ changed: @escaping @Sendable () -> Void)
}

/// 说不清是什么网的，都当成不算钱的。
public final class PlainNetwork: NetworkMeter {
    public init() {}
    public var isMetered: Bool { false }
    public func observe(_: @escaping @Sendable () -> Void) {}
}

#if canImport(Network)
/// 系统当前的网络是不是按流量算钱（`isExpensive` 或 `isConstrained`）。
public final class SystemNetwork: NetworkMeter, @unchecked Sendable {
    private let lock = NSLock()
    private let monitor = NWPathMonitor()
    private let queue = DispatchQueue(label: "markio.network")
    private var metered = false
    private var listeners: [@Sendable () -> Void] = []

    public init() {
        monitor.pathUpdateHandler = { [weak self] path in
            guard let self else { return }
            let now = path.isExpensive || path.isConstrained
            let callbacks = self.lock.withLock { () -> [@Sendable () -> Void] in
                let changed = self.metered != now
                self.metered = now
                return changed ? self.listeners : []
            }
            for call in callbacks { call() }
        }
        monitor.start(queue: queue)
    }

    deinit { monitor.cancel() }

    public var isMetered: Bool { lock.withLock { metered } }

    public func observe(_ changed: @escaping @Sendable () -> Void) {
        lock.withLock { listeners.append(changed) }
    }
}
#endif

/// 每处来源一根自己的线：认过的证书、断过的连接都不串到别处去。
final class Wires: @unchecked Sendable {
    private let lock = NSLock()
    private let only: (any Transport)?
    private let vouched: Vouched
    private let home: URL?
    private var all: [Place.ID: any Transport] = [:]
    #if canImport(Security)
    private var cachedDeviceIdentity: DeviceIdentity?
    #endif

    /// 登录走的这一根。几家的地址都是固定的，证书不对绝不放行。
    let plain: any Transport

    init(only: (any Transport)?, vouched: Vouched, home: URL? = nil) {
        self.only = only
        self.vouched = vouched
        self.home = home
        self.plain = only ?? Web()
    }

    #if canImport(Security)
    func deviceIdentity() throws -> DeviceIdentity {
        try lock.withLock {
            if let ready = cachedDeviceIdentity { return ready }
            let loaded = if let home {
                try DeviceIdentity.loadOrCreate(in: home)
            } else {
                try DeviceIdentity.generate()
            }
            cachedDeviceIdentity = loaded
            return loaded
        }
    }
    #endif

    /// 还没定下是哪一处的时候先用的。用完关掉，或者交给 `adopt`。
    func make(_ origin: Place.Origin) -> any Transport {
        if let only { return only }
        #if canImport(Security)
        if case let .peer(peer) = origin {
            let web = Web()
            web.peerClient = try? deviceIdentity()
            web.pinnedServerSpki = peer.spki
            return web
        }
        #endif
        return Web(vouched: Vouched.mayAsk(origin) ? vouched : nil)
    }

    func wire(for place: Place.ID, origin: Place.Origin) -> any Transport {
        lock.withLock {
            if let ready = all[place] { return ready }
            let fresh = make(origin)
            all[place] = fresh
            return fresh
        }
    }

    func adopt(_ wire: any Transport, for place: Place.ID) {
        let old = lock.withLock { () -> (any Transport)? in
            let prev = all[place]
            all[place] = wire
            return prev
        }
        if let old, !isSame(old, wire) { close(old) }
    }

    /// 已经是哪一处的了。
    func holds(_ wire: any Transport) -> Bool {
        lock.withLock { all.values.contains { isSame($0, wire) } }
    }

    func drop(_ place: Place.ID) {
        if let wire = lock.withLock({ all.removeValue(forKey: place) }) { close(wire) }
    }

    func close(_ wire: any Transport) {
        if let only, isSame(wire, only) { return }
        (wire as? Web)?.close()
    }

    func closeAll() {
        let wires = lock.withLock { () -> [any Transport] in
            let list = Array(all.values)
            all.removeAll()
            return list
        }
        for wire in wires { close(wire) }
        (plain as? Web)?.close()
    }

    private func isSame(_ a: any Transport, _ b: any Transport) -> Bool {
        (a as AnyObject) === (b as AnyObject)
    }
}
