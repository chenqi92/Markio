import SwiftUI

/// 要翻到哪一行。同一行再要一次，也算新的。
struct RowGoal<ID: Hashable>: Equatable {
    var id: ID
    var turn = 0
}

/// 一长串一样高的行，只摆看得见的那几屏。几万个文件的树也照样翻得动。
struct Rows<Item: Identifiable, Row: View>: View {
    let items: [Item]
    let height: CGFloat
    /// 要翻到哪一行。已经看得见就不动。
    var goal: RowGoal<Item.ID>?
    @ViewBuilder let row: (Item) -> Row
    @State private var seen = 0..<60
    @State private var position = ScrollPosition(edge: .top)

    private static var spare: Int { 12 }

    var body: some View {
        ScrollView {
            ZStack(alignment: .topLeading) {
                Color.clear.frame(height: CGFloat(items.count) * height)
                ForEach(shown) { place in
                    row(place.item).frame(maxWidth: .infinity, minHeight: height, maxHeight: height).offset(y: CGFloat(place.index) * height)
                }
            }
        }
        .scrollPosition($position)
        .onScrollGeometryChange(for: Range<Int>.self) { [height] room in
            let top = max(0, Int((room.contentOffset.y + room.contentInsets.top) / height))
            return top..<top + max(1, Int((room.containerSize.height / height).rounded(.up)))
        } action: { seen = $1 }
        .onChange(of: goal) { reveal() }
        .onAppear(perform: reveal)
    }

    private struct Place: Identifiable {
        let index: Int
        let item: Item
        var id: Item.ID { item.id }
    }

    private var shown: [Place] {
        let from = min(max(0, seen.lowerBound - Self.spare), items.count), to = min(max(from, seen.upperBound + Self.spare), items.count)
        return (from..<to).map { Place(index: $0, item: items[$0]) }
    }

    private func reveal() {
        guard let goal, let at = items.firstIndex(where: { $0.id == goal.id }) else { return }
        // 最上面、最下面那一行常常只露着一半，不算看得见。
        if at > seen.lowerBound, at < seen.upperBound - 2 { return }
        let room = seen.count, top = at <= seen.lowerBound ? at - min(2, room / 4) : at - room + min(4, room / 4)
        position.scrollTo(y: CGFloat(max(0, top)) * height)
    }
}
