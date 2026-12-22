use super::*;

/// 名字里带“没有”的找不到，带“秘密”的不可见，其余的是 `/` 加目标。
fn resolve(request: &LinkRequest<'_>) -> Address {
    match request.target {
        target if target.contains("没有") => Address::Missing,
        target if target.contains("秘密") => Address::Hidden,
        "有题目" => Address::Found { url: "/t".into(), title: Some("题目 <1>".into()) },
        target => Address::found(format!("/{target}")),
    }
}

fn private(text: &str) -> String {
    render(text, &RenderOptions::private(&resolve)).trim_end().to_owned()
}

fn public(text: &str) -> String {
    render(text, &RenderOptions::public(&resolve)).trim_end().to_owned()
}

/// 只有一段时去掉外面的 `<p>`，断言好读一些。
fn line(html: &str) -> &str {
    html.strip_prefix("<p>").and_then(|html| html.strip_suffix("</p>")).unwrap_or(html)
}

#[test]
fn 站内链接() {
    for (text, want) in [
        ("[[茶]]", r#"<a class="mk-link" href="/茶">茶</a>"#),
        ("[[读书/茶#源 流|经]]", r#"<a class="mk-link" href="/读书/茶#源-流">经</a>"#),
        ("[[有题目]]", r#"<a class="mk-link" href="/t">题目 &lt;1&gt;</a>"#),
        ("[*字*](a%20b.md#X \"题\")", r#"<a title="题" class="mk-link" href="/a b.md#x"><em>字</em></a>"#),
        ("![[茶]]", r#"<a class="mk-link mk-embed" href="/茶">茶</a>"#),
        ("![[https://a.com/x]]", r#"<a href="https://a.com/x" rel="noopener noreferrer">https://a.com/x</a>"#),
        ("![[https://a.com/x.PNG|50]]", r#"<img src="https://a.com/x.PNG" alt="" width="50">"#),
        ("[[没有]]", r#"<span class="mk-missing" data-target="没有">没有</span>"#),
        ("[[秘密|x]]", r#"<span class="mk-hidden" data-target="秘密">x</span>"#),
        ("[x](没有.md \"题\")", r#"<span title="题" class="mk-missing" data-target="没有.md">x</span>"#),
        ("[x]()", r#"<span class="mk-missing" data-target="">x</span>"#),
        ("[x](#)", r##"<a href="#">x</a>"##),
        ("[a [[茶]] b](x.md)", r#"[a <a class="mk-link" href="/茶">茶</a> b](x.md)"#),
    ] {
        assert_eq!(line(&private(text)), want, "{text}");
    }
}

#[test]
fn 同一篇里的标题() {
    let text = "# 第一 章\n\n[a](#第一-章) [b](#第一%20章) [[#第一 章]] [c](#自己写的) [d](#没 有) [[#没有]]\n\n<a name=\"自己写的\"></a>";
    let html = private(text);
    assert!(
        html.contains(r##"<a href="#第一-章">a</a> <a href="#第一-章">b</a> <a href="#第一-章">第一 章</a>"##),
        "{html}"
    );
    assert!(html.contains(r##"<a href="#自己写的">c</a>"##) && html.contains(r#"<a id="自己写的"></a>"#), "{html}");
    assert!(html.contains(r#"<span class="mk-missing" data-target="">没有</span>"#), "{html}");
    let prefixed = RenderOptions { id_prefix: "p1-", ..RenderOptions::private(&resolve) };
    let html = render("# 题\n[a](#题) [^1] <a id=x></a> [[茶#源]]\n\n[^1]: 注", &prefixed);
    for part in
        ["href=\"/茶#源\"", "id=\"p1-题\"", "href=\"#p1-题\"", "id=\"p1-fn:1\"", "href=\"#p1-fnref:1\"", "id=\"p1-x\""]
    {
        assert!(html.contains(part), "{part} {html}");
    }
    let plain = RenderOptions { anchors: false, ..RenderOptions::private(&resolve) };
    assert_eq!(render("# 题\n", &plain).trim_end(), "<h1>题</h1>");
}

#[test]
fn 图片和尺寸() {
    for (text, want) in [
        ("![说明](图/a.png \"题\")", r#"<img title="题" src="/图/a.png" alt="说明">"#),
        ("![[a.png|300]]", r#"<img src="/a.png" alt="" width="300">"#),
        ("![[a.png|说明|300x200]]", r#"<img src="/a.png" alt="说明" width="300" height="200">"#),
        ("![x|50](a.png)", r#"<img src="/a.png" alt="x" width="50">"#),
        ("![x](a.png \"题 width=300px\")", r#"<img title="题" src="/a.png" alt="x" width="300">"#),
        ("![1900x年](a.png)", r#"<img src="/a.png" alt="1900x年">"#),
        ("![x](没有.png)", r#"<span class="mk-missing" data-target="没有.png">x</span>"#),
        ("![](没有.png)", r#"<span class="mk-missing" data-target="没有.png">没有.png</span>"#),
        ("[![x](a.png)](茶)", r#"<a class="mk-link" href="/茶"><img src="/a.png" alt="x"></a>"#),
        ("<img src='a.png' width=50% onerror=x style=y>", r#"<img src="/a.png" alt="" width="50%">"#),
    ] {
        assert_eq!(line(&private(text)), want, "{text}");
    }
    let local = RenderOptions { remote_images: false, ..RenderOptions::private(&resolve) };
    let html = render("![x](https://a.com/1.png) ![y](b.png) ![z](data:image/png;base64,AA==)", &local);
    assert!(html.contains(r#"<span class="mk-remote-image" data-src="https://a.com/1.png">x</span>"#), "{html}");
    assert!(html.contains(r#"src="/b.png""#) && html.contains(r#"src="data:image/png;base64,AA==""#), "{html}");
}

#[test]
fn 站外地址只放行认得的() {
    for ok in ["https://a.com/?a=1&b=2#c", "mailto:a@b.com", "tel:+861", "//a.com/x"] {
        let html = private(&format!("[x](<{ok}>)"));
        assert_eq!(line(&html), format!(r#"<a href="{}" rel="noopener noreferrer">x</a>"#, ok.replace('&', "&amp;")));
    }
    for bad in [
        "javascript:alert(1)",
        "JaVaScript:alert(1)",
        "&#106;avascript:alert(1)",
        "vbscript:x",
        "data:text/html,x",
        "data:image/svg+xml,x",
        "file:///etc/passwd",
        "ms-msdt:/id",
        "blob:x",
    ] {
        for text in [format!("[x](<{bad}>)"), format!("![x](<{bad}>)"), format!("<a href=\"{bad}\">x</a>")] {
            assert_eq!(line(&private(&text)), r#"<span class="mk-blocked">x</span>"#, "{text}");
        }
    }
    // 浏览器会忽略地址中间的换行和制表符。这样写的不像协议名，当成站内目标，去问调用方。
    for hidden in
        ["java\nscript:alert(1)", " \u{1}javascript:alert(1)", "javascript&colon;alert(1)", "java&Tab;script:x"]
    {
        let html = private(&format!("<a href=\"{hidden}\">x</a> [y](<{hidden}>)"));
        assert!(!html.contains("href=\"java") && !html.contains("href=\"\u{1}"), "{html}");
    }
}

#[test]
fn 调用方给的地址也要检查() {
    for bad in ["javascript:alert(1)", " java\nscript:alert(1)", "\u{1}JAVASCRIPT:x", "data:text/html,x", "vbscript:x"]
    {
        let answer = |_: &LinkRequest<'_>| Address::found(bad);
        let html = render("[[茶]] ![x](a.png)", &RenderOptions::private(&answer));
        assert!(html.contains("mk-blocked") && !html.contains("href") && !html.contains("src"), "{html}");
    }
    let answer = |_: &LinkRequest<'_>| Address::found("markio-file://库/a b.png?x=1&y=\"2\"");
    let html = render("![x](a.png) [y](b.md)", &RenderOptions::private(&answer));
    assert!(html.contains(r#"src="markio-file://库/a b.png?x=1&amp;y=&quot;2&quot;""#), "{html}");
    let html = render("<a href=\"markio-file://x\">y</a> [[z]]", &RenderOptions::private(&answer));
    assert!(html.contains(r#"<span class="mk-blocked">y</span>"#), "只有调用方能用它的协议：{html}");
}

#[test]
fn 危险的写法一个也出不来() {
    for text in [
        "<script>alert(1)</script>",
        "字<script>alert(1)</script>字",
        "字<script>alert(1)",
        "<img src=x onerror=alert(1)>",
        "<svg onload=alert(1)><script>alert(1)</script></svg>",
        "<iframe src=\"https://a.com\"></iframe>",
        "<div style=\"background:url(javascript:alert(1))\">字</div>",
        "<style>*{display:none}</style>",
        "<a href=x onclick=alert(1) style=x>字</a>",
        "<math><mtext></form><form><mglyph><style></math><img src onerror=alert(1)>",
        "<noscript><p title=\"</noscript><img src=x onerror=alert(1)>\">",
        "<textarea><img title=\"</textarea><img src=x onerror=alert(1)>\"></textarea>",
        "<form action=x><input name=a><button formaction=javascript:alert(1)>字</button></form>",
        "<object data=x></object><embed src=x><base href=x><meta http-equiv=refresh content=0><link rel=stylesheet href=x>",
        "<img src=\"x\" alt=\"`><script>alert(1)</script>\">",
        "<b title='\"><script>alert(1)</script>'>字</b>",
        "```js title=\"\\\"><script>alert(1)</script>\"\n</code></pre><script>alert(1)</script>\n```",
        "$\\text{</span><script>alert(1)</script>}$",
        "```mermaid\n\"><img src=x onerror=alert(1)>\n```",
        "> [!\"><script>alert(1)</script>]\n> 字",
        "> [!note] <script>alert(1)</script>\n> 字",
        "# <img src=x onerror=alert(1)> {onclick=x}",
        "[^\"><script>alert(1)</script>]\n\n[^\"><script>alert(1)</script>]: 字",
        "[x](\"onmouseover=alert(1)//)",
        "[[x\"onmouseover=alert(1)//]]",
        "<!--><script>alert(1)</script>-->",
        "<!-- --!><img src=x onerror=alert(1)> -->",
        "<a href=\"x\" id=\"a b\" class=\"mk-callout\" data-task=\"1\">字</a>",
        "<x-custom onclick=alert(1)>字</x-custom>",
        "<p><img src=x\nonerror=alert(1)\n>",
    ] {
        for html in [private(text), public(text)] {
            check(&html);
            // 再净化一遍不该有变化，否则说明浏览器读出来的和我们写的不是一回事。
            assert_eq!(gate::clean(&html, &Default::default()), html, "{text}");
        }
    }
}

/// 输出里只有白名单里的标签和属性，标签成对，地址安全。
fn check(html: &str) {
    use crate::syntax::html::{Chunk, chunks};
    let mut open: Vec<String> = Vec::new();
    for chunk in chunks(html) {
        let tag = match chunk {
            Chunk::Tag(tag) => tag,
            Chunk::Text(text) => {
                assert!(!text.contains('<'), "{html}");
                continue;
            }
            Chunk::Hidden => panic!("不该有注释：{html}"),
        };
        let name = tag.name.as_str();
        assert!(raw::INLINE.contains(&name) || raw::BLOCK.contains(&name) || name == "input", "{name}：{html}");
        for bad in ["style", "onclick", "onerror", "onload", "onmouseover", "formaction", "srcdoc", "action"] {
            assert!(tag.attribute(bad).is_none(), "{bad}：{html}");
        }
        for name in ["href", "src"] {
            let value = tag.attribute(name).map_or("", |(_, value)| value).to_lowercase();
            assert!(!value.contains("script:") && !value.starts_with("data:text"), "{html}");
        }
        if tag.closing {
            assert_eq!(open.pop().as_deref(), Some(name), "标签不成对：{html}");
        } else if !["br", "hr", "img", "col", "wbr", "input"].contains(&name) {
            open.push(tag.name);
        }
    }
    assert!(open.is_empty(), "{open:?} 没有关：{html}");
}

#[test]
fn 用户的标签影响不到我们的结构() {
    let html = private("- <div><b>一\n- 二</div></li></ul>\n\n> <table><tr><td>\n\n段落\n");
    check(&html);
    assert!(html.contains("<li>\n<div><b>一</b></div></li>\n<li>二</li>\n</ul>\n<blockquote>"), "{html}");
    assert!(html.ends_with("</blockquote>\n<p>段落</p>"), "{html}");
    let html = private("<b class=\"mk-callout\" data-tex=\"x\" id=\"fn:1\">字</b>");
    assert_eq!(line(&html), "<b>字</b>", "我们用的类名和编号不许冒充");
}

#[test]
fn 夹在标签之间的正文照常渲染() {
    let html = private("<details open>\n<summary>点 **我**</summary>\n\n**内容** &nbsp;\n\n</details>\n\n后面");
    assert_eq!(
        html,
        "<details open=\"\">\n<summary>点 **我**</summary>\n<p><strong>内容</strong> &nbsp;</p>\n</details>\n<p>后面</p>"
    );
    let html = private("<ul><li>一<li>二</ul>\n<table><tr><td>a<td>b<tr><td>c</table>");
    assert!(html.contains("<li>一</li><li>二</li>") && html.contains("<td>a</td><td>b</td></tr>"), "{html}");
}

#[test]
fn 公开时不透露内部的名字() {
    for text in [
        "[[计划/秘密名单]]",
        "[[秘密名单#第二节]]",
        "![[秘密名单.png]]",
        "![[秘密名单]]",
        "[计划/秘密名单.md](计划/秘密名单.md)",
        "[秘密名单](计划/秘密名单.md)",
        "[秘密名单.md](./计划/秘密名单.md \"题\")",
        "[看这里](秘密名单.md \"秘密名单\")",
        "[见 计划/秘密名单 一文](计划/秘密名单.md)",
        "[%E7%A7%98%E5%AF%86名单](秘密名单.md)",
        "![秘密名单.png](图/秘密名单.png)",
        "![](图/秘密名单.png)",
        "<a href=\"计划/秘密名单.md\">秘密名单</a>",
        "<a href=\"计划/秘密名单.md\"><b>秘密</b>名单</a>",
        "<img src=\"秘密名单.png\" alt=\"秘密名单\">",
        "[x][r]\n\n[r]: 秘密名单.md",
        "字 <!-- 秘密名单 --> 字",
        "<!-- 秘密名单\n\n还是 -->",
        "```server\nhost: 秘密名单\npassword: 秘密名单\n```",
        "> - ```secret\n>   秘密名单\n>   ```",
        "---\nowner: 秘密名单\n---\n正文",
        "[[没有的/秘密名单]]",
        "# 见 [[计划/秘密名单]]\n\n[x](#见-计划秘密名单) [[#见 计划/秘密名单|y]]",
        "# ![[计划/秘密名单]]",
        "# [秘密名单](计划/秘密名单.md) 里的人",
        "![见 [[计划/秘密名单]]](https://a.com/x.png)",
        "![见 [秘密名单](计划/秘密名单.md)](https://a.com/x.png)",
        "[![秘密名单](https://a.com/x.png)](计划/秘密名单.md)",
        "[<b title=\"秘密名单\">这里</b>](计划/秘密名单.md)",
        "> [!note] 1. 见 [[计划/秘密名单]]\n> 字",
        "> [!note] - 见 [[计划/秘密名单]]\n> 字",
        "> [!note] # 见 [[计划/秘密名单]]\n> 字",
    ] {
        let html = public(text);
        for secret in ["秘密", "名单", "计划", "data-target"] {
            assert!(!html.contains(secret), "{text} 透露了 {secret}：{html}");
        }
    }
    assert_eq!(line(&public("[看这里](秘密.md)")), r#"<span class="mk-unavailable">看这里</span>"#);
    assert_eq!(
        public("# 见 [[秘密]] 和 [[计划/茶]]\n[x](#见-秘密-和-计划茶)"),
        "<h1 id=\"见-未公开的内容-和-茶\">见 <span class=\"mk-unavailable\">未公开的内容</span> 和 \
         <a class=\"mk-link\" href=\"/计划/茶\">茶</a></h1>\n<p><a href=\"#见-未公开的内容-和-茶\">x</a></p>",
        "锚点和显示出来的字一致，指向它的链接也跟着变"
    );
    let html = public(
        "- [见 计划/秘密](#见-计划秘密) [1. 见 计划/秘密](#见-计划秘密) [[#见 计划/秘密]] [[#见-计划秘密]] [回去](#见-计划秘密)\n\n\
         # 见 [[计划/秘密]]",
    );
    assert!(!html.contains("秘密") && !html.contains("计划"), "目录里照抄标题的也要换：{html}");
    assert_eq!((html.matches(">见 未公开的内容</a>").count(), html.matches(">回去</a>").count()), (4, 1), "{html}");
    let html = public("[![](a.png)](没有/.md) [![](a.png)](没有.md)");
    assert_eq!(html.matches("<img").count(), 2, "没有字的不算写着名字：{html}");
    let html = public("# 见 [[有题目]]\n\n[见 有题目](#见-有题目)");
    assert!(
        html.contains("<h1 id=\"见-有题目\">见 <a class=\"mk-link\" href=\"/t\">题目 &lt;1&gt;</a></h1>"),
        "{html}"
    );
    assert!(html.contains("<a href=\"#见-有题目\">见 有题目</a>"), "没有要藏的就不动：{html}");
    assert_eq!(
        line(&public("![见 [[秘密]] ![a](秘密.png) ![[秘密.png]] ![b](c.png)](x.png)")),
        r#"<img src="/x.png" alt="见 未公开的内容   b">"#
    );
    assert_eq!(line(&public("[[秘密]]")), line(&public("[[没有]]")), "找不到和不可见看不出区别");
    assert_eq!(line(&public("[[内部文件夹/茶]]")), r#"<a class="mk-link" href="/内部文件夹/茶">茶</a>"#);
    assert_eq!(public("- [ ] x"), "<ul>\n<li class=\"mk-task\"><input type=\"checkbox\" disabled=\"\"> x</li>\n</ul>");
}

#[test]
fn 账号块自己看也只有空位() {
    let html = private("```server\npassword: hunter2\n```\n字");
    assert_eq!(html, "<div class=\"mk-credential\"></div>\n<p>字</p>");
}

#[test]
fn 提示块() {
    assert_eq!(
        private("> [!WARNING]- 小心 *烫*\n> 水开了"),
        "<details class=\"mk-callout\" data-callout=\"warning\">\n<summary class=\"mk-callout-title\">小心 <em>烫</em></summary>\n\
         <div class=\"mk-callout-body\">\n<p>水开了</p>\n</div></details>"
    );
    assert!(private("> [!tip]+\n> 字").contains("<details class=\"mk-callout\" data-callout=\"tip\" open=\"\">"));
    let title = |language| {
        let options = RenderOptions { language, ..RenderOptions::private(&resolve) };
        let html = render("> [!NOTE]\n> x", &options);
        html.split("mk-callout-title\">").nth(1).and_then(|rest| rest.split('<').next()).unwrap().to_owned()
    };
    assert_eq!((title(Language::Chinese), title(Language::English)), ("备注".into(), "Note".into()));
}

#[test]
fn 列表的松紧和编号() {
    assert_eq!(private("3. 一\n4. 二"), "<ol start=\"3\">\n<li>一</li>\n<li>二</li>\n</ol>");
    assert_eq!(private("- 一\n\n- 二"), "<ul>\n<li>\n<p>一</p>\n</li>\n<li>\n<p>二</p>\n</li>\n</ul>");
    assert_eq!(
        private("- 一\n  > 引\n- 二"),
        "<ul>\n<li>一\n<blockquote>\n<p>引</p>\n</blockquote>\n</li>\n<li>二</li>\n</ul>"
    );
}

#[test]
fn 表格() {
    assert_eq!(
        private("| a | b |\n| - | -: |\n| 1 | [[x\\|y]] |\n"),
        "<table>\n<thead>\n<tr>\n<th>a</th>\n<th align=\"right\">b</th>\n</tr></thead>\n<tbody>\n<tr>\n<td>1</td>\n\
         <td align=\"right\"><a class=\"mk-link\" href=\"/x\">y</a></td>\n</tr>\n</tbody></table>"
    );
    let html = private("| a |\n| - |\n\n字\n\n| b |\n| - |\n| c |\n");
    assert_eq!(html.matches("<tbody>").count(), 1, "只有表头的没有表体：{html}");
}

#[test]
fn 脚注() {
    let html = private("甲[^b]乙[^a]丙[^b]\n\n[^a]: 一\n[^b]: 二\n\n    又一段[^a]\n[^没用到]: 三");
    assert!(html.contains(r##"<a href="#fn:1" id="fnref:1">1</a>"##), "{html}");
    assert!(html.contains(r##"<a href="#fn:1" id="fnref:1:2">1</a>"##), "{html}");
    let (first, second) = (html.find("<li id=\"fn:1\">").unwrap(), html.find("<li id=\"fn:2\">").unwrap());
    assert!(
        html[first..second].contains("<p>二</p>") && html[second..].contains("一 <a class=\"mk-footnote-back\""),
        "{html}"
    );
    assert!(!html.contains('三'), "没用到的不输出：{html}");
    check(&html);
}

#[test]
fn 折行() {
    assert_eq!(
        private("第一行，\n第二行\nabc\ndef **中**\n文"),
        "<p>第一行，第二行\nabc\ndef <strong>中</strong>文</p>"
    );
    assert_eq!(private("一  \n二"), "<p>一<br>\n二</p>");
}

#[test]
fn 成片的特殊字符原样输出() {
    let text = "a & b · \"c\" <> ".repeat(2000);
    let html = private(&text);
    assert_eq!(crate::syntax::html::visible_text(&html), text.trim(), "中间插的记号要去干净");
    let code = format!("```\n{}\n```", "&& \u{FDD0}".repeat(5000));
    assert_eq!(private(&code).matches("&amp;&amp; ").count(), 5000);
    assert!(!private(&code).contains('\u{FDD0}'));
    let entities = private(&format!("<div>{}</div>", "&nbsp;&copy;x".repeat(3000)));
    assert_eq!(entities, format!("<div>{}</div>", "&nbsp;©x".repeat(3000)));
}

#[test]
fn 嵌套太深也走得完() {
    for text in
        [">".repeat(20_000) + "x", "- ".repeat(5_000) + "x", "<div>".repeat(20_000) + "\n\nx", "*a **b ".repeat(5_000)]
    {
        check(&private(&text));
    }
}
