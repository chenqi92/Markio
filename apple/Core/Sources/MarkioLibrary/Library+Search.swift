import Foundation
import MarkioText

/// 从目录和索引里查。
extension Library {
    /// 正文里写的目标对应哪个文件。
    public func locate(_ target: String, from id: DocID) async throws -> String? {
        if let file = file(id) {
            return Links.places(target, from: file.url.lastPathComponent).first { (try? Paths.check($0)) != nil && FileManager.default.isReadableFile(atPath: file.beside($0).path(percentEncoded: false)) }
        }
        guard let row = records.catalog.row(id) else { throw Self.gone }
        if target.isEmpty { return row.path }
        // 多数是照着相对位置写的，直接去看一眼最快，也不用等名单。
        let spots = Links.places(target, from: row.path).filter { (try? Paths.check($0)) != nil }
        if let spot = try await folder(row.place).run({ folder in spots.first { folder.item($0) != nil } }) { return spot }
        return try await resolve(target, from: row).first
    }

    /// 正文里写的链接指向哪几篇，近的在前。
    public func follow(_ target: String, from id: DocID) async throws -> [DocCard] {
        if file(id) != nil { return [] }
        guard let row = records.catalog.row(id) else { throw Self.gone }
        return try await resolve(target, from: row).compactMap { path in
            records.catalog.row(at: path, in: row.place).flatMap { records.catalog.card($0.id) }
        }
    }

    private func resolve(_ target: String, from row: Catalog.Row) async throws -> [String] {
        let found = Links.resolve(target, from: row.path, in: records.catalog.links(in: row.place))
        if !found.isEmpty || sites[row.place]?.isSurveyed == true { return found }
        // 刚打开应用，附件的名单还没有。
        try await surveyed(row.place)
        return Links.resolve(target, from: row.path, in: records.catalog.links(in: row.place))
    }

    /// 问索引。它坏了会自己重新建，`waiting` 是要等它建好再问一遍。
    func ask<T: Sendable>(waiting: Bool = false, _ work: @escaping @Sendable (Index) throws -> T) async throws -> T {
        let ask = { [index = records.index] in
            // 查得久也不挡着别人开、存；专用高优先级读队列避免被后台整库扫描任务挤在全局队列后面。
            try await withCheckedThrowingContinuation { done in
                index.readingQueue.async { done.resume(with: Result { try work(index) }) }
            }
        }
        do {
            let found = try await ask()
            guard records.index.takeEmptied() else { return found }
        } catch let failure as Database.Failure {
            _ = records.index.takeEmptied()
            if !waiting { throw Trouble(.other, "搜索暂时用不了：\(failure.say)") }
        }
        let places = places.map(\.id)
        if waiting {
            for place in places { try? await survey(place) }
        } else {
            for place in places { Task { try? await self.survey(place) } }
        }
        do { return try await ask() } catch let failure as Database.Failure { throw Trouble(.other, "搜索暂时用不了：\(failure.say)") }
    }

    // MARK: 查

    public func search(_ query: String, in place: Place.ID? = nil, limit: Int = 50) async throws -> [Found] { try await search(query, in: place, within: nil, limit: limit) }

    /// 只在这几篇里找。先限定再取，别处写得再多也挤不掉。
    package func search(_ query: String, in place: Place.ID? = nil, within ids: Set<DocID>?, limit: Int) async throws -> [Found] {
        let words = query.split(whereSeparator: \.isWhitespace).map { Fold(String($0)) }.filter { !$0.isEmpty }
        let hits = try await ask { try $0.search(query, in: place, within: ids.map { ids in { ids.contains($0) } }, limit: limit) }
        var decodedCache: [DocID: String?] = [:]
        var out: [Found] = []
        out.reserveCapacity(hits.count)
        for hit in hits {
            guard let card = records.catalog.card(hit.doc) else { continue }
            guard let block = hit.block else {
                out.append(Found(card: card, snippet: card.excerpt, marks: [], range: nil))
                continue
            }
            let exact: Range<Int>?
            if let lead = block.lead,
               let first = block.marks.min(by: { $0.lowerBound < $1.lowerBound }) {
                exact = (block.range.lowerBound + lead + first.lowerBound)..<(block.range.lowerBound + lead + first.upperBound)
            } else {
                let raw: String?
                if let cached = decodedCache[card.id] {
                    raw = cached
                } else {
                    let folder = try? self.folder(card.place)
                    let path = card.path
                    let loaded: String? = if let folder {
                        try? await folder.run { try MarkioText.TextCodec.decode($0.read(path)).text }
                    } else {
                        nil
                    }
                    decodedCache[card.id] = loaded
                    raw = loaded
                }
                exact = raw.flatMap { Self.exactMatchRange(in: $0, block: block.range, words: words) }
            }
            out.append(Self.found(card, block, at: block.range, wordRange: exact))
        }
        return out
    }

