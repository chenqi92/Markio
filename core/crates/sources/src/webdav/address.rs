//! 来源的地址：把相对路径变成网址，把回应里的 href 变回相对路径。
//!
//! href 的写法五花八门：带不带主机名、编码用大写还是小写、中文编不编码、文件夹
//! 结尾有没有斜杠都可能不同。所以一律先解码再按段比较，不拿字符串直接比。

use std::sync::{PoisonError, RwLock};

use markio_base::{Error, RelPath, Result};
use percent_encoding::{percent_decode_str, utf8_percent_encode};
use url::Url;

use super::http::{STRICT, parse_address, same_origin};

pub(crate) struct Address {
    /// 总以 `/` 结尾。
    root: Url,
    /// 根路径解码后的各段。
    base: Vec<String>,
    /// 反向代理改过路径、又没有改回应里的 href 时，对方口中的根路径。
    alias: RwLock<Option<Vec<String>>>,
}

/// 一个 href 相对于来源根目录在哪里。
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum Spot {
    /// 根目录以下的各段，空的就是根自己。
    Inside(Vec<String>),
    Outside,
    /// 名字解不出来，附上勉强能看的样子。
    Unreadable(String),
}

impl Address {
    pub fn parse(text: &str, allow_insecure: bool) -> Result<Self> {
        let mut root = parse_address(text, allow_insecure)?;
        if !root.path().ends_with('/') {
            root.set_path(&format!("{}/", root.path()));
        }
        let base = segments(root.path()).map_err(|_| Error::invalid("地址里的路径不是 UTF-8 编码"))?;
        Ok(Self { root, base, alias: RwLock::default() })
    }

    pub fn root(&self) -> &Url {
        &self.root
    }

    pub fn owns(&self, url: &Url) -> bool {
        same_origin(&self.root, url)
    }

    pub fn file(&self, path: &RelPath) -> Result<Url> {
        let mut text = self.root.as_str().to_owned();
        for (i, segment) in path.segments().enumerate() {
            if i > 0 {
                text.push('/');
            }
            text.extend(utf8_percent_encode(segment, STRICT));
        }
        Url::parse(&text).map_err(|_| Error::invalid(format!("{path} 拼不成网址")))
    }

    /// 文件夹的网址带结尾的斜杠，否则不少服务器会先要求跳转一次。
    pub fn folder(&self, path: Option<&RelPath>) -> Result<Url> {
        let Some(path) = path else { return Ok(self.root.clone()) };
        let mut url = self.file(path)?;
        url.set_path(&format!("{}/", url.path()));
        Ok(url)
    }

    pub fn has_alias(&self) -> bool {
        self.alias.read().unwrap_or_else(PoisonError::into_inner).is_some()
    }

    /// 只问根目录自己时，回应里唯一的那一条说的就是根目录，不管它把路径写成什么样。
    pub fn learn_alias(&self, href: &str) {
        if let Ok(found) = segments(path_of(href, &self.root))
            && tail(&self.base, &found).is_none_or(|rest| !rest.is_empty())
        {
            *self.alias.write().unwrap_or_else(PoisonError::into_inner) = Some(found);
        }
    }

    /// `asked` 是当时问的那个文件夹。
    pub fn locate(&self, href: &str, asked: Option<&RelPath>) -> Spot {
        let path = path_of(href, &self.root);
        let found = match segments(path) {
            Ok(found) => found,
            Err(name) => return Spot::Unreadable(name),
        };
        if !path.starts_with('/') {
            // 规范不许这样写，但有的服务器只给一个名字，意思是“就在你问的文件夹里”。
            let folder = asked.into_iter().flat_map(|p| p.segments().map(str::to_owned));
            return Spot::Inside(folder.chain(found).collect());
        }
        let alias = self.alias.read().unwrap_or_else(PoisonError::into_inner);
        let base = alias.as_deref().unwrap_or(&self.base);
        tail(base, &found).map_or(Spot::Outside, |rest| Spot::Inside(rest.to_vec()))
    }
}

/// 去掉 href 里的协议和主机，只留路径。`#` 和 `?` 按名字的一部分算：该编码没编码的
/// 服务器有，在 WebDAV 的 href 里带查询参数的没有。
fn path_of<'a>(href: &'a str, root: &Url) -> &'a str {
    let href = href.trim();
    let after_scheme = match href.split_once("://") {
        Some((scheme, rest)) if !scheme.is_empty() && scheme.bytes().all(|b| b.is_ascii_alphanumeric()) => Some(rest),
        // `//主机/路径` 和多写了一个斜杠的 `//路径` 长得一样，主机对得上才当主机。
        _ => href.strip_prefix("//").filter(|rest| {
            let host = rest.split('/').next().unwrap_or_default();
            root.host_str().is_some_and(|h| host == h || host.starts_with(&format!("{h}:")))
        }),
    };
    after_scheme.map_or(href, |rest| rest.find('/').map_or("/", |at| &rest[at..]))
}

/// 按 `/` 切开再逐段解码。空段和 `.` 不算，所以多余的斜杠和结尾的斜杠都没影响。
/// 解不出来时返回勉强能看的样子。
fn segments(path: &str) -> std::result::Result<Vec<String>, String> {
    let mut out = Vec::new();
    for raw in path.split('/').filter(|s| !matches!(*s, "" | ".")) {
        match percent_decode_str(raw).decode_utf8() {
            Ok(text) => out.push(text.into_owned()),
            Err(_) => return Err(percent_decode_str(path).decode_utf8_lossy().trim_matches('/').to_owned()),
        }
    }
    Ok(out)
}

