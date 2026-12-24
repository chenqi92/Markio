import SwiftUI

/// 字越来越多的一块。停在最底下的就一直跟着，人往上翻了就不动。
struct Follower<Content: View>: View {
    /// 最多多高，超过了才滚。空的就是有多大占多大。
    var most: CGFloat?
    @ViewBuilder let content: Content
    @State private var tall: CGFloat = 0
    @State private var place = ScrollPosition(edge: .bottom)
    @State private var isAtEnd = true

    private struct Sight: Equatable { var top, tall, room: CGFloat }

    var body: some View {
        ScrollView {
            content.onGeometryChange(for: CGFloat.self) { $0.size.height } action: { tall = $0 }
        }
        .scrollPosition($place)
        .onScrollGeometryChange(for: Sight.self) {
            // 屋子的高矮里已经没算上下让开的那两条，再减一回，手机上就老以为没到底，不跟着走了。
            Sight(top: $0.contentOffset.y + $0.contentInsets.top, tall: $0.contentSize.height, room: $0.containerSize.height)
        } action: { old, new in
            // 长高了，不是人翻的。
            if new.tall != old.tall || new.room != old.room { if isAtEnd, new.tall > new.room { place.scrollTo(y: new.tall - new.room) } } else { isAtEnd = new.top + new.room >= new.tall - 24 }
        }
        .frame(height: most.map { min($0, max(24, tall)) })
    }
}
