//! 读、写、删单个对象，以及探测服务器认不认条件。

use std::sync::atomic::{AtomicUsize, Ordering};
use std::time::Duration;

use bytes::Bytes;
use futures_util::future::join_all;
use markio_base::Code;
use markio_sources::s3::{Findings, Limits, Place, S3, S3Options};
use markio_sources::{Expect, Source, Version, WriteSafety};

use crate::http::Response;
use crate::server::{Bucket, Conditions, Manner, refuse};
use crate::{code, p};

const HOUR_MS: i64 = 60 * 60 * 1000;

async fn write(source: &S3, path: &str, text: &str, expect: Expect<'_>) -> Result<Version, markio_base::Error> {
    source.write(&p(path), Bytes::from(text.to_owned()), expect).await.map(|r| r.version)
}

#[tokio::test]
async fn 别人的改动不会被盖掉() {
    for conditions in [Conditions::Honor, Conditions::Ignore, Conditions::Unsupported] {
        let bucket = Bucket::start(Manner { conditions, ..Manner::default() }).await;
        let source = bucket.open();
        let ours = write(&source, "茶.md", "我的", Expect::Absent).await.unwrap();
        bucket.state.put("茶.md", "他的");
        assert_eq!(code(write(&source, "茶.md", "新的", Expect::Version(&ours)).await), Code::Conflict);
        assert_eq!(code(write(&source, "茶.md", "新的", Expect::Absent).await), Code::Conflict);
        assert_eq!(code(source.remove(&p("茶.md"), &ours).await), Code::Conflict);
        assert_eq!(bucket.state.get("茶.md").unwrap(), "他的".as_bytes(), "{conditions:?}");
    }
}

#[tokio::test]
async fn 同时有人在写算冲突() {
    let bucket = Bucket::start(Manner { delete_conditions: Conditions::Honor, ..Manner::default() }).await;
    let source = bucket.open();
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    for (status, reason) in
        [(409, "ConditionalRequestConflict"), (409, "OperationAborted"), (412, "PreconditionFailed")]
    {
        bucket.fault(move |r, key| {
            (key == "茶.md" && matches!(r.method.as_str(), "PUT" | "DELETE")).then(|| refuse(status, reason))
        });
        let result = write(&source, "茶.md", "酒", Expect::Version(&version)).await;
        assert_eq!(code(result), Code::Conflict, "{reason}");
        assert_eq!(source.findings().is_some(), status == 409, "撞车说明它认条件，明明对却说不对才要重新探测");
        assert_eq!(code(source.remove(&p("茶.md"), &version).await), Code::Conflict, "{reason}");
    }
    bucket.heal();
    // 基于一个已经没了的对象去改。
    source.remove(&p("茶.md"), &version).await.unwrap();
    assert_eq!(code(write(&source, "茶.md", "酒", Expect::Version(&version)).await), Code::NotFound);
    assert!(bucket.state.keys().is_empty());
}

#[tokio::test]
async fn 不看条件的服务写完就被人盖掉能发现() {
    for put_tag in [true, false] {
        let manner = Manner { conditions: Conditions::Ignore, put_tag, ..Manner::default() };
        let bucket = Bucket::start(manner).await;
        let source = bucket.open();
        source.probe().await.unwrap();
        let state = bucket.state.clone();
        bucket.fault(move |request, key| {
            (request.method == "PUT").then(|| {
                state.put(key, "别人的");
                let answer = Response::new(200);
                if put_tag { answer.header("etag", "\"0123456789abcdef0123456789abcdef\"") } else { answer }
            })
        });
        assert_eq!(code(write(&source, "茶.md", "我的", Expect::Absent).await), Code::Conflict);
        assert_eq!(bucket.state.get("茶.md").unwrap(), "别人的".as_bytes());
    }
}

