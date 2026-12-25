import Foundation
import MarkioLibrary

/// 一个窗口里的助手停在哪里：开着没有，说到哪一段，打了一半的话，带着什么。
struct Stand: Codable, Equatable {
    var isOpen = false
    var chat: UUID?
    var words = ""
    var carries: [Carry] = [.here]
}

extension Stand {
    /// 带着什么读不懂的，当成什么都不带，不能又把整篇带上。
    init(from decoder: any Decoder) throws {
        let box = try decoder.container(keyedBy: CodingKeys.self)
        isOpen = (try? box.decode(Bool.self, forKey: .isOpen)) ?? false
        chat = try? box.decode(UUID.self, forKey: .chat)
        words = (try? box.decode(String.self, forKey: .words)) ?? ""
        carries = (try? box.decode([Carry].self, forKey: .carries)) ?? []
    }
}

/// 每个窗口记一份，应用被收走再回来，照着放回去。
actor Stands {
    private struct Kept: Codable { var mark: String, stand: Stand }

    /// 最后由哪个主窗口记的，不管它叫什么。窗口的名字没留下来时照它。
    static let last = ""
    /// 关掉的窗口也留着几份，太早的不要了。
    private static let most = 16

    private let file: URL
    private var known: [Kept]?

    init(den: URL) { file = den.appending(path: "stands.json") }

    /// 先记的在前。整个读不出来的，谁来问都是什么都不带。
    private func all() -> [Kept] {
        if let known { return known }
        let data = try? Data(contentsOf: file), all = data.map { (try? JSONDecoder().decode([Kept].self, from: $0)) ?? [Kept(mark: Self.last, stand: Stand(carries: []))] } ?? []
        known = all
        return all
    }

    func stand(of marks: [String]) -> Stand? {
        let all = all()
        return marks.lazy.compactMap { mark in all.last { $0.mark == mark }?.stand }.first
    }

    func keep(_ stand: Stand, for marks: [String]) {
        var now = all()
        if marks.allSatisfy({ mark in now.contains { $0.mark == mark && $0.stand == stand } }) { return }
        now.removeAll { marks.contains($0.mark) }
        now = Array((now + marks.map { Kept(mark: $0, stand: stand) }).suffix(Self.most))
        known = now
        try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        try? JSONEncoder().encode(now).write(to: file, options: .atomic)
    }
}

/// 对话、换算好的数、选了哪一家、答应过往哪里发，都在 `home/assist` 里。只留在这台设备上：不进备份，也不跟着换机搬走。
enum Den {
    static func open(_ home: URL) -> URL {
        let disk = FileManager.default
        var den = home.appending(path: "assist", directoryHint: .isDirectory), mark = URLResourceValues()
        try? disk.createDirectory(at: den, withIntermediateDirectories: true)
        // 标在文件夹上：文件每存一次就换一份新的，标在它上面的会没了。
        mark.isExcludedFromBackup = true
        try? den.setResourceValues(mark)
        // 以前放在外面的搬进来。
        for name in ["chats", "assist.json", "vectors.db", "vectors.db-wal", "vectors.db-shm"] {
            let old = home.appending(path: name)
            if disk.fileExists(atPath: old.path(percentEncoded: false)) { try? disk.moveItem(at: old, to: den.appending(path: name)) }
        }
        return den
    }
}
