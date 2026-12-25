import Foundation

/// 解析一篇文档。账号块只留下位置，内容不会出现在结果的任何地方。
public func analyze(_ text: String) -> Analysis {
    let document = Document(text)
    return document.read { Analyzer(document, $0).analysis }
}

/// 从一篇文档里取出标题、链接、标签、任务和内容块。
struct Analyzer {
    private(set) var analysis = Analysis()
    private let text: Units
    private var anchors = Anchors()
    /// 引用式链接的目标写在哪里。
    private var places: [String: Range<Int>] = [:]

    /// 正在哪个小节里。
    private var section: Int?
    /// 离得最近的容器决定段落算哪一类。
    private var container: Block.Kind?
    /// 进容器之前的状态，出来时还原。
    private var frames: [(stop: Int, section: Int?, container: Block.Kind?)] = []

    init(_ document: Document, _ text: Units) {
        self.text = text
        for (chunk, start) in zip(document.chunks, document.starts) {
            for it in chunk.definitions where places[it.name] == nil {
                places[it.name] = start + it.place.lowerBound..<start + it.place.upperBound
            }
        }
        if let front = document.front { read(front) }
        for (chunk, start) in zip(document.chunks, document.starts) where !chunk.nodes.isEmpty { read(chunk, start) }
    }

    private mutating func read(_ front: Front) {
        analysis.front = front.matter
        analysis.tags = front.tags(in: text).compactMap { item in Tags.normalize(item.text).map { Tag(name: $0, range: item.inner) } }
        // 题目按原文取，`title: 2026` 也是题目。
        guard let entry = front.entry("title") else { return }
        let title = switch entry.value {
        case .text(let title): title.trimmed
        case .number, .bool: text.string(entry.valueRange.lowerBound, entry.valueRange.upperBound)
        default: ""
        }
        if !title.isEmpty { analysis.title = title }
    }

    private mutating func read(_ chunk: Chunk, _ start: Int) {
        let local = Units(text.base + start, count: chunk.length)
        var plain = PlainText(chunk, local)
        /// 到这个下标为止都在链接的文字里，那里的井号不算标签；都在图片的说明里，再套的图不会显示。
        var linkStop = 0, imageStop = 0
        frames.removeAll(keepingCapacity: true)
        for at in chunk.nodes.indices {
            while let frame = frames.last, frame.stop <= at {
                (section, container) = (frame.section, frame.container)
                frames.removeLast()
            }
            let node = chunk.nodes[at], stop = Int(node.stop)
            switch node.kind {
            case .quote: enter(stop, .quote)
            case .callout: enter(stop, .callout)
            case .footnote: enter(stop, .footnote)
            case .item: enter(stop, .listItem)
            case .task(let isDone):
                enter(stop, .listItem)
                addTask(chunk, at, isDone, start, &plain)
            case .heading(let level): addHeading(node, at, Int(level), start, &plain)
            case .link:
                let link = chunk.links[Int(node.from)]
                addLink(link, node, start, isNested: at < imageStop) { plain.string(of: at) }
                linkStop = max(linkStop, stop)
                if link.kind == .image { imageStop = max(imageStop, stop) }
            case .text where at >= linkStop:
                Tags.scan(text, start + Int(node.start), start + Int(node.end)) { range in
                    analysis.tags.append(Tag(name: text.string(range.lowerBound + 1, range.upperBound), range: range))
                }
            case .htmlSpan: addHTMLLinks(node, start)
            case .html:
                addBlock(.html, chunk.read(node, in: local) { HTMLScan.words($0, 0, $0.count) }, node, start)
                addHTMLLinks(node, start)
            case .table: addBlock(.table, plain.string(of: at), node, start)
            case .code, .indented: addBlock(.code, plain.string(of: at), node, start)
            case .math: addBlock(.math, plain.string(of: at), node, start)
            case .diagram: addBlock(.diagram, plain.string(of: at), node, start)
            case .credential: addBlock(.credential, "", node, start)
            case .blockId:
                let name = chunk.names[Int(node.from)]
                if !analysis.blocks.isEmpty, analysis.blocks[analysis.blocks.count - 1].id == nil {
                    analysis.blocks[analysis.blocks.count - 1].id = name
                }
            case .paragraph, .calloutTitle:
                let text = plain.string(of: at)
                if chunk.isFormula(at) {
                    addBlock(.math, text.trimmed, node, start)
                } else {
                    addBlock(container ?? .paragraph, text, node, start, id: Self.blockId(in: chunk, at: at, local: local))
                }
            default: break
            }
        }
        if let first = frames.first { (section, container) = (first.section, first.container) }
    }

