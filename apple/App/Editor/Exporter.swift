import SwiftUI

#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// 照屏幕上排好的样子印成 PDF。
@MainActor
enum Exporter {
    static func pdf(_ editor: Editor) async {
        await editor.save()
        #if os(macOS)
        guard let view = editor.surface as? NSTextView else { return }
        let info = NSPrintInfo()
        (info.horizontalPagination, info.verticalPagination) = (.fit, .automatic)
        (info.topMargin, info.bottomMargin, info.leftMargin, info.rightMargin) = (48, 48, 40, 40)
        let job = NSPrintOperation(view: view, printInfo: info)
        job.jobTitle = editor.card.name
        job.run()
        #else
        guard let view = editor.surface as? UITextView else { return }
        let job = UIPrintInteractionController.shared
        let info = UIPrintInfo.printInfo()
        info.jobName = editor.card.name
        job.printInfo = info
        job.printFormatter = view.viewPrintFormatter()
        job.present(animated: true)
        #endif
    }
}
