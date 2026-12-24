import Foundation
import MarkioText

/// 别人提议的一处改动：换掉一处、在末尾加一段、新建一篇。
public struct Suggestion: Hashable, Sendable, Codable {
    public enum Kind: Hashable, Sendable, Codable {
        /// `old` 在这一篇里要正好出现一次。
        case swap(old: String, new: String)
        case append(String)
        case create(String)
    }

    public var place: Place.ID
    public var path: String
    public var kind: Kind

    public init(place: Place.ID, path: String, kind: Kind) { (self.place, self.path, self.kind) = (place, path, kind) }

    /// 在这一篇里改哪里。改不了就说为什么。
    package func edit(in text: String) throws(Trouble) -> TextEdit {
        let units = Array(text.utf16), isCRLF = units.firstIndex(of: 10).map { $0 > 0 && units[$0 - 1] == 13 } ?? false
        func fitted(_ words: String) -> String { isCRLF ? words.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\n", with: "\r\n") : words }
        switch kind {
        case let .swap(old, new):
            guard !old.isEmpty else { throw Trouble(.other, "没说要换掉哪里") }
            let hits = Self.places(of: Array(fitted(old).utf16), in: units)
            guard hits.count == 1 else { throw Trouble(.other, hits.isEmpty ? "找不到原来那几个字，后来又改过" : "一样的字有 \(hits.count) 处，说不清是哪一处") }
            return TextEdit(range: hits[0], text: fitted(new))
        case let .append(words):
            // 和前面隔一行，末尾留一个换行。
            let end = units.last == 10 || units.isEmpty, tail = units.suffix(2).elementsEqual([10, 10]) || units.suffix(4).elementsEqual([13, 10, 13, 10])
            let own = words.trimmingCharacters(in: .newlines)
            return TextEdit(range: units.count..<units.count, text: fitted((units.isEmpty || tail ? "" : end ? "\n" : "\n\n") + own + "\n"))
        case .create: throw Trouble(.exists, "“\(Paths.name(path))”已经有了")
        }
    }

    private static func places(of words: [UInt16], in text: [UInt16]) -> [Range<Int>] {
        var (out, at) = ([Range<Int>](), 0)
        while at + words.count <= text.count, out.count < 100 {
            if text[at] == words[0], text[at..<at + words.count].elementsEqual(words) {
                out.append(at..<at + words.count)
                at += words.count
            } else { at += 1 }
        }
        return out
    }
}

extension Library {
    /// 提议的几处写进去，走全库替换的那条路：一个文件一起改，旧的一版留着，写之前核对过。出来的能一起撤销。
    public func apply(_ all: [Suggestion]) async -> ReplaceReport {
        var (report, order, groups) = (ReplaceReport(), [Suggestion](), [String: [Suggestion]]())
        for one in all {
            if case let .create(text) = one.kind {
                do { try await make(one, text, &report) } catch { report.skipped.append(.init(place: one.place, path: one.path, why: Trouble.of(error, "“\(Paths.name(one.path))”").message)) }
                continue
            }
            let key = "\(one.place)\n\(one.path)"
            if groups[key] == nil { order.append(one) }
            groups[key, default: []].append(one)
        }
        var done = await rewrite(order.map { one in
            let group = groups["\(one.place)\n\(one.path)"] ?? []
            return Rewrite(place: one.place, path: one.path) { try Self.edits(group, in: $0) }
        })
        for at in done.changed.indices { done.changed[at].count = groups["\(done.changed[at].place)\n\(done.changed[at].path)"]?.count ?? 1 }
        report.add(done)
        return report
    }

    /// 后一处也许接着前一处改，一处处改过去，再合成一段。
    private static func edits(_ group: [Suggestion], in text: String) throws -> [TextEdit] {
        var now = text
        for one in group { now = try Edits.apply([one.edit(in: now)], to: now) }
        let (old, new) = (Array(text.utf16), Array(now.utf16))
        func isInside(_ units: [UInt16], _ at: Int) -> Bool { at > 0 && at < units.count && UTF16.isTrailSurrogate(units[at]) }
        var (head, tail) = (0, 0)
        while head < min(old.count, new.count), old[head] == new[head] { head += 1 }
        while isInside(old, head) || isInside(new, head) { head -= 1 }
        while tail < min(old.count, new.count) - head, old[old.count - 1 - tail] == new[new.count - 1 - tail] { tail += 1 }
        while isInside(old, old.count - tail) || isInside(new, new.count - tail) { tail -= 1 }
        return head == old.count && old.count == new.count ? [] : [TextEdit(range: head..<old.count - tail, text: String(decoding: new[head..<new.count - tail], as: UTF16.self))]
    }

    private func make(_ one: Suggestion, _ text: String, _ report: inout ReplaceReport) async throws {
        let path = try Paths.check(Paths.isDoc(one.path) ? one.path : one.path + ".md")
        // 提议的时候还没有，点的时候也许已经有了。
        if try await folder(one.place).run({ $0.item(path) }) != nil { throw Trouble(.exists, "“\(Paths.name(path))”已经有了") }
        let card = try await create(in: one.place, folder: Paths.folder(path), name: Paths.stem(path), text: text)
        report.changed.append(.init(place: one.place, path: card.path, doc: card.id, count: 1))
        report.undo.append(.init(place: one.place, doc: card.id, version: Folder.version(Data(text.utf8)), edits: [], isNew: true))
    }

    /// 刚新建的那几篇，没人动过就收走。
    func unmake(_ steps: [ReplaceReport.Undo]) async -> ReplaceReport {
        var report = ReplaceReport()
        for step in steps {
            let path = records.catalog.known(step.doc)?.path ?? ""
            do {
                let now = try await open(step.doc, quietly: true)
                guard now.version == step.version else { throw Trouble(.other, "后来又改过") }
                try await trash(step.doc)
                report.changed.append(.init(place: step.place, path: path, doc: step.doc, count: 1))
            } catch {
                report.stuck.append(step)
                report.skipped.append(.init(place: step.place, path: path, why: Trouble.of(error, "“\(Paths.name(path))”").message))
            }
        }
        return report
    }
}

extension ReplaceReport {
    /// 接着又写了一批，并在一起，撤销时从后往前退。
    public mutating func add(_ more: ReplaceReport) {
        changed += more.changed
        skipped += more.skipped
        undo = more.undo + undo
        stuck += more.stuck
    }

    /// 撤销了一回，还写着的那些，后面还能再撤。都撤掉了就是空的。
    public func left(after back: ReplaceReport) -> ReplaceReport? {
        guard !back.stuck.isEmpty else { return nil }
        var out = ReplaceReport()
        (out.undo, out.changed) = (back.stuck, changed.filter { one in back.stuck.contains { $0.doc == one.doc } })
        return out
    }

    /// 这一处写进去了，还没撤掉。
    public func holds(_ one: Suggestion) -> Bool {
        let isNew = if case .create = one.kind { true } else { false }, path = Paths.isDoc(one.path) ? one.path : one.path + ".md"
        return undo.contains { step in step.place == one.place && step.isNew == isNew && changed.contains { $0.doc == step.doc && [one.path, path].contains($0.path) } }
    }
}
