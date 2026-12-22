//! 公开出去的内容：图片去掉信息，链接跟着变，不能公开的说清楚原因。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

mod common;

use base64::Engine as _;
use base64::engine::general_purpose::STANDARD;
use common::place::{DOT, Doc, Place, gif, has, html, photo, wants};
use common::until;
use reqwest::Method;
use serde_json::{Value, json};

#[tokio::test]
async fn 只换了图片也算有改动() {
    let place = Place::new().await;
    let picture = place.put("图/示意.gif", gif("甲"), None).await;
    let doc = place.put("a.md", wants("slug: one\n", "![[示意.gif]]\n"), None).await;
    let other = place.put("b.md", wants("slug: two\n", "没有图\n"), None).await;
    let early = place.put("c.md", wants("slug: three\n", "![](晚点再传.gif)\n"), None).await;
    for one in [&doc, &other, &early] {
        place.nod(one).await;
    }
    place.put("图/示意.gif", gif("乙"), Some(&picture)).await;
    place.put("晚点再传.gif", gif("丙"), None).await;
    place.becomes(&doc, "changed").await;
    place.becomes(&early, "changed").await;
    assert_eq!(place.entry(&other).await.unwrap()["state"], "public", "没用到的不受影响");
}

#[tokio::test]
async fn 照片公开出去没有拍摄地点方向还在() {
    let place = Place::new().await;
    place.put("图/照片.jpg", photo(), None).await;
    let body = "![[照片.jpg]] ![](图/照片.jpg) [原图](/图/照片.jpg)\n\n![](data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH+BnNlY3JldAAsAAAAAAEAAQAAAgJEAQA7)\n";
    let doc = place.put("a.md", wants("slug: photo\n", body), None).await;
    let seen = place.preview(&doc).await;
    let files = seen["files"].as_array().unwrap();
    assert_eq!(files.len(), 2, "{seen}");
    assert_eq!(
        (&files[0]["path"], &files[0]["kind"], &files[0]["cleaned"]),
        (&json!("图/照片.jpg"), &json!("jpeg"), &json!(true))
    );
    assert_eq!(
        (&files[1]["path"], &files[1]["kind"], &files[1]["cleaned"]),
        (&json!(null), &json!("gif"), &json!(true))
    );
    let inline = files[1]["data"].as_str().unwrap().strip_prefix("data:image/gif;base64,").unwrap();
    assert!(!has(&STANDARD.decode(inline).unwrap(), b"secret"), "预览里就已经去掉了");

    place.nod(&doc).await;
    let page = place.seen("photo").await.unwrap();
    let address = files[0]["address"].as_str().unwrap();
    assert_eq!(html(&page).matches(address).count(), 3, "{page}");
    assert!(html(&page).contains(files[1]["address"].as_str().unwrap()) && !html(&page).contains("data:"));
    let public = place.file(address).await.unwrap();
    for secret in [&b"Canon"[..], b"GPS", b"31.2304"] {
        assert!(has(&photo(), secret) && !has(&public, secret));
    }
    assert!(has(&public, b"\x01\x12\0\x03\0\0\0\x01\0\x06"), "方向还在");
    assert!(public.ends_with(&STANDARD.decode(DOT).unwrap()[2..]), "画面一个字节没改");
    let original = format!("{}/api/libraries/{}/files/图/照片.jpg", place.home.host.address, place.library);
    let original = place.home.host.client.get(original).bearer_auth(&place.home.admin).send().await.unwrap();
    assert_eq!(original.bytes().await.unwrap(), photo(), "库里的原图不动");

    place.call(&doc, "withdraw", json!({})).await;
    assert!(place.file(address).await.is_none(), "撤下以后，知道地址也打不开");
}