    private static func blockId(in chunk: Chunk, at: Int, local: Units) -> String? {
        let stop = Int(chunk.nodes[at].stop)
        var k = at + 1
        while k < stop {
            if chunk.nodes[k].kind == .blockIdSpan {
                let id = chunk.read(chunk.nodes[k], in: local) { $0.string(0, $0.count) }
                if !id.isEmpty { return id }
            }
            k += 1
        }
        return nil
    }

    private mutating func enter(_ stop: Int, _ kind: Block.Kind) {
        frames.append((stop, section, container))
        container = kind
    }

    /// 结尾的空白不算。
    private func trimmed(_ from: Int, _ to: Int) -> Range<Int> {
        var to = to
        while to > from {
            let (scalar, width) = text.scalar(before: to)
            guard scalar.isWhite else { break }
            to -= width
        }
        return from..<to
    }

    private mutating func addBlock(_ kind: Block.Kind, _ words: String, _ node: Node, _ start: Int, id: String? = nil) {
        let range = trimmed(start + Int(node.start), start + Int(node.end))
        analysis.blocks.append(Block(kind: kind, text: words, section: section, range: range, id: id))
    }

    private mutating func addHeading(_ node: Node, _ at: Int, _ level: Int, _ start: Int, _ plain: inout PlainText) {
        let words = plain.string(of: at), anchor = anchors.assign(plain.string(of: at, isAnchor: true))
        let title = words.trimmed
        // 引用、列表里的标题不是这篇的结构，不拿来当题目。
        if level == 1, frames.isEmpty, analysis.title == nil, !title.isEmpty { analysis.title = title }
        section = analysis.headings.count
        let range = trimmed(start + Int(node.start), start + Int(node.end))
        analysis.headings.append(Heading(level: level, text: words, anchor: anchor, range: range))
        let local = Units(text.base + start, count: plain.chunk.length)
        addBlock(.heading, words, node, start, id: Self.blockId(in: plain.chunk, at: at, local: local))
    }

    /// 任务的文字只取它自己那一段，不含下面的子任务。
    private mutating func addTask(_ chunk: Chunk, _ at: Int, _ isDone: Bool, _ start: Int, _ plain: inout PlainText) {
        let node = chunk.nodes[at], mark = start + Int(node.from)
        // 方括号后面可能什么都没写。
        var words = "", end = mark + 2
        if at + 1 < Int(node.stop) {
            switch chunk.nodes[at + 1].kind {
            case .paragraph, .heading: (words, end) = (plain.string(of: at + 1), start + Int(chunk.nodes[at + 1].end))
            default: break
            }
        }
        let range = trimmed(start + Int(node.start), end)
        analysis.tasks.append(TaskItem(isDone: isDone, text: words, range: range, mark: mark..<mark + 1))
    }

    private mutating func addLink(_ link: LinkNode, _ node: Node, _ start: Int, isNested: Bool, words: () -> String) {
        let label: String? = switch link.kind {
        case .wiki, .embed: link.label
        case .auto: nil
        // 一层套一层时每层都取一遍文字会越来越慢。
        case .image where isNested: nil
        case .markdown, .image: words()
        }
        let place = link.definition.map { places[$0] ?? 0..<0 } ?? start + link.place.lowerBound..<start + link.place.upperBound
        analysis.links.append(
            Link(
                kind: link.kind, target: link.target.path, anchor: link.target.anchor,
                label: label.flatMap { $0.trimmed.isEmpty ? nil : $0 },
                range: start + Int(node.start)..<start + Int(node.end), targetRange: place, isExternal: link.target.isExternal))
    }

    private mutating func addHTMLLinks(_ node: Node, _ start: Int) {
        HTMLScan.links(text, start + Int(node.start), start + Int(node.end)) { analysis.links.append($0) }
    }
}

extension Chunk {
    /// 整段只有一个 `$$…$$`。
    func isFormula(_ at: Int) -> Bool {
        guard nodes[at].kind == .paragraph, Int(nodes[at].stop) == at + 2 else { return false }
        return nodes[at + 1].kind == .mathSpan(isDisplay: true)
    }
}
