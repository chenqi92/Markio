#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::fs;
use std::path::Path;

use bytes::Bytes;
use markio_base::{Code, RelPath};
use markio_sources::local::{LocalFolder, LocalOptions};
use markio_sources::testing::{Fault, MemorySource, WriteMode, contract};
use markio_sources::{Expect, Source};

fn p(text: &str) -> RelPath {
    RelPath::parse(text).unwrap()
}

struct Desk {
    _dir: tempfile::TempDir,
    root: std::path::PathBuf,
    trash: std::path::PathBuf,
    folder: LocalFolder,
}

fn desk() -> Desk {
    let dir = tempfile::tempdir().unwrap();
    let (root, trash) = (dir.path().join("笔记"), dir.path().join("回收站"));
    fs::create_dir(&root).unwrap();
    let folder = LocalFolder::open(&root, LocalOptions { trash: Some(trash.clone()), ..Default::default() }).unwrap();
    Desk { _dir: dir, root, trash, folder }
}

fn files_under(dir: &Path) -> Vec<String> {
    let mut out = vec![];
    let mut stack = vec![dir.to_path_buf()];
    while let Some(at) = stack.pop() {
        for item in fs::read_dir(&at).into_iter().flatten().flatten() {
            let path = item.path();
            if path.is_dir() {
                stack.push(path)
            } else {
                out.push(path.strip_prefix(dir).unwrap().to_string_lossy().into_owned())
            }
        }
    }
    out.sort();
    out
}

#[tokio::test]
async fn 内存来源守约() {
    contract::run(&MemorySource::new("a")).await;
    contract::run(&MemorySource::new("b").write_mode(WriteMode::CompareThenWrite).without_ids().without_rename()).await;
}

#[tokio::test(flavor = "multi_thread")]
async fn 本机文件夹守约而且不留零碎() {
    let d = desk();
    contract::run(&d.folder).await;
    assert!(files_under(&d.root).iter().all(|f| !f.contains(".markio")), "临时文件没有收干净");
}

#[tokio::test]
async fn 故障注入说到做到() {
    let source = MemorySource::new("a");
    source.set_faults(|op, _| (op == "write").then_some(Fault::ReplyLost));
    let result = source.write(&p("a.md"), Bytes::from("1"), Expect::Absent).await;
    assert_eq!(result.unwrap_err().code(), Code::Offline);
    assert_eq!(source.dump().len(), 1, "回应丢了，但东西已经写进去");
    source.set_faults(|op, _| (op == "list").then_some(Fault::PartialList));
    assert!(source.list().await.unwrap().complete().is_none());
}

#[tokio::test]
async fn 根目录不见了要报错而不是说没有文件() {
    let d = desk();
    fs::write(d.root.join("a.md"), "1").unwrap();
    assert_eq!(d.folder.list().await.unwrap().entries().len(), 1);
    fs::rename(&d.root, d.root.with_extension("拔掉")).unwrap();
    assert_eq!(d.folder.list().await.unwrap_err().code(), Code::Offline);
    assert_eq!(d.folder.write(&p("b.md"), Bytes::from("1"), Expect::Absent).await.unwrap_err().code(), Code::Offline);
}

#[tokio::test]
async fn 排除规则管住的文件不出现也不算没有() {
    let d = desk();
    for (name, text) in [("a.md", "1"), ("草稿/b.md", "2"), ("c.tmp.md", "3"), (".git/config", "4"), (".DS_Store", "5")]
    {
        let full = d.root.join(name);
        fs::create_dir_all(full.parent().unwrap()).unwrap();
        fs::write(full, text).unwrap();
    }
    fs::write(d.root.join(".markioignore"), "草稿/\n*.tmp.md\n").unwrap();
    let listing = d.folder.list().await.unwrap();
    let names: Vec<_> = listing.entries().iter().map(|e| e.path.to_string()).collect();
    assert_eq!(names, [".markioignore", "a.md"]);
    for out in ["草稿/b.md", "草稿/还没有.md", "c.tmp.md", ".git/config"] {
        assert!(!d.folder.in_scope(&p(out)), "{out}");
    }
    assert!(d.folder.in_scope(&p("a.md")) && d.folder.in_scope(&p("新的.md")));
}