#[tokio::test]
async fn 链接跟着那一篇变成能点或者不能点() {
    let place = Place::new().await;
    let text = "见 [[帮助/乙]]、[第二节](帮助/乙.md#第二节)、[[内部/工资表]]、[那份名单](内部/名单.xlsx)、[[写丢了]]、[[#没有这节]]、[[#标题]]。\n\n## 标题\n\n![图](没有.png)\n";
    place.put("内部/工资表.md", "# 金丝雀工资表\n", None).await;
    place.put("内部/名单.xlsx", "x", None).await;
    let to =
        place.put("帮助/乙.md", wants("slug: yi\ntitle: 乙的题目\n", "回到 [[甲]]\n\n## 第二节\n\n内容\n"), None).await;
    let from = place.put("甲.md", wants("slug: jia\n", text), None).await;

    let reach = |seen: &Value| -> Vec<(String, String)> {
        let links = seen["links"].as_array().unwrap().iter();
        links.map(|l| (l["target"].as_str().unwrap().to_owned(), l["state"].as_str().unwrap().to_owned())).collect()
    };
    let expected = |yi: &str| {
        [
            ("帮助/乙", yi),
            ("帮助/乙.md", yi),
            ("内部/工资表", "internal"),
            ("内部/名单.xlsx", "internal"),
            ("写丢了", "broken"),
            ("", "broken"),
            ("没有.png", "broken"),
        ]
        .map(|(target, state)| (target.to_owned(), state.to_owned()))
    };
    let seen = place.preview(&from).await;
    assert_eq!(reach(&seen), expected("internal"));
    assert_eq!(
        (&seen["links"][2]["path"], &seen["links"][5]["anchor"]),
        (&json!("内部/工资表.md"), &json!("没有这节"))
    );
    assert_eq!(seen["blocked"], json!([]), "有断链不拦着公开，由人决定");
    let first = place.nod(&from).await;
    let page = place.seen("jia").await.unwrap();
    assert!(!html(&page).contains("/a/") && !html(&page).contains("工资表"), "{page}");

    // 乙公开以后，甲里的链接就能点了。甲没有再点头，也没有变成新的一版。
    let updated = place.put("甲.md", wants("slug: jia\n", "金丝雀：还没有点头的改动 [[帮助/乙]]\n"), Some(&from)).await;
    place.becomes(&updated, "changed").await;
    place.nod(&to).await;
    let page = place.seen("jia").await.unwrap();
    assert!(html(&page).contains("<a class=\"mk-link\" href=\"/a/yi\">乙的题目</a>"), "{page}");
    assert!(html(&page).contains("href=\"/a/yi#第二节\">第二节</a>"), "{page}");
    assert!(!page.to_string().contains("金丝雀"), "只用点过头的那一版：{page}");
    assert_eq!(page["updated_ms"], first["updated_ms"]);
    assert!(html(&place.seen("yi").await.unwrap()).contains("href=\"/a/jia\""));
    let seen = place.preview(&updated).await;
    assert_eq!(reach(&seen), [("帮助/乙".to_owned(), "public".to_owned())]);

    // 乙撤下，又变回纯文字，连它叫什么都不留。
    place.put("帮助/乙.md", "不公开了\n", Some(&to)).await;
    until("甲里的链接不能点了", || async {
        place.seen("jia").await.filter(|page| !html(page).contains("/a/yi"))
    })
    .await;
    assert!(!html(&place.seen("jia").await.unwrap()).contains("乙的题目"));
}

#[tokio::test]
async fn 后来才写的那篇公开以后也能点() {
    let place = Place::new().await;
    let from = place.put("甲.md", wants("slug: jia\n", "见 [[以后再写]]、[[小名]]\n"), None).await;
    place.nod(&from).await;
    let to = place.put("以后再写.md", wants("slug: later\naliases: 小名\n", "写好了\n"), None).await;
    // 写完马上点头，后台可能还没看到它。
    place.nod(&to).await;
    assert_eq!(html(&place.seen("jia").await.unwrap()).matches("href=\"/a/later\"").count(), 2);
}

#[tokio::test]
async fn 几种语言共用一个网址() {
    let place = Place::new().await;
    let zh = place.put("同步.md", wants("slug: sync\ntitle: 同步\n", "中文，见 [[首页]]\n"), None).await;
    let en = place
        .put("同步.en.md", wants("slug: sync\ntitle: Syncing\nlocale: EN\n", "English, see [[首页]]\n"), None)
        .await;
    let home = place.put("首页.md", wants("slug: home\ntitle: 首页\n", "见 [[同步]]\n"), None).await;
    let start = place.put("首页.en.md", wants("slug: home\ntitle: Home\n语言: en\n", "See [[同步]]\n"), None).await;
    for doc in [&zh, &en, &home, &start] {
        place.nod(doc).await;
    }
    assert_eq!(place.entry(&en).await.unwrap()["locale"], "en");
    for (locale, title, other) in [("zh-Hans", "同步", "首页"), ("en", "Syncing", "Home")] {
        let page = place.seen_in("sync", locale).await.unwrap();
        assert_eq!((&page["title"], &page["locale"]), (&json!(title), &json!(locale)));
        assert!(html(&page).contains(&format!("href=\"/a/home\">{other}</a>")), "{page}");
        let page = place.seen_in("home", locale).await.unwrap();
        assert!(html(&page).contains(&format!("href=\"/a/sync\">{title}</a>")), "{page}");
    }
}

