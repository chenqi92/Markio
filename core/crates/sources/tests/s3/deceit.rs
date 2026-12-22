//! 对方或者中间的什么东西没说实话：正文少一截、昨天认的条件今天不认、说成了其实没有、列表
//! 前后说不圆。每一条都会丢文档，所以都不能信它的一面之词。

use std::sync::atomic::{AtomicUsize, Ordering};

use bytes::Bytes;
use markio_base::Code;
use markio_sources::s3::S3;
use markio_sources::{Expect, Source, Version, WriteSafety};

use crate::http::{Request, Response};
use crate::server::{Bucket, Manner, refuse};
use crate::{code, p};

async fn write(source: &S3, path: &str, text: &str, expect: Expect<'_>) -> Result<Version, markio_base::Error> {
    source.write(&p(path), Bytes::from(text.to_owned()), expect).await.map(|r| r.version)
}

fn is_download(request: &Request, key: &str) -> bool {
    request.method == "GET" && !key.is_empty()
}

fn page(inner: &str) -> Response {
    Response::new(200).body(format!("<ListBucketResult>{inner}</ListBucketResult>"))
}

fn item(key: &str) -> String {
    format!("<Contents><Key>{key}</Key><ETag>\"1a\"</ETag><Size>1</Size></Contents>")
}

const LAST: &str = "<IsTruncated>false</IsTruncated>";

#[tokio::test]
async fn 标记对得上正文却少一截的不收() {
    for familiar in [false, true] {
        let bucket = Bucket::start(Manner::default()).await;
        bucket.state.put("茶.md", vec![b'x'; 5000]);
        let source = bucket.open();
        if familiar {
            source.list().await.unwrap();
        }
        for size in [0, 3000, 9000] {
            let state = bucket.state.clone();
            bucket.fault(move |request, key| {
                is_download(request, key).then(|| {
                    let mut answer = state.dispatch(request, key);
                    answer.body.resize(size, b'x');
                    answer
                })
            });
            assert_eq!(code(source.read(&p("茶.md")).await), Code::Corrupt, "{familiar} {size}");
        }
        bucket.heal();
        bucket.server.forget();
        assert_eq!(source.read(&p("茶.md")).await.unwrap().bytes.len(), 5000);
        assert_eq!(bucket.server.log().len(), if familiar { 1 } else { 2 }, "列过的不用再问");
    }
}

#[tokio::test]
async fn 登录页不会当成文档() {
    let plain = Response::new(200).header("etag", "\"5f2a9c\"");
    let pages = [
        plain.clone().body("<script>location='/login'</script>"),
        plain.clone().body("<!-- v3 --><html>请先登录</html>"),
        plain.body("{\"code\":401}"),
        Response::login_page(),
    ];
    for familiar in [false, true] {
        for page in &pages {
            let bucket = Bucket::start(Manner::default()).await;
            bucket.state.put("茶.md", "水");
            let source = bucket.open();
            if familiar {
                source.list().await.unwrap();
            }
            for everything in [false, true] {
                let page = page.clone();
                bucket.fault(move |request, key| (everything || is_download(request, key)).then(|| page.clone()));
                assert_eq!(code(source.read(&p("茶.md")).await), Code::Corrupt, "{familiar} {everything}");
            }
        }
    }
}

#[tokio::test]
async fn 读的时候正好有人在改() {
    let bucket = Bucket::start(Manner::default()).await;
    bucket.state.put("茶.md", "第一版");
    let source = bucket.open();
    source.list().await.unwrap();
    bucket.state.put("茶.md", "第二版，长一些");
    let got = source.read(&p("茶.md")).await.unwrap();
    assert_eq!(&got.bytes[..], "第二版，长一些".as_bytes());
    assert_eq!(source.list().await.unwrap().entries()[0].version, got.version);

    let state = bucket.state.clone();
    bucket.fault(move |request, _| {
        let size = state.get("茶.md").map_or(0, |b| b.len());
        (request.method == "GET").then(|| state.put("茶.md", vec![b'x'; size + 1]));
        None
    });
    assert_eq!(code(source.read(&p("茶.md")).await), Code::Conflict);
}

#[tokio::test]
async fn 昨天认条件今天不认了也不会盖掉别人的() {
    let bucket = Bucket::start(Manner::default()).await;
    let source = bucket.open();
    let ours = write(&source, "茶.md", "我的", Expect::Absent).await.unwrap();
    bucket.state.put("茶.md", "别人的");
    bucket.state.put("酒.md", "也是别人的");
    let state = bucket.state.clone();
    bucket.fault(move |request, key| {
        let mut request = request.clone();
        request.headers.retain(|(name, _)| !name.starts_with("if-"));
        Some(state.dispatch(&request, key))
    });
    assert_eq!(code(write(&source, "茶.md", "新的", Expect::Version(&ours)).await), Code::Conflict);
    assert_eq!(code(write(&source, "酒.md", "新的", Expect::Absent).await), Code::Conflict);
    assert_eq!(code(source.remove(&p("茶.md"), &ours).await), Code::Conflict);
    assert_eq!(bucket.state.get("茶.md").unwrap(), "别人的".as_bytes());
    assert_eq!(bucket.state.get("酒.md").unwrap(), "也是别人的".as_bytes());
}

#[tokio::test]
async fn 一开口就核对的服务不算原子写入() {
    let bucket = Bucket::start(Manner { checks_early: true, ..Manner::default() }).await;
    let source = bucket.open();
    assert_eq!(source.capabilities().await.unwrap().write, WriteSafety::CompareThenWrite);
    assert!(bucket.state.keys().is_empty());
}

