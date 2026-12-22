//! 脾气各不相同的服务器，都要守同一份契约。

use markio_sources::testing::contract;
use markio_sources::webdav::{Auth, Secret, WebDav, WebDavOptions};
use markio_sources::{Source, WriteSafety};

use crate::server::{Conditions, Dav, Href, Login, Manner, Tags};

async fn keeps(dav: &Dav, safety: WriteSafety) {
    let source = dav.open();
    assert_eq!(source.capabilities().await.unwrap().write, safety);
    assert!(dav.state.names().is_empty(), "探测用的临时文件没有收走");
    contract::run(&source).await;
}

async fn all_keep(manners: impl IntoIterator<Item = Manner>, safety: WriteSafety) {
    for manner in manners {
        eprintln!("{manner:?}");
        keeps(&Dav::start(manner).await, safety).await;
    }
}

#[tokio::test]
async fn 严格检查条件的服务器() {
    let quiet = Manner { put_tag: false, ..Manner::default() };
    all_keep([Manner::default(), quiet], WriteSafety::Atomic).await;
}

#[tokio::test]
async fn 不看条件就覆盖的服务器() {
    let tags = [Tags::Strong, Tags::Weak, Tags::None, Tags::Seconds, Tags::Blurred];
    let manners = tags.map(|tags| Manner { conditions: Conditions::Ignore, tags, ..Manner::default() });
    all_keep(manners, WriteSafety::CompareThenWrite).await;
}

#[tokio::test]
async fn 标记靠不住的服务器() {
    let tags = [Tags::Weak, Tags::None, Tags::Seconds, Tags::Blurred];
    all_keep(tags.map(|tags| Manner { tags, ..Manner::default() }), WriteSafety::CompareThenWrite).await;
}

#[tokio::test]
async fn 连对的条件也拒绝的服务器() {
    let tags = [Tags::Strong, Tags::None];
    let manners = tags.map(|tags| Manner { conditions: Conditions::RefuseAll, tags, ..Manner::default() });
    all_keep(manners, WriteSafety::CompareThenWrite).await;
}

#[tokio::test]
async fn 刚写完只给弱标记过一秒才转强的服务器() {
    all_keep([Manner { tags: Tags::WarmsUp, put_tag: false, ..Manner::default() }], WriteSafety::Atomic).await;
}

#[tokio::test]
async fn 回应的写法各不相同() {
    let hrefs = [Href::Full, Href::Raw, Href::Lower, Href::Behind];
    all_keep(hrefs.map(|href| Manner { href, ..Manner::default() }), WriteSafety::Atomic).await;
}

#[tokio::test]
async fn 一次只列两个要翻页的服务器() {
    all_keep([Manner { page: Some(2), ..Manner::default() }], WriteSafety::Atomic).await;
}

#[tokio::test]
async fn 改名各有各的毛病的服务器() {
    let manners = [
        Manner { moves: false, ..Manner::default() },
        Manner { honors_overwrite: false, ..Manner::default() },
        Manner { folds_case: true, ..Manner::default() },
    ];
    all_keep(manners, WriteSafety::Atomic).await;
    let blind = Manner { honors_overwrite: false, tags: Tags::None, ..Manner::default() };
    all_keep([blind], WriteSafety::CompareThenWrite).await;
}

#[tokio::test]
async fn 内容放在另一台机器上的服务器() {
    for tags in [Tags::Strong, Tags::None] {
        let (dav, depot) = Dav::start_with_depot(Manner { tags, login: Login::Basic, ..Manner::default() }).await;
        let safety = if tags == Tags::Strong { WriteSafety::Atomic } else { WriteSafety::CompareThenWrite };
        keeps(&dav, safety).await;
        assert!(depot.count("GET") > 0);
        assert!(depot.log().iter().all(|r| r.header("authorization").is_none()), "密码带去了别的机器");
    }
}

#[tokio::test]
async fn 要登录的服务器() {
    let manners = [
        Manner { login: Login::Basic, ..Manner::default() },
        Manner { login: Login::Bearer, ..Manner::default() },
        Manner { login: Login::Md5, nonce_uses: 5, ..Manner::default() },
        Manner { login: Login::Sha256, nonce_uses: 5, ..Manner::default() },
    ];
    all_keep(manners, WriteSafety::Atomic).await;
}

/// 对着真的服务器跑同一份契约，平时不跑。地址要指向一个空的、可以随便写的文件夹，跑完
/// 留下的文件不收拾。
#[tokio::test]
#[ignore = "要先设好 MARKIO_DAV_ADDRESS、MARKIO_DAV_USER、MARKIO_DAV_PASSWORD"]
async fn 真的服务器() {
    let var = |name: &str| std::env::var(name).unwrap_or_else(|_| panic!("没有设置 {name}"));
    let auth = Auth::Password { user: var("MARKIO_DAV_USER"), password: Secret::new(var("MARKIO_DAV_PASSWORD")) };
    let options = WebDavOptions { allow_insecure_http: true, ..WebDavOptions::default() };
    let source = WebDav::open(&var("MARKIO_DAV_ADDRESS"), auth, options).unwrap();
    eprintln!("{:?}", source.probe().await.unwrap());
    contract::run(&source).await;
}
