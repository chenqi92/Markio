import Foundation
import Testing
@testable import MarkioText

/// `files` 用空格隔开。唯一的写成路径，多个用 `|` 隔开，找不到是空的。
private func go(_ files: String, _ from: String, _ target: String) -> String {
    Links.resolve(target, from: from, in: catalog(files)).joined(separator: "|")
}

private func catalog(_ files: String) -> Links.Catalog { Links.Catalog(files.split(separator: " ").map(String.init)) }

/// 返回改名以后 `at` 这篇的内容。
private func renamed(_ files: String, _ at: String, _ text: String, _ old: String, _ new: String) -> String {
    Links.retarget(text, at: at, moving: old, to: new, in: catalog(files)) ?? text
}

@Suite struct 链接指向 {
    @Test func 先相对再从根再全库() {
        let files = "茶.md a/茶.md a/b/茶.md a/笔记.md c/水.md"
        #expect(go(files, "a/笔记.md", "茶") == "a/茶.md")
        #expect(go(files, "c/水.md", "茶") == "茶.md")
        #expect(go(files, "a/笔记.md", "b/茶") == "a/b/茶.md")
        #expect(go(files, "c/水.md", "b/茶") == "a/b/茶.md")
        #expect(go(files, "a/b/茶.md", "水") == "c/水.md")
        #expect(go(files, "a/b/茶.md", "") == "a/b/茶.md", "空的就是本文")
    }

    @Test func 写明从哪里算起的不到别处找() {
        let files = "茶.md a/茶.md a/笔记.md c/水.md"
        #expect(go(files, "a/笔记.md", "/茶.md") == "茶.md")
        #expect(go(files, "a/笔记.md", "../茶") == "茶.md")
        #expect(go(files, "a/笔记.md", "./茶") == "a/茶.md")
        #expect(go(files, "c/水.md", "./茶") == "")
        #expect(go(files, "a/笔记.md", "/水") == "")
        #expect(go(files, "a/笔记.md", "../../茶.md") == "", "越过根")
        #expect(go(files, "a/笔记.md", "../c/./水.md") == "c/水.md")
        #expect(go(files, "a/笔记.md", "..\\c\\水.md") == "c/水.md")
    }

    @Test func 扩展名可以省略() {
        let files = "v1.0.md 图.png 旧.markdown 茶.md 茶.markdown 画.excalidraw.md 无扩展名"
        #expect(go(files, "x.md", "v1.0") == "v1.0.md")
        #expect(go(files, "x.md", "旧") == "旧.markdown")
        #expect(go(files, "x.md", "茶") == "茶.md", "几种扩展名都有时，`.md` 优先")
        #expect(go(files, "x.md", "茶.markdown") == "茶.markdown")
        #expect(go(files, "x.md", "画.excalidraw") == "画.excalidraw.md")
        #expect(go(files, "x.md", "图") == "", "附件要写全")
        #expect(go(files, "x.md", "无扩展名") == "无扩展名")
    }

    @Test func 写法不同也认得出_但一字不差的优先() {
        let files = "Tea.md tea.md Caf\u{e9}.md 读书/ΑΒΓ.MD"
        #expect(go(files, "x.md", "tea") == "tea.md")
        #expect(go(files, "x.md", "Tea") == "Tea.md")
        #expect(go(files, "x.md", "TEA") == "Tea.md|tea.md")
        #expect(go(files, "x.md", "Cafe\u{301}") == "Caf\u{e9}.md")
        #expect(go(files, "x.md", "CAFE\u{301}.MD") == "Caf\u{e9}.md")
        #expect(go(files, "x.md", "αβγ") == "读书/ΑΒΓ.MD")
    }

    @Test func 几个都合适就都列出来_近的在前() {
        let files = "a/茶.md b/c/茶.md b/茶.md b/d/笔记.md"
        #expect(go(files, "b/d/笔记.md", "茶") == "b/茶.md|b/c/茶.md|a/茶.md")
        #expect(go(files, "b/d/笔记.md", "c/茶") == "b/c/茶.md")
    }

