//! 写、删、改名：别人的改动不能被盖掉，断在一半不能留下残件。

use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Duration;

use bytes::Bytes;
use markio_base::Code;
use markio_sources::webdav::{Limits, WebDav, WebDavOptions};
use markio_sources::{Expect, Source, Version};

use crate::http::Response;
use crate::server::{Conditions, Dav, Manner, Tags};
use crate::{code, p};

async fn write(source: &WebDav, path: &str, text: &str, expect: Expect<'_>) -> Result<Version, markio_base::Error> {
    source.write(&p(path), Bytes::from(text.to_owned()), expect).await.map(|r| r.version)
}

#[tokio::test]
async fn 同一秒里等长的改动也不会被盖掉() {
    for conditions in [Conditions::Honor, Conditions::Ignore] {
        for tags in [Tags::Strong, Tags::Weak, Tags::None, Tags::Seconds, Tags::Blurred] {
            let dav = Dav::start(Manner { conditions, tags, ..Manner::default() }).await;
            let source = dav.open();
            let ours = write(&source, "茶.md", "我的", Expect::Absent).await.unwrap();
            dav.state.put("茶.md", "他的");
            let what = format!("{conditions:?} {tags:?}");
            assert_eq!(code(write(&source, "茶.md", "新的", Expect::Version(&ours)).await), Code::Conflict, "{what}");
            assert_eq!(code(source.remove(&p("茶.md"), &ours).await), Code::Conflict, "{what}");
            assert_eq!(code(source.rename(&p("茶.md"), &p("酒.md"), &ours).await), Code::Conflict, "{what}");
            assert_eq!(dav.state.get("茶.md").unwrap(), "他的".as_bytes(), "{what}");
            assert_eq!(dav.state.names(), ["茶.md"], "{what}");
        }
    }
}

#[tokio::test]
async fn 很久以后换一个进程接着写() {
    for tags in [Tags::Strong, Tags::Weak, Tags::None, Tags::Seconds, Tags::Blurred] {
        let dav = Dav::start(Manner { tags, ..Manner::default() }).await;
        dav.state.put("茶.md", "一");
        dav.state.tick(60_000);
        let found = dav.open().probe().await.unwrap();
        let version = dav.open().read(&p("茶.md")).await.unwrap().version;
        // 重新启动以后什么都不记得，只有存下来的版本和探测结果。
        let source = dav.open_with(WebDavOptions { findings: Some(found), ..WebDavOptions::default() });
        write(&source, "茶.md", "二", Expect::Version(&version)).await.unwrap();
        assert_eq!(code(write(&source, "茶.md", "三", Expect::Version(&version)).await), Code::Conflict, "{tags:?}");
        assert_eq!(dav.state.get("茶.md").unwrap(), "二".as_bytes(), "{tags:?}");
    }
}

#[tokio::test]
async fn 不看条件的服务器写完就被人盖掉能发现() {
    let dav = Dav::start(Manner { conditions: Conditions::Ignore, ..Manner::default() }).await;
    let source = dav.open();
    source.probe().await.unwrap();
    let state = dav.state.clone();
    dav.fault(move |request, path| {
        (request.method == "PUT").then(|| {
            state.put(path, "别人的");
            Response::new(201)
        })
    });
    assert_eq!(code(write(&source, "茶.md", "我的", Expect::Absent).await), Code::Conflict);
    assert_eq!(dav.state.get("茶.md").unwrap(), "别人的".as_bytes());
}

