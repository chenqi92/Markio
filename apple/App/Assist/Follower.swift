import SwiftUI

/// 露出来的是哪一截：翻到哪里，一共多高，露着多高。
struct Glimpse: Equatable {
    var top, tall, room: CGFloat

    /// 从 `old` 变成这样以后，还跟不跟着往下。长高了不算人翻的。往上走了才算：机器忙的时候，跟着往下的那一步会慢半拍，还没到底不等于人翻走了。
    func follows(after old: Glimpse, _ was: Bool) -> Bool {
        if tall != old.tall || room != old.room { return was }
        return top + room >= tall - 24 || was && top >= old.top
    }
}

/// 字越来越多的一块。停在最底下的就一直跟着，人往上翻了就不动。
struct Follower<Content: View>: View {
    /// 最多多高，超过了才滚。空的就是有多大占多大。
    var most: CGFloat?
    @ViewBuilder let content: Content
    @State private var tall: CGFloat = 0
    @State private var place = ScrollPosition(edge: .bottom)
    @State private var isAtEnd = true

    var body: some View {
        ScrollView {
            content.onGeometryChange(for: CGFloat.self) { $0.size.height } action: { tall = $0 }
        }
        .scrollPosition($place)
        .onScrollGeometryChange(for: Glimpse.self) {
            // 屋子的高矮里已经没算上下让开的那两条，再减一回，手机上就老以为没到底，不跟着走了。
            Glimpse(top: $0.contentOffset.y + $0.contentInsets.top, tall: $0.contentSize.height, room: $0.containerSize.height)
        } action: { old, new in
            isAtEnd = new.follows(after: old, isAtEnd)
            if isAtEnd, new.tall != old.tall || new.room != old.room, new.tall > new.room { place.scrollTo(y: new.tall - new.room) }
        }
        .frame(height: most.map { min($0, max(24, tall)) })
    }
}
