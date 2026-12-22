//! 里外两半一起跑：访客开口，坐席回复，缺口写成文章。都走真的 HTTP。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

mod common;

use bytes::Bytes;
use common::{In, Out, inside, outside, outside_on, until};
use markio_base::{ContentHash, DocId};
use markio_server::link::{Card, File, FileKind, Page, Passage, Section};
use markio_server::{Article, Role};
use reqwest::{Method, StatusCode};
use serde_json::{Value, json};

const SYNC: &str = "第三方应用访问坚果云有次数限制。Markio 在后台每 15 分钟检查一次变化。";
const NOW: &str = "想马上看到最新的，在文档列表里下拉。";

/// 直接公开一篇，不经过文档库。
async fn show(home: &In, slug: &str, title: &str, texts: [&str; 2]) {
    let picture = Bytes::from(format!("<svg><!-- {slug} --></svg>"));
    let files = vec![File { hash: ContentHash::of(&picture), kind: FileKind::Svg }];
    let section = Some(Section { title: "马上看".into(), anchor: "马上看".into() });
    let passages = vec![Passage { section: None, text: texts[0].into() }, Passage { section, text: texts[1].into() }];
    let page = Page { html: format!("<p>{}</p>", texts[0]), passages, files };
    let library = home.host.post("/api/libraries", &home.admin, json!({"name": slug})).await;
    let card = Card {
        slug: slug.into(),
        locale: "zh-Hans".into(),
        title: title.into(),
        group: None,
        updated_ms: 1,
        page: ContentHash::of(&serde_json::to_vec(&page).unwrap()),
    };
    let library = library["id"].as_str().unwrap().to_owned();
    let article = Article { library, doc: DocId::generate(), source: ContentHash::of(b"x"), card };
    home.inside.articles.show(article, &page, vec![picture], 1).await.unwrap();
}

struct Visitor<'a> {
    out: &'a Out,
    path: String,
    key: String,
}

impl<'a> Visitor<'a> {
    async fn open(out: &'a Out, text: &str) -> Self {
        let form = json!({"text": text, "once": "first-line", "about": "iPhone，2.0", "contact": "me@example.com"});
        let talk = out.host.post("/api/talks", "", form).await;
        let path = format!("/api/talks/{}", talk["id"].as_str().unwrap());
        Self { out, path, key: talk["key"].as_str().unwrap().to_owned() }
    }

    fn id(&self) -> &str {
        self.path.rsplit('/').next().unwrap()
    }

    async fn say(&self, text: &str, once: &str) {
        self.out.host.post(&self.path, &self.key, json!({"text": text, "once": once})).await;
    }

    async fn lines(&self) -> Vec<Value> {
        self.out.host.get(&self.path, &self.key).await["lines"].as_array().unwrap().clone()
    }
}

/// 等坐席那边看到这么多句。
async fn seen(home: &In, talk: &str, count: usize) -> Value {
    let path = format!("/api/talks/{talk}");
    until("会话取回来了", || async {
        let (status, got) = home.host.call(Method::GET, &path, &home.admin, None).await;
        (status == StatusCode::OK && got["lines"].as_array().unwrap().len() >= count).then_some(got)
    })
    .await
}

#[tokio::test]
async fn 从访客开口到收到带出处的回答() {
    let (a, b) = (tempfile::tempdir().unwrap(), tempfile::tempdir().unwrap());
    let (home, out) = (inside(a.path()).await, outside(b.path()).await);
    show(&home, "jianguoyun-sync", "坚果云多久同步一次", [SYNC, NOW]).await;
    home.connect(&out).await;
    assert_eq!(out.host.get("/api/articles/jianguoyun-sync", "").await["title"], "坚果云多久同步一次");

    let visitor = Visitor::open(&out, "坚果云多久检查一次变化？").await;
    let path = format!("/api/talks/{}", visitor.id());
    let talk = seen(&home, visitor.id(), 1).await;
    assert_eq!((&talk["about"], &talk["contact"]), (&json!("iPhone，2.0"), &json!("me@example.com")));
    assert!(talk["waiting_ms"].is_i64(), "在等我们");

    let draft = home.host.get(&format!("{path}/draft"), &home.admin).await;
    assert_eq!(draft["match"], "clear");
    let text = draft["text"].as_str().unwrap();
    assert!(text.contains("每 15 分钟检查一次") && SYNC.contains(text.lines().next().unwrap()), "{text}");
    assert!(draft["claims"].as_array().unwrap().iter().all(|c| c["support"]["kind"] == "backed"), "{draft}");

    // 人改过再发。引用只能指向公开的文章。
    let cites = json!([{"slug": "jianguoyun-sync", "locale": "zh-Hans", "anchor": "马上看"}]);
    let form = |after: i64| json!({"text": "每 15 分钟检查一次。", "after": after, "cites": cites});
    visitor.say("我用的是免费版", "second-line").await;
    seen(&home, visitor.id(), 2).await;
    let (status, late) = home.host.call(Method::POST, &format!("{path}/replies"), &home.admin, Some(form(1))).await;
    assert_eq!((status.as_u16(), &late["error"]["code"]), (409, &json!("conflict")), "对方又说了话，先看看");
    let line = home.host.post(&format!("{path}/replies"), &home.admin, form(2)).await;
    assert_eq!(line["n"], 3);

    let lines = until("访客收到回复", || async {
        let lines = visitor.lines().await;
        (lines.len() == 3).then_some(lines)
    })
    .await;
    assert_eq!((&lines[2]["by"], &lines[2]["text"]), (&json!("陈"), &json!("每 15 分钟检查一次。")));
    assert_eq!(
        lines[2]["cites"][0],
        json!({"slug": "jianguoyun-sync", "locale": "zh-Hans", "title": "坚果云多久同步一次", "anchor": "马上看"})
    );
    until("显示已送到", || async {
        let talk = home.host.get(&path, &home.admin).await;
        (talk["lines"][2]["sent"] == "done" && talk["waiting_ms"].is_null()).then_some(())
    })
    .await;

    let bad = json!({"text": "看这篇", "after": 3, "cites": [{"slug": "nei-bu", "locale": "zh-Hans"}]});
    assert_eq!(home.host.call(Method::POST, &format!("{path}/replies"), &home.admin, Some(bad)).await.0, 400);
    let secret = json!({"text": "密钥是 sk-proj-4f9a8b7c6d5e4f3a2b1c0d9e8f7a", "after": 3});
    assert_eq!(home.host.call(Method::POST, &format!("{path}/replies"), &home.admin, Some(secret)).await.0, 400);
}

