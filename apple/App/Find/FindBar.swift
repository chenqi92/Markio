import MarkioText
import SwiftUI

/// 正文上面那一条：找，和换。
struct FindBar: View {
    @Bindable var finding: Finding
    let isLocked: Bool
    /// 看得见源码，找到的能全选上变成几个光标。
    var canPickAll = false
    @Environment(\.skin) private var skin
    @FocusState private var focus: Field?

    private enum Field { case words, filler }

    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var width
    private var isNarrow: Bool { width == .compact }
    #else
    private let isNarrow = false
    #endif

    var body: some View {
        VStack(spacing: 8) {
            HStack(spacing: 8) {
                field("查找", text: $finding.query.words, .words) {
                    if !isNarrow { options }
                }
                Text(finding.summary).font(skin.digits(12.5)).foregroundStyle(skin.color(finding.failure == nil ? .ink2 : .bad))
                    .lineLimit(1).truncationMode(.tail).frame(minWidth: 48, alignment: .leading).fixedSize(horizontal: finding.failure == nil, vertical: false)
                icon("上一处", "chevron.up") { finding.go(back: true) }.disabled(finding.hits.isEmpty)
                icon("下一处", "chevron.down") { finding.go(back: false) }.disabled(finding.hits.isEmpty)
                if canPickAll { icon("全部选上", "cursorarrow.rays", action: finding.pickAll).disabled(finding.hits.isEmpty) }
                if !isLocked {
                    icon("替换", "arrow.left.arrow.right", isOn: finding.isReplacing) { finding.isReplacing.toggle() }
                }
                icon("关上", "xmark", action: finding.close)
            }
            if isNarrow { HStack { options; Spacer() } }
            if finding.isReplacing, !isLocked {
                HStack(spacing: 8) {
                    field("换成", text: $finding.filler, .filler) {}
                    Button("替换", action: finding.replace).disabled(finding.at == nil)
                    Button("全部替换", action: finding.replaceAll).disabled(finding.hits.isEmpty)
                }
                .buttonStyle(.bordered).controlSize(.small)
            }
        }
        .padding(.horizontal, 12).padding(.vertical, 8)
        .background(skin.color(.bar))
        .overlay(alignment: .bottom) { skin.color(.line).frame(height: skin.lineWidth) }
        .onChange(of: finding.calls, initial: true) { focus = .words }
        #if os(macOS)
        .onExitCommand(perform: finding.close)
        #endif
    }

    @ViewBuilder private var options: some View {
        HStack(spacing: 2) {
            QueryOptions(query: $finding.query, on: .wash, onInk: .washInk, off: .ink2)
            icon("只在选中的里面找", "text.line.magnify", isOn: finding.scope != nil, action: finding.toggleScope)
        }
    }

    private func icon(_ name: String, _ symbol: String, isOn: Bool = false, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol).font(.system(size: 12, weight: .medium)).frame(width: 26, height: 24)
                .foregroundStyle(skin.color(isOn ? .washInk : .ink2))
                .background(RoundedRectangle(cornerRadius: 6).fill(isOn ? skin.color(.wash) : .clear))
                .contentShape(.rect)
        }
        .buttonStyle(.plain).help(name).accessibilityLabel(name).accessibilityAddTraits(isOn ? .isSelected : [])
    }

    private func field(_ name: String, text: Binding<String>, _ own: Field, @ViewBuilder trailing: () -> some View) -> some View {
        HStack(spacing: 4) {
            TextField(name, text: text).textFieldStyle(.plain).font(skin.font(.ui, 13.5)).focused($focus, equals: own)
                .foregroundStyle(skin.color(.ink))
                #if os(iOS)
                .autocorrectionDisabled().textInputAutocapitalization(.never).submitLabel(.search)
                #endif
                .onKeyPress(keys: [.return], phases: .down) { press in
                    if own == .filler { finding.replace() } else { finding.go(back: press.modifiers.contains(.shift)) }
                    return .handled
                }
                .onSubmit { if own == .words { finding.go(back: false) } }
            trailing()
        }
        .padding(.leading, 8).padding(.trailing, 2).frame(height: 28)
        .background(RoundedRectangle(cornerRadius: 7).fill(skin.color(.page)))
        .overlay { RoundedRectangle(cornerRadius: 7).stroke(skin.color(focus == own ? .accent : .line), lineWidth: 1) }
    }
}

/// 怎么找的三个小开关。一篇里找和全库找用的是同一组。
struct QueryOptions: View {
    @Binding var query: Query
    let on: Skin.Use, onInk: Skin.Use, off: Skin.Use
    @Environment(\.skin) private var skin

    var body: some View {
        HStack(spacing: 1) {
            option("区分大小写", Text("Aa"), $query.isCaseSensitive)
            option("整个词", Text("ab").underline(), $query.isWholeWord)
            option("正则", Text(".*"), $query.isRegex)
        }
    }

    private func option(_ name: String, _ sign: Text, _ isOn: Binding<Bool>) -> some View {
        Button { isOn.wrappedValue.toggle() } label: {
            sign.font(.system(size: 11.5, weight: .medium, design: .monospaced)).frame(width: 24, height: 21)
                .foregroundStyle(skin.color(isOn.wrappedValue ? onInk : off))
                .background(isOn.wrappedValue ? skin.color(on) : .clear, in: .rect(cornerRadius: 5))
                .contentShape(.rect)
        }
        .buttonStyle(.plain).help(name).accessibilityLabel(name).accessibilityAddTraits(isOn.wrappedValue ? .isSelected : [])
    }
}
