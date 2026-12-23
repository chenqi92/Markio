import MarkioLibrary
import SwiftUI

/// 删掉的都在这里，放回去还是原来那一篇。
struct BinScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var all: [Binned]?
    @State private var isAsking = false

    var body: some View {
        List(all ?? []) { one in
            row(one)
                .listRowBackground(Color.clear)
                .listRowSeparatorTint(skin.color(.line))
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(skin.color(.list).ignoresSafeArea())
        .overlay { if all?.isEmpty == true { ContentUnavailableView("回收站是空的", systemImage: "trash") } }
        .screenTitle("回收站")
        .toolbar {
            ToolbarItem(placement: .primaryAction) {
                Button("清空", systemImage: "trash") { isAsking = true }
                    .disabled(all?.isEmpty != false)
                    .confirmationDialog("清空回收站？", isPresented: $isAsking, titleVisibility: .visible) {
                        Button("清空", role: .destructive) { change { try await model.library.emptyBin() } }
                    } message: {
                        Text("\(all?.count ?? 0) 个文件，删掉就找不回来了。")
                    }
            }
        }
        .task(id: model.docs) { all = await model.library.binned() }
    }

    private func row(_ one: Binned) -> some View {
        HStack(spacing: 12) {
            VStack(alignment: .leading, spacing: 3) {
                Text(one.name).themed(.text, skin.type.rowSize, weight: 550).lineLimit(1)
                if !one.folder.isEmpty { Text(one.folder).themed(.ui, 13, .ink3).lineLimit(1) }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            if model.places.count > 1, let place = model.place(one.place) {
                Image(systemName: place.symbol).font(.system(size: 13)).foregroundStyle(skin.color(.ink3)).accessibilityLabel(place.name)
            }
            Text(one.date.short).font(skin.digits(13)).foregroundStyle(skin.color(.ink3)).lineLimit(1)
            Button { change { try await model.library.restore(one) } } label: {
                Image(systemName: "arrow.uturn.backward").foregroundStyle(skin.color(.accent)).frame(width: 40, height: 40).contentShape(.rect)
            }
            .buttonStyle(.plain)
            .accessibilityLabel("放回：\(one.name)")
            .help("放回")
        }
        .padding(.vertical, 2)
    }

    private func change(_ work: @escaping () async throws -> Void) {
        Task {
            await model.attempt(work)
            await model.attempt { try await model.refresh() }
            // 放回的不一定是文档，列表没变也要重新看一眼。
            all = await model.library.binned()
        }
    }
}
