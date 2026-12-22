import SwiftUI

@main
struct MarkioApp: App {
    @State private var library = Result { try Library.open() }
    @AppStorage("skin") private var skin = Skin.first

    var body: some Scene {
        WindowGroup {
            switch library {
            case let .success(library):
                Shelf()
                    .environment(library)
                    .environment(\.skin, Skin.all.first { $0.id == skin } ?? .standard)
                    .task { await library.begin() }
            case let .failure(error):
                ContentUnavailableView("打不开资料库", systemImage: "exclamationmark.triangle", description: Text(error.localizedDescription))
            }
        }
    }
}