#[tokio::test]
async fn 不能公开的说清楚原因() {
    let place = Place::new().await;
    place.put("假的.png", photo(), None).await;
    place.put("册子.pdf", "%PDF-1.7\n", None).await;
    place.put("动画.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>1</script></svg>", None).await;
    let long = format!("group: {}\n", "长".repeat(61));
    let cases = [
        ("```server\nhost: 10.0.0.1\npassword: 金丝雀\n```\n", "", "里面有账号密码块"),
        ("![](假的.png)\n", "", "假的.png：扩展名和内容对不上，它其实是 .jpg"),
        ("![](动画.svg)\n", "", "动画.svg：里面有脚本"),
        ("正文\n", "slug: 坚果云\n", "网址只能用小写字母、数字和连字符"),
        ("正文\n", "slug: search\n", "帮助中心自己要用"),
        ("正文\n", "locale: 中文\n", "语言写得不对：中文"),
        ("正文\n", &long, "分组的名字太长"),
    ];
    for (i, (body, more, reason)) in cases.into_iter().enumerate() {
        let doc = place.put(&format!("{i}.md"), wants(more, body), None).await;
        let entry = place.becomes(&doc, "blocked").await;
        let seen = place.preview(&doc).await;
        assert_eq!(entry["reasons"], seen["blocked"], "清单和预览说的一样");
        assert!(seen["blocked"][0].as_str().unwrap().contains(reason), "{reason}：{}", seen["blocked"]);
        assert!(!seen.to_string().contains("金丝雀"), "预览里也不带密码：{seen}");
        let (status, got) = place.call(&doc, "publish", json!({"source": doc.hash})).await;
        assert_eq!(status, 400, "{got}");
        assert!(got["error"]["message"].as_str().unwrap().contains(reason), "{got}");
    }
    assert!(place.out.host.get("/api/site", "").await["articles"].as_array().unwrap().is_empty());

    let fine =
        place.put("可以.md", wants("slug: fine\n", "[册子](册子.pdf) ![](https://example.com/a.png)\n"), None).await;
    let seen = place.preview(&fine).await;
    assert_eq!(seen["blocked"], json!([]));
    let notes: Vec<&str> = seen["notes"].as_array().unwrap().iter().map(|note| note.as_str().unwrap()).collect();
    assert!(
        notes[0].starts_with("册子.pdf：PDF 里可能带着作者") && notes[1].contains("1 张图片在别的网站上"),
        "{notes:?}"
    );

    // 已经公开着的，新的一版不能公开：旧的还在，说清楚新的为什么不行。
    place.nod(&fine).await;
    let worse = place.put("可以.md", wants("slug: fine\n", "```server\npassword: x\n```\n"), Some(&fine)).await;
    let entry = until("说明新的为什么不行", || async {
        place.entry(&worse).await.filter(|entry| entry["reasons"] != json!([]))
    })
    .await;
    assert_eq!(entry["state"], "changed");
    assert!(place.seen("fine").await.is_some());

    let path = format!("/api/articles/{}/{}/preview", place.library, "01JFMARK0TESTD0C7X2K9M4QPZ");
    assert_eq!(place.home.host.call(Method::GET, &path, &place.home.admin, None).await.0, 404);
    let list = place.home.host.get(&format!("/api/libraries/{}/entries", place.library), &place.home.admin).await;
    let paper = list["changes"].as_array().unwrap().iter().find(|file| file["path"] == "册子.pdf").unwrap();
    let paper = Doc { id: paper["doc"].as_str().unwrap().into(), hash: paper["hash"].as_str().unwrap().into() };
    assert_eq!(place.call(&paper, "preview", json!({})).await.0, 400, "附件不能单独公开");
}

#[tokio::test]
async fn 别的编码写的文档一样能公开() {
    let place = Place::new().await;
    let text = wants("slug: old-file\n", "# 旧文件\n\n以前的编辑器存的。\n");
    let wide: Vec<u8> = "\u{FEFF}".encode_utf16().chain(text.encode_utf16()).flat_map(u16::to_le_bytes).collect();
    let doc = place.put("旧.md", wide, None).await;
    assert_eq!(place.becomes(&doc, "waiting").await["title"], "旧文件");
    place.nod(&doc).await;
    assert!(html(&place.seen("old-file").await.unwrap()).contains("以前的编辑器存的"));
}

#[tokio::test]
async fn 太大的图片不能公开() {
    let place = Place::new().await;
    // 直接放进文件夹里，内容全是零，不用真的传二十几兆。
    let file = std::fs::File::create(place.folder.join("大图.png")).unwrap();
    file.set_len(20 * 1024 * 1024 + 1).unwrap();
    place.scan().await;
    let doc = place.put("a.md", wants("slug: big\n", "![[大图.png]]\n"), None).await;
    assert_eq!(place.becomes(&doc, "blocked").await["reasons"], json!(["大图.png：超过 20 MB，太大了"]));
    let (status, got) = place.call(&doc, "publish", json!({"source": doc.hash})).await;
    assert_eq!(status, 400, "{got}");
}
