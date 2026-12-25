#if os(iOS)
import BackgroundTasks

/// 应用没开着的时候，系统隔一阵叫醒一次，把别处写的取回来。
@MainActor
enum Refresher {
    static let name = (Bundle.main.bundleIdentifier ?? "") + ".refresh"

    /// 用户在系统设置里关掉了后台刷新的，排不上也不要紧。
    static func plan() {
        let request = BGAppRefreshTaskRequest(identifier: name)
        request.earliestBeginDate = .now + 1_800
        try? BGTaskScheduler.shared.submit(request)
    }

    static func run(_ store: Store) async {
        plan()
        for place in await store.library.places where place.origin != .folder { try? await store.library.refresh(place.id, byHand: false) }
    }
}
#endif
