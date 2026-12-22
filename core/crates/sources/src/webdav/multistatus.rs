//! 看懂 PROPFIND 的回应。
//!
//! “真的是空的”和“服务器没说实话”在这里分清：不是 207、不是 XML、是登录网页，
//! 都要报错，绝不当成空列表。

use markio_base::{Error, Result};
use reqwest::header::LINK;
use url::Url;

use super::http::{Answer, http_date};
use super::pages::MOST_ENTRIES;
use super::version::Tag;
use super::xml::{Node, Space, each_child};

/// 要问的属性。不问内容类型：有的服务器为了答它会去打开每个文件，打不开的就悄悄
/// 从列表里拿掉。
pub(crate) const ASK: &str = r#"<?xml version="1.0" encoding="utf-8"?><D:propfind xmlns:D="DAV:"><D:prop><D:resourcetype/><D:getcontentlength/><D:getlastmodified/><D:getetag/></D:prop></D:propfind>"#;

/// Nextcloud 和 ownCloud 另有改名后不变的编号，顺便问来。
pub(crate) const ASK_WITH_ID: &str = r#"<?xml version="1.0" encoding="utf-8"?><D:propfind xmlns:D="DAV:" xmlns:oc="http://owncloud.org/ns"><D:prop><D:resourcetype/><D:getcontentlength/><D:getlastmodified/><D:getetag/><oc:id/></D:prop></D:propfind>"#;

