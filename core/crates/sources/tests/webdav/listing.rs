//! 列目录：真的是空的，和服务器没说实话，要分得清。

use std::time::Duration;

use markio_base::{Code, Error};
use markio_sources::webdav::{Auth, Limits, WebDav, WebDavOptions};
use markio_sources::{Listing, Source, Version};

use crate::http::{Response, Server};
use crate::server::{Dav, Manner, Tags};
use crate::{code, p};

pub const ROOT: &str = "/dav/%E6%88%91%E7%9A%84%20%E7%AC%94%E8%AE%B0/";
pub const FOLDER: &str = "<D:resourcetype><D:collection/></D:resourcetype>";

/// 拼一份目录回应。每一条是 href 和查到的属性。
pub fn listed(items: &[(&str, &str)]) -> Response {
    let one = |(href, props): &(&str, &str)| {
        format!(
            "<D:response><D:href>{href}</D:href><D:propstat><D:prop>{props}</D:prop>\
             <D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>"
        )
    };
    let items: String = items.iter().map(one).collect();
    Response::new(207).body(format!("<D:multistatus xmlns:D=\"DAV:\">{items}</D:multistatus>"))
}

pub fn file(size: usize) -> String {
    format!("<D:resourcetype/><D:getcontentlength>{size}</D:getcontentlength><D:getetag>\"a{size}\"</D:getetag>")
}

/// 在根目录下的位置。
pub fn at(name: &str) -> String {
    format!("{ROOT}{name}")
}

pub fn failures(listing: &Listing) -> Vec<(&str, Code)> {
    match listing {
        Listing::Complete(_) => vec![],
        Listing::Partial(l) => {
            l.failures().iter().map(|(place, e): &(String, Error)| (place.as_str(), e.code())).collect()
        }
    }
}

pub fn names(listing: &Listing) -> Vec<&str> {
    listing.entries().iter().map(|e| e.path.as_str()).collect()
}

#[tokio::test]
async fn 真的是空的才说是空的() {
    let dav = Dav::start(Manner::default()).await;
    let listing = dav.open().list().await.unwrap();
    assert!(listing.complete().is_some() && listing.entries().is_empty());
}

#[tokio::test]
async fn 根目录的回应有问题一律报错() {
    let page = "<!DOCTYPE html><html><body>请先登录</body></html>";
    let folder = at("");
    let (child, big) = (at("a.md"), file(1));
    let whole = String::from_utf8(listed(&[(&folder, FOLDER), (&child, &big)]).body).unwrap();
    let cases = [
        ("登录页", Response::new(200).body(page), Code::Corrupt),
        ("什么都没有", Response::new(200), Code::Corrupt),
        ("说是目录其实是网页", Response::new(207).body(page), Code::Corrupt),
        ("说是目录其实是空的", Response::new(207), Code::Corrupt),
        ("断在一半的 XML", Response::new(207).body(&whole[..whole.len() - 20]), Code::Corrupt),
        ("列到一半出错", Response::new(207).body(format!("{whole}Internal Server Error")), Code::Corrupt),
        ("一条都没有", listed(&[]), Code::Corrupt),
        ("没有根目录自己", listed(&[(&child, &big)]), Code::Corrupt),
        ("混进了别处的", listed(&[(&folder, FOLDER), ("/elsewhere/a.md", &big)]), Code::Corrupt),
        ("地址是一个文件", listed(&[(ROOT.trim_end_matches('/'), &big)]), Code::Invalid),
        ("根目录不在", Response::new(404), Code::NotFound),
        ("不让看", Response::new(403), Code::Forbidden),
        ("没登录", Response::new(401), Code::Unauthorized),
        ("不是 WebDAV", Response::new(405), Code::Unsupported),
        ("服务器出错", Response::new(500), Code::Offline),
        ("限流", Response::new(429), Code::RateLimited),
        ("断线", Response::hang_up(), Code::Offline),
        ("断在一半", Response { cut: Some(200), ..listed(&[(&folder, FOLDER)]) }, Code::Offline),
        ("去别的网站登录", Response::new(302).header("location", "https://login.example.com/"), Code::Invalid),
        ("原地打转", Response::new(302).header("location", &folder), Code::Corrupt),
        ("压缩过的", listed(&[(&folder, FOLDER)]).header("content-encoding", "gzip"), Code::Corrupt),
    ];
    for (name, response, expected) in cases {
        let dav = Dav::start(Manner::default()).await;
        dav.state.put("茶.md", "水");
        // 只在列内容时作怪，单独问根目录时照常。
        dav.fault(move |request, _| (request.header("depth") == Some("1")).then(|| response.clone()));
        assert_eq!(code(dav.open().list().await), expected, "{name}");
    }
}

