//! 几位坐席一起接待的时候：互相看得见，不重复回复。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

mod common;

use std::sync::Arc;

use common::ear::{Ear, comes_in, here, log_in, reply, says};
use common::{In, inside, inside_at};
use markio_base::ManualClock;
use markio_server::Role;
use reqwest::Method;
use serde_json::{Value, json};

/// 打开会话时看到的“还有谁在”。
async fn others(home: &In, key: &str, talk: &str) -> Value {
    home.host.get(&format!("/api/talks/{talk}"), key).await["here"].take()
}

#[tokio::test]
async fn 两个坐席看得见对方() {
    let (data, clock) = (tempfile::tempdir().unwrap(), ManualClock::at(1_800_000_000_000));
    let home = inside_at(data.path(), Arc::new(clock.clone())).await;
    let editor = home.join("林", Role::Editor).await;
    comes_in(&home, 1, says("t1", 1, "怎么退款")).await;
    comes_in(&home, 2, says("t2", 1, "怎么开发票")).await;
    let (mut chen, mut lin) = (Ear::open(&home.host, &home.admin).await, Ear::open(&home.host, &editor).await);

    assert_eq!(here(&home, &editor, "t1", false).await, json!([]), "不把自己算进去");
    chen.hears(&["here t1"]).await;
    assert_eq!(others(&home, &home.admin, "t1").await, json!([{"name": "林", "writing": false}]));
    assert_eq!(others(&home, &home.admin, "t2").await, json!([]), "只在他开着的那一段");
    assert_eq!(others(&home, &editor, "t1").await, json!([]));

    assert_eq!(here(&home, &home.admin, "t1", true).await, json!([{"name": "林", "writing": false}]));
    // 林听到的第一件是陈来了，不是自己来了。
    lin.hears(&["here t1"]).await;
    assert_eq!(others(&home, &editor, "t1").await, json!([{"name": "陈", "writing": true}]));

    // 照常报一声，什么都没变，就不吵别人。开始写才说。
    here(&home, &editor, "t1", false).await;
    here(&home, &editor, "t2", false).await;
    here(&home, &editor, "t1", true).await;
    chen.hears(&["here t2", "here t1"]).await;
    assert_eq!(others(&home, &home.admin, "t1").await, json!([{"name": "林", "writing": true}]));

    // 陈一直在报，林没动静了。差一点不算，到了三十秒就算离开，不用谁来问。
    clock.advance(29_999);
    here(&home, &home.admin, "t1", true).await;
    assert_eq!(others(&home, &home.admin, "t1").await, json!([{"name": "林", "writing": true}]));
    clock.advance(1);
    chen.hears(&["here t1", "here t2"]).await;
    assert_eq!(others(&home, &home.admin, "t1").await, json!([]));

    // 关掉会话马上就算离开。再说一遍也没关系。
    here(&home, &editor, "t1", false).await;
    chen.hears(&["here t1"]).await;
    for _ in 0..2 {
        assert_eq!(home.host.call(Method::DELETE, "/api/talks/t1/here", &editor, None).await.0, 204);
    }
    chen.hears(&["here t1"]).await;
    assert_eq!(others(&home, &home.admin, "t1").await, json!([]));
}

#[tokio::test]
async fn 一个人开着两台设备只算一个() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let editor = home.join("林", Role::Editor).await;
    let phone = log_in(&home, "林", "另外测试用的一串够长的密码").await;
    comes_in(&home, 1, says("t1", 1, "怎么退款")).await;
    here(&home, &editor, "t1", true).await;
    here(&home, &phone, "t1", false).await;
    assert_eq!(others(&home, &home.admin, "t1").await, json!([{"name": "林", "writing": true}]), "有一台在写就是在写");
    let leave = home.host.call(Method::DELETE, "/api/talks/t1/here", &editor, None).await;
    assert_eq!(leave.0, 204);
    assert_eq!(others(&home, &home.admin, "t1").await, json!([{"name": "林", "writing": false}]), "手机还开着");
}

#[tokio::test]
async fn 报在哪里要说对() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    comes_in(&home, 1, says("t1", 1, "怎么退款")).await;
    let put = |path: &'static str, body: Option<Value>| home.host.call(Method::PUT, path, &home.admin, body);
    let (status, got) = put("/api/talks/没有/here", Some(json!({"writing": true}))).await;
    assert_eq!((status.as_u16(), &got["error"]["code"]), (404, &json!("not_found")));
    assert_eq!(put("/api/talks/t1/here", Some(json!({}))).await.0, 200, "没说在写就是没在写");
    for bad in [None, Some(json!({"writing": "是"})), Some(json!("乱写"))] {
        let (status, _) = put("/api/talks/t1/here", bad).await;
        assert!(status.is_client_error(), "{status}");
    }
}

#[tokio::test]
async fn 同事先回了就先提醒_看过再决定() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let editor = home.join("林", Role::Editor).await;
    comes_in(&home, 1, says("t1", 1, "怎么退款")).await;
    assert_eq!(reply(&home, &editor, "t1", 1).await.0, 201);

    // 陈打开的时候只有一句，写到一半林已经回了。
    let refused = |got: (u16, Value), why: &str| {
        assert_eq!((got.0, &got.1["error"]["code"]), (409, &json!("conflict")), "{}", got.1);
        let message = got.1["error"]["message"].as_str().unwrap();
        assert!(message.starts_with(why), "{message}");
    };
    refused(reply(&home, &home.admin, "t1", 1).await, "林 已经回复过了。");
    let lines = home.host.get("/api/talks/t1", &home.admin).await["lines"].take();
    assert_eq!(lines.as_array().unwrap().len(), 2, "没有发出去");

    // 看过了，还是要发。
    assert_eq!(reply(&home, &home.admin, "t1", 2).await.0, 201);
    refused(reply(&home, &home.admin, "t1", 2).await, "你已经回复过了。");
    comes_in(&home, 2, says("t1", 2, "谢谢")).await;
    refused(reply(&home, &editor, "t1", 2).await, "陈 已经回复过了，对方也说了新的话。");
    refused(reply(&home, &editor, "t1", 3).await, "对方又说了新的话。");
    refused(reply(&home, &editor, "t1", 9).await, "这段会话和你看到的对不上");

    // 同事写的备注访客看不到，不挡着回复。
    home.host.post("/api/talks/t1/notes", &home.admin, json!({"text": "上次也来过"})).await;
    let (status, line) = reply(&home, &editor, "t1", 4).await;
    assert_eq!((status, &line["n"]), (201, &json!(6)));
}
