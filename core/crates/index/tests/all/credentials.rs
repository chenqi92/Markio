//! 账号块里的字，一个也不能进库。

use std::path::Path;

use markio_doc::{Block, BlockKind, Heading, Link, LinkKind, Span, Tag, Task};
use markio_index::{Document, Index, Scope};
use tempfile::TempDir;

use crate::common::{HOME, doc, id};

/// 库、日志、临时文件里还有哪些不该有的字，大小写折叠过的、切成两字组的都算。
fn traces(folder: &Path) -> Vec<String> {
    let (mut looked, mut found) = (0, Vec::new());
    for file in std::fs::read_dir(folder).unwrap() {
        let file = file.unwrap().path();
        let bytes = std::fs::read(&file).unwrap();
        looked += bytes.len();
        for secret in SECRETS {
            let letters: Vec<char> = secret.chars().collect();
            let pairs = letters.windows(2).filter(|pair| !pair[0].is_ascii()).map(|pair| pair.iter().collect());
            let pieces = pairs.chain([secret.to_string(), secret.to_lowercase()]);
            let left = pieces.filter(|piece| bytes.windows(piece.len()).any(|window| window == piece.as_bytes()));
            found.extend(left.map(|piece| format!("{} 里的“{piece}”", file.display())));
        }
    }
    assert!(looked > 10_000, "没看到库文件");
    found
}

fn assert_clean(folder: &TempDir) {
    assert_eq!(traces(folder.path()), Vec::<String>::new());
}

fn open(folder: &TempDir) -> Index {
    Index::open(&folder.path().join("index.db")).unwrap()
}

const SECRETS: &[&str] = &["Hunter2xyz", "咕噜呱唧", "root9527", "10.20.30.40"];

const PLAIN: &str = "# 服务器

机房在二楼。

地址 10.20.30.40，用 root9527 登录，密码 Hunter2xyz咕噜呱唧

重启前先通知大家。
";

const WITH_BLOCK: &str = "# 服务器

机房在二楼。

```server
host: 10.20.30.40
user: root9527
password: Hunter2xyz咕噜呱唧
```

重启前先通知大家。
";

#[test]
fn 账号块里的字不进库() {
    let folder = TempDir::new().unwrap();
    let index = open(&folder);
    index.put(&[doc("服务器.md", WITH_BLOCK)]).unwrap();
    assert_clean(&folder);
    for query in ["Hunter2xyz", "咕噜", "root9527", "10.20.30.40"] {
        assert!(index.search(query, 10, &Scope::all()).unwrap().is_empty(), "{query}");
        assert!(index.passages(query, 10, &Scope::all()).unwrap().is_empty(), "{query}");
    }
    assert_eq!(index.search("机房 重启", 10, &Scope::all()).unwrap().len(), 1, "旁边的照常能搜");
    drop(index);
    assert_clean(&folder);
}

#[test]
fn 写坏了的账号块也不进库() {
    let texts = [
        "```server\npassword: Hunter2xyz\n",
        "~~~server\npassword: Hunter2xyz\n~~~\n",
        "``` Server 生产\npassword: Hunter2xyz\n```\n",
        "- 机器\n  ```server\n  password: Hunter2xyz\n  ```\n",
        "> ```server\n> password: Hunter2xyz\n> ```\n",
        "    ```server\n    password: Hunter2xyz\n    ```\n",
        "<div>\n```server\npassword: Hunter2xyz\n```\n</div>\n",
        "```js\nlet a = 1\n\n```server\npassword: Hunter2xyz\n```\n",
        "<div>\n```server\n\n# Hunter2xyz\n\n#Hunter2xyz [[Hunter2xyz]]\n\n- [ ] Hunter2xyz\n```\n</div>\n",
    ];
    let folder = TempDir::new().unwrap();
    let index = open(&folder);
    for (at, text) in texts.iter().enumerate() {
        index.put(&[doc(&format!("{at}.md"), text)]).unwrap();
        assert!(traces(folder.path()).is_empty(), "{text}\n{:?}", traces(folder.path()));
    }
}

