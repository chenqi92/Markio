//! 把库里的文档公开到帮助中心：点头才公开，改了还是旧的，不想公开了马上没有。都走真的 HTTP。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

mod common;

use std::fs;
use std::time::{Duration, Instant};

use common::place::{Doc, Place, gif, html, wants};
use common::{outside_on, until};
use markio_server::Role;
use reqwest::Method;
use serde_json::{Value, json};

#[tokio::test]
async fn 从写文档到公开再到撤下() {
    let place = Place::new().await;
    let text = |times: &str| wants("slug: sync\n分组: 来源\n", &format!("# 多久同步一次\n\n每 {times} 分钟一次。\n"));
    let doc = place.put("帮助/同步.md", text("15"), None).await;
    let plain = place.put("日记.md", "# 今天\n\n没有写要公开。\n", None).await;

    let entry = place.becomes(&doc, "waiting").await;
    assert_eq!((&entry["path"], &entry["title"]), (&json!("帮助/同步.md"), &json!("多久同步一次")));
    assert_eq!(
        (&entry["slug"], &entry["locale"], &entry["group"]),
        (&json!("sync"), &json!("zh-Hans"), &json!("来源"))
    );
    assert_eq!((&entry["library"], &entry["reasons"]), (&json!(place.library), &json!([])));
    assert!(place.entry(&plain).await.is_none(), "没写要公开的不在清单里");
    assert!(place.seen("sync").await.is_none(), "没人点头就不公开");

    let seen = place.preview(&doc).await;
    assert_eq!((&seen["source"], &seen["address"]), (&json!(doc.hash), &json!("/a/sync")));
    assert_eq!((&seen["wanted"], &seen["public"], &seen["changed"]), (&json!(true), &json!(null), &json!(false)));
    let got = place.nod(&doc).await;
    assert_eq!((&got["slug"], &got["locale"], &got["address"]), (&json!("sync"), &json!("zh-Hans"), &json!("/a/sync")));
    assert_eq!((&got["gaps"], &got["waiting"]), (&json!([]), &json!(0)));
    let first = place.seen("sync").await.unwrap();
    assert_eq!(first["title"], "多久同步一次");
    assert_eq!(html(&first), html(&seen), "公开出去的就是预览里看到的");
    let entry = place.entry(&doc).await.unwrap();
    assert_eq!((&entry["state"], &entry["by"]), (&json!("public"), &json!("陈")));
    assert_eq!(entry["updated_ms"], first["updated_ms"]);

    // 又点了一次，多半是上次没收到回应。
    assert_eq!(place.nod(&doc).await["updated_ms"], got["updated_ms"]);

    let new = place.put("帮助/同步.md", text("5"), Some(&doc)).await;
    let entry = place.becomes(&new, "changed").await;
    assert_eq!((&entry["reasons"], &entry["updated_ms"]), (&json!([]), &got["updated_ms"]));
    let (status, late) = place.call(&new, "publish", json!({"source": doc.hash})).await;
    assert_eq!((status, &late["error"]["code"]), (409, &json!("conflict")), "点的是旧的那一版");
    assert_eq!(place.seen("sync").await.unwrap(), first, "没有再点头，对外还是旧的");
    let seen = place.preview(&new).await;
    assert_eq!((&seen["changed"], &seen["public"]["source"]), (&json!(true), &json!(doc.hash)));
    assert_eq!((&seen["public"]["by"], &seen["public"]["slug"]), (&json!("陈"), &json!("sync")));
    place.nod(&new).await;
    assert!(html(&place.seen("sync").await.unwrap()).contains("每 5 分钟"));

    // 属性去掉，不用再点什么，外面马上没有。
    place.put("帮助/同步.md", "# 多久同步一次\n\n每 5 分钟一次。\n", Some(&new)).await;
    place.disappears("sync").await;
    assert!(place.entry(&doc).await.is_none());
    let (status, got) = place.call(&doc, "publish", json!({"source": place.preview(&doc).await["source"]})).await;
    assert_eq!(status, 400, "属性里没写，点头也不行：{got}");
    assert!(got["error"]["message"].as_str().unwrap().contains("publish: true"));
}