#[tokio::test]
async fn 备注和只读的人都到不了外面() {
    let (a, b) = (tempfile::tempdir().unwrap(), tempfile::tempdir().unwrap());
    let (home, out) = (inside(a.path()).await, outside(b.path()).await);
    home.connect(&out).await;
    let visitor = Visitor::open(&out, "怎么退款").await;
    seen(&home, visitor.id(), 1).await;
    let path = format!("/api/talks/{}", visitor.id());
    home.host.post(&format!("{path}/notes"), &home.admin, json!({"text": "金丝雀：这位上次也来过"})).await;
    home.host.post(&format!("{path}/replies"), &home.admin, json!({"text": "在看了", "after": 1})).await;
    until("回复送到", || async { (visitor.lines().await.len() == 2).then_some(()) }).await;
    let everything = json!(visitor.lines().await).to_string();
    assert!(!everything.contains("金丝雀"), "{everything}");
    for file in std::fs::read_dir(b.path()).unwrap() {
        let bytes = std::fs::read(file.unwrap().path()).unwrap();
        assert!(!bytes.windows(9).any(|w| w == "金丝雀".as_bytes()), "备注到了外面那台机器上");
    }

    let reader = home.join("读者", Role::Reader).await;
    for path in ["/api/talks", &path, "/api/gaps", "/api/numbers", "/api/site"] {
        assert_eq!(home.host.call(Method::GET, path, &reader, None).await.0, 403, "{path}");
    }
}

#[tokio::test]
async fn 外面断了又回来一句都不丢() {
    let (a, b) = (tempfile::tempdir().unwrap(), tempfile::tempdir().unwrap());
    let (home, out) = (inside(a.path()).await, outside(b.path()).await);
    show(&home, "one", "第一篇", [SYNC, NOW]).await;
    home.connect(&out).await;
    let (visitor_path, key) = {
        let visitor = Visitor::open(&out, "在吗").await;
        seen(&home, visitor.id(), 1).await;
        (visitor.path.clone(), visitor.key.clone())
    };
    let at = out.host.address.trim_start_matches("http://").to_owned();

    // 停掉外面，这时写的回复和新文章都排着队。
    out.host.task.abort();
    let _ = out.host.task.await;
    drop(out.outside);
    let id = visitor_path.rsplit('/').next().unwrap();
    for (i, text) in ["第一条", "第二条", "第三条"].iter().enumerate() {
        let form = json!({"text": text, "after": 1 + i});
        home.host.post(&format!("/api/talks/{id}/replies"), &home.admin, form).await;
    }
    show(&home, "two", "第二篇", ["断线时写的。", "等着。"]).await;
    let site = home.host.get("/api/site", &home.admin).await;
    assert_eq!((&site["queued"], &site["outside"]["up_to_date"]), (&json!(3), &json!(false)), "{site}");

    // 同一个地址、同一个数据库重新起来，连接码不变。
    let again = outside_on(b.path(), &at).await;
    again.outside.use_code(&out.code).await.unwrap();
    let texts = until("三条都按顺序到了", || async {
        let (_, got) = again.host.call(Method::GET, &visitor_path, &key, None).await;
        let lines: Vec<String> =
            got["lines"].as_array()?.iter().map(|l| l["text"].as_str().unwrap().to_owned()).collect();
        (lines.len() == 4).then_some(lines)
    })
    .await;
    assert_eq!(texts, ["在吗", "第一条", "第二条", "第三条"]);
    until("新文章也推过去了", || async {
        (again.host.call(Method::GET, "/api/articles/two", "", None).await.0 == 200).then_some(())
    })
    .await;
}

