import Foundation
import Testing
#if canImport(FoundationXML)
import FoundationXML
#endif
@testable import MarkioText

/// 导出的网页。写法和服务端的一样，拿同一份用例来对。
@Suite struct 网页 {
    /// 这一份是给人单独带走的，有几处本来就和服务端不同：账号块、别的文档、编号这些不写。
    private func plain(_ html: String) -> String {
        var out = html.replacingOccurrences(of: "<div class=\"mk-credential\"></div>", with: "").replacingOccurrences(of: "=\"\"", with: "")
        for (from, to) in [(#" data-task="\d+""#, ""), (#" data-(diagram|source|lines)="[^"]*""#, ""), (#" align="left""#, ""), (#"<a[^>]* class="mk-link[^>]*>(.*?)</a>"#, "$1"), (#"<span class="mk-(missing|hidden)[^>]*>(.*?)</span>"#, "$2"), (#"\s*\n\s*"#, "\n"), (#"(?<=>)\n(?=<)"#, "")] {
            out = out.replacingOccurrences(of: from, with: to, options: .regularExpression)
        }
        for (from, to) in [("<div class=\"mk-table\">", ""), ("</table></div>", "</table>"), ("&quot;", "\"")] { out = out.replacingOccurrences(of: from, with: to) }
        return out.trimmed
    }

    @Test(arguments: ["basics", "callouts", "cjk", "code", "credentials", "footnotes", "math", "properties", "tasks"]) func 方言(file: String) throws {
        for item in try Cases("markdown/\(file).json", ["text", "analysis", "aliases", "html", "public_html"]).all {
            guard let want = item["html"] else { continue }
            var html = plain(WebPage(try item.text("text")).body)
            // 公式这里总是排好的，对原文就行。
            html = html.replacingOccurrences(of: #"<(span|div) class="(mk-math[^"]*)"><math.*?<annotation[^>]*>(.*?)</annotation></semantics></math></(span|div)>"#, with: "<$1 class=\"$2\" data-tex=\"$3\">$3</$1>", options: .regularExpression)
            html = html.replacingOccurrences(of: #"<span class="syn[^>]*>(.*?)</span>"#, with: "$1", options: .regularExpression)
            if let whole = want["is"]?.string { #expect(html == plain(whole), "\(item.name)") }
            for part in want["has"]?.strings ?? [] where !part.contains("mk-credential") && !part.contains("data-diagram") { #expect(html.contains(plain(part)), "\(item.name)：\(html)") }
            for part in want["lacks"]?.strings ?? [] { #expect(!html.contains(part), "\(item.name)：\(html)") }
        }
    }

    @Test func 没有危险的东西() throws {
        for item in try Cases("markdown/safety.json", ["text", "analysis", "aliases", "html", "public_html"]).all {
            let html = WebPage(try item.text("text")).body
            for word in ["<script", "onclick", "onerror=", "<iframe", "<form", "<object", "<embed", "javascript:", "vbscript:", "file:", "style=", "data-task"] where !html.contains("&lt;" + word.dropFirst()) {
                #expect(!html.contains(word), "\(item.name)：\(html)")
            }
        }
    }

    @Test(arguments: FormulaTests.samples) func 公式写得对(_ source: String) throws {
        for isDisplay in [true, false] {
            let html = try #require(Formula(source)).web(source, isDisplay: isDisplay)
            #expect(XMLParser(data: Data(html.utf8)).parse(), "\(html)")
        }
    }

    @Test func 用到了哪些图() {
        let page = WebPage("![a](x.png) ![[y.svg]] <img src=z.png>\n\n```mermaid\ngraph TD\n```\n\n```dot\na\n```")
        #expect(page.needs.pictures == ["x.png", "y.svg"])
        #expect(page.needs.diagrams == ["graph TD"])
    }

    @Test func 图放进来() {
        var page = WebPage("![茶|300](x.png) ![[y.svg]] ![](https://a.com/z.png) ![没有](w.png)\n\n```mermaid\ngraph TD\n```")
        page.picture = { $0 == "x.png" ? .address("data:x") : $0 == "y.svg" ? .drawing("<svg></svg>") : nil }
        page.diagram = { _ in "<svg id=\"d\"></svg>" }
        #expect(page.body == """
            <p><img src="data:x" alt="茶" width="300"> <span class="mk-ink" role="img" aria-label=""><svg></svg></span> <img src="https://a.com/z.png" alt=""> 没有</p>
            <figure class="mk-diagram"><svg id="d"></svg></figure>

            """)
    }
}
