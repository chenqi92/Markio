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

    /// 几个窗口里的助手：说到一半的、停在哪里，先存下。
    func saveTalks() async {
        for talk in talks.allObjects { await talk.save() }
    }

    /// 有回答、卡片正写着。意思相近的那一趟不算，它下次接得上。
    var isSpeaking: Bool { talks.allObjects.contains(where: \.isSpeaking) || unfinished.allObjects.contains { ($0 as? Editor)?.job?.isRunning == true } }

    /// 几个窗口里开着的这几篇。
    func editors(_ ids: Set<DocID>) -> [Editor] { unfinished.allObjects.compactMap { $0 as? Editor }.filter { ids.contains($0.doc) } }

    /// 只存这一篇，哪个窗口开着都算。
    func saveOne(_ id: DocID) async {
        for case let one as Editor in unfinished.allObjects where one.doc == id { await one.save() }
    }

    /// 要走了：先存好，再把没传的传出去。到点没做完的，留份底稿就走。
    func leave(within limit: Duration) async {
        let isSaved = await within(limit) { [self] in
            // 先记说到哪里、开着什么。这两步不碰来源，存得慢也不会拖掉它们。
            await saveTalks()
            await noteNow()
            await saveAll()
            for talk in talks.allObjects { await talk.settled() }
            await library.flush(within: limit)
        }
        if isSaved { return }
        _ = await within(.seconds(1)) { [self] in
            for case let one as any Unfinished in unfinished.allObjects { await one.keepAside() }
        }
    }
}

extension Store {
    /// 刚换了标签、刚收了侧栏就要走，不等那一秒，现在就写下来。
    func noteNow() async {
        await keeper?.note()
        for talk in talks.allObjects { await talk.note() }
        await library.pause()
    }
}

#if os(iOS)
extension Store {
    /// 切走了。系统还给一小会儿，存好、传完、把正写着的听完再歇。
    @discardableResult
    func goAway() -> Task<Void, Never> {
        isAway = true
        if places.contains(where: { $0.origin != .folder }) { Refresher.plan() }
        let ticket = Ticket()
        ticket.id = UIApplication.shared.beginBackgroundTask { ticket.end() }
        return Task {
            await saveTalks()
            await saveAll()
            // 正往笔记里写的，写完再歇。
            for talk in talks.allObjects { await talk.settled() }
            // 也许已经回来了。
            if isAway {
                await noteNow()
                if isAway {
                    async let sent: Void = library.flush(within: .seconds(25))
                    await hearOut()
                    await sent
                    if isAway { await library.front(false) } else { await library.front(true); await library.wake() }
                } else {
                    await library.front(true)
                    await library.wake()
                }
            }
            ticket.end()
        }
    }

    /// 正写着的回答和卡片等它写完，断了要再付一遍钱。时间快到了就不等，先把写出来的存下。
    private func hearOut() async {
        while isAway, isSpeaking, UIApplication.shared.backgroundTimeRemaining > 4 { try? await Task.sleep(for: .milliseconds(200)) }
        await saveTalks()
    }

    func comeBack() {
        isAway = false
        Task {
            await library.front(true)
            await library.wake()
            await drainAllClipInboxes()
            if feedStore.hasSubscriptions {
                await refreshDueFeeds(force: false)
            }
        }
        near.wake()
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
