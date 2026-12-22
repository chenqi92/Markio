//! 后台跟着文档：重启以后接着来，磁盘没接上时不乱撤，删掉和排除的马上撤。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

mod common;

use std::fs;
use std::time::{Duration, Instant};

use common::place::{Place, gif, html, wants};
use common::until;
use serde_json::json;

#[tokio::test]
async fn 重启以后接着来() {
    let place = Place::new().await;
    let stays = place.put("留着.md", wants("slug: stays\n", "留着\n"), None).await;
    let goes = place.put("要撤.md", wants("slug: goes\n", "要撤\n"), None).await;
    place.nod(&stays).await;
    place.nod(&goes).await;
    let before = place.seen("stays").await.unwrap();

    let stopped = place.stop();
    // 停着的时候，有人直接在磁盘上改了。
    fs::write(stopped.2.join("要撤.md"), "不想公开了\n").unwrap();
    fs::write(stopped.2.join("新的.md"), wants("slug: fresh\n", "新的\n")).unwrap();
    let place = Place::start(stopped).await;
    place.disappears("goes").await;
    assert_eq!(place.seen("stays").await.unwrap(), before);
    assert_eq!(place.becomes(&stays, "public").await["by"], "陈");
    until("新的在等着点头", || async {
        place.list().await.into_iter().find(|entry| entry["slug"] == "fresh" && entry["state"] == "waiting")
    })
    .await;
}

#[tokio::test]
async fn 磁盘没接上时不撤() {
    let place = Place::new().await;
    let doc = place.put("a.md", wants("slug: kept\n", "一直在\n"), None).await;
    for i in 0..4 {
        place.put(&format!("{i}.md"), format!("第 {i} 篇\n"), None).await;
    }
    place.nod(&doc).await;

    // 盘掉了，挂载点还在，里面是空的。
    let away = place.folder.with_extension("away");
    fs::rename(&place.folder, &away).unwrap();
    fs::create_dir(&place.folder).unwrap();
    let health = place.scan().await;
    assert_eq!((&health["complete"], health["missing"].as_array().unwrap().len()), (&json!(false), 5), "{health}");
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert!(place.seen("kept").await.is_some(), "等着人确认的时候不算删除");
    assert_eq!(place.entry(&doc).await.unwrap()["state"], "public");

    // 重启的时候连文件夹都没有。
    fs::remove_dir(&place.folder).unwrap();
    let place = Place::start(place.stop()).await;
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert!(place.seen("kept").await.is_some());
    assert_eq!(place.entry(&doc).await.unwrap()["state"], "public", "盘没接上，清单里还看得到");
    let (status, got) = place.call(&doc, "preview", json!({})).await;
    assert_eq!(status, 503, "{got}");
    let (status, got) = place.call(&doc, "withdraw", json!({})).await;
    assert_eq!((status, &got["withdrawn"]), (200, &json!(true)), "想撤的话，不用等盘接上：{got}");
    assert!(place.seen("kept").await.is_none());

    // 接上以后，还是想公开的样子，等人点头。
    fs::rename(&away, &place.folder).unwrap();
    let place = Place::start(place.stop()).await;
    place.becomes(&doc, "waiting").await;
    place.nod(&doc).await;

    // 真的删了一大批，确认以后才撤。
    for entry in fs::read_dir(&place.folder).unwrap() {
        fs::remove_file(entry.unwrap().path()).unwrap();
    }
    place.scan().await;
    tokio::time::sleep(Duration::from_millis(300)).await;
    assert!(place.seen("kept").await.is_some());
    let accept = format!("/api/libraries/{}/missing/accept", place.library);
    assert_eq!(place.home.host.post(&accept, &place.home.admin, json!({})).await["removed"], 5);
    place.disappears("kept").await;
}

