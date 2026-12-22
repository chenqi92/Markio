import MarkioCore
import SwiftUI

struct Shelf: View {
    @Environment(Library.self) private var library
    @Environment(\.skin) private var skin
    @State private var chosen: String?

    var body: some View {
        NavigationSplitView {
            List(library.docs, id: \.id, selection: $chosen) { doc in
                VStack(alignment: .leading, spacing: 4) {
                    Text(doc.name).font(.headline)
                    Text(doc.excerpt).font(.subheadline).foregroundStyle(.secondary).lineLimit(2)
                }
                .accessibilityIdentifier(doc.path)
            }
            .navigationTitle("书架")
            .toolbar {
                Button("新建", systemImage: "square.and.pencil") { Task { chosen = await library.newDoc() } }
            }
        } detail: {
            if let chosen { EditorScreen(doc: chosen).id(chosen) }
        }
    }
}
