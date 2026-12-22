use markio_doc::render::{Address, LinkRequest, RenderOptions};
use markio_doc::{BlockKind, analyze, render};

use super::*;

/// 排好再读。写着“公开”的链接能点，其余的都藏起来。
fn page(text: &str) -> (String, Reading) {
    let resolve = |request: &LinkRequest<'_>| match request.target.contains("公开") {
        true => Address::Found { url: "/a/x".into(), title: Some("公开的那篇".into()) },
        false => Address::Hidden,
    };
    let html = render(text, &RenderOptions::public(&resolve));
    let reading = read(&html);
    (html, reading)
}

fn sections(text: &str) -> Vec<(Option<String>, String)> {
    let passages = page(text).1.passages;
    passages.into_iter().map(|p| (p.section.map(|s| s.title), p.text)).collect()
}

const LONG: &str = "# 坚果云多久同步一次

第三方应用访问有次数限制，*每 15 分钟*检查一次。
接在后面的一行。

- 免费版
- 专业版
  - 更多一些

## 为什么

> 引用的一句。
>
> ### 引用里的小标题
>
> 小标题下面的。

回到“为什么”。[^1]

| 版本 | 次数 |
| --- | --- |
| 免费 | 600 |

> [!tip] 提示
> 提示里的话。

## 代码

```sh
markio serve \\
  --listen 127.0.0.1:8750
```

设 $a < b$，再看 `a & b`。

1. 第一步
2. 第二步

[^1]: 脚注里的话。
";

#[test]
fn 按小节分段锚点和网页一致() {
    let (html, reading) = page(LONG);
    assert_eq!(reading.title.as_deref(), Some("坚果云多久同步一次"));
    for section in reading.passages.iter().filter_map(|p| p.section.as_ref()) {
        assert!(html.contains(&format!("id=\"{}\"", section.anchor)), "{section:?}");
        assert!(reading.ids.contains(&section.anchor));
    }
    let why = Some("为什么".to_owned());
    let expected = [
        (
            Some("坚果云多久同步一次".to_owned()),
            "第三方应用访问有次数限制，每 15 分钟检查一次。接在后面的一行。\n免费版\n专业版\n更多一些",
        ),
        (why.clone(), "引用的一句。"),
        (Some("引用里的小标题".into()), "小标题下面的。"),
        (why, "回到“为什么”。\n版本\t次数\n免费\t600\n提示\n提示里的话。"),
        (Some("代码".into()), "markio serve \\\n  --listen 127.0.0.1:8750\n设 a < b，再看 a & b。\n第一步\n第二步"),
        (None, "脚注里的话。"),
    ];
    assert_eq!(sections(LONG), expected.map(|(section, text)| (section, text.to_owned())));
}

/// 解析器给的块是标准答案。没有内部链接时，段落里的字应当和它一样多，不多也不少。
#[test]
fn 没有内部链接时和解析出来的块一字不差() {
    let solid = |text: &str| text.split_whitespace().collect::<String>();
    let analysis = analyze(LONG);
    let mut blocks: Vec<String> = analysis
        .blocks
        .iter()
        .filter(|block| block.kind != BlockKind::Heading)
        .map(|block| solid(&block.text))
        .collect();
    let mut shown = String::new();
    page(LONG).1.passages.iter().for_each(|passage| shown.push_str(&solid(&passage.text)));
    blocks.retain(|block| match shown.find(block.as_str()) {
        Some(at) => {
            shown.replace_range(at..at + block.len(), "");
            false
        }
        None => true,
    });
    assert!(blocks.is_empty(), "少了：{blocks:?}");
    assert_eq!(shown, "", "多出来的");
}

#[test]
fn 网页上没有的段落里也没有() {
    let text = "---\npublish: true\nasked:\n  - 金丝雀属性\n---\n
<!-- 金丝雀注释 -->

# 关于 [[内部/金丝雀名单]]

见 [[内部/金丝雀名单]]、[[内部/金丝雀名单|那份名单]]、[文字](内部/金丝雀.md \"金丝雀悬停\")、[[公开/坚果云]]。

![[内部/金丝雀图.png]] ![说明](金丝雀.png)

前面 <!-- 金丝雀 --> 后面

```server
user: 金丝雀
```

```mermaid
graph LR; A[金丝雀图表]-->B
```
";
    let (html, reading) = page(text);
    let shown = format!("{:?}", reading.passages);
    assert!(!shown.contains("金丝雀"), "{shown}");
    // 图表的源码网页上有，只是不拿来当原话引用。
    assert_eq!(html.matches("金丝雀").count(), html.matches("金丝雀图表").count(), "{html}");
    assert_eq!(reading.title.as_deref(), Some("关于 未公开的内容"));
    let expected = "见 未公开的内容、那份名单、文字、公开的那篇。\n说明\n前面 后面";
    assert_eq!(sections(text), [(Some("关于 未公开的内容".to_owned()), expected.to_owned())]);
}

#[test]
fn 太长的在句子之间切开() {
    let sentence = "这一句正好二十个字，用来凑出很长的一段话。";
    let count = sentence.chars().count();
    let texts: Vec<String> = sections(&sentence.repeat(100)).into_iter().map(|(_, text)| text).collect();
    assert_eq!(texts.concat(), sentence.repeat(100));
    for text in &texts {
        assert!(text.ends_with('。') && text.chars().count() <= LENGTH && text.chars().count() % count == 0, "{text}");
    }
    assert!(texts.len() <= 100 * count / LENGTH + 2, "也不会切得太碎：{}", texts.len());

    let solid = "字".repeat(2_500);
    let lengths: Vec<usize> = sections(&solid).iter().map(|(_, text)| text.chars().count()).collect();
    assert_eq!(lengths, [1_000, 1_000, 500], "一个标点都没有的只能硬切");
    let short: Vec<_> = sections(&"短的一段。\n\n".repeat(300));
    assert!(short.len() < 10 && short.iter().all(|(_, text)| text.chars().count() < LENGTH * 2), "短的合在一起");
}

#[test]
fn 自己写的_html_也读得对() {
    let text = "<h1 align=\"center\">大标题</h1>\n\n<table><tr><td>甲</td><td>乙</td></tr></table>\n\n甲<br>乙 H<sub>2</sub>O\n\n<details><summary>更多</summary>\n\n里面\n\n</details>\n";
    assert_eq!(sections(text), [(None, "大标题\n甲\t乙\n甲\n乙 H2O\n更多\n里面".to_owned())]);
    assert_eq!(page("## \n\n正文").1.passages.len(), 1, "空标题不算一节");
    assert!(page("").1.passages.is_empty());
}
