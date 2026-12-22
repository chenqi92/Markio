//! 实测服务器脾气的过程本身。

use bytes::Bytes;
use futures_util::future::join_all;
use markio_base::{Code, ManualClock};
use markio_sources::webdav::{Auth, Secret, WebDav, WebDavOptions};
use markio_sources::{Expect, Source, WriteSafety};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::time::Duration;

use crate::http::Response;
use crate::server::{Conditions, Dav, Manner, START_MS, Tags};
use crate::{code, p};

const HOUR_MS: i64 = 60 * 60 * 1000;

const WRITES: [&str; 4] = ["PUT", "MKCOL", "MOVE", "DELETE"];

#[tokio::test]
async fn 大家同时问也只探测一次() {
    let dav = Dav::start(Manner::default()).await;
    dav.open().capabilities().await.unwrap();
    let once = dav.server.count("PUT");
    dav.server.forget();

    let source = dav.open();
    assert!(source.findings().is_none());
    for found in join_all((0..4).map(|_| source.capabilities())).await {
        assert_eq!(found.unwrap().write, WriteSafety::Atomic);
    }
    assert_eq!(dav.server.count("PUT"), once);
    let asked = dav.server.log().len();
    source.capabilities().await.unwrap();
    assert_eq!(dav.server.log().len(), asked, "已经知道的事不用再问");
}

#[tokio::test]
async fn 结果存下来下次接着用换了地方就作废() {
    let dav = Dav::start(Manner::default()).await;
    let found = dav.open().probe().await.unwrap();
    let saved = serde_json::to_string(&found).unwrap();
    let findings = Some(serde_json::from_str(&saved).unwrap());
    dav.server.forget();

    let options = WebDavOptions { findings, ..WebDavOptions::default() };
    let again = dav.open_with(options.clone());
    assert_eq!(again.findings(), Some(found));
    assert_eq!(again.capabilities().await.unwrap().write, WriteSafety::Atomic);
    assert!(dav.server.log().is_empty());

    let other = Auth::Password { user: "li".into(), password: Secret::new("x") };
    assert!(WebDav::open(&dav.address(), other, options.clone()).unwrap().findings().is_none());
    let deeper = format!("{}deeper/", dav.address());
    assert!(WebDav::open(&deeper, dav.auth(), options).unwrap().findings().is_none());
}

#[tokio::test]
async fn 不让建点开头的文件就换个名字试() {
    let dav = Dav::start(Manner { no_dots: true, ..Manner::default() }).await;
    assert_eq!(dav.open().capabilities().await.unwrap().write, WriteSafety::Atomic);
    assert!(dav.state.names().is_empty());
}

#[tokio::test]
async fn 不让写的服务器只能读() {
    let dav = Dav::start(Manner { read_only: true, ..Manner::default() }).await;
    dav.state.put("茶.md", "水");
    let source = dav.open();
    let found = source.capabilities().await.unwrap();
    assert_eq!((found.write, found.rename), (WriteSafety::ReadOnly, false));
    let version = source.read(&p("茶.md")).await.unwrap().version;
    assert_eq!(code(source.write(&p("茶.md"), Bytes::from("酒"), Expect::Version(&version)).await), Code::Forbidden);
    assert_eq!(code(source.remove(&p("茶.md"), &version).await), Code::Forbidden);
    assert_eq!(code(source.rename(&p("茶.md"), &p("酒.md"), &version).await), Code::Forbidden);
}

#[tokio::test]
async fn 选了只读就什么都不写() {
    let dav = Dav::start(Manner::default()).await;
    dav.state.put("读书/茶.md", "水");
    let source = dav.open_with(WebDavOptions { read_only: true, ..WebDavOptions::default() });
    assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::ReadOnly);
    assert_eq!(source.list().await.unwrap().entries().len(), 1);
    let version = source.read(&p("读书/茶.md")).await.unwrap().version;
    assert_eq!(code(source.write(&p("新.md"), Bytes::from("酒"), Expect::Absent).await), Code::Forbidden);
    assert_eq!(code(source.remove(&p("读书/茶.md"), &version).await), Code::Forbidden);
    for method in WRITES {
        assert_eq!(dav.server.count(method), 0, "{method}");
    }
}

#[tokio::test]
async fn 暂时写不进去先当只读但不记住() {
    let troubles =
        [("空间满了", Response::new(507)), ("一写就出错", Response::new(500)), ("一写就断线", Response::hang_up())];
    for (name, trouble) in troubles {
        let dav = Dav::start(Manner::default()).await;
        dav.fault(move |request, _| (request.method == "PUT").then(|| trouble.clone()));
        let source = dav.open();
        assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::ReadOnly, "{name}");
        assert!(source.findings().is_none(), "{name}");
        dav.heal();
        assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::Atomic, "{name}");
    }
}