#[tokio::test]
async fn 上传断在一半连得上就补完() {
    for tags in [Tags::Strong, Tags::None] {
        for exists in [false, true] {
            let dav = Dav::start(Manner { tags, tears: true, ..Manner::default() }).await;
            let source = dav.open();
            source.probe().await.unwrap();
            let old =
                if exists { Some(write(&source, "茶.md", "旧的", Expect::Absent).await.unwrap()) } else { None };
            // 直接往文件里写的服务器，断线以后会留下半截。
            let state = dav.state.clone();
            dav.fault_once(move |request, path| {
                (request.method == "PUT").then(|| {
                    state.put(path, &request.body[..request.body.len() / 2]);
                    Response::hang_up()
                })
            });
            let expect = old.as_ref().map_or(Expect::Absent, Expect::Version);
            let version = write(&source, "茶.md", "这一篇要完整", expect).await.unwrap();
            assert_eq!(dav.state.get("茶.md").unwrap(), "这一篇要完整".as_bytes());
            assert_eq!(source.read(&p("茶.md")).await.unwrap().version, version);
        }
    }
}

/// 上传到一半，只存下前一半，隔一会儿才断线。从此一直连不上。
fn break_midway(dav: &Dav, wait: Duration) {
    let (state, broken) = (dav.state.clone(), AtomicBool::new(false));
    dav.fault(move |request, path| {
        if request.method == "PUT" && !broken.swap(true, Ordering::SeqCst) {
            state.put(path, &request.body[..request.body.len() / 2]);
            return Some(Response { wait, ..Response::hang_up() });
        }
        broken.load(Ordering::SeqCst).then(Response::hang_up)
    });
}

#[tokio::test]
async fn 当时补不完的下次列目录之前补() {
    let new = "一\n二\n三\n四\n";
    for (conditions, tags) in
        [(Conditions::Honor, Tags::Strong), (Conditions::Ignore, Tags::Strong), (Conditions::Ignore, Tags::None)]
    {
        for given_up in [false, true] {
            let dav = Dav::start(Manner { conditions, tags, tears: true, ..Manner::default() }).await;
            let source = dav.open();
            let old = write(&source, "茶.md", "旧的", Expect::Absent).await.unwrap();
            if given_up {
                // 调用方等不及，中途就不要了。
                break_midway(&dav, Duration::from_secs(5));
                let work = write(&source, "茶.md", new, Expect::Version(&old));
                assert!(tokio::time::timeout(Duration::from_millis(300), work).await.is_err());
            } else {
                break_midway(&dav, Duration::ZERO);
                assert_eq!(code(write(&source, "茶.md", new, Expect::Version(&old)).await), Code::Offline);
            }
            assert_eq!(dav.state.get("茶.md").unwrap(), new.as_bytes()[..new.len() / 2]);
            assert_eq!(code(source.list().await), Code::Offline);

            dav.heal();
            let listing = source.list().await.unwrap();
            let what = format!("{conditions:?} {tags:?} {given_up}");
            assert_eq!(dav.state.get("茶.md").unwrap(), new.as_bytes(), "{what}");
            assert_eq!(listing.entries()[0].size, new.len() as u64, "{what}");
            dav.server.forget();
            source.list().await.unwrap();
            assert_eq!(dav.server.count("PUT") + dav.server.count("GET"), 0, "补完就不用再管了：{what}");
        }
    }
}

#[tokio::test]
async fn 不是我们的半截就不去补() {
    let cases = [
        ("根本没传到", None, "一\n"),
        ("后来被人改了", Some("别人的"), "别人的"),
        ("后来被人写完整了", Some("一\n二\n三\n"), "一\n二\n三\n"),
        ("后来有人删掉了结尾", Some("一\n二\n"), "一\n二\n"),
    ];
    for (what, later, left) in cases {
        let dav = Dav::start(Manner { tears: true, ..Manner::default() }).await;
        let source = dav.open();
        let old = write(&source, "茶.md", "一\n", Expect::Absent).await.unwrap();
        match later {
            // 旧的正好是新的开头，看着也像半截。
            None => dav.fault(|_, _| Some(Response::hang_up())),
            Some(_) => break_midway(&dav, Duration::ZERO),
        }
        assert_eq!(code(write(&source, "茶.md", "一\n二\n三\n", Expect::Version(&old)).await), Code::Offline);
        if let Some(text) = later {
            // 过了一分钟，早就不是我们传的那一会儿了。
            dav.state.tick(60_000);
            dav.state.put("茶.md", text);
        }
        dav.heal();
        dav.server.forget();
        source.list().await.unwrap();
        assert_eq!(dav.server.count("PUT"), 0, "{what}");
        assert_eq!(dav.state.get("茶.md").unwrap(), left.as_bytes(), "{what}");
    }
}

