//! 来源的地址：把相对路径变成网址，把回应里的 href 变回相对路径。
//!
//! href 的写法五花八门：带不带主机名、编码用大写还是小写、中文编不编码、文件夹
//! 结尾有没有斜杠都可能不同。所以一律先解码再按段比较，不拿字符串直接比。

use std::sync::{PoisonError, RwLock};

use markio_base::{Error, RelPath, Result};
use percent_encoding::{percent_decode_str, utf8_percent_encode};
use url::Url;

use super::host::{parse_address, same_origin};
use super::http::STRICT;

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
    /// 名字解不出来，附上勉强能看的样子，也是相对根目录的。
    Unreadable(Vec<String>),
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

    /// 只问根目录自己时，回应里唯一的那一条说的就是根目录，不管它把路径写成什么样。
    ///
    /// 写得和用户填的一样，就把以前记的那套忘掉：代理后来配好了，老记着反而对不上。
    pub fn learn_alias(&self, href: &str) {
        let Ok(found) = segments(path_of(href, &self.root)) else { return };
        let usual = is_same(&self.base, &found);
        *self.alias.write().unwrap_or_else(PoisonError::into_inner) = (!usual).then_some(found);
    }

    /// 两个网址说的是不是同一个地方。编码写法、结尾的斜杠、大小写不同都算同一个。
    pub fn is_same_place(a: &Url, b: &Url) -> bool {
        match (segments(a.path()), segments(b.path())) {
            (Ok(a), Ok(b)) => is_same(&a, &b),
            _ => a.path() == b.path(),
        }
    }

    /// `asked` 是当时问的那个文件夹。
    pub fn locate(&self, href: &str, asked: Option<&RelPath>) -> Spot {
        let path = path_of(href, &self.root);
        let (found, readable) = match segments(path) {
            Ok(found) => (found, true),
            Err(garbled) => (garbled, false),
        };
        let place: Option<Vec<String>> = if path.starts_with('/') {
            let alias = self.alias.read().unwrap_or_else(PoisonError::into_inner);
            tail(alias.as_deref().unwrap_or(&self.base), &found).map(<[String]>::to_vec)
        } else {
            // 规范不许这样写，但有的服务器只给一个名字，意思是“就在你问的文件夹里”。
            let folder = asked.into_iter().flat_map(|p| p.segments().map(str::to_owned));
            Some(folder.chain(found).collect())
        };
        match place {
            Some(inside) if readable => Spot::Inside(inside),
            Some(garbled) => Spot::Unreadable(garbled),
            None => Spot::Outside,
        }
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
/// 有一段解不出来，就返回勉强能看的样子。
fn segments(path: &str) -> std::result::Result<Vec<String>, Vec<String>> {
    let raw = || path.split('/').filter(|s| !matches!(*s, "" | ".")).map(percent_decode_str);
    let read: std::result::Result<Vec<String>, _> = raw().map(|s| s.decode_utf8().map(|t| t.into_owned())).collect();
    read.map_err(|_| raw().map(|s| s.decode_utf8_lossy().into_owned()).collect())
}

fn is_same(a: &[String], b: &[String]) -> bool {
    tail(a, b).is_some_and(<[String]>::is_empty)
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
        for gbk in ["/dav/我的 笔记/%B6%C1/%B2%E8.md", "%B6%C1/%B2%E8.md"] {
            let garbled = ["\u{fffd}\u{fffd}", "\u{fffd}\u{fffd}.md"].map(str::to_owned).to_vec();
            assert_eq!(at.locate(gbk, None), Spot::Unreadable(garbled), "GBK 编码的名字认不出来，在哪里还说得清");
        }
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
        assert_eq!(at.locate("/volume1/dav/茶.md", None), inside(&["茶.md"]));
        // 后来代理配好了，或者只是大小写不同，就回到原来的写法。
        at.learn_alias("https://home.example.com/Notes");
        assert_eq!(at.locate("/notes/茶.md", None), inside(&["茶.md"]));
        assert_eq!(at.locate("/volume1/dav/茶.md", None), Spot::Outside);

        // 用户的地址就是域名本身时，对方的整条路径看上去都像在里面，更要以对方说的为准。
        let at = address("https://home.example.com/");
        at.learn_alias("/dav/");
        assert_eq!(at.locate("/dav/茶.md", None), inside(&["茶.md"]));
        assert_eq!(at.locate("/dav/", None), inside(&[]));
    }

    #[test]
    fn 是不是同一个地方只看路径说的是哪里() {
        let same = |a: &str, b: &str| {
            let url = |path: &str| Url::parse(&format!("https://nas.example.com{path}")).unwrap();
            Address::is_same_place(&url(a), &url(b))
        };
        assert!(same("/dav/%E8%8C%B6", "/dav/%e8%8c%b6/") && same("/dav", "/DAV/") && same("/dav/", "/dav//?a=1"));
        assert!(!same("/dav/", "/public/") && !same("/dav/", "/dav/a/") && !same("/dav/a/", "/dav/"));
        assert!(!same("/dav/%B2%E8", "/dav/%B2%E9"));
    }
}
