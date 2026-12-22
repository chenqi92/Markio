//! 只读得懂服务器回应的小 XML 阅读器。
//!
//! 列目录的回应可能有几十兆，所以不建整棵树，而是把根下面的元素逐个交出去。
//! 根没有闭合、后面还跟着别的东西，都说明回应断了或者中途出过错，一律报错：
//! 有的服务器列到一半失败，照样会把 XML 收好尾，再在后面补一句出错说明。

use markio_base::{Error, Result};
use quick_xml::NsReader;
use quick_xml::events::{BytesRef, Event};
use quick_xml::name::{Namespace, ResolveResult};

const DAV: &str = "DAV:";
const OWNCLOUD: &str = "http://owncloud.org/ns";
/// 正常的回应只有五六层，套得再深就是有人捣乱。
const DEEPEST: usize = 64;

/// 元素属于哪套词汇。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Space {
    Dav,
    OwnCloud,
    Other,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Node {
    pub space: Space,
    pub name: String,
    pub text: String,
    pub kids: Vec<Node>,
}

impl Node {
    pub fn is(&self, space: Space, name: &str) -> bool {
        self.space == space && self.name == name
    }

    /// 第一个同名的下级，不管属于哪套词汇。
    pub fn find(&self, name: &str) -> Option<&Node> {
        self.kids.iter().find(|n| n.name == name)
    }

    /// 下级的文字，去掉两头的空白。空的算没有。
    pub fn text_of(&self, name: &str) -> Option<&str> {
        self.find(name).map(|n| n.text.trim()).filter(|t| !t.is_empty())
    }
}

/// 把根元素下面的每个元素交给 `visit`。`is_root` 判断根是不是想要的那种。
pub(crate) fn each_child(
    bytes: &[u8],
    is_root: impl Fn(Space, &str) -> bool,
    mut visit: impl FnMut(Node) -> Result<()>,
) -> Result<()> {
    let text = std::str::from_utf8(bytes).map_err(|_| Error::corrupt("回应不是 UTF-8 编码"))?;
    let mut reader = NsReader::from_str(text.trim_start_matches('\u{feff}'));
    // 正在读的元素，从根到最里层。
    let mut open: Vec<Node> = Vec::new();
    let mut closed = false;
    loop {
        let (space, event) =
            reader.read_resolved_event().map_err(|e| Error::corrupt(format!("回应不是合法的 XML：{e}")))?;
        let started = match &event {
            Event::Start(tag) | Event::Empty(tag) => {
                let node = Node {
                    space: space_of(&space)?,
                    name: tag.local_name().into_inner().to_owned(),
                    text: String::new(),
                    kids: Vec::new(),
                };
                if open.is_empty() && (closed || !is_root(node.space, &node.name)) {
                    return Err(Error::corrupt(format!("回应里出现了意外的元素 {}", node.name)));
                }
                if open.len() >= DEEPEST {
                    return Err(Error::corrupt("回应里的元素套得太深"));
                }
                Some(node)
            }
            _ => None,
        };
        if let Some(node) = started {
            open.push(node);
        }
        match event {
            Event::Empty(_) | Event::End(_) => {
                let Some(done) = open.pop() else { return Err(Error::corrupt("回应里的标签对不上")) };
                let level = open.len();
                match open.last_mut() {
                    None => closed = true,
                    Some(_) if level == 1 => visit(done)?,
                    Some(parent) => parent.kids.push(done),
                }
            }
            Event::Text(t) => add_text(&mut open, &t.xml10_content())?,
            Event::CData(t) => add_text(&mut open, &t.xml10_content())?,
            Event::GeneralRef(r) => add_text(&mut open, entity(&r)?.encode_utf8(&mut [0; 4]))?,
            Event::DocType(_) => return Err(Error::corrupt("回应里有文档类型声明，不是目录数据")),
            Event::Eof if closed => return Ok(()),
            Event::Eof => return Err(Error::corrupt("回应没有收完整")),
            _ => {}
        }
    }
}