#[tokio::test]
async fn 空间满了留下的半截等有空间再补() {
    let dav = Dav::start(Manner { tears: true, ..Manner::default() }).await;
    let source = dav.open();
    source.probe().await.unwrap();
    let state = dav.state.clone();
    dav.fault(move |request, path| {
        (request.method == "PUT").then(|| {
            state.put(path, "");
            Response::new(507)
        })
    });
    assert_eq!(code(write(&source, "茶.md", "水", Expect::Absent).await), Code::TooLarge);
    assert_eq!(source.list().await.unwrap().entries()[0].size, 0, "还是满的，列得出来就好");
    dav.heal();
    source.list().await.unwrap();
    assert_eq!(dav.state.get("茶.md").unwrap(), "水".as_bytes());
}

#[tokio::test]
async fn 回应丢了但其实写成了() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    source.probe().await.unwrap();
    let state = dav.state.clone();
    dav.fault_once(move |request, path| {
        (request.method == "PUT").then(|| {
            state.put(path, request.body.clone());
            Response::hang_up()
        })
    });
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    assert_eq!(source.read(&p("茶.md")).await.unwrap().version, version);
    assert_eq!(dav.server.log().iter().filter(|r| r.body == "水".as_bytes()).count(), 1, "已经写成就不再写一遍");
}

#[tokio::test]
async fn 登录页不算做成了() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    for method in ["PUT", "DELETE", "MOVE", "MKCOL"] {
        dav.fault(move |request, _| (request.method == method).then(Response::login_page));
        let result = match method {
            "PUT" => write(&source, "茶.md", "酒", Expect::Version(&version)).await.map(drop),
            "DELETE" => source.remove(&p("茶.md"), &version).await,
            "MOVE" => source.rename(&p("茶.md"), &p("酒.md"), &version).await.map(drop),
            _ => write(&source, "新的/茶.md", "水", Expect::Absent).await.map(drop),
        };
        assert_eq!(code(result), Code::Corrupt, "{method}");
        assert_eq!(dav.state.names(), ["茶.md"], "{method}");
        assert_eq!(dav.state.get("茶.md").unwrap(), "水".as_bytes(), "{method}");
    }

    // 其实写成了，只是回应古怪：读回来对得上就算。
    let state = dav.state.clone();
    dav.fault_once(move |request, path| {
        (request.method == "PUT").then(|| {
            state.dispatch(request, path);
            Response::login_page()
        })
    });
    let version = write(&source, "茶.md", "酒", Expect::Version(&version)).await.unwrap();
    assert_eq!(source.read(&p("茶.md")).await.unwrap().version, version);
}

#[tokio::test]
async fn 断线以后那里是别人的内容就不去动() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    source.probe().await.unwrap();
    let state = dav.state.clone();
    dav.fault_once(move |request, path| {
        (request.method == "PUT").then(|| {
            state.put(path, "别人的");
            Response::hang_up()
        })
    });
    let result = write(&source, "茶.md", "我的内容", Expect::Absent).await;
    assert_eq!(code(result), Code::Conflict, "说清楚是撞上了别人，引擎才会去合并");
    assert_eq!(dav.state.get("茶.md").unwrap(), "别人的".as_bytes());

    dav.fault(|_, _| Some(Response::hang_up()));
    assert_eq!(code(write(&source, "酒.md", "水", Expect::Absent).await), Code::Offline);
}

