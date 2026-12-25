import Foundation
import MarkioLibrary
import Observation

/// 侧栏现在看哪一样。每个窗口各记各的。
@MainActor @Observable
final class SideState {
    var view = Session.Side.View.files
    let tree = Tree()
    /// 全库查找和替换。
    let sweep = Sweep()
    /// 再按一次全库查找，光标回到输入框。
    var searching = 0
    /// 要在标签那一栏里展开哪一个。
    var tag: String?
    /// 开着还是藏起来了，重开还照这样。
    var isShown = true
    /// 平板竖着拿放不下，开着的也先收在一边，叫一声才盖上来。
    var isTucked = false
    /// 窗口窄得要收在一边。
    @ObservationIgnored var isNarrow = false
    /// 键盘停在文件树里。
    @ObservationIgnored var isInTree = false
    /// 侧栏是否正停在“订阅”一栏（没订过任何源时不显示图标，也不停留）。
    var isShowingFeeds = false

    /// 真的看得见。
    var isOut: Bool { isShown && !isTucked }

    func show(_ view: Session.Side.View) {
        isShowingFeeds = false
        self.view = view
        (isShown, isTucked) = (true, false)
    }

    func showFeeds() {
        isShowingFeeds = true
        (isShown, isTucked) = (true, false)
    }

    func toggle() { put(!isOut) }

    /// 露出来，或者收起来。窄的时候收起来只是眼前，不算以后都不要了。
    func put(_ isOut: Bool) {
        if isOut { (isShown, isTucked) = (true, false) } else if isNarrow { isTucked = true } else { isShown = false }
    }
}

extension Session.Side.View {
    static let all: [Self] = [.files, .search, .tags, .todos]

    var name: String {
        switch self {
        case .files: "文件"
        case .search: "搜索"
        case .tags: "标签"
        case .todos: "待办"
        }
    }

    var symbol: String {
        switch self {
        case .files: "folder"
        case .search: "magnifyingglass"
        case .tags: "number"
        case .todos: "checklist"
        }
    }
}