    @Test func 别名排在最后() {
        var files = catalog("读书/茶经.md 水.md")
        files.add(alias: "茶之为书", for: "读书/茶经.md")
        files.add(alias: "TCP/IP", for: "水.md")
        files.add(alias: "水", for: "读书/茶经.md")
        func go(_ target: String) -> [String] { Links.resolve(target, from: "x.md", in: files) }
        #expect(go("茶之为书") == ["读书/茶经.md"])
        #expect(go("tcp/ip") == ["水.md"])
        #expect(go("水") == ["水.md"], "真名优先")
        files.add(alias: "茶之为书", for: "水.md")
        #expect(go("茶之为书") == ["水.md", "读书/茶经.md"])
        files.remove("水.md")
        #expect(go("茶之为书") == ["读书/茶经.md"], "拿掉一篇，它的别名也没了")
        #expect(go("tcp/ip") == [])
        #expect(go("水") == ["读书/茶经.md"], "真名没了才轮到别名")
    }

    @Test func 编码过的双链() {
        let files = "C#.md 100%25.md a.md"
        #expect(go(files, "x.md", "C%23") == "C#.md")
        #expect(go(files, "x.md", "100%25") == "100%25.md", "原样找得到就不解码")
        #expect(go(files, "x.md", "%FF%zz") == "")
    }

    @Test func 奇怪的目标只是找不到() {
        let files = "a/b.md x.md"
        for target in ["/", "./", "..", ".", "a/", "a/.", "//", "\\", "a/..", "\0", "\u{7f}", "%", "[[", "a/../..", "b.md/.."] {
            #expect(go(files, "a/b.md", target) == "", "\(target.debugDescription)")
        }
        #expect(go(files, "a/b.md", String(repeating: "长", count: 5000)) == "")
        #expect(go(files, "x.md", "a//b.md") == "a/b.md")
    }

    @Test func 光看写法就知道要去的位置() {
        #expect(Links.places("茶.md", from: "a/笔记.md") == ["a/茶.md", "茶.md"])
        #expect(Links.places("../图/一 张.png", from: "a/笔记.md") == ["图/一 张.png"])
        #expect(Links.places("/图/a%20b.png", from: "a/笔记.md") == ["图/a%20b.png", "图/a b.png"])
        #expect(Links.places("茶.md", from: "笔记.md") == ["茶.md"])
        #expect(Links.places("../茶.md", from: "笔记.md") == [])
    }

    @Test func 图片的引用() {
        #expect(Links.relative(to: "图/a.png", from: "读书/唐代/茶.md") == "../../图/a.png")
        #expect(Links.relative(to: "读书/图/a.png", from: "读书/茶.md") == "图/a.png")
        #expect(Links.destination(to: "图/一 张(1)%20#?.png", from: "茶.md") == "图/一%20张(1)%2520%23%3F.png")
        #expect(Links.destination(to: "a(b.png", from: "茶.md") == "a%28b.png")
        #expect(Links.destination(to: "note:1.md", from: "茶.md") == "./note:1.md", "不然会被当成网址")
        #expect(Links.picture("手写/一 张.svg", from: "读书/茶.md") == "![](../手写/一%20张.svg)")
        #expect(Links.picture("a.png", from: "茶.md", label: "先[温]*杯*\n再投茶") == "![先\\[温\\]\\*杯\\* 再投茶](a.png)")
        #expect(Links.picture("a.png", from: "茶.md", label: "[\u{301}\u{1FEF}").utf8.elementsEqual("![\\[\u{301}\u{1FEF}](a.png)".utf8), "记号带着重音照样转义，长得像反引号的不转")
        for goal in ["图/一 张(1)%20#?.png", "a`$|<b>.png", "it's \"x\".png", "a&amp;b.png", "a\\b.png".replacingOccurrences(of: "\\", with: "")] {
            let link = analyze(Links.picture(goal, from: "读书/茶.md", label: "*甲* [乙]")).links.first
            #expect(link?.target == "../" + goal && link?.label == "*甲* [乙]")
        }
    }

    @Test func 井号后面找标题() {
        let headings = analyze("# 二章\n\n## 小结\n\n# C# 入门\n\n## 小结\n\n## 小 结\n").headings
        #expect(Links.heading("小结", in: headings) == 1)
        #expect(Links.heading("小结-1", in: headings) == 3)
        #expect(Links.heading("C# 入门", in: headings) == 2)
        #expect(Links.heading("小结#小结", in: headings) == 3, "从前一个往后找")
        #expect(Links.heading("小-结", in: headings) == 4)
        #expect(Links.heading("没有", in: headings) == nil && Links.heading("", in: headings) == nil)
    }
}

