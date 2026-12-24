import Foundation

/// 带走几篇：抄出去的有哪些文件、各放在哪里、链接怎么写，离开这个资料库也看得到。规则和用例在 `dialect/handoff.json`，几端一样。
///
/// 只算，不碰磁盘。原来的一个字都不动，改的都是抄出去的那份。
public struct Handoff: Sendable {
    public enum Why: String, Sendable {
        /// 找不到这个文件。
        case missing
        /// 网上的图片，不去下载。
        case network
        /// 指着一篇没有一起带走的。
        case doc
        /// 新的写法写进去就不成链接了，留着原样。
        case unwritable
    }

    /// 没带上的一处。
    public struct Left: Hashable, Sendable {
        /// 写在哪一篇里，原文怎么写的。
        public var path: String
        public var link: String
        public var why: Why
    }

    /// 要抄的一个文件。
    public struct Copy: Hashable, Sendable {
        public var from: String
        public var to: String
        public var isDoc: Bool
    }

    /// 文档在前，照给出来的次序；然后是附件。
    public private(set) var copies: [Copy] = []
    public private(set) var left: [Left] = []
    /// 去掉了几块账号。
    public private(set) var secrets = 0

    private var texts: [String: String] = [:]
    private var headings: [String: HeadingIndex] = [:]
    private var anchors: [String: [String]] = [:]
    private var goals: [String: String] = [:]
    private let files: Links.Catalog

    /// `docs` 是选中的几篇。嵌在里面的文档总是一起带，`withLinked` 是它们链接到的也带上，只带一层。
    /// `read` 给一篇的全文，读不到就是空的，当作没有。
    public init(_ docs: [String], withLinked: Bool = false, in files: Links.Catalog, read: (String) throws -> String?) rethrows {
        self.files = files
        var (order, assets, rest) = ([String](), [String](), docs.map { (path: $0, isChosen: true) })
        rest.reverse()
        while let (path, isChosen) = rest.popLast() {
            guard texts[path] == nil, let text = try read(path) else { continue }
            let found = analyze(text), index = HeadingIndex(found.headings)
            (texts[path], headings[path], anchors[path]) = (text, index, found.headings.map(\.anchor))
            order.append(path)
            var next: [(path: String, isChosen: Bool)] = []
            for link in found.links where !link.isExternal && !link.target.isEmpty {
                guard let goal = goal(link, from: path) else { continue }
                if !Links.isDoc(goal) { if !assets.contains(goal) { assets.append(goal) } } else if link.kind == .embed || withLinked && isChosen { next.append((goal, link.kind == .embed && isChosen)) }
            }
            rest += next.reversed()
        }
        place(order, assets)
        for path in order { left += rewrite(path, without: []).left }
        secrets = order.reduce(0) { $0 + analyze(texts[$1]!).blocks.count { $0.kind == .credential } }
    }

    /// 抄出去的这一篇写成什么样。`without` 是去掉不带的附件，指着它的留着原样。
    public func text(of path: String, without: Set<String> = []) -> String { rewrite(path, without: without).text }

    /// 有几个同名的，带走眼前看到的那一个。
    private func goal(_ link: Link, from path: String) -> String? { Links.resolve(link.target, from: path, in: files).first }

    // MARK: 放在哪里

    /// 选中的几篇共同的那一层往下照原样放，外面的附件放进一个文件夹。
    private mutating func place(_ docs: [String], _ assets: [String]) {
        var top = docs.first.map(Links.folder) ?? ""
        for path in docs { while !top.isEmpty, !path.hasPrefix(top + "/") { top = Links.folder(of: top) } }
        var used = Set<String>()
        func put(_ path: String, _ goal: String, _ isDoc: Bool) {
            let folder = Links.folder(of: goal), name = Links.name(of: goal), dot = name.lastIndex(of: ".") ?? name.endIndex
            var (now, serial) = (goal, 1)
            while !used.insert(Links.key(now)).inserted {
                serial += 1
                let next = "\(name[..<dot]) \(serial)\(name[dot...])"
                now = folder.isEmpty ? next : "\(folder)/\(next)"
            }
            goals[path] = now
            copies.append(Copy(from: path, to: now, isDoc: isDoc))
        }
        func inside(_ path: String) -> String? { top.isEmpty ? path : path.hasPrefix(top + "/") ? String(path.dropFirst(top.count + 1)) : nil }
        for path in docs { put(path, inside(path)!, true) }
        // 照原样放得下的先放，外面来的再去找空名字。
        for path in assets { if let goal = inside(path) { put(path, goal, false) } }
        for path in assets where inside(path) == nil { put(path, "附件/" + Links.name(of: path), false) }
    }

    // MARK: 链接怎么写

