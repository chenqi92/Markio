//! 只读得懂服务器回应的小 XML 阅读器。
//!
//! 列目录的回应可能有几十兆，所以不建整棵树，而是把根下面的元素逐个交出去。用不着的
//! 元素连同里面的东西一概不留：几个字节的空标签，留下来要占几十倍的内存。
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
/// 说一个文件用不了这么多元素、这么多字。
const MOST_NODES: usize = 200;
const MOST_TEXT: usize = 64 * 1024;

/// 用得着的元素：头两行是 WebDAV 的，后面是对象存储的。
const KNOWN: [&str; 29] = [
    "multistatus",
    "response",
    "href",
    "propstat",
    "prop",
    "status",
    "resourcetype",
    "collection",
    "getcontentlength",
    "getlastmodified",
    "getetag",
    "id",
    "ListBucketResult",
    "Contents",
    "Key",
    "Size",
    "ETag",
    "LastModified",
    "StorageClass",
    "KeyCount",
    "Prefix",
    "Delimiter",
    "CommonPrefixes",
    "EncodingType",
    "IsTruncated",
    "NextContinuationToken",
    "Error",
    "Code",
    "Region",
];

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
    pub name: &'static str,
    pub text: String,
    pub kids: Vec<Node>,
    /// 里面还有用不着的元素，没有留下来。
    pub has_others: bool,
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
    let mut desk = Desk::default();
    loop {
        let (space, event) =
            reader.read_resolved_event().map_err(|e| Error::corrupt(format!("回应不是合法的 XML：{e}")))?;
        if let Event::Start(tag) | Event::Empty(tag) = &event {
            let (space, name) = (space_of(&space)?, tag.local_name().into_inner());
            if desk.is_outside() && (desk.closed || !is_root(space, name)) {
                let shown: String = name.chars().take(40).collect();
                return Err(Error::corrupt(format!("回应里出现了意外的元素 {shown}")));
            }
            desk.begin(space, name)?;
        }
        match event {
            Event::Empty(_) | Event::End(_) => desk.end()?.map_or(Ok(()), &mut visit)?,
            Event::Text(t) => desk.text(&t.xml10_content())?,
            Event::CData(t) => desk.text(&t.xml10_content())?,
            Event::GeneralRef(r) => desk.text(entity(&r)?.encode_utf8(&mut [0; 4]))?,
            Event::DocType(_) => return Err(Error::corrupt("回应里有文档类型声明，不是目录数据")),
            Event::Eof if desk.closed => return Ok(()),
            Event::Eof => return Err(Error::corrupt("回应没有收完整")),
            _ => {}
        }
    }
}

/// 读到一半的样子。
#[derive(Default)]
struct Desk {
    /// 正在读的元素，从根到最里层。
    open: Vec<Node>,
    /// 正在一个用不着的元素里面，到了第几层。
    ignored: usize,
    /// 根已经收尾了。
    closed: bool,
    /// 根下面的这一个元素用掉了多少。
    nodes: usize,
    bytes: usize,
}

impl Desk {
    fn is_outside(&self) -> bool {
        self.open.is_empty()
    }

    fn begin(&mut self, space: Space, name: &str) -> Result<()> {
        if self.open.len() + self.ignored >= DEEPEST {
            return Err(Error::corrupt("回应里的元素套得太深"));
        }
        match KNOWN.into_iter().find(|known| *known == name).filter(|_| self.ignored == 0) {
            Some(name) => {
                self.nodes += 1;
                self.open.push(Node { space, name, text: String::new(), kids: Vec::new(), has_others: false });
                self.check_size()
            }
            None => {
                self.ignored += 1;
                if let Some(parent) = self.open.last_mut() {
                    parent.has_others = true;
                }
                Ok(())
            }
        }
    }

    /// 收尾的正好是根下面的一个元素，就把它交出去。
    fn end(&mut self) -> Result<Option<Node>> {
        if self.ignored > 0 {
            self.ignored -= 1;
            return Ok(None);
        }
        let Some(done) = self.open.pop() else { return Err(Error::corrupt("回应里的标签对不上")) };
        match self.open.as_mut_slice() {
            [] => self.closed = true,
            [_] => {
                (self.nodes, self.bytes) = (0, 0);
                return Ok(Some(done));
            }
            [.., parent] => parent.kids.push(done),
        }
        Ok(None)
    }

    fn text(&mut self, text: &str) -> Result<()> {
        match self.open.as_mut_slice() {
            _ if self.ignored > 0 => Ok(()),
            [] if text.trim().is_empty() => Ok(()),
            [] => Err(Error::corrupt("目录数据外面还有别的内容，对方可能中途出错了")),
            // 根自己的文字只是换行和缩进，用不着。
            [_] => Ok(()),
            [.., node] => {
                node.text.push_str(text);
                self.bytes += text.len();
                self.check_size()
            }
        }
    }

    fn check_size(&self) -> Result<()> {
        if self.nodes > MOST_NODES || self.bytes > MOST_TEXT {
            return Err(Error::corrupt("回应里有一条长得不像话"));
        }
        Ok(())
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
        let deep = format!(r#"<multistatus xmlns="DAV:"><href>{}</href></multistatus>"#, "<href>".repeat(100));
        assert!(read(&deep).is_err());
        let bomb = r#"<!DOCTYPE x [<!ENTITY a "aaaa">]><multistatus xmlns="DAV:"><href>&a;</href></multistatus>"#;
        assert!(read(bomb).is_err());
    }

    #[test]
    fn 用不着的元素不留下来() {
        let text = r#"<multistatus xmlns="DAV:"><response><a>字<href>/假的</href></a><href>/a<b/>b</href><c/></response></multistatus>"#;
        let nodes = read(text).unwrap();
        assert_eq!((nodes[0].kids.len(), nodes[0].text_of("href")), (1, Some("/ab")));
        assert!(nodes[0].has_others && nodes[0].text.is_empty());
        let filler = "<a/>".repeat(100_000);
        let long = format!(r#"<multistatus xmlns="DAV:"><response>{filler}</response></multistatus>"#);
        assert!(read(&long).unwrap()[0].kids.is_empty());
    }

    #[test]
    fn 一条撑得太大就不读了() {
        let one =
            |inner: String| read(&format!(r#"<multistatus xmlns="DAV:"><response>{inner}</response></multistatus>"#));
        assert!(one("<href/>".repeat(MOST_NODES)).is_err());
        assert!(one("字".repeat(MOST_TEXT / 3 + 1)).is_err());
        assert!(one("字".repeat(1000)).is_ok());
        // 上限按条算，条数多没关系。
        let many = "<response><href>/a</href></response>".repeat(MOST_NODES * 2);
        assert_eq!(read(&format!(r#"<multistatus xmlns="DAV:">{many}</multistatus>"#)).unwrap().len(), MOST_NODES * 2);
    }
}
