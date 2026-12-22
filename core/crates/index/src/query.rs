//! 把搜索框里的一行字读成要找什么。写法见 [`Index::search`](crate::Index::search)。
//!
//! 查询文字从不直接拼进全文检索的语法里：先切成词，只剩字母、数字和汉字，再由这里加上引号。
//! 所以里面写了什么符号都不会出错，也改不了查询的意思。

use markio_doc::links::key;

use crate::cut::Cut;
use crate::lists::tag_key;
use crate::phrase::Phrase;

/// 再长的查询多半是误粘，后面的不看。
const LONGEST: usize = 1000;
/// 一次最多找这么多个词。
const MOST: usize = 32;

#[derive(Debug, Default, PartialEq)]
pub(crate) struct Query {
    /// 每一个都要有。
    pub wanted: Vec<Phrase>,
    /// 一个也不能有。
    pub unwanted: Vec<Phrase>,
    pub filters: Vec<Filter>,
}

#[derive(Debug, PartialEq)]
pub(crate) struct Filter {
    pub on: On,
    /// 折叠过的，和库里存的写法一致。
    pub value: String,
    pub negated: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum On {
    Tag,
    Path,
}

/// 查询里用空格或引号隔开的一项。
struct Item<'a> {
    negated: bool,
    on: Option<On>,
    quoted: bool,
    text: &'a str,
}

impl Query {
    pub fn parse(text: &str) -> Self {
        let end = text.char_indices().nth(LONGEST).map_or(text.len(), |(at, _)| at);
        let mut rest = &text[..end];
        let mut query = Self::default();
        while let Some(item) = next(&mut rest) {
            // 后面没有别的了，最后一个词可能还没打完。
            query.add(&item, rest.is_empty());
        }
        query.wanted.truncate(MOST);
        query.unwanted.truncate(MOST);
        query.filters.truncate(MOST);
        query
    }

    fn add(&mut self, item: &Item<'_>, typing: bool) {
        if let Some(on) = item.on {
            let value = match on {
                On::Tag => tag_key(item.text),
                On::Path => key(&item.text.trim().replace('\\', "/")),
            };
            if !value.is_empty() {
                self.filters.push(Filter { on, value, negated: item.negated });
            }
            return;
        }
        let cut = Cut::of(item.text);
        if item.negated {
            self.unwanted.extend(Phrase::exact(&cut));
        } else if item.quoted {
            self.wanted.extend(Phrase::exact(&cut));
        } else {
            self.wanted.extend(Phrase::split(&cut, item.text, typing));
        }
    }
}

/// 取下一项，`rest` 停在它后面。
fn next<'a>(rest: &mut &'a str) -> Option<Item<'a>> {
    let mut text = rest.trim_start();
    if text.is_empty() {
        *rest = text;
        return None;
    }
    // 单独的横线、`--help` 这样的不是排除。
    let after = text.strip_prefix(['-', '－']).filter(|after| !after.starts_with(['-', '－']));
    let after = after.filter(|after| after.starts_with(|c: char| !c.is_whitespace()));
    let negated = after.is_some();
    text = after.unwrap_or(text);
    let mut on = None;
    if let Some((name, value)) = name(text) {
        (on, text) = (Some(name), value);
    }

    let quote = text.chars().next().and_then(|open| Some((open.len_utf8(), closing(open)?)));
    let (inside, after) = match quote {
        // 没写完的引号一直算到末尾。
        Some((open, close)) => text[open..].split_once(close).unwrap_or((&text[open..], "")),
        None => {
            let end = text.find(|c: char| c.is_whitespace() || closing(c).is_some()).unwrap_or(text.len());
            text.split_at(end)
        }
    };
    *rest = after;
    let mut item = Item { negated, on, quoted: quote.is_some(), text: inside };
    if on.is_none() && quote.is_none() && is_tag(inside) {
        item.on = Some(On::Tag);
    }
    Some(item)
}

/// 开头写着按什么筛。冒号可以是全角的。
fn name(text: &str) -> Option<(On, &str)> {
    let (name, value) = text.split_once([':', '：'])?;
    let on = [("tag", On::Tag), ("path", On::Path)].into_iter().find(|(known, _)| name.eq_ignore_ascii_case(known))?;
    Some((on.1, value))
}

/// 全是数字的不是标签，`#12` 多半是编号。
fn is_tag(text: &str) -> bool {
    let name = text.strip_prefix('#').filter(|name| !name.starts_with('#'));
    name.is_some_and(|name| name.chars().any(|c| c.is_alphabetic()))
}