@Suite struct 改名 {
    @Test func 双链跟着改名() {
        func to(_ text: String, _ new: String) -> String { renamed("读书/茶.md 读书/水.md 笔记.md 图/a.png", "笔记.md", text, "读书/茶.md", new) }
        #expect(to("[[茶]] [[茶#源|x]] [[茶.md]]", "读书/绿茶.md") == "[[绿茶]] [[绿茶#源|x]] [[绿茶.md]]")
        #expect(to("[[读书/茶]] [[/读书/茶]]", "读书/绿茶.md") == "[[读书/绿茶]] [[/读书/绿茶]]")
        #expect(to("[[./读书/茶]] [[读书\\茶.md]]", "喝/茶.md") == "[[./喝/茶]] [[喝/茶.md]]")
        #expect(to("[[茶]] [[没有]]", "喝/茶.md") == "[[茶]] [[没有]]", "只写名字的，搬了家也还找得到")
        #expect(to("[[茶]]", "读书/水/茶.txt") == "[[茶.txt]]", "不再是文档，扩展名就不能省")
    }

    @Test func 双链改名以后重名就加长() {
        let files = "读书/茶.md 喝/绿茶.md 笔记.md"
        #expect(renamed(files, "笔记.md", "[[茶]]", "读书/茶.md", "读书/绿茶.md") == "[[读书/绿茶]]")
        #expect(renamed(files, "笔记.md", "[[绿茶]]", "读书/茶.md", "读书/绿茶.md") == "[[喝/绿茶]]", "没改名的也要写清楚")
        #expect(renamed(files, "笔记.md", "[[绿茶]]", "读书/茶.md", "绿茶.md") == "[[喝/绿茶]]", "不能被新来的顶掉")
        #expect(renamed("a/x/茶.md a/笔记.md x/绿茶.md", "a/笔记.md", "[[茶]]", "a/x/茶.md", "x/茶.md") == "[[茶]]")
    }