#[tokio::test]
async fn 不留半截的服务器上别人删掉结尾不会被盖回来() {
    let (whole, shorter) = ("一\n二\n三\n四\n", "一\n二\n");
    for conditions in [Conditions::Honor, Conditions::Ignore] {
        let dav = Dav::start(Manner { conditions, ..Manner::default() }).await;
        let source = dav.open();
        let old = write(&source, "茶.md", "旧的", Expect::Absent).await.unwrap();
        let state = dav.state.clone();
        // 我们的没有送到。就在这一会儿，别的设备写了一份，正好是我们这份的开头。
        dav.fault_once(move |request, path| {
            (request.method == "PUT").then(|| {
                state.put(path, shorter);
                Response::hang_up()
            })
        });
        let result = write(&source, "茶.md", whole, Expect::Version(&old)).await;
        assert_eq!(code(result), Code::Conflict, "{conditions:?}");
        dav.server.forget();
        source.list().await.unwrap();
        assert_eq!(dav.server.count("PUT"), 0, "{conditions:?}");
        assert_eq!(dav.state.get("茶.md").unwrap(), shorter.as_bytes(), "{conditions:?}");
    }
}

#[tokio::test]
async fn 上级文件夹逐层建好而且不重复建() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    source.probe().await.unwrap();
    write(&source, "一/二/三/茶.md", "水", Expect::Absent).await.unwrap();
    assert_eq!(dav.server.count("MKCOL"), 3);
    write(&source, "一/二/三/酒.md", "水", Expect::Absent).await.unwrap();
    assert_eq!(dav.server.count("MKCOL"), 3, "刚建过的不用再建");

    // 换一个什么都不记得的，已经存在的文件夹回 405，不算错。
    write(&dav.open(), "一/二/四/茶.md", "水", Expect::Absent).await.unwrap();

    // 列过目录就知道哪些文件夹在。后来被别人删了，也能重新建。
    source.list().await.unwrap();
    dav.server.forget();
    write(&source, "一/二/四/酒.md", "水", Expect::Absent).await.unwrap();
    assert_eq!(dav.server.count("MKCOL"), 0);
    dav.state.drop_folder("一");
    write(&source, "一/二/三/茶.md", "又来", Expect::Absent).await.unwrap();
    assert_eq!(dav.state.get("一/二/三/茶.md").unwrap(), "又来".as_bytes());
}

#[tokio::test]
async fn 根目录不见了不会自己建一个空的() {
    let dav = Dav::start(Manner::default()).await;
    let address = format!("{}还没有/深处/", dav.address());
    let source = WebDav::open(&address, dav.auth(), WebDavOptions::default()).unwrap();
    assert_eq!(code(source.list().await), Code::NotFound);
    assert_eq!(code(source.capabilities().await), Code::NotFound);
    assert_eq!(code(write(&source, "茶.md", "水", Expect::Absent).await), Code::NotFound);
    assert_eq!(dav.server.count("MKCOL") + dav.server.count("PUT"), 0);

    assert_eq!(code(source.create_root().await), Code::NotFound, "上一级也不在");
    let address = format!("{}还没有/", dav.address());
    let source = WebDav::open(&address, dav.auth(), WebDavOptions::default()).unwrap();
    source.create_root().await.unwrap();
    assert!(source.list().await.unwrap().complete().is_some());
    dav.server.forget();
    source.create_root().await.unwrap();
    assert_eq!(dav.server.count("MKCOL"), 0, "已经有了就什么都不做");
}

#[tokio::test]
async fn 文件夹占着的名字不能写也不会被整个删掉() {
    for conditions in [Conditions::Honor, Conditions::Ignore] {
        let dav = Dav::start(Manner { conditions, ..Manner::default() }).await;
        dav.state.put("茶/水.md", "x");
        let source = dav.open();
        let version = write(&source, "酒.md", "y", Expect::Absent).await.unwrap();
        for expect in [Expect::Absent, Expect::Version(&version)] {
            assert_eq!(code(write(&source, "茶", "z", expect).await), Code::Conflict, "{conditions:?}");
        }
        assert_eq!(code(source.remove(&p("茶"), &version).await), Code::Conflict, "{conditions:?}");
        assert_eq!(dav.state.names(), ["茶/水.md", "酒.md"]);
    }
}

