//! 服务器或者中间的什么东西没说实话：正文少一截、昨天认的条件今天不认、说成了其实没有、
//! 把人引去别处。每一条都会丢文档，所以都不能信它的一面之词。

use bytes::Bytes;
use markio_base::{Clock as _, Code, ManualClock};
use markio_sources::webdav::{WebDav, WebDavOptions};
use markio_sources::{Expect, Source, Version};

use crate::http::{Request, Response};
use crate::listing::{FOLDER, ROOT, at, failures, file, listed, names};
use crate::server::{Dav, Manner, START_MS, Tags};
use crate::{code, p};

const HOUR_MS: i64 = 60 * 60 * 1000;

async fn write(source: &WebDav, path: &str, text: &str, expect: Expect<'_>) -> Result<Version, markio_base::Error> {
    source.write(&p(path), Bytes::from(text.to_owned()), expect).await.map(|r| r.version)
}

/// 拿掉几个请求头，好像中间的代理没有转交。
fn without(request: &Request, dropped: &[&str]) -> Request {
    let mut request = request.clone();
    request.headers.retain(|(name, _)| !dropped.contains(&name.as_str()));
    request
}

#[tokio::test]
async fn 标记对得上正文却少一截的不收() {
    for tags in [Tags::Strong, Tags::Weak, Tags::None, Tags::Seconds, Tags::Blurred, Tags::WarmsUp] {
        for familiar in [false, true] {
            let what = format!("{tags:?} {familiar}");
            let dav = Dav::start(Manner { tags, ..Manner::default() }).await;
            dav.state.put("茶.md", vec![b'x'; 5000]);
            let source = dav.open();
            if familiar {
                source.list().await.unwrap();
            }
            // 后端写到一半出错，前面的代理照样把长度补齐了。回应头早就发出去了，一点没错。
            for size in [0, 3000, 9000] {
                let state = dav.state.clone();
                dav.fault(move |request, path| {
                    (request.method == "GET").then(|| {
                        let mut answer = state.dispatch(request, path);
                        answer.body.resize(size, b'x');
                        answer
                    })
                });
                assert_eq!(code(source.read(&p("茶.md")).await), Code::Corrupt, "{what} {size}");
            }
            dav.heal();
            assert_eq!(source.read(&p("茶.md")).await.unwrap().bytes.len(), 5000, "{what}");
        }
    }
}

#[tokio::test]
async fn 昨天认条件今天不认了也不会盖掉别人的() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    let ours = write(&source, "茶.md", "我的", Expect::Absent).await.unwrap();
    dav.state.put("茶.md", "别人的");
    dav.state.put("酒.md", "也是别人的");
    // 服务器换了版本，或者前面多了一层代理。
    let state = dav.state.clone();
    dav.fault(move |request, path| {
        Some(state.dispatch(&without(request, &["if-match", "if-none-match", "overwrite"]), path))
    });
    assert_eq!(code(write(&source, "茶.md", "新的", Expect::Version(&ours)).await), Code::Conflict);
    assert_eq!(code(write(&source, "酒.md", "新的", Expect::Absent).await), Code::Conflict);
    assert_eq!(code(source.remove(&p("茶.md"), &ours).await), Code::Conflict);
    let theirs = source.read(&p("茶.md")).await.unwrap().version;
    assert_eq!(code(source.rename(&p("茶.md"), &p("酒.md"), &theirs).await), Code::Conflict);
    assert_eq!(dav.state.get("茶.md").unwrap(), "别人的".as_bytes());
    assert_eq!(dav.state.get("酒.md").unwrap(), "也是别人的".as_bytes());
    // 没人动过的照常写。
    write(&source, "茶.md", "新的", Expect::Version(&theirs)).await.unwrap();
}

