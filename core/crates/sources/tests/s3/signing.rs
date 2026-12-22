//! 签名、密钥、时间和区域出问题时，要说得清是哪里不对。

use std::time::Duration;

use futures_util::future::join_all;
use markio_base::{Code, ManualClock};
use markio_sources::Source;
use markio_sources::s3::{Keys, Limits, Place, S3, S3Options, Secret};

use crate::http::Response;
use crate::p;
use crate::server::{ACCESS, Bucket, Manner, REGION, SECRET};

const START_MS: i64 = 1_797_926_400_000;

async fn error_with(change: impl Fn(&mut Place, &mut Keys)) -> markio_base::Error {
    let bucket = Bucket::start(Manner { session_token: Some("tok"), ..Manner::default() }).await;
    let (mut place, mut keys) = (bucket.place(), bucket.keys());
    change(&mut place, &mut keys);
    let clock = Box::new(bucket.state.clock.clone());
    let source = S3::open_with_clock(place, keys, S3Options::default(), clock).unwrap();
    let error = source.list().await.unwrap_err();
    let shown = format!("{error} {error:?} {source:?}");
    assert!(!shown.contains(SECRET) && !shown.contains(ACCESS), "{shown}");
    error
}

#[tokio::test]
async fn 密钥和区域不对说得清() {
    let wrong = error_with(|_, keys| keys.secret_key = Secret::new("wrong")).await;
    assert_eq!(wrong.code(), Code::Unauthorized);
    let unknown = error_with(|_, keys| keys.access_key = "NOBODY".into()).await;
    assert_eq!(unknown.code(), Code::Unauthorized);
    let expired = error_with(|_, keys| keys.session_token = None).await;
    assert_eq!(expired.code(), Code::Unauthorized);
    let region = error_with(|place, _| place.region = "us-east-1".into()).await;
    assert_eq!(region.code(), Code::Invalid);
    assert!(region.message().contains(REGION), "对方说了正确的区域，要转告用户：{region}");
}

#[tokio::test]
async fn 设备的时间差太多要提醒校准() {
    let bucket = Bucket::start(Manner::default()).await;
    for (minutes, side) in [(-30, "慢了 30 分钟"), (45, "快了 45 分钟")] {
        let clock = Box::new(ManualClock::at(START_MS + minutes * 60_000));
        let source = S3::open_with_clock(bucket.place(), bucket.keys(), S3Options::default(), clock).unwrap();
        let error = source.list().await.unwrap_err();
        assert_eq!(error.code(), Code::Invalid);
        assert!(error.message().contains(side), "{error}");
    }
    let clock = Box::new(ManualClock::at(START_MS + 5 * 60_000));
    let source = S3::open_with_clock(bucket.place(), bucket.keys(), S3Options::default(), clock).unwrap();
    assert!(source.list().await.is_ok(), "差几分钟对方认");
}

#[tokio::test]
async fn 指纹认得出是不是同一个地方() {
    let bucket = Bucket::start(Manner { prefix: "笔记", ..Manner::default() }).await;
    let mark = |change: &dyn Fn(&mut Place, &mut Keys)| {
        let (mut place, mut keys) = (bucket.place(), bucket.keys());
        change(&mut place, &mut keys);
        S3::open(place, keys, S3Options::default()).unwrap().fingerprint()
    };
    let here = mark(&|_, _| {});
    assert_eq!(mark(&|_, keys| keys.secret_key = Secret::new("rotated")), here, "换密钥不算换地方");
    assert_eq!(mark(&|place, _| place.prefix = "/笔记/".into()), here);
    assert_ne!(mark(&|place, _| place.prefix = "别处".into()), here);
    assert_ne!(mark(&|place, _| place.bucket = "other".into()), here);
    assert!(!here.contains(ACCESS) && !here.contains(SECRET));
}

#[tokio::test]
async fn 没动静会停下而且不超过并发上限() {
    let bucket = Bucket::start(Manner::default()).await;
    let limits = Limits { idle_timeout: Duration::from_millis(200), concurrency: 2, ..Limits::default() };
    let source = bucket.open_with(S3Options { limits, ..S3Options::default() });
    for i in 0..8 {
        bucket.state.put(&format!("{i}.md"), "x");
    }
    let state = bucket.state.clone();
    bucket.fault(move |request, key| {
        let slow = || Response { wait: Duration::from_millis(20), ..state.dispatch(request, key) };
        (request.method == "GET" && !key.is_empty()).then(slow)
    });
    let paths: Vec<_> = (0..8).map(|i| p(&format!("{i}.md"))).collect();
    for got in join_all(paths.iter().map(|path| source.read(path))).await {
        got.unwrap();
    }
    assert_eq!(bucket.server.busiest(), 2);
    bucket.fault(|_, _| Some(Response::silence()));
    assert_eq!(source.list().await.unwrap_err().code(), Code::Offline);
}
