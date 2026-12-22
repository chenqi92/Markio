//! 每个来源都要过的契约测试。
//!
//! 引擎不丢字的前提是来源守约：版本对不上就报错并且什么都不改，没有的东西说
//! 没有，写进去什么读出来就是什么。新接一个来源，先让它过这一组。

// 这里是测试代码，断言失败就该当场停下。
#![allow(clippy::unwrap_used, clippy::panic, clippy::missing_panics_doc)]

use bytes::Bytes;
use futures_util::future::join_all;
use markio_base::{Code, RelPath};

use crate::{Entry, Expect, Source, Version, WriteSafety};

/// 真实仓库里会出现的名字。
pub const NAMES: &[&str] = &[
    "茶.md",
    "读书/2026 年 12 月/水经注.md",
    "a b/c+d#e%20f'g&h;i=j@k!.md",
    "问：答（一）【二】、三。.md",
    "图/截图 (1).png",
    "ünïcödé/caf\u{e9}.md",
    "深/一/二/三/四/五/六.md",
    "没有扩展名",
];

fn p(text: &str) -> RelPath {
    RelPath::parse(text).unwrap()
}

async fn entry(source: &dyn Source, path: &str) -> Option<Entry> {
    let listing = source.list().await.unwrap();
    assert!(listing.complete().is_some(), "正常情况下列表应当完整");
    listing.entries().iter().find(|e| e.path.as_str() == path).cloned()
}

fn code<T: std::fmt::Debug>(result: Result<T, markio_base::Error>) -> Code {
    result.unwrap_err().code()
}

/// `source` 必须指向一个空的、可以随便写的地方。
pub async fn run(source: &dyn Source) {
    empty_and_complete(source).await;
    create_read_update(source).await;
    stale_writes_change_nothing(source).await;
    names_survive(source).await;
    bytes_survive(source).await;
    quick_same_length_edits(source).await;
    remove_checks_version(source).await;
    rename_never_replaces(source).await;
    if source.capabilities().await.unwrap().write == WriteSafety::Atomic {
        racing_writers(source).await;
    }
}

async fn empty_and_complete(source: &dyn Source) {
    let listing = source.list().await.unwrap();
    assert!(listing.complete().is_some() && listing.entries().is_empty(), "契约测试要从空的地方开始");
    assert_eq!(code(source.read(&p("没有.md")).await), Code::NotFound);
}

async fn create_read_update(source: &dyn Source) {
    let path = p("基本/甲.md");
    let made = source.write(&path, Bytes::from("第一版"), Expect::Absent).await.unwrap();
    let got = source.read(&path).await.unwrap();
    assert_eq!((&got.bytes[..], &got.version), ("第一版".as_bytes(), &made.version));

    let listed = entry(source, "基本/甲.md").await.unwrap();
    assert_eq!((listed.size, &listed.version), ("第一版".len() as u64, &made.version), "列表和回执说的要是同一版");

    let next = source.write(&path, Bytes::from("第二版，长一些"), Expect::Version(&made.version)).await.unwrap();
    assert_ne!(next.version, made.version);
    let got = source.read(&path).await.unwrap();
    assert_eq!((&got.bytes[..], &got.version), ("第二版，长一些".as_bytes(), &next.version));
}

async fn stale_writes_change_nothing(source: &dyn Source) {
    let path = p("过期.md");
    let old = source.write(&path, Bytes::from("一"), Expect::Absent).await.unwrap().version;
    let now = source.write(&path, Bytes::from("二二"), Expect::Version(&old)).await.unwrap().version;

    assert_eq!(code(source.write(&path, Bytes::from("覆盖"), Expect::Version(&old)).await), Code::Conflict);
    assert_eq!(code(source.write(&path, Bytes::from("覆盖"), Expect::Absent).await), Code::Conflict);
    assert_eq!(code(source.remove(&path, &old).await), Code::Conflict);
    let got = source.read(&path).await.unwrap();
    assert_eq!((&got.bytes[..], got.version), ("二二".as_bytes(), now), "失败的写不能留下痕迹");

    let gone = p("从来没有.md");
    let result = source.write(&gone, Bytes::from("不该出现"), Expect::Version(&old)).await;
    assert!(matches!(code(result), Code::Conflict | Code::NotFound));
    assert!(entry(source, "从来没有.md").await.is_none());
}