#[tokio::test]
async fn 说成了却答非所问的都不算成() {
    let html = |page: Response| page.header("content-type", "text/html");
    let pages = [
        Response::new(200).body("<script>location='/login'</script>"),
        Response::new(200).body("<!-- v3 -->\n<html><body>请先登录</body></html>"),
        Response::new(200).body("{\"code\":401,\"message\":\"login required\"}"),
        Response::new(200).body("Please login first."),
        html(Response::new(200)),
    ];
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    for page in pages {
        for method in ["PUT", "DELETE", "MOVE", "MKCOL"] {
            let (what, answer) = (format!("{method} {}", String::from_utf8_lossy(&page.body)), page.clone());
            dav.fault(move |request, _| (request.method == method).then(|| answer.clone()));
            let result = match method {
                "PUT" => write(&source, "茶.md", "酒", Expect::Version(&version)).await.map(drop),
                "DELETE" => source.remove(&p("茶.md"), &version).await,
                "MOVE" => source.rename(&p("茶.md"), &p("酒.md"), &version).await.map(drop),
                _ => write(&source, "新的/茶.md", "水", Expect::Absent).await.map(drop),
            };
            assert_eq!(code(result), Code::Corrupt, "{what}");
            assert_eq!(dav.state.names(), ["茶.md"], "{what}");
        }
    }
    // 真的做成了，只是多说了几句的，照样算成。
    let state = dav.state.clone();
    dav.fault(move |request, path| {
        matches!(request.method.as_str(), "PUT" | "DELETE" | "MOVE" | "MKCOL").then(|| {
            state.dispatch(request, path);
            Response::new(200).body("OK")
        })
    });
    let version = write(&source, "新的/茶.md", "酒", Expect::Absent).await.unwrap();
    let version = write(&source, "新的/茶.md", "饭", Expect::Version(&version)).await.unwrap();
    let version = source.rename(&p("新的/茶.md"), &p("新的/饭.md"), &version).await.unwrap().version;
    assert_eq!(dav.state.names(), ["新的/饭.md", "茶.md"]);
    source.remove(&p("新的/饭.md"), &version).await.unwrap();
    assert_eq!(dav.state.names(), ["茶.md"]);
}

#[tokio::test]
async fn 写入被转去别处说成了也不信() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    dav.fault(|request, _| match (request.method.as_str(), request.target.as_str()) {
        ("PROPFIND" | "GET", _) => None,
        (_, "/login") => Some(Response::new(201)),
        _ => Some(Response::new(307).header("location", "/login")),
    });
    assert_eq!(code(write(&source, "茶.md", "酒", Expect::Version(&version)).await), Code::Corrupt);
    assert_eq!(code(source.remove(&p("茶.md"), &version).await), Code::Corrupt);
    assert_eq!(code(source.rename(&p("茶.md"), &p("酒.md"), &version).await), Code::Corrupt);
    assert_eq!(dav.state.get("茶.md").unwrap(), "水".as_bytes());
}

#[tokio::test]
async fn 列目录被引去别处不能当成文件都没了() {
    let dav = Dav::start(Manner::default()).await;
    dav.state.put("茶.md", "水");
    dav.state.put("读书/酒.md", "水");
    let source = dav.open();
    assert!(source.list().await.unwrap().complete().is_some());

    // 登录过期，被引到公开的首页，那里也能列目录，只是什么都没有。
    let empty = |request: &Request| (request.target == "/public/").then(|| listed(&[("/public/", FOLDER)]));
    let moved = || Response::new(302).header("location", "/public/");
    dav.fault(move |request, _| empty(request).or_else(|| Some(moved())));
    for source in [&source, &dav.open()] {
        let error = source.list().await.unwrap_err();
        assert_eq!(error.code(), Code::Invalid);
        assert!(error.message().contains("/public/"), "要说清楚去了哪里：{error}");
    }
    let error = source.read(&p("茶.md")).await.unwrap_err();
    assert!(!error.is(Code::NotFound), "{error}");

    // 只有一个文件夹被引走。
    dav.fault(move |request, path| empty(request).or_else(|| (path == "读书").then(moved)));
    let listing = source.list().await.unwrap();
    assert_eq!((names(&listing), failures(&listing)), (vec!["茶.md"], vec![("读书", Code::Corrupt)]));

    // 去的还是同一个地方，只是写法不同，照常跟。
    let same = ROOT.to_lowercase();
    dav.fault(move |request, _| (request.target == ROOT).then(|| Response::new(301).header("location", same.as_str())));
    assert!(source.list().await.unwrap().complete().is_some());
}

