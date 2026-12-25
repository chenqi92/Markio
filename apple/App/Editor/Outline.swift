import MarkioLibrary
import MarkioText
import SwiftUI

/// 宽屏上正文旁边的那一栏：这一篇有哪些小节，谁提到了它。光标在哪一节，哪一节就深一点。
struct Outline: View {
    let editor: Editor
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var links: [Found] = []

    var body: some View {
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 1) {
                let headings = editor.headings, now = editor.section, top = headings.map(\.level).min() ?? 1
                if !headings.isEmpty {
                    title("大纲")
                    ForEach(Array(headings.enumerated()), id: \.offset) { index, heading in
                        row(isOn: index == now) {
                            model.leaving()
                            editor.reveal(heading)
                        } label: {
                            Text(heading.text).themed(.ui, 13.5, weight: heading.level == top ? 600 : 400, index == now ? .washInk : .ink).lineLimit(2)
                                .padding(.leading, CGFloat(heading.level - top) * 14)
                        }
                        .accessibilityAddTraits(index == now ? .isSelected : [])
                        .contextMenu { if !editor.isLocked, !editor.card.isLoose { Button("改标题，链接跟着改…", systemImage: "textformat") { model.retitle(editor, at: index) } } }
                    }
                }
                if !links.isEmpty {
                    title("谁链接到这里")
                    ForEach(links) { link in
                        row(isOn: false) { model.show(link.card.id, at: link.range, isPassing: true) } label: {
                            VStack(alignment: .leading, spacing: 3) {
                                Text(link.card.name).themed(.ui, 13.5, weight: 600).lineLimit(1)
                                Text(link.marked(skin)).themed(.ui, 12.5, .ink2).lineLimit(3)
                            }
                        }
                    }
                }
                UnlinkedMentionsSection(editor: editor)
            }
            .padding(.horizontal, 8).padding(.bottom, 16)
        }
        .background(skin.color(.page))
        .overlay { if editor.headings.isEmpty, links.isEmpty { Text("还没有标题").themed(.ui, 13.5, .ink3) } }
        .onChange(of: editor.doc) { links = [] }
        .task(id: Ask(doc: editor.doc, docs: model.docs)) { links = await model.attempt { try await model.library.backlinks(to: editor.doc) } ?? [] }
    }

    /// 别处改了，谁链接过来也可能变。
    private struct Ask: Equatable { var doc: DocID, docs: [DocCard] }

    private func title(_ name: String) -> some View { Text(name).themed(.ui, 12.5, weight: 600, .ink2).padding(.horizontal, 8).padding(.top, 14).padding(.bottom, 4) }

    private func row(isOn: Bool, action: @escaping () -> Void, @ViewBuilder label: () -> some View) -> some View {
        let radius = min(skin.shape.radius, 7)
        return Button(action: action) {
            label().frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 8).padding(.vertical, 5)
                .background(isOn ? skin.color(.wash) : .clear, in: .rect(cornerRadius: radius))
                .pointerHover(cornerRadius: radius, wash: isOn ? .clear : skin.color(.wash).opacity(0.45))
                .contentShape(.rect)
        }
        .buttonStyle(.plain)
    }
}
