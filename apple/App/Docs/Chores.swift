import Foundation
import MarkioLibrary
import MarkioText
import Observation

/// 没做完的事，按文档分开。勾了先划掉，停一下才写进文件，这时候再点就是反悔。
@MainActor @Observable
final class Chores: Unfinished {
    struct Group: Identifiable {
        let card: DocCard
        var todos: [Todo]
        var id: DocID { card.id }
    }

    /// 空的是还没取到。
    private(set) var groups: [Group]?
    private(set) var ticked: Set<Todo.ID> = []
    @ObservationIgnored private var model: AppModel?

    /// 勾了以后等多久才写。
    static let pause: Duration = {
        #if DEBUG
        // 界面测试点得慢，等久一点才来得及反悔。
        if let long = ProcessInfo.processInfo.environment["MARKIO_PAUSE"].flatMap(Double.init) { return .seconds(long) }
        #endif
        return .seconds(1.6)
    }()

    func load(_ model: AppModel) async {
        if self.model == nil { model.store.join(self) }
        self.model = model
        guard let todos = await model.attempt({ try await model.library.todos() }) else { return groups = groups ?? [] }
        var fresh: [Group] = [], at: [DocID: Int] = [:]
        for todo in todos {
            if let index = at[todo.card.id] { fresh[index].todos.append(todo) } else {
                at[todo.card.id] = fresh.count
                fresh.append(Group(card: todo.card, todos: [todo]))
            }
        }
        groups = fresh
        ticked.formIntersection(todos.map(\.id))
    }

    func tick(_ todo: Todo) {
        // 已经在往文件里写了，这时候反悔不算，不然看着没勾，文件里却勾了。
        if writing.contains(todo.id) { return }
        if ticked.remove(todo.id) != nil { return }
        ticked.insert(todo.id)
        Task {
            try? await Task.sleep(for: Self.pause)
            await write(todo)
        }
    }

    /// 要走开了、要退出了，勾着的现在就写。
    func save() async { for todo in (groups ?? []).flatMap(\.todos) { await write(todo) } }
    func keepAside() async {}

    private func write(_ todo: Todo) async {
        guard let model, ticked.contains(todo.id), !writing.contains(todo.id) else { return }
        writing.insert(todo.id)
        let isDone = await model.finish(todo)
        writing.remove(todo.id)
        ticked.remove(todo.id)
        // 没写成的，那一行在文件里已经不是这样了，照现在的重新列。
        guard isDone, let at = groups?.firstIndex(where: { $0.id == todo.card.id }) else { return await load(model) }
        groups?[at].todos.removeAll { $0.id == todo.id }
        if groups?[at].todos.isEmpty == true { groups?.remove(at: at) }
    }

    @ObservationIgnored private var writing: Set<Todo.ID> = []
}

extension AppModel {
    /// 只改方括号里那一个字。文档在这期间变过，就照那句话找到它现在在哪里；找不到、分不清是哪一句的不动。
    @discardableResult
    func finish(_ todo: Todo) async -> Bool {
        let isDone = await attempt {
            for _ in 0..<4 {
                let opened = try await library.open(todo.card.id, quietly: true)
                guard let mark = Self.mark(of: todo, in: opened.text) else { return false }
                let text = (opened.text as NSString).replacingCharacters(in: NSRange(location: mark, length: 1), with: "x")
                // 就这一下里又被别处改了，重新找一遍。
                guard case .written = try await library.save(todo.card.id, text: text, from: opened.version) else { continue }
                // 旁边也许正开着这一篇。
                store.wrote(todo.card.id, by: nil)
                return true
            }
            return false
        }
        await attempt { try await refresh() }
        return isDone == true
    }

    static func mark(of todo: Todo, in text: String) -> Int? {
        let open = analyze(text).tasks.filter { !$0.isDone && $0.text == todo.text }.map(\.mark.lowerBound)
        return open.contains(todo.mark) ? todo.mark : open.count == 1 ? open[0] : nil
    }
}