#[tokio::test]
async fn 丢了深度的回应看着是空的其实不是() {
    let dav = Dav::start(Manner::default()).await;
    dav.state.put("茶.md", "水");
    let known = dav.open();
    assert!(known.list().await.unwrap().complete().is_some());
    let state = dav.state.clone();
    // 中间的代理没有转交 Depth，后面的服务器就只说文件夹自己。
    let flatten = move |request: &Request, path: &str| {
        (request.header("depth") == Some("1")).then(|| {
            let mut only_self = without(request, &["depth"]);
            only_self.headers.push(("depth".into(), "0".into()));
            state.dispatch(&only_self, path)
        })
    };
    dav.fault(flatten.clone());
    for (what, source) in [("以前列过", known), ("刚打开", dav.open())] {
        let listing = source.list().await.unwrap();
        assert!(listing.complete().is_none() && listing.entries().is_empty(), "{what}");
    }

    // 上次存下来的结论里说它会列，可那是代理换掉以前测的。
    dav.heal();
    let findings = Some(dav.open().probe().await.unwrap());
    dav.fault(flatten);
    let source = dav.open_with(WebDavOptions { findings, ..WebDavOptions::default() });
    assert!(source.list().await.unwrap().complete().is_none());
}

#[tokio::test]
async fn 只读的来源没法确认是空的就不说列全了() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open_with(WebDavOptions { read_only: true, ..WebDavOptions::default() });
    assert!(source.list().await.unwrap().complete().is_none());
    assert_eq!(dav.server.count("PUT"), 0);
    // 见过它列出东西，就知道它会列。后来真的删光了，能认。
    dav.state.put("茶/水.md", "水");
    assert!(source.list().await.unwrap().complete().is_some());
    dav.state.drop_folder("茶");
    let listing = source.list().await.unwrap();
    assert!(listing.complete().is_some() && listing.entries().is_empty());
}

#[tokio::test]
async fn 名字换成别的编码以后不能当成原来的被删了() {
    let gbk = "%B2%E8";
    let cases = [
        ("文件", vec![(at(&format!("{gbk}.md")), file(3))]),
        ("文件夹", vec![(at(&format!("{gbk}/")), FOLDER.to_owned())]),
        ("不带路径只有名字", vec![(format!("{gbk}.md"), file(3))]),
    ];
    for (what, odd) in cases {
        let dav = Dav::start(Manner::default()).await;
        let mut all = vec![(at(""), FOLDER.to_owned()), (at("ok.md"), file(3))];
        all.extend(odd);
        dav.fault(move |_, _| {
            let all: Vec<(&str, &str)> = all.iter().map(|(href, props)| (href.as_str(), props.as_str())).collect();
            Some(listed(&all))
        });
        let listing = dav.open().list().await.unwrap();
        assert_eq!(names(&listing), ["ok.md"], "{what}");
        assert!(listing.complete().is_none(), "说不出它原来叫什么，就不能说别的都不在了：{what}");
        assert!(listing.seems_free(&p("新的.md")), "不耽误往别处放新文件：{what}");
    }
}

#[tokio::test]
async fn 代理后来配好了也认得出自己() {
    let dav = Dav::start(Manner::default()).await;
    dav.state.put("茶.md", "水");
    let source = dav.open();
    // 起先前面的代理改过路径，回应里还是后面那一套。
    dav.fault(|request, _| {
        let inside = file(3);
        let all = [("/volume1/web/", FOLDER), ("/volume1/web/ok.md", inside.as_str())];
        Some(listed(if request.header("depth") == Some("0") { &all[..1] } else { &all }))
    });
    assert_eq!(names(&source.list().await.unwrap()), ["ok.md"]);
    dav.heal();
    let listing = source.list().await.unwrap();
    assert!(listing.complete().is_some());
    assert_eq!(names(&listing), ["茶.md"]);
}

#[tokio::test]
async fn 服务器的钟不准时改动时间换算成本机的() {
    for gap in [0, 8 * HOUR_MS, -8 * HOUR_MS, 10 * 60_000] {
        let dav = Dav::start(Manner { put_tag: false, ..Manner::default() }).await;
        let here = ManualClock::at(START_MS + gap);
        let source = dav.open_at(WebDavOptions::default(), &here);
        let about_now = |ms: Option<i64>| ms.is_some_and(|ms| (ms - here.now_ms()).abs() <= 2000);

        let receipt = source.write(&p("茶.md"), Bytes::from("水"), Expect::Absent).await.unwrap();
        assert!(about_now(receipt.modified_ms), "{gap}");
        dav.state.put("酒.md", "水");
        let listing = source.list().await.unwrap();
        assert!(listing.entries().iter().all(|e| about_now(e.modified_ms)), "{gap}");
        assert!(about_now(source.read(&p("酒.md")).await.unwrap().modified_ms), "{gap}");
        assert_eq!(source.capabilities().await.unwrap().write, markio_sources::WriteSafety::Atomic, "{gap}");
    }
}
