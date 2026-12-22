//! 读：断在一半的、转去别处的、不是原文的，都不能当成文档。

use bytes::Bytes;
use markio_base::Code;
use markio_sources::webdav::Limits;
use markio_sources::{Expect, Source};

use crate::http::{Request, Response};
use crate::server::{Dav, Login, Manner, Tags};
use crate::{code, p};

fn is_get(request: &Request) -> bool {
    request.method == "GET"
}

#[tokio::test]
async fn 断在一半不会当成读完() {
    let dav = Dav::start(Manner::default()).await;
    dav.state.put("茶.md", vec![b'x'; 200_000]);
    let source = dav.open();
    let whole = Response::new(200).body(vec![b'x'; 200_000]);
    let cut = Response { cut: Some(100_000), ..whole };
    dav.fault(move |request, _| is_get(request).then(|| cut.clone()));
    assert_eq!(code(source.read(&p("茶.md")).await), Code::Offline);

    // 没说有多长就断开，光看这一次回应看不出缺了东西。
    let half = Response::new(200).header("connection", "close").body(vec![b'x'; 100_000]);
    dav.fault(move |request, _| is_get(request).then(|| half.clone()));
    assert_eq!(code(source.read(&p("茶.md")).await), Code::Corrupt);
    let all = Response::new(200).header("connection", "close").body(vec![b'x'; 200_000]);
    dav.fault(move |request, _| is_get(request).then(|| all.clone()));
    assert_eq!(source.read(&p("茶.md")).await.unwrap().bytes.len(), 200_000);
}

#[tokio::test]
async fn 登录页不会当成文档() {
    let page = Response::new(200).body("<html><body>登录已过期</body></html>");
    let moved = Response::new(302).header("location", "/login");
    for tags in [Tags::Strong, Tags::None] {
        let dav = Dav::start(Manner { tags, ..Manner::default() }).await;
        dav.state.put("茶.md", "水");
        let source = dav.open();
        source.list().await.unwrap();
        let shown = page.clone();
        dav.fault(move |request, _| is_get(request).then(|| shown.clone()));
        assert_eq!(code(source.read(&p("茶.md")).await), Code::Corrupt, "直接给登录页");

        let (shown, moved) = (page.clone(), moved.clone());
        dav.fault(move |request, _| {
            let answer = if request.target == "/login" { &shown } else { &moved };
            is_get(request).then(|| answer.clone())
        });
        assert_eq!(code(source.read(&p("茶.md")).await), Code::Corrupt, "先跳转再给登录页");
    }
}

#[tokio::test]
async fn 压缩过的和太大的不收() {
    let dav = Dav::start(Manner::default()).await;
    dav.state.put("茶.md", "水");
    dav.state.put("大.bin", vec![0; 5000]);
    let source = dav.open_limited(Limits { max_file: 1000, ..Limits::default() });
    assert_eq!(code(source.read(&p("大.bin")).await), Code::TooLarge);
    dav.fault(|request, _| is_get(request).then(|| Response::new(200).header("content-encoding", "br").body("??")));
    assert_eq!(code(source.read(&p("茶.md")).await), Code::Corrupt);
}

#[tokio::test]
async fn 整个来源不见了不能说成文件被删了() {
    let dav = Dav::start(Manner::default()).await;
    dav.state.put("茶.md", "水");
    let source = dav.open();
    source.probe().await.unwrap();
    let version = source.read(&p("茶.md")).await.unwrap().version;
    assert!(source.exists(&p("茶.md")).await.unwrap());
    assert!(!source.exists(&p("没有.md")).await.unwrap());
    assert_eq!(code(source.read(&p("没有.md")).await), Code::NotFound);

    // 例如磁盘没挂上，服务器对什么都说 404。
    dav.fault(|_, _| Some(Response::new(404)));
    assert_eq!(code(source.read(&p("茶.md")).await), Code::Offline);
    assert_eq!(code(source.exists(&p("茶.md")).await), Code::Offline);
    assert_eq!(code(source.remove(&p("茶.md"), &version).await), Code::Offline);
    assert_eq!(code(source.write(&p("茶.md"), Bytes::from("酒"), Expect::Version(&version)).await), Code::Offline);
    assert_eq!(code(source.rename(&p("茶.md"), &p("酒.md"), &version).await), Code::Offline);
    assert_eq!(code(source.list().await), Code::NotFound);
}

#[tokio::test]
async fn 读的时候正好有人在改() {
    for tags in [Tags::Strong, Tags::None] {
        let dav = Dav::start(Manner { tags, ..Manner::default() }).await;
        dav.state.put("茶.md", "第一版");
        let source = dav.open();
        source.list().await.unwrap();
        // 列完目录以后变了一次：读到的内容和版本仍然要对得上。
        dav.state.put("茶.md", "第二版，长一些");
        let got = source.read(&p("茶.md")).await.unwrap();
        assert_eq!(&got.bytes[..], "第二版，长一些".as_bytes());
        assert_eq!(source.list().await.unwrap().entries()[0].version, got.version);

        // 每读一次就变一次的，读不出一个说得准的版本。
        let state = dav.state.clone();
        dav.fault(move |request, path| {
            let size = state.get(path).map_or(0, |b| b.len());
            if is_get(request) || request.method == "PROPFIND" {
                state.put(path, vec![b'x'; size + 1]);
            }
            None
        });
        assert_eq!(code(source.read(&p("茶.md")).await), Code::Conflict);
    }
}

#[tokio::test]
async fn 转去别的机器下载时不带密码也不轻信() {
    let (dav, depot) = Dav::start_with_depot(Manner { login: Login::Basic, ..Manner::default() }).await;
    dav.state.put("茶.md", "水");
    let source = dav.open();
    let listed = source.list().await.unwrap().entries()[0].version.clone();
    let got = source.read(&p("茶.md")).await.unwrap();
    assert_eq!((&got.bytes[..], got.version), ("水".as_bytes(), listed));
    assert_eq!(depot.count("GET"), 1, "列过目录的只下载一次");
    assert!(depot.log().iter().all(|r| r.header("authorization").is_none()));

    let page = Response::new(302).header("location", format!("{}/nowhere", depot.origin()));
    dav.fault(move |request, _| is_get(request).then(|| page.clone()));
    assert_eq!(code(source.read(&p("茶.md")).await), Code::Corrupt, "那边说没有，不等于文件没了");
}