#[tokio::test]
async fn 删掉和排除的马上撤下改名的不受影响() {
    let place = Place::new().await;
    let gone = place.put("删掉.md", wants("slug: gone\n", "甲\n"), None).await;
    let hidden = place.put("草稿/藏起来.md", wants("slug: hidden\n", "乙\n"), None).await;
    let moved = place.put("旧名字.md", wants("slug: moved\n", "丙\n"), None).await;
    let retyped = place.put("不是文档了.md", wants("slug: retyped\n", "丁\n"), None).await;
    let links = place.put("目录.md", wants("slug: index-page\n", "[[删掉]] [[旧名字]]\n"), None).await;
    for i in 0..6 {
        place.put(&format!("{i}.md"), format!("第 {i} 篇\n"), None).await;
    }
    for doc in [&gone, &hidden, &moved, &retyped, &links] {
        place.nod(doc).await;
    }
    place.rename("旧名字.md", "新/名字.md", &moved).await;
    let entry = until("记下新的位置", || async {
        place.entry(&moved).await.filter(|entry| entry["path"] == "新/名字.md")
    })
    .await;
    assert_eq!(entry["state"], "public", "改名不算改内容");
    place.rename("不是文档了.md", "不是文档了.txt", &retyped).await;
    place.disappears("retyped").await;

    place.remove("删掉.md", &gone).await;
    place.disappears("gone").await;
    let page = place.seen("index-page").await.unwrap();
    assert!(!html(&page).contains("/a/gone") && html(&page).contains("/a/moved"), "改过名的那篇还点得开：{page}");

    // 不用等定时扫描。
    place.put(".markioignore", "草稿/\n", None).await;
    place.disappears("hidden").await;
    assert!(place.seen("moved").await.is_some());
    assert_eq!(place.list().await.len(), 2);
}

/// 数据库从备份恢复过，或者停着的时候被动过，记着的位置就接不上了。
#[tokio::test]
async fn 接不上的时候从头看一遍() {
    let place = Place::new().await;
    let stays = place.put("留着.md", wants("slug: stays\n", "留着\n"), None).await;
    let lost = place.put("没了.md", wants("slug: lost\n", "没了\n"), None).await;
    place.nod(&stays).await;
    place.nod(&lost).await;
    until("都看过了", || async { (place.list().await.len() == 2).then_some(()) }).await;
    let stopped = place.stop();
    fs::remove_file(stopped.2.join("没了.md")).unwrap();
    let db = rusqlite::Connection::open(stopped.3[0].path().join("markio.db")).unwrap();
    db.execute("DELETE FROM file WHERE path = '没了.md'", []).unwrap();
    assert_eq!(db.execute("UPDATE watched SET at = '999-abc'", []).unwrap(), 1);
    drop(db);
    let place = Place::start(stopped).await;
    place.disappears("lost").await;
    assert_eq!(place.becomes(&stays, "public").await["by"], "陈");
    assert_eq!(place.list().await.len(), 1);
}

#[tokio::test]
async fn 图片一时读不出来过一会儿再看() {
    let place = Place::new().await;
    place.put("图.gif", gif("甲"), None).await;
    let kept = place.folder.join("图.gif");
    let away = place.folder.with_file_name("挪开的.gif");
    fs::rename(&kept, &away).unwrap();
    fs::create_dir(&kept).unwrap();
    let doc = place.put("a.md", wants("slug: slow\n", "![](图.gif)\n"), None).await;
    let other = place.put("b.md", wants("slug: other\n", "后面的不受耽误\n"), None).await;
    let entry = place.becomes(&doc, "blocked").await;
    assert_eq!(entry["reasons"], json!(["图.gif：现在读不出来，过一会儿再看"]));
    place.becomes(&other, "waiting").await;
    fs::remove_dir(&kept).unwrap();
    fs::rename(&away, &kept).unwrap();
    place.becomes(&doc, "waiting").await;
}

#[tokio::test]
async fn 几千篇的库也看得过来不耽误别人() {
    let place = Place::new().await;
    let stopped = place.stop();
    for i in 0..2_500 {
        let text =
            if i % 500 == 0 { wants(&format!("slug: doc-{i}\n"), "想公开\n") } else { format!("# 第 {i} 篇\n") };
        let folder = stopped.2.join(format!("{}", i % 20));
        fs::create_dir_all(&folder).unwrap();
        fs::write(folder.join(format!("{i}.md")), text).unwrap();
    }
    let place = Place::start(stopped).await;
    until("先看完一遍", || async { (place.list().await.len() == 5).then_some(()) }).await;

    // 起的时候登录很慢，登录完已经看完了。所以全忘掉，另起一个从头看，一边看一边问。
    let db = rusqlite::Connection::open(place.data[0].path().join("markio.db")).unwrap();
    db.execute_batch("DELETE FROM watched; DELETE FROM wanted;").unwrap();
    let again = tokio::spawn(place.home.inside.publisher.clone().run());
    let (begun, mut asked) = (Instant::now(), 0);
    loop {
        let count = place.list().await.len();
        asked += 1;
        if count == 5 {
            break;
        }
        assert!(begun.elapsed() < Duration::from_secs(60), "才看到 {count} 篇");
    }
    again.abort();
    // 要是一口气看完才放手，只来得及问一两次。平常能问上百次。
    assert!(asked > 10, "看了 {:?}，这会儿只答了 {asked} 次", begun.elapsed());
}