#[tokio::test]
async fn 服务器的各种拒绝都说得清() {
    let wait = |status| Response::new(status).header("retry-after", "60");
    let cases = [
        (Response::new(401), Code::Unauthorized),
        (Response::new(403), Code::Forbidden),
        (Response::new(413), Code::TooLarge),
        (Response::new(423), Code::Conflict),
        (wait(429), Code::RateLimited),
        (wait(503), Code::RateLimited),
        (Response::new(500), Code::Offline),
        (Response::new(507), Code::TooLarge),
        (Response::new(302).header("location", "/elsewhere"), Code::Corrupt),
    ];
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    for (refusal, expected) in cases {
        let status = refusal.status;
        dav.fault(move |request, _| {
            matches!(request.method.as_str(), "PUT" | "DELETE" | "MOVE").then(|| refusal.clone())
        });
        let result = write(&source, "茶.md", "机密的正文", Expect::Version(&version)).await;
        let error = result.unwrap_err();
        assert_eq!(error.code(), expected, "写 {status}");
        assert!(!error.to_string().contains("机密"));
        assert_eq!(error.retry_after(), (expected == Code::RateLimited).then_some(Duration::from_secs(60)));
        assert_eq!(code(source.remove(&p("茶.md"), &version).await), expected, "删 {status}");
        assert_eq!(code(source.rename(&p("茶.md"), &p("酒.md"), &version).await), expected, "改名 {status}");
    }
    dav.heal();
    assert_eq!(dav.state.get("茶.md").unwrap(), "水".as_bytes());
}

#[tokio::test]
async fn 太大的不发出去() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open_limited(Limits { max_file: 100, ..Limits::default() });
    source.probe().await.unwrap();
    dav.server.forget();
    let result = source.write(&p("大.bin"), vec![0; 101].into(), Expect::Absent).await;
    assert_eq!(code(result), Code::TooLarge);
    assert!(dav.server.log().is_empty());
}

#[tokio::test]
async fn 删到一半没删掉的不算删掉() {
    let dav = Dav::start(Manner::default()).await;
    let source = dav.open();
    let version = write(&source, "茶.md", "水", Expect::Absent).await.unwrap();
    let body = "<D:multistatus xmlns:D=\"DAV:\"><D:response><D:href>/x</D:href>\
                <D:status>HTTP/1.1 423 Locked</D:status></D:response></D:multistatus>";
    dav.fault(move |request, _| (request.method == "DELETE").then(|| Response::new(207).body(body)));
    assert_eq!(code(source.remove(&p("茶.md"), &version).await), Code::Forbidden);
    dav.heal();
    source.remove(&p("茶.md"), &version).await.unwrap();
    assert!(dav.state.names().is_empty());
}

#[tokio::test]
async fn 不分大小写的服务器上只改大小写() {
    let dav = Dav::start(Manner { folds_case: true, ..Manner::default() }).await;
    let source = dav.open();
    assert!(source.capabilities().await.unwrap().folds_case);
    let version = write(&source, "Tea.md", "水", Expect::Absent).await.unwrap();
    let moved = source.rename(&p("Tea.md"), &p("tea.md"), &version).await.unwrap();
    assert_eq!(dav.state.names(), ["tea.md"]);
    let got = source.read(&p("tea.md")).await.unwrap();
    assert_eq!((&got.bytes[..], got.version), ("水".as_bytes(), moved.version.clone()));

    // 第二步没走成，要退回原来的名字，不能把文件丢在中间名字上。
    dav.fault_once(|request, path| (request.method == "MOVE" && path.contains("改名中")).then(|| Response::new(403)));
    assert_eq!(code(source.rename(&p("tea.md"), &p("TEA.md"), &moved.version).await), Code::Forbidden);
    assert_eq!(dav.state.names(), ["tea.md"]);
}