    @Test func 普通链接照相对路径改() {
        let files = "读书/茶.md 读书/笔记.md 图/a.png 笔记.md"
        let text = "[x](茶.md#源) ![](../图/a.png \"题\") [y](./茶.md) [z](/读书/茶.md) [w](茶)"
        #expect(
            renamed(files, "读书/笔记.md", text, "读书/茶.md", "喝/绿 茶.md")
                == "[x](../喝/绿%20茶.md#源) ![](../图/a.png \"题\") [y](../喝/绿%20茶.md) [z](/喝/绿%20茶.md) [w](../喝/绿%20茶)")
        #expect(
            renamed(files, "读书/笔记.md", text, "图", "读书/图") == text.replacingOccurrences(of: "../图", with: "图"), "整个文件夹搬走")
    }

    @Test func 文档自己搬家_相对路径也要改() {
        let files = "读书/茶.md 读书/笔记.md 图/a.png 读书/图/b.png"
        let text = "[x](茶.md) ![](../图/a.png) <img src=\"图/b.png\"> [[茶]] [[图/b.png]] [y](/图/a.png) [站外](https://a.com/茶.md)"
        #expect(
            renamed(files, "读书/笔记.md", text, "读书/笔记.md", "草稿/2026/笔记.md")
                == "[x](../../读书/茶.md) ![](../../图/a.png) <img src=\"../../读书/图/b.png\"> [[茶]] [[图/b.png]] [y](/图/a.png) [站外](https://a.com/茶.md)")
        #expect(
            renamed(files, "读书/笔记.md", text, "读书", "旧/读书") == text.replacingOccurrences(of: "](../图", with: "](../../图"))
    }

    @Test func 编码和括号照原样() {
        func to(_ text: String) -> String { renamed("读书/茶.md 笔记.md", "笔记.md", text, "读书/茶.md", "读书/水 (1.md") }
        #expect(to("[x](%E8%AF%BB%E4%B9%A6/%E8%8C%B6.md)") == "[x](%E8%AF%BB%E4%B9%A6/%E6%B0%B4%20%281.md)")
        #expect(to("[x](<读书/茶.md>)") == "[x](<读书/水 %281.md>)")
        #expect(to("[a][r] [b][r]\n\n[r]: 读书/茶.md 't'\n") == "[a][r] [b][r]\n\n[r]: 读书/水%20%281.md 't'\n")
    }

    @Test func 名字里有特殊字符也指得回去() {
        var files = catalog("a/茶.md b/笔记.md")
        files.add(alias: "别名", for: "a/茶.md")
        for name in ["C# 入门.md", "a|b.md", "100%25.md", "[x].md", "说明:1.md", "a&lt;b.md", "什么?.md", "a`$.md", " x .md"] {
            for to in ["a/\(name)", "b/\(name)", name] {
                for text in ["[[茶]]", "[[a/茶.md]]", "[x](../a/茶.md)", "[x](a/茶)", "[x](<茶.md>)", "| [[a/茶\\|x]] |\n| - |\n"] {
                    let changed = Links.retarget(text, at: "b/笔记.md", moving: "a/茶.md", to: to, in: files) ?? text
                    let link = analyze(changed).links[0]
                    let found = Links.resolve(link.target, from: "b/笔记.md", in: Links.Catalog([to, "b/笔记.md"]))
                    #expect(found == [to], "\(text) 改成了 \(changed)")
                }
            }
        }
        #expect(Links.retarget("[[别名]]", at: "b/笔记.md", moving: "a/茶.md", to: "a/水.md", in: files) == nil)
        #expect(Links.retarget("[[别名]]", at: "b/笔记.md", moving: "b/笔记.md", to: "别名.md", in: files) == "[[茶]]", "别名被真名顶掉了")
    }

    @Test func 只改大小写也跟着写对() {
        #expect(renamed("Tea.md 笔记.md", "笔记.md", "[[Tea]] [x](Tea.md) [[tea]]", "Tea.md", "tea.md") == "[[tea]] [x](tea.md) [[tea]]")
    }

    @Test func 有歧义和找不到的不动() {
        for text in ["[[茶]]", "[x](没有.md)", "[[#标题]]", "[x](#标题)", "[x]()"] {
            #expect(renamed("a/茶.md b/茶.md 笔记.md", "笔记.md", text, "a/茶.md", "a/水.md") == text)
        }
    }

    @Test func 挪了以后在哪里() {
        #expect(Links.moved("a/b/c.md", moving: "a", to: "x/y") == "x/y/b/c.md")
        #expect(Links.moved("ab/c.md", moving: "a", to: "x") == "ab/c.md")
        #expect(Links.moved("a.md", moving: "a.md", to: "b.md") == "b.md")
    }

    @Test func 会和前文配成一对的才全部编码() {
        func to(_ text: String, _ new: String) -> String { renamed("x.md 笔记.md", "笔记.md", text, "x.md", new) }
        #expect(to("[[x]] $", "US$ (1).md") == "[[US$ (1)]] $")
        #expect(to("cost $5, see [[x]]", "US$ (1).md") == "cost $5, see [[US%24%20%281%29]]")
    }

    @Test func 手写认出来的字写进说明() {
        let ask = { Links.describe("读书/手写/一 张.svg", in: $0, at: "读书/茶.md", as: $1, was: $2) }
        let blank = "前 ![](手写/一%20张.svg) 后\n\n![](别的.svg)\n\n![](<手写/一 张.svg> \"题\")\n"
        let first = ask(blank, "买茶叶\n[二两]", "")
        #expect(first == "前 ![买茶叶 \\[二两\\]](手写/一%20张.svg) 后\n\n![](别的.svg)\n\n![买茶叶 \\[二两\\]](<手写/一 张.svg> \"题\")\n")
        #expect(ask(first ?? "", "买茶叶 [三两]", "买茶叶\n[二两]") == first?.replacingOccurrences(of: "二两", with: "三两"))
        #expect(ask(first ?? "", "买茶叶 [二两]", "买茶叶\n[二两]") == nil, "没变就不动")
        #expect(ask(first ?? "", "", "买茶叶\n[二两]") == blank, "擦掉了就收回去")
        #expect(ask("![我写的](手写/一%20张.svg)", "买茶叶", "二两") == nil, "人写的说明不动")
        #expect(ask("`![](手写/一%20张.svg)` ![[手写/一 张.svg]]\n\n![][a]\n\n[a]: 手写/一%20张.svg", "买茶叶", "") == nil)
    }
}