#[tokio::test]
async fn 桶不见了不能说成对象被删了() {
    let bucket = Bucket::start(Manner::default()).await;
    let source = bucket.open();
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    assert!(source.exists(&p("茶.md")).await.unwrap());
    assert!(!source.exists(&p("没有.md")).await.unwrap());
    bucket.fault(|_, _| Some(refuse(404, "NoSuchBucket")));
    assert_eq!(code(source.exists(&p("茶.md")).await), Code::Offline);
    assert_eq!(code(source.read(&p("茶.md")).await), Code::Offline);
    assert_eq!(code(source.remove(&p("茶.md"), &version).await), Code::Offline);
    assert_eq!(code(write(&source, "茶.md", "酒", Expect::Version(&version)).await), Code::Offline);
}

#[tokio::test]
async fn 读到的要完整而且是原文() {
    let bucket = Bucket::start(Manner::default()).await;
    bucket.state.put("茶.md", vec![b'x'; 200_000]);
    bucket.state.put_as("冻住.md", "x", "GLACIER");
    let source = bucket.open();
    let got = source.read(&p("茶.md")).await.unwrap();
    assert_eq!((got.bytes.len(), got.modified_ms), (200_000, Some(1_797_926_400_000)));
    assert_eq!(code(source.read(&p("冻住.md")).await), Code::Unsupported);

    let whole = Response::new(200).header("etag", "\"1\"").body(vec![b'x'; 200_000]);
    let cases = [
        (Response { cut: Some(100_000), ..whole.clone() }, Code::Offline),
        (whole.clone().header("connection", "close"), Code::Offline),
        (whole.header("content-encoding", "gzip"), Code::Corrupt),
        (Response::new(200).body("<html>运营商的提示页</html>"), Code::Corrupt),
        (refuse(503, "SlowDown"), Code::RateLimited),
    ];
    for (answer, expected) in cases {
        bucket.fault(move |_, key| (key == "茶.md").then(|| answer.clone()));
        assert_eq!(code(source.read(&p("茶.md")).await), expected);
    }
    // 登录页也可能带着像样的标记。
    bucket.fault(|_, _| Some(Response::login_page()));
    assert_eq!(code(source.read(&p("茶.md")).await), Code::Corrupt);
    bucket.heal();
    bucket.state.put("网页.html", "<html><body>我存的网页</body></html>");
    assert!(source.read(&p("网页.html")).await.is_ok());
    let limits = Limits { max_file: 1000, ..Limits::default() };
    let small = bucket.open_with(S3Options { limits, ..S3Options::default() });
    assert_eq!(code(small.read(&p("茶.md")).await), Code::TooLarge);
    assert_eq!(code(small.write(&p("a"), vec![0; 1001].into(), Expect::Absent).await), Code::TooLarge);
}

#[tokio::test]
async fn 登录页不算做成了() {
    let bucket = Bucket::start(Manner::default()).await;
    let source = bucket.open();
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    bucket.fault(|r, _| matches!(r.method.as_str(), "PUT" | "DELETE").then(Response::login_page));
    assert_eq!(code(write(&source, "茶.md", "酒", Expect::Version(&version)).await), Code::Corrupt);
    assert_eq!(code(source.remove(&p("茶.md"), &version).await), Code::Corrupt);
    assert_eq!(bucket.state.get("茶.md").unwrap(), "水".as_bytes());
}