    /// 把命中的那一段落回到原文里具体那几个字的 UTF-16 区间（跨过 `**` 等行内记号也能对准），不把整段都标亮。
    private static func exactMatchRange(in raw: String, block: Range<Int>, words: [Fold]) -> Range<Int>? {
        guard !words.isEmpty else { return nil }
        let ns = raw as NSString
        let clamped = block.clamped(to: 0..<ns.length)
        guard !clamped.isEmpty else { return nil }
        let slice = ns.substring(with: NSRange(clamped))
        let direct = Fold(slice)
        if let first = words.flatMap({ direct.ranges(of: $0) }).min(by: { $0.lowerBound < $1.lowerBound }) {
            return (clamped.lowerBound + first.lowerBound)..<(clamped.lowerBound + first.upperBound)
        }
        // 词中间夹着 `**`、`_`、`~`、`` ` ``、`=` 时，剥掉行内记号再映射回原文 UTF-16 位置。
        var cleanScalars = String.UnicodeScalarView()
        var startMap: [Int] = []
        var endMap: [Int] = []
        var utf16At = 0
        for scalar in slice.unicodeScalars {
            let width = scalar.value > 0xFFFF ? 2 : 1
            let nextAt = utf16At + width
            defer { utf16At = nextAt }
            switch scalar {
            case "*", "_", "~", "`", "=":
                continue
            default:
                cleanScalars.append(scalar)
                for offset in 0..<width {
                    startMap.append(utf16At + offset)
                    endMap.append(utf16At + offset + 1)
                }
            }
        }
        let cleanFold = Fold(String(cleanScalars))
        guard let mapped = words.flatMap({ cleanFold.ranges(of: $0) }).min(by: { $0.lowerBound < $1.lowerBound }),
              mapped.lowerBound < startMap.count,
              mapped.upperBound - 1 < endMap.count,
              mapped.upperBound > mapped.lowerBound
        else { return nil }
        return (clamped.lowerBound + startMap[mapped.lowerBound])..<(clamped.lowerBound + endMap[mapped.upperBound - 1])
    }

    public func backlinks(to id: DocID) async throws -> [Found] {
        if file(id) != nil { return [] }
        guard let row = records.catalog.known(id), !row.isGone else { throw Self.gone }
        let tails = Set(([row.path] + (records.catalog.row(id)?.aliases ?? [])).map(Index.tail))
        let mentions = try await ask { try $0.mentions(of: tails, in: row.place) }
        let names = records.catalog.links(in: row.place)
        var known = [String: Bool]()
        return mentions.compactMap { mention -> Found? in
            guard mention.doc != id, let card = records.catalog.card(mention.doc) else { return nil }
            // 光名字一样不算，要真的指过来。
            let key = "\(card.path)\n\(mention.target)"
            let isHere = known[key] ?? Links.resolve(mention.target, from: card.path, in: names).contains(row.path)
            known[key] = isHere
            guard isHere else { return nil }
            guard let block = mention.block else { return Found(card: card, snippet: mention.target, marks: [], range: mention.range) }
            return Self.found(card, block, at: mention.range)
        }.sorted { a, b in
            let (new, old) = (a.card.modified.timeIntervalSinceReferenceDate, b.card.modified.timeIntervalSinceReferenceDate)
            return new == old ? (a.card.path, a.range?.lowerBound ?? 0) < (b.card.path, b.range?.lowerBound ?? 0) : new > old
        }
    }

    public func tags() async throws -> [TagCount] { try await ask { try $0.tags() } }

    /// 只数这几篇里的。
    package func tags(within ids: Set<DocID>) async throws -> [TagCount] { try await ask { try $0.tags { ids.contains($0) } } }

    public func docs(tagged tag: String) async throws -> [DocCard] {
        let ids = Set(try await ask { try $0.docs(tagged: tag) })
        return records.catalog.cards(in: nil).filter { ids.contains($0.id) }
    }

    public func todos() async throws -> [Todo] {
        let all = try await ask { try $0.todos() }
        return records.catalog.cards(in: nil).flatMap { card in (all[card.id] ?? []).map { Todo(card: card, text: $0.text, mark: $0.mark) } }
    }

    /// 太长的段落只留第一处命中的前后。
    private static func found(_ card: DocCard, _ block: Index.Passage, at range: Range<Int>, wordRange: Range<Int>? = nil) -> Found {
        let (before, most) = (24, 160)
        let text = Array(block.text.utf16)
        let marks = block.marks.sorted { $0.lowerBound < $1.lowerBound }
        var start = max(0, (marks.first?.lowerBound ?? 0) - before)
        if start < 8 || text.count <= most { start = 0 }
        var end = min(text.count, start + most)
        // 别把一个字从中间切开。
        if start > 0, UTF16.isTrailSurrogate(text[start]) { start += 1 }
        if end < text.count, UTF16.isTrailSurrogate(text[end]) { end -= 1 }
        let lead = start > 0 ? "…" : ""
        let snippet = lead + String(decoding: text[start..<end], as: UTF16.self) + (end < text.count ? "…" : "")
        let shown = marks.compactMap { mark -> Range<Int>? in
            guard mark.lowerBound >= start, mark.upperBound <= end else { return nil }
            return mark.lowerBound - start + lead.utf16.count..<mark.upperBound - start + lead.utf16.count
        }
        return Found(card: card, snippet: snippet.replacingOccurrences(of: "\n", with: " "), marks: shown, range: range, wordRange: wordRange)
    }
}
