//! 列对象：分页、编码、不是文件的东西。

use markio_base::Code;
use markio_sources::s3::{Limits, Place, S3, S3Options};
use markio_sources::{Listing, Source, Version};

use crate::code;
use crate::http::Response;
use crate::server::{Bucket, Manner, refuse};

fn names(listing: &Listing) -> Vec<&str> {
    listing.entries().iter().map(|e| e.path.as_str()).collect()
}

fn failures(listing: &Listing) -> Vec<Code> {
    match listing {
        Listing::Complete(_) => vec![],
        Listing::Partial(l) => l.failures().iter().map(|(_, e)| e.code()).collect(),
    }
}

/// 一页结果，`inner` 是根元素里面的内容。
fn page(inner: &str) -> Response {
    Response::new(200).body(format!("<ListBucketResult>{inner}</ListBucketResult>"))
}

#[tokio::test]
async fn 一页一页翻完() {
    let bucket = Bucket::start(Manner { page: 7, prefix: "笔记", ..Manner::default() }).await;
    for i in 0..30 {
        bucket.state.put(&format!("笔记/{i:02} a+b&c.md"), "x");
    }
    bucket.state.put("笔记本/别处的.md", "x");
    bucket.state.put("别处.md", "x");
    let listing = bucket.open().list().await.unwrap();
    assert!(listing.complete().is_some());
    assert_eq!(listing.entries().len(), 30);
    assert_eq!(names(&listing)[0], "00 a+b&c.md");
    assert_eq!(listing.entries()[0].modified_ms, Some(1_797_926_400_000));
    assert!(matches!(&listing.entries()[0].version, Version::Strong(tag) if tag.starts_with('"')));
    assert_eq!(bucket.server.count("GET"), 5);
}

#[tokio::test]
async fn 翻到一半失败不算列全() {
    let bucket = Bucket::start(Manner { page: 2, ..Manner::default() }).await;
    for i in 0..6 {
        bucket.state.put(&format!("{i}.md"), "x");
    }
    let later = |target: &str| target.contains("continuation-token");
    let troubles = [
        (refuse(503, "SlowDown"), Code::RateLimited),
        (refuse(500, "InternalError"), Code::Offline),
        (refuse(403, "AccessDenied"), Code::Forbidden),
        (Response::hang_up(), Code::Offline),
        (Response::new(200).body("<ListBucketResult>"), Code::Corrupt),
        (Response::new(200), Code::Corrupt),
    ];
    for (trouble, expected) in troubles {
        bucket.fault(move |request, _| later(&request.target).then(|| trouble.clone()));
        let listing = bucket.open().list().await.unwrap();
        assert_eq!((failures(&listing), names(&listing).len()), (vec![expected], 2));
    }
    // 第一页就失败，等于什么都没列到。
    bucket.fault(|_, _| Some(refuse(503, "SlowDown").header("retry-after", "7")));
    let error = bucket.open().list().await.unwrap_err();
    assert_eq!((error.code(), error.retry_after().unwrap().as_secs()), (Code::RateLimited, 7));
}

#[tokio::test]
async fn 说不清还有没有下一页就不算列全() {
    let item = "<Contents><Key>a.md</Key><ETag>\"1\"</ETag><Size>1</Size></Contents>";
    let bucket = Bucket::start(Manner::default()).await;
    let first_page_bad = [
        ("没说列完没有", item.to_owned()),
        ("还有却没说怎么取", format!("{item}<IsTruncated>true</IsTruncated>")),
        ("网页", String::new()),
        ("别的东西", String::new()),
    ];
    for (name, inner) in first_page_bad {
        let answer = match name {
            "网页" => Response::new(200).body("<!DOCTYPE html><html></html>"),
            "别的东西" => Response::new(200).body("<ListAllMyBucketsResult></ListAllMyBucketsResult>"),
            _ => page(&inner),
        };
        bucket.fault(move |_, _| Some(answer.clone()));
        assert_eq!(code(bucket.open().list().await), Code::Corrupt, "{name}");
    }
    let around = page("<IsTruncated>true</IsTruncated><NextContinuationToken>同一个</NextContinuationToken>");
    bucket.fault(move |_, _| Some(around.clone()));
    assert_eq!(failures(&bucket.open().list().await.unwrap()), [Code::Corrupt], "下一页绕回来了");
}

