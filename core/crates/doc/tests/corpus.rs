//! 拿一批真实文档跑一遍，和解析器自己输出的 HTML 比标签的先后和文字。平时不跑，改了
//! 语法树或渲染以后手动跑：
//!
//! `MARKIO_CORPUS=/放文档的文件夹 cargo test -p markio-doc --release --test corpus -- --ignored --nocapture`
//!
//! 我们有意和它不一样的写法（直接写的 HTML、公式、提示块、脚注、图表）不在比较之列。

// 测试的辅助函数断言失败也该当场停下，clippy.toml 只管得到带 `#[test]` 的函数。
#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::fs;
use std::path::{Path, PathBuf};

use markio_doc::render::{Address, LinkRequest, RenderOptions};
use markio_doc::{BlockKind, analyze, codec, render};

fn documents(folder: &Path, found: &mut Vec<PathBuf>) {
    for entry in fs::read_dir(folder).unwrap().flatten() {
        let (path, kind) = (entry.path(), entry.file_type().unwrap());
        if kind.is_dir() {
            documents(&path, found);
        } else if kind.is_file() && path.extension().is_some_and(|extension| extension == "md") {
            found.push(path);
        }
    }
}

/// 标签名和去掉空白的文字。不许点的地址我们写成 `<span>`，算作 `<a>`。
fn outline(html: &str) -> Vec<String> {
    let html = html.replace("&quot;", "\"").replace("&nbsp;", " ");
    let html = html.replace("<span class=\"mk-", "<a class=\"mk-").replace("</span>", "</a>");
    let mut found = Vec::new();
    for piece in html.split('<') {
        let (tag, text) = piece.split_once('>').unwrap_or(("", piece));
        let name = tag.split([' ', '\n']).next().unwrap_or_default();
        let text: String = text.chars().filter(|c| !c.is_whitespace()).collect();
        found.extend([format!("<{name}>"), text].into_iter().filter(|part| !matches!(part.as_str(), "" | "<>")));
    }
    found
}

#[test]
#[ignore = "要先准备一批文档"]
fn 和解析器自己的输出一致() {
    let folder = std::env::var("MARKIO_CORPUS").expect("用 MARKIO_CORPUS 指明文档在哪里");
    let mut files = Vec::new();
    documents(Path::new(&folder), &mut files);
    let address = |request: &LinkRequest<'_>| Address::found(request.target);
    let mut options = comrak::Options::default();
    options.extension.table = true;
    options.extension.strikethrough = true;
    options.extension.autolink = true;
    options.extension.tasklist = true;
    options.extension.cjk_friendly_emphasis = true;
    options.extension.front_matter_delimiter = Some("---".into());
    let (mut readable, mut compared, mut different) = (0, 0, Vec::new());
    for file in &files {
        let bytes = fs::read(file).unwrap();
        let Ok(decoded) = codec::decode(&bytes) else { continue };
        assert_eq!(codec::encode(&decoded.text, &decoded.format).unwrap(), bytes, "{}", file.display());
        readable += 1;
        let text = decoded.text;
        let found = analyze(&text);
        let own = render(&text, &RenderOptions::private(&address));
        let theirs = comrak::markdown_to_html(&text, &options);
        let special = [BlockKind::Math, BlockKind::Diagram, BlockKind::Callout, BlockKind::Credential];
        let differs = found.blocks.iter().any(|block| special.contains(&block.kind));
        if differs || theirs.contains("raw HTML omitted") || ["$", "==", "[^"].iter().any(|mark| text.contains(mark)) {
            continue;
        }
        compared += 1;
        if outline(&own) != outline(&theirs) {
            different.push(file.display().to_string());
        }
    }
    println!("共 {} 篇，解码后写回不变的 {readable} 篇，比了 {compared} 篇", files.len());
    assert!(different.is_empty(), "{} 篇不一样：\n{}", different.len(), different.join("\n"));
}
