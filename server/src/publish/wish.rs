//! 文档开头的属性里，和公开有关的那几样。属性是唯一真相，服务端只读不改。

use markio_doc::{Field, FrontMatter, Value, analyze};

/// 表示想公开的几种写法。
const YES: [&str; 4] = ["true", "yes", "是", "公开"];

/// 作者写在属性里的打算，都还没有检查过能不能用。
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(super) struct Wish {
    pub public: bool,
    pub title: Option<String>,
    pub slug: Option<String>,
    pub locale: Option<String>,
    pub group: Option<String>,
    /// 别的文档可以用这些名字链接过来。
    pub aliases: Vec<String>,
}

impl Wish {
    /// 只看开头那一段。整篇解析要慢得多，而绝大多数文档并不想公开。
    pub fn of(text: &str) -> Self {
        let head = head(text);
        Self::read(analyze(head).front.as_ref(), head)
    }

    /// `front` 是从 `text` 里解析出来的。
    pub fn read(front: Option<&FrontMatter>, text: &str) -> Self {
        let Some(front) = front else { return Self::default() };
        let first = |names| fields(front, names).find_map(|field| words(field, text));
        Self {
            public: says_yes(front, text),
            title: first(["title", "标题"]),
            slug: first(["slug", "网址"]),
            locale: first(["locale", "语言"]),
            group: first(["group", "分组"]),
            aliases: front.aliases(),
        }
    }
}

/// 开头的属性，含上下两条 `---`。没有属性、没写完的是空的。
pub(super) fn head(text: &str) -> &str {
    let is_fence = |line: &str| line.trim_end_matches([' ', '\t', '\r', '\n']) == "---";
    let start = text.strip_prefix('\u{FEFF}').unwrap_or(text);
    let mut end = text.len() - start.len();
    let mut opened = false;
    // 换行也可能只有一个回车。
    for line in start.split_inclusive(['\n', '\r']) {
        end += line.len();
        match (opened, is_fence(line)) {
            (false, false) => return "",
            (false, true) => opened = true,
            (true, false) => {}
            (true, true) => return &text[..end],
        }
    }
    ""
}

/// 中英文两种写法都有、说的又不一样时，按不公开算。
fn says_yes(front: &FrontMatter, text: &str) -> bool {
    let yes = |field| words(field, text).is_some_and(|said| YES.iter().any(|yes| said.eq_ignore_ascii_case(yes)));
    let mut said = fields(front, ["publish", "公开"]).peekable();
    said.peek().is_some() && said.all(yes)
}

fn fields<'a>(front: &'a FrontMatter, names: [&'static str; 2]) -> impl Iterator<Item = &'a Field> {
    // 按给的名字排先后，不按写在前面还是后面。
    names.into_iter().flat_map(|name| front.fields.iter().filter(move |field| field.key.eq_ignore_ascii_case(name)))
}

/// 写成一行的文字。空的、列表和看不懂的写法是 `None`。
fn words(field: &Field, text: &str) -> Option<String> {
    let written = match &field.value {
        Value::Text(written) => written,
        // 网址写 `007`、题目写 `2.0`，都要按写的那样，不能当成数算过再写回来。
        Value::Number(_) | Value::Bool(_) => field.span.of(text).split_once(':')?.1,
        Value::List(_) | Value::Raw { .. } => return None,
    };
    let written = written.split_whitespace().collect::<Vec<_>>().join(" ");
    let written: String = written.chars().filter(|c| !c.is_control()).collect();
    (!written.is_empty()).then_some(written)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn read(front: &str) -> Wish {
        Wish::of(&format!("---\n{front}\n---\n正文\n"))
    }

    #[test]
    fn 只看开头和整篇解析的结果一样() {
        for text in [
            "---\npublish: true\n---\n# 题目\n",
            "\u{FEFF}---\npublish: true\n---\n",
            "---\r\npublish: true\r\nslug: a\r\n---\r\n正文\r\n",
            "---\rpublish: true\r---\r正文",
            "--- \npublish: true\n---\t",
            "---\npublish: |\n  true\n---\n",
            "---\n---\npublish: true\n---\n",
            "---\npublish: true\n正文，忘了写完",
            "---\n\n这是分隔线\n\n---\npublish: true\n---\n",
            "\n---\npublish: true\n---\n",
            " ---\npublish: true\n---\n",
            "publish: true\n",
            "---",
            "",
        ] {
            assert_eq!(analyze(head(text)).front, analyze(text).front, "{text:?}");
        }
        assert!(Wish::of("---\rpublish: true\r---\r正文").public);
        assert!(Wish::of("\u{FEFF}---\npublish: true\n---\n").public);
    }

    #[test]
    fn 哪些写法算想公开() {
        for yes in ["true", "True", "yes", "YES", "是", "公开", "\"true\"", " 公开  # 说明"] {
            assert!(read(&format!("publish: {yes}")).public, "{yes}");
            assert!(read(&format!("公开: {yes}")).public, "{yes}");
        }
        for no in ["false", "no", "否", "不公开", "", "1", "[true]", "草稿", "~"] {
            assert!(!read(&format!("publish: {no}")).public, "{no}");
        }
        assert!(!read("title: 公开").public, "别的属性里写的不算");
        assert!(read("Publish: true").public, "不分大小写");
        assert!(read("publish: true\n公开: 是").public);
        for both in ["publish: true\n公开: 否", "publish: false\n公开: 是", "publish: true\npublish: false"] {
            assert!(!read(both).public, "说法不一样时按不公开算：{both}");
        }
        assert_eq!(Wish::of("没有属性\n"), Wish::default());
    }

    #[test]
    fn 中英文名字都认() {
        let wish =
            read("publish: true\n标题: 坚果云\n网址: jianguoyun\n语言: en\n分组: \"来源 \"\naliases: [坚果, nut]");
        assert_eq!(wish.title.as_deref(), Some("坚果云"));
        assert_eq!(wish.slug.as_deref(), Some("jianguoyun"));
        assert_eq!((wish.locale.as_deref(), wish.group.as_deref()), (Some("en"), Some("来源")));
        assert_eq!(wish.aliases, ["坚果", "nut"]);
        let wish = read("网址: 乙\nslug: 2026\ntitle:\n标题: 甲");
        assert_eq!((wish.slug.as_deref(), wish.title.as_deref()), (Some("2026"), Some("甲")), "先看英文的，空的不算");
        let wish = read("title: 2.0  # 版本\nslug: 007\ngroup: True");
        assert_eq!((wish.title.as_deref(), wish.slug.as_deref()), (Some("2.0"), Some("007")), "写的什么样就什么样");
        assert_eq!(wish.group.as_deref(), Some("True"));
    }
}
