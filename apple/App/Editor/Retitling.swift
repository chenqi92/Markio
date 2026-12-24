import MarkioLibrary
import MarkioText
import SwiftUI

/// 要给哪个标题换说法。
struct RetitleAsk: Identifiable, Equatable {
    var doc: DocID
    /// 第几个标题，原来叫什么。
    var at: Int
    var old: String
    /// 正文里已经改好了，这是改之前的那些标题。
    var was: [Heading]?
    /// 有几处链接还指着旧名字。
    var links = 0
    var id: String { "\(doc)#\(at)" }
}

/// 标题换说法：打新的名字，下面列出指着它的链接要怎么改，点了才写。
struct RetitleSheet: View {
    let ask: RetitleAsk
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var plan: Retitling?
    @State private var leaving: Set<Retitling.Line.ID> = []
    @State private var trouble: String?
    @State private var report: ReplaceReport?
    @State private var isWriting = false
    @FocusState private var isNaming: Bool

    private var isTyped: Bool { ask.was != nil }
    private var clean: String { name.trimmingCharacters(in: .whitespacesAndNewlines) }
    private var links: Int { plan?.files.reduce(0) { $0 + $1.lines.count { !$0.isHeading && !leaving.contains($0.id) } } ?? 0 }

    var body: some View {
        NavigationStack {
            List {
                if !isTyped, report == nil {
                    Section { TextField("标题", text: $name).focused($isNaming).themed(.ui, 15.5).onSubmit(apply).accessibilityIdentifier("retitle.name") }
                        .listRowBackground(skin.color(.page))
                }
                if let report { done(report) } else {
                    if let trouble { Text(trouble).themed(.ui, 14, .bad).listRowBackground(skin.color(.page)) }
                    ForEach(plan?.files ?? []) { file in
                        let lines = file.lines.filter { !$0.isHeading }
                        if !lines.isEmpty { Section { ForEach(lines) { row($0) } } header: { Text(file.path).themed(.ui, 12.5, weight: 600, .ink2).textCase(nil).lineLimit(1).truncationMode(.middle) } }
                    }
                    if let left = plan?.left, !left.isEmpty { Section { ForEach(left, id: \.self) { note($0.path, $0.why) } } header: { Text("改不了的").themed(.ui, 12.5, weight: 600, .ink2).textCase(nil) } }
                }
            }
            .listPaper(skin)
            .navigationTitle(report == nil ? "改标题" : "改好了")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                if let report {
                    if report.canUndo { ToolbarItem(placement: .cancellationAction) { Button("撤销", action: undo).disabled(isWriting) } }
                    ToolbarItem(placement: .confirmationAction) { Button("好") { dismiss() } }
                } else {
                    ToolbarItem(placement: .cancellationAction) { Button("取消") { dismiss() } }
                    ToolbarItem(placement: .confirmationAction) { Button(links > 0 ? "改，连同 \(links) 处链接" : "改", action: apply).disabled(!canApply) }
                }
            }
        }
        #if os(macOS)
        .frame(width: 460, height: 420)
        #else
        .presentationDetents([.medium, .large])
        #endif
        .task {
            if name.isEmpty { name = ask.old }
            if !isTyped { isNaming = true }
        }
        .task(id: name) { await look() }
        .interactiveDismissDisabled(isWriting)
    }

    private var canApply: Bool { !isWriting && plan != nil && trouble == nil && (isTyped ? links > 0 : !clean.isEmpty && clean != ask.old) }

    private func row(_ line: Retitling.Line) -> some View {
        let isOn = !leaving.contains(line.id)
        return Button { if isOn { leaving.insert(line.id) } else { leaving.remove(line.id) } } label: {
            HStack(alignment: .firstTextBaseline, spacing: 10) {
                Image(systemName: isOn ? "checkmark.circle.fill" : "circle").foregroundStyle(skin.color(isOn ? .accent : .ink3)).accessibilityHidden(true)
                Text(words(line)).themed(.ui, 14, isOn ? .ink : .ink2).lineLimit(3).frame(maxWidth: .infinity, alignment: .leading)
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isOn ? .isSelected : [])
        .listRowBackground(skin.color(.page))
    }

    /// 旧的划掉，新的标出来。
    private func words(_ line: Retitling.Line) -> AttributedString {
        let units = Array(line.hit.text.utf16), mark = line.hit.marks.first ?? 0..<0
        func part(_ range: Range<Int>) -> AttributedString { AttributedString(String(decoding: units[range], as: UTF16.self)) }
        var (old, new) = (part(mark), AttributedString(line.new))
        (old.strikethroughStyle, old.foregroundColor) = (.single, skin.color(.bad))
        (new.backgroundColor, new.foregroundColor) = (skin.color(.mark), skin.color(.ink))
        return part(0..<mark.lowerBound) + old + new + part(mark.upperBound..<units.count)
    }

    private func note(_ path: String, _ why: String) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(path).themed(.ui, 14).lineLimit(1).truncationMode(.middle)
            Text(why).themed(.ui, 12.5, .ink2)
        }
        .listRowBackground(skin.color(.page))
    }

    @ViewBuilder private func done(_ report: ReplaceReport) -> some View {
        Text(report.changed.isEmpty ? "一处也没改" : "改了 \(report.changed.count) 个文件里的 \(report.count) 处").themed(.ui, 15).listRowBackground(skin.color(.page))
        ForEach(report.skipped, id: \.self) { note($0.path, $0.why) }
    }

    /// 停一下再算，只看不写。
    private func look() async {
        if !isTyped, clean.isEmpty || clean == ask.old { return (plan, trouble) = (nil, nil) }
        if !isTyped { guard (try? await Task.sleep(for: .milliseconds(200))) != nil else { return } }
        await model.store.saveAll()
        do {
            let next = if let was = ask.was { try await model.library.retitling(ask.doc, was: was) } else { try await model.library.retitling(ask.doc, heading: ask.at, to: clean) }
            if !Task.isCancelled { (plan, trouble) = (next, nil) }
        } catch {
            if !Task.isCancelled { (plan, trouble) = (nil, (error as? Trouble)?.message ?? error.localizedDescription) }
        }
    }

    private func apply() {
        guard canApply, let plan else { return }
        work { await model.library.retitle(plan, leaving: leaving) }
    }

    private func undo() {
        guard let report else { return }
        work { await model.library.undo(report) }
    }

    private func work(_ change: @escaping () async -> ReplaceReport) {
        isWriting = true
        Task {
            await model.store.saveAll()
            let last = report, done = await change()
            isWriting = false
            try? await model.refresh()
            // 问过了，不再问第二遍。
            if !done.changed.isEmpty {
                for editor in model.store.editors([ask.doc]) {
                    editor.forgetTitles()
                    // 标题是从这里改的，大纲还没跟上，等它跟上了再记。
                    if !isTyped { editor.titles = nil }
                }
            }
            // 撤销完就收起来，有没撤成的才留着说。
            if last != nil, done.skipped.isEmpty { return dismiss() }
            // 一个链接都没有的，改完不用再说一遍。
            if last == nil, done.skipped.isEmpty, done.count <= 1, !isTyped { return dismiss() }
            report = done
        }
    }
}