fn space_of(space: &ResolveResult<'_>) -> Result<Space> {
    match space {
        ResolveResult::Bound(Namespace(DAV)) => Ok(Space::Dav),
        ResolveResult::Bound(Namespace(OWNCLOUD)) => Ok(Space::OwnCloud),
        ResolveResult::Bound(_) | ResolveResult::Unbound => Ok(Space::Other),
        ResolveResult::Unknown(prefix) => Err(Error::corrupt(format!("回应用了没有声明的前缀 {prefix}"))),
    }
}

fn add_text(open: &mut [Node], text: &str) -> Result<()> {
    match open.last_mut() {
        Some(node) => node.text.push_str(text),
        None if text.trim().is_empty() => {}
        None => return Err(Error::corrupt("目录数据外面还有别的内容，对方可能中途出错了")),
    }
    Ok(())
}

fn entity(r: &BytesRef<'_>) -> Result<char> {
    let known = match &*r.xml10_content() {
        "amp" => Some('&'),
        "lt" => Some('<'),
        "gt" => Some('>'),
        "quot" => Some('"'),
        "apos" => Some('\''),
        _ => r.resolve_char_ref().ok().flatten(),
    };
    known.ok_or_else(|| Error::corrupt("回应里有认不得的转义字符"))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn read(text: &str) -> Result<Vec<Node>> {
        let mut out = Vec::new();
        each_child(
            text.as_bytes(),
            |space, name| space == Space::Dav && name == "multistatus",
            |node| {
                out.push(node);
                Ok(())
            },
        )?;
        Ok(out)
    }

    #[test]
    fn 前缀怎么写都认得出() {
        for text in [
            r#"<?xml version="1.0"?><D:multistatus xmlns:D="DAV:"><D:response><D:href>/a</D:href></D:response></D:multistatus>"#,
            r#"<multistatus xmlns="DAV:"><response><href>/a</href></response></multistatus>"#,
            r#"<x:multistatus xmlns:x="DAV:"><y:response xmlns:y="DAV:"><y:href><![CDATA[/a]]></y:href></y:response></x:multistatus>"#,
        ] {
            let nodes = read(text).unwrap();
            assert!(nodes[0].is(Space::Dav, "response"), "{text}");
            assert_eq!(nodes[0].text_of("href"), Some("/a"), "{text}");
        }
    }

    #[test]
    fn 转义字符还原成原文() {
        let text = r#"<multistatus xmlns="DAV:"><href>/a&amp;b&lt;&#x8336;&#33590;&quot;</href></multistatus>"#;
        assert_eq!(read(text).unwrap()[0].text, "/a&b<茶茶\"");
        assert!(read(r#"<multistatus xmlns="DAV:"><href>&nbsp;</href></multistatus>"#).is_err());
    }

    #[test]
    fn 断掉的和掺了别的东西的都不认() {
        let whole = r#"<multistatus xmlns="DAV:"><response><href>/a</href></response></multistatus>"#;
        assert!(read(whole).is_ok());
        assert!(read(&format!("\u{feff}{whole}\n<!-- 注释 -->\n")).is_ok());
        for cut in 1..whole.len() {
            assert!(read(&whole[..cut]).is_err(), "断在 {cut}");
        }
        assert!(read(&format!("{whole}Internal Server Error")).is_err(), "列到一半失败的服务器会在后面补一句");
        assert!(read(&format!("{whole}{whole}")).is_err());
        assert!(read(&format!("Warning: oops{whole}")).is_err());
    }

    #[test]
    fn 网页和别的词汇不当成目录() {
        for text in [
            "",
            "<!DOCTYPE html><html><body>请登录</body></html>",
            "<html><body>请登录</body></html>",
            "<multistatus><response/></multistatus>",
            r#"<multistatus xmlns="http://example.com/"/>"#,
            r#"<D:multistatus><D:response/></D:multistatus>"#,
            r#"<error xmlns="DAV:"/>"#,
        ] {
            assert!(read(text).is_err(), "{text}");
        }
    }

    #[test]
    fn 恶意的深层嵌套和实体声明都拦下() {
        let deep = format!(r#"<multistatus xmlns="DAV:">{}{}</multistatus>"#, "<a>".repeat(100), "</a>".repeat(100));
        assert!(read(&deep).is_err());
        let bomb = r#"<!DOCTYPE x [<!ENTITY a "aaaa">]><multistatus xmlns="DAV:"><href>&a;</href></multistatus>"#;
        assert!(read(bomb).is_err());
    }
}
