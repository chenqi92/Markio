import MarkioAssist
import MarkioText
import SwiftUI

/// 做的那件事，在选中的字旁边。写着的时候看得见字一点点出来，写完了旧字新字对着标。
struct JobCard: View {
    let run: JobRun
    let most: CGFloat
    @Environment(\.skin) private var skin
    @FocusState private var isTyping: Bool

    #if os(macOS)
    private static let size: CGFloat = 13.5, tap: CGFloat = 24
    #else
    private static let size: CGFloat = 15, tap: CGFloat = 44
    #endif

    var body: some View {
        VStack(spacing: 0) {
            head
            if run.stage == .asking || run.job.needsWords { order }
            words
            if let note { Text(note).themed(.ui, Self.size - 1.5, .ink2).frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 14).padding(.bottom, 8).accessibilityIdentifier("job-note") }
            foot
        }
        .background(skin.color(.raised), in: shape)
        .overlay { shape.strokeBorder(skin.color(.line), lineWidth: max(0.5, skin.lineWidth)) }
        .shadow(color: .black.opacity(0.14), radius: 14, y: 5)
        .accessibilityElement(children: .contain).accessibilityIdentifier("job")
        .onAppear { isTyping = run.stage == .asking }
    }

    private var shape: RoundedRectangle { RoundedRectangle(cornerRadius: min(12, max(4, skin.shape.radius))) }

    // MARK: 头上一行

    private var head: some View {
        HStack(spacing: 8) {
            Text(run.job.name).themed(.ui, Self.size, weight: 600)
            if run.job.needsLanguage {
                Menu {
                    Picker("翻成", selection: .init { run.language } set: { run.speak($0) }) { ForEach(Mind.catalogue.languages, id: \.self) { Text($0).tag($0) } }.pickerStyle(.inline).labelsHidden()
                } label: {
                    HStack(spacing: 4) {
                        Text(run.language)
                        Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold)).accessibilityHidden(true)
                    }
                    .themed(.ui, Self.size, .ink2).contentShape(.rect)
                }
                .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden).fixedSize().accessibilityLabel("翻成 \(run.language)")
            }
            if run.isRunning { ProgressView().controlSize(.mini) }
            Spacer(minLength: 0)
            if run.canCopy { icon("拷贝", "doc.on.doc", action: run.copy) }
            // 做完了下面有“不要”，不摆两个。
            if run.isRunning || run.stage == .asking { icon("不要", "xmark", action: run.dismiss) }
        }
        .padding(.leading, 14).padding(.trailing, 6).padding(.top, 7).padding(.bottom, 3)
    }

    private func icon(_ name: String, _ symbol: String, action: @escaping () -> Void) -> some View {
        Button(name, systemImage: symbol, action: action).labelStyle(.iconOnly).font(.system(size: Self.size - 1, weight: .medium)).frame(width: Self.tap, height: Self.tap - 8)
            .contentShape(.rect).buttonStyle(.plain).foregroundStyle(skin.color(.ink2)).help(name)
    }

    private var order: some View {
        @Bindable var run = run
        return HStack(spacing: 8) {
            TextField("怎么改", text: $run.words).textFieldStyle(.plain).focused($isTyping).themed(.ui, Self.size).onSubmit { Press.once(run.order) }.accessibilityIdentifier("job-order")
                #if os(macOS)
                .onExitCommand(perform: run.dismiss)
                #else
                .onKeyPress(.escape) {
                    run.dismiss()
                    return .handled
                }
                #endif
                .onChange(of: isTyping) { run.isTyping = isTyping }
            if !run.isRunning { Button("发", action: run.order).disabled(run.words.trimmingCharacters(in: .whitespaces).isEmpty).buttonStyle(.plain).themed(.ui, Self.size, weight: 600, .accent) }
        }
        .padding(.horizontal, 10).frame(minHeight: Self.tap + 4)
        .background(skin.color(.page), in: .rect(cornerRadius: min(skin.shape.radius, 8)))
        .overlay { RoundedRectangle(cornerRadius: min(skin.shape.radius, 8)).strokeBorder(skin.color(isTyping ? .accent : .line), lineWidth: isTyping ? 1.5 : 1) }
        .padding(.horizontal, 12).padding(.bottom, 10)
    }

    // MARK: 字

    @ViewBuilder private var words: some View {
        if run.stage == .done, run.isSame {
            Text("没有要改的地方").themed(.ui, Self.size, .ink2).frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 14).padding(.vertical, 8)
        } else if run.stage == .done, !run.lines.isEmpty {
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 5) {
                    ForEach(Array(run.lines.enumerated()), id: \.offset) { MixedLine(pieces: $1) }
                }
                .padding(.horizontal, 14).padding(.top, 5).padding(.bottom, 9).textSelection(.enabled)
            }
            .frame(maxHeight: most).fixedSize(horizontal: false, vertical: true)
            .accessibilityElement(children: .contain).accessibilityIdentifier("job-mixed")
        } else if run.hasWords {
            Follower(most: most) { AnswerView(page: run.page).padding(.horizontal, 14).padding(.top, 5).padding(.bottom, 9) }
        }
    }

    // MARK: 说明和按钮

    private var note: String? {
        var parts: [String] = []
        switch run.stage {
        case let .allowing(words), let .partial(words), let .failed(words): parts.append(words)
        default: break
        }
        if run.hasDraft, let redo = run.redo { parts.append("没重来成：\(redo)") }
        if run.isLost { parts.append("原文改过了，找不到该换哪里") }
        if run.isMixed { parts.append("没发的几处对不上，只能拷贝") }
        if run.withheld > 0 { parts.append("没发 \(run.withheld) 处") }
        if run.missing > 0 { parts.append("\(run.job.on == .before ? "前面" : "后面") \(run.missing) 字没给它看") }
        return parts.isEmpty ? nil : parts.joined(separator: "，")
    }

    @ViewBuilder private var foot: some View {
        // 主动作（实色大一档） -> 次动作（细框） -> 回退胶囊 -> 无框退让轻钮，一眼分清轻重。
        Wrapped(spacing: 7) {
            switch run.stage {
            case .asking: EmptyView()
            case .allowing:
                strong("发", run.allow)
                QuietButton("不发", action: run.decline)
            case .running:
                ChipButton("停", symbol: "stop.fill", action: run.stop)
            case .done, .partial, .failed:
                if run.isSwapFirst {
                    if run.canSwap { strong("换上", run.swap) }
                    if run.canPlace { SecondaryButton("放在后面", action: run.put) }
                } else {
                    if run.canPlace { strong("放在后面", run.put) }
                    if run.canSwap { SecondaryButton("换上", action: run.swap) }
                }
                if run.hasSpare { ChipButton("用原来那份", symbol: "arrow.uturn.backward", action: run.takeBack) }
                QuietButton("重来", symbol: "arrow.clockwise", action: run.go)
                QuietButton("不要", action: run.dismiss)
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading).lineLimit(1)
        .padding(.horizontal, 12).padding(.top, 3).padding(.bottom, run.stage == .asking ? 0 : 12)
    }

    private func strong(_ name: String, _ action: @escaping () -> Void) -> some View {
        StrongButton(name) { Press.once(action) }.keyboardShortcut(run.isAside ? nil : KeyboardShortcut(.return, modifiers: .command))
    }
}

