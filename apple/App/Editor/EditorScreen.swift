import MarkioCore
import SwiftUI

/// 打开一篇，读到了再显示。
struct EditorScreen: View {
    let doc: String
    @Environment(Library.self) private var library
    @Environment(\.skin) private var skin
    @State private var editor: Editor?

    var body: some View {
        ZStack {
            skin.color(.page).ignoresSafeArea()
            if let editor { EditorBody(editor: editor) }
        }
        .task(id: doc) {
            let place = library.docs.first { $0.id == doc }?.place ?? ""
            guard let draft = await library.attempt({ try await library.core.openDoc(id: doc) }) else { return }
            let page = PageStyle(skin: skin, room: 400, isCompact: true)
            editor = Editor(library: library, draft: draft, place: place, page: page)
        }
        .onDisappear {
            guard let editor else { return }
            Task { await editor.close() }
        }
    }
}

private struct EditorBody: View {
    let editor: Editor
    @Environment(\.skin) private var skin
    @Environment(\.scenePhase) private var phase

    var body: some View {
        Page(editor: editor, skin: skin)
            .ignoresSafeArea(.container, edges: .bottom)
            .onChange(of: phase) { if phase != .active { Task { await editor.save() } } }
            .toolbar {
                ToolbarItem(placement: .primaryAction) {
                    if editor.isWrittenBack {
                        Image(systemName: "checkmark.circle").foregroundStyle(skin.color(.ink3)).accessibilityLabel("已写回")
                    }
                }
            }
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .focusedSceneValue(\.editor, editor)
    }
}

extension FocusedValues {
    @Entry var editor: Editor?
}