#[tokio::test]
async fn 有一层没列成就说没列全() {
    let troubles = [
        ("没权限", Response::new(403), Code::Forbidden),
        ("刚被删掉", Response::new(404), Code::NotFound),
        ("登录页", Response::new(200).body("<html>请登录</html>"), Code::Corrupt),
        ("没有自己这一条", listed(&[]), Code::Corrupt),
        ("出错", Response::new(500), Code::Offline),
        ("断在一半", Response { cut: Some(150), ..listed(&[(&at("%E4%B8%80/%E4%BA%8C/"), FOLDER)]) }, Code::Offline),
    ];
    for (name, trouble, expected) in troubles {
        let dav = Dav::start(Manner::default()).await;
        for path in ["甲.md", "一/乙.md", "一/二/丙.md", "三/丁.md"] {
            dav.state.put(path, "x");
        }
        dav.fault(move |_, path| (path == "一/二").then(|| trouble.clone()));
        let listing = dav.open().list().await.unwrap();
        assert!(listing.complete().is_none(), "{name}");
        assert!(failures(&listing).contains(&("一/二", expected)), "{name}：{:?}", failures(&listing));
        assert!(names(&listing).contains(&"甲.md") && !names(&listing).contains(&"一/二/丙.md"), "{name}");
        if !matches!(expected, Code::Offline) {
            assert_eq!(names(&listing).len(), 3, "别的文件夹不受影响：{name}");
        }
    }
}

#[tokio::test]
async fn 被限流以后不再追问() {
    let dav = Dav::start(Manner::default()).await;
    for i in 0..20 {
        dav.state.put(&format!("{i:02}/a.md"), "x");
    }
    dav.fault(|_, path| (!path.is_empty()).then(|| Response::new(503).header("retry-after", "1800")));
    let listing = dav.open_limited(Limits { concurrency: 1, ..Limits::default() }).list().await.unwrap();
    assert_eq!(dav.server.count("PROPFIND"), 2, "根目录一次，碰壁一次");
    assert_eq!(failures(&listing).len(), 20);
    let Listing::Partial(partial) = &listing else { panic!("没列全") };
    assert!(partial.failures().iter().all(|(_, e)| e.retry_after() == Some(Duration::from_secs(1800))));
}

#[tokio::test]
async fn 翻页翻到一半失败不算列全() {
    let dav = Dav::start(Manner { page: Some(2), ..Manner::default() }).await;
    for i in 0..7 {
        dav.state.put(&format!("a{i}.md"), "x");
        dav.state.put(&format!("下/b{i}.md"), "x");
    }
    assert_eq!(dav.open().list().await.unwrap().complete().unwrap().entries().len(), 14);

    dav.fault(|request, path| (path == "下" && request.query() == "from=4").then(|| Response::new(403)));
    let listing = dav.open().list().await.unwrap();
    assert_eq!(failures(&listing), [("下", Code::Forbidden)]);
    dav.fault(|request, path| (path.is_empty() && request.query() == "from=4").then(|| Response::new(403)));
    assert_eq!(code(dav.open().list().await), Code::Forbidden);
}

