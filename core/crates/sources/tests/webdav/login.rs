//! 登录：密码只给用户填的那个地址，能不上路就不上路。

use markio_base::Code;
use markio_sources::Source;
use markio_sources::webdav::{Auth, Secret, WebDav, WebDavOptions};

use crate::http::{Response, Server};
use crate::p;
use crate::server::{Dav, Login, Manner, PASSWORD, USER};

#[tokio::test]
async fn 密码不对时不会反复去试() {
    for login in [Login::Basic, Login::Md5, Login::Sha256] {
        let dav = Dav::start(Manner { login, ..Manner::default() }).await;
        let auth = Auth::Password { user: USER.into(), password: Secret::new("错的密码") };
        let source = WebDav::open(&dav.address(), auth, WebDavOptions::default()).unwrap();
        let error = source.list().await.unwrap_err();
        assert_eq!(error.code(), Code::Unauthorized, "{login:?}");
        assert!(!error.to_string().contains("错的密码"));
        assert_eq!(dav.server.log().iter().filter(|r| r.header("authorization").is_some()).count(), 1, "{login:?}");
    }
}

#[tokio::test]
async fn 肯用摘要登录的密码就不上路() {
    for login in [Login::Md5, Login::Sha256] {
        let dav = Dav::start(Manner { login, nonce_uses: 3, ..Manner::default() }).await;
        dav.state.put("一/二/茶.md", "水");
        let source = dav.open();
        source.list().await.unwrap();
        source.read(&p("一/二/茶.md")).await.unwrap();
        source.probe().await.unwrap();
        let sent: Vec<String> =
            dav.server.log().iter().filter_map(|r| r.header("authorization").map(str::to_owned)).collect();
        assert!(!sent.is_empty() && sent.iter().all(|a| a.starts_with("Digest ")), "{login:?}");
        assert!(sent.iter().all(|a| !a.contains(PASSWORD)));
    }
}

#[tokio::test]
async fn 没弄清怎么登录就不交密码() {
    for odd in [Response::new(502), Response::new(503), Response::login_page()] {
        let dav = Dav::start(Manner { login: Login::Md5, ..Manner::default() }).await;
        dav.fault_once(move |_, _| Some(odd.clone()));
        let source = dav.open();
        assert!(source.list().await.is_err());
        source.list().await.unwrap();
        let sent = dav.server.log();
        assert!(sent.iter().filter_map(|r| r.header("authorization")).all(|a| a.starts_with("Digest ")));
    }
}

#[tokio::test]
async fn 要去别处登录的一开始就停下() {
    let elsewhere = Server::start(|_| Response::new(200).body("<html>登录</html>")).await;
    let to = format!("{}/sso", elsewhere.origin());
    let dav = Dav::start(Manner::default()).await;
    dav.fault(move |_, _| Some(Response::new(302).header("location", to.clone())));
    let auth = Auth::Password { user: USER.into(), password: Secret::new(PASSWORD) };
    let error = WebDav::open(&dav.address(), auth, WebDavOptions::default()).unwrap().list().await.unwrap_err();
    assert_eq!(error.code(), Code::Invalid);
    assert!(error.message().contains(&elsewhere.origin()), "要告诉用户去了哪里：{error}");
    assert!(elsewhere.log().is_empty());
    assert!(dav.server.log().iter().all(|r| r.header("authorization").is_none()), "还没弄清楚就先把密码给出去了");
}

#[tokio::test]
async fn 不支持的登录方式说清楚() {
    let server = Server::start(|_| {
        Response::new(401).header("www-authenticate", "Negotiate").header("www-authenticate", "NTLM")
    })
    .await;
    let auth = Auth::Password { user: USER.into(), password: Secret::new(PASSWORD) };
    let source = WebDav::open(&server.origin(), auth, WebDavOptions::default()).unwrap();
    let error = source.list().await.unwrap_err();
    assert_eq!(error.code(), Code::Unsupported);
    assert!(error.message().contains("NTLM"));
}

#[tokio::test]
async fn 密码和令牌哪里都看不到() {
    let dav = Dav::start(Manner { login: Login::Bearer, ..Manner::default() }).await;
    let auths = [
        Auth::Password { user: USER.into(), password: Secret::new(PASSWORD) },
        Auth::Bearer { account: USER.into(), token: Secret::new("令牌abc") },
    ];
    for auth in auths {
        let source = WebDav::open(&dav.address(), auth.clone(), WebDavOptions::default()).unwrap();
        let error = source.list().await.unwrap_err();
        let all = format!("{auth:?} {source:?} {error:?} {error} {}", source.fingerprint());
        assert!(!all.contains(PASSWORD) && !all.contains("令牌abc"), "{all}");
        assert!(source.fingerprint().contains(USER), "换了账号要认得出是另一个地方");
    }
}