#[tokio::test]
async fn 同一个网址先到先得() {
    let place = Place::new().await;
    let first = place.put("甲.md", wants("slug: same\n", "甲\n"), None).await;
    let second = place.put("乙.md", wants("slug: same\n", "乙\n"), None).await;
    place.becomes(&first, "waiting").await;
    place.becomes(&second, "waiting").await;
    place.nod(&first).await;
    let entry = place.becomes(&second, "blocked").await;
    assert_eq!(entry["reasons"], json!(["网址已经被另一篇用了：same"]));
    let seen = place.preview(&second).await;
    assert_eq!(seen["blocked"], json!(["网址已经被另一篇用了：same"]));
    let (status, got) = place.call(&second, "publish", json!({"source": second.hash})).await;
    assert_eq!((status, &got["error"]["code"]), (409, &json!("conflict")));
    assert!(html(&place.seen("same").await.unwrap()).contains('甲'));

    // 换一个网址就行。公开以后不能再换。
    let form = json!({"source": second.hash, "slug": "another", "group": "别的"});
    let (status, got) = place.call(&second, "publish", form).await;
    assert_eq!((status, &got["slug"]), (200, &json!("another")), "{got}");
    let entry = place.entry(&second).await.unwrap();
    assert_eq!(
        (&entry["slug"], &entry["group"], &entry["state"]),
        (&json!("another"), &json!("别的"), &json!("public"))
    );
    let (status, got) = place.call(&second, "publish", json!({"source": second.hash, "slug": "third"})).await;
    assert_eq!(status, 400, "{got}");
    assert!(got["error"]["message"].as_str().unwrap().contains("还是 another"));

    // 撤下以后再公开，还是原来的网址。
    let (_, got) = place.call(&second, "withdraw", json!({})).await;
    assert_eq!((&got["withdrawn"], &got["outside"]["up_to_date"]), (&json!(true), &json!(true)), "{got}");
    assert!(place.seen("another").await.is_none());
    assert_eq!(place.call(&second, "withdraw", json!({})).await.1["withdrawn"], false, "再撤一次也没关系");
    let entry = place.becomes(&second, "waiting").await;
    assert_eq!(entry["slug"], "another");
    assert_eq!(place.nod(&second).await["slug"], "another");
}

#[tokio::test]
async fn 点头的时候刚好变了就什么都不变() {
    let place = Place::new().await;
    let picture = place.put("图.gif", gif("甲"), None).await;
    let doc = place.put("a.md", wants("slug: a-b\n", "旧的 ![](图.gif)\n"), None).await;
    place.nod(&doc).await;
    let before = place.seen("a-b").await.unwrap();
    let seen = place.preview(&doc).await;

    // 绕过服务端直接改磁盘，也没有扫描过。
    fs::write(place.folder.join("a.md"), wants("slug: a-b\n", "新的 ![](图.gif)\n")).unwrap();
    let form = json!({"source": seen["source"], "attachments": seen["attachments"]});
    let (status, got) = place.call(&doc, "publish", form).await;
    assert_eq!((status, &got["error"]["code"]), (409, &json!("conflict")), "{got}");

    // 原文没变，图片换了，也不是他看到的那一版。
    let seen = place.preview(&doc).await;
    fs::write(place.folder.join("图.gif"), gif("乙")).unwrap();
    let form = json!({"source": seen["source"], "attachments": seen["attachments"]});
    let (status, got) = place.call(&doc, "publish", form).await;
    assert_eq!(status, 409, "{got}");
    assert!(got["error"]["message"].as_str().unwrap().contains("图片"), "{got}");
    assert_eq!(place.seen("a-b").await.unwrap(), before);
    let entry = place.becomes(&doc, "changed").await;
    assert_eq!(entry["reasons"], json!([]));
    assert_ne!(place.nod(&doc).await["updated_ms"], before["updated_ms"]);
    assert_ne!(place.seen("a-b").await.unwrap()["html"], before["html"]);
    let _ = picture;
}

