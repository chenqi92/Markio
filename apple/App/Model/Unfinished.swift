import MarkioLibrary
import SwiftUI

/// 手上可能有没存完的东西。切走、退出之前都要等它一下。
@MainActor
protocol Unfinished: AnyObject {
    func save() async
    /// 来不及等了，先留一份在应用自己这里。
    func keepAside() async
}

/// 做一件事，最多等这么久。做完了是真，没等到是假，事情照样往下做。
@MainActor
func within(_ limit: Duration, _ work: @escaping @MainActor () async -> Void) async -> Bool {
    let (first, tell) = AsyncStream.makeStream(of: Bool.self)
    let clock = Task {
        try? await Task.sleep(for: limit)
        tell.yield(false)
    }
    Task {
        await work()
        tell.yield(true)
    }
    defer { clock.cancel() }
    for await isDone in first { return isDone }
    return false
}

extension Store {
    func join(_ one: any Unfinished) { unfinished.add(one) }

    /// 几个窗口里开着的都存好。
    func saveAll() async {
        for case let one as any Unfinished in unfinished.allObjects { await one.save() }
    }

    /// 要走了：先存好，再把没传的传出去。到点没做完的，留份底稿就走。
    func leave(within limit: Duration) async {
        let isSaved = await within(limit) { [self] in
            await saveAll()
            await library.flush(within: limit)
        }
        if isSaved { return }
        _ = await within(.seconds(1)) { [self] in
            for case let one as any Unfinished in unfinished.allObjects { await one.keepAside() }
        }
    }
}

#if os(iOS)
extension Store {
    /// 切走了。系统还给一小会儿，存好、传完再歇。
    func goAway() {
        isAway = true
        if places.contains(where: { $0.origin != .folder }) { Refresher.plan() }
        let ticket = Ticket()
        ticket.id = UIApplication.shared.beginBackgroundTask { ticket.end() }
        Task {
            await saveAll()
            // 也许已经回来了。
            if isAway {
                await library.pause()
                if isAway { await library.flush(within: .seconds(25)) } else { await library.wake() }
            }
            ticket.end()
        }
    }

    func comeBack() {
        isAway = false
        Task { await library.wake() }
    }
}

/// 向系统多要的一小会儿，用完要还。
@MainActor
private final class Ticket {
    var id = UIBackgroundTaskIdentifier.invalid

    func end() {
        UIApplication.shared.endBackgroundTask(id)
        id = .invalid
    }
}
#endif
