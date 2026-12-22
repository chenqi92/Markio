//! 系统里配着代理的时候。

use std::process::Command;

use markio_sources::Source;

use crate::http::{Response, Server};
use crate::server::{Dav, Login, Manner};

const INSIDE: &str = "MARKIO_TEST_BEHIND_PROXY";

/// 连本机允许不加密，理由是内容不出这台机器。交给代理就不成立了，密码会明文送出去。
///
/// 环境变量一改，同一个进程里别的测试也会受影响，所以另起一个进程来跑。
#[tokio::test]
async fn 连本机不经过代理() {
    if std::env::var_os(INSIDE).is_some() {
        let dav = Dav::start(Manner { login: Login::Basic, ..Manner::default() }).await;
        dav.state.put("茶.md", "水");
        assert_eq!(dav.open().list().await.unwrap().entries().len(), 1);
        return;
    }
    let proxy = Server::start(|_| Response::new(502)).await;
    let mut again = Command::new(std::env::current_exe().unwrap());
    again.args(["--exact", "proxy::连本机不经过代理"]).env(INSIDE, "1");
    for name in ["http_proxy", "all_proxy", "ALL_PROXY"] {
        again.env(name, proxy.origin());
    }
    for name in ["no_proxy", "NO_PROXY"] {
        again.env_remove(name);
    }
    let done = tokio::task::spawn_blocking(move || again.output()).await.unwrap().unwrap();
    assert!(proxy.log().is_empty(), "代理收到了 {} 个请求", proxy.log().len());
    let said = String::from_utf8_lossy(&done.stdout);
    assert!(done.status.success() && said.contains("1 passed"), "{said}");
}