/// 一行里旧字划掉，新字垫着荧光。
struct MixedLine: View {
    let pieces: [Compare.Piece]
    @Environment(\.skin) private var skin

    var body: some View { Text(marked).themed(.text, 15).lineSpacing(4).frame(maxWidth: .infinity, alignment: .leading).accessibilityLabel(Self.spoken(pieces)) }

    /// 念出来的。眼睛靠红字和黄底分，耳朵要说出来哪些是删掉的、哪些是加上的。
    static func spoken(_ pieces: [Compare.Piece]) -> String {
        pieces.compactMap { piece in
            if piece.text.allSatisfy(\.isWhitespace) { return nil }
            return switch piece.sort {
            case .kept: piece.text
            case .gone: "删掉“\(piece.text)”"
            case .new: "加上“\(piece.text)”"
            }
        }.joined(separator: "，")
    }

    private var marked: AttributedString {
        pieces.reduce(into: AttributedString()) { out, piece in
            var part = AttributedString(piece.text)
            switch piece.sort {
            case .kept: break
            case .gone: (part.strikethroughStyle, part.foregroundColor) = (.single, skin.color(.bad))
            case .new: (part.backgroundColor, part.foregroundColor) = (skin.color(.mark), skin.color(.ink))
            }
            out += part
        }
    }
}

/// 把卡片摆在那一段底下，放不下就放上面，翻走了就停在边上。
struct JobLayer: View {
    let editor: Editor
    let covered: EdgeInsets
    let room: CGSize
    @State private var tall: CGFloat = 0

    private var least: CGFloat { covered.top + 8 }
    private var last: CGFloat { room.height - covered.bottom - 8 }
    /// 头和按钮要占掉一些。
    private var most: CGFloat { max(80, min(300, (last - least) * 0.6 - 90)) }

    var body: some View {
        if let run = editor.job {
            let spot = editor.jobSpot ?? CGRect(x: 0, y: room.height / 3, width: 0, height: 0), width = min(560, room.width - 24)
            JobCard(run: run, most: most).id(ObjectIdentifier(run))
                .frame(width: width)
                .onGeometryChange(for: CGFloat.self) { $0.size.height } action: { tall = $0 }
                .onChange(of: room) { editor.placeJob() }
                .offset(x: min(max(12, spot.minX), max(12, room.width - width - 12)), y: top(spot))
        }
    }

    /// 照写满时的高矮挑上面还是下面，不然写着写着会跳。
    private func top(_ spot: CGRect) -> CGFloat {
        // 字放大以后，头和按钮比平常高得多，照真的来。
        let full = max(most + 100, tall)
        if spot.maxY + 8 + full <= last { return max(least, spot.maxY + 8) }
        if spot.minY - 8 - full >= least { return max(least, min(last, spot.minY - 8) - tall) }
        return max(least, min(spot.maxY + 8, last - tall))
    }
}
