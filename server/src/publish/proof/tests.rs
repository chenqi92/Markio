use markio_base::ContentHash;

use super::*;
use crate::library::Change;
use crate::link::Card;
use crate::publish::around::Public;
use crate::publish::files::Files;
use crate::publish::pictures::{Attached, Cleaned};

fn change(path: &str) -> Change {
    let hash = Some(ContentHash::of(path.as_bytes()));
    Change { path: path.parse().unwrap(), doc: DocId::generate(), hash, size: 10, modified_ms: None, rev: 1 }
}

fn around() -> Around {
    Around { locale: "zh-Hans".into(), ..Around::default() }
}

fn draft(path: &str, text: &str) -> Draft {
    let files = Files::new(vec![change("内部/工资表.md"), change("乙.md")], vec![]);
    Draft::read(change(path), text.to_owned(), &files).unwrap().0
}

fn proof(path: &str, text: &str) -> Proof {
    prove(draft(path, text), "库", &around(), Choice::default())
}

fn attached(path: &str, kind: FileKind, size: u64) -> Attached {
    let original = ContentHash::of(path.as_bytes());
    let outcome = Ok(Cleaned { file: File { hash: original, kind }, size });
    Attached { path: path.parse().unwrap(), original, size, kind, outcome, body: None }
}

#[test]
fn 题目依次看属性正文和文件名() {
    assert_eq!(proof("a.md", "---\ntitle: 属性\n---\n# 正文\n").title, "属性");
    assert_eq!(proof("a.md", "> # 引用里的\n\n## 二级\n\n# 正文 *重点*\n").title, "正文 重点");
    assert_eq!(proof("帮助/怎么开始.md", "没有题目\n").title, "怎么开始");
    let hidden = proof("a.md", "# 关于 [[内部/工资表]]\n");
    assert_eq!(hidden.title, "关于 未公开的内容", "题目里也不能露出内部文档的名字");
}

#[test]
fn 自己链接自己用的是公开以后的网址和题目() {
    let mut one = draft("甲.md", "---\nslug: jia\ntitle: 甲的题目\n---\n[[自己]] [[#节]] [[#没有]]\n\n## 节\n");
    one.targets[0].leads = Leads::Doc(one.change.doc, one.change.path.clone());
    let choice = Choice { slug: Some("given".into()), group: None };
    let proof = prove(one, "库", &around(), choice);
    let html = &proof.set.page.html;
    assert!(html.contains("href=\"/a/given\">甲的题目</a>") && html.contains("href=\"#节\">"), "{html}");
    let reach: Vec<_> = proof.links("库", &around()).into_iter().map(|link| (link.anchor, link.state)).collect();
    assert_eq!(reach, [(None, State::Public), (Some("没有".into()), State::Broken)], "跳得到的不用说");
}

#[test]
fn 分组先看点头时给的() {
    let mut around = around();
    let one = draft("a.md", "正文\n");
    let doc = one.change.doc;
    let page = ContentHash::of(b"");
    let card = |group: &str| Card {
        slug: "a-b".into(),
        locale: "zh-Hans".into(),
        title: "题目".into(),
        group: Some(group.into()),
        updated_ms: 0,
        page,
    };
    around.put(Public { library: "库".into(), doc, card: card("原来的"), source: page, origin: None, by: None });
    let group = |text: &str, given: Option<&str>| {
        let one = draft("a.md", text);
        let one = Draft { change: Change { doc, ..one.change.clone() }, ..one };
        prove(one, "库", &around, Choice { slug: None, group: given.map(str::to_owned) }).group
    };
    let written = "---\ngroup: 属性里的\n---\n";
    assert_eq!(group(written, Some("给的")).as_deref(), Some("给的"));
    assert_eq!(group(written, Some("")), None, "给了空的是不要");
    assert_eq!(group(written, None).as_deref(), Some("属性里的"));
    assert_eq!(group("正文\n", None).as_deref(), Some("原来的"), "都没有就还在原来那组");
}

#[test]
fn 太大的不能公开() {
    let troubles = |change: &dyn Fn(&mut Draft)| {
        let mut one = draft("a.md", "正文\n");
        change(&mut one);
        prove(one, "库", &around(), Choice::default()).troubles
    };
    let big = |count: u64| {
        troubles(&|one: &mut Draft| {
            one.attached = (0..count).map(|i| attached(&format!("{i}.png"), FileKind::Png, 20 * 1024 * 1024)).collect();
        })
    };
    assert_eq!(big(3), [""; 0]);
    assert_eq!(big(4), ["图片和附件加起来超过 60 MB，太大了"]);
    assert!(troubles(&|one| one.wish.title = Some("长".repeat(201)))[0].starts_with("题目太长"));
    assert_eq!(troubles(&|one| one.wish.title = Some("长".repeat(200))), [""; 0]);
    assert!(troubles(&|one| one.too_long = true)[0].starts_with("正文超过 2 MB"));

    let one = draft("a.md", "正文\n");
    let mut set = typeset("正文\n", "zh-Hans", &one.goes(), &|_| None);
    assert_eq!(content_troubles(&one, &set), [""; 0]);
    set.page.html = "x".repeat(PAGE + 1);
    assert_eq!(content_troubles(&one, &set), ["排好的网页太大，拆成几篇再公开"]);
}

#[test]
fn 要他知道的都说() {
    let mut one = draft(
        "同步.en.md",
        "---\nslug: new\n---\nkey sk-ant-api03-abcdefghijklmnopqrstuvwxyz0123456789 ![](https://example.com/a.png)\n",
    );
    one.attached = vec![attached("册.pdf", FileKind::Pdf, 1), attached("图.png", FileKind::Png, 1)];
    let mut around = around();
    around.kept.insert(("库".into(), one.change.doc), "old".into());
    let proof = prove(one, "库", &around, Choice::default());
    let starts = [
        "属性里的网址是 new，用的是 old",
        "文件名像是 en 的译文",
        "册.pdf：PDF 里可能带着作者",
        "有 1 张图片在别的网站上",
        "里面像是有密钥",
    ];
    assert_eq!(proof.notes.len(), starts.len(), "{:?}", proof.notes);
    for (note, start) in proof.notes.iter().zip(starts) {
        assert!(note.starts_with(start), "{note}");
    }
    assert_eq!(proof.troubles, [""; 0], "只是提醒，不拦着");
    assert_eq!(self::proof("a.md", "平常的一篇\n").notes, [""; 0]);
}

#[test]
fn 语言写错了说明原因先按站点的算() {
    let written = |locale: &str| proof("a.md", &format!("---\nlocale: {locale}\n---\n正文\n"));
    assert_eq!((written("EN").locale, written("zh-CN").locale), ("en".to_owned(), "zh-Hans".to_owned()));
    let wrong = written("中文");
    assert_eq!((wrong.locale.as_str(), wrong.troubles.len()), ("zh-Hans", 1));
    assert_eq!(wrong.wanted("库").locale, None);
    // 站点写的是 `zh-CN`，文章写 `zh`，要认成同一种，不然一种语言会变成两种。
    let around = Around { locale: "zh-CN".into(), ..Around::default() };
    let same = prove(draft("a.md", "---\nlocale: zh\n---\n"), "库", &around, Choice::default());
    assert_eq!(same.locale, "zh-CN");
}