/// 引号用什么来收尾。弯引号不分左右，输入法给出来的常常不成对。
fn closing(open: char) -> Option<&'static [char]> {
    match open {
        '"' | '“' | '”' | '＂' => Some(&['"', '“', '”', '＂']),
        '「' => Some(&['」']),
        '『' => Some(&['』']),
        _ => None,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// 要的写成词，不要的前面加 `-`，筛选写成 `tag=`、`path=`。
    fn read(text: &str) -> String {
        let query = Query::parse(text);
        let phrases = |phrases: &[Phrase], sign: &str| -> Vec<String> {
            phrases.iter().map(|phrase| format!("{sign}{}", phrase.expression(crate::field::Field::Body))).collect()
        };
        let filters = query.filters.iter().map(|filter| {
            let sign = if filter.negated { "-" } else { "" };
            let on = if filter.on == On::Tag { "tag" } else { "path" };
            format!("{sign}{on}={}", filter.value)
        });
        [phrases(&query.wanted, ""), phrases(&query.unwanted, "-"), filters.collect()].concat().join(" ")
    }

    #[test]
    fn 空格隔开的每个词都要有() {
        assert_eq!(read("茶叶　水温"), r#""茶叶" "水温""#);
        assert_eq!(read("数据库 备份"), r#""数据 据库" "备份""#);
        assert_eq!(read("茶"), r#""茶"*"#, "单个字找以它开头的两字组");
        assert_eq!(read("  "), "");
    }

    #[test]
    fn 中英文连着写的分开找() {
        assert_eq!(read("NAS备份"), r#""nas" "备份""#);
        assert_eq!(read("用docker-compose部署 "), r#""用"* "docker compose" "部署""#);
        assert_eq!(read("备份、恢复"), r#""备份" "恢复""#);
    }

    #[test]
    fn 数字和单个字连着写的不拆开() {
        assert_eq!(read("第3章"), r#""第 3 章"*"#);
        assert_eq!(read("C语言"), r#""c 语言""#);
        assert_eq!(read("2026年计划"), r#""2026 年计 计划""#);
        assert_eq!(read("v1.2.3 "), r#""v1 2 3""#);
    }

    #[test]
    fn 没打完的英文词按开头找() {
        assert_eq!(read("dock"), r#""dock"*"#);
        assert_eq!(read("dock "), r#""dock""#, "打了空格就是打完了");
        assert_eq!(read("dock 备份"), r#""dock" "备份""#, "只有最后一个可能没打完");
        assert_eq!(read("a"), r#""a""#, "一个字母开头的词太多");
        assert_eq!(read("\"dock\""), r#""dock""#);
    }

    #[test]
    fn 引号里的连着找_没写完的算到末尾() {
        assert_eq!(read("\"茶叶水温\""), r#""茶叶 叶水 水温""#);
        assert_eq!(read("“绿茶 NAS”"), r#""绿茶 茶 nas""#);
        assert_eq!(read("「绿茶」『红茶』"), r#""绿茶" "红茶""#);
        assert_eq!(read("茶\"水温 高"), r#""茶"* "水温 温 高"*"#);
        assert_eq!(read("“绿茶“ 红茶"), r#""绿茶" "红茶""#, "引号打错了方向");
    }

    #[test]
    fn 横线开头的是排除() {
        assert_eq!(read("茶 -红茶 －白茶"), r#""茶"* -"红茶" -"白茶""#);
        assert_eq!(read("-\"红茶 水温\""), r#"-"红茶 茶 水温""#);
        assert_eq!(read("-NAS备份"), r#"-"nas 备份""#, "排除的不拆开，拆开就排除得太多");
        assert_eq!(read("-app"), r#"-"app""#, "不能连 apple 也排除");
        assert_eq!(read("- 茶 --help"), r#""茶"* "help"*"#, "单独的横线、两条横线不是排除");
        assert_eq!(read("a-b "), r#""a b""#);
    }

    #[test]
    fn 按标签和路径筛() {
        assert_eq!(read("tag:读书 Path:工作/2026 茶叶"), r#""茶叶" tag=读书 path=工作/2026"#);
        assert_eq!(read("TAG：#读书/唐代/"), "tag=读书/唐代");
        assert_eq!(read("-tag:草稿 -path:归档"), "-tag=草稿 -path=归档");
        assert_eq!(read(r#"path:"我的 笔记" tag:"#), "path=我的 笔记", "空着的不算");
        assert_eq!(read(r"path:工作\2026"), "path=工作/2026");
        assert_eq!(read("#Rust #12 ##标题 C#"), r#""12" "标题" "c" tag=rust"#);
        assert_eq!(read("http://a.b"), r#""http a b""#, "别的冒号不是筛选");
    }

    #[test]
    fn 符号改不了语法() {
        for odd in
            ["*", "\"", "\"\"", "'", "(", ")", "^", ":", "{}", "+", "\0", "🍵", "-", "--", "-\"", "tag:\"", "&|~"]
        {
            assert_eq!(read(odd), "", "{odd}");
        }
        assert_eq!(read("茶叶\" OR piece:*"), r#""茶叶" "or piece""#);
        assert_eq!(read("NEAR(茶叶, 5) AND NOT x"), r#""near" "茶叶" "5" "and" "not" "x""#);
        assert_eq!(read("茶叶\0'; DROP TABLE doc;--"), r#""茶叶" "drop" "table" "doc""#);
    }

    #[test]
    fn 太长的只看前面() {
        let query = Query::parse(&"茶叶 ".repeat(10_000));
        assert_eq!(query.wanted.len(), MOST);
        assert!(read(&"长".repeat(100_000)).len() < 3000);
    }
}