#[tokio::test]
async fn 一开口就核对的服务器不算原子写入() {
    // 错的条件它也拦，光拿错的条件去试看不出毛病。两次写入撞在一起时，慢的会盖掉快的。
    for tags in [Tags::Strong, Tags::WarmsUp] {
        let dav = Dav::start(Manner { checks_early: true, tags, ..Manner::default() }).await;
        let source = dav.open();
        let found = source.capabilities().await.unwrap();
        assert_eq!((found.write, found.torn_writes), (WriteSafety::CompareThenWrite, false), "{tags:?}");
        assert!(dav.state.names().is_empty(), "{tags:?}");
        // 条件还是要带：总能多拦下一些。
        let old = source.write(&p("茶.md"), Bytes::from("一"), Expect::Absent).await.unwrap().version;
        dav.server.forget();
        source.write(&p("茶.md"), Bytes::from("二"), Expect::Version(&old)).await.unwrap();
        let sent = dav.server.log().iter().any(|r| r.method == "PUT" && r.header("if-match").is_some());
        assert!(sent, "{tags:?}");
    }
}

#[tokio::test]
async fn 会不会留下半截测得出来() {
    let cases = [
        (Manner::default(), WriteSafety::Atomic, false),
        (Manner { tears: true, ..Manner::default() }, WriteSafety::Atomic, true),
        (
            Manner { tears: true, conditions: Conditions::Ignore, ..Manner::default() },
            WriteSafety::CompareThenWrite,
            true,
        ),
        // 没让测的，当作会：说错了，半截会被别的设备当成整篇。
        (Manner { read_only: true, ..Manner::default() }, WriteSafety::ReadOnly, true),
    ];
    for (manner, safety, torn) in cases {
        let what = format!("{manner:?}");
        let dav = Dav::start(manner).await;
        let found = dav.open().capabilities().await.unwrap();
        assert_eq!((found.write, found.torn_writes), (safety, torn), "{what}");
        assert!(dav.state.names().is_empty(), "试断线用的文件也要收走：{what}");
    }
}

#[tokio::test]
async fn 没见过的状态码只影响写不影响看() {
    for method in ["PUT", "DELETE", "MOVE"] {
        for status in [400, 402, 406, 418, 421, 422, 423, 424, 426, 428, 431, 451, 499, 505, 508, 510, 520] {
            let what = format!("{method} {status}");
            let dav = Dav::start(Manner::default()).await;
            dav.state.put("茶.md", "水");
            dav.fault(move |request, _| (request.method == method).then(|| Response::new(status)));
            let source = dav.open();
            let found = source.capabilities().await.unwrap_or_else(|e| panic!("{what}：{e}"));
            assert_eq!(found.write == WriteSafety::ReadOnly, method == "PUT", "{what}");
            assert_eq!(source.list().await.unwrap().entries().len(), 1, "{what}");
            assert_eq!(&source.read(&p("茶.md")).await.unwrap().bytes[..], "水".as_bytes(), "{what}");
        }
    }
}

#[tokio::test]
async fn 测不成又删不掉的一天只试一次() {
    let dav = Dav::start(Manner::default()).await;
    let state = dav.state.clone();
    // 新建得了，再改就说空间满了，删也不让删。
    dav.fault(move |r, path| match r.method.as_str() {
        "DELETE" => Some(Response::new(423)),
        "PUT" if state.get(path).is_some() => Some(Response::new(507)),
        _ => None,
    });
    let clock = ManualClock::at(START_MS);
    let source = dav.open_at(WebDavOptions::default(), &clock);
    for _ in 0..5 {
        assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::ReadOnly);
    }
    let left = dav.state.names().len();
    assert_eq!(left, 1, "问一次留一个，会越积越多");
    clock.advance(25 * HOUR_MS);
    source.capabilities().await.unwrap();
    assert_eq!(dav.state.names().len(), left + 1, "过了一天再试");
}

#[tokio::test]
async fn 结论只管一天() {
    let dav = Dav::start(Manner::default()).await;
    let clock = ManualClock::at(START_MS);
    let source = dav.open_at(WebDavOptions::default(), &clock);
    let asks = async || {
        dav.server.forget();
        assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::Atomic);
        dav.server.count("PUT")
    };
    assert!(asks().await > 0);
    clock.advance(23 * HOUR_MS);
    assert_eq!(asks().await, 0);
    clock.advance(2 * HOUR_MS);
    assert!(asks().await > 0, "以前样样都行的，也可能换了版本");
}

/// 第 `nth` 个请求出错，也许事情已经做了，也许没有。
async fn stumble(nth: usize, done: bool, answer: Response) {
    let what = format!("第 {nth} 个请求出错（{}），做了没有：{done}", answer.status);
    let dav = Dav::start(Manner::default()).await;
    let (state, seen) = (dav.state.clone(), AtomicUsize::new(0));
    dav.fault(move |request, path| {
        (seen.fetch_add(1, Ordering::SeqCst) == nth).then(|| {
            if done {
                state.dispatch(request, path);
            }
            answer.clone()
        })
    });
    let source = dav.open();
    source.capabilities().await.unwrap();
    let found = source.capabilities().await.unwrap();
    assert_eq!((found.write, found.rename), (WriteSafety::Atomic, true), "{what}");
    dav.state.tick(2 * HOUR_MS);
    dav.heal();
    source.list().await.unwrap();
    assert!(dav.state.names().is_empty(), "{what}");
}

