use super::*;

const PIXEL: &str = "R0lGODlhAQABAIAAAAAAAP///yH+BnNlY3JldAAsAAAAAAEAAQAAAgJEAQA7";

fn file(kind: FileKind) -> File {
    File { hash: ContentHash::of(kind.extension().as_bytes()), kind }
}

fn doc() -> DocId {
    "01JFMARK0TESTD0C7X2K9M4QPZ".parse().unwrap()
}

/// 指向 `乙` 的能点；`图.png`、`册.pdf` 可以公开；`丙` 有，但是没有公开。
fn typeset_with(text: &str, public: bool) -> Typeset {
    let goes = Map::from([
        ("乙".to_owned(), Goes::Doc(doc())),
        ("图.png".to_owned(), Goes::File(file(FileKind::Png))),
        ("册.pdf".to_owned(), Goes::File(file(FileKind::Pdf))),
    ]);
    let address = Address::Found { url: "/a/yi".into(), title: Some("乙的题目".into()) };
    typeset(text, "zh-Hans", &goes, &|asked| (public && asked == doc()).then(|| address.clone()))
}

#[test]
fn 链接按公开了没有变成能点或者纯文字() {
    let text = "[[乙]] [[乙#第二 节]] [文字](乙) [[丁]]\n";
    let shown = typeset_with(text, true).page.html;
    assert_eq!(
        shown,
        "<p><a class=\"mk-link\" href=\"/a/yi\">乙的题目</a> \
         <a class=\"mk-link\" href=\"/a/yi#第二-节\">乙的题目 &gt; 第二 节</a> \
         <a class=\"mk-link\" href=\"/a/yi\">文字</a> <span class=\"mk-unavailable\">未公开的内容</span></p>\n"
    );
    let hidden = typeset_with(text, false).page.html;
    assert!(!hidden.contains("乙") && !hidden.contains("<a"), "{hidden}");
    let picture = typeset_with("![说明](乙)\n", true).page.html;
    assert!(picture.contains("说明") && !picture.contains("/a/yi"), "文章当不了图片：{picture}");
}

#[test]
fn 只带上网页里真的用到的文件() {
    let (png, pdf) = (file(FileKind::Png), file(FileKind::Pdf));
    let page = typeset_with("[册子](册.pdf#page=3) ![](图.png) ![](图.png)\n", true).page;
    assert_eq!(page.files, [pdf.clone(), png.clone()], "按出现的先后，不重复");
    assert!(page.html.contains(&format!("href=\"{}#page=3\"", pdf.address())), "{}", page.html);
    assert_eq!(typeset_with("没有图\n", true).page.files, []);
}

#[test]
fn 写在正文里的图片存成单独的文件() {
    let text = format!("![点](data:image/gif;base64,{PIXEL})\n\n<img src=\"data:image/png;base64,{PIXEL}\">\n");
    let Typeset { page, inline, troubles, .. } = typeset_with(&text, true);
    assert_eq!(troubles, [""; 0]);
    assert!(!page.html.contains("data:"), "{}", page.html);
    assert_eq!(page.files.len(), 1, "两处是同一张");
    assert_eq!((inline.len(), &inline[0].file, inline[0].cleaned), (1, &page.files[0], true));
    assert_eq!((page.files[0].kind, page.files[0].hash), (FileKind::Gif, ContentHash::of(&inline[0].body)));
    assert_eq!(page.html.matches(&page.files[0].address()).count(), 2);
    assert!(!inline[0].body.windows(6).any(|w| w == b"secret"), "里面的注释也去掉了");

    for bad in ["data:image/png;base64,QUJD", "data:image/png,abc", "data:image/png;base64,***"] {
        let set = typeset_with(&format!("![]({bad})"), true);
        assert_eq!((set.troubles.len(), set.page.files.len()), (1, 0), "{bad}");
    }
}

#[test]
fn 别的网站上的图片不直接加载() {
    let set = typeset_with("![远处](https://example.com/a.png) ![](//example.com/b.png)\n", true);
    assert_eq!((set.remote, set.page.html.contains("<img")), (2, false), "{}", set.page.html);
}

#[test]
fn 自动补的字跟着文章的语言() {
    let text = "[[内部]]\n\n> [!note]\n> x\n";
    let english = typeset(text, "en", &Map::new(), &|_| None).page.html;
    assert!(english.contains("unavailable content") && english.contains(">Note<"), "{english}");
}