#[tokio::test]
async fn 下一页绕圈或者在别的主机上都不跟() {
    for next in ["https://elsewhere.example/dav/?p=2", ROOT] {
        let dav = Dav::start(Manner::default()).await;
        let page = listed(&[(&at(""), FOLDER)]).header("link", format!("<{next}>; rel=\"next\""));
        dav.fault(move |_, _| Some(page.clone()));
        assert_eq!(code(dav.open().list().await), Code::Corrupt, "{next}");
        assert_eq!(dav.server.count("PROPFIND"), 1);
    }
}

#[tokio::test]
async fn 个别条目有问题各归各类() {
    let dav = Dav::start(Manner::default()).await;
    let refused = format!(
        "<D:response><D:href>{}</D:href><D:status>HTTP/1.1 403 Forbidden</D:status></D:response></D:multistatus>",
        at("secret.md")
    );
    let long = "a".repeat(256);
    let mut page = listed(&[
        (&at(""), FOLDER),
        (&at("ok.md"), &file(3)),
        (&at("big.bin"), &file(999)),
        (&at("nosize.md"), "<D:resourcetype/>"),
        (&at("notag.md"), "<D:resourcetype/><D:getcontentlength>3</D:getcontentlength>"),
        (&at("unclear.md"), "<D:getlastmodified>x</D:getlastmodified>"),
        (&at("%B2%E8.md"), &file(3)),
        (&at("a%2Fb.md"), &file(3)),
        (&at("a%5Cb.md"), &file(3)),
        (&at(&long), &file(3)),
        (&at(".DS_Store"), &file(3)),
        (&at("@eaDir/"), FOLDER),
    ]);
    let text = String::from_utf8(page.body).unwrap().replace("</D:multistatus>", &refused);
    page.body = text.into_bytes();
    dav.fault(move |_, _| Some(page.clone()));

    let listing = dav.open_limited(Limits { max_file: 10, ..Limits::default() }).list().await.unwrap();
    assert_eq!(names(&listing), ["ok.md"]);
    let garbled = String::from_utf8_lossy(b"\xb2\xe8.md").into_owned();
    assert_eq!(failures(&listing), [(garbled.as_str(), Code::Corrupt), ("secret.md", Code::Corrupt)]);
    assert!(listing.seems_free(&p("别的.md")) && !listing.seems_free(&p("secret.md")), "没看清的只是那两处");
    let mut skipped: Vec<&str> = listing.skipped().iter().map(|s| s.name.as_str()).collect();
    skipped.sort_unstable();
    let mut expected = ["a/b.md", "a\\b.md", &long, "big.bin", "nosize.md", "notag.md", "unclear.md"];
    expected.sort_unstable();
    assert_eq!(skipped, expected);
}

#[tokio::test]
async fn 一次把深处也列出来的服务器() {
    let dav = Dav::start(Manner::default()).await;
    dav.state.put("a/b.md", "xyz");
    let deep = listed(&[(&at(""), FOLDER), (&at("a/"), FOLDER), (&at("a/b.md"), &file(3))]);
    dav.fault(move |_, path| path.is_empty().then(|| deep.clone()));
    let listing = dav.open().list().await.unwrap();
    assert!(listing.complete().is_some());
    assert_eq!(names(&listing), ["a/b.md"]);

    // 只有深处的、没有它的上级，说明中间漏了。
    let holed = listed(&[(&at(""), FOLDER), (&at("a/b.md"), &file(3))]);
    dav.fault(move |_, path| path.is_empty().then(|| holed.clone()));
    assert_eq!(failures(&dav.open().list().await.unwrap()), [("a", Code::Corrupt)]);
}