#[tokio::test]
async fn 换一台外面内容自动补齐() {
    let (a, b, c) = (tempfile::tempdir().unwrap(), tempfile::tempdir().unwrap(), tempfile::tempdir().unwrap());
    let (home, old) = (inside(a.path()).await, outside(b.path()).await);
    show(&home, "one", "第一篇", [SYNC, NOW]).await;
    home.connect(&old).await;
    let new = outside(c.path()).await;
    home.connect(&new).await;
    let article = new.host.get("/api/articles/one", "").await;
    assert_eq!(article["title"], "第一篇");
    // 里面重启以后还记得连哪，也不会把取过的话再算一遍。
    let visitor = Visitor::open(&new, "换了机器还在吗").await;
    seen(&home, visitor.id(), 1).await;
    home.stop();
    let home = inside(a.path()).await;
    visitor.say("还在", "second-line").await;
    let talk = seen(&home, visitor.id(), 2).await;
    assert_eq!(talk["lines"].as_array().unwrap().len(), 2, "{talk}");
}

#[tokio::test]
async fn 没写过的问题并成缺口写成草稿() {
    let (a, b) = (tempfile::tempdir().unwrap(), tempfile::tempdir().unwrap());
    let (home, out) = (inside(a.path()).await, outside(b.path()).await);
    show(&home, "one", "坚果云多久同步一次", [SYNC, NOW]).await;
    home.connect(&out).await;
    for question in ["怎么开发票？", "怎么开发票", "请问怎么开发票呢"] {
        let (_, got) = out.host.call(Method::POST, "/api/ask", "", Some(json!({"question": question}))).await;
        assert_eq!(got["match"], "nothing", "{question}");
    }
    let gaps = until("三次并成一个缺口", || async {
        let gaps = home.host.get("/api/gaps", &home.admin).await;
        (gaps[0]["times"] == 3).then_some(gaps)
    })
    .await;
    assert_eq!(gaps.as_array().unwrap().len(), 1, "{gaps}");
    let id = gaps[0]["id"].as_str().unwrap();

    let library = home.host.post("/api/libraries", &home.admin, json!({"name": "帮助"})).await;
    let library = library["id"].as_str().unwrap();
    let form = json!({"library": library, "path": "待写/开发票.md", "text": "在设置里点“开发票”。"});
    let made = home.host.post(&format!("/api/gaps/{id}/write"), &home.admin, form).await;
    let file =
        home.host.client.get(format!("{}/api/libraries/{library}/files/{}", home.host.address, "待写/开发票.md"));
    let text = file.bearer_auth(&home.admin).send().await.unwrap().text().await.unwrap();
    assert!(text.starts_with("---\ntitle: \"怎么开发票？\"\nasked:\n  - \""), "{text}");
    assert!(text.ends_with("---\n\n在设置里点“开发票”。\n"), "{text}");
    let gap = home.host.get(&format!("/api/gaps/{id}"), &home.admin).await;
    assert_eq!((&gap["doc"], &gap["library"]), (&made["doc"], &json!(library)));
}

#[tokio::test]
async fn 访客要求删掉两边都不留() {
    let (a, b) = (tempfile::tempdir().unwrap(), tempfile::tempdir().unwrap());
    let (home, out) = (inside(a.path()).await, outside(b.path()).await);
    home.connect(&out).await;
    let visitor = Visitor::open(&out, "我家住在梧桐路十七号，怎么上门").await;
    seen(&home, visitor.id(), 1).await;
    let form = json!({"question": "住在梧桐路十七号能不能上门", "locale": "zh-Hans", "talk": visitor.id()});
    home.host.post("/api/gaps", &home.admin, form).await;
    assert_eq!(out.host.call(Method::DELETE, &visitor.path, &visitor.key, None).await.0, 204);
    let path = format!("/api/talks/{}", visitor.id());
    until("里面也删了", || async {
        (home.host.call(Method::GET, &path, &home.admin, None).await.0 == 404).then_some(())
    })
    .await;
    assert_eq!(home.host.get("/api/gaps", &home.admin).await, json!([]), "由他的话记成的缺口也没有了");
    for folder in [a.path(), b.path()] {
        for file in std::fs::read_dir(folder).unwrap().map(|f| f.unwrap().path()).filter(|p| p.is_file()) {
            let bytes = std::fs::read(&file).unwrap();
            assert!(!bytes.windows(9).any(|w| w == "梧桐路".as_bytes()), "{} 里还有他的话", file.display());
        }
    }
}