#[test]
fn 就算解析器漏了什么_和账号块沾边的都不存() {
    // 照理账号块的文字是空的，别的东西也不会从里面冒出来。万一哪天不是这样，这里要兜住。
    let folder = TempDir::new().unwrap();
    let index = open(&folder);
    let mut document = doc("a.md", "# 甲\n\n正文\n");
    let secret = Span::new(20, 80);
    let inside = Span::new(30, 40);
    let analysis = &mut document.analysis;
    let block = |kind, span, text: &str| Block { kind, text: text.into(), section: Some(0), span };
    analysis.blocks.push(block(BlockKind::Credential, secret, "Hunter2xyz"));
    analysis.blocks.push(block(BlockKind::Paragraph, inside, "咕噜呱唧"));
    analysis.blocks.push(block(BlockKind::Paragraph, Span::new(90, 99), "后面的"));
    analysis.headings.push(Heading { level: 2, text: "root9527".into(), anchor: "root9527".into(), span: inside });
    analysis.tags.push(Tag { name: "Hunter2xyz".into(), span: inside });
    analysis.tasks.push(Task { done: false, text: "咕噜呱唧".into(), span: inside, mark: inside });
    analysis.links.push(Link {
        kind: LinkKind::Wiki,
        target: "10.20.30.40".into(),
        anchor: Some("root9527".into()),
        label: Some("咕噜呱唧".into()),
        span: inside,
        target_span: inside,
    });
    index.put(&[document]).unwrap();
    assert_clean(&folder);
    assert_eq!(index.search("正文 后面", 10, &Scope::all()).unwrap().len(), 1);
    assert!(index.broken_links(10, &Scope::all()).unwrap().is_empty());
    assert!(index.open_tasks(10, &Scope::all()).unwrap().is_empty());
}

#[test]
fn 正文里的密码改成账号块以后_旧的字也要去干净() {
    let folder = TempDir::new().unwrap();
    let index = open(&folder);
    index.put(&[doc("服务器.md", PLAIN), doc("别的.md", "# 别的\n\n不相干。")]).unwrap();
    assert_eq!(index.search("咕噜呱唧", 10, &Scope::all()).unwrap().len(), 1, "写在正文里的，搜得到");

    index.put(&[doc("服务器.md", WITH_BLOCK)]).unwrap();
    assert!(index.search("咕噜呱唧", 10, &Scope::all()).unwrap().is_empty());
    assert_clean(&folder);
    assert_eq!(index.search("机房", 10, &Scope::all()).unwrap().len(), 1);
    assert_eq!(index.search("不相干", 10, &Scope::all()).unwrap().len(), 1, "别的文档还在");
}

#[test]
fn 先剪掉_过一会儿再贴进账号块_也要去干净() {
    // 边写边存，一次挪动会拆成两次存盘，中间还可能关掉过。
    let folder = TempDir::new().unwrap();
    let index = open(&folder);
    index.put(&[doc("服务器.md", PLAIN), doc("机房.md", "# 机房\n")]).unwrap();
    index.put(&[doc("服务器.md", "# 服务器\n\n机房在二楼。\n")]).unwrap();
    assert!(!traces(folder.path()).is_empty(), "只是不要了，字还在文件里，下面才有得测");
    drop(index);
    let index = open(&folder);
    index.put(&[doc("机房.md", WITH_BLOCK)]).unwrap();
    assert_clean(&folder);
}

#[test]
fn 整篇去掉_再写成有账号块的一篇_也要去干净() {
    let folder = TempDir::new().unwrap();
    let index = open(&folder);
    index.put(&[doc("旧.md", PLAIN)]).unwrap();
    index.remove(&[id(HOME, "旧.md")]).unwrap();
    index.put(&[doc("新.md", WITH_BLOCK)]).unwrap();
    assert_clean(&folder);
}

#[test]
fn 报错的话里不带正文() {
    let index = Index::in_memory().unwrap();
    let mut broken: Document = doc("a.md", WITH_BLOCK);
    broken.id = id(HOME, "a.md");
    // 下标、位置都是乱的，也只许成功或者好好报错。
    for block in &mut broken.analysis.blocks {
        block.section = Some(usize::MAX);
        block.span = Span::new(usize::MAX, 0);
    }
    if let Err(error) = index.put(&[broken]) {
        let shown = format!("{error} {error:?}");
        assert!(!SECRETS.iter().any(|secret| shown.contains(secret)), "{shown}");
    }
}