extension AppModel {
    /// 改第几个标题。大纲也许比正文慢一点，对不上就不开。
    func retitle(_ editor: Editor, at: Int) {
        let now = analyze(editor.draft.text).headings
        guard now.indices.contains(at), editor.headings.indices.contains(at), now[at].text == editor.headings[at].text else { return }
        retitling = RetitleAsk(doc: editor.doc, at: at, old: now[at].text)
    }
}

/// 正文里直接改了标题的说法，指着旧名字的链接就断了。存好了、光标也离开那一行了，再问要不要跟着改。
extension Editor {
    /// 光标停在哪个标题上。
    var titleHere: Int? {
        guard let place = caret.place else { return nil }
        return headings.firstIndex { $0.range.lowerBound <= place && place <= $0.range.upperBound }
    }

    func watchTitles() {
        waitsForTitles = false
        guard !isLocked, !card.isLoose, modes.contains(.page) else { return }
        guard let was = titles, was.count == headings.count else { return forgetTitles() }
        let changed = zip(was, headings).enumerated().filter { $0.element.0.text != $0.element.1.text }.map(\.offset)
        // 一次改了好几个，认不出谁是谁。
        guard changed.count == 1 else { return forgetTitles() }
        let at = changed[0], now = headings
        guard draft.text == saved.text, titleHere != at else { return waitsForTitles = true }
        askingTitles?.cancel()
        askingTitles = Task {
            let plan = try? await model.library.retitling(doc, was: was)
            guard !Task.isCancelled, headings == now, let plan else { return }
            if plan.links > 0 { offer = RetitleAsk(doc: doc, at: at, old: was[at].text, was: was, links: plan.links) } else { forgetTitles() }
        }
    }

    /// 从现在这些标题起重新看。
    func forgetTitles() {
        askingTitles?.cancel()
        (titles, offer) = (headings, nil)
    }
}

/// 问的那一句，在正文底下，不挡着写。
struct TitleOffer: View {
    let editor: Editor
    let offer: RetitleAsk
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        HStack(spacing: 12) {
            Text("\(offer.links) 处链接还指着“\(offer.old)”").themed(.ui, 13.5).lineLimit(1).truncationMode(.middle)
            Spacer(minLength: 0)
            Button("跟着改…") { model.retitling = offer }.buttonStyle(.borderedProminent).controlSize(.small).tint(skin.color(.accent))
            Button("不改", systemImage: "xmark") { editor.forgetTitles() }.labelStyle(.iconOnly).buttonStyle(.plain).foregroundStyle(skin.color(.ink2))
        }
        .padding(.leading, 14).padding(.trailing, 12).padding(.vertical, 8)
        .background(skin.color(.raised), in: .rect(cornerRadius: skin.shape.radius))
        .overlay { RoundedRectangle(cornerRadius: skin.shape.radius).strokeBorder(skin.color(.line), lineWidth: 1) }
        .frame(maxWidth: 520).padding(.horizontal, 12).padding(.vertical, 8)
    }
}
