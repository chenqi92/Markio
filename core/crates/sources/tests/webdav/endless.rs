//! 没完没了的回应：绕圈的链接、翻不到头的页、一点一点挤出来的正文、撑爆内存的标签。

use std::sync::atomic::{AtomicUsize, Ordering};
use std::time::{Duration, Instant};

use markio_base::Code;
use markio_sources::Source;
use markio_sources::webdav::{Auth, Limits, WebDav, WebDavOptions};
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::TcpListener;

use crate::code;
use crate::http::Server;
use crate::listing::{FOLDER, at, failures, file, listed, names};
use crate::server::{Dav, Manner};

const WHEN: &str = "<D:getlastmodified>Tue, 22 Dec 2026 08:00:00 GMT</D:getlastmodified>";

fn open(server: &Server) -> WebDav {
    WebDav::open(&format!("{}/", server.origin()), Auth::Anonymous, WebDavOptions::default()).unwrap()
}

#[tokio::test]
async fn 指回上级的链接认得出来() {
    // 根目录里有一篇文档和两个都指回根目录的链接，每深一层就翻一倍。
    let server = Server::start(|request| {
        let here = request.path().to_owned();
        let (folder, doc) = (format!("{FOLDER}{WHEN}"), format!("{}{WHEN}", file(3)));
        let inside = [format!("{here}a/"), format!("{here}b/"), format!("{here}c.md")];
        listed(&[(&here, &folder), (&inside[0], &folder), (&inside[1], &folder), (&inside[2], &doc)])
    })
    .await;
    let listing = open(&server).list().await.unwrap();
    assert_eq!(names(&listing), ["c.md"]);
    assert_eq!(server.count("PROPFIND"), 3, "进去看一眼就知道是老地方");
    let skipped: Vec<&str> = listing.skipped().iter().map(|s| s.name.as_str()).collect();
    assert_eq!((failures(&listing), skipped.len()), (vec![], 2), "已经列过的，不算漏");
}

#[tokio::test]
async fn 没有凭据的两个绕圈也停得下来() {
    let server = Server::start(|request| {
        let here = request.path().to_owned();
        listed(&[(&here, FOLDER), (&format!("{here}a/"), FOLDER), (&format!("{here}b/"), FOLDER)])
    })
    .await;
    let listing = open(&server).list().await.unwrap();
    assert!(listing.complete().is_none(), "没有把握，就不能说列全了");
    assert!(server.count("PROPFIND") < 50, "问了 {} 次", server.count("PROPFIND"));
}

#[tokio::test]
async fn 每次给个新地址内容却总是那几个的翻页() {
    let dav = Dav::start(Manner::default()).await;
    let turns = AtomicUsize::new(0);
    dav.fault(move |_, _| {
        let next = turns.fetch_add(1, Ordering::SeqCst);
        let page = listed(&[(&at(""), FOLDER), (&at("a.md"), &file(1)), (&at("b.md"), &file(2))]);
        Some(page.header("link", format!("<?from={next}>; rel=\"next\"")))
    });
    assert_eq!(code(dav.open().list().await), Code::Corrupt);
    assert_eq!(dav.server.count("PROPFIND"), 2);

    // 每一页都只有文件夹自己。
    let turns = AtomicUsize::new(0);
    dav.fault(move |_, _| {
        let next = turns.fetch_add(1, Ordering::SeqCst);
        Some(listed(&[(&at(""), FOLDER)]).header("link", format!("<?from={next}>; rel=\"next\"")))
    });
    dav.server.forget();
    assert_eq!(code(dav.open().list().await), Code::Corrupt);
    assert!(dav.server.count("PROPFIND") < 1000);
}

#[tokio::test]
async fn 一个字节一个字节挤的不陪它耗() {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}/", listener.local_addr().unwrap());
    let drip = tokio::spawn(async move {
        while let Ok((mut stream, _)) = listener.accept().await {
            let _ = stream.read(&mut [0; 4096]).await;
            let head = "HTTP/1.1 207 X\r\ncontent-length: 1000000\r\n\r\n";
            let mut alive = stream.write_all(head.as_bytes()).await.is_ok();
            while alive {
                tokio::time::sleep(Duration::from_millis(20)).await;
                alive = stream.write_all(b" ").await.is_ok();
            }
        }
    });
    let limits = Limits { idle_timeout: Duration::from_millis(300), ..Limits::default() };
    let source = WebDav::open(&address, Auth::Anonymous, WebDavOptions { limits, ..WebDavOptions::default() }).unwrap();
    let began = Instant::now();
    let result = tokio::time::timeout(Duration::from_secs(20), source.list()).await.expect("一直等下去了");
    assert_eq!(code(result), Code::Offline);
    assert!(began.elapsed() >= Duration::from_millis(300));
    drip.abort();
}

#[tokio::test]
async fn 塞满用不着的标签也列得出来() {
    let dav = Dav::start(Manner::default()).await;
    let filler = "<x/>".repeat(1_000_000);
    dav.fault(move |_, _| Some(listed(&[(&at(""), FOLDER), (&at("a.md"), &format!("{}{filler}", file(1)))])));
    assert_eq!(names(&dav.open().list().await.unwrap()), ["a.md"]);
    // 用得着的标签重复这么多次，就是在捣乱了。
    let filler = "<D:getetag/>".repeat(100_000);
    dav.fault(move |_, _| Some(listed(&[(&at(""), FOLDER), (&at("a.md"), &format!("{}{filler}", file(1)))])));
    assert_eq!(code(dav.open().list().await), Code::Corrupt);
}