#[cfg(unix)]
#[tokio::test]
async fn 不顺着链接跑到外面() {
    let d = desk();
    let outside = d.root.with_file_name("外面");
    fs::create_dir(&outside).unwrap();
    fs::write(outside.join("秘密.md"), "别看").unwrap();
    std::os::unix::fs::symlink(&outside, d.root.join("链接")).unwrap();
    std::os::unix::fs::symlink(outside.join("秘密.md"), d.root.join("单篇.md")).unwrap();

    let listing = d.folder.list().await.unwrap();
    assert!(listing.entries().is_empty());
    assert_eq!(listing.skipped().len(), 2);
    let all = listing.complete().unwrap();
    assert!(!all.confirms_absent(&p("单篇.md")) && !all.confirms_absent(&p("链接/秘密.md")));
    assert!(d.folder.read(&p("链接/秘密.md")).await.is_err());
    assert!(d.folder.write(&p("链接/新.md"), Bytes::from("x"), Expect::Absent).await.is_err());
    assert_eq!(files_under(&outside), ["秘密.md"]);
}

#[cfg(unix)]
#[tokio::test]
async fn 有文件夹打不开就不算列全() {
    use std::os::unix::fs::PermissionsExt;
    let d = desk();
    fs::create_dir(d.root.join("锁着")).unwrap();
    fs::write(d.root.join("a.md"), "1").unwrap();
    fs::set_permissions(d.root.join("锁着"), fs::Permissions::from_mode(0o000)).unwrap();
    let readable = fs::read_dir(d.root.join("锁着")).is_ok();
    let listing = d.folder.list().await.unwrap();
    fs::set_permissions(d.root.join("锁着"), fs::Permissions::from_mode(0o755)).unwrap();
    if !readable {
        assert!(listing.complete().is_none());
    }
    assert_eq!(listing.entries().len(), 1);
}

#[tokio::test]
async fn 删掉的进回收站并收掉空文件夹() {
    let d = desk();
    let path = p("读书/旧/茶.md");
    let version = d.folder.write(&path, Bytes::from("还要"), Expect::Absent).await.unwrap().version;
    d.folder.remove(&path, &version).await.unwrap();
    assert!(!d.root.join("读书").exists() && d.root.exists());
    let kept = files_under(&d.trash);
    assert_eq!(kept.len(), 1);
    assert!(kept[0].ends_with("读书/旧/茶.md"));
    assert_eq!(fs::read(d.trash.join(&kept[0])).unwrap(), "还要".as_bytes());

    let bare = LocalFolder::open(&d.root, LocalOptions::default()).unwrap();
    let version = bare.write(&path, Bytes::from("x"), Expect::Absent).await.unwrap().version;
    assert_eq!(bare.remove(&path, &version).await.unwrap_err().code(), Code::Unsupported);
}

#[tokio::test]
async fn 别的程序刚改过就不覆盖() {
    let d = desk();
    let path = p("a.md");
    let old = d.folder.write(&path, Bytes::from("一"), Expect::Absent).await.unwrap().version;
    fs::write(d.root.join("a.md"), "二").unwrap();
    assert_eq!(
        d.folder.write(&path, Bytes::from("三"), Expect::Version(&old)).await.unwrap_err().code(),
        Code::Conflict
    );
    assert_eq!(fs::read_to_string(d.root.join("a.md")).unwrap(), "二");
}

#[tokio::test]
async fn 刚写过的文件不信任缓存() {
    let d = desk();
    fs::write(d.root.join("a.md"), "1").unwrap();
    let first = d.folder.list().await.unwrap().entries()[0].version.clone();
    // 长度不变，时间可能也还是同一格。
    fs::write(d.root.join("a.md"), "2").unwrap();
    assert_ne!(d.folder.list().await.unwrap().entries()[0].version, first);
}

#[cfg(unix)]
#[tokio::test]
async fn 覆盖时保留原来的权限() {
    use std::os::unix::fs::PermissionsExt;
    let d = desk();
    let path = p("a.md");
    let version = d.folder.write(&path, Bytes::from("1"), Expect::Absent).await.unwrap().version;
    let mode = |root: &Path| fs::metadata(root.join("a.md")).unwrap().permissions().mode() & 0o777;
    assert_eq!(mode(&d.root), 0o644);
    fs::set_permissions(d.root.join("a.md"), fs::Permissions::from_mode(0o600)).unwrap();
    d.folder.write(&path, Bytes::from("2"), Expect::Version(&version)).await.unwrap();
    assert_eq!(mode(&d.root), 0o600);
}