#[tokio::test]
async fn 服务器的各种拒绝都说得清() {
    let bucket = Bucket::start(Manner::default()).await;
    let source = bucket.open();
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    let cases = [
        (403, "AccessDenied", Code::Forbidden),
        (403, "SignatureDoesNotMatch", Code::Unauthorized),
        (400, "ExpiredToken", Code::Unauthorized),
        (400, "EntityTooLarge", Code::TooLarge),
        (507, "XMinioStorageFull", Code::TooLarge),
        (503, "SlowDown", Code::RateLimited),
        (403, "RequestLimitExceeded", Code::RateLimited),
        (500, "InternalError", Code::Offline),
        (400, "RequestTimeout", Code::Offline),
        (400, "KeyTooLongError", Code::Invalid),
        (501, "NotImplemented", Code::Unsupported),
        (404, "NoSuchBucket", Code::Offline),
    ];
    for (status, reason, expected) in cases {
        bucket.fault(move |request, _| {
            let gone = reason == "NoSuchBucket";
            (gone || request.method == "PUT").then(|| refuse(status, reason).header("retry-after", "60"))
        });
        let error = write(&source, "茶.md", "机密的正文", Expect::Version(&version)).await.unwrap_err();
        assert_eq!(error.code(), expected, "{reason}：{error}");
        assert!(!error.to_string().contains("机密") && !error.to_string().contains("细节"));
        let wait = (expected == Code::RateLimited).then_some(Duration::from_secs(60));
        assert!(error.retry_after() == wait || status == 403, "{reason}");
    }
    assert_eq!(bucket.state.get("茶.md").unwrap(), "水".as_bytes());
    bucket.heal();
    let long = p(&["茶".repeat(80), "水".repeat(80), "酒".repeat(80), "饭".repeat(80), "菜".repeat(30)].join("/"));
    assert_eq!(code(source.write(&long, Bytes::new(), Expect::Absent).await), Code::Invalid, "键名超过 1024 字节");
    assert_eq!(code(source.rename(&p("茶.md"), &p("酒.md"), &version).await), Code::Unsupported);
}

#[tokio::test]
async fn 删除认条件的才带条件() {
    for (delete_conditions, carried) in
        [(Conditions::Honor, true), (Conditions::Ignore, false), (Conditions::Unsupported, false)]
    {
        let bucket = Bucket::start(Manner { delete_conditions, ..Manner::default() }).await;
        let source = bucket.open();
        let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
        bucket.server.forget();
        source.remove(&p("茶.md"), &version).await.unwrap();
        let sent = bucket.server.log().iter().any(|r| r.method == "DELETE" && r.header("if-match").is_some());
        assert_eq!(sent, carried, "{delete_conditions:?}");
        assert_eq!(code(source.remove(&p("茶.md"), &version).await), Code::NotFound, "删两次要说已经不在了");
    }
}

#[tokio::test]
async fn 探测结果存下来下次接着用() {
    let bucket = Bucket::start(Manner::default()).await;
    let found = bucket.open().probe().await.unwrap();
    let findings: Option<Findings> = serde_json::from_str(&serde_json::to_string(&found).unwrap()).unwrap();
    bucket.server.forget();
    let options = S3Options { findings, ..S3Options::default() };
    let again = bucket.open_with(options.clone());
    assert_eq!(again.capabilities().await.unwrap().write, WriteSafety::Atomic);
    assert!(bucket.server.log().is_empty());
    let place = Place { prefix: "别处".into(), ..bucket.place() };
    assert!(S3::open(place, bucket.keys(), options).unwrap().findings().is_none());
}

#[tokio::test]
async fn 结论有期限过了自动重测() {
    let bucket = Bucket::start(Manner { conditions: Conditions::Ignore, ..Manner::default() }).await;
    let source = bucket.open();
    let asks = async || {
        bucket.server.forget();
        assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::CompareThenWrite);
        bucket.server.count("PUT")
    };
    assert!(asks().await > 0);
    bucket.state.clock.advance(23 * HOUR_MS);
    assert_eq!(asks().await, 0);
    bucket.state.clock.advance(2 * HOUR_MS);
    assert!(asks().await > 0, "过了一天，说不定它升级了");
}

/// 第 `nth` 个请求出错，也许事情已经做了，也许没有。
async fn stumble(nth: usize, done: bool, answer: Response) {
    let what = format!("第 {nth} 个请求出错（{}），做了没有：{done}", answer.status);
    let bucket = Bucket::start(Manner { delete_conditions: Conditions::Honor, ..Manner::default() }).await;
    let (state, seen) = (bucket.state.clone(), AtomicUsize::new(0));
    bucket.fault(move |request, key| {
        (seen.fetch_add(1, Ordering::SeqCst) == nth).then(|| {
            if done {
                state.dispatch(request, key);
            }
            answer.clone()
        })
    });
    let source = bucket.open();
    source.capabilities().await.unwrap();
    assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::Atomic, "{what}");
    bucket.heal();
    bucket.state.clock.advance(2 * HOUR_MS);
    source.list().await.unwrap();
    assert!(bucket.state.keys().is_empty(), "{what}");
}

