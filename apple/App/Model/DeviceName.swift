#if os(iOS)
import UIKit
#else
import Foundation
#endif

/// 合不上时写在另存那份的名字里，让人认得出是哪台设备上的。
enum DeviceName {
    @MainActor static var current: String {
        #if os(iOS)
        // 系统不把用户起的名字给应用，只有型号。
        UIDevice.current.model
        #else
        Host.current().localizedName ?? "Mac"
        #endif
    }
}