/// `path` 在 `base` 里面时，返回剩下的部分。前缀不分大小写，也不分重音的两种写法。
pub(crate) fn tail<'a>(base: &[String], path: &'a [String]) -> Option<&'a [String]> {
    let (head, rest) = path.split_at_checked(base.len())?;
    head.iter().zip(base).all(|(a, b)| a == b || folded(a) == folded(b)).then_some(rest)
}

fn folded(segment: &str) -> String {
    RelPath::parse(segment).map_or_else(|_| segment.to_lowercase(), |p| p.folded_key().as_str().to_owned())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn address(text: &str) -> Address {
        Address::parse(text, false).unwrap()
    }

    fn p(text: &str) -> RelPath {
        RelPath::parse(text).unwrap()
    }

    fn inside(segments: &[&str]) -> Spot {
        Spot::Inside(segments.iter().map(|s| (*s).to_owned()).collect())
    }

    #[test]
    fn 特殊字符都编码而且能解回来() {
        let at = address("https://nas.example.com/dav/我的 笔记");
        for name in
            ["a b/c+d#e%20f'g&h;i=j@k!.md", "问：答（一）.md", "图/截图 (1).png", "100%/a?b.md", "cafe\u{301}.md"]
        {
            let url = at.file(&p(name)).unwrap();
            assert!(url.query().is_none() && url.fragment().is_none(), "{url}");
            let expect: Vec<&str> = name.split('/').collect();
            assert_eq!(at.locate(url.as_str(), None), inside(&expect), "{name}");
            assert_eq!(at.locate(url.path(), None), inside(&expect), "{name}");
        }
        assert!(at.folder(Some(&p("读书"))).unwrap().path().ends_with("/%E8%AF%BB%E4%B9%A6/"));
        assert_eq!(at.folder(None).unwrap().path(), "/dav/%E6%88%91%E7%9A%84%20%E7%AC%94%E8%AE%B0/");
    }

    #[test]
    fn 对方怎么写_href_都认得() {
        let at = address("https://nas.example.com/dav/%E6%88%91%E7%9A%84%20%E7%AC%94%E8%AE%B0/");
        for href in [
            "/dav/我的 笔记/茶.md",
            "/dav/%e6%88%91%e7%9a%84%20%e7%ac%94%e8%ae%b0/%e8%8c%b6.md",
            "https://nas.example.com/dav/%E6%88%91%E7%9A%84%20%E7%AC%94%E8%AE%B0/%E8%8C%B6.md",
            "http://127.0.0.1:5005/dav/%E6%88%91%E7%9A%84%20%E7%AC%94%E8%AE%B0/%E8%8C%B6.md",
            "//nas.example.com/dav/我的 笔记/茶.md",
            "//nas.example.com:5006/dav/我的 笔记/茶.md",
            "//dav/我的 笔记//茶.md",
            "/DAV/%E6%88%91%E7%9A%84%20%E7%AC%94%E8%AE%B0/茶.md",
            "\n  /dav/我的 笔记/茶.md/  ",
        ] {
            assert_eq!(at.locate(href, None), inside(&["茶.md"]), "{href}");
        }
        assert_eq!(at.locate("/dav/我的 笔记", None), inside(&[]));
        assert_eq!(at.locate("/dav/我的 笔记/a#b?c.md", None), inside(&["a#b?c.md"]));
        assert_eq!(at.locate("/dav/我的 笔记/a%2Fb.md", None), inside(&["a/b.md"]), "段里面的斜杠留给后面判断");
        for outside in ["/dav/别处/茶.md", "/dav", "/", "https://nas.example.com"] {
            assert_eq!(at.locate(outside, None), Spot::Outside, "{outside}");
        }
        assert!(matches!(at.locate("/dav/%B2%E8.md", None), Spot::Unreadable(_)), "GBK 编码的名字认不出来");
    }

    #[test]
    fn 只给名字的算在问的那个文件夹里() {
        let at = address("https://nas.example.com/dav/");
        assert_eq!(at.locate("%E8%8C%B6.md", Some(&p("读书"))), inside(&["读书", "茶.md"]));
        assert_eq!(at.locate("./", Some(&p("读书"))), inside(&["读书"]));
        assert_eq!(at.locate("茶.md", None), inside(&["茶.md"]));
    }

    #[test]
    fn 代理改过前缀也对得上() {
        let at = address("https://home.example.com/notes/");
        assert_eq!(at.locate("/volume1/dav/茶.md", None), Spot::Outside);
        at.learn_alias("/volume1/dav/");
        assert!(at.has_alias());
        assert_eq!(at.locate("/volume1/dav/茶.md", None), inside(&["茶.md"]));

        // 用户的地址就是域名本身时，对方的整条路径看上去都像在里面，更要以对方说的为准。
        let at = address("https://home.example.com/");
        at.learn_alias("/dav/");
        assert_eq!(at.locate("/dav/茶.md", None), inside(&["茶.md"]));
        assert_eq!(at.locate("/dav/", None), inside(&[]));

        let at = address("https://home.example.com/notes/");
        at.learn_alias("https://home.example.com/Notes");
        assert!(!at.has_alias(), "本来就对得上，不用另记");
    }
}