#[tokio::test]
async fn 碰巧出一次错不会冤枉服务() {
    let bucket = Bucket::start(Manner { delete_conditions: Conditions::Honor, ..Manner::default() }).await;
    bucket.open().probe().await.unwrap();
    let steps = bucket.server.log().len();
    let answers = [refuse(500, "InternalError"), Response::login_page()];
    let all = (0..steps).flat_map(|nth| answers.iter().map(move |a| (nth, a.clone())));
    join_all(all.flat_map(|(nth, a)| [stumble(nth, false, a.clone()), stumble(nth, true, a)])).await;
}

#[tokio::test]
async fn 以前没收拾掉的临时对象会顺手清掉() {
    let bucket = Bucket::start(Manner { prefix: "笔记", ..Manner::default() }).await;
    bucket.state.put("笔记/.markio-probe-0123456789abcdef.tmp", "markio probe 1");
    let others = [
        ("笔记/.markio-probe-0123456789abcdee.tmp", "别人的".repeat(100)),
        ("笔记/读书/.markio-probe-0123456789abcdef.tmp", "水".into()),
        (".markio-probe-0123456789abcdef.tmp", "前缀以外的".into()),
    ];
    for (key, text) in &others {
        bucket.state.put(key, text.as_str());
    }
    bucket.state.clock.advance(2 * HOUR_MS);
    bucket.state.put("笔记/.markio-probe-00112233445566aa.tmp", "markio probe 1");

    let read_only = bucket.open_with(S3Options { read_only: true, ..S3Options::default() });
    for source in [read_only, bucket.open()] {
        assert!(source.list().await.unwrap().complete().is_some());
    }
    assert_eq!(bucket.server.count("DELETE"), 0, "只读的，还不知道能不能写的，都不动手");

    let source = bucket.open();
    source.capabilities().await.unwrap();
    source.list().await.unwrap();
    let mut left: Vec<&str> = others.iter().map(|(key, _)| *key).collect();
    left.push("笔记/.markio-probe-00112233445566aa.tmp");
    left.sort();
    assert_eq!(bucket.state.keys(), left);
}

#[tokio::test]
async fn 不能写的只当只读() {
    // 没有写权限。
    let bucket = Bucket::start(Manner::default()).await;
    bucket.fault(|request, _| (request.method == "PUT").then(|| refuse(403, "AccessDenied")));
    let source = bucket.open();
    assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::ReadOnly);
    assert_eq!(code(write(&source, "茶.md", "水", Expect::Absent).await), Code::Forbidden);
    assert_eq!(bucket.server.count("DELETE"), 0, "什么都没写成，就没有东西要收拾");

    // 用户选了只读。
    let bucket = Bucket::start(Manner::default()).await;
    let source = bucket.open_with(S3Options { read_only: true, ..S3Options::default() });
    assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::ReadOnly);
    assert_eq!(code(write(&source, "茶.md", "水", Expect::Absent).await), Code::Forbidden);
    assert!(bucket.server.log().is_empty());

    // 写得进、读不回一样的。
    let bucket = Bucket::start(Manner::default()).await;
    bucket.fault(|r, key| (r.method == "GET" && !key.is_empty()).then(|| Response::new(200).body("别的")));
    assert_eq!(bucket.open().capabilities().await.unwrap().write, WriteSafety::ReadOnly);
    assert!(bucket.state.keys().is_empty(), "探测用的临时对象没有收走");

    // 空间满了：先当只读，但不记住。
    let bucket = Bucket::start(Manner::default()).await;
    bucket.fault(|request, _| (request.method == "PUT").then(|| refuse(507, "XMinioStorageFull")));
    let source = bucket.open();
    assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::ReadOnly);
    bucket.heal();
    assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::Atomic);
}