#[tokio::test]
async fn 谁能看谁能点() {
    let place = Place::new().await;
    let host = &place.home.host;
    let (editor, reader) = (place.home.join("林", Role::Editor).await, place.home.join("读者", Role::Reader).await);
    let doc = place.put("a.md", wants("slug: shared\n", "大家的\n"), None).await;
    place.becomes(&doc, "waiting").await;
    let form = || Some(json!({"source": doc.hash}));
    for what in ["preview", "publish", "withdraw"] {
        let (method, body) = if what == "preview" { (Method::GET, None) } else { (Method::POST, form()) };
        let path = place.at(&doc, what);
        assert_eq!(host.call(method.clone(), &path, &reader, body.clone()).await.0, 403, "{what}");
        assert_eq!(host.call(method, &path, "mt_made-up", body).await.0, 401, "{what}");
    }
    assert_eq!(host.call(Method::GET, "/api/articles", &reader, None).await.0, 403);
    assert_eq!(host.call(Method::GET, "/api/articles", "", None).await.0, 401);

    // 林自己的库，管理员也不知道有它。
    let mine = host.post("/api/libraries", &editor, json!({"name": "林的", "private": true})).await;
    let mine = mine["id"].as_str().unwrap();
    let request = host.client.put(format!("{}/api/libraries/{mine}/files/b.md", host.address)).bearer_auth(&editor);
    let request = request.header("if-none-match", "*").body(wants("slug: shared\n", "林的\n"));
    let made: Value = request.send().await.unwrap().json().await.unwrap();
    let count = |list: Value| list.as_array().unwrap().len();
    until("林看得到两篇", || async { (count(host.get("/api/articles", &editor).await) == 2).then_some(()) }).await;
    assert_eq!(count(host.get("/api/articles", &place.home.admin).await), 1);
    let path = |what: &str| format!("/api/articles/{mine}/{}/{what}", made["doc"].as_str().unwrap());
    for (method, what) in [(Method::GET, "preview"), (Method::POST, "publish"), (Method::POST, "withdraw")] {
        let body = (what != "preview").then(|| json!({"source": made["hash"]}));
        let (status, got) = host.call(method, &path(what), &place.home.admin, body).await;
        assert_eq!((status.as_u16(), &got["error"]["message"]), (404, &json!("没有这个库")), "{what}");
    }
    let body = Some(json!({"source": made["hash"]}));
    assert_eq!(host.call(Method::POST, &path("publish"), &editor, body).await.0, 200, "自己的库自己点头");
    assert_eq!(place.becomes(&doc, "blocked").await["reasons"], json!(["网址已经被另一篇用了：shared"]), "不说是谁的");
}

#[tokio::test]
async fn 写成文章公开以后问过的人能知道() {
    let place = &Place::new().await;
    let (host, admin) = (&place.home.host, &place.home.admin);
    let ask = |text: &'static str| async move {
        let form = json!({"text": text, "once": "first-line"});
        place.out.host.post("/api/talks", "", form).await["id"].as_str().unwrap().to_owned()
    };
    let (first, second) = (ask("坚果云专业版多久检查一次").await, ask("专业版是不是快一些").await);
    for talk in [&first, &second] {
        let path = format!("/api/talks/{talk}");
        until("会话取回来了", || async {
            (host.call(Method::GET, &path, admin, None).await.0 == 200).then_some(())
        })
        .await;
    }
    let gap = json!({"question": "坚果云专业版多久检查一次", "locale": "zh-Hans", "talk": first});
    let gap = host.post("/api/gaps", admin, gap).await["id"].as_str().unwrap().to_owned();
    let other = json!({"question": "专业版是不是快一些", "locale": "zh-Hans", "talk": second});
    let other = host.post("/api/gaps", admin, other).await["id"].as_str().unwrap().to_owned();
    host.call(Method::POST, &format!("/api/gaps/{other}/join"), admin, Some(json!({"into": gap}))).await;
    let form = json!({"library": place.library, "path": "帮助/专业版.md", "text": "专业版每 5 分钟检查一次。"});
    let made = host.post(&format!("/api/gaps/{gap}/write"), admin, form).await;
    let doc = Doc { id: made["doc"].as_str().unwrap().into(), hash: made["hash"].as_str().unwrap().into() };
    let draft = place.preview(&doc).await;
    assert_eq!((&draft["wanted"], &draft["title"]), (&json!(false), &json!("坚果云专业版多久检查一次")));

    let doc = place
        .put(
            "帮助/专业版.md",
            wants("slug: pro\ntitle: 专业版多久检查一次\n", "专业版每 5 分钟检查一次。\n"),
            Some(&doc),
        )
        .await;
    let got = place.nod(&doc).await;
    assert_eq!((&got["gaps"], &got["waiting"]), (&json!([gap]), &json!(2)), "{got}");
    assert!(host.get("/api/gaps", admin).await.as_array().unwrap().is_empty());
    let cites = json!([{"slug": got["slug"], "locale": got["locale"]}]);
    let form = json!({"text": "写好了，看这篇。", "cites": cites});
    assert_eq!(host.post(&format!("/api/gaps/{gap}/tell"), admin, form).await["told"], 2);

    // 说没解决的次数记在这一篇头上。
    let rate = json!({"locale": "zh-Hans", "solved": false});
    assert_eq!(place.out.host.call(Method::POST, "/api/articles/pro/rate", "", Some(rate)).await.0, 204);
    until("取回来了", || async { place.entry(&doc).await.filter(|entry| entry["unsolved"] == 1) }).await;
}