#[tokio::test]
async fn 目录绕圈不会没完没了() {
    // 每一层都说下面还有一个同名的文件夹。
    let server = Server::start(|request| {
        let here = request.path().to_owned();
        listed(&[(&here, FOLDER), (&format!("{here}loop/"), FOLDER)])
    })
    .await;
    let address = format!("{}/", server.origin());
    let listing = WebDav::open(&address, Auth::Anonymous, WebDavOptions::default()).unwrap().list().await.unwrap();
    assert_eq!(failures(&listing).len(), 1);
    assert!(server.log().len() < 100);
}

#[tokio::test]
async fn 同一秒里的改动等落定就看得出来() {
    for tags in [Tags::None, Tags::Weak, Tags::Seconds, Tags::Blurred] {
        let dav = Dav::start(Manner { tags, ..Manner::default() }).await;
        let source = dav.open();
        source.probe().await.unwrap();
        let version = async |source: &WebDav| source.list().await.unwrap().entries()[0].version.clone();

        dav.state.put("茶.md", "一");
        source.list().await.unwrap();
        let read = source.read(&p("茶.md")).await.unwrap();
        assert_eq!(version(&source).await, read.version, "内容没变，列表说的就是读到的那一版");
        dav.state.put("茶.md", "二");
        assert_eq!(version(&source).await, read.version, "同一秒里等长的改动，当时确实分辨不出");

        dav.state.tick(5000);
        let settled = version(&source).await;
        assert_ne!(settled, read.version, "落定以后标记换了，引擎会再读一遍：{tags:?}");
        let again = source.read(&p("茶.md")).await.unwrap();
        assert_eq!((&again.bytes[..], &again.version), ("二".as_bytes(), &settled));
        dav.state.tick(3_600_000);
        assert_eq!(version(&source).await, settled, "之后不再变");
        assert!(matches!(settled, Version::Weak(_)));
    }
}

#[tokio::test]
async fn 网盘自带的编号也取来() {
    let server = Server::start(|request| {
        assert!(String::from_utf8_lossy(&request.body).contains("<oc:id/>"));
        let id = "<oc:id xmlns:oc=\"http://owncloud.org/ns\">00000042ocabc</oc:id>";
        listed(&[
            ("/remote.php/dav/files/chen/", FOLDER),
            ("/remote.php/dav/files/chen/a.md", &format!("{}{id}", file(3))),
        ])
    })
    .await;
    let address = format!("{}/remote.php/dav/files/chen", server.origin());
    let listing = WebDav::open(&address, Auth::Anonymous, WebDavOptions::default()).unwrap().list().await.unwrap();
    assert_eq!(listing.entries()[0].id.as_deref(), Some("00000042ocabc"));
}

#[tokio::test]
async fn 回应太大和太久没动静都会停下() {
    let dav = Dav::start(Manner::default()).await;
    for i in 0..200 {
        dav.state.put(&format!("{i}.md"), "x");
    }
    assert_eq!(code(dav.open_limited(Limits { max_listing: 4096, ..Limits::default() }).list().await), Code::TooLarge);
    dav.fault(|_, _| Some(Response::silence()));
    let hasty = Limits { idle_timeout: Duration::from_millis(200), ..Limits::default() };
    assert_eq!(code(dav.open_limited(hasty).list().await), Code::Offline);
}

#[tokio::test]
async fn 同时发出的请求不超过上限() {
    for limit in [1, 3] {
        let dav = Dav::start(Manner::default()).await;
        for i in 0..12 {
            dav.state.put(&format!("{i}/a.md"), "x");
        }
        let source = dav.open_limited(Limits { concurrency: limit, ..Limits::default() });
        let slow = listed(&[(&at("0/"), FOLDER)]);
        dav.fault(move |_, path| (path == "0").then(|| Response { wait: Duration::from_millis(50), ..slow.clone() }));
        assert!(source.list().await.unwrap().complete().is_some());
        assert!(dav.server.busiest() <= limit, "上限 {limit}，却有 {} 个同时在等", dav.server.busiest());
    }
}