#[tokio::test]
async fn 碰巧出一次错不会冤枉服务器() {
    let dav = Dav::start(Manner::default()).await;
    dav.open().probe().await.unwrap();
    let steps = dav.server.log().len();
    let answers = [Response::new(502), Response::login_page()];
    let all = (0..steps).flat_map(|nth| answers.iter().map(move |a| (nth, a.clone())));
    join_all(all.flat_map(|(nth, a)| [stumble(nth, false, a.clone()), stumble(nth, true, a)])).await;
}

#[tokio::test]
async fn 只许新建不许修改的只能读() {
    let dav = Dav::start(Manner::default()).await;
    let state = dav.state.clone();
    dav.fault(move |r, path| (r.method == "PUT" && state.get(path).is_some()).then(|| Response::new(403)));
    let source = dav.open();
    assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::ReadOnly);
    assert!(source.findings().is_some());
}

#[tokio::test]
async fn 以前没收拾掉的临时文件会顺手清掉() {
    let dav = Dav::start(Manner::default()).await;
    dav.state.put(".markio-probe-0123456789abcdef.tmp", "markio probe 1");
    dav.state.put("markio-probe-0123456789abcdef-b.tmp", "markio probe, do not replace");
    let others = [
        // 名字像，可是太大，或者不在根目录，或者其实是文件夹。
        ("markio-probe-0123456789abcdef-c.tmp", "别人的".repeat(100)),
        ("读书/.markio-probe-0123456789abcdef.tmp", "水".into()),
        (".markio-probe-fedcba9876543210.tmp/茶.md", "水".into()),
        ("markio-probe-笔记.tmp", "水".into()),
    ];
    for (name, text) in &others {
        dav.state.put(name, text.as_str());
    }
    dav.state.tick(2 * HOUR_MS);
    // 别的设备正在探测。
    dav.state.put(".markio-probe-00112233445566aa.tmp", "markio probe 1");

    let read_only = dav.open_with(WebDavOptions { read_only: true, ..WebDavOptions::default() });
    for source in [read_only, dav.open()] {
        assert!(source.list().await.unwrap().complete().is_some());
    }
    assert_eq!(dav.server.count("DELETE"), 0, "只读的，还不知道能不能写的，都不动手");

    let source = dav.open();
    source.capabilities().await.unwrap();
    source.list().await.unwrap();
    let mut left: Vec<&str> = others.iter().map(|(name, _)| *name).collect();
    left.push(".markio-probe-00112233445566aa.tmp");
    left.sort();
    assert_eq!(dav.state.names(), left);
}

#[tokio::test]
async fn 不让删的服务器不反复去删() {
    let dav = Dav::start(Manner::default()).await;
    dav.fault(|request, _| (request.method == "DELETE").then(|| Response::new(403)));
    let source = dav.open();
    assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::Atomic);
    assert!((1..=2).contains(&dav.state.names().len()));
    dav.state.tick(2 * HOUR_MS);
    dav.server.forget();
    assert!(source.list().await.unwrap().entries().is_empty());
    assert_eq!(dav.server.count("DELETE"), 0);
}

#[tokio::test]
async fn 限流和登录失败不算探测结论() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    dav.fault(|request, _| (request.method == "PUT").then(|| Response::new(503).header("retry-after", "1800")));
    let error = source.capabilities().await.unwrap_err();
    assert_eq!((error.code(), error.retry_after()), (Code::RateLimited, Some(Duration::from_secs(1800))));
    dav.fault(|request, _| (request.method == "PUT").then(|| Response::new(401)));
    assert_eq!(code(source.capabilities().await), Code::Unauthorized);
    dav.fault(|_, _| Some(Response::hang_up()));
    assert_eq!(code(source.capabilities().await), Code::Offline);
    dav.heal();
    assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::Atomic);
    assert!(dav.state.names().is_empty());
}

#[tokio::test]
async fn 会改动内容的服务器只能读() {
    let dav = Dav::start(Manner::default()).await;
    dav.fault(|request, _| (request.method == "GET").then(|| Response::new(200).body("别的东西")));
    assert_eq!(dav.open().capabilities().await.unwrap().write, WriteSafety::ReadOnly);
    assert!(dav.state.names().is_empty());
}

#[tokio::test]
async fn 服务器换了脾气会重新探测() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    let old = source.write(&p("茶.md"), Bytes::from("一"), Expect::Absent).await.unwrap().version;
    assert_eq!(source.findings().unwrap().safety(), WriteSafety::Atomic);

    // 前面多了一层代理，把标记改得对不上了。
    dav.fault(|request, _| request.header("if-match").map(|_| Response::new(412)));
    let result = source.write(&p("茶.md"), Bytes::from("二"), Expect::Version(&old)).await;
    assert_eq!(code(result), Code::Conflict);
    source.write(&p("茶.md"), Bytes::from("二"), Expect::Version(&old)).await.unwrap();
    assert_eq!(source.findings().unwrap().safety(), WriteSafety::CompareThenWrite);
    assert_eq!(dav.state.get("茶.md").unwrap(), "二".as_bytes());
}