#[tokio::test]
async fn 说成了却答非所问的都不算成() {
    let bucket = Bucket::start(Manner::default()).await;
    let source = bucket.open();
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    for text in ["<script>x</script>", "{\"code\":401}", "Please login first."] {
        bucket.fault(move |r, _| {
            matches!(r.method.as_str(), "PUT" | "DELETE").then(|| Response::new(200).header("etag", "\"9\"").body(text))
        });
        assert_eq!(code(write(&source, "茶.md", "酒", Expect::Version(&version)).await), Code::Corrupt, "{text}");
        assert_eq!(code(write(&source, "新.md", "酒", Expect::Absent).await), Code::Corrupt, "{text}");
        assert_eq!(code(source.remove(&p("茶.md"), &version).await), Code::Corrupt, "{text}");
        assert_eq!(bucket.state.keys(), ["茶.md"], "{text}");
    }
    let state = bucket.state.clone();
    bucket.fault(move |request, key| {
        matches!(request.method.as_str(), "PUT" | "DELETE").then(|| {
            state.dispatch(request, key);
            Response::new(200).body("OK")
        })
    });
    let version = write(&source, "茶.md", "酒", Expect::Version(&version)).await.unwrap();
    source.remove(&p("茶.md"), &version).await.unwrap();
    assert!(bucket.state.keys().is_empty(), "真的做成了，只是多说了几句的，照样算成");
}

#[tokio::test]
async fn 没见过的状态码只影响写不影响看() {
    for method in ["PUT", "DELETE"] {
        for status in [400, 408, 418, 421, 423, 424, 425, 426, 428, 431, 451, 499, 505, 508, 511, 520] {
            let what = format!("{method} {status}");
            let bucket = Bucket::start(Manner::default()).await;
            bucket.state.put("茶.md", "水");
            bucket.fault(move |r, _| (r.method == method).then(|| refuse(status, "Strange")));
            let source = bucket.open();
            let found = source.capabilities().await.unwrap_or_else(|e| panic!("{what}：{e}"));
            assert!(method != "PUT" || found.write == WriteSafety::ReadOnly, "{what}");
            assert_eq!(source.list().await.unwrap().entries().len(), 1, "{what}");
            assert!(source.read(&p("茶.md")).await.is_ok(), "{what}");
        }
    }
}

#[tokio::test]
async fn 列表前后说不圆就不算列全() {
    let a = item("n/a.md");
    let token = "<NextContinuationToken>下一页</NextContinuationToken>";
    let cases = [
        ("数目对不上", format!("{a}{LAST}<KeyCount>3</KeyCount>"), false),
        ("下级被折叠起来", format!("{a}{LAST}<CommonPrefixes><Prefix>n/b/</Prefix></CommonPrefixes>"), false),
        ("按斜杠折叠了", format!("{a}{LAST}<Delimiter>/</Delimiter>"), false),
        ("列的是别的前缀", format!("{LAST}<Prefix>m/</Prefix><KeyCount>0</KeyCount>"), false),
        ("说完了又给下一页，翻过去还是这些", format!("{a}{LAST}{token}"), false),
        ("说得圆的", format!("{a}{LAST}<Prefix>n/</Prefix><KeyCount>1</KeyCount><Delimiter></Delimiter>"), true),
        ("前缀编码过的", format!("{a}{LAST}<Prefix>n%2F</Prefix>"), true),
    ];
    let bucket = Bucket::start(Manner { prefix: "n", ..Manner::default() }).await;
    for (what, inner, whole) in cases {
        let answer = page(&inner);
        bucket.fault(move |_, _| Some(answer.clone()));
        assert_eq!(bucket.open().list().await.unwrap().complete().is_some(), whole, "{what}");
    }
    // 说列完了，却还有下一页，而且下一页真有东西。
    let (first, second) = (page(&format!("{a}{LAST}{token}")), page(&format!("{}{LAST}", item("n/b.md"))));
    bucket.fault(move |r, _| Some(if r.query().contains("continuation") { second.clone() } else { first.clone() }));
    let listing = bucket.open().list().await.unwrap();
    assert_eq!((listing.entries().len(), listing.complete().is_some()), (2, true));
}

#[tokio::test]
async fn 翻不到头的页会停下() {
    for (what, inner) in [("总是那一个", item("a.md")), ("一直是空的", String::new())] {
        let bucket = Bucket::start(Manner::default()).await;
        let turns = AtomicUsize::new(0);
        bucket.fault(move |_, _| {
            let next = turns.fetch_add(1, Ordering::SeqCst);
            let more = format!("<IsTruncated>true</IsTruncated><NextContinuationToken>{next}</NextContinuationToken>");
            Some(page(&format!("{inner}{more}")))
        });
        assert!(bucket.open().list().await.unwrap().complete().is_none(), "{what}");
        assert!(bucket.server.log().len() < 1000, "{what}");
    }
}

#[tokio::test]
async fn 塞满空标签的回应不会撑爆内存() {
    let bucket = Bucket::start(Manner::default()).await;
    let answer = page(&format!("{}{LAST}{}", item("a.md"), "<x/>".repeat(1_000_000)));
    bucket.fault(move |_, _| Some(answer.clone()));
    assert!(bucket.open().list().await.unwrap().complete().is_some());
    let answer = page(&format!("{LAST}{}", "<Contents/>".repeat(1_000_000)));
    bucket.fault(move |_, _| Some(answer.clone()));
    assert_eq!(code(bucket.open().list().await), Code::Corrupt, "一页最多一千个");
}
