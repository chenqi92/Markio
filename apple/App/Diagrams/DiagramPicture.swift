import CoreGraphics
import Foundation

/// 画好的一张图表。白天、夜里各一份，都是矢量的，放多大都清楚。
final class DiagramPicture: NSObject, @unchecked Sendable {
    let size: CGSize
    /// 导出网页时原样放进去。
    let svg, svgDark: String
    private let light, dark: CGPDFPage

    init?(light: Data, dark: Data, svg: String, svgDark: String, size: CGSize) {
        func page(_ data: Data) -> CGPDFPage? { CGDataProvider(data: data as CFData).flatMap(CGPDFDocument.init)?.page(at: 1) }
        guard size.width > 0, size.height > 0, let light = page(light), let dark = page(dark) else { return nil }
        (self.light, self.dark, self.svg, self.svgDark, self.size) = (light, dark, svg, svgDark, size)
    }

    /// 画布往下是正的。
    func draw(in context: CGContext, box: CGRect, isDark: Bool) {
        let page = isDark ? dark : light, whole = page.getBoxRect(.mediaBox)
        context.saveGState()
        context.translateBy(x: box.minX, y: box.maxY)
        context.scaleBy(x: box.width / whole.width, y: -box.height / whole.height)
        context.translateBy(x: -whole.minX, y: -whole.minY)
        context.drawPDFPage(page)
        context.restoreGState()
    }
}
