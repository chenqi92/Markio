import MarkioLibrary
import MarkioText
import SwiftUI

/// 光标旁边列出来的一样，挑中了就放进去。
struct Choice: Identifiable {
    let name: String
    let symbol: String
    /// 在哪个文件夹。列出来的有同名的才写，不然分不清是哪一篇。
    var note = ""
    let act: @MainActor () -> Void
    var id: String { "\(symbol) \(name) \(note)" }
}

/// 正打着的 `[[…`、`#…`、`@…` 或者行首的 `/…`。
struct Asking: Equatable {
    enum Kind: Equatable { case link, tag, date, command }

    var kind: Kind
    /// 记号从哪里开始。
    var at: Int
    /// 记号后面跟着写了什么。
    var words: String
}

enum ChoiceStep { case up, down, accept, cancel }

extension FormatItem {
    /// 用拼音首字母、英文也找得到。
    func matches(_ words: String) -> Bool {
        let words = words.lowercased()
        return words.isEmpty || name.contains(words) || name.pinyin.contains { $0.hasPrefix(words) } || aliases.contains { $0.hasPrefix(words) }
    }

    /// 说的正好就是它。
    func isExactly(_ words: String) -> Bool { ([name] + name.pinyin + aliases).contains(words.lowercased()) }
}

extension String {
    /// 整个的拼音和只有首字母的，都不带声调：`biaoge`、`bg`。
    var pinyin: [String] {
        let words = (applyingTransform(.mandarinToLatin, reverse: false) ?? self).folding(options: .diacriticInsensitive, locale: nil).lowercased().split(separator: " ")
        return [words.joined(), String(words.compactMap(\.first))]
    }
}

/// 竖着的一列，跟在光标下面。平板、电脑上用；手机上地方小，排成一条放在键盘上面。
struct ChoiceList: View {
    let editor: Editor
    let room: CGSize
    @Environment(\.skin) private var skin

    private static let width: CGFloat = 244, row: CGFloat = 34

    var body: some View {
        if let spot = editor.spot, !editor.choices.isEmpty {
            let height = min(CGFloat(editor.choices.count) * Self.row + 12, 300)
            // 底下放不下就放到光标上面去。
            let isAbove = spot.maxY + 6 + height > room.height - 12 && spot.minY - 6 - height > 0
            ScrollViewReader { reader in
                ScrollView {
                    VStack(spacing: 0) {
                        ForEach(Array(editor.choices.enumerated()), id: \.element.id) { index, choice in
                            Button { editor.choose(choice) } label: { label(choice, isOn: index == editor.chosen) }.id(index)
                        }
                    }
                    .padding(6)
                }
                .scrollIndicators(.never)
                .onChange(of: editor.chosen) { reader.scrollTo(editor.chosen) }
            }
            .buttonStyle(.plain)
            .frame(width: Self.width, height: height)
            .background(skin.color(.raised), in: shape)
            .overlay { shape.stroke(skin.color(.line), lineWidth: max(0.5, skin.lineWidth)) }
            .shadow(color: .black.opacity(0.14), radius: 14, y: 5)
            .offset(x: min(max(8, spot.minX - 14), max(8, room.width - Self.width - 8)), y: isAbove ? spot.minY - 6 - height : spot.maxY + 6)
            .accessibilityIdentifier("choices")
        }
    }

    private var shape: RoundedRectangle { RoundedRectangle(cornerRadius: min(12, max(4, skin.shape.radius))) }

    private func label(_ choice: Choice, isOn: Bool) -> some View {
        HStack(spacing: 11) {
            Image(systemName: choice.symbol).font(.system(size: 14)).frame(width: 20).foregroundStyle(skin.color(isOn ? .washInk : .ink2))
            Text(choice.name).themed(.ui, 14.5, weight: isOn ? 550 : 400, isOn ? .washInk : .ink).lineLimit(1)
            Spacer(minLength: 0)
            if !choice.note.isEmpty { Text(choice.note).themed(.ui, 12.5, isOn ? .washInk : .ink2).lineLimit(1).truncationMode(.head) }
        }
        .padding(.horizontal, 9)
        .frame(height: Self.row)
        .background(isOn ? skin.color(.wash) : .clear, in: RoundedRectangle(cornerRadius: min(8, max(2, skin.shape.radius - 3))))
        .contentShape(.rect)
    }
}

/// 手机上的一条。
struct ChoiceStrip: View {
    let editor: Editor
    @Environment(\.skin) private var skin

    var body: some View {
        if !editor.choices.isEmpty {
            ScrollView(.horizontal) {
                HStack(spacing: 2) {
                    ForEach(editor.choices) { choice in
                        Button { editor.choose(choice) } label: {
                            HStack(spacing: 7) {
                                if editor.asking?.kind == .command { Image(systemName: choice.symbol).font(.system(size: 15)).foregroundStyle(skin.color(.ink2)) }
                                Text(choice.name).themed(.ui, 15, weight: 500).lineLimit(1)
                                if !choice.note.isEmpty { Text(choice.note).themed(.ui, 13, .ink2).lineLimit(1) }
                            }
                            .padding(.horizontal, 13).frame(height: 44).contentShape(.rect)
                        }
                    }
                }
                .padding(.horizontal, 6)
            }
            .scrollIndicators(.hidden)
            .buttonStyle(.plain)
            .floating(in: .capsule, skin: skin)
            .padding(.horizontal, 12)
            .padding(.bottom, 6)
        }
    }
}