    private func rewrite(_ path: String, without: Set<String>) -> (text: String, left: [Left]) {
        let text = texts[path]!, units = text.units, found = analyze(text), here = goals[path]!
        var (left, wanted) = ([Left](), [Int: String]())
        func leave(_ link: Link, _ why: Why) { left.append(Left(path: path, link: String(units: units[link.range]), why: why)) }
        for (at, link) in found.links.enumerated() {
            if link.isExternal { if link.kind == .image || link.kind == .embed { leave(link, .network) }; continue }
            if link.target.isEmpty { if link.kind == .wiki || link.kind == .embed { wanted[at] = path }; continue }
            guard let goal = goal(link, from: path) else { leave(link, .missing); continue }
            guard goals[goal] != nil else { leave(link, Links.isDoc(goal) ? .doc : .missing); continue }
            if !without.contains(goal) { wanted[at] = goal }
        }
        let cuts = Secrets.cuts(found, units)
        func edits(_ isCareful: Bool, _ only: Set<Int>) -> [TextEdit] {
            var out: [Range<Int>: TextEdit] = [:]
            for (at, goal) in wanted where only.contains(at) {
                let fresh = edit(found.links[at], to: goal, from: here, units, isCareful)
                out[fresh.range] = fresh
            }
            return (out.values + cuts).sorted { $0.range.lowerBound > $1.range.lowerBound }
        }
        /// 该指到的都指到了，别的一个没变。
        func isRight(_ text: String, _ only: Set<Int>) -> Bool {
            let now = analyze(text).links
            return now.count == found.links.count && now.enumerated().allSatisfy { at, link in
                guard only.contains(at), let goal = wanted[at] else { return link.target == found.links[at].target && link.anchor == found.links[at].anchor }
                if goal == path, link.target.isEmpty { return true }
                return Links.join(Links.folder(of: here), Target.decode(link.target)).map { Links.isSame($0, goals[goal]!) } ?? false
            }
        }
        let all = Set(wanted.keys)
        for isCareful in [false, true] {
            let now = Edits.put(edits(isCareful, all), in: units)
            if isRight(now, all) { return (now, left) }
        }
        // 有一处写进去就不成链接了，那就一处处来，写不了的留着原样。
        var good = Set<Int>()
        for at in all.sorted() {
            if isRight(Edits.put(edits(true, good.union([at])), in: units), good.union([at])) { good.insert(at) } else { leave(found.links[at], .unwritable) }
        }
        return (Edits.put(edits(true, good), in: units), left)
    }

    private func edit(_ link: Link, to goal: String, from here: String, _ text: [UInt16], _ isCareful: Bool) -> TextEdit {
        let place = LinkPlace(link, in: text), relative = Links.relative(to: goals[goal]!, from: here)
        let safe = Target.hasScheme(relative) ? "./" + relative : relative
        guard place == .wiki else { return TextEdit(range: link.targetRange, text: place.write(safe, like: String(units: text[link.targetRange]), isCareful: isCareful)) }
        // 双链别的软件不一定认，写成普通的链接。
        let isPicture = link.kind == .embed && !Links.isDoc(goal), isSelf = link.target.isEmpty
        var label = link.label ?? (isPicture ? "" : isSelf ? link.anchor ?? "" : link.target + (link.anchor.map { "#" + $0 } ?? ""))
        // `|300` 是多宽，不是说明。
        if isPicture, !label.isEmpty, label.unicodeScalars.allSatisfy({ ("0"..."9").contains($0) || $0 == "x" }) { label = "" }
        var to = isSelf ? "" : LinkPlace.bare.write(safe, like: "", isCareful: isCareful)
        if !isPicture, let anchor = link.anchor, !anchor.hasPrefix("^") {
            let known = headings[goal]?.find(anchor).map { anchors[goal]![$0] }
            to += "#" + LinkPlace.bare.write(known ?? Anchors.slug(anchor), like: "", isCareful: isCareful)
        }
        return TextEdit(range: link.range, text: "\(isPicture ? "!" : "")[\(Links.caption(label))](\(to))")
    }
}

/// 账号块只给自己看，要给出去的那一份里没有。
public enum Secrets {
    /// 去掉账号块，和去掉了几块。没有的原样还回来。
    public static func strip(_ text: String) -> (text: String, count: Int) {
        let units = text.units, cuts = cuts(analyze(text), units)
        return cuts.isEmpty ? (text, 0) : (Edits.put(cuts.sorted { $0.range.lowerBound > $1.range.lowerBound }, in: units), cuts.count)
    }

    static func cuts(_ found: Analysis, _ text: [UInt16]) -> [TextEdit] {
        found.blocks.filter { $0.kind == .credential }.map { TextEdit(range: withBlanks(after: $0.range, text), text: "") }
    }

    /// 去掉一块，连同后面空着的几行，不留一大片空白。
    private static func withBlanks(after range: Range<Int>, _ text: [UInt16]) -> Range<Int> {
        var (end, at) = (range.upperBound, range.upperBound)
        while at < text.count, isSpace(text[at]) || text[at] == 10 || text[at] == 13 {
            at += 1
            if text[at - 1] == 10 || text[at - 1] == 13 { end = at }
        }
        return range.lowerBound..<(at == text.count ? at : end)
    }
}