/// 回应里的一条。
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Record {
    pub href: String,
    /// 对方说这一条没查成，附上状态码。
    pub failed: Option<u16>,
    pub kind: Kind,
    pub size: Option<u64>,
    pub modified: Option<i64>,
    pub tag: Option<Tag>,
    pub id: Option<String>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Kind {
    File,
    Folder,
    Unclear,
}

pub(crate) fn records(answer: &Answer, doing: &str) -> Result<Vec<Record>> {
    let status = answer.status.as_u16();
    if status != 207 {
        return Err(match status {
            _ if answer.status.is_success() && answer.is_web_page() => {
                Error::corrupt(format!("{doing}：服务器给的是网页，不是文件列表。可能要先登录，或者地址不对"))
            }
            200..=299 => Error::corrupt(format!("{doing}：服务器没有按 WebDAV 的方式回应（{status}）")),
            405 | 501 => Error::unsupported(format!("{doing}：这个地址不支持 WebDAV（{status}）")),
            _ => answer.refusal(doing),
        });
    }
    answer.check_plain()?;
    let mut out = Vec::new();
    each_child(
        &answer.body,
        |space, name| space == Space::Dav && name == "multistatus",
        |node| {
            if node.is(Space::Dav, "response") {
                out.push(record(&node)?);
            }
            if out.len() > MOST_ENTRIES { Err(Error::corrupt("回应里的文件多得不像话")) } else { Ok(()) }
        },
    )
    .map_err(|e| e.context(doing))?;
    Ok(out)
}

fn record(node: &Node) -> Result<Record> {
    let href = node.text_of("href").ok_or_else(|| Error::corrupt("回应里有一条没写是哪个文件"))?;
    let stats: Vec<&Node> = node.kids.iter().filter(|n| n.is(Space::Dav, "propstat")).collect();
    // 只取查到了的属性，查不到的在另一组 404 里，不能当成空值用。
    let found: Vec<&Node> = stats
        .iter()
        .filter(|s| s.text_of("status").and_then(status_code).is_none_or(|code| (200..300).contains(&code)))
        .filter_map(|s| s.find("prop"))
        .collect();
    let props: Vec<&Node> = found.iter().flat_map(|p| &p.kids).collect();
    let nothing = found.iter().all(|p| p.kids.is_empty() && !p.has_others);
    let dav = |name: &str| props.iter().find(|n| n.is(Space::Dav, name)).copied();
    let text = |name: &str| dav(name).map(|n| n.text.trim()).filter(|t| !t.is_empty());
    let failed = match node.text_of("status").and_then(status_code) {
        Some(code) => Some(code).filter(|c| !(200..300).contains(c)),
        // 一条属性都没查到，又没说为什么。
        None if nothing => stats.first().and_then(|s| s.text_of("status")).and_then(status_code).or(Some(0)),
        None => None,
    };
    let size = text("getcontentlength").and_then(|t| t.parse().ok());
    let kind = match dav("resourcetype") {
        Some(kind) if kind.find("collection").is_some() => Kind::Folder,
        Some(_) => Kind::File,
        None if href.ends_with('/') => Kind::Folder,
        None if size.is_some() => Kind::File,
        None => Kind::Unclear,
    };
    Ok(Record {
        href: href.to_owned(),
        failed,
        kind,
        size,
        modified: text("getlastmodified").and_then(http_date),
        tag: text("getetag").and_then(Tag::parse),
        id: props.iter().find(|n| n.is(Space::OwnCloud, "id")).map(|n| n.text.trim().to_owned()),
    })
}

/// `HTTP/1.1 200 OK` 里的数字。
fn status_code(line: &str) -> Option<u16> {
    line.split_whitespace().find_map(|word| word.parse().ok().filter(|code| (100..600).contains(code)))
}

/// 有的网盘一次只列一部分，剩下的在 `Link: <…>; rel="next"` 里。不跟着翻完，就会把
/// 一页当成全部，把后面的文件都当成被删了。
pub(crate) fn next_page(answer: &Answer, current: &Url) -> Result<Option<Url>> {
    for value in answer.headers.get_all(LINK) {
        for link in String::from_utf8_lossy(value.as_bytes()).split('<').skip(1) {
            let Some((target, params)) = link.split_once('>') else { continue };
            let is_next = params.split([';', ',']).any(|p| {
                let (name, value) = p.split_once('=').unwrap_or_default();
                name.trim().eq_ignore_ascii_case("rel")
                    && value.trim().trim_matches('"').split_whitespace().any(|v| v.eq_ignore_ascii_case("next"))
            });
            if is_next {
                return current.join(target.trim()).map(Some).map_err(|_| Error::corrupt("下一页的地址写得不对"));
            }
        }
    }
    Ok(None)
}

#[cfg(test)]
mod tests {
    use super::*;
    use bytes::Bytes;
    use markio_base::Code;
    use reqwest::StatusCode;
    use reqwest::header::{HeaderMap, HeaderValue};
    use std::time::Duration;

    fn answer(status: u16, body: &str) -> Answer {
        Answer {
            status: StatusCode::from_u16(status).unwrap(),
            headers: HeaderMap::new(),
            body: Bytes::from(body.to_owned()),
            took: Duration::ZERO,
            lasted: Duration::ZERO,
        }
    }

    fn one(inner: &str) -> Result<Record> {
        let body = format!(r#"<D:multistatus xmlns:D="DAV:"><D:response>{inner}</D:response></D:multistatus>"#);
        records(&answer(207, &body), "列目录").map(|mut all| all.remove(0))
    }

    #[test]
    fn 只取查到了的属性() {
        let record = one(
            r#"<D:href>/dav/%E8%8C%B6.md</D:href>
            <D:propstat><D:prop><D:resourcetype/><D:getcontentlength> 12 </D:getcontentlength>
              <D:getlastmodified>Fri, 22 Dec 2023 08:00:00 GMT</D:getlastmodified></D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>
            <D:propstat><D:prop><D:getetag>"旧的"</D:getetag></D:prop><D:status>HTTP/1.1 404 Not Found</D:status></D:propstat>"#,
        )
        .unwrap();
        assert_eq!((record.kind, record.size, record.modified), (Kind::File, Some(12), Some(1_703_232_000)));
        assert_eq!((record.tag, record.failed), (None, None));
    }

    #[test]
    fn 文件夹和看不清的都分得开() {
        let ok = |props: &str, href: &str| {
            one(&format!("<D:href>{href}</D:href><D:propstat><D:prop>{props}</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat>")).unwrap()
        };
        assert_eq!(ok("<D:resourcetype><D:collection/></D:resourcetype>", "/a").kind, Kind::Folder);
        assert_eq!(ok("<D:getcontentlength>3</D:getcontentlength>", "/a").kind, Kind::File);
        assert_eq!(ok("<D:getlastmodified>x</D:getlastmodified>", "/a/").kind, Kind::Folder);
        assert_eq!(ok("<D:getlastmodified>x</D:getlastmodified>", "/a").kind, Kind::Unclear);
        assert_eq!(ok("<D:resourcetype/><D:getcontentlength>-1</D:getcontentlength>", "/a").size, None);
    }

    #[test]
    fn 单独一条失败要说出来() {
        let refused = "<D:href>/a/</D:href><D:status>HTTP/1.1 403 Forbidden</D:status>";
        assert_eq!(one(refused).unwrap().failed, Some(403));
        let nothing = "<D:href>/a/</D:href><D:propstat><D:prop/><D:status>HTTP/1.1 500 Oops</D:status></D:propstat>";
        assert_eq!(one(nothing).unwrap().failed, Some(500));
        assert_eq!(one("<D:href>/a/</D:href>").unwrap().failed, Some(0));
        assert_eq!(one("<D:href>/a/</D:href><D:status>HTTP/1.1 204 No Content</D:status>").unwrap().failed, None);
        assert_eq!(one("<D:status>HTTP/1.1 200 OK</D:status>").unwrap_err().code(), Code::Corrupt);
    }

    #[test]
    fn 不是目录数据的一律报错() {
        let page = "<!DOCTYPE html><html><body>请登录</body></html>";
        let cases = [
            (200, page, Code::Corrupt),
            (200, "", Code::Corrupt),
            (207, page, Code::Corrupt),
            (207, "", Code::Corrupt),
            (404, "", Code::NotFound),
            (401, page, Code::Unauthorized),
            (405, "", Code::Unsupported),
            (302, "", Code::Corrupt),
        ];
        for (status, body, code) in cases {
            assert_eq!(records(&answer(status, body), "列目录").unwrap_err().code(), code, "{status} {body}");
        }
        let error = records(&answer(200, page), "列目录").unwrap_err();
        assert!(error.message().contains("网页"));
    }

    #[test]
    fn 找得到下一页() {
        let url = Url::parse("https://dav.example.com/dav/a/").unwrap();
        let next = |link: &'static str| {
            let mut reply = answer(207, "");
            reply.headers.insert(LINK, HeaderValue::from_static(link));
            next_page(&reply, &url).unwrap().map(String::from)
        };
        assert_eq!(next("</dav/a/?start=5>; rel=\"next\"").as_deref(), Some("https://dav.example.com/dav/a/?start=5"));
        assert_eq!(
            next("<https://x/1>; rel=prev, <?p=2>; rel=next").as_deref(),
            Some("https://dav.example.com/dav/a/?p=2")
        );
        assert_eq!(next("</style.css>; rel=preload"), None);
        assert_eq!(next_page(&answer(207, ""), &url).unwrap(), None);
    }
}