#[tokio::test]
async fn 桶不存在和没权限都报错() {
    let bucket = Bucket::start(Manner::default()).await;
    let place = Place { bucket: "no-such-bucket".into(), ..bucket.place() };
    let clock = Box::new(bucket.state.clock.clone());
    let source = S3::open_with_clock(place, bucket.keys(), S3Options::default(), clock).unwrap();
    assert_eq!(code(source.list().await), Code::NotFound);
    assert_eq!(code(source.capabilities().await), Code::NotFound);
    assert_eq!(bucket.server.count("PUT"), 0);

    bucket.fault(|_, _| Some(refuse(403, "AccessDenied")));
    assert_eq!(code(bucket.open().list().await), Code::Forbidden);
    assert_eq!(code(bucket.open().capabilities().await), Code::Forbidden);
}

#[tokio::test]
async fn 不是文件的和读不了的分开放() {
    let bucket = Bucket::start(Manner { prefix: "n", ..Manner::default() }).await;
    let state = &bucket.state;
    state.put("n/", "");
    state.put("n/空文件夹/", "");
    state.put("n/茶.md", "水");
    state.put("n/.DS_Store", "x");
    state.put("n/@eaDir/x.md", "x");
    state.put("n/a//b.md", "x");
    state.put("n/../c.md", "x");
    state.put("n/控制\u{1}符.md", "x");
    state.put("n/大.bin", vec![0; 100]);
    state.put_as("n/冻住.md", "x", "GLACIER");
    let limits = Limits { max_file: 50, ..Limits::default() };
    let listing = bucket.open_with(S3Options { limits, ..S3Options::default() }).list().await.unwrap();
    assert!(listing.complete().is_some());
    assert_eq!(names(&listing), ["茶.md"]);
    let mut skipped: Vec<&str> = listing.skipped().iter().map(|s| s.name.as_str()).collect();
    skipped.sort_unstable();
    assert_eq!(skipped, ["../c.md", "a//b.md", "冻住.md", "大.bin", "控制\u{1}符.md"]);
}

#[tokio::test]
async fn 个别条目有问题各归各类() {
    let bucket = Bucket::start(Manner { prefix: "n", ..Manner::default() }).await;
    let item = |key: &str, rest: &str| format!("<Contents><Key>{key}</Key>{rest}</Contents>");
    let good = "<ETag>&quot;1a&quot;</ETag><Size>1</Size>";
    let whole = |items: &str| page(&format!("<IsTruncated>false</IsTruncated><EncodingType>url</EncodingType>{items}"));
    let cases = [
        (item("n/a+b%2Bc.md", good), vec!["a b+c.md"], 0, vec![]),
        // 说不出它原来叫什么，就不能说别的都不在了。
        (item("n/%B2%E8.md", good), vec![], 0, vec![Code::Corrupt]),
        (item("n/%B2%E8/a.md", good), vec![], 0, vec![Code::Corrupt]),
        // 离谱的年份当作没给时间。
        (
            item("n/a.md", &format!("<LastModified>292277026596-12-04T15:30:07Z</LastModified>{good}")),
            vec!["a.md"],
            0,
            vec![],
        ),
        (item("n/a.md", "<ETag>\"00000000000000000000000000000000-1\"</ETag><Size>1</Size>"), vec![], 1, vec![]),
        (item("n/a.md", "<Size>1</Size>"), vec![], 1, vec![]),
        (item("n/a.md", "<ETag>\"1\"</ETag>"), vec![], 0, vec![Code::Corrupt]),
        (item("elsewhere/a.md", good), vec![], 0, vec![Code::Corrupt]),
        (format!("<Contents>{good}</Contents>"), vec![], 0, vec![Code::Corrupt]),
        (format!("{0}{0}", item("n/a.md", good)), vec!["a.md"], 0, vec![Code::Corrupt]),
    ];
    for (items, expected, skipped, failed) in cases {
        let answer = whole(&items);
        bucket.fault(move |_, _| Some(answer.clone()));
        let listing = bucket.open().list().await.unwrap();
        assert_eq!(
            (names(&listing), listing.skipped().len(), failures(&listing)),
            (expected, skipped, failed),
            "{items}"
        );
    }
}