async fn names_survive(source: &dyn Source) {
    for name in NAMES {
        source
            .write(&p(name), Bytes::from(format!("内容 {name}")), Expect::Absent)
            .await
            .unwrap_or_else(|e| panic!("写 {name}：{e}"));
    }
    let listing = source.list().await.unwrap();
    for name in NAMES {
        let found = listing.entries().iter().find(|e| e.path.key() == p(name).key());
        let found = found.unwrap_or_else(|| panic!("列表里没有 {name}"));
        let got = source.read(&found.path).await.unwrap_or_else(|e| panic!("读 {name}：{e}"));
        assert_eq!(&got.bytes[..], format!("内容 {name}").as_bytes(), "{name}");
    }
}

async fn bytes_survive(source: &dyn Source) {
    let noisy: Vec<u8> = (0..300_000u32).map(|i| (i.wrapping_mul(2_654_435_761) >> 13) as u8).collect();
    let cases: [(&str, Vec<u8>); 4] = [
        ("空.md", vec![]),
        ("字节/全部.bin", (0..=255).collect()),
        ("字节/换行.md", b"\xef\xbb\xbfa\r\nb\nc\r\n\r\n".to_vec()),
        ("字节/大.bin", noisy),
    ];
    for (name, bytes) in cases {
        source.write(&p(name), bytes.clone().into(), Expect::Absent).await.unwrap();
        assert_eq!(source.read(&p(name)).await.unwrap().bytes, bytes, "{name}");
    }
}

/// 一秒内连改几次、长度还一样：只看时间和大小的来源会漏掉。
async fn quick_same_length_edits(source: &dyn Source) {
    let path = p("快.md");
    let mut version = source.write(&path, Bytes::from("0"), Expect::Absent).await.unwrap().version;
    let mut seen: Vec<Version> = vec![version.clone()];
    for i in 1..6u8 {
        version = source.write(&path, vec![b'0' + i].into(), Expect::Version(&version)).await.unwrap().version;
        assert!(!seen.contains(&version), "内容变了，版本没变");
        seen.push(version.clone());
    }
    assert_eq!(&source.read(&path).await.unwrap().bytes[..], b"5");
}

async fn remove_checks_version(source: &dyn Source) {
    let path = p("删/我.md");
    let version = source.write(&path, Bytes::from("在"), Expect::Absent).await.unwrap().version;
    source.remove(&path, &version).await.unwrap();
    assert_eq!(code(source.read(&path).await), Code::NotFound);
    assert!(entry(source, "删/我.md").await.is_none());
    assert_eq!(code(source.remove(&path, &version).await), Code::NotFound);
    source.write(&path, Bytes::from("又来"), Expect::Absent).await.unwrap();
}

async fn rename_never_replaces(source: &dyn Source) {
    if !source.capabilities().await.unwrap().rename {
        return;
    }
    let (from, to, busy) = (p("改名/旧.md"), p("改名/新 位置/新.md"), p("改名/占着.md"));
    let version = source.write(&from, Bytes::from("搬家"), Expect::Absent).await.unwrap().version;
    source.write(&busy, Bytes::from("别动"), Expect::Absent).await.unwrap();

    assert_eq!(code(source.rename(&from, &busy, &version).await), Code::Conflict);
    assert_eq!(&source.read(&busy).await.unwrap().bytes[..], "别动".as_bytes());
    assert_eq!(&source.read(&from).await.unwrap().bytes[..], "搬家".as_bytes());

    let moved = source.rename(&from, &to, &version).await.unwrap();
    let got = source.read(&to).await.unwrap();
    assert_eq!((&got.bytes[..], got.version), ("搬家".as_bytes(), moved.version));
    assert_eq!(code(source.read(&from).await), Code::NotFound);
}

/// 八个人同时动手，只能有一个成功。
async fn racing_writers(source: &dyn Source) {
    let path = p("抢.md");
    let results =
        join_all((0..8).map(|i| source.write(&path, Bytes::from(format!("第 {i} 个")), Expect::Absent))).await;
    let wins: Vec<_> = results.iter().enumerate().filter_map(|(i, r)| r.as_ref().ok().map(|r| (i, r))).collect();
    assert_eq!(wins.len(), 1, "同时新建只能成功一个");
    assert_eq!(&source.read(&path).await.unwrap().bytes[..], format!("第 {} 个", wins[0].0).as_bytes());

    let base = wins[0].1.version.clone();
    let results =
        join_all((0..8).map(|i| source.write(&path, Bytes::from(format!("改 {i}")), Expect::Version(&base)))).await;
    let wins: Vec<_> = results.iter().enumerate().filter(|(_, r)| r.is_ok()).map(|(i, _)| i).collect();
    assert_eq!(wins.len(), 1, "基于同一版同时改只能成功一个");
    assert_eq!(&source.read(&path).await.unwrap().bytes[..], format!("改 {}", wins[0]).as_bytes());
}