#[tokio::test]
async fn 两个人同时要同一个网址只给一个() {
    let place = Place::new().await;
    let mut docs = vec![];
    for i in 0..4 {
        docs.push(place.put(&format!("{i}.md"), wants("slug: same\n", &format!("第 {i} 篇\n")), None).await);
    }
    let nod = |doc: &Doc| {
        let (doc, form) = (doc.clone(), json!({"source": doc.hash}));
        let place = &place;
        async move { place.call(&doc, "publish", form).await.0 }
    };
    let (a, b, c, d) = tokio::join!(nod(&docs[0]), nod(&docs[1]), nod(&docs[2]), nod(&docs[3]));
    let mut got = [a, b, c, d];
    got.sort_unstable();
    assert_eq!(got, [200, 409, 409, 409]);
    let site = place.out.host.get("/api/site", "").await;
    assert_eq!(site["articles"].as_array().unwrap().len(), 1, "{site}");
}

#[tokio::test]
async fn 外面没跟上就照实说() {
    let place = Place::new().await;
    let doc = place.put("a.md", wants("slug: late\n", "晚一点到\n"), None).await;
    let at = place.out.host.address.trim_start_matches("http://").to_owned();
    place.out.host.task.abort();
    let begun = Instant::now();
    let (status, got) = place.call(&doc, "publish", json!({"source": doc.hash})).await;
    assert_eq!((status, &got["outside"]["up_to_date"]), (200, &json!(false)), "{got}");
    assert!(got["outside"]["trouble"].is_string() && begun.elapsed() < Duration::from_secs(15), "{got}");
    assert_eq!(place.entry(&doc).await.unwrap()["state"], "public", "里面已经算公开了，信使会接着推");

    let again = outside_on(place.data[1].path(), &at).await;
    again.outside.use_code(&place.out.code).await.unwrap();
    until("连上以后自己跟上", || async {
        let (status, _) = again.host.call(Method::GET, "/api/articles/late?locale=zh-Hans", "", None).await;
        (status == 200).then_some(())
    })
    .await;
}

#[tokio::test]
async fn 没连着外面时也照实说() {
    let place = Place::new().await;
    let form = Some(json!({"force": true}));
    let (status, got) = place.home.host.call(Method::DELETE, "/api/site/outside", &place.home.admin, form).await;
    assert!(status.is_success(), "{status} {got}");
    let doc = place.put("a.md", wants("slug: alone\n", "还没有外面\n"), None).await;
    let begun = Instant::now();
    let (status, got) = place.call(&doc, "publish", json!({"source": doc.hash})).await;
    assert_eq!((status, &got["outside"]["up_to_date"], &got["outside"]["address"]), (200, &json!(false), &json!(null)));
    assert!(begun.elapsed() < Duration::from_secs(5), "没有外面就不用等");
}
